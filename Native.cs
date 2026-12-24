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
    // Win32 API
    // ------------------------------------------------------------------

    internal static class Native
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;

        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;

        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MBUTTONUP = 0x0208;
        public const int WM_MOUSEWHEEL = 0x020A;
        public const int WM_XBUTTONDOWN = 0x020B;
        public const int WM_XBUTTONUP = 0x020C;
        public const int WM_MOUSEHWHEEL = 0x020E;

        public const uint LLKHF_EXTENDED = 0x01;
        public const uint GA_ROOT = 2;
        public const int SW_RESTORE = 9;
        public const int SW_MAXIMIZE = 3;
        public const int SW_MINIMIZE = 6;
        const int DWMWA_CLOAKED = 14;

        const uint INPUT_MOUSE = 0;
        const uint INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        const uint KEYEVENTF_KEYUP = 0x0002;

        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_XDOWN = 0x0080;
        public const uint MOUSEEVENTF_XUP = 0x0100;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_HWHEEL = 0x1000;
        public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        const int SM_XVIRTUALSCREEN = 76;
        const int SM_YVIRTUALSCREEN = 77;
        const int SM_CXVIRTUALSCREEN = 78;
        const int SM_CYVIRTUALSCREEN = 79;

        // 本程式送出的輸入都帶這個標記，錄製時用來辨識並略過
        // （不用 LLKHF_INJECTED 判斷，因為 TeamViewer / AnyDesk 等遠端軟體的輸入也算 injected）
        public static readonly IntPtr MagicExtraInfo = new IntPtr(0x4D43524F);

        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vKey);

        // ---------- 防多開：程式之間互相通知 ----------

        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        public const int ASFW_ANY = -1;
        public static readonly int WM_SHOWME = (int)RegisterWindowMessage("MacroRecorder_ShowWindow_7F3A9C2E");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll")]
        static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);

        // ---------- 讀螢幕顏色 ----------

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        static extern uint GetPixel(IntPtr hdc, int x, int y);

        // 傳回 0xRRGGBB；讀不到（例如在螢幕外）傳回 -1
        public static int GetScreenColor(int x, int y)
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return -1;
            uint c;
            try { c = GetPixel(dc, x, y); }
            finally { ReleaseDC(IntPtr.Zero, dc); }
            if (c == 0xFFFFFFFF) return -1;
            int r = (int)(c & 0xFF);
            int g = (int)((c >> 8) & 0xFF);
            int b = (int)((c >> 16) & 0xFF);
            return (r << 16) | (g << 8) | b;
        }

        // ---------- 插入動作：抓取位置用 ----------

        public const int VK_ESCAPE = 0x1B;
        const int GWL_EXSTYLE = -20;
        const int WS_EX_TRANSPARENT = 0x20;
        const int WS_EX_LAYERED = 0x80000;

        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        // ---------- 系統管理員權限 ----------

        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        const uint TOKEN_QUERY = 0x0008;
        const int TokenElevation = 20;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

        // 1 = 以系統管理員身分執行（或我們沒有權限查它的權限，多半也是），0 = 不是，-1 = 不知道
        // 注意：有反外掛保護的遊戲也可能拒絕查詢而得到 1，所以只用來提醒，不用來擋
        public static int ProcessElevation(uint pid)
        {
            if (pid == 0) return -1;
            IntPtr hp = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5 ? 1 : -1;     // 5 = 拒絕存取（受保護的程式）：當成比我們高的權限
            try
            {
                IntPtr ht;
                if (!OpenProcessToken(hp, TOKEN_QUERY, out ht))
                    return Marshal.GetLastWin32Error() == 5 ? 1 : -1;     // 5 = 拒絕存取
                try
                {
                    int elevated, len;
                    if (!GetTokenInformation(ht, TokenElevation, out elevated, 4, out len)) return -1;
                    return elevated != 0 ? 1 : 0;
                }
                finally
                {
                    CloseHandle(ht);
                }
            }
            finally
            {
                CloseHandle(hp);
            }
        }

        static int selfElevation = -2;

        public static bool SelfElevated
        {
            get
            {
                if (selfElevation == -2) selfElevation = ProcessElevation((uint)Process.GetCurrentProcess().Id);
                return selfElevation == 1;
            }
        }

        public static IntPtr ForegroundWindow()
        {
            return GetForegroundWindow();
        }

        public static uint GetPid(IntPtr h)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            return pid;
        }

        // 讓視窗滑鼠可穿透（WindowFromPoint 也會略過它）
        public static void SetClickThrough(IntPtr h, bool on)
        {
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            int want = on ? (ex | WS_EX_TRANSPARENT | WS_EX_LAYERED) : (ex & ~WS_EX_TRANSPARENT);
            if (want != ex) SetWindowLong(h, GWL_EXSTYLE, want);
        }

        // 依 Z 順序找出該點最上層、不屬於 excludePid 的可見視窗
        public static IntPtr TopWindowAt(POINT pt, uint excludePid)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return true;
                if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0) return true;
                if (GetPid(h) == excludePid) return true;
                RECT r;
                GetWindowRect(h, out r);
                if (pt.X < r.Left || pt.X >= r.Right || pt.Y < r.Top || pt.Y >= r.Bottom) return true;
                found = h;
                return false;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return found;
        }

        public static void AllowMessage(IntPtr hwnd, int message)
        {
            if (message == 0) return;
            try { ChangeWindowMessageFilterEx(hwnd, (uint)message, 1, IntPtr.Zero); }   // 1 = MSGFLT_ALLOW
            catch { }
        }

        public const int VK_SHIFT = 0x10;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12;
        public const int VK_LWIN = 0x5B;
        public const int VK_RWIN = 0x5C;

        // 實體按鍵目前是否按著
        public static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public static bool AnyModifierDown()
        {
            return IsKeyDown(VK_SHIFT) || IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU)
                || IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint uPeriod);

        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        // 讓座標一律用實體像素，避免縮放 125% / 150% 時點錯位置
        public static void EnableDpiAwareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return;   // Per-Monitor V2（Win10 1703+）
            }
            catch { }
            try { SetProcessDPIAware(); }
            catch { }
        }

        // ---------- 視窗資訊 ----------

        public static string GetClass(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetTitle(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string ProcessNameOf(uint pid)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                    return p.ProcessName;
            }
            catch
            {
                return "";
            }
        }

        // cache 可以是 null
        public static string GetProcessName(IntPtr h, Dictionary<uint, string> cache)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == 0) return "";
            string name;
            if (cache != null && cache.TryGetValue(pid, out name)) return name;
            name = ProcessNameOf(pid);
            if (cache != null) cache[pid] = name;
            return name;
        }

        // 視窗看得到：可見、沒有被隱藏（其他虛擬桌面、背景 UWP），而且有大小
        static bool IsUsable(IntPtr h)
        {
            if (!IsWindowVisible(h) || IsCloaked(h)) return false;
            RECT r = GetNormalRect(h);
            return r.Right > r.Left && r.Bottom > r.Top;
        }

        static bool IsCloaked(IntPtr h)
        {
            try
            {
                int v;
                return DwmGetWindowAttribute(h, DWMWA_CLOAKED, out v, 4) == 0 && v != 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool SameKind(IntPtr h, WindowRef w, Dictionary<uint, string> pidNames)
        {
            return GetClass(h) == w.ClassName
                && string.Equals(GetProcessName(h, pidNames), w.Process, StringComparison.OrdinalIgnoreCase);
        }

        // 播放時綁定前景視窗：這個視窗算不算 w 的同一種視窗。不比程式名稱（Sandboxie 裡的程式檔名可能不同）。
        //   1. 視窗類別相同；或
        //   2. 標題相符：去掉 Sandboxie 加在標題的 [#] 之後，包含錄製時的標題
        public static bool SameWindowKind(IntPtr h, WindowRef w)
        {
            string want = StripBoxMarks(w.Title);
            bool titleOk = want.Length >= 2 && StripBoxMarks(GetTitle(h)).IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0;
            if (w.ClassName != "" && GetClass(h) == w.ClassName)
            {
                if (!IsSharedClass(w.ClassName)) return true;
                // 很多程式共用的視窗類別（Chrome / Edge / VS Code / Discord 都是 Chrome_WidgetWin_1）：
                // 光是類別相同不夠，還要標題相符或同一個程式，免得綁到別的程式的視窗亂點
                return titleOk || string.Equals(GetProcessName(h, null), w.Process, StringComparison.OrdinalIgnoreCase);
            }
            return titleOk;
        }

        // 不同程式常常共用的視窗類別
        static bool IsSharedClass(string cls)
        {
            if (cls.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) || cls.EndsWith("QWindowIcon", StringComparison.Ordinal)) return true;
            switch (cls)
            {
                case "ApplicationFrameWindow":
                case "Windows.UI.Core.CoreWindow":
                case "UnityWndClass":
                case "SDL_app":
                case "GLFW30":
                case "MozillaWindowClass":
                case "CabinetWClass":
                    return true;
            }
            return false;
        }

        // Sandboxie 會在標題前後加上 [沙盒名稱]：去掉方括號和裡面的字
        static string StripBoxMarks(string title)
        {
            return System.Text.RegularExpressions.Regex.Replace(title ?? "", @"\[[^\]]*\]", "").Trim();
        }

        // 視窗的一般位置與大小（最小化時取還原後的大小）
        public static RECT GetNormalRect(IntPtr h)
        {
            RECT r = new RECT();
            if (IsIconic(h))
            {
                WINDOWPLACEMENT wp = new WINDOWPLACEMENT();
                wp.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
                if (GetWindowPlacement(h, ref wp)) return wp.rcNormalPosition;
            }
            GetWindowRect(h, out r);
            return r;
        }

        // 找回錄製時的那個視窗
        public static IntPtr FindWindowFor(WindowRef w, Dictionary<uint, string> pidNames)
        {
            // 1. 錄製時的視窗還開著
            // 32 位元（build.bat 編的）放不下超出 int 範圍的值：略過，改用下面的比對
            if (w.Hwnd != 0 && (IntPtr.Size == 8 || (w.Hwnd >= int.MinValue && w.Hwnd <= int.MaxValue)))
            {
                IntPtr same = new IntPtr(w.Hwnd);
                if (IsWindow(same) && IsUsable(same) && SameKind(same, w, pidNames))
                    return same;
            }

            // 2. 同程式、同類別的視窗中挑最像的：
            //    標題相同優先，其次比大小（權重高，因為視窗常被移動但很少改大小），再比位置
            IntPtr best = IntPtr.Zero;
            long bestScore = long.MaxValue;
            EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                if (!IsUsable(h) || !SameKind(h, w, pidNames)) return true;
                long score = 0;
                if (w.Width > 0)
                {
                    RECT r = GetNormalRect(h);
                    score = (Math.Abs((r.Right - r.Left) - w.Width) + Math.Abs((r.Bottom - r.Top) - w.Height)) * 10L
                          + Math.Abs(r.Left - w.Left) + Math.Abs(r.Top - w.Top);
                }
                if (GetTitle(h) != w.Title) score += 1000000000L;
                if (score < bestScore)       // 分數相同時保留 Z 順序較上層的
                {
                    bestScore = score;
                    best = h;
                }
                return true;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return best;
        }

        // 和 FindWindowFor 一樣，但標題要包含 titlePart（"" = 不限）
        public static IntPtr FindWindowTitled(WindowRef w, string titlePart, Dictionary<uint, string> pidNames)
        {
            if (string.IsNullOrEmpty(titlePart)) return FindWindowFor(w, pidNames);
            IntPtr best = IntPtr.Zero;
            EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                if (!IsUsable(h) || !SameKind(h, w, pidNames)) return true;
                if (GetTitle(h).IndexOf(titlePart, StringComparison.OrdinalIgnoreCase) < 0) return true;
                best = h;          // Z 順序最上層的那一個
                return false;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return best;
        }

        // 目前看得到、有標題的最上層視窗（選視窗用；不含本程式）
        public static List<IntPtr> TopWindows()
        {
            List<IntPtr> r = new List<IntPtr>();
            uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindowsProc cb = delegate(IntPtr h, IntPtr l)
            {
                if (IsUsable(h) && GetTitle(h) != "" && GetPid(h) != me && GetWindow(h, GW_OWNER) == IntPtr.Zero) r.Add(h);
                return true;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return r;
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        const uint GW_OWNER = 4;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);

        [DllImport("user32.dll")]
        static extern bool IsZoomed(IntPtr hWnd);

        // 切換視窗：0 叫到前景 / 1 最大化 / 2 設定位置大小 / 3 最小化
        public static bool SetWindowState(IntPtr h, int mode, int x, int y, int w, int hh)
        {
            if (h == IntPtr.Zero || !IsWindow(h)) return false;
            switch (mode)
            {
                case ActivateMode.Maximize:
                    ShowWindow(h, SW_MAXIMIZE);
                    ForceForeground(h);
                    return true;
                case ActivateMode.Move:
                    if (IsIconic(h) || IsZoomed(h)) ShowWindow(h, SW_RESTORE);
                    bool ok = w > 0 && hh > 0 && MoveWindow(h, x, y, w, hh, true);
                    ForceForeground(h);
                    return ok;
                case ActivateMode.Minimize:
                    return ShowWindow(h, SW_MINIMIZE);
                default:
                    if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
                    ForceForeground(h);
                    return true;
            }
        }

        // Windows 限制背景程式搶前景，先暫時接上前景視窗的輸入佇列再切換
        public static void ForceForeground(IntPtr h)
        {
            IntPtr fg = GetForegroundWindow();
            uint dummy;
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out dummy) : 0;
            uint myThread = GetCurrentThreadId();
            bool attached = false;
            if (fgThread != 0 && fgThread != myThread)
                attached = AttachThreadInput(myThread, fgThread, true);
            BringWindowToTop(h);
            SetForegroundWindow(h);
            if (attached)
                AttachThreadInput(myThread, fgThread, false);
        }

        public static bool IsExtendedKey(Keys k)
        {
            switch (k)
            {
                case Keys.Insert: case Keys.Delete: case Keys.Home: case Keys.End:
                case Keys.PageUp: case Keys.PageDown:
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                case Keys.RControlKey: case Keys.RMenu:
                case Keys.LWin: case Keys.RWin: case Keys.Apps:
                case Keys.Divide: case Keys.NumLock: case Keys.PrintScreen:
                    return true;
            }
            return false;
        }

        // ---------- 送出輸入 ----------

        // 緊急放開：滑鼠鍵和 Ctrl / Shift / Alt / Win（程式要結束、播放執行緒來不及收尾時用），不會丟出例外
        public static void ReleaseStuckInput()
        {
            try
            {
                // 只放開真的按著的：沒按著也送「右鍵放開」可能跳出右鍵選單
                if (IsKeyDown(0x01)) SendMouseButton(MOUSEEVENTF_LEFTUP, 0);
                if (IsKeyDown(0x02)) SendMouseButton(MOUSEEVENTF_RIGHTUP, 0);
                if (IsKeyDown(0x04)) SendMouseButton(MOUSEEVENTF_MIDDLEUP, 0);
                if (IsKeyDown(0x05)) SendMouseButton(MOUSEEVENTF_XUP, 1);
                if (IsKeyDown(0x06)) SendMouseButton(MOUSEEVENTF_XUP, 2);
                foreach (int vk in new int[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
                    if (IsKeyDown(vk)) SendKey(vk, 0, vk == 0xA3 || vk == 0xA5 || vk == 0x5B || vk == 0x5C, true);
            }
            catch { }
        }

        // 送不出去的次數（例如被 Windows 擋掉：系統管理員程式、UAC、安全畫面）。播放時取走並記進紀錄
        static int sendFailures;

        public static int TakeSendFailures()
        {
            return System.Threading.Interlocked.Exchange(ref sendFailures, 0);
        }

        static void Send(INPUT input)
        {
            if (SendInput(1, new INPUT[] { input }, Marshal.SizeOf(typeof(INPUT))) == 0)
                System.Threading.Interlocked.Increment(ref sendFailures);
        }

        public static void SendKey(int vk, int scan, bool extended, bool keyUp)
        {
            // VK_PACKET（觸控鍵盤、Emoji 選單打的字）：掃描碼其實是那個字
            if (vk == 0xE7 && scan > 0) { SendUnicode((char)scan, keyUp); return; }
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u.ki.wVk = (ushort)vk;
            input.u.ki.wScan = (ushort)scan;
            input.u.ki.dwFlags = (extended ? KEYEVENTF_EXTENDEDKEY : 0) | (keyUp ? KEYEVENTF_KEYUP : 0);
            input.u.ki.dwExtraInfo = MagicExtraInfo;
            Send(input);
        }

        // x, y 為螢幕實體像素座標，換算成 SendInput 要的 0~65535 虛擬桌面座標（支援多螢幕）
        public static void SendMouse(int x, int y, uint flags, int data)
        {
            int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int width = Math.Max(2, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            int height = Math.Max(2, GetSystemMetrics(SM_CYVIRTUALSCREEN));

            INPUT input = new INPUT();
            input.type = INPUT_MOUSE;
            input.u.mi.dx = (int)Math.Round((x - left) * 65535.0 / (width - 1));
            input.u.mi.dy = (int)Math.Round((y - top) * 65535.0 / (height - 1));
            // data：滾輪是刻度；側鍵直接放 XBUTTON1 = 1 / XBUTTON2 = 2（SendInput 的 mouseData 不是放在高位字元）。
            // 放在高位字元的是錄製時收到的 MSLLHOOKSTRUCT.mouseData 和 WM_XBUTTONDOWN 的 wParam，錄製時已經取出來存成 1 / 2
            input.u.mi.mouseData = unchecked((uint)data);
            input.u.mi.dwFlags = flags;
            input.u.mi.dwExtraInfo = MagicExtraInfo;
            Send(input);
        }

        // 送出一個 Unicode 字元（不經過輸入法與鍵盤配置）
        public static void SendUnicode(char c, bool keyUp)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u.ki.wVk = 0;
            input.u.ki.wScan = c;
            input.u.ki.dwFlags = 0x0004 | (keyUp ? KEYEVENTF_KEYUP : 0);   // KEYEVENTF_UNICODE
            input.u.ki.dwExtraInfo = MagicExtraInfo;
            Send(input);
        }

        // 在目前游標位置按/放按鍵（不移動）
        public static void SendMouseButton(uint flags, int data)
        {
            INPUT input = new INPUT();
            input.type = INPUT_MOUSE;
            input.u.mi.mouseData = unchecked((uint)data);
            input.u.mi.dwFlags = flags;
            input.u.mi.dwExtraInfo = MagicExtraInfo;
            Send(input);
        }
    }
}
