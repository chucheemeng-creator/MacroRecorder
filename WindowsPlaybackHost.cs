using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 真正在 Windows 上播放時用的 IPlaybackHost
    // ------------------------------------------------------------------

    internal class WindowsPlaybackHost : IPlaybackHost, IDisposable
    {
        readonly ScreenBuffer screen = new ScreenBuffer();     // 找圖用的截圖緩衝區（播放結束時釋放）

        public void Dispose() { screen.Dispose(); }

        readonly Action<string> status;
        readonly Action<string> warn;
        readonly PlaybackLog log;
        readonly Dictionary<uint, string> pidNames = new Dictionary<uint, string>();
        readonly Dictionary<uint, int> elevation = new Dictionary<uint, int>();
        int cacheTick = Environment.TickCount;

        // 長時間播放時 Windows 會重複使用 PID（查詢失敗的空白結果也會被記住）：快取只用 10 秒
        void ExpireCaches()
        {
            if (unchecked(Environment.TickCount - cacheTick) < 10000) return;
            cacheTick = Environment.TickCount;
            pidNames.Clear();
            elevation.Clear();
        }

        public WindowsPlaybackHost(Action<string> status, Action<string> warn, PlaybackLog log)
        {
            this.status = status;
            this.warn = warn;
            this.log = log;
        }

        public void Warn(string text) { warn(text); }
        // 安靜模式也要通知的提醒；沒設定時和 Warn 一樣
        public Action<string> OnWarnImportant;
        public void WarnImportant(string text) { if (OnWarnImportant != null) OnWarnImportant(text); else warn(text); }

        public int TakeSendFailures() { return Native.TakeSendFailures(); }

        public string InputBlocked() { return ScreenLock.Reason(); }

        public int DpiAt(int x, int y) { return ScreenGrab.DpiAt(x, y); }

        public IntPtr FindWindowTitled(WindowRef w, string titlePart) { ExpireCaches(); return Native.FindWindowTitled(w, titlePart, pidNames); }

        public bool SetWindowState(IntPtr h, int mode, int x, int y, int w, int hh) { return Native.SetWindowState(h, mode, x, y, w, hh); }

        // 執行程式或開啟檔案、網址（用預設程式開）。相對路徑先找程式資料夾（放在 USB 也找得到）
        public string StartProgram(string file, string args)
        {
            if (file == "") return L.T("沒有指定程式或檔案", "No program or file is set");
            string f = Environment.ExpandEnvironmentVariables(file);
            try
            {
                if (!System.IO.Path.IsPathRooted(f) && f.IndexOf("://", StringComparison.Ordinal) < 0)
                {
                    string local = System.IO.Path.Combine(AppPaths.BaseDir, f);
                    if (System.IO.File.Exists(local) || System.IO.Directory.Exists(local)) f = local;
                }
            }
            catch { }
            System.Diagnostics.ProcessStartInfo si = new System.Diagnostics.ProcessStartInfo(f, Environment.ExpandEnvironmentVariables(args ?? ""));
            si.UseShellExecute = true;
            try
            {
                string dir = System.IO.Path.GetDirectoryName(f);
                if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir)) si.WorkingDirectory = dir;
            }
            catch { }
            try
            {
                using (System.Diagnostics.Process.Start(si)) { }
                return "";
            }
            catch (Exception ex)
            {
                return ex.Message + L.T("（", " (") + f + L.T("）", ")");
            }
        }

        public void WriteLog(string text)
        {
            if (log != null) log.Write(text);
        }

        public KeyboardInfo Keyboard(bool readIme) { return KeyboardInfo.Read(pidNames, readIme); }
        public KeyboardInfo ImeStateOf(IntPtr window) { return KeyboardInfo.ReadWindow(window); }
        public bool SetIme(IntPtr window, int open, int conversion) { return KeyboardInfo.SetIme(window, open, conversion); }
        public long EnglishLayout() { return KeyboardInfo.EnglishLayout(); }

        public int[] CaptureScreen(int x, int y, int w, int h) { return screen.Capture(x, y, w, h); }

        public bool VirtualScreen(out int x, out int y, out int w, out int h)
        {
            System.Drawing.Rectangle r = ScreenGrab.VirtualScreen();
            x = r.X; y = r.Y; w = r.Width; h = r.Height;
            return w > 0 && h > 0;
        }

        public bool ClientSize(IntPtr window, out int w, out int h) { return ScreenGrab.ClientSize(window, out w, out h); }

        // 所有螢幕工作區（不含工作列）的角落（往內縮 8 像素）裡，離範圍中心最遠的一個，優先選不在範圍裡的
        // （搜尋範圍涵蓋整個螢幕、角落也在裡面時，還是選最遠的）
        public bool AwayPoint(int x, int y, int w, int h, out int px, out int py)
        {
            px = py = 0;
            long best = -1;
            bool bestOut = false;
            bool any = false;
            foreach (Screen scr in Screen.AllScreens)
            {
                System.Drawing.Rectangle wa = scr.WorkingArea;
                int m = Math.Min(8, Math.Min(wa.Width, wa.Height) / 4);
                System.Drawing.Point[] corners = {
                    new System.Drawing.Point(wa.Left + m, wa.Top + m), new System.Drawing.Point(wa.Right - m, wa.Top + m),
                    new System.Drawing.Point(wa.Left + m, wa.Bottom - m), new System.Drawing.Point(wa.Right - m, wa.Bottom - m) };
                foreach (System.Drawing.Point c in corners)
                {
                    bool outside = !(c.X >= x && c.X < x + w && c.Y >= y && c.Y < y + h);
                    long dx = c.X - (x + w / 2), dy = c.Y - (y + h / 2);
                    long d = dx * dx + dy * dy;
                    if (!any || (outside && !bestOut) || (outside == bestOut && d > best)) { any = true; best = d; bestOut = outside; px = c.X; py = c.Y; }
                }
            }
            return any;
        }

        public Native.POINT CursorPosition()
        {
            System.Drawing.Point c = System.Windows.Forms.Cursor.Position;
            Native.POINT p = new Native.POINT();
            p.X = c.X;
            p.Y = c.Y;
            return p;
        }
        public bool SetLayout(IntPtr window, long layout) { return KeyboardInfo.SetLayout(window, layout); }

        public string ElevatedTargetAt(Native.POINT p, int mode)
        {
            if (Native.SelfElevated) return "";      // 本程式已經是系統管理員：送得過去
            IntPtr h;
            if (mode == 2)
            {
                h = Native.ForegroundWindow();
            }
            else
            {
                if (mode == 1)
                {
                    System.Drawing.Point c = System.Windows.Forms.Cursor.Position;
                    p.X = c.X;
                    p.Y = c.Y;
                }
                h = Native.GetAncestor(Native.WindowFromPoint(p), Native.GA_ROOT);
            }
            if (h == IntPtr.Zero) return "";
            uint pid = Native.GetPid(h);
            int el;
            ExpireCaches();
            if (!elevation.TryGetValue(pid, out el))
            {
                el = Native.ProcessElevation(pid);
                elevation[pid] = el;
            }
            return el == 1 ? Native.GetProcessName(h, pidNames) : "";
        }

        public void Status(string text) { status(text); }

        public IntPtr ForegroundWindow() { return Native.ForegroundWindow(); }

        // 暫停、中斷點、單步：通知主視窗（選到下一個動作、顯示提示）
        public Action<string, string, int> OnPaused;
        public void Paused(string line, string info, int why) { if (OnPaused != null) OnPaused(line, info, why); }
        public bool AnyModifierDown() { return Native.AnyModifierDown(); }

        public void HighResolutionTimer(bool on)
        {
            if (on) Native.timeBeginPeriod(1);
            else Native.timeEndPeriod(1);
        }

        public void SendKey(int vk, int scan, bool extended, bool keyUp) { Native.SendKey(vk, scan, extended, keyUp); }
        public void SendUnicode(char c, bool keyUp) { Native.SendUnicode(c, keyUp); }
        public int ScanCode(int vk) { return (int)Native.MapVirtualKey((uint)vk, 0); }
        public void SendMouse(int x, int y, uint flags, int data) { Native.SendMouse(x, y, flags, data); }
        public void SendMouseButton(uint flags, int data) { Native.SendMouseButton(flags, data); }
        public int ScreenColor(int x, int y) { return Native.GetScreenColor(x, y); }

        public IntPtr FindWindow(WindowRef w) { ExpireCaches(); return Native.FindWindowFor(w, pidNames); }
        // 不比程式名稱：Sandboxie 裡的程式常常是另一個檔名（例如 app2.exe）；比視窗類別，類別不同再比標題（見 Native.SameWindowKind）
        public bool SameKind(IntPtr h, WindowRef w) { return Native.SameWindowKind(h, w); }
        public string DescribeWindow(IntPtr h) { string t = Native.GetTitle(h); string p = Native.GetProcessName(h, pidNames); string s = t == "" ? p : p + L.T("「", " \"") + t + L.T("」", "\""); return s + L.T("，類別 ", ", class ") + Native.GetClass(h); }
        public bool WindowAlive(IntPtr h) { return Native.IsWindow(h) && Native.IsWindowVisible(h); }

        public bool RestoreIfMinimized(IntPtr h)
        {
            if (!Native.IsIconic(h)) return false;
            Native.ShowWindow(h, Native.SW_RESTORE);
            return true;
        }

        public bool ClientToScreen(IntPtr h, ref Native.POINT p) { return Native.ClientToScreen(h, ref p); }

        public bool IsTopAt(IntPtr h, Native.POINT p)
        {
            IntPtr at = Native.WindowFromPoint(p);
            if (at == IntPtr.Zero) return false;
            return Native.GetAncestor(at, Native.GA_ROOT) == h;
        }

        public void BringToFront(IntPtr h) { Native.ForceForeground(h); }

        public string WindowAtDescription(Native.POINT p)
        {
            IntPtr cover = Native.GetAncestor(Native.WindowFromPoint(p), Native.GA_ROOT);
            if (cover == IntPtr.Zero) return L.T("（未知視窗）", "(unknown window)");
            return (Native.GetProcessName(cover, pidNames) + " " + Native.GetTitle(cover)).Trim();
        }
    }
}
