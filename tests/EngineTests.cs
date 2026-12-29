// 播放引擎的自動測試：用假的 Windows（FakeHost）執行巨集，檢查送出的按鍵、滑鼠與流程跳轉。
// 執行方法：雙擊上一層的 run_tests.bat。這個檔案不會編進 MacroRecorder.exe。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using MacroRecorder;

namespace MacroRecorderTests
{
    // 假的 Windows：記下送出的每個輸入，螢幕顏色與視窗由測試決定
    class FakeHost : IPlaybackHost
    {
        public List<string> Log = new List<string>();
        public int ColorReads;
        // 螢幕鎖定：(第幾次檢查) → 原因（"" = 沒鎖定）
        public Func<int, string> Lock = n => "";
        public int LockChecks;
        public string InputBlocked() { LockChecks++; return Lock(LockChecks); }
        // 視窗動作：Present(第幾次找) → 視窗在不在；null = 看 WindowExists
        public Func<int, bool> Present = null;
        public int PresentChecks;
        public string LastTitlePart = "";
        public string StartError = "";
        public string StartProgram(string file, string args) { Log.Add("RUN:" + file + "|" + args); return StartError; }
        public IntPtr FindWindowTitled(WindowRef w, string titlePart)
        {
            LastTitlePart = titlePart;
            PresentChecks++;
            bool on = Present != null ? Present(PresentChecks) : WindowExists;
            return on ? new IntPtr(42) : IntPtr.Zero;
        }
        public bool SetWindowState(IntPtr h, int mode, int x, int y, int w, int hh) { Log.Add("WIN:" + mode + ":" + x + "," + y + "," + w + "," + hh); return true; }
        public IntPtr Fg = IntPtr.Zero;
        public IntPtr ForegroundWindow() { return Fg; }
        public List<string> PausedAt = new List<string>();
        public void Paused(string line, string info, int why) { if (line != "") PausedAt.Add(why + ":" + line); }
        public int Dpi;     // 0 = 讀不到
        public int DpiAt(int x, int y) { return Dpi; }
        public Func<int, int, int, int> Color = (x, y, n) => 0;   // (x, y, 第幾次讀) → 顏色
        public bool WindowExists = true;
        public bool Top = true;
        public int BringToFrontCalls;
        public int OffX = 100, OffY = 200;

        public void Status(string text) { }
        public bool AnyModifierDown() { return false; }
        public void HighResolutionTimer(bool on) { }
        public void SendKey(int vk, int scan, bool extended, bool keyUp) { Log.Add("K" + vk + (keyUp ? "u" : "d")); OnKey(vk, keyUp); }
        public void SendUnicode(char c, bool keyUp) { Log.Add("U" + c + (keyUp ? "u" : "d")); if (BlockChar == c) blockedSends++; }
        // 送不出去：輸入這個字時當作被 Windows 擋掉
        public char BlockChar = '\0';
        int blockedSends;
        public int TakeSendFailures() { int f = blockedSends; blockedSends = 0; return f; }
        public int ScanCode(int vk) { return 0; }
        // 假的螢幕：找圖用
        public int ScreenW = 400, ScreenH = 300;
        public int[] Screen = new int[400 * 300];
        public Func<int, int[]> ScreenAt;          // (第幾次截圖) → 畫面；null = 一直用 Screen
        public int Captures;
        public int ClientW = 120, ClientH = 60;
        public int[] CaptureScreen(int x, int y, int w, int h)
        {
            Captures++;
            int[] scr = ScreenAt != null ? ScreenAt(Captures) : Screen;
            int[] r = new int[w * h];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    int sx = x + i, sy = y + j;
                    if (sx >= 0 && sy >= 0 && sx < ScreenW && sy < ScreenH) r[j * w + i] = scr[sy * ScreenW + sx];
                }
            return r;
        }
        public bool VirtualScreen(out int x, out int y, out int w, out int h) { x = 0; y = 0; w = ScreenW; h = ScreenH; return true; }
        public bool ClientSize(IntPtr window, out int w, out int h) { w = ClientW; h = ClientH; return true; }

        public int CurX, CurY;                     // 假的游標位置：跟著 SendMouse 移動
        public Native.POINT CursorPosition() { Native.POINT p = new Native.POINT(); p.X = CurX; p.Y = CurY; return p; }
        public bool AwayPoint(int x, int y, int w, int h, out int px, out int py)
        {
            px = py = 0;
            int[] xs = { 8, ScreenW - 8, 8, ScreenW - 8 }, ys = { 8, 8, ScreenH - 8, ScreenH - 8 };
            long best = -1;
            bool bestOut = false;
            for (int i = 0; i < 4; i++)
            {
                bool outside = !(xs[i] >= x && xs[i] < x + w && ys[i] >= y && ys[i] < y + h);
                long dx = xs[i] - (x + w / 2), dy = ys[i] - (y + h / 2);
                long d = dx * dx + dy * dy;
                if ((outside && !bestOut) || (outside == bestOut && d > best)) { best = d; bestOut = outside; px = xs[i]; py = ys[i]; }
            }
            return true;
        }
        public void SendMouse(int x, int y, uint flags, int data)
        {
            CurX = x; CurY = y;
            Log.Add("M" + x + "," + y + ":" + Btn(flags) + (data != 0 ? ":" + data : ""));
            if (OnMouse != null) OnMouse(Btn(flags));
        }
        public Action<string> OnMouse;
        public void SendMouseButton(uint flags, int data)
        {
            Log.Add("B:" + Btn(flags) + (data != 0 ? ":" + data : ""));
        }
        static string Btn(uint f)
        {
            f &= ~0xC001u;   // 去掉 MOVE / ABSOLUTE / VIRTUALDESK
            switch (f)
            {
                case 0: return "move";
                case 0x2: return "LD";
                case 0x4: return "LU";
                case 0x8: return "RD";
                case 0x10: return "RU";
                case 0x20: return "MD";
                case 0x40: return "MU";
                case 0x80: return "XD";
                case 0x100: return "XU";
                case 0x800: return "wheel";
                case 0x1000: return "hwheel";
            }
            return f.ToString("X");
        }
        public int ScreenColor(int x, int y) { ColorReads++; return Color(x, y, ColorReads); }
        public IntPtr FindWindow(WindowRef w) { return WindowExists ? new IntPtr(42) : IntPtr.Zero; }
        public bool WindowAlive(IntPtr h) { return WindowExists; }
        public bool RestoreIfMinimized(IntPtr h) { return false; }
        public IntPtr LastWin = IntPtr.Zero;                // 最後一次換算座標用的視窗
        public bool ClientToScreen(IntPtr h, ref Native.POINT p) { LastWin = h; p.X += OffX; p.Y += OffY; return true; }
        public bool SameKindResult = true;                 // 播放時綁定前景視窗：前景視窗算不算同程式、同類別
        public bool SameKind(IntPtr h, WindowRef w) { return SameKindResult; }
        public string DescribeWindow(IntPtr h) { return "fg.exe「前景」"; }
        public Func<Native.POINT, bool> TopAt;     // 依位置決定最上層是不是目標視窗；null = 看 Top
        public bool IsTopAt(IntPtr h, Native.POINT p) { return TopAt != null ? TopAt(p) : Top; }
        public void BringToFront(IntPtr h) { BringToFrontCalls++; }
        public string WindowAtDescription(Native.POINT p) { return "other.exe 遮住的視窗"; }
        public string ElevatedTarget = "";                 // 假裝這個程式是系統管理員身分
        public List<string> Warnings = new List<string>();
        public string ElevatedTargetAt(Native.POINT p, int mode) { return ElevatedTarget; }
        public void Warn(string text) { Warnings.Add(text); }
        public List<string> ImportantWarnings = new List<string>();   // 走 WarnImportant（安靜模式也要通知）的提醒
        public void WarnImportant(string text) { Warnings.Add(text); ImportantWarnings.Add(text); }
        public List<string> LogLines = new List<string>();
        public void WriteLog(string text) { LogLines.Add(text); }
        public Func<KeyboardInfo> Kb = () => null;
        public int ImeReads;                  // 問了幾次輸入法（readIme = true）
        public KeyboardInfo Keyboard(bool readIme)
        {
            KeyboardInfo k = Kb();
            if (k == null || readIme) { if (readIme) ImeReads++; return k; }
            // 不問輸入法：輸入法的部分不知道
            k = k.Clone();
            k.Ime = -1; k.Open = false; k.Conversion = 0; k.FullShape = false; k.ImeRead = false;
            return k;
        }

        // 假的輸入法：ImeWin 是前景視窗目前的輸入法狀態
        public KeyboardInfo ImeWin;
        public bool ImeIgnoresConversion;     // 只能開關，不能換模式
        public bool ImeIgnoresAll;            // 完全不理
        public bool WindowClosed;
        public List<string> SetImeCalls = new List<string>();
        public Action<int, bool> OnKey = (vk, up) => { };
        public int LangId = 0x0404;           // 0x0404 繁體中文（注音）、0x0804 簡體中文（拼音）
        public void UseFakeIme(bool open, int conversion, int langId = 0x0404)
        {
            LangId = langId;
            ImeWin = new KeyboardInfo();
            ImeWin.Process = "notepad";
            ImeWin.Language = "zh-TW";
            ImeWin.Window = new IntPtr(77);
            ImeWin.Open = open;
            ImeWin.Conversion = conversion;
            ImeWin.Layout = ZhLayout;
            ImeWin.ImeRead = true;
            Classify();
            Kb = () => ImeWin.Clone();
        }
        void Classify()
        {
            if (ImeWin.Layout != ZhLayout)
            {
                ImeWin.Language = "en-US";
                ImeWin.Ime = -1;
                ImeWin.FullShape = false;
                return;
            }
            ImeWin.Language = LangId == 0x0804 ? "zh-CN" : "zh-TW";
            ImeWin.Ime = KeyboardInfo.Classify(ImeWin.Open, ImeWin.Conversion, LangId);
            ImeWin.FullShape = ImeWin.Ime >= 2 && (ImeWin.Conversion & 8) != 0;
        }
        public const long ZhLayout = 0x04040404;
        public long EnglishLayoutValue;          // 0 = 沒有安裝英文鍵盤
        public List<string> LayoutCalls = new List<string>();
        public long EnglishLayout() { return EnglishLayoutValue; }
        public bool SetLayout(IntPtr window, long layout)
        {
            LayoutCalls.Add(layout == ZhLayout ? "zh" : "en");
            if (ImeWin == null) return false;
            ImeWin.Layout = layout;
            Classify();
            return true;
        }
        public KeyboardInfo ImeStateOf(IntPtr window)
        {
            if (WindowClosed || ImeWin == null || window != ImeWin.Window) return null;
            return ImeWin.Clone();
        }
        public bool SetIme(IntPtr window, int open, int conversion)
        {
            SetImeCalls.Add(open + "/" + conversion);
            if (ImeIgnoresAll || ImeWin == null) return false;
            if (ImeWin.Layout != ZhLayout) return true;     // 英文鍵盤沒有輸入法
            if (open >= 0) ImeWin.Open = open == 1;
            if (conversion >= 0 && !ImeIgnoresConversion) ImeWin.Conversion = conversion;
            Classify();
            return true;
        }
        public void SetNative()
        {
            ImeWin.Open = true;
            ImeWin.Conversion |= 1;
            Classify();
        }
        public int LogCount(string part)
        {
            int n = 0;
            foreach (string l in LogLines) if (l.Contains(part)) n++;
            return n;
        }

        public string Typed()
        {
            StringBuilder sb = new StringBuilder();
            foreach (string s in Log) if (s.StartsWith("U") && s.EndsWith("d")) sb.Append(s[1]);
            return sb.ToString();
        }
    }

    static class TestMain
    {
        const int Red = 0xFF0000;
        static int pass, fail;

        static MacroEvent Ev(EventType t, int delay = 0)
        {
            MacroEvent e = new MacroEvent();
            e.Type = t;
            e.Delay = delay;
            return e;
        }
        static MacroEvent Key(EventType t, int vk) { MacroEvent e = Ev(t); e.Vk = vk; return e; }
        static MacroEvent Type(string s) { MacroEvent e = Ev(EventType.TypeText); e.Text = s; return e; }
        static MacroEvent Click(EventType t, int x, int y) { MacroEvent e = Ev(t); e.X = x; e.Y = y; return e; }
        static MacroEvent Cond(EventType t, bool negate = false, int vk = 0)
        {
            MacroEvent e = Ev(t); e.X = 1; e.Y = 1; e.Data = Red; e.Scan = 10; e.Flags = negate ? 1 : 0; e.Vk = vk; return e;
        }
        static MacroEvent Loop(int count) { MacroEvent e = Ev(EventType.Loop); e.Param = count; return e; }

        // 找圖用：雜訊畫面、從畫面切一塊當樣本、把樣本貼到畫面上
        static int[] Noise(int w, int h, int seed)
        {
            Random r = new Random(seed);
            int[] a = new int[w * h];
            for (int i = 0; i < a.Length; i++) a[i] = r.Next(0x1000000);
            return a;
        }
        static ImageTemplate Crop(int[] scr, int sw, int x, int y, int w, int h)
        {
            ImageTemplate t = new ImageTemplate();
            t.W = w; t.H = h; t.Px = new int[w * h];
            for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) t.Px[j * w + i] = scr[(y + j) * sw + x + i];
            return t;
        }
        static int[] Paste(int[] scr, int sw, ImageTemplate t, int x, int y)
        {
            int[] c = (int[])scr.Clone();
            for (int j = 0; j < t.H; j++) for (int i = 0; i < t.W; i++) c[(y + j) * sw + x + i] = t.Px[j * t.W + i];
            return c;
        }
        // 找圖的動作：範圍 (rx, ry, rw, rh)；rw = 0 表示整個螢幕 / 視窗
        static MacroEvent Img(EventType t, ImageTemplate tpl, int rx, int ry, int rw, int rh, int win = -1)
        {
            MacroEvent e = Ev(t);
            ImageSpec sp = new ImageSpec();
            sp.RegionW = rw; sp.RegionH = rh; sp.TplW = tpl.W; sp.TplH = tpl.H; sp.Base64 = tpl.ToBase64();
            e.Text = sp.ToText();
            e.Scan = 0;
            e.Win = win;
            if (win >= 0) { e.RelX = rx; e.RelY = ry; } else { e.X = rx; e.Y = ry; }
            return e;
        }

        static PlayResult Run(FakeHost h, List<MacroEvent> ev, int loops = 1, double speed = 1, int findWaitMs = 200,
                              Dictionary<int, WindowRef> wins = null, bool verbose = false, bool imeAuto = false,
                              int randomPct = 0, Random rng = null, int jitter = 0, bool human = false,
                              List<KeyValuePair<string, long>> startCounters = null, bool bindFg = false, int fgAtStart = 77, int bindCountdownMs = 0, bool moveAway = false, ICollection<string> elevWarned = null)
        {
            FlowInfo flow;
            string err = MacroFlow.Analyze(ev, out flow);
            if (err != "") throw new Exception("結構錯誤：" + err);
            PlayJob job = new PlayJob();
            job.Label = "#T";
            job.Macro = ev.ToArray();
            job.Flow = flow;
            job.Windows = wins ?? new Dictionary<int, WindowRef>();
            job.Loops = loops;
            job.Speed = speed;
            job.FindWaitMs = findWaitMs;
            job.VerboseLog = verbose;
            job.ImeAutoEnglish = imeAuto;
            job.RandomPct = randomPct;
            job.Rng = rng;
            job.ClickJitter = jitter;
            job.HumanMove = human;
            job.MoveAway = moveAway;
            job.ElevatedWarned = elevWarned;
            job.StartCounters = startCounters;
            job.BindForeground = bindFg;
            job.ForegroundAtStart = new IntPtr(fgAtStart);
            job.BindCountdownMs = bindCountdownMs;
            return new Player(h).Run(job);
        }

        // 12 格巨集（測試呼叫巨集用）
        static MacroSlot[] Slots()
        {
            MacroSlot[] a = new MacroSlot[12];
            for (int i = 0; i < 12; i++) { a[i] = new MacroSlot(); a[i].Number = i + 1; }
            return a;
        }
        static MacroEvent Call(int slot) { MacroEvent e = Ev(EventType.CallMacro); e.Param = slot; return e; }
        static MacroEvent Off(MacroEvent e) { e.Disabled = true; return e; }

        // 照播放前整理好的計畫播放（和主程式一樣帶入行號與開始位置）
        static PlayResult RunPlan(FakeHost h, PlayPlan plan, int loops = 1, bool verbose = false, int findWaitMs = 200)
        {
            PlayJob job = new PlayJob();
            job.Label = "#T";
            job.Macro = plan.Events.ToArray();
            job.Flow = plan.Flow;
            job.Windows = plan.Windows;
            job.Lines = plan.Lines.ToArray();
            job.StartPc = plan.StartPc;
            job.Loops = loops;
            job.FindWaitMs = findWaitMs;
            job.VerboseLog = verbose;
            return new Player(h).Run(job);
        }

        // 螢幕鎖定測試用：輪詢 10 毫秒、解鎖後等 50 毫秒
        static PlayResult RunLock(FakeHost h, List<MacroEvent> ev, bool pause)
        {
            FlowInfo flow;
            string err = MacroFlow.Analyze(ev, out flow);
            if (err != "") throw new Exception("結構錯誤：" + err);
            PlayJob job = new PlayJob();
            job.Label = "#T";
            job.Macro = ev.ToArray();
            job.Flow = flow;
            job.Windows = new Dictionary<int, WindowRef>();
            job.LockPause = pause;
            job.LockPollMs = 10;
            job.ResumeDelayMs = 50;
            return new Player(h).Run(job);
        }

        static void Check(string name, bool ok, string detail = "")
        {
            if (ok) pass++; else fail++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (ok || detail == "" ? "" : "  → " + detail));
        }

        static string J(List<string> l) { return string.Join(" ", l); }

        // 加參數 en 就用英文介面跑一次，檢查英文字串的格式沒有問題
        static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            L.En = args.Length > 0 && args[0] == "en";
            Console.WriteLine(L.En ? "Language: English" : "語言：中文");
            FakeHost h; PlayResult r;

            // 1. 基本：按鍵與螢幕座標點擊
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65),
                Click(EventType.LeftDown, 10, 20), Click(EventType.LeftUp, 10, 20) });
            Check("基本按鍵與點擊", J(h.Log) == "K65d K65u M10,20:LD M10,20:LU" && r.Error == "" && r.Rounds == 1, J(h.Log));

            // 2. 以視窗為基準的座標
            h = new FakeHost();
            Dictionary<int, WindowRef> wins = new Dictionary<int, WindowRef>();
            WindowRef w = new WindowRef(); w.Id = 0; w.Process = "notepad"; w.ClassName = "Notepad"; wins[0] = w;
            MacroEvent c = Click(EventType.LeftDown, 999, 999); c.Win = 0; c.RelX = 5; c.RelY = 6;
            r = Run(h, new List<MacroEvent> { c }, wins: wins);
            Check("視窗座標換算", h.Log.Contains("M105,206:LD") && r.Error == "", J(h.Log));

            // 2b. 播放時綁定前景視窗：座標換算用前景視窗，不用錄製時找到的那個（FindWindow 會給 42）
            h = new FakeHost();
            c = Click(EventType.LeftDown, 999, 999); c.Win = 0; c.RelX = 5; c.RelY = 6;
            r = Run(h, new List<MacroEvent> { c }, wins: wins, bindFg: true);
            Check("綁定前景視窗：用前景視窗換算座標", h.Log.Contains("M105,206:LD") && h.LastWin == new IntPtr(77) && r.Error == "", J(h.Log) + " win=" + h.LastWin);
            h = new FakeHost(); h.SameKindResult = false;
            r = Run(h, new List<MacroEvent> { c, Type("x") }, wins: wins, bindFg: true);
            Check("綁定前景視窗：前景不是目標視窗就不播放", r.Error != "" && h.Log.Count == 0 && r.Rounds == 0, r.Error + " " + J(h.Log));
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Type("z") }, bindFg: true);
            Check("綁定前景視窗：巨集沒有視窗動作就照常播放", r.Error == "" && h.Typed() == "z", r.Error);

            // 2c. 綁定前倒數：倒數結束時最前面的視窗（55）優先，不用按下播放時記下的（77）
            h = new FakeHost(); h.Fg = new IntPtr(55);
            c = Click(EventType.LeftDown, 999, 999); c.Win = 0; c.RelX = 5; c.RelY = 6;
            Stopwatch cdWatch = Stopwatch.StartNew();
            r = Run(h, new List<MacroEvent> { c }, wins: wins, bindFg: true, bindCountdownMs: 300);
            Check("綁定前倒數：用倒數結束時最前面的視窗", h.LastWin == new IntPtr(55) && r.Error == "" && cdWatch.ElapsedMilliseconds >= 280, "win=" + h.LastWin + " ms=" + cdWatch.ElapsedMilliseconds + " " + r.Error);

            // 6. 讀檔的錯誤訊息：說明第幾欄、欄位名稱、看到什麼
            string parseErr = "";
            try { MacroEvent.FromLine("abc\tKeyDown\t0\t0\t65\t0\t0\t0"); } catch (FormatException fmtEx) { parseErr = fmtEx.Message; }
            Check("讀檔錯誤：說明第幾欄與欄位名稱", parseErr.Contains("Delay") && parseErr.Contains("abc") && parseErr.Contains(L.T("第 1 欄", "Field 1")), parseErr);
            parseErr = "";
            try { MacroEvent.FromLine("0\tNoSuchAction\t0\t0\t65\t0\t0\t0"); } catch (FormatException fmtEx) { parseErr = fmtEx.Message; }
            Check("讀檔錯誤：不認得的動作類型", parseErr.Contains("NoSuchAction") && parseErr.Contains("Type"), parseErr);
            parseErr = "";
            try { MacroEvent.FromLine("0\tKeyDown\t0\t99999999999\t65\t0\t0\t0"); } catch (FormatException fmtEx) { parseErr = fmtEx.Message; }
            Check("讀檔錯誤：數字太大", parseErr.Contains("Y") && parseErr.Contains(L.T("第 4 欄", "Field 4")), parseErr);
            Check("讀檔：動作類型不分大小寫", MacroEvent.FromLine("0\tkeydown\t0\t0\t65\t0\t0\t0").Type == EventType.KeyDown);

            // 1. 巨集裡的「執行程式」動作清單（載入別人的巨集前提醒用）
            MacroSlot progSlot = new MacroSlot();
            MacroEvent runProg1 = Ev(EventType.RunProgram); runProg1.Text = "calc.exe|/x";
            MacroEvent runProg2 = Ev(EventType.RunProgram); runProg2.Text = "https://example.com";
            progSlot.Events.Add(Key(EventType.KeyDown, 65)); progSlot.Events.Add(runProg1); progSlot.Events.Add(runProg2);
            List<string> progList = progSlot.ProgramTargets();
            progSlot.Events.Add(runProg1.Clone());      // 重複的只列一次
            progList = progSlot.ProgramTargets();
            Check("執行程式清單", progList.Count == 2 && progList[0] == "calc.exe /x" && progList[1] == "https://example.com" && new MacroSlot().ProgramTargets().Count == 0, string.Join(";", progList.ToArray()));

            // 中鍵、側鍵、滾輪、水平滾輪
            h = new FakeHost();
            MacroEvent xd = Click(EventType.XDown, 10, 20); xd.Vk = 2;
            MacroEvent xu = Click(EventType.XUp, 10, 20); xu.Vk = 2;
            MacroEvent vwh = Click(EventType.Wheel, 10, 20); vwh.Data = 120;
            MacroEvent hw = Click(EventType.HWheel, 10, 20); hw.Data = -120;
            r = Run(h, new List<MacroEvent> { Click(EventType.MiddleDown, 10, 20), Click(EventType.MiddleUp, 10, 20), xd, xu, vwh, hw });
            Check("中鍵、側鍵、滾輪、水平滾輪", r.Error == "" && J(h.Log) == "M10,20:MD M10,20:MU M10,20:XD:2 M10,20:XU:2 M10,20:wheel:120 M10,20:hwheel:-120", J(h.Log));

            // 3. 目前游標位置：不移動滑鼠
            h = new FakeHost();
            MacroEvent d = Ev(EventType.LeftDown); d.Win = MacroEvent.AtCursor;
            MacroEvent u = Ev(EventType.LeftUp); u.Win = MacroEvent.AtCursor;
            r = Run(h, new List<MacroEvent> { d, u });
            Check("目前游標位置點擊", J(h.Log) == "B:LD B:LU", J(h.Log));

            // 4. 固定次數迴圈
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(3), Type("a"), Ev(EventType.EndLoop) });
            Check("固定 3 次迴圈", h.Typed() == "aaa", h.Typed());

            // 5. 巢狀迴圈 2 × 3
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(2), Type("A"), Loop(3), Type("b"), Ev(EventType.EndLoop), Ev(EventType.EndLoop) });
            Check("巢狀迴圈 2×3", h.Typed() == "AbbbAbbb", h.Typed());

            // 6. 無限迴圈 + 如果 + 跳出迴圈：第 4 次讀到紅色時跳出
            h = new FakeHost();
            h.Color = (x, y, n) => n >= 4 ? Red : 0;
            r = Run(h, new List<MacroEvent> { Loop(0), Type("x"), Cond(EventType.If), Ev(EventType.Break), Ev(EventType.EndIf),
                Ev(EventType.EndLoop), Type("!") });
            Check("無限迴圈中跳出", h.Typed() == "xxxx!" && r.Error == "", h.Typed());

            // 7. 如果 / 否則
            h = new FakeHost();
            h.Color = (x, y, n) => Red;
            r = Run(h, new List<MacroEvent> { Cond(EventType.If), Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf), Type(".") });
            Check("如果成立走前段", h.Typed() == "T.", h.Typed());
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Cond(EventType.If), Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf), Type(".") });
            Check("如果不成立走否則", h.Typed() == "F.", h.Typed());
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Cond(EventType.If), Type("T"), Ev(EventType.EndIf), Type(".") });
            Check("如果不成立且沒有否則", h.Typed() == ".", h.Typed());
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Cond(EventType.If, negate: true), Type("N"), Ev(EventType.EndIf) });
            Check("如果不是這個顏色（反向）", h.Typed() == "N", h.Typed());

            // 8. 直到條件成立才停：第 3 次檢查才是紅色 → 跑 2 圈
            h = new FakeHost();
            h.Color = (x, y, n) => n >= 3 ? Red : 0;
            MacroEvent until = Cond(EventType.Loop, vk: 1);
            r = Run(h, new List<MacroEvent> { until, Type("u"), Ev(EventType.EndLoop) });
            Check("直到條件成立才停", h.Typed() == "uu", h.Typed());

            // 9. 條件成立時重複：前 2 次是紅色 → 跑 2 圈
            h = new FakeHost();
            h.Color = (x, y, n) => n <= 2 ? Red : 0;
            MacroEvent wh = Cond(EventType.Loop, vk: 2);
            r = Run(h, new List<MacroEvent> { wh, Type("w"), Ev(EventType.EndLoop) });
            Check("條件成立時重複", h.Typed() == "ww", h.Typed());

            // 10. 等待顏色：第 3 次讀到就繼續
            h = new FakeHost();
            h.Color = (x, y, n) => n >= 3 ? Red : 0;
            MacroEvent wc = Cond(EventType.WaitColor); wc.Param = 2000;
            r = Run(h, new List<MacroEvent> { wc, Type("ok") });
            Check("等待顏色出現", h.Typed() == "ok" && r.Error == "" && h.ColorReads == 3, h.Typed() + " reads=" + h.ColorReads);

            // 11. 等待顏色逾時：停止
            h = new FakeHost();
            wc = Cond(EventType.WaitColor); wc.Param = 200; wc.Vk = 0;
            r = Run(h, new List<MacroEvent> { wc, Type("no") });
            Check("等待逾時就停止", h.Typed() == "" && r.Error.Contains(L.T("等了 200 毫秒", "Waited 200 ms")), r.Error);

            // 12. 等待顏色逾時：繼續
            h = new FakeHost();
            wc = Cond(EventType.WaitColor); wc.Param = 200; wc.Vk = 1;
            r = Run(h, new List<MacroEvent> { wc, Type("go") });
            Check("等待逾時就繼續", h.Typed() == "go" && r.Error == "", r.Error);

            // 13. 等待顏色消失（反向）
            h = new FakeHost();
            h.Color = (x, y, n) => n <= 2 ? Red : 0;
            wc = Cond(EventType.WaitColor, negate: true); wc.Param = 2000;
            r = Run(h, new List<MacroEvent> { wc, Type("gone") });
            Check("等待顏色消失", h.Typed() == "gone" && h.ColorReads == 3, "reads=" + h.ColorReads);

            // 14. 重複輪數
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Type("r") }, loops: 3);
            Check("重複 3 輪", h.Typed() == "rrr" && r.Rounds == 3, h.Typed());

            // 15. 中途停止：放開還按著的鍵
            h = new FakeHost();
            Player p = null;
            FakeHost hh = h;
            MacroEvent longWait = Ev(EventType.Wait); longWait.Data = 5000;
            List<MacroEvent> evs = new List<MacroEvent> { Key(EventType.KeyDown, 17), Click(EventType.LeftDown, 1, 1), longWait,
                Key(EventType.KeyUp, 17) };
            FlowInfo fi; MacroFlow.Analyze(evs, out fi);
            PlayJob job = new PlayJob(); job.Macro = evs.ToArray(); job.Flow = fi; job.Windows = new Dictionary<int, WindowRef>();
            p = new Player(hh);
            Stopwatch sw = Stopwatch.StartNew();
            Thread t = new Thread(() => { Thread.Sleep(150); p.Stop(); });
            t.Start();
            r = p.Run(job);
            Check("中途停止並放開按鍵", r.Cancelled && sw.ElapsedMilliseconds < 1000 && h.Log.Contains("K17u") && h.Log.Contains("B:LU"),
                J(h.Log) + " ms=" + sw.ElapsedMilliseconds);

            // 16. 找不到視窗：點擊停止並說明
            h = new FakeHost(); h.WindowExists = false;
            c = Click(EventType.LeftDown, 1, 1); c.Win = 0;
            r = Run(h, new List<MacroEvent> { c, Type("x") }, wins: wins);
            Check("找不到視窗就停止", r.Error.Contains(L.T("找不到視窗", "Window not found")) && h.Typed() == "", r.Error);

            // 17. 找不到視窗：滑鼠移動改用螢幕座標、不中斷
            h = new FakeHost(); h.WindowExists = false;
            MacroEvent mv = Click(EventType.MouseMove, 7, 8); mv.Win = 0;
            r = Run(h, new List<MacroEvent> { mv, Type("y") }, wins: wins);
            Check("滑鼠移動找不到視窗時用螢幕座標", h.Log.Contains("M7,8:move") && h.Typed() == "y" && r.Error == "", J(h.Log));

            // 18. 被擋住：先嘗試切到最上層，還是擋住就停止
            h = new FakeHost(); h.Top = false;
            c = Click(EventType.LeftDown, 1, 1); c.Win = 0;
            r = Run(h, new List<MacroEvent> { c }, wins: wins);
            Check("被擋住就停止", r.Error.Contains(L.T("擋住", "is covered")) && h.BringToFrontCalls == 1, r.Error);

            // 19. 速度倍率影響延遲，但不影響「等待」
            h = new FakeHost();
            sw = Stopwatch.StartNew();
            r = Run(h, new List<MacroEvent> { Type("a"), Ev(EventType.Comment, 400) }, speed: 2);
            long fast = sw.ElapsedMilliseconds;
            MacroEvent fixedWait = Ev(EventType.Wait); fixedWait.Data = 300;
            sw = Stopwatch.StartNew();
            r = Run(h, new List<MacroEvent> { fixedWait }, speed: 2);
            long waited = sw.ElapsedMilliseconds;
            Check("速度 2 倍：延遲 400 → 約 200 ms", fast >= 180 && fast < 320, fast + " ms");
            Check("等待 300 不受速度影響", waited >= 290 && waited < 420, waited + " ms");

            // 20. 輸入文字：換行按 Enter、Tab 按 Tab
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Type("a\nb\tc") });
            Check("輸入文字的換行與 Tab", J(h.Log) == "Uad Uau K13d K13u Ubd Ubu K9d K9u Ucd Ucu", J(h.Log));

            // 21. 顏色容差
            Check("容差內算同色", MacroEvent.ColorsClose(0xFF0000, 0xF00A0A, 15) && !MacroEvent.ColorsClose(0xFF0000, 0xF00A0A, 14));

            // 22. 迴圈後再進入同一個迴圈（外層第二圈）計數會重設
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(2), Loop(2), Type("z"), Ev(EventType.EndLoop), Type("|"), Ev(EventType.EndLoop) });
            Check("內層迴圈每次重新計數", h.Typed() == "zz|zz|", h.Typed());

            // 23. 跳出內層迴圈只離開內層
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(2), Loop(0), Type("i"), Ev(EventType.Break), Ev(EventType.EndLoop), Type("o"),
                Ev(EventType.EndLoop) });
            Check("跳出只離開最內層迴圈", h.Typed() == "ioio", h.Typed());

            // ---------- 系統管理員程式：只提醒一次，不中斷播放 ----------
            h = new FakeHost(); h.ElevatedTarget = "terminal";
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 1, 1), Click(EventType.LeftUp, 1, 1),
                Click(EventType.LeftDown, 2, 2), Key(EventType.KeyDown, 65), Type("x") });
            Check("系統管理員程式提醒一次、照常播放", h.Warnings.Count == 1 && h.Warnings[0].Contains("terminal")
                && r.Error == "" && h.Typed() == "x", h.Warnings.Count + " " + r.Error);
            Check("系統管理員程式的提醒走 WarnImportant（安靜模式也要通知）", h.ImportantWarnings.Count == 1, h.ImportantWarnings.Count.ToString());
            h = new FakeHost(); h.ElevatedTarget = "terminal";
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 1, 1), Type("x") }, elevWarned: new List<string> { "TERMINAL" });
            Check("播放前已經提醒過的系統管理員程式，播放中不再提醒第二次", h.Warnings.Count == 0 && r.Error == "", h.Warnings.Count + " " + r.Error);
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 1, 1), Type("y") });
            Check("一般程式不提醒", h.Warnings.Count == 0);

            // ---------- 自動備份與還原 ----------
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mr_recovery_test_" + Guid.NewGuid().ToString("N"));
            MacroSlot src = new MacroSlot(); src.Number = 3; src.File = @"C:\macros\login.mcr"; src.Loops = 0; src.Dirty = true;
            src.Events.Add(Key(EventType.KeyDown, 65)); src.Events.Add(Type("hello\nworld"));
            WindowRef rw = new WindowRef(); rw.Id = 0; rw.Process = "notepad"; rw.ClassName = "Notepad"; src.Windows.Add(rw);
            MacroEvent wc2 = Click(EventType.LeftDown, 5, 5); wc2.Win = 0; src.Events.Add(wc2);
            Recovery.Write(dir, src, src.ToText());
            List<RecoveryEntry> found = Recovery.Find(dir);
            Check("找到備份", found.Count == 1 && found[0].Slot == 3 && found[0].OriginalFile == src.File && found[0].SavedAt != "",
                found.Count.ToString());
            MacroSlot dst = new MacroSlot(); dst.Number = 3;
            string rerr;
            bool ok2 = Recovery.Restore(dst, found[0], out rerr);
            Check("還原內容一致", ok2 && dst.Events.Count == 3 && dst.Events[1].Text == "hello\nworld" && dst.Windows.Count == 1
                && dst.File == src.File && dst.Dirty && dst.Loops == 0 && dst.ToText() == src.ToText(), rerr);
            Recovery.Delete(dir, 3);
            Check("刪除備份", Recovery.Find(dir).Count == 0);
            Recovery.Write(dir, src, src.ToText());
            src.Number = 7; Recovery.Write(dir, src, src.ToText());
            Recovery.DeleteAll(dir);
            Check("全部刪除", Recovery.Find(dir).Count == 0);
            try { System.IO.Directory.Delete(dir, true); } catch { }

            // ---------- 熱鍵 ----------
            Keys csF9 = Keys.Control | Keys.Shift | Keys.F9;
            Check("熱鍵比對：Ctrl+Shift+F9", HotkeyUtil.Matches(csF9, (int)Keys.F9, true, true, false));
            Check("熱鍵比對：少按 Shift 不算", !HotkeyUtil.Matches(csF9, (int)Keys.F9, true, false, false));
            Check("熱鍵比對：多按 Alt 不算", !HotkeyUtil.Matches(csF9, (int)Keys.F9, true, true, true));
            Check("熱鍵比對：單獨 F11", HotkeyUtil.Matches(Keys.F11, (int)Keys.F11, false, false, false)
                && !HotkeyUtil.Matches(Keys.F11, (int)Keys.F11, true, false, false));
            Check("熱鍵文字", HotkeyUtil.Text(csF9) == "Ctrl+Shift+F9" && HotkeyUtil.Text(Keys.Control | Keys.D1) == "Ctrl+1"
                && HotkeyUtil.Text(Keys.Alt | Keys.Pause) == "Alt+Pause", HotkeyUtil.Text(csF9));
            Check("預設熱鍵合法", HotkeyUtil.Validate(HotkeyUtil.DefaultRecord, HotkeyUtil.DefaultPlay, HotkeyUtil.DefaultStop) == "");
            Check("舊的 F9 / F10 / F11 也可以設", HotkeyUtil.Validate(Keys.F9, Keys.F10, Keys.F11) == "");
            Check("和 Ctrl+Alt+F5 衝突", HotkeyUtil.Validate(Keys.Control | Keys.Alt | Keys.F5, Keys.F10, Keys.F11) != "");
            Check("單獨字母不行", HotkeyUtil.Validate(Keys.A, Keys.F10, Keys.F11) != "");
            Check("Shift+字母不行", HotkeyUtil.Validate(Keys.Shift | Keys.A, Keys.F10, Keys.F11) != "");
            Check("Ctrl+字母可以", HotkeyUtil.Validate(Keys.Control | Keys.R, Keys.F10, Keys.F11) == "");
            Check("重複不行", HotkeyUtil.Validate(Keys.F9, Keys.F9, Keys.F11) != "");
            Check("只有修飾鍵不行", HotkeyUtil.Validate(Keys.Control | Keys.ControlKey, Keys.F10, Keys.F11) != "");

            // ---------- 錄製結尾的 Ctrl / Shift ----------
            List<MacroEvent> rec = new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65),
                Key(EventType.KeyDown, 0xA2), Key(EventType.KeyDown, 0xA2), Key(EventType.KeyDown, 0xA0) };
            int removed = HotkeyUtil.TrimTrailingModifierDowns(rec, 0);
            Check("去掉結尾按住的 Ctrl / Shift", removed == 3 && rec.Count == 2);
            rec = new List<MacroEvent> { Key(EventType.KeyDown, 0xA2), Key(EventType.KeyDown, 65), Key(EventType.KeyDown, 0xA2) };
            removed = HotkeyUtil.TrimTrailingModifierDowns(rec, 0);
            Check("只去掉最後面的，中間的 Ctrl 保留", removed == 1 && rec.Count == 2 && rec[0].Vk == 0xA2);
            rec = new List<MacroEvent> { Key(EventType.KeyDown, 0xA2), Key(EventType.KeyDown, 0xA0) };
            removed = HotkeyUtil.TrimTrailingModifierDowns(rec, 1);
            Check("接著錄製時不動到原本的部分", removed == 1 && rec.Count == 1);

            rec = new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyDown, 0xA2), Click(EventType.MouseMove, 5, 6), Key(EventType.KeyDown, 0xA0) };
            removed = HotkeyUtil.TrimTrailingModifierDowns(rec, 0);
            Check("按停止鍵前滑鼠抖了一下：Ctrl / Shift 還是會去掉，滑鼠移動保留", removed == 2 && rec.Count == 2 && rec[1].Type == EventType.MouseMove, removed + "/" + rec.Count);

            // ---------- 播放紀錄 ----------
            string finished = L.T("輪完成", "finished in");
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65), Click(EventType.LeftDown, 1, 2) });
            Check("一般紀錄：開始與結束", h.LogLines.Count >= 3 && h.LogLines[0].StartsWith("==========")
                && h.LogLines[h.LogLines.Count - 1].StartsWith("==========") && h.LogCount(finished) == 1, string.Join(" / ", h.LogLines));
            Check("一般紀錄：不記每個動作", h.LogCount("#1") == 0 && h.LogCount("#3") == 0, string.Join(" / ", h.LogLines));

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65), Click(EventType.LeftDown, 1, 2) }, verbose: true);
            Check("詳細紀錄：每個動作一行", h.LogCount("#1  ") == 1 && h.LogCount("#2  ") == 1 && h.LogCount("#3  ") == 1, string.Join(" / ", h.LogLines));

            // 出錯時列出最後幾個動作
            h = new FakeHost();
            h.WindowExists = false;
            MacroEvent lost = Click(EventType.LeftDown, 1, 1); lost.Win = 0;
            r = Run(h, new List<MacroEvent> { Type("ab"), Key(EventType.KeyDown, 13), Key(EventType.KeyUp, 13), lost }, findWaitMs: 0, wins: wins);
            string trailLine = h.LogLines.Find(l => l.Contains("\n"));
            Check("出錯時列出前面的動作", r.Error != "" && trailLine != null && trailLine.Split('\n').Length == 4 && h.LogCount(r.Error) == 1,
                string.Join(" / ", h.LogLines));

            // 前 10 輪每輪都記，之後每 100 輪記一次
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Type("a") }, loops: 150);
            Check("每輪紀錄：150 輪記 11 行", r.Rounds == 150 && h.LogCount(finished) == 11, h.LogCount(finished).ToString());
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Type("a") }, loops: 20);
            Check("每輪紀錄：20 輪每輪都記", r.Rounds == 20 && h.LogCount(finished) == 20 && h.LogCount(L.T("每 100 輪", "every 100th")) == 0,
                h.LogCount(finished).ToString());
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Type("a") }, loops: 100);
            Check("每輪紀錄：100 輪每輪都記", r.Rounds == 100 && h.LogCount(finished) == 100, h.LogCount(finished).ToString());

            // 迴圈裡的註解：一般紀錄每輪只記一次，詳細紀錄每圈都記
            MacroEvent note = Ev(EventType.Comment); note.Text = "check-point";
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(5), note, Ev(EventType.EndLoop) }, loops: 2);
            Check("註解：一般紀錄每輪一次", h.LogCount("check-point") == 2, h.LogCount("check-point").ToString());
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(5), note, Ev(EventType.EndLoop) }, loops: 2, verbose: true);
            Check("註解：詳細紀錄每圈都記", h.LogCount("check-point") == 10, h.LogCount("check-point").ToString());

            // 等待顏色真的有等：記下等了多久
            h = new FakeHost();
            h.Color = (x, y, n) => n >= 4 ? Red : 0;
            r = Run(h, new List<MacroEvent> { Cond(EventType.WaitColor) });
            Check("等待顏色：記下等了多久", h.LogCount(L.T("成立，等了", "met after")) == 1, string.Join(" / ", h.LogLines));
            h = new FakeHost();
            h.Color = (x, y, n) => Red;
            r = Run(h, new List<MacroEvent> { Cond(EventType.WaitColor) });
            Check("等待顏色：馬上成立不記", h.LogCount(L.T("成立，等了", "met after")) == 0, string.Join(" / ", h.LogLines));

            // 系統管理員提醒也寫進紀錄
            h = new FakeHost();
            h.ElevatedTarget = "adminapp";
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65) });
            Check("提醒寫進紀錄", h.Warnings.Count == 1 && h.LogCount("adminapp") == 1, string.Join(" / ", h.LogLines));

            // ---------- 輸入法 ----------
            KeyboardInfo zh = new KeyboardInfo(); zh.Process = "notepad"; zh.Language = "zh-TW"; zh.Ime = 2;
            KeyboardInfo abc = new KeyboardInfo(); abc.Process = "notepad"; abc.Language = "zh-TW"; abc.Ime = 1;
            h = new FakeHost();
            h.Kb = () => zh;
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65), Key(EventType.KeyDown, 66), Key(EventType.KeyUp, 66) });
            Check("中文模式按字母：提醒一次", h.Warnings.Count == 1 && h.Warnings[0].Contains("notepad"), h.Warnings.Count.ToString());
            h = new FakeHost();
            h.Kb = () => abc;
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65) });
            Check("英數模式不提醒", h.Warnings.Count == 0);
            h = new FakeHost();
            h.Kb = () => zh;
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 0xA2), Key(EventType.KeyDown, 67), Key(EventType.KeyUp, 67), Key(EventType.KeyUp, 0xA2) });
            Check("Ctrl+C 是快捷鍵，不提醒", h.Warnings.Count == 0);
            h = new FakeHost();
            h.Kb = () => zh;
            r = Run(h, new List<MacroEvent> { Type("abc"), Key(EventType.KeyDown, 0x70), Key(EventType.KeyUp, 0x70) });
            Check("輸入文字和 F1 不提醒", h.Warnings.Count == 0);

            // ---------- 少問輸入法：連續打字時沿用剛問到的狀態 ----------
            {
                Func<string, List<MacroEvent>> letters = delegate(string word)
                {
                    List<MacroEvent> l = new List<MacroEvent>();
                    foreach (char ch in word)
                    {
                        if (ch == '^') { l.Add(Key(EventType.KeyDown, 0xA0)); l.Add(Key(EventType.KeyUp, 0xA0)); continue; }     // Shift 按一下
                        if (ch == '~') { MacroEvent wt1 = Ev(EventType.Wait); wt1.Data = 1100; l.Add(wt1); continue; }                   // 等 1.1 秒
                        l.Add(Key(EventType.KeyDown, ch)); l.Add(Key(EventType.KeyUp, ch));
                    }
                    return l;
                };
                h = new FakeHost();
                h.UseFakeIme(true, 0);           // 注音、英數模式
                r = Run(h, letters("ABCDEFGHIJKLMNOPQRST"), imeAuto: true);
                Check("少問輸入法：連續打 20 個字只問開始時 1 次 + 前 3 個字", r.Error == "" && h.ImeReads == 1 + Player.ImeStableReads
                    && h.Warnings.Count == 0 && h.SetImeCalls.Count == 0, h.ImeReads.ToString());

                h = new FakeHost();
                h.UseFakeIme(true, 0);
                r = Run(h, letters("ABCDE^FGH"), imeAuto: true);
                Check("少問輸入法：按了 Shift（可能切換中英）之後重新問", h.ImeReads == 1 + Player.ImeStableReads * 2, h.ImeReads.ToString());

                // 沒按任何切換鍵，輸入法卻自己變成中文：1 秒內沿用舊的結果，超過 1 秒就重新問、切回英數
                h = new FakeHost();
                h.UseFakeIme(true, 0);
                h.OnKey = (vk, up) => { if (vk == 'E' && up) h.SetNative(); };
                r = Run(h, letters("ABCDEF~G"), imeAuto: true);
                Check("少問輸入法：超過 1 秒重新問", h.SetImeCalls.Count >= 1 && h.ImeWin.Ime == 2 && h.ImeReads == 1 + Player.ImeStableReads + 1,
                    h.ImeReads + " " + string.Join(" ", h.SetImeCalls));

                // 中文模式：每個字前都要切，不沿用
                h = new FakeHost();
                h.UseFakeIme(true, 1);
                h.OnKey = (vk, up) => { if (up) h.SetNative(); };      // 每打一個字就跳回中文（微軟拼音的情形）
                r = Run(h, letters("ABCDEFGH"), imeAuto: true);
                Check("少問輸入法：每次都跳回中文的視窗每個字都問、都切", h.ImeReads >= 1 + 8 && h.Typed() == "" && h.LogCount(L.T("輸入法自動切換", "IME")) >= 0,
                    h.ImeReads + " " + h.SetImeCalls.Count);

                // 暫停中使用者自己切成中文（不到 1 秒就繼續）：繼續後要重新問，不能沿用暫停前的結果
                {
                    List<MacroEvent> pz = letters("ABCDEF");
                    pz[10].Breakpoint = true;                      // 停在 F 按下之前
                    FlowInfo pzf; MacroFlow.Analyze(pz, out pzf);
                    PlayJob pzj = new PlayJob(); pzj.Label = "#T"; pzj.Macro = pz.ToArray(); pzj.Flow = pzf; pzj.Windows = new Dictionary<int, WindowRef>();
                    pzj.PauseResumeMs = 50; pzj.UseBreakpoints = true; pzj.ImeAutoEnglish = true;
                    h = new FakeHost();
                    h.UseFakeIme(true, 0);
                    Player pzp = new Player(h);
                    PlayResult pzr = null;
                    Thread pzt = new Thread(delegate() { pzr = pzp.Run(pzj); });
                    pzt.Start();
                    Thread.Sleep(200);
                    bool pzPaused = pzp.Paused;
                    h.SetNative();                                 // 使用者在暫停時切成中文
                    pzp.TogglePause();
                    pzt.Join(3000);
                    Check("少問輸入法：暫停後重新問（暫停中切了輸入法也抓得到）", pzPaused && pzr != null && pzr.Error == "" && h.SetImeCalls.Count >= 1,
                        pzPaused + " " + h.ImeReads + " " + string.Join(" ", h.SetImeCalls));
                }

                // 打字和 Enter 交錯：一般紀錄不會一直寫「鍵盤狀態改變」
                h = new FakeHost();
                h.UseFakeIme(true, 0);
                List<MacroEvent> mix = letters("AB");
                mix.Add(Key(EventType.KeyDown, 0x0D)); mix.Add(Key(EventType.KeyUp, 0x0D));
                mix.AddRange(letters("CD"));
                mix.Add(Key(EventType.KeyDown, 0x0D)); mix.Add(Key(EventType.KeyUp, 0x0D));
                mix.AddRange(letters("EF"));
                r = Run(h, mix, imeAuto: true);
                Check("少問輸入法：打字和 Enter 交錯不會記「鍵盤狀態改變」", h.LogCount(L.T("鍵盤狀態改變", "Keyboard changed")) == 0, string.Join(" / ", h.LogLines.ToArray()));

                // 統計記在詳細紀錄裡
                h = new FakeHost();
                h.UseFakeIme(true, 0);
                r = Run(h, letters("ABCDEFGH"), imeAuto: true, verbose: true);
                Check("少問輸入法：詳細紀錄寫出問了幾次、沿用幾次", h.LogCount(L.T("輸入法狀態：問了 3 次", "IME state: queried 3 times")) == 1
                    && h.LogCount(L.T("另外 5 個字沿用", "5 keystrokes reused")) == 1, string.Join(" / ", h.LogLines.ToArray()));
            }

            // 鍵盤狀態改變時記一行（一般紀錄）
            int kbCalls = 0;
            h = new FakeHost();
            h.Kb = () => { kbCalls++; return h.ImeReads <= 1 ? abc : zh; };    // 問過 2 次輸入法（開始時、第一個按鍵）之後變成中文模式
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 0x70), Key(EventType.KeyUp, 0x70),
                Key(EventType.KeyDown, 0x71), Key(EventType.KeyUp, 0x71), Key(EventType.KeyDown, 0x72), Key(EventType.KeyUp, 0x72) });
            string changed = L.T("鍵盤狀態改變", "Keyboard changed");
            Check("鍵盤狀態改變記一次", h.LogCount(changed) == 1 && h.LogCount("#3") == 1, string.Join(" / ", h.LogLines));

            // ---------- 輸入法自動切英數 ----------
            List<MacroEvent> typeAB = new List<MacroEvent> { Key(EventType.KeyDown, 65), Key(EventType.KeyUp, 65),
                Key(EventType.KeyDown, 66), Key(EventType.KeyUp, 66) };
            string switched = L.T("從中文切成", "from native mode to");
            h = new FakeHost();
            h.UseFakeIme(true, 1 | 8);     // 中文、全形
            r = Run(h, typeAB, imeAuto: true);
            Check("自動切英數：換模式（清掉全形）", h.SetImeCalls.Count >= 1 && h.SetImeCalls[0] == "-1/0" && h.Warnings.Count == 0
                && h.LogCount(switched) == 1, string.Join(" ", h.SetImeCalls) + " | " + string.Join(" / ", h.LogLines));
            Check("自動切英數：播完切回中文、全形", h.ImeWin.Open && h.ImeWin.Conversion == 9 && h.SetImeCalls[h.SetImeCalls.Count - 1] == "1/9",
                string.Join(" ", h.SetImeCalls));

            h = new FakeHost();
            h.UseFakeIme(true, 1);
            h.ImeIgnoresConversion = true;
            r = Run(h, typeAB, imeAuto: true);
            Check("換不了模式就關掉輸入法，播完再打開", h.SetImeCalls.Contains("0/-1") && h.Warnings.Count == 0
                && h.ImeWin.Open && h.ImeWin.Ime == 2, string.Join(" ", h.SetImeCalls));

            h = new FakeHost();
            h.UseFakeIme(true, 1);
            h.ImeIgnoresAll = true;
            r = Run(h, typeAB, imeAuto: true);
            Check("切換失敗：提醒一次", h.Warnings.Count == 1 && h.LogCount(switched) == 0, h.Warnings.Count.ToString());

            h = new FakeHost();
            h.UseFakeIme(true, 1);
            h.OnKey = (vk, up) => { if (vk == 65 && up) h.SetNative(); };    // 使用者在中間切回中文
            r = Run(h, typeAB, imeAuto: true);
            Check("中途又變中文：再切一次（紀錄只寫第一次＋總結），切回原本狀態只做一次", h.LogCount(switched) == 1
                && h.LogCount(L.T("又跳回中文 1 次", "native mode 1 time;")) == 1
                && h.SetImeCalls[h.SetImeCalls.Count - 1] == "1/1" && h.ImeWin.Ime == 2, string.Join(" ", h.SetImeCalls));

            h = new FakeHost();
            h.UseFakeIme(true, 1);
            h.OnKey = (vk, up) => { if (vk == 66 && up) h.SetNative(); };    // 最後自己切回中文了
            r = Run(h, typeAB, imeAuto: true);
            Check("已經是中文就不切回", h.SetImeCalls.Count == 1 && h.ImeWin.Ime == 2, string.Join(" ", h.SetImeCalls));

            h = new FakeHost();
            h.UseFakeIme(true, 1);
            h.OnKey = (vk, up) => { if (vk == 66 && up) h.WindowClosed = true; };
            r = Run(h, typeAB, imeAuto: true);
            Check("視窗關了就不切回", h.SetImeCalls.Count == 1 && h.Warnings.Count == 0, string.Join(" ", h.SetImeCalls));

            h = new FakeHost();
            h.UseFakeIme(true, 1);
            r = Run(h, new List<MacroEvent> { Key(EventType.KeyDown, 0xA2), Key(EventType.KeyDown, 67), Key(EventType.KeyUp, 67),
                Key(EventType.KeyUp, 0xA2), Key(EventType.KeyDown, 0x0D), Key(EventType.KeyUp, 0x0D) }, imeAuto: true);
            Check("快捷鍵、Enter 不切換", h.SetImeCalls.Count == 0, string.Join(" ", h.SetImeCalls));

            h = new FakeHost();
            h.UseFakeIme(true, 1);
            r = Run(h, typeAB);
            Check("關閉自動切換：不切，只提醒", h.SetImeCalls.Count == 0 && h.Warnings.Count == 1);

            h = new FakeHost();
            h.UseFakeIme(false, 0);
            r = Run(h, typeAB, imeAuto: true);
            Check("輸入法本來就關閉：不動它", h.SetImeCalls.Count == 0 && h.Warnings.Count == 0);

            // 微軟拼音：回報「關閉」，但轉換模式是中文（0x401），英文是 0x400
            h = new FakeHost();
            h.UseFakeIme(false, 0x401, 0x0804);
            r = Run(h, typeAB, imeAuto: true);
            Check("拼音：回報關閉但模式是中文，也會切換", h.SetImeCalls.Count >= 2 && h.SetImeCalls[0] == "-1/1024"
                && h.SetImeCalls[h.SetImeCalls.Count - 1] == "0/1025" && h.ImeWin.Ime == 3 && h.Warnings.Count == 0,
                string.Join(" ", h.SetImeCalls));

            h = new FakeHost();
            h.UseFakeIme(false, 0x400, 0x0804);
            r = Run(h, typeAB, imeAuto: true);
            Check("拼音英文模式（0x400）：不動它", h.SetImeCalls.Count == 0 && h.Warnings.Count == 0, string.Join(" ", h.SetImeCalls));
            h = new FakeHost();
            h.UseFakeIme(false, 0x401, 0x0404);
            r = Run(h, typeAB, imeAuto: true);
            Check("注音關閉時就算模式留著中文，也當作關閉", h.SetImeCalls.Count == 0 && h.Warnings.Count == 0, string.Join(" ", h.SetImeCalls));

            // 輸入法完全不理：改切到英文鍵盤，播完切回
            h = new FakeHost();
            h.UseFakeIme(true, 1);
            h.ImeIgnoresAll = true;
            h.EnglishLayoutValue = 0x04090409;
            r = Run(h, typeAB, imeAuto: true);
            Check("改用英文鍵盤，播完切回", string.Join(" ", h.LayoutCalls) == "en zh" && h.Warnings.Count == 0
                && h.ImeWin.Layout == FakeHost.ZhLayout && h.ImeWin.Ime == 2 && h.LogCount(switched) == 1,
                string.Join(" ", h.LayoutCalls) + " | " + string.Join(" / ", h.LogLines));

            // 改用英文鍵盤後，使用者自己切回中文鍵盤：不再動它
            h = new FakeHost();
            h.UseFakeIme(true, 1);
            h.ImeIgnoresAll = true;
            h.EnglishLayoutValue = 0x04090409;
            h.OnKey = (vk, up) => { if (vk == 66 && up) { h.ImeWin.Layout = FakeHost.ZhLayout; h.SetNative(); } };
            r = Run(h, typeAB, imeAuto: true);
            Check("使用者自己切回中文鍵盤", string.Join(" ", h.LayoutCalls) == "en" && h.Warnings.Count == 0,
                string.Join(" ", h.LayoutCalls));

            // 微軟拼音：每打一個字就跳回中文。一般紀錄只寫第一次切換＋最後總結，不寫「鍵盤狀態改變」
            List<MacroEvent> typeABCD = new List<MacroEvent>();
            foreach (int vk in new int[] { 65, 66, 67, 68 }) { typeABCD.Add(Key(EventType.KeyDown, vk)); typeABCD.Add(Key(EventType.KeyUp, vk)); }
            string kbChanged = L.T("鍵盤狀態改變", "Keyboard changed");
            h = new FakeHost();
            h.UseFakeIme(true, 0x401, 0x0804);
            h.OnKey = (vk, up) => { if (up) h.SetNative(); };
            r = Run(h, typeABCD, imeAuto: true);
            Check("拼音每字跳回中文：紀錄不洗版", h.LogCount(switched) == 1 && h.LogCount(kbChanged) == 0
                && h.LogCount(L.T("又跳回中文 3 次", "native mode 3 times")) == 1 && h.Warnings.Count == 0 && h.ImeWin.Ime == 2,
                string.Join(" / ", h.LogLines));
            h = new FakeHost();
            h.UseFakeIme(true, 0x401, 0x0804);
            h.OnKey = (vk, up) => { if (up) h.SetNative(); };
            r = Run(h, typeABCD, imeAuto: true, verbose: true);
            Check("拼音每字跳回中文：詳細紀錄每次都寫", h.LogCount(switched) == 4, h.LogCount(switched).ToString());

            // 播放中輸入語言被換掉（例如切模式時輸入法自己換成英文鍵盤）：先切回輸入語言，再設回中文
            h = new FakeHost();
            h.UseFakeIme(true, 0x401, 0x0804);
            h.OnKey = (vk, up) => { if (vk == 66 && up) h.SetLayout(IntPtr.Zero, 0x04090409); };
            r = Run(h, typeAB, imeAuto: true);
            Check("輸入語言被換掉：切回輸入語言與中文模式", string.Join(" ", h.LayoutCalls) == "en zh" && h.Warnings.Count == 0
                && h.ImeWin.Layout == FakeHost.ZhLayout && h.ImeWin.Ime == 2 && h.ImeWin.Conversion == 0x401,
                string.Join(" ", h.LayoutCalls) + " | " + string.Join(" ", h.SetImeCalls));

            // 每一步都寫進紀錄
            Check("切換步驟寫進紀錄", h.LogCount(L.T("切換輸入法：", "IME switch: ")) == 1, string.Join(" / ", h.LogLines));

            // .mcr 的 S 行第 6 欄
            string mcr = Path.Combine(Path.GetTempPath(), "mr_ime_test_" + Process.GetCurrentProcess().Id + ".mcr");
            MacroSlot ms = new MacroSlot();
            ms.Events.Add(Key(EventType.KeyDown, 65));
            ms.ImeAuto = false;
            ms.Save(mcr);
            MacroSlot ms2 = new MacroSlot();
            ms2.Load(mcr);
            bool offKept = !ms2.ImeAuto;
            File.WriteAllText(mcr, "S\t1\t1\t0\t5\n0\tKeyDown\t0\t0\t65\t0\t0\t0\t-1\t0\t0\t\t0\n");
            ms2.Load(mcr);
            Check("ImeAuto 存檔讀檔；舊檔案預設開啟", offKept && ms2.ImeAuto && ms2.Events.Count == 1);
            File.Delete(mcr);

            // ---------- 計數 ----------
            Func<string, int, int, MacroEvent> Cnt = (name, op, val) => { MacroEvent ce = Ev(EventType.Counter); ce.Text = name; ce.Vk = op; ce.Param = val; return ce; };
            // 抽獎：10 次，第 1、3、5、7、9 次讀到紅色算中獎（每次讀一次顏色）
            h = new FakeHost();
            h.Color = (x, y, n) => n % 2 == 1 ? Red : 0;
            r = Run(h, new List<MacroEvent> { Loop(10), Cond(EventType.If), Cnt("中獎", 0, 1), Ev(EventType.Else), Cnt("沒中", 0, 1),
                Ev(EventType.EndIf), Ev(EventType.EndLoop) });
            string expectSum = L.T("中獎 5、沒中 5（合計 10：中獎 50.0%、沒中 50.0%）", "中獎 5, 沒中 5 (total 10: 中獎 50.0%, 沒中 50.0%)");
            Check("計數：中獎 / 沒中與比例", r.Counters == expectSum && h.LogCount(expectSum) == 1, r.Counters);

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(3), Cnt("沒中", 0, 1), Ev(EventType.EndLoop), Cnt("x", 2, 0), Cnt("中獎", 0, 0) });
            Check("計數：一次都沒加到的也列出（0）", r.Counters.StartsWith(L.T("沒中 3、x 0、中獎 0", "沒中 3, x 0, 中獎 0")), r.Counters);

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Cnt("n", 2, 10), Cnt("n", 1, 3), Cnt("n", 0, 2), Cnt("", 3, 0) });
            Check("計數：設為、減、加，寫進紀錄", r.Counters == "n 9" && h.LogCount(L.T("計數：n 9", "Counters: n 9")) == 1, r.Counters + " | " + string.Join(" / ", h.LogLines));

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(3), Cnt("次數", 0, 1), Type("#{次數:000} {次數}{不存在} "), Ev(EventType.EndLoop) });
            Check("計數：輸入文字帶入 {名稱}、補零，沒有的照原樣", h.Typed() == "#001 1{不存在} #002 2{不存在} #003 3{不存在} ", h.Typed());

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Type("{a}") });
            Check("沒有計數時：輸入文字照原樣、沒有計數結果", h.Typed() == "{a}" && r.Counters == "" && h.LogCount(L.T("計數結果", "Counter results")) == 0);

            MacroEvent cev = MacroEvent.FromLine(Cnt("中獎", 1, 7).ToLine());
            Check("計數：存檔讀檔", cev.Type == EventType.Counter && cev.Text == "中獎" && cev.Vk == 1 && cev.Param == 7
                && cev.Detail() == L.T("中獎 減 7", "中獎 minus 7"), cev.Detail());

            // ---------- 計數當條件 ----------
            Func<EventType, string, int, long, MacroEvent> CntCond = (ty, name, op, val) => { MacroEvent ce = Ev(ty); ce.Text = MacroEvent.CounterCondText(name, op, val); return ce; };
            // 迴圈直到 中獎 ≥ 3：第 1、3、5 次讀到紅色算中獎 → 跑 5 圈就停
            h = new FakeHost();
            h.Color = (x, y, n) => n % 2 == 1 ? Red : 0;
            MacroEvent untilWin = CntCond(EventType.Loop, "中獎", 3, 3); untilWin.Vk = 1;
            r = Run(h, new List<MacroEvent> { untilWin, Cond(EventType.If), Cnt("中獎", 0, 1), Ev(EventType.Else), Cnt("沒中", 0, 1),
                Ev(EventType.EndIf), Ev(EventType.EndLoop), Type("!") });
            Check("迴圈直到 中獎 ≥ 3：抽到第 3 次中獎就停", r.Error == "" && h.Typed() == "!" && h.ColorReads == 5
                && r.Counters.StartsWith(L.T("中獎 3、沒中 2", "中獎 3, 沒中 2")), r.Counters + " reads " + h.ColorReads);

            // 無限迴圈 + 如果 次數 = 4 就跳出
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(0), Cnt("次數", 0, 1), Type("x"), CntCond(EventType.If, "次數", 0, 4), Ev(EventType.Break), Ev(EventType.EndIf),
                Ev(EventType.EndLoop), Type("!") });
            Check("如果 次數 = 4 就跳出迴圈", h.Typed() == "xxxx!" && r.Counters == "次數 4", h.Typed() + " " + r.Counters);

            // 條件成立時重複：當 剩下 > 0
            h = new FakeHost();
            MacroEvent whileLeft = CntCond(EventType.Loop, "剩下", 2, 0); whileLeft.Vk = 2;
            r = Run(h, new List<MacroEvent> { Cnt("剩下", 2, 3), whileLeft, Type("y"), Cnt("剩下", 1, 1), Ev(EventType.EndLoop) });
            Check("迴圈：當 剩下 > 0 時重複", h.Typed() == "yyy", h.Typed());

            // 還沒加過的計數當作 0
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { CntCond(EventType.If, "沒有這個", 0, 0), Type("Z"), Ev(EventType.EndIf) });
            Check("還沒加過的計數當作 0", h.Typed() == "Z");

            bool opsOk = MacroEvent.Compare(3, 0, 3) && MacroEvent.Compare(2, 1, 3) && MacroEvent.Compare(4, 2, 3) && !MacroEvent.Compare(3, 2, 3)
                && MacroEvent.Compare(3, 3, 3) && MacroEvent.Compare(2, 4, 3) && !MacroEvent.Compare(3, 4, 3) && MacroEvent.Compare(3, 5, 3);
            Check("比較方式 = ≠ > ≥ < ≤", opsOk);

            MacroEvent cc = MacroEvent.FromLine(untilWin.ToLine());
            string ccn; int cco; long ccv;
            Check("計數條件：存檔讀檔與說明", cc.IsCounterCheck && MacroEvent.ParseCounterCond(cc.Text, out ccn, out cco, out ccv)
                && ccn == "中獎" && cco == 3 && ccv == 3 && cc.Detail().Contains("中獎 ≥ 3") && !cc.IsImage, cc.Detail());

            // ---------- 紀錄標示第幾圈 ----------
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(3), Cnt("", 3, 0), Ev(EventType.EndLoop), Cnt("", 3, 0) });
            Check("紀錄：迴圈裡標示第幾圈，迴圈外不標", h.LogCount(L.T("第 1 輪 第 1 圈 #2", "round 1 pass 1 #2")) == 1
                && h.LogCount(L.T("第 1 輪 第 3 圈 #2", "round 1 pass 3 #2")) == 1 && h.LogCount(L.T("第 1 輪 #4", "round 1 #4")) == 1,
                string.Join(" / ", h.LogLines));
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Loop(2), Loop(3), Cnt("", 3, 0), Ev(EventType.EndLoop), Ev(EventType.EndLoop) }, loops: 2);
            Check("紀錄：巢狀迴圈由外到內列出", h.LogCount(L.T("第 2 輪 第 2 圈 第 3 圈 #3", "round 2 pass 2 pass 3 #3")) == 1
                && h.LogCount(L.T("第 1 輪 第 1 圈 第 1 圈 #3", "round 1 pass 1 pass 1 #3")) == 1, string.Join(" / ", h.LogLines));

            // ---------- 計數跨次累積 ----------
            List<KeyValuePair<string, long>> prev = new List<KeyValuePair<string, long>>();
            prev.Add(new KeyValuePair<string, long>("中獎", 5));
            prev.Add(new KeyValuePair<string, long>("沒中", 10));
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Cnt("中獎", 0, 1), Cnt("中獎", 0, 1) }, startCounters: prev);
            bool valsOk = r.CounterValues.Count == 2 && r.CounterValues[0].Key == "中獎" && r.CounterValues[0].Value == 7
                && r.CounterValues[1].Key == "沒中" && r.CounterValues[1].Value == 10;
            Check("跨次累積：接著上次的數字，列出這次增加多少", valsOk && r.Counters.Contains(L.T("（這次：中獎 +2、沒中 +0）", " (this run: 中獎 +2, 沒中 +0)"))
                && h.LogCount(L.T("延續上次的計數", "carried over from last time")) == 1, r.Counters);

            h = new FakeHost();
            MacroEvent until6 = CntCond(EventType.Loop, "中獎", 3, 6); until6.Vk = 1;
            r = Run(h, new List<MacroEvent> { until6, Cnt("中獎", 0, 1), Type("x"), Ev(EventType.EndLoop) }, startCounters: prev);
            Check("跨次累積：條件用累積的數字（5 → 再中 1 次就到 6）", h.Typed() == "x", h.Typed());

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Cnt("中獎", 0, 1) }, startCounters: new List<KeyValuePair<string, long>>());
            Check("跨次累積：第一次從 0 開始", r.CounterValues.Count == 1 && r.CounterValues[0].Value == 1
                && h.LogCount(L.T("第一次，從 0 開始", "first run, starting from 0")) == 1);

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Cnt("中獎", 0, 1) });
            Check("沒開跨次累積：從 0 開始，沒有「這次」", r.CounterValues[0].Value == 1 && !r.Counters.Contains(L.T("這次", "this run")));

            string cdir = Path.Combine(Path.GetTempPath(), "mr_cnt_" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(cdir);
            string cmcr = Path.Combine(cdir, "抽獎.mcr");
            MacroSlot cs1 = new MacroSlot();
            cs1.Events.Add(Cnt("中獎", 0, 1));
            cs1.KeepCounters = true;
            cs1.Save(cmcr);
            string saveErr = cs1.SaveCounters(prev);
            MacroSlot cs2 = new MacroSlot();
            cs2.Load(cmcr);
            List<KeyValuePair<string, long>> loaded = cs2.LoadCounters();
            Check("計數檔：存在巨集旁邊、讀得回來，設定有保留", saveErr == "" && File.Exists(Path.Combine(cdir, "抽獎.counters")) && cs2.KeepCounters
                && loaded.Count == 2 && loaded[0].Key == "中獎" && loaded[0].Value == 5 && loaded[1].Value == 10);
            Check("計數歸零：刪掉計數檔", cs2.ResetCounters() == "" && !File.Exists(Path.Combine(cdir, "抽獎.counters")) && cs2.LoadCounters().Count == 0);
            File.WriteAllText(cmcr, "S\t1\t1\t0\t5\t1\t0\t0\t0\n0\tKeyDown\t0\t0\t65\t0\t0\t0\t-1\t0\t0\t\t0\n");
            cs2.Load(cmcr);
            Check("舊檔案：計數跨次累積預設關閉", !cs2.KeepCounters);
            MacroSlot cs3 = new MacroSlot();          // 還沒存檔：只放在記憶體
            Check("巨集還沒存檔：計數放在記憶體", cs3.SaveCounters(prev) == "" && cs3.LoadCounters().Count == 2);
            Directory.Delete(cdir, true);

            // ---------- 隨機延遲 ----------
            Random rr = new Random(1);
            double jmin = 1e9, jmax = 0, jsum = 0;
            for (int i = 0; i < 2000; i++)
            {
                double v = Player.Jitter(100, 20, rr);
                jmin = Math.Min(jmin, v); jmax = Math.Max(jmax, v); jsum += v;
            }
            Check("隨機 ±20%：都在 80～120 之間、平均約 100、有分散開",
                jmin >= 80 && jmax <= 120 && Math.Abs(jsum / 2000 - 100) < 2 && jmin < 85 && jmax > 115,
                jmin.ToString("0.0") + " ~ " + jmax.ToString("0.0") + " avg " + (jsum / 2000).ToString("0.0"));
            Check("不隨機或延遲是 0：維持原值", Player.Jitter(100, 0, rr) == 100 && Player.Jitter(0, 50, rr) == 0);

            MacroEvent wait200 = Ev(EventType.Wait); wait200.Data = 200;
            double expectMs = Player.Jitter(200, 50, new Random(7));    // 延遲 0 不會用掉亂數，第一個亂數給「等待」
            Stopwatch jsw = Stopwatch.StartNew();
            r = Run(new FakeHost(), new List<MacroEvent> { wait200 }, randomPct: 50, rng: new Random(7));
            double gotMs = jsw.Elapsed.TotalMilliseconds;
            Check("播放時「等待」套用隨機延遲", Math.Abs(expectMs - 200) > 1 && gotMs >= expectMs - 5 && gotMs < expectMs + 80,
                "expect " + expectMs.ToString("0") + " got " + gotMs.ToString("0"));

            string rmcr = Path.Combine(Path.GetTempPath(), "mr_rand_test_" + Process.GetCurrentProcess().Id + ".mcr");
            MacroSlot rs = new MacroSlot();
            rs.Events.Add(Key(EventType.KeyDown, 65));
            rs.RandomPct = 25;
            rs.Save(rmcr);
            MacroSlot rs2 = new MacroSlot();
            rs2.Load(rmcr);
            bool kept = rs2.RandomPct == 25;
            File.WriteAllText(rmcr, "S\t1\t1\t0\t5\t1\n0\tKeyDown\t0\t0\t65\t0\t0\t0\t-1\t0\t0\t\t0\n");
            rs2.Load(rmcr);
            Check("隨機延遲存檔讀檔；舊檔案預設 0", kept && rs2.RandomPct == 0 && rs2.ImeAuto);
            File.Delete(rmcr);

            // ---------- 點擊位置隨機偏移 ----------
            Random pr = new Random(3);
            bool inCircle = true, moved = false;
            for (int i = 0; i < 2000; i++)
            {
                int dx, dy;
                Player.PickOffset(5, pr, out dx, out dy);
                if (dx * dx + dy * dy > 25) inCircle = false;
                if (dx != 0 || dy != 0) moved = true;
            }
            Check("點擊偏移：都在半徑 5 像素內，而且有偏移", inCircle && moved);

            // 按下、按住移動（拖曳）、放開用同一個偏移；放開後的一般移動不偏移
            int ex, ey;
            Player.PickOffset(8, new Random(11), out ex, out ey);
            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Click(EventType.MouseMove, 5, 5), Click(EventType.LeftDown, 100, 200),
                Click(EventType.MouseMove, 110, 210), Click(EventType.LeftUp, 120, 220), Click(EventType.MouseMove, 300, 300) },
                rng: new Random(11), jitter: 8);
            string want = "M5,5:move M" + (100 + ex) + "," + (200 + ey) + ":LD M" + (110 + ex) + "," + (210 + ey) + ":move M"
                + (120 + ex) + "," + (220 + ey) + ":LU M300,300:move";
            Check("點擊偏移：按下到放開同一個偏移，其他移動不動", (ex != 0 || ey != 0) && J(h.Log) == want, J(h.Log) + "  ≠  " + want);

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 100, 200), Click(EventType.LeftUp, 100, 200),
                Click(EventType.LeftDown, 100, 200), Click(EventType.LeftUp, 100, 200) }, rng: new Random(5), jitter: 10);
            Check("點擊偏移：每次點擊重新取偏移", h.Log.Count == 4 && h.Log[0].Replace("LD", "") == h.Log[1].Replace("LU", "")
                && h.Log[2].Replace("LD", "") == h.Log[3].Replace("LU", "") && h.Log[0] != h.Log[2], J(h.Log));

            h = new FakeHost();
            MacroEvent cd = Ev(EventType.LeftDown); cd.Win = MacroEvent.AtCursor;
            MacroEvent cu = Ev(EventType.LeftUp); cu.Win = MacroEvent.AtCursor;
            int seenX = -1, seenY = -1;
            h.Color = (x, y, n) => { seenX = x; seenY = y; return Red; };
            r = Run(h, new List<MacroEvent> { cd, cu, Cond(EventType.WaitColor) }, rng: new Random(5), jitter: 10);
            Check("點擊偏移：游標位置的點擊、顏色判斷不偏移", J(h.Log) == "B:LD B:LU" && seenX == 1 && seenY == 1, J(h.Log));

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 100, 200), Click(EventType.LeftUp, 100, 200) });
            Check("點擊偏移 0：位置不變", J(h.Log) == "M100,200:LD M100,200:LU", J(h.Log));

            string jmcr = Path.Combine(Path.GetTempPath(), "mr_jit_test_" + Process.GetCurrentProcess().Id + ".mcr");
            MacroSlot js = new MacroSlot();
            js.Events.Add(Key(EventType.KeyDown, 65));
            js.ClickJitter = 6;
            js.RandomPct = 15;
            js.Save(jmcr);
            MacroSlot js2 = new MacroSlot();
            js2.Load(jmcr);
            bool jkept = js2.ClickJitter == 6 && js2.RandomPct == 15;
            File.WriteAllText(jmcr, "S\t1\t1\t0\t5\t1\t15\n0\tKeyDown\t0\t0\t65\t0\t0\t0\t-1\t0\t0\t\t0\n");
            js2.Load(jmcr);
            Check("點擊偏移存檔讀檔；舊檔案預設 0", jkept && js2.ClickJitter == 0 && js2.RandomPct == 15);
            File.Delete(jmcr);

            // ---------- 滑鼠擬人移動 ----------
            List<Native.POINT> gp = Player.GlidePath(0, 0, 400, 300, 30, new Random(2));
            bool endsOk = gp.Count == 30 && gp[29].X == 400 && gp[29].Y == 300;
            bool curved = false, nearLine = true;
            foreach (Native.POINT q in gp)
            {
                double off = Math.Abs(q.X * 300.0 - q.Y * 400.0) / 500.0;     // 到直線的距離
                if (off > 3) curved = true;
                if (off > 500 * 0.21) nearLine = false;                        // 彎曲最多距離的 20%
            }
            Check("擬人路線：終點準確、有彎曲、不會繞太遠", endsOk && curved && nearLine);
            Check("擬人路線：時間隨距離增加、跟著速度", Player.GlideDuration(1000, 1, new Random(1)) > Player.GlideDuration(50, 1, new Random(1))
                && Player.GlideDuration(500, 2, new Random(1)) < Player.GlideDuration(500, 1, new Random(1)) * 0.6
                && Player.GlideDuration(5000, 1, new Random(1)) <= 700 * 1.15);

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 500, 300), Click(EventType.LeftUp, 500, 300) },
                speed: 10, rng: new Random(4), human: true);
            int moves = 0;
            foreach (string l in h.Log) if (l.EndsWith(":move")) moves++;
            Check("擬人移動：按下前先滑過去，最後停在目標上", moves >= 5 && h.Log[moves - 1] == "M500,300:move"
                && h.Log[moves] == "M500,300:LD" && h.Log[moves + 1] == "M500,300:LU", J(h.Log));

            h = new FakeHost();
            h.CurX = 498; h.CurY = 301;
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 500, 300), Click(EventType.LeftUp, 500, 300) }, human: true);
            Check("擬人移動：已經很近就不滑", J(h.Log) == "M500,300:LD M500,300:LU", J(h.Log));

            h = new FakeHost();
            h.CurX = 100; h.CurY = 100;
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 100, 100), Click(EventType.MouseMove, 600, 600),
                Click(EventType.LeftUp, 600, 600) }, human: true);
            Check("擬人移動：拖曳中不改路線", J(h.Log) == "M100,100:LD M600,600:move M600,600:LU", J(h.Log));

            h = new FakeHost();
            r = Run(h, new List<MacroEvent> { cd, cu }, human: true);
            Check("擬人移動：游標位置的點擊不滑", J(h.Log) == "B:LD B:LU", J(h.Log));

            string hmcr = Path.Combine(Path.GetTempPath(), "mr_hm_test_" + Process.GetCurrentProcess().Id + ".mcr");
            MacroSlot hs = new MacroSlot();
            hs.Events.Add(Key(EventType.KeyDown, 65));
            hs.HumanMove = true;
            hs.ClickJitter = 4;
            hs.Save(hmcr);
            MacroSlot hs2 = new MacroSlot();
            hs2.Load(hmcr);
            bool hkept = hs2.HumanMove && hs2.ClickJitter == 4;
            File.WriteAllText(hmcr, "S\t1\t1\t0\t5\t1\t0\t4\n0\tKeyDown\t0\t0\t65\t0\t0\t0\t-1\t0\t0\t\t0\n");
            hs2.Load(hmcr);
            Check("擬人移動存檔讀檔；舊檔案預設關閉", hkept && !hs2.HumanMove && hs2.ClickJitter == 4);
            hs2.BindForeground = true;
            hs2.Save(hmcr);
            MacroSlot hs3 = new MacroSlot();
            hs3.Load(hmcr);
            bool bkept = hs3.BindForeground;
            File.WriteAllText(hmcr, "S\t1\t1\t0\t5\t1\t0\t4\t1\t0\n0\tKeyDown\t0\t0\t65\t0\t0\t0\t-1\t0\t0\t\t0\n");
            hs3.Load(hmcr);
            Check("綁定前景視窗存檔讀檔；舊檔案預設關閉", bkept && !hs3.BindForeground);
            hs3.MoveAway = true;
            hs3.BindForeground = true;
            hs3.Save(hmcr);
            MacroSlot hs4 = new MacroSlot();
            hs4.Load(hmcr);
            bool mkept = hs4.MoveAway && hs4.BindForeground;
            File.WriteAllText(hmcr, "S\t1\t1\t0\t5\t1\t0\t4\t1\t0\t1\n0\tKeyDown\t0\t0\t65\t0\t0\t0\t-1\t0\t0\t\t0\n");
            hs4.Load(hmcr);
            Check("找圖前移開滑鼠存檔讀檔；舊檔案預設關閉", mkept && !hs4.MoveAway && hs4.BindForeground);
            File.Delete(hmcr);

            // ---------- 找圖 ----------
            int[] hay = Noise(100, 80, 9);
            ImageTemplate tp = Crop(hay, 100, 37, 21, 12, 9);
            int fx, fy;
            Check("找圖：找到正確位置", ImageSearch.Find(hay, 100, 80, tp, 0, 100, out fx, out fy) && fx == 37 && fy == 21, fx + "," + fy);
            int[] other = Noise(100, 80, 10);
            Check("找圖：沒有就找不到", !ImageSearch.Find(other, 100, 80, tp, 0, 95, out fx, out fy));
            int[] shifted = (int[])hay.Clone();
            for (int j = 0; j < 9; j++) for (int i = 0; i < 12; i++)
            {
                int k = (21 + j) * 100 + 37 + i, pv = shifted[k];
                int r5 = Math.Min(255, ((pv >> 16) & 0xFF) + 5), g5 = Math.Min(255, ((pv >> 8) & 0xFF) + 5), b5 = Math.Min(255, (pv & 0xFF) + 5);
                shifted[k] = (r5 << 16) | (g5 << 8) | b5;
            }
            Check("找圖：顏色差 5，容差 4 找不到、容差 6 找得到",
                !ImageSearch.Find(shifted, 100, 80, tp, 4, 100, out fx, out fy) && ImageSearch.Find(shifted, 100, 80, tp, 6, 100, out fx, out fy) && fx == 37);
            int[] damaged = (int[])hay.Clone();
            damaged[(21 + 2) * 100 + 37 + 3] ^= 0xFFFFFF;
            damaged[(21 + 5) * 100 + 37 + 7] ^= 0xFFFFFF;
            damaged[(21 + 8) * 100 + 37 + 11] ^= 0xFFFFFF;    // 108 個像素壞了 3 個
            Check("找圖：相似度 100 找不到、95 找得到（允許少數像素不同）",
                !ImageSearch.Find(damaged, 100, 80, tp, 0, 100, out fx, out fy) && ImageSearch.Find(damaged, 100, 80, tp, 0, 95, out fx, out fy) && fx == 37 && fy == 21);
            Check("找圖：圖片比範圍大", !ImageSearch.Find(hay, 10, 10, tp, 0, 95, out fx, out fy));

            // 白底圖示在白色畫面上：用有特色的點先過濾，不會每個位置都完整比對
            int[] white = new int[800 * 600];
            for (int i = 0; i < white.Length; i++) white[i] = 0xFFFFFF;
            ImageTemplate wt = new ImageTemplate(); wt.W = 40; wt.H = 30; wt.Px = new int[1200];
            for (int i = 0; i < 1200; i++) wt.Px[i] = 0xFFFFFF;
            for (int yy = 10; yy < 20; yy++) for (int xx = 15; xx < 25; xx++) wt.Px[yy * 40 + xx] = 0x202020;
            Stopwatch wsw = Stopwatch.StartNew();
            bool wf = ImageSearch.Find(white, 800, 600, wt, 16, 95, out fx, out fy);
            long wms = wsw.ElapsedMilliseconds;
            int[] whiteIcon = Paste(white, 800, wt, 500, 400);
            bool wf2 = ImageSearch.Find(whiteIcon, 800, 600, wt, 16, 95, out fx, out fy);
            Check("找圖：白底圖示在白色畫面上很快、找得到正確位置", !wf && wms < 500 && wf2 && fx == 500 && fy == 400, wms + " ms, " + fx + "," + fy);

            // 忽略底色：同一個「+」圖示，底色從 #202124（視窗不在前景）變成 #35363A（在前景）
            ImageTemplate plus = new ImageTemplate(); plus.W = 22; plus.H = 15; plus.Px = new int[22 * 15];
            for (int i = 0; i < plus.Px.Length; i++) plus.Px[i] = 0x202124;
            for (int i = 6; i < 16; i++) { plus.Px[7 * 22 + i] = 0xE8EAED; plus.Px[(i - 3) * 22 + 11] = 0xE8EAED; }
            int[] tabStrip = new int[300 * 60];
            for (int i = 0; i < tabStrip.Length; i++) tabStrip[i] = 0x35363A;
            ImageTemplate plusActive = new ImageTemplate(); plusActive.W = 22; plusActive.H = 15; plusActive.Px = new int[22 * 15];
            for (int i = 0; i < plus.Px.Length; i++) plusActive.Px[i] = plus.Px[i] == 0x202124 ? 0x35363A : plus.Px[i];
            tabStrip = Paste(tabStrip, 300, plusActive, 200, 20);
            bool strict = ImageSearch.Find(tabStrip, 300, 60, plus, 5, 98, false, out fx, out fy);
            bool loose = ImageSearch.Find(tabStrip, 300, 60, plus, 5, 98, true, out fx, out fy);
            Check("忽略底色：底色變了也找得到正確位置", !strict && loose && fx == 200 && fy == 20, strict + " " + loose + " " + fx + "," + fy);

            // 找不到時：最接近的位置與相似度
            int bx, by;
            int pct = ImageSearch.BestMatch(damaged, 100, 80, tp, 0, false, out bx, out by);
            Check("最接近的位置：位置對、相似度約 97%", bx == 37 && by == 21 && pct == 97, bx + "," + by + " " + pct + "%");
            Check("指定位置的相似度", ImageSearch.SimilarityAt(damaged, 100, tp, 0, false, 37, 21) == 97
                && ImageSearch.SimilarityAt(hay, 100, tp, 0, false, 37, 21) == 100);

            ImageSpec oldSpec = ImageSpec.Parse("img:0,0,95,0,0,4,3:AAAA");
            ImageSpec flagSpec = new ImageSpec(); flagSpec.TplW = 4; flagSpec.TplH = 3; flagSpec.IgnoreBackground = true; flagSpec.Base64 = "AAAA";
            ImageSpec flagBack = ImageSpec.Parse(flagSpec.ToText());
            Check("忽略底色存檔讀檔；舊格式預設不忽略", oldSpec != null && !oldSpec.IgnoreBackground && oldSpec.Base64 == "AAAA"
                && flagBack != null && flagBack.IgnoreBackground && flagBack.Base64 == "AAAA");

            // 讀進重複使用的陣列：和每次配置新陣列的結果一樣，而且舊內容會被完全覆蓋
            using (System.Drawing.Bitmap rb = tp.ToBitmap())
            {
                int[] reuse = new int[tp.W * tp.H];
                for (int i = 0; i < reuse.Length; i++) reuse[i] = 0x123456;
                ImageTemplate.ReadPixelsInto(rb, reuse);
                int[] fresh = ImageTemplate.ReadPixels(rb);
                bool same = true;
                for (int i = 0; i < reuse.Length; i++) if (reuse[i] != fresh[i] || reuse[i] != tp.Px[i]) same = false;
                Check("讀進重複使用的陣列：結果正確、沒有殘留舊資料", same);
            }

            ImageTemplate back64 = ImageTemplate.FromBase64(tp.ToBase64());
            bool samePx = back64 != null && back64.W == 12 && back64.H == 9;
            for (int i = 0; samePx && i < tp.Px.Length; i++) if (back64.Px[i] != tp.Px[i]) samePx = false;
            Check("找圖：圖片存成 PNG 再讀回來，像素不變", samePx);
            Check("找圖：圖片資料損壞傳回 null", ImageTemplate.FromBase64("not-base64!") == null);

            MacroEvent ie = Img(EventType.WaitColor, tp, 10, 20, 300, 200, 0);
            ie.Flags = 1; ie.Param = 3000;
            MacroEvent ie2 = MacroEvent.FromLine(ie.ToLine());
            ImageSpec isp = ImageSpec.Parse(ie2.Text);
            Check("找圖：動作存檔讀檔", ie2.IsImage && isp != null && isp.RegionW == 300 && isp.TplW == 12 && isp.Base64 == ImageSpec.Parse(ie.Text).Base64
                && ie2.RelX == 10 && ie2.Win == 0 && ie2.DisplayName() == L.T("等待圖片", "Wait for image") && ie2.Detail().Contains("12×9"), ie2.Detail());

            // 播放：等待圖片（第 3 次截圖時才出現）
            int[] baseScr = Noise(400, 300, 11);
            ImageTemplate icon = Crop(Noise(20, 20, 12), 20, 0, 0, 16, 12);
            int[] withIcon = Paste(baseScr, 400, icon, 250, 140);
            h = new FakeHost();
            h.ScreenAt = n => n >= 3 ? withIcon : baseScr;
            MacroEvent wimg = Img(EventType.WaitColor, icon, 0, 0, 0, 0);
            wimg.Param = 3000;
            r = Run(h, new List<MacroEvent> { wimg, Type("ok") });
            Check("等待圖片：出現後繼續", r.Error == "" && h.Typed() == "ok" && h.Captures == 3, h.Captures + " " + r.Error);

            h = new FakeHost();
            h.Screen = baseScr;
            wimg = Img(EventType.WaitColor, icon, 0, 0, 0, 0);
            wimg.Param = 250;
            r = Run(h, new List<MacroEvent> { wimg, Type("x") });
            Check("等待圖片：等不到就停止", r.Error != "" && h.Typed() == "", r.Error);

            // 如果找到圖片 / 沒找到
            h = new FakeHost();
            h.Screen = withIcon;
            r = Run(h, new List<MacroEvent> { Img(EventType.If, icon, 200, 100, 120, 100), Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf) });
            Check("如果找到圖片：走前段", h.Typed() == "T", h.Typed());
            h = new FakeHost();
            h.Screen = baseScr;
            r = Run(h, new List<MacroEvent> { Img(EventType.If, icon, 200, 100, 120, 100), Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf) });
            Check("如果找到圖片：沒找到走否則", h.Typed() == "F", h.Typed());
            h = new FakeHost();
            h.Screen = withIcon;
            MacroEvent notFound = Img(EventType.If, icon, 0, 0, 100, 100);    // 範圍裡沒有
            notFound.Flags = 1;
            r = Run(h, new List<MacroEvent> { notFound, Type("N"), Ev(EventType.EndIf) });
            Check("如果沒找到圖片（反向）", h.Typed() == "N", h.Typed());

            // 如果（最多等）：時間內出現就走「如果」，時間到沒出現走「否則」
            h = new FakeHost();
            h.ScreenAt = n => n >= 3 ? withIcon : baseScr;
            MacroEvent ifWait = Img(EventType.If, icon, 0, 0, 0, 0);
            ifWait.Param = 2000;
            Stopwatch isw = Stopwatch.StartNew();
            r = Run(h, new List<MacroEvent> { ifWait, Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf) });
            long iwMs = isw.ElapsedMilliseconds;
            Check("如果（最多等）：時間內出現，一出現就做「如果」", h.Typed() == "T" && h.Captures == 3 && iwMs < 1500, h.Typed() + " " + h.Captures + " " + iwMs + "ms");
            h = new FakeHost();
            h.Screen = baseScr;
            ifWait = Img(EventType.If, icon, 0, 0, 0, 0);
            ifWait.Param = 300;
            isw = Stopwatch.StartNew();
            r = Run(h, new List<MacroEvent> { ifWait, Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf) });
            iwMs = isw.ElapsedMilliseconds;
            Check("如果（最多等）：時間到沒出現，做「否則」", h.Typed() == "F" && r.Error == "" && iwMs >= 290 && h.Captures >= 3
                && h.LogCount(L.T("最接近", "closest")) == 1, h.Typed() + " " + iwMs + "ms " + h.Captures);
            h = new FakeHost();
            h.Color = (x, y, n) => n >= 4 ? Red : 0;
            MacroEvent ifColor = Cond(EventType.If); ifColor.Param = 1000;
            r = Run(h, new List<MacroEvent> { ifColor, Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf) });
            Check("如果（最多等）：顏色也可以等", h.Typed() == "T" && h.ColorReads == 4, h.Typed() + " " + h.ColorReads);
            h = new FakeHost();
            h.Color = (x, y, n) => n >= 4 ? Red : 0;
            r = Run(h, new List<MacroEvent> { Cond(EventType.If), Type("T"), Ev(EventType.Else), Type("F"), Ev(EventType.EndIf) });
            Check("如果（不等）：只看一次，和以前一樣", h.Typed() == "F" && h.ColorReads == 1, h.Typed() + " " + h.ColorReads);
            MacroEvent ifRound = MacroEvent.FromLine(ifWait.ToLine());
            Check("如果（最多等）：存檔讀檔", ifRound.Param == 300 && ifRound.Detail().Contains("300"), ifRound.Detail());

            // 找圖點擊：點圖片中心（加上偏移）
            h = new FakeHost();
            h.Screen = withIcon;
            MacroEvent ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0);
            ImageSpec cisp = ImageSpec.Parse(ci.Text); cisp.ClickDX = 3; cisp.ClickDY = -2; ci.Text = cisp.ToText();
            r = Run(h, new List<MacroEvent> { ci });
            int cx = 250 + 16 / 2 + 3, cy = 140 + 12 / 2 - 2;
            int cx0 = 250 + 16 / 2, cy0 = 140 + 12 / 2;
            Check("找圖點擊：點圖片中心＋偏移", r.Error == "" && J(h.Log) == "M" + cx + "," + cy + ":LD M" + cx + "," + cy + ":LU", J(h.Log));

            h = new FakeHost();
            h.Screen = withIcon;
            ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0); ci.Data = 2;
            r = Run(h, new List<MacroEvent> { ci });
            Check("找圖點擊：雙擊", h.Log.Count == 4 && h.Log[0].EndsWith(":LD") && h.Log[3].EndsWith(":LU"), J(h.Log));
            h = new FakeHost();
            h.Screen = withIcon;
            ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0); ci.Data = 3;
            r = Run(h, new List<MacroEvent> { ci });
            Check("找圖點擊：只移過去", J(h.Log) == "M258,146:move", J(h.Log));

            // 滑鼠鍵按著的瞬間按暫停：先放開滑鼠鍵，之後才停下來
            {
                h = new FakeHost();
                h.Screen = withIcon;
                List<MacroEvent> hev = new List<MacroEvent> { Img(EventType.ClickImage, icon, 0, 0, 0, 0), Type("z") };
                FlowInfo hfl; MacroFlow.Analyze(hev, out hfl);
                PlayJob hj = new PlayJob(); hj.Label = "#T"; hj.Macro = hev.ToArray(); hj.Flow = hfl; hj.Windows = new Dictionary<int, WindowRef>();
                hj.PauseResumeMs = 50;
                Player hp = new Player(h);
                h.OnMouse = delegate(string btn) { if (btn == "LD") { h.OnMouse = null; hp.TogglePause(); } };
                PlayResult hres = null;
                Thread ht = new Thread(delegate() { hres = hp.Run(hj); });
                ht.Start();
                Thread.Sleep(400);
                string hmid = J(h.Log) + "/" + h.Typed();
                hp.TogglePause();
                ht.Join(3000);
                Check("暫停：點擊按住時按暫停，滑鼠鍵照樣放開", hres != null && hres.Error == "" && hmid == "M258,146:LD M258,146:LU/" && h.Typed() == "z", hmid);

                // 播放執行緒還沒跑起來就按了暫停：不能被蓋掉
                h = new FakeHost();
                List<MacroEvent> sev = new List<MacroEvent> { Type("z") };
                MacroFlow.Analyze(sev, out hfl);
                PlayJob sj = new PlayJob(); sj.Label = "#T"; sj.Macro = sev.ToArray(); sj.Flow = hfl; sj.Windows = new Dictionary<int, WindowRef>();
                sj.PauseResumeMs = 50;
                Player sp = new Player(h);
                sp.TogglePause();
                PlayResult sres = null;
                Thread st = new Thread(delegate() { sres = sp.Run(sj); });
                st.Start();
                Thread.Sleep(200);
                string smid = h.Typed();
                sp.TogglePause();
                st.Join(3000);
                Check("暫停：啟動前就按的暫停有效", smid == "" && sres != null && h.Typed() == "z", smid);
            }

            // 解鎖倒數中按暫停：馬上停下來，使用者暫停的時間不能算進鎖定時間
            {
                h = new FakeHost();
                h.Lock = n => n < 4 ? "螢幕鎖定" : "";
                List<MacroEvent> lkEv = new List<MacroEvent> { Type("z") };
                FlowInfo lkFlow; MacroFlow.Analyze(lkEv, out lkFlow);
                PlayJob lkJob = new PlayJob(); lkJob.Label = "#T"; lkJob.Macro = lkEv.ToArray(); lkJob.Flow = lkFlow; lkJob.Windows = new Dictionary<int, WindowRef>();
                lkJob.LockPause = true; lkJob.LockPollMs = 10; lkJob.ResumeDelayMs = 3000; lkJob.PauseResumeMs = 50;
                Player lkPlayer = new Player(h);
                PlayResult lkRes = null;
                Thread lkThread = new Thread(delegate() { lkRes = lkPlayer.Run(lkJob); });
                lkThread.Start();
                Thread.Sleep(300);
                lkPlayer.TogglePause();
                Thread.Sleep(1600);
                bool lkStopped = h.PausedAt.Count == 1;
                lkPlayer.TogglePause();
                lkThread.Join(6000);
                string lkLog = string.Join(" | ", h.LogLines.ToArray());
                string lkUnlocked = L.Fmt("已解鎖，暫停了 {0}，繼續播放", "Unlocked after {0}; playback continues", PlayNotice.Duration(TimeSpan.Zero));
                Check("解鎖倒數中暫停：馬上停下，鎖定時間不含暫停時間", lkStopped && lkRes != null && h.Typed() == "z" && lkLog.Contains(lkUnlocked), lkLog);
            }

            // 文字模式：白底黑字（中間沒有其他亮度），門檻要在兩群中間，空白畫面不能算找到
            {
                ImageTemplate bw = new ImageTemplate(); bw.W = 20; bw.H = 10; bw.Px = new int[200];
                for (int i = 0; i < 200; i++) bw.Px[i] = (i % 20 >= 5 && i % 20 < 10) ? 0 : 0xFFFFFF;
                int bwThr = ImageTemplate.AutoThreshold(bw);
                int[] blank = new int[100 * 50];
                for (int i = 0; i < blank.Length; i++) blank[i] = ImageTemplate.TextWhite;
                int wx, wy;
                Check("文字模式：白底黑字的門檻在中間，空白畫面找不到", bwThr > 100 && bwThr < 160
                    && !ImageSearch.Find(blank, 100, 50, bw.TextVersion(bwThr), 0, 90, out wx, out wy), bwThr.ToString());
                ImageTemplate none = new ImageTemplate(); none.W = 4; none.H = 4; none.Px = new int[16];
                for (int i = 0; i < 16; i++) none.Px[i] = -1;
                Check("文字模式：整張都是不比的樣本視為找不到", !ImageSearch.Find(blank, 100, 50, none, 0, 90, out wx, out wy)
                    && ImageSearch.SimilarityAt(blank, 100, none, 0, false, 0, 0) == 0);
            }

            // 找圖前移開滑鼠：游標在搜尋範圍裡才移；移到離範圍最遠的角落，再點圖片
            h = new FakeHost();
            h.Screen = withIcon;
            h.CurX = 255; h.CurY = 145;
            ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0);
            r = Run(h, new List<MacroEvent> { ci }, moveAway: true);
            Check("找圖前移開滑鼠：游標在範圍裡，先移到角落再點圖片", r.Error == "" && h.Log.Count == 3 && h.Log[0] == "M8,8:move"
                && h.Log[1] == "M" + cx0 + "," + cy0 + ":LD", J(h.Log));
            h = new FakeHost();
            h.Screen = withIcon;
            h.CurX = 255; h.CurY = 145;
            r = Run(h, new List<MacroEvent> { ci });
            Check("找圖前移開滑鼠：沒勾選就不動", r.Error == "" && h.Log.Count == 2 && h.Log[0].EndsWith(":LD"), J(h.Log));
            h = new FakeHost();
            h.Screen = withIcon;
            h.CurX = 10; h.CurY = 10;
            MacroEvent maOut = Img(EventType.ClickImage, icon, 200, 100, 120, 100);     // 範圍 (200,100)-(320,200)，游標在範圍外
            r = Run(h, new List<MacroEvent> { maOut }, moveAway: true);
            Check("找圖前移開滑鼠：游標已經在範圍外就不動", r.Error == "" && h.Log.Count == 2 && h.Log[0].EndsWith(":LD"), J(h.Log));
            // 等圖時每 0.1 秒找一次：只在第一次移開，之後游標已經在角落就不再移
            h = new FakeHost();
            h.ScreenAt = n => n >= 3 ? withIcon : baseScr;
            h.CurX = 255; h.CurY = 145;
            MacroEvent maWait = Img(EventType.ClickImage, icon, 0, 0, 0, 0);
            maWait.Param = 3000;
            r = Run(h, new List<MacroEvent> { maWait }, moveAway: true);
            int maMoves = h.Log.FindAll(delegate(string mvLine) { return mvLine == "M8,8:move"; }).Count;
            Check("找圖前移開滑鼠：等圖輪詢時只移一次", r.Error == "" && h.Captures == 3 && maMoves == 1, maMoves + " 次 / 截圖 " + h.Captures + " / " + J(h.Log));
            // 按著滑鼠鍵（拖曳中）找圖：不移開，不然拖曳會被拉走
            h = new FakeHost();
            h.Screen = withIcon;
            r = Run(h, new List<MacroEvent> { Click(EventType.LeftDown, 255, 145), Img(EventType.If, icon, 0, 0, 0, 0), Type("T"), Ev(EventType.EndIf), Click(EventType.LeftUp, 255, 145) }, moveAway: true);
            Check("找圖前移開滑鼠：按著滑鼠鍵時不移開", r.Error == "" && h.Typed() == "T" && !h.Log.Contains("M8,8:move"), J(h.Log));

            h = new FakeHost();
            h.Screen = baseScr;
            ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0); ci.Vk = 0;
            r = Run(h, new List<MacroEvent> { ci, Type("x") });
            Check("找圖點擊：找不到就停止，錯誤訊息寫出最接近的位置", r.Error != "" && h.Typed() == "" && h.Log.Count == 0
                && r.Error.Contains(L.T("相似度", "similar")), r.Error);
            h = new FakeHost();
            h.Screen = baseScr;
            ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0); ci.Vk = 1;
            r = Run(h, new List<MacroEvent> { ci, Type("x") });
            Check("找圖點擊：找不到就繼續", r.Error == "" && h.Typed() == "x");

            // 縮放提醒：截圖時 125%（DPI 120），現在 100%（DPI 96）
            {
                ImageSpec dsp = ImageSpec.Parse(Img(EventType.ClickImage, icon, 0, 0, 0, 0).Text);
                Check("縮放：舊格式讀成不知道", dsp.Dpi == 0 && dsp.ScaleHint(96) == "");
                dsp.Dpi = 120;
                ImageSpec dsp2 = ImageSpec.Parse(dsp.ToText());
                Check("縮放：存檔讀回來", dsp2.Dpi == 120 && dsp2.Base64 == dsp.Base64 && ImageSpec.ScalePct(120) == 125 && ImageSpec.ScalePct(144) == 150
                    && dsp2.ScaleHint(120) == "" && dsp2.ScaleHint(0) == "" && dsp2.ScaleHint(96).Contains("125%") && dsp2.ScaleHint(96).Contains("100%"), dsp2.ScaleHint(96));

                h = new FakeHost(); h.Screen = baseScr; h.Dpi = 96;
                ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0); ci.Vk = 1; ci.Text = dsp.ToText();
                MacroEvent ci2 = ci.Clone();
                r = Run(h, new List<MacroEvent> { ci, ci2, ci, Type("x") });
                int scaleLogs = 0;
                foreach (string ln in h.LogLines) if (ln.Contains("125%") && ln.Contains(L.T("找圖：", "Image: "))) scaleLogs++;
                Check("縮放：不同時紀錄裡每個動作說明一次，不跳右下角通知", r.Error == "" && h.Typed() == "x" && scaleLogs == 2
                    && h.Warnings.Count == 0, scaleLogs + " / " + string.Join(" | ", h.Warnings.ToArray()));

                h = new FakeHost(); h.Screen = baseScr; h.Dpi = 96;
                ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0); ci.Vk = 0; ci.Text = dsp.ToText();
                r = Run(h, new List<MacroEvent> { ci });
                Check("縮放：找不到時錯誤訊息說明縮放不同", r.Error.Contains("125%") && r.Error.Contains(L.T("相似度", "similar")), r.Error);

                h = new FakeHost(); h.Screen = withIcon; h.Dpi = 120;
                ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0); ci.Text = dsp.ToText();
                r = Run(h, new List<MacroEvent> { ci });
                Check("縮放：相同時不提醒", r.Error == "" && h.Warnings.Count == 0 && h.Log.Count == 2, J(h.Log));
            }

            // ---------- 找圖：一列很寬時，掃到一半按停止也要馬上停 ----------
            {
                int[] wide = Noise(2000, 40, 21);
                ImageTemplate wideTpl = Crop(Noise(40, 40, 22), 40, 0, 0, 40, 40);    // 和範圍一樣高：只有一列
                int asks = 0;
                int wfx, wfy;
                bool wfound = ImageSearch.Find(wide, 2000, 40, wideTpl, 0, 95, false, () => ++asks >= 2, out wfx, out wfy);
                int basks = 0, wbx, wby;
                ImageSearch.BestMatch(wide, 2000, 40, wideTpl, 0, false, () => ++basks >= 2, out wbx, out wby);
                Check("找圖：一列裡也會問要不要停（範圍很寬時按停止不用等）", !wfound && asks == 2 && basks == 2, asks + " " + basks);
            }

            // ---------- 文字模式：半透明背景上的白字 ----------
            {
                // 字形：一個「十」字加一橫（白），邊緣一圈半透明（反鋸齒）
                int gw = 30, gh = 18;
                double[] ink = new double[gw * gh];
                for (int y = 0; y < gh; y++)
                    for (int x = 0; x < gw; x++)
                    {
                        bool core = (x >= 6 && x <= 23 && y >= 4 && y <= 5) || (x >= 14 && x <= 15 && y >= 2 && y <= 15) || (x >= 4 && x <= 25 && y >= 11 && y <= 12);
                        bool edge = (x >= 5 && x <= 24 && y >= 3 && y <= 6) || (x >= 13 && x <= 16 && y >= 1 && y <= 16) || (x >= 3 && x <= 26 && y >= 10 && y <= 13);
                        ink[y * gw + x] = core ? 1 : edge ? 0.5 : 0;
                    }
                // 畫面：後面的遊戲畫面（每次不同）＋ 半透明深藍面板（不透明度 0.65）＋ 白字
                Func<int, int, int, int> compose = delegate(int scene, int x, int y)
                {
                    int sr = (scene * 37 + x * 7 + y * 3) % 200, sg = (scene * 59 + x * 3 + y * 9) % 200, sb = (scene * 83 + x * 5) % 200;
                    double a = 0.65;
                    double cr = sr * (1 - a) + 20 * a, cg = sg * (1 - a) + 30 * a, cb = sb * (1 - a) + 70 * a;
                    double k = ink[y * gw + x];
                    cr = cr * (1 - k) + 255 * k; cg = cg * (1 - k) + 255 * k; cb = cb * (1 - k) + 255 * k;
                    return ((int)cr << 16) | ((int)cg << 8) | (int)cb;
                };
                ImageTemplate txt = new ImageTemplate(); txt.W = gw; txt.H = gh; txt.Px = new int[gw * gh];
                for (int y = 0; y < gh; y++) for (int x = 0; x < gw; x++) txt.Px[y * gw + x] = compose(1, x, y);
                int thr = ImageTemplate.AutoThreshold(txt);
                ImageTemplate tv = txt.TextVersion(thr);
                // 字的核心一定是白、沒有字的地方一定不是白，邊緣（半透明）怎麼算都可以
                int coreBad = 0, bgBad = 0, grays = 0;
                for (int i = 0; i < tv.Px.Length; i++)
                {
                    if (tv.Px[i] < 0) grays++;
                    if (ink[i] == 1 && tv.Px[i] != ImageTemplate.TextWhite) coreBad++;
                    if (ink[i] == 0 && tv.Px[i] == ImageTemplate.TextWhite) bgBad++;
                }
                Check("文字模式：自動門檻把字和半透明背景分開", thr > 40 && thr < 230 && coreBad == 0 && bgBad == 0, thr + " " + coreBad + " " + bgBad + " " + grays);
                ImageTemplate thrPx = new ImageTemplate(); thrPx.W = 1; thrPx.H = 1; thrPx.Px = new int[] { thr * 0x010101 };
                Check("文字模式：門檻附近的像素（邊緣）不比", thrPx.TextVersion(thr).Px[0] < 0);

                // 播放時後面的畫面換了（scene 2，比較亮），字在 (60, 40)
                int[] scr2 = new int[200 * 100];
                for (int i = 0; i < scr2.Length; i++) scr2[i] = 0x102040;
                for (int y = 0; y < gh; y++) for (int x = 0; x < gw; x++) scr2[(40 + y) * 200 + 60 + x] = compose(2, x, y);
                int nfx, nfy;
                bool normal = ImageSearch.Find(scr2, 200, 100, txt, 18, 90, true, out nfx, out nfy);
                int[] thay = scr2, tb = null;
                ImageTemplate tt = txt;
                int tol2 = 18;
                bool bg2 = true;
                ImageSearch.ForText(thr, ref thay, scr2.Length, ref tt, ref tol2, ref bg2, ref tb);
                int tfx, tfy;
                bool textFound = ImageSearch.Find(thay, 200, 100, tt, tol2, 95, bg2, out tfx, out tfy);
                Check("文字模式：背景變了，一般比對找不到、文字模式找得到", !normal && textFound && tfx == 60 && tfy == 40, normal + " " + textFound + " " + tfx + "," + tfy);

                // 一整片白色不能被當成文字（背景的位置也要是暗的）
                int[] allWhite = new int[200 * 100];
                for (int i = 0; i < allWhite.Length; i++) allWhite[i] = 0xF0F0F0;
                thay = allWhite; tt = txt; tol2 = 18; bg2 = true; tb = null;
                ImageSearch.ForText(thr, ref thay, allWhite.Length, ref tt, ref tol2, ref bg2, ref tb);
                Check("文字模式：一整片白色不會被當成文字", !ImageSearch.Find(thay, 200, 100, tt, tol2, 80, bg2, out tfx, out tfy));

                // 存檔：門檻存在第 10 個欄位；沒用文字模式時格式不變
                ImageSpec ts = ImageSpec.Parse(Img(EventType.WaitColor, txt, 0, 0, 0, 0).Text);
                string plain = ts.ToText();
                ts.TextThreshold = thr;
                ImageSpec ts2 = ImageSpec.Parse(ts.ToText());
                Check("文字模式：存檔讀回來，舊格式不受影響", ts2.TextThreshold == thr && ImageSpec.Parse(plain).TextThreshold == 0
                    && plain.Substring(0, plain.IndexOf(':', 4)).Split(',').Length == 9 && ts2.Base64 == ts.Base64);

                // 播放：找圖點擊用文字模式
                h = new FakeHost();
                int[] s3 = new int[400 * 300];
                for (int i = 0; i < s3.Length; i++) s3[i] = 0x102040;
                for (int y = 0; y < gh; y++) for (int x = 0; x < gw; x++) s3[(100 + y) * 400 + 200 + x] = compose(3, x, y);
                h.Screen = s3;
                MacroEvent tc = Img(EventType.ClickImage, txt, 0, 0, 0, 0);
                ImageSpec tcs = ImageSpec.Parse(tc.Text); tcs.TextThreshold = thr; tcs.Similarity = 95; tc.Text = tcs.ToText();
                r = Run(h, new List<MacroEvent> { tc });
                Check("文字模式：播放時找得到並點擊", r.Error == "" && J(h.Log) == "M215,109:LD M215,109:LU", J(h.Log) + " " + r.Error);
            }

            // ---------- 縮放不同時自動縮放圖片 ----------
            {
                // 縮放圖片本身：放大用雙線性內插、縮小用區域平均
                ImageTemplate sq = new ImageTemplate(); sq.W = 2; sq.H = 2; sq.Px = new int[] { 0x000000, 0x0000C8, 0x00C800, 0xC80000 };
                ImageTemplate big = ImageScale.Resize(sq, 2);
                ImageTemplate blk = new ImageTemplate(); blk.W = 4; blk.H = 4; blk.Px = new int[16];
                for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++) blk.Px[j * 4 + i] = (i < 2 ? 0x000000 : 0x0000FF) | (j < 2 ? 0 : 0xFF0000);
                ImageTemplate small = ImageScale.Resize(blk, 0.5);
                Check("縮放：放大縮小圖片", big.W == 4 && big.H == 4 && big.Px[0] == 0x000000 && big.Px[3] == 0x0000C8 && big.Px[15] == 0xC80000
                    && big.Px[1] == 0x000032 && small.W == 2 && small.H == 2 && small.Px[0] == 0 && small.Px[1] == 0xFF && small.Px[2] == 0xFF0000 && small.Px[3] == 0xFF00FF
                    && ImageScale.Resize(sq, 1) == sq && ImageScale.Factor(96, 144) == 1.5 && ImageScale.Factor(0, 144) == 1 && ImageScale.Factor(120, 120) == 1,
                    J(new List<string>(Array.ConvertAll(big.Px, v => v.ToString("X6")))));

                // 圖示：顏色平滑變化（像一般有反鋸齒的圖示）；100% 時 16×12，150% 時畫面上是 24×18
                Func<double, double, int> shade = (su, sv) => ((int)(40 + 12 * su) << 16) | ((int)(30 + 12 * sv) << 8) | (int)(200 - 6 * (su + sv));
                ImageTemplate ic100 = new ImageTemplate(); ic100.W = 16; ic100.H = 12; ic100.Px = new int[16 * 12];
                for (int j = 0; j < 12; j++) for (int i = 0; i < 16; i++) ic100.Px[j * 16 + i] = shade(i, j);
                ImageTemplate ic150 = new ImageTemplate(); ic150.W = 24; ic150.H = 18; ic150.Px = new int[24 * 18];
                for (int j = 0; j < 18; j++) for (int i = 0; i < 24; i++)
                    ic150.Px[j * 24 + i] = shade(Math.Max(0, Math.Min(15, (i + 0.5) / 1.5 - 0.5)), Math.Max(0, Math.Min(11, (j + 0.5) / 1.5 - 0.5)));

                // 找圖點擊（螢幕範圍）：截圖 100%，現在 150%：圖片放大、點擊偏移也跟著放大
                h = new FakeHost(); h.Dpi = 144;
                h.Screen = Paste(baseScr, 400, ic150, 200, 100);
                MacroEvent sc = Img(EventType.ClickImage, ic100, 0, 0, 0, 0); sc.Scan = 20;
                ImageSpec scs = ImageSpec.Parse(sc.Text); scs.Dpi = 96; scs.Similarity = 90; scs.ClickDX = 4; scs.ClickDY = -2; sc.Text = scs.ToText();
                r = Run(h, new List<MacroEvent> { sc });
                int scx = 200 + 24 / 2 + 6, scy = 100 + 18 / 2 - 3;
                Check("縮放：圖片放大後找得到，點圖片中心＋放大後的偏移", r.Error == "" && J(h.Log) == "M" + scx + "," + scy + ":LD M" + scx + "," + scy + ":LU"
                    && h.Warnings.Count == 0 && h.LogCount("33×") == 0 && h.LogCount("24×18") == 1, J(h.Log) + " " + r.Error + " / " + string.Join(" | ", h.LogLines.ToArray()));
                // 不知道截圖時的縮放（舊檔案）：不縮放，找不到
                h = new FakeHost(); h.Dpi = 144;
                h.Screen = Paste(baseScr, 400, ic150, 200, 100);
                scs.Dpi = 0; sc.Text = scs.ToText(); sc.Vk = 1;
                r = Run(h, new List<MacroEvent> { sc, Type("x") });
                Check("縮放：不縮放時找不到（確認上面是靠縮放才找到）", r.Error == "" && h.Log.Count == 2 && h.Typed() == "x", J(h.Log));

                // 以視窗為基準的指定範圍：位置和大小一起換算。100% 時範圍是視窗內 (10, 10) 40×30，
                // 圖示在視窗內 (20, 16)；150% 時圖示在 (30, 24)，原本的範圍 (10～50, 10～40) 框不住它
                h = new FakeHost(); h.Dpi = 144;
                h.Screen = Paste(baseScr, 400, ic150, 100 + 30, 200 + 24 - 100);   // 畫面只有 300 高：視窗放在 (100, 100)
                h.OffY = 100;
                MacroEvent sw2 = Img(EventType.ClickImage, ic100, 0, 0, 40, 30, 0); sw2.RelX = 10; sw2.RelY = 10; sw2.Scan = 20;
                ImageSpec sws = ImageSpec.Parse(sw2.Text); sws.Dpi = 96; sws.Similarity = 90; sw2.Text = sws.ToText();
                r = Run(h, new List<MacroEvent> { sw2 }, wins: wins);
                int wcx = 100 + 30 + 12, wcy = 100 + 24 + 9;
                Check("縮放：以視窗為基準的範圍，位置和大小照比例換算", r.Error == "" && J(h.Log) == "M" + wcx + "," + wcy + ":LD M" + wcx + "," + wcy + ":LU",
                    J(h.Log) + " " + r.Error);
                sws.Dpi = 144; sw2.Text = sws.ToText(); sw2.Vk = 1;
                h = new FakeHost(); h.Dpi = 144; h.OffY = 100;
                h.Screen = Paste(baseScr, 400, ic150, 100 + 30, 200 + 24 - 100);
                r = Run(h, new List<MacroEvent> { sw2, Type("x") }, wins: wins);
                Check("縮放：範圍不換算時框不住（確認上面是靠換算才找到）", r.Error == "" && h.Log.Count == 2 && h.Typed() == "x", J(h.Log));

                // 一個動作存多張圖：主要的圖 100%，另外一張 150%（在 150% 的電腦上截的）
                ImageSpec mvs = ImageSpec.Parse(Img(EventType.ClickImage, ic100, 0, 0, 0, 0).Text);
                mvs.Dpi = 96; mvs.Similarity = 98; mvs.ClickDX = 4; mvs.ClickDY = -2;
                mvs.Extra.Add(new ImageVariant(144, ic150.W, ic150.H, ic150.ToBase64()));
                string mvText = mvs.ToText();
                ImageSpec mvs2 = ImageSpec.Parse(mvText);
                Check("多張圖：存檔讀回來", mvs2 != null && mvs2.Dpi == 96 && mvs2.Base64 == mvs.Base64 && mvs2.Extra.Count == 1 && mvs2.Extra[0].Dpi == 144
                    && mvs2.Extra[0].W == 24 && mvs2.Extra[0].H == 18 && mvs2.Extra[0].Base64 == ic150.ToBase64() && mvs2.ToText() == mvText
                    && mvs2.SizeText().Contains("150%") && ImageTemplate.FromBase64(mvs2.Base64) != null, mvs2 == null ? "null" : mvs2.SizeText());
                ImageSpec pk = ImageSpec.Parse(mvText);
                pk.Extra.Add(new ImageVariant(120, 20, 15, ""));
                Check("多張圖：選哪一張", pk.Pick(144).Dpi == 144 && pk.Pick(96).IsPrimary && pk.Pick(0).IsPrimary && pk.Pick(120).Dpi == 120
                    && pk.Pick(168).Dpi == 144 && pk.Pick(110).Dpi == 120 && pk.Pick(100).IsPrimary && !pk.Pick(144).IsPrimary,
                    pk.Pick(168).Dpi + " " + pk.Pick(110).Dpi + " " + pk.Pick(100).Dpi);
                Check("多張圖：舊格式沒有其他縮放的圖", ImageSpec.Parse(Img(EventType.ClickImage, ic100, 0, 0, 0, 0).Text).Extra.Count == 0
                    && !ImageSpec.Parse(Img(EventType.ClickImage, ic100, 0, 0, 0, 0).Text).SizeText().Contains("%"));

                // 150% 的電腦：用 150% 的圖（不縮放，相似度 98% 也找得到）；點擊偏移照「主要的圖」換算
                h = new FakeHost(); h.Dpi = 144;
                h.Screen = Paste(baseScr, 400, ic150, 200, 100);
                MacroEvent mc = Img(EventType.ClickImage, ic100, 0, 0, 0, 0); mc.Scan = 0; mc.Text = mvText;
                r = Run(h, new List<MacroEvent> { mc });
                Check("多張圖：150% 時用 150% 的圖", r.Error == "" && J(h.Log) == "M" + (200 + 12 + 6) + "," + (100 + 9 - 3) + ":LD M" + (200 + 12 + 6) + "," + (100 + 9 - 3) + ":LU"
                    && h.LogCount(L.T("找圖：", "Image: ")) == 0, J(h.Log) + " " + r.Error + " / " + string.Join(" | ", h.LogLines.ToArray()));
                // 100% 的電腦：用主要的圖
                h = new FakeHost(); h.Dpi = 96;
                h.Screen = Paste(baseScr, 400, ic100, 200, 100);
                r = Run(h, new List<MacroEvent> { mc });
                Check("多張圖：100% 時用主要的圖", r.Error == "" && J(h.Log) == "M" + (200 + 8 + 4) + "," + (100 + 6 - 2) + ":LD M" + (200 + 8 + 4) + "," + (100 + 6 - 2) + ":LU", J(h.Log) + " " + r.Error);
                // 175% 的電腦：沒有 175% 的圖，用最接近的 150% 那張放大
                h = new FakeHost(); h.Dpi = 168;
                h.Screen = baseScr;
                mc.Vk = 1;
                r = Run(h, new List<MacroEvent> { mc, Type("x") });
                Check("多張圖：沒有符合的縮放時，用最接近的那張縮放", r.Error == "" && h.LogCount("150%") >= 1 && h.LogCount("175%") >= 1, string.Join(" | ", h.LogLines.ToArray()));

                // 範圍換算：視窗內的位置一起換算；螢幕座標只換算大小；四周多留 2 像素
                Rectangle rgw = ImageScale.Region(new Point(100, 200), new Rectangle(10, 20, 40, 30), 1.5, true);
                Rectangle rgs = ImageScale.Region(Point.Empty, new Rectangle(500, 300, 40, 30), 1.5, false);
                Check("縮放：範圍換算", rgw == new Rectangle(113, 228, 64, 49) && rgs == new Rectangle(498, 298, 64, 49)
                    && ImageScale.Region(new Point(1, 2), new Rectangle(10, 20, 40, 30), 1, true) == new Rectangle(11, 22, 40, 30), rgw + " " + rgs);
            }

            // 以視窗為基準：整個視窗（工作區左上角 = (100, 200)，大小 120×60）
            h = new FakeHost();
            h.Screen = Paste(baseScr, 400, icon, 150, 230);
            ci = Img(EventType.ClickImage, icon, 0, 0, 0, 0, 0);
            r = Run(h, new List<MacroEvent> { ci }, wins: wins);
            Check("找圖點擊：在整個視窗裡找", r.Error == "" && J(h.Log) == "M158,236:LD M158,236:LU", J(h.Log) + " " + r.Error);
            h = new FakeHost();
            h.Screen = Paste(baseScr, 400, icon, 260, 230);           // 在視窗外面
            r = Run(h, new List<MacroEvent> { ci }, wins: wins);
            Check("找圖點擊：視窗外面的不算", r.Error != "", r.Error);

            // ---------- 定時執行 ----------
            // 2026-10-16 是星期五
            DateTime fri = new DateTime(2026, 10, 16);
            ScheduleEntry sd = new ScheduleEntry(); sd.Kind = ScheduleKind.Daily; sd.TimeOfDay = 8 * 60; sd.Days = 127;
            Check("每天：還沒到就是今天", Scheduler.NextRun(sd, fri.AddHours(7.9)) == fri.AddHours(8));
            Check("每天：剛好到點就排明天", Scheduler.NextRun(sd, fri.AddHours(8)) == fri.AddDays(1).AddHours(8));
            sd.Days = 31;   // 星期一到五
            Check("星期一到五：星期五過了排到星期一", Scheduler.NextRun(sd, fri.AddHours(9)) == fri.AddDays(3).AddHours(8));
            sd.Days = 0;
            Check("沒選星期：不會執行", Scheduler.NextRun(sd, fri) == DateTime.MaxValue);

            ScheduleEntry so = new ScheduleEntry(); so.Kind = ScheduleKind.Once; so.At = fri.AddHours(20);
            Check("一次：還沒到", Scheduler.NextRun(so, fri.AddHours(19)) == fri.AddHours(20));
            Check("一次：已經過了", Scheduler.NextRun(so, fri.AddHours(21)) == DateTime.MaxValue);

            ScheduleEntry si = new ScheduleEntry(); si.Kind = ScheduleKind.Interval; si.IntervalSec = 600; si.Days = 127;
            Check("每隔 10 分鐘", Scheduler.NextRun(si, fri.AddHours(10)) == fri.AddHours(10).AddMinutes(10));
            si.WindowStart = 9 * 60; si.WindowEnd = 18 * 60;
            Check("時段外：等到明天 09:00", Scheduler.NextRun(si, fri.AddHours(17).AddMinutes(55)) == fri.AddDays(1).AddHours(9));
            si.Days = 31;
            Check("時段 + 星期一到五：等到星期一 09:00", Scheduler.NextRun(si, fri.AddHours(17).AddMinutes(55)) == fri.AddDays(3).AddHours(9));
            si.Days = 127; si.WindowStart = 22 * 60; si.WindowEnd = 6 * 60;
            Check("跨過半夜的時段 22:00–06:00", Scheduler.NextRun(si, fri.AddHours(5).AddMinutes(55)) == fri.AddHours(22)
                && Scheduler.NextRun(si, fri.AddHours(23)) == fri.AddHours(23).AddMinutes(10));
            si.Days = 31;
            Check("跨夜時段 + 星期一到五：星期五深夜之後，星期一 00:00 就在時段裡", Scheduler.NextRun(si, fri.AddHours(23).AddMinutes(55)) == fri.AddDays(3), Scheduler.NextRun(si, fri.AddHours(23).AddMinutes(55)).ToString());
            si.Days = 127;

            // 每秒檢查
            sd = new ScheduleEntry(); sd.Kind = ScheduleKind.Daily; sd.TimeOfDay = 8 * 60;
            ScheduleAction a1 = Scheduler.Check(sd, fri.AddHours(8).AddSeconds(-1), false);
            ScheduleAction a2 = Scheduler.Check(sd, fri.AddHours(8).AddSeconds(1), false);
            Check("到點執行，下次排明天", a1 == ScheduleAction.None && a2 == ScheduleAction.Run && sd.Next == fri.AddDays(1).AddHours(8));

            sd = new ScheduleEntry(); sd.Kind = ScheduleKind.Daily; sd.TimeOfDay = 8 * 60;
            Scheduler.Check(sd, fri.AddHours(7), false);
            a1 = Scheduler.Check(sd, fri.AddHours(8).AddSeconds(1), true);
            a2 = Scheduler.Check(sd, fri.AddHours(8).AddMinutes(3), false);
            Check("忙碌時先等，空閒了再執行", a1 == ScheduleAction.Wait && a2 == ScheduleAction.Run);

            sd = new ScheduleEntry(); sd.Kind = ScheduleKind.Daily; sd.TimeOfDay = 8 * 60;
            Scheduler.Check(sd, fri.AddHours(7), false);
            Scheduler.Check(sd, fri.AddHours(8).AddSeconds(1), true);
            a2 = Scheduler.Check(sd, fri.AddHours(8).AddMinutes(6), true);
            Check("一直忙超過 5 分鐘：略過", a2 == ScheduleAction.SkippedBusy && sd.Next == fri.AddDays(1).AddHours(8) && !sd.Waiting);

            sd = new ScheduleEntry(); sd.Kind = ScheduleKind.Daily; sd.TimeOfDay = 8 * 60;
            Scheduler.Check(sd, fri.AddHours(7), false);
            a2 = Scheduler.Check(sd, fri.AddHours(8).AddMinutes(30), false);    // 電腦睡眠醒來
            Check("錯過超過 5 分鐘：不補做", a2 == ScheduleAction.Missed && sd.Next == fri.AddDays(1).AddHours(8));

            si = new ScheduleEntry(); si.Kind = ScheduleKind.Interval; si.IntervalSec = 600;
            Scheduler.Check(si, fri.AddHours(10), false);                       // 下次 10:10
            a1 = Scheduler.Check(si, fri.AddHours(10).AddMinutes(10).AddSeconds(2), false);
            Check("每隔：從預定時間往後算，不會越跑越晚", a1 == ScheduleAction.Run && si.Next == fri.AddHours(10).AddMinutes(20));
            a1 = Scheduler.Check(si, fri.AddHours(10).AddMinutes(20).AddSeconds(1), true);
            Check("每隔：忙碌時略過，不排隊", a1 == ScheduleAction.SkippedBusy && si.Next == fri.AddHours(10).AddMinutes(30));
            a1 = Scheduler.Check(si, fri.AddHours(12), false);                  // 睡眠醒來
            Check("每隔：睡眠醒來不補跑（略過），從現在重新算", a1 == ScheduleAction.Missed && si.Next == fri.AddHours(12).AddMinutes(10), a1 + " " + si.Next);
            a1 = Scheduler.Check(si, fri.AddHours(12).AddMinutes(10).AddSeconds(1), false);
            Check("每隔：醒來後下一次照常執行", a1 == ScheduleAction.Run && si.Next == fri.AddHours(12).AddMinutes(20), a1 + " " + si.Next);

            so = new ScheduleEntry(); so.Kind = ScheduleKind.Once; so.At = fri.AddHours(20);
            Scheduler.Check(so, fri.AddHours(19), false);
            a1 = Scheduler.Check(so, fri.AddHours(20).AddSeconds(1), false);
            Check("一次：執行後停用", a1 == ScheduleAction.Run && !so.Enabled && so.Next == DateTime.MaxValue);

            ScheduleEntry sl = new ScheduleEntry(); sl.Slot = 7; sl.Kind = ScheduleKind.Interval; sl.IntervalSec = 90; sl.Days = 31;
            ScheduleEntry back = ScheduleEntry.FromLine(sl.ToLine());
            Check("排程存檔讀檔（沒有時段）", back != null && back.Slot == 7 && back.Kind == ScheduleKind.Interval && back.IntervalSec == 90
                && back.Days == 31 && back.WindowStart == -1 && back.ToLine() == sl.ToLine(), sl.ToLine());
            sl.WindowStart = 22 * 60; sl.WindowEnd = 6 * 60 + 30; sl.Enabled = false;
            back = ScheduleEntry.FromLine(sl.ToLine());
            Check("排程存檔讀檔（有時段、停用）", back != null && !back.Enabled && back.WindowEnd == 390 && back.Describe() == sl.Describe(), sl.Describe());
            Check("排程格式不對傳回 null", ScheduleEntry.FromLine("sch\t1\t99\tdaily") == null && ScheduleEntry.ParseTime("25:00") == -1);

            // ---------- 可攜式路徑 ----------
            string inside = Path.Combine(Path.Combine(AppPaths.BaseDir, "Macros"), "f.mcr");
            string stored = AppPaths.ToStored(inside);
            Check("磁碟根目錄保留結尾的 \\", AppPaths.TrimBase("F:\\") == "F:\\" && AppPaths.TrimBase("C:\\app\\") == "C:\\app");
            {
                MacroSlot[] useSlots = Slots();
                for (int i = 0; i < 2; i++) { WindowRef useWin = new WindowRef(); useWin.Id = i; useWin.Process = "p" + i; useSlots[0].Windows.Add(useWin); }
                MacroEvent useClick = Click(EventType.LeftDown, 1, 1); useClick.Win = 0;
                useSlots[0].Events.Add(useClick);
                PlayPlan usePlan;
                string useErr = PlayBuilder.Build(useSlots, 1, PlayRange.All, null, out usePlan);
                Check("播放只帶實際用到的視窗，而且是複本", useErr == "" && usePlan.Windows.Count == 1 && usePlan.Windows.ContainsKey(0) && usePlan.Windows[0] != useSlots[0].Windows[0], useErr);
            }
            {
                string b2Up = Path.GetTempFileName();
                File.WriteAllText(b2Up, "a\tb\r\n1\t2\r\n", Encoding.Unicode);
                DataFile b2Ud;
                using (FileStream b2Held = new FileStream(b2Up, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                    b2Ud = DataFile.Load(b2Up, true);
                Check("資料：UTF-16 的檔案、別的程式開著時也讀得到", b2Ud.Rows.Count == 1 && b2Ud.NamesText().Contains("a"), b2Ud.Rows.Count + " " + b2Ud.NamesText());
                File.Delete(b2Up);

                string b2Cdir = Path.Combine(Path.GetTempPath(), "mr_cnt_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(b2Cdir);
                MacroSlot b2Cs1 = new MacroSlot();
                b2Cs1.Events.Add(Type("a"));
                b2Cs1.SaveCounters(new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>("#獎", 3) });
                b2Cs1.Save(Path.Combine(b2Cdir, "c.mcr"));
                MacroSlot b2Cs2 = new MacroSlot();
                b2Cs2.Load(Path.Combine(b2Cdir, "c.mcr"));
                List<KeyValuePair<string, long>> b2Got = b2Cs2.LoadCounters();
                Check("計數：存檔前累積的寫進檔案，# 開頭的名稱讀得回來", b2Got.Count == 1 && b2Got[0].Key == "#獎" && b2Got[0].Value == 3);
                b2Cs2.SaveCounters(b2Got);
                b2Cs2.Save(Path.Combine(b2Cdir, "other.mcr"));
                Check("計數：另存新檔不帶走原本檔案的計數", b2Cs2.LoadCounters().Count == 0);
                b2Cs2.Load(Path.Combine(b2Cdir, "c.mcr"));
                File.WriteAllText(b2Cs2.CountersPath() + ".tmp", "x\t9\r\n");
                b2Cs2.ResetCounters();
                Check("計數：歸零連暫存檔一起刪", b2Cs2.LoadCounters().Count == 0 && !File.Exists(b2Cs2.CountersPath() + ".tmp"));
                Directory.Delete(b2Cdir, true);

                MacroSlot[] b2Mw = Slots();
                MacroEvent b2Lost = Click(EventType.LeftDown, 1, 1); b2Lost.Win = 7;
                b2Mw[1].Events.Add(b2Lost);
                b2Mw[0].Events.Add(Call(2));
                PlayPlan b2Lp;
                Check("呼叫巨集：視窗資料遺失時不偷偷改用螢幕座標", PlayBuilder.Build(b2Mw, 1, PlayRange.All, null, out b2Lp) != "");

                MacroSlot[] b2Ei = Slots();
                b2Ei[0].Events.AddRange(new MacroEvent[] { Cond(EventType.If), Off(Cond(EventType.If)), Ev(EventType.Else), Off(Ev(EventType.EndIf)), Ev(EventType.EndIf) });
                Check("停用「如果」但留著「否則」要擋下來", PlayBuilder.Build(b2Ei, 1, PlayRange.All, null, out b2Lp) != "");

                Check("英文單數：熱鍵裡的 1 不改、新增的名詞", L.Singular("Ctrl+1 records") == "Ctrl+1 records"
                    && L.Singular("1 breakpoints, 1 macro calls, 1 window ids") == "1 breakpoint, 1 macro call, 1 window id");
                bool b2Wr;
                ListSearch.Pick(new List<int> { 2 }, -1, false, false, out b2Wr);
                Check("搜尋：沒有選取時往回找不算繞回", !b2Wr);
            }
            Check("延遲調整：固定、比例、加減、上下限", DelayEdit.Apply(200, DelayEdit.Set, 50) == 50
                && DelayEdit.Apply(201, DelayEdit.Scale, 150) == 302 && DelayEdit.Apply(3600000, DelayEdit.Scale, 200) == 3600000
                && DelayEdit.Apply(100, DelayEdit.Add, -300) == 0 && DelayEdit.Apply(100, DelayEdit.Add, 40) == 140
                && DelayEdit.Apply(2000, DelayEdit.AtMost, 500) == 500 && DelayEdit.Apply(20, DelayEdit.AtMost, 500) == 20
                && DelayEdit.Apply(20, DelayEdit.AtLeast, 100) == 100 && DelayEdit.Apply(900, DelayEdit.AtLeast, 100) == 900);
            Check("程式資料夾裡的巨集記相對路徑", stored == Path.Combine("Macros", "f.mcr") && AppPaths.FromStored(stored) == inside, stored);
            string outside = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "x.mcr"));
            Check("程式資料夾外的巨集記完整路徑", AppPaths.ToStored(outside) == outside && AppPaths.FromStored(outside) == outside);
            string probe = AppPaths.DataDir("portable_test", "portable_test");
            Check("資料夾放在程式旁邊", probe == Path.Combine(AppPaths.BaseDir, "portable_test") && Directory.Exists(probe), probe);
            try { Directory.Delete(probe, true); } catch { }

            // ---------- 停用動作 / 播放範圍 / 呼叫巨集 ----------
            {
                MacroEvent de = Type("x"); de.Disabled = true;
                MacroEvent dl = MacroEvent.FromLine(de.ToLine());
                string old13 = string.Join("\t", de.ToLine().Split('\t'), 0, 13);
                MacroEvent d13 = MacroEvent.FromLine(old13);
                Check("停用：存檔第 14 欄讀回來", dl.Disabled && de.ToLine().Split('\t').Length == 14 && !d13.Disabled && d13.Text == "x", de.ToLine());

                MacroSlot[] ms9 = Slots();
                PlayPlan plan;
                string perr;
                ms9[0].Events.AddRange(new MacroEvent[] { Type("a"), Off(Type("b")), Type("c") });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("停用：播放時跳過", perr == "" && h.Typed() == "ac" && string.Join(",", plan.Lines.ToArray()) == "1,3", perr + " " + h.Typed());

                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Off(Cond(EventType.If)), Off(Type("x")), Off(Ev(EventType.EndIf)), Type("y") });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("停用：整個如果區塊", perr == "" && h.Typed() == "y" && h.ColorReads == 0, perr + " " + h.Typed());

                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Cond(EventType.If), Type("x"), Off(Ev(EventType.EndIf)), Type("y") });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("停用：只停用結束如果會被擋下", perr.Contains(L.T("拆開", "split")), perr);

                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Off(Type("a")), Off(Type("b")) });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("停用：全部停用不能播放", perr != "", perr);

                // 從選取處開始
                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Type("a"), Type("b"), Type("c") });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.FromRow, new List<int> { 1 }, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("從選取處開始播放", perr == "" && plan.StartPc == 1 && h.Typed() == "bc", perr + " " + h.Typed());

                ms9[0].Events[1].Disabled = true;
                perr = PlayBuilder.Build(ms9, 1, PlayRange.FromRow, new List<int> { 1 }, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("從停用的動作開始：從下一個啟用的開始", perr == "" && h.Typed() == "c", perr + " " + h.Typed());

                ms9[0].Events[2].Disabled = true;
                perr = PlayBuilder.Build(ms9, 1, PlayRange.FromRow, new List<int> { 1 }, out plan);
                Check("選取處之後都停用：不能播放", perr != "", perr);

                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Loop(3), Type("a"), Type("b"), Ev(EventType.EndLoop), Type("z") });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.FromRow, new List<int> { 2 }, out plan);
                h = new FakeHost(); r = RunPlan(h, plan, 2);
                Check("從迴圈中間開始：這一圈算第 1 圈，第 2 輪從頭", perr == "" && h.Typed() == "bababz" + "abababz", perr + " " + h.Typed());

                // 只播放選取的動作
                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Type("a"), Cond(EventType.If), Type("x"), Ev(EventType.EndIf), Type("c") });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.Selection, new List<int> { 4, 0 }, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("只播放選取的動作", perr == "" && h.Typed() == "ac" && string.Join(",", plan.Lines.ToArray()) == "1,5", perr + " " + h.Typed());
                perr = PlayBuilder.Build(ms9, 1, PlayRange.Selection, new List<int> { 1, 2 }, out plan);
                Check("只選了如果、沒選結束如果：擋下", perr.Contains(L.T("完整的區塊", "complete block")), perr);
                h = new FakeHost(); h.Color = (x, y, n) => Red;
                perr = PlayBuilder.Build(ms9, 1, PlayRange.Selection, new List<int> { 1, 2, 3 }, out plan);
                r = RunPlan(h, plan);
                Check("選取整個如果區塊", perr == "" && h.Typed() == "x", perr + " " + h.Typed());

                // 呼叫巨集
                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Type("a"), Call(2), Type("c") });
                ms9[1].Events.AddRange(new MacroEvent[] { Type("b"), Off(Type("q")), Type("b") });
                ms9[1].Loops = 5;
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                h = new FakeHost(); r = RunPlan(h, plan, 1, true);
                Check("呼叫巨集：像副程式，被呼叫的只跑一次", perr == "" && h.Typed() == "abbc" && plan.Calls == 1
                    && string.Join(",", plan.Lines.ToArray()) == "1,2,2→#2:1,2→#2:3,3", perr + " " + h.Typed() + " " + string.Join(",", plan.Lines.ToArray()));
                bool lineSeen = false;
                foreach (string ln in h.LogLines) if (ln.Contains("#2→#2:3")) lineSeen = true;
                Check("呼叫巨集：紀錄寫出原本的行號", lineSeen, string.Join(" | ", h.LogLines.ToArray()));

                ms9 = Slots();
                ms9[0].Events.AddRange(new MacroEvent[] { Call(2) });
                ms9[1].Events.AddRange(new MacroEvent[] { Call(3) });
                ms9[2].Events.AddRange(new MacroEvent[] { Type("z") });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("呼叫巨集：一層包一層", perr == "" && h.Typed() == "z" && plan.Lines[plan.Lines.Count - 1] == "1→#2:1→#3:1" && plan.Calls == 2,
                    perr + " " + string.Join(",", plan.Lines.ToArray()));
                Check("呼叫巨集：會不會呼叫到", PlayBuilder.Reaches(ms9, 1, 3) && !PlayBuilder.Reaches(ms9, 3, 1) && PlayBuilder.Reaches(ms9, 2, 2));

                ms9[2].Events.Add(Call(1));
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("呼叫巨集：互相呼叫被擋下", perr.Contains("#1 → #2 → #3 → #1"), perr);
                ms9[2].Events[1].Disabled = true;
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("呼叫巨集：停用的呼叫不展開", perr == "" && plan.Calls == 2 && !PlayBuilder.Reaches(ms9, 3, 1), perr);

                ms9 = Slots();
                ms9[0].Events.Add(Call(1));
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("呼叫巨集：呼叫自己被擋下", perr.Contains("#1 → #1"), perr);

                ms9 = Slots();
                ms9[0].Events.Add(Call(4));
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("呼叫巨集：空的格子", perr.Contains("4") && perr != "", perr);
                ms9[3].Events.AddRange(new MacroEvent[] { Type("a"), Ev(EventType.EndLoop) });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("呼叫巨集：被呼叫的流程有錯", perr.Contains("#4") && perr.Contains("2"), perr);

                ms9 = Slots();
                for (int i = 0; i < 10; i++) ms9[i].Events.Add(Call(i + 2));
                ms9[10].Events.Add(Type("k"));
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                Check("呼叫巨集：超過 10 層被擋下", perr.Contains("10"), perr);
                perr = PlayBuilder.Build(ms9, 2, PlayRange.All, null, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("呼叫巨集：剛好 10 層可以", perr == "" && h.Typed() == "k", perr);

                // 視窗重新編號：兩格都有編號 0 的視窗
                ms9 = Slots();
                WindowRef wa = new WindowRef(); wa.Id = 0; wa.Process = "notepad"; ms9[0].Windows.Add(wa);
                WindowRef wb = new WindowRef(); wb.Id = 0; wb.Process = "calc"; ms9[1].Windows.Add(wb);
                MacroEvent ca = Click(EventType.LeftDown, 0, 0); ca.Win = 0; ca.RelX = 1; ca.RelY = 1;
                MacroEvent cb = Click(EventType.LeftDown, 0, 0); cb.Win = 0; cb.RelX = 2; cb.RelY = 2;
                ms9[0].Events.AddRange(new MacroEvent[] { ca, Call(2) });
                ms9[1].Events.AddRange(new MacroEvent[] { cb });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                MacroEvent cb2 = plan.Events[plan.Events.Count - 1];
                Check("呼叫巨集：視窗重新編號", perr == "" && plan.Windows.Count == 2 && plan.Events[0].Win == 0 && cb2.Win == 1
                    && plan.Windows[1].Process == "calc" && ms9[1].Events[0].Win == 0 && ms9[1].Windows[0].Id == 0, perr);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("呼叫巨集：視窗座標照樣換算", h.Log.Contains("M101,201:LD") && h.Log.Contains("M102,202:LD"), J(h.Log));

                // 計數共用、放在迴圈裡呼叫
                ms9 = Slots();
                MacroEvent inc = Ev(EventType.Counter); inc.Text = "n"; inc.Param = 1;
                ms9[0].Events.AddRange(new MacroEvent[] { Loop(3), Call(2), Ev(EventType.EndLoop) });
                ms9[1].Events.AddRange(new MacroEvent[] { Loop(2), Type("a"), Ev(EventType.EndLoop), inc });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                h = new FakeHost(); r = RunPlan(h, plan);
                Check("呼叫巨集：放在迴圈裡、計數共用", perr == "" && h.Typed() == "aaaaaa" && r.Counters.StartsWith("n 3"), perr + " " + h.Typed() + " " + r.Counters);

                // 出錯時寫原本的行號
                ms9 = Slots();
                MacroEvent cw2 = Click(EventType.LeftDown, 0, 0); cw2.Win = 0;
                WindowRef wgone = new WindowRef(); wgone.Id = 0; wgone.Process = "gone"; ms9[1].Windows.Add(wgone);
                ms9[0].Events.AddRange(new MacroEvent[] { Type("a"), Call(2) });
                ms9[1].Events.AddRange(new MacroEvent[] { Type("b"), cw2 });
                perr = PlayBuilder.Build(ms9, 1, PlayRange.All, null, out plan);
                h = new FakeHost(); h.WindowExists = false; r = RunPlan(h, plan, 1, false, 50);
                Check("呼叫巨集：錯誤訊息寫原本的行號", r.Error.Contains("2→#2:2"), r.Error);
            }

            // ---------- 螢幕鎖定 ----------
            {
                string lk = L.T("螢幕已鎖定", "the screen is locked");
                h = new FakeHost(); h.Lock = n => n >= 3 && n < 8 ? lk : "";
                r = RunLock(h, new List<MacroEvent> { Type("a"), Type("b"), Type("c") }, true);
                string all = string.Join(" | ", h.LogLines.ToArray());
                Check("鎖定：暫停，解鎖後繼續", h.Typed() == "abc" && r.Error == "" && !r.Cancelled
                    && all.Contains(L.T("暫停播放", "paused")) && all.Contains(L.T("暫停了 1 次", "Screen-lock pauses: 1"))
                    && h.Warnings.Count == 1 && h.Warnings[0].Contains(L.T("已解鎖", "Unlocked")), h.Typed() + " " + all);

                h = new FakeHost(); h.Lock = n => n >= 3 ? lk : "";
                r = RunLock(h, new List<MacroEvent> { Type("a"), Type("b"), Type("c") }, false);
                Check("鎖定：選擇停止播放", h.Typed() == "a" && !r.Cancelled && r.Error.Contains(L.T("螢幕已鎖定", "The screen is locked"))
                    && r.Error.Contains(L.T("已停止播放", "Playback stopped")), h.Typed() + " / " + r.Error);

                h = new FakeHost(); h.Lock = n => n >= 2 && n < 6 ? lk : "";
                r = RunLock(h, new List<MacroEvent> { Key(EventType.KeyDown, 17), Type("x"), Key(EventType.KeyUp, 17) }, true);
                Check("鎖定：解鎖後先放開按著的鍵，繼續時再按回去", J(h.Log) == "K17d K17u K17d Uxd Uxu K17u" && r.Error == "", J(h.Log));

                h = new FakeHost(); h.Lock = n => n >= 2 && n < 6 ? lk : "";
                h.Color = (x, y, n) => n >= 2 ? Red : 0;
                r = RunLock(h, new List<MacroEvent> { Cond(EventType.If), Type("y"), Ev(EventType.Else), Type("n"), Ev(EventType.EndIf) }, true);
                Check("鎖定：判斷到一半鎖定，解鎖後重新判斷", h.Typed() == "y" && h.ColorReads == 2 && r.Error == "", h.Typed() + " reads=" + h.ColorReads);

                h = new FakeHost(); h.Lock = n => n >= 3 && n < 6 ? lk : "";
                r = RunLock(h, new List<MacroEvent> { Type("hello") }, true);
                Check("鎖定：打字打到一半，解鎖後接著打", h.Typed() == "hello" && r.Error == "", h.Typed());

                h = new FakeHost(); h.Lock = n => lk;
                Stopwatch lsw = Stopwatch.StartNew();
                Player lp = new Player(h);
                PlayResult lr = null;
                Thread lt = new Thread(delegate() {
                    FlowInfo lf; List<MacroEvent> le = new List<MacroEvent> { Type("z") }; MacroFlow.Analyze(le, out lf);
                    PlayJob lj = new PlayJob(); lj.Label = "#T"; lj.Macro = le.ToArray(); lj.Flow = lf; lj.Windows = new Dictionary<int, WindowRef>();
                    lj.LockPollMs = 10; lr = lp.Run(lj); });
                lt.Start();
                Thread.Sleep(150);
                lp.Stop();
                lt.Join(2000);
                Check("鎖定：暫停中可以停止", lr != null && lr.Cancelled && h.Typed() == "" && lsw.ElapsedMilliseconds < 1500,
                    lr == null ? "null" : lr.Error);
            }

            // ---------- 動作清單搜尋 ----------
            {
                List<string> rows = new List<string> { "註解  登入", "輸入文字  Hello World", "按下  A", "計數  中獎 加 1", "輸入文字  hello again", "（停用）按下  B" };
                Check("搜尋：不分大小寫", string.Join(",", ListSearch.FindAll(rows, "HELLO").ConvertAll(x => x.ToString()).ToArray()) == "1,4");
                Check("搜尋：好幾個字都要出現", string.Join(",", ListSearch.FindAll(rows, "hello  world").ConvertAll(x => x.ToString()).ToArray()) == "1"
                    && ListSearch.FindAll(rows, "中獎\u3000加").Count == 1 && ListSearch.FindAll(rows, "停用").Count == 1);
                Check("搜尋：空白不算找", ListSearch.FindAll(rows, "   ").Count == 0 && ListSearch.FindAll(rows, "沒有這個字").Count == 0);
                List<int> hits = new List<int> { 1, 4, 7 };
                bool wr;
                int k1 = ListSearch.Pick(hits, 1, true, false, out wr);
                int k2 = ListSearch.Pick(hits, 1, true, true, out wr);
                int k3 = ListSearch.Pick(hits, 7, true, false, out wr);
                bool w3 = wr;
                int k4 = ListSearch.Pick(hits, 1, false, false, out wr);
                bool w4 = wr;
                int k5 = ListSearch.Pick(hits, -1, true, true, out wr);
                bool w5 = wr;
                Check("搜尋：下一個、上一個、繞回", k1 == 1 && k2 == 0 && k3 == 0 && w3 && k4 == 2 && w4 && k5 == 0 && !w5,
                    k1 + " " + k2 + " " + k3 + " " + k4 + " " + k5);
                Check("搜尋：#12 跳到第 12 行", ListSearch.RowJump("#12", 20) == 11 && ListSearch.RowJump("＃3", 20) == 2
                    && ListSearch.RowJump("#0", 20) == -1 && ListSearch.RowJump("#21", 20) == -1 && ListSearch.RowJump("#a", 20) == -1
                    && ListSearch.RowJump("12", 20) == -1);
            }

            // ---------- 暫停 / 繼續 ----------
            {
                h = new FakeHost();
                List<MacroEvent> pe = new List<MacroEvent> { Key(EventType.KeyDown, 17), Ev(EventType.Wait), Key(EventType.KeyUp, 17), Type("z") };
                pe[1].Data = 400;
                FlowInfo pf; MacroFlow.Analyze(pe, out pf);
                PlayJob pj = new PlayJob(); pj.Label = "#T"; pj.Macro = pe.ToArray(); pj.Flow = pf; pj.Windows = new Dictionary<int, WindowRef>();
                pj.PauseResumeMs = 100;
                Player pp = new Player(h);
                PlayResult pres = null;
                Stopwatch psw = Stopwatch.StartNew();
                Thread pt = new Thread(delegate() { pres = pp.Run(pj); });
                pt.Start();
                Thread.Sleep(150);
                bool nowPaused = pp.TogglePause();
                Thread.Sleep(500);
                string midLog = J(h.Log);
                pp.TogglePause();
                pt.Join(5000);
                long took = psw.ElapsedMilliseconds;
                string pauseLog = string.Join(" | ", h.LogLines.ToArray());
                Check("暫停：等待中暫停，放開按著的鍵，繼續後接著播", nowPaused && pres != null && pres.Error == "" && !pres.Cancelled
                    && midLog == "K17d K17u" && h.Typed() == "z" && took >= 950
                    && pauseLog.Contains(L.T("使用者暫停", "Paused by the user")) && pauseLog.Contains(L.T("暫停了 1 次", "1 time,")),
                    midLog + " / took " + took + " / " + pauseLog);

                h = new FakeHost();
                List<MacroEvent> pe2 = new List<MacroEvent> { Ev(EventType.Wait), Type("z") };
                pe2[0].Data = 300;
                MacroFlow.Analyze(pe2, out pf);
                pj = new PlayJob(); pj.Label = "#T"; pj.Macro = pe2.ToArray(); pj.Flow = pf; pj.Windows = new Dictionary<int, WindowRef>();
                pp = new Player(h);
                pres = null;
                psw = Stopwatch.StartNew();
                pt = new Thread(delegate() { pres = pp.Run(pj); });
                pt.Start();
                Thread.Sleep(100);
                pp.TogglePause();
                Thread.Sleep(200);
                pp.Stop();
                pt.Join(3000);
                Check("暫停：暫停中可以停止", pres != null && pres.Cancelled && h.Typed() == "" && psw.ElapsedMilliseconds < 1500, pres == null ? "null" : pres.Error);
            }

            // ---------- 復原 / 重做：試著修改失敗時完整還原 ----------
            {
                MacroSlot us = new MacroSlot();
                us.Events.Add(Type("a"));
                us.PushUndo(us.Take("1"));
                us.Events.Add(Type("b"));
                us.RedoStack.Add(us.Take("redo"));
                MacroSlot.UndoMark um = us.Mark();
                us.PushUndo(us.Take("try"));
                us.Events.Add(Type("c"));
                us.Rollback(um);
                Check("復原：失敗的嘗試還原內容與重做紀錄", us.Events.Count == 2 && us.UndoStack.Count == 1 && us.RedoStack.Count == 1 && us.RedoStack[0].Desc == "redo");

                MacroSlot uf = new MacroSlot();
                for (int i = 0; i < MacroSlot.MaxUndo; i++) uf.PushUndo(uf.Take("s" + i));
                MacroSlot.UndoMark um2 = uf.Mark();
                uf.PushUndo(uf.Take("try"));
                uf.Rollback(um2);
                Check("復原：滿 50 步時，最舊的一步也還原", uf.UndoStack.Count == MacroSlot.MaxUndo && uf.UndoStack[0].Desc == "s0"
                    && uf.UndoStack[uf.UndoStack.Count - 1].Desc == "s49", uf.UndoStack[0].Desc);
            }

            // ---------- 找圖：比對計畫沿用 ----------
            {
                int[] pscr = Noise(60, 40, 7);
                ImageTemplate ptpl = Crop(pscr, 60, 10, 10, 8, 6);
                SearchPlan pa = ImageSearch.Plan(ptpl, 60, 95, false);
                SearchPlan pb = ImageSearch.Plan(ptpl, 60, 95, false);
                SearchPlan pc2 = ImageSearch.Plan(ptpl, 80, 95, false);
                SearchPlan pd = ImageSearch.Plan(ptpl, 80, 90, false);
                int pfx, pfy;
                bool pfound = ImageSearch.Find(pscr, 60, 40, ptpl, 0, 95, out pfx, out pfy);
                Check("找圖：條件一樣沿用比對計畫，換條件重算", object.ReferenceEquals(pa, pb) && !object.ReferenceEquals(pa, pc2) && !object.ReferenceEquals(pc2, pd)
                    && pfound && pfx == 10 && pfy == 10);
            }

            // ---------- 設定檔的選項 ----------
            {
                string cok1, cov1, cok2, cov2, cok3, cov3, cok4, cov4;
                bool cp1 = MainForm.ParseOption("opt\tlang\t\r", out cok1, out cov1);
                bool cp2 = MainForm.ParseOption("opt\tlang", out cok2, out cov2);
                bool cp3 = MainForm.ParseOption("opt\tmoves\t1", out cok3, out cov3);
                bool cp4 = MainForm.ParseOption("opt\t\t1", out cok4, out cov4);
                Check("設定檔：空值的選項讀回來是空字串，不會被當成沒有設定", cp1 && cok1 == "lang" && cov1 == "" && cp2 && cov2 == ""
                    && cp3 && cok3 == "moves" && cov3 == "1" && !cp4, cov1 + "|" + cov2 + "|" + cov3);
            }

            // ---------- 等待中螢幕鎖定：鎖定的時間不算進「最多等」，但也不會整個從頭算 ----------
            {
                Stopwatch lockClock = new Stopwatch();
                h = new FakeHost();
                h.Lock = n => lockClock.IsRunning && lockClock.ElapsedMilliseconds >= 400 && lockClock.ElapsedMilliseconds < 1000 ? "螢幕已鎖定" : "";
                MacroEvent lwc = Cond(EventType.WaitColor); lwc.Param = 1000;          // 最多等 1 秒，一直等不到
                List<MacroEvent> lev = new List<MacroEvent> { lwc, Type("x") };
                FlowInfo lfl; MacroFlow.Analyze(lev, out lfl);
                PlayJob ljb = new PlayJob(); ljb.Label = "#T"; ljb.Macro = lev.ToArray(); ljb.Flow = lfl; ljb.Windows = new Dictionary<int, WindowRef>();
                ljb.LockPause = true; ljb.LockPollMs = 10; ljb.ResumeDelayMs = 50;
                lockClock.Start();
                r = new Player(h).Run(ljb);
                long lockedTotal = lockClock.ElapsedMilliseconds;
                // 等了 0.4 秒 → 鎖定 0.6 秒 → 解鎖倒數 0.05 秒 → 再等剩下的 0.6 秒：共約 1.65 秒（舊的做法從頭算是約 2.05 秒）
                Check("等待中鎖定：鎖定的時間不算，剩下的照等（不從頭算）", r.Error != "" && h.Typed() == "" && lockedTotal >= 1550 && lockedTotal < 1900,
                    lockedTotal + " ms / " + r.Error + " / " + string.Join(" | ", h.LogLines.ToArray()));
            }

            // 等待中鎖定：紀錄裡的「等了幾毫秒」也不含鎖定的時間
            {
                Stopwatch lc2 = new Stopwatch();
                h = new FakeHost();
                h.Lock = n => lc2.IsRunning && lc2.ElapsedMilliseconds >= 300 && lc2.ElapsedMilliseconds < 900 ? "螢幕已鎖定" : "";
                h.Color = (x, y, n) => lc2.ElapsedMilliseconds >= 1300 ? Red : 0;
                MacroEvent lwc2 = Cond(EventType.WaitColor); lwc2.Param = 5000;
                List<MacroEvent> lev2 = new List<MacroEvent> { lwc2 };
                FlowInfo lfl2; MacroFlow.Analyze(lev2, out lfl2);
                PlayJob ljb2 = new PlayJob(); ljb2.Label = "#T"; ljb2.Macro = lev2.ToArray(); ljb2.Flow = lfl2; ljb2.Windows = new Dictionary<int, WindowRef>();
                ljb2.LockPause = true; ljb2.LockPollMs = 10; ljb2.ResumeDelayMs = 50;
                lc2.Start();
                r = new Player(h).Run(ljb2);
                string metLine = h.LogLines.Find(l => l.Contains(L.T("成立，等了", "met after")));
                int waitedShown = -1;
                if (metLine != null)
                {
                    System.Text.RegularExpressions.Match wm = System.Text.RegularExpressions.Regex.Match(metLine, L.T(@"等了 (\d+) 毫秒", @"met after (\d+) ms"));
                    if (wm.Success) waitedShown = int.Parse(wm.Groups[1].Value);
                }
                // 實際經過約 1.3 秒，其中鎖定 + 解鎖倒數約 0.65 秒：紀錄應該寫 0.6～0.75 秒左右，不是 1.3 秒
                Check("等待中鎖定：紀錄的等待毫秒數不含鎖定時間", r.Error == "" && waitedShown >= 450 && waitedShown < 900, waitedShown + " / " + metLine);
            }

            // 判斷顏色的那一瞬間螢幕鎖定：解鎖後重做這個動作，後面的延遲照原本的間隔，這個動作的延遲也不會加兩次
            {
                Func<int, long> lockRun = delegate(int ifDelay)
                {
                    Stopwatch lk = new Stopwatch();
                    FakeHost lh = new FakeHost();
                    lh.Lock = n => lk.IsRunning && lk.ElapsedMilliseconds < 400 ? "螢幕已鎖定" : "";
                    lh.Color = (x, y, n) => { if (!lk.IsRunning) lk.Start(); return 0; };     // 第一次讀顏色時鎖定
                    MacroEvent lif = Cond(EventType.If); lif.Delay = ifDelay;
                    MacroEvent tb = Type("b"); tb.Delay = 300;
                    MacroEvent tc = Type("c"); tc.Delay = 300;
                    List<MacroEvent> lv = new List<MacroEvent> { lif, Type("a"), Ev(EventType.EndIf), tb, tc };
                    FlowInfo lf; MacroFlow.Analyze(lv, out lf);
                    PlayJob lj = new PlayJob(); lj.Label = "#T"; lj.Macro = lv.ToArray(); lj.Flow = lf; lj.Windows = new Dictionary<int, WindowRef>();
                    lj.LockPause = true; lj.LockPollMs = 10; lj.ResumeDelayMs = 50;
                    Stopwatch total = Stopwatch.StartNew();
                    PlayResult lr = new Player(lh).Run(lj);
                    return lr.Error == "" && lh.Typed() == "bc" ? total.ElapsedMilliseconds : -1;
                };
                long t0ms = lockRun(0), t300 = lockRun(300);
                // 鎖定 0.4 秒 + 解鎖倒數 0.05 秒 + b、c 各 0.3 秒 ≈ 1.05 秒（舊的做法 b、c 的延遲被吃掉，約 0.6 秒）；
                // 「如果」本身延遲 0.3 秒時再多 0.3 秒（舊的做法加兩次）
                Check("鎖定後重做同一個動作：後面的延遲照原本的間隔、延遲不加兩次", t0ms >= 1000 && t0ms < 1250 && t300 >= 1300 && t300 < 1550,
                    t0ms + " / " + t300);
            }

            // 找圖範圍伸到視窗外（截圖位置附近 ±50、圖示靠近視窗左上角）：檢查有沒有被擋住時用視窗裡面的點，不會誤判
            {
                h = new FakeHost();       // 視窗工作區左上角 (100, 200)，大小 120×60
                h.TopAt = pt => pt.X >= 100 && pt.Y >= 200 && pt.X < 220 && pt.Y < 260;   // 視窗外面是別的東西
                ImageTemplate edgeIcon = Crop(Noise(20, 20, 31), 20, 0, 0, 16, 12);
                h.Screen = Paste(baseScr, 400, edgeIcon, 110, 210);                   // 圖示在視窗內 (10, 10)
                MacroEvent ei = Img(EventType.ClickImage, edgeIcon, 0, 0, 66, 42, 0); ei.RelX = -40; ei.RelY = -20;   // 範圍左上角在視窗外
                r = Run(h, new List<MacroEvent> { ei }, wins: wins);
                Check("找圖：範圍伸到視窗外時，不會誤判視窗被擋住", r.Error == "" && J(h.Log) == "M118,216:LD M118,216:LU", J(h.Log) + " " + r.Error);
            }

            // 排程：睡眠醒來時剛好在忙，也算「錯過」（不是「忙碌略過」）
            {
                DateTime d0 = new DateTime(2026, 10, 23, 7, 0, 0);
                ScheduleEntry sb2 = new ScheduleEntry(); sb2.Kind = ScheduleKind.Daily; sb2.TimeOfDay = 8 * 60; sb2.Days = 127;
                Scheduler.Check(sb2, d0, false);
                ScheduleAction sa = Scheduler.Check(sb2, d0.AddHours(1).AddMinutes(30), true);
                ScheduleEntry sb3 = new ScheduleEntry(); sb3.Kind = ScheduleKind.Daily; sb3.TimeOfDay = 8 * 60; sb3.Days = 127;
                Scheduler.Check(sb3, d0, false);
                ScheduleAction sw1 = Scheduler.Check(sb3, d0.AddHours(1).AddSeconds(1), true);
                ScheduleAction sw2 = Scheduler.Check(sb3, d0.AddHours(1).AddMinutes(6), true);
                Check("排程：醒來時在忙算錯過；到時間就在忙、等太久才算忙碌略過", sa == ScheduleAction.Missed && sw1 == ScheduleAction.Wait && sw2 == ScheduleAction.SkippedBusy,
                    sa + " " + sw1 + " " + sw2);
            }

            // ---------- 英文單複數 ----------
            Check("英文：數字是 1 時用單數", L.Singular("(1 actions)") == "(1 action)" && L.Singular("(11 actions)") == "(11 actions)"
                && L.Singular("1 rounds done, 21 rounds") == "1 round done, 21 rounds" && L.Singular("1 more steps") == "1 more step"
                && L.Singular("queried 1 times") == "queried 1 time" && L.Singular("F1 macros") == "F1 macros" && L.Singular("1.1 actions") == "1.1 actions"
                && L.Singular("2 matches, 1 matches") == "2 matches, 1 match" && L.Singular("Deleted 1 selected actions") == "Deleted 1 selected action"
                && L.Singular("1 warnings, 1 errors, 1 entries, 2 entries") == "1 warning, 1 error, 1 entry, 2 entries",
                L.Singular("2 matches, 1 matches"));
            {
                bool wasEn = L.En;
                L.En = true;
                string en1 = L.Fmt("{0} 個動作", "({0} actions)", 1), en2 = L.Fmt("{0} 個動作", "({0} actions)", 3);
                L.En = false;
                string zh1 = L.Fmt("{0} 個動作", "({0} actions)", 1);
                L.En = wasEn;
                Check("英文：L.Fmt 自動處理單數，中文不變", en1 == "(1 action)" && en2 == "(3 actions)" && zh1 == "1 個動作", en1 + " " + en2 + " " + zh1);
            }

            // ---------- 熱鍵：系統快捷鍵 ----------
            {
                Keys d1 = HotkeyUtil.DefaultRecord, d2 = HotkeyUtil.DefaultPlay, d3 = HotkeyUtil.DefaultStop;
                bool blocked = true;
                foreach (Keys sk in new Keys[] { Keys.Alt | Keys.F4, Keys.Alt | Keys.Tab, Keys.Alt | Keys.Shift | Keys.Tab, Keys.Alt | Keys.Escape, Keys.Alt | Keys.Space,
                                                 Keys.Control | Keys.Escape, Keys.Control | Keys.Shift | Keys.Escape, Keys.Control | Keys.Alt | Keys.Delete })
                    if (HotkeyUtil.Validate(sk, d2, d3) == "" || HotkeyUtil.SystemShortcut(sk) == "") blocked = false;
                Check("熱鍵：系統快捷鍵不能設定，其他組合照常可以", blocked && HotkeyUtil.Validate(Keys.Alt | Keys.Shift | Keys.F4, d2, d3) == ""
                    && HotkeyUtil.Validate(Keys.Control | Keys.F4, d2, d3) == "" && HotkeyUtil.Validate(d1, d2, d3) == ""
                    && HotkeyUtil.Validate(Keys.Alt | Keys.F4, d2, d3).Contains("Alt+F4"), HotkeyUtil.Validate(Keys.Alt | Keys.F4, d2, d3));
            }

            // ---------- 計數名稱 ----------
            Check("計數名稱：檢查和存檔用同一套清理規則", MacroEvent.CleanCounterName("{}") == "" && MacroEvent.CleanCounterName("{ }") == ""
                && MacroEvent.CleanCounterName(":") == "" && MacroEvent.CleanCounterName("  ") == "" && MacroEvent.CleanCounterName(null) == ""
                && MacroEvent.CleanCounterName("中獎") == "中獎" && MacroEvent.CleanCounterName(" {中:獎} ") == "中獎" && MacroEvent.CleanCounterName("a\tb") == "a b"
                && MacroEvent.CleanCounterName("a|b") == "ab" && MacroEvent.CleanCounterName("|") == "");

            // ---------- 讀取資料 ----------
            {
                DataFile df = DataFile.Parse("姓名,電話,備註\r\n王小明,0912,\"有,逗號\"\r\n\r\n李大華,0933,\"兩行\n文字\"\r\n", true, true);
                Check("資料：CSV 欄位名稱、引號裡的逗號和換行、略過空行", df.Rows.Count == 2 && df.Names[0] == "姓名"
                    && df.Fields(0)["備註"] == "有,逗號" && df.Fields(1)["備註"] == "兩行\n文字" && df.Fields(1)["2"] == "0933" && df.NamesText() == "{姓名} {電話} {備註}",
                    df.Rows.Count + " " + df.NamesText());
                DataFile dt = DataFile.Parse("a\tb\nc\td\n", false, false);
                DataFile dl = DataFile.Parse("one, two\nthree\n", false, false);
                Check("資料：Tab 分隔；沒有 Tab 就整行一欄", dt.Rows.Count == 2 && dt.Fields(1)["2"] == "d" && dl.Rows.Count == 2 && dl.Fields(0)["1"] == "one, two" && dt.NamesText() == "{1} {2}");

                string dpath = Path.Combine(Path.GetTempPath(), "mr_data_" + Guid.NewGuid().ToString("N") + ".csv");
                File.WriteAllText(dpath, "姓名,電話\r\n王小明,0912\r\n李大華,0933\r\n陳一,0955\r\n", new UTF8Encoding(true));
                MacroEvent rd = Ev(EventType.ReadData); rd.Text = dpath + "|筆"; rd.Flags = 1; rd.Vk = 0;
                MacroEvent tx = Type("{姓名}:{電話};");
                MacroEvent hit = Ev(EventType.Counter); hit.Text = "中獎"; hit.Param = 1;
                h = new FakeHost();
                r = Run(h, new List<MacroEvent> { Loop(0), rd, tx, hit, Ev(EventType.EndLoop), Type("end") });
                Check("資料：迴圈裡一筆一筆輸入，讀完跳出迴圈、記位置的計數不算比例", r.Error == "" && h.Typed() == "王小明:0912;李大華:0933;陳一:0955;end"
                    && r.Counters.StartsWith(L.T("筆 3、中獎 3", "筆 3, 中獎 3")) && !r.Counters.Contains("%"), h.Typed() + " / " + r.Counters);

                h = new FakeHost();
                rd.Vk = 1;
                r = Run(h, new List<MacroEvent> { rd, tx }, 5);
                Check("資料：不在迴圈裡，每輪一筆，讀完就結束播放", r.Error == "" && h.Typed() == "王小明:0912;李大華:0933;陳一:0955;" && r.Rounds == 4, h.Typed() + " rounds=" + r.Rounds);

                h = new FakeHost();
                rd.Vk = 2;
                r = Run(h, new List<MacroEvent> { rd, tx }, 4);
                Check("資料：讀完從頭再讀", h.Typed() == "王小明:0912;李大華:0933;陳一:0955;王小明:0912;", h.Typed());

                h = new FakeHost();
                rd.Vk = 1;
                List<KeyValuePair<string, long>> startAt = new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>("筆", 2) };
                r = Run(h, new List<MacroEvent> { rd, tx }, 0, startCounters: startAt);
                Check("資料：計數跨次累積時接著上次的位置讀", h.Typed() == "陳一:0955;" && r.Error == "", h.Typed());

                h = new FakeHost();
                MacroEvent rbad = Ev(EventType.ReadData); rbad.Text = dpath + ".missing|筆";
                r = Run(h, new List<MacroEvent> { rbad, Type("x") });
                Check("資料：檔案不存在就停止", r.Error != "" && h.Typed() == "", r.Error);

                // 播放中資料檔被改過：重新讀取；「第一行是欄位名稱」不同的兩個動作各讀各的
                File.WriteAllText(dpath, "姓名,電話\r\n王小明,0912\r\n", new UTF8Encoding(true));
                h = new FakeHost();
                MacroEvent rh = Ev(EventType.ReadData); rh.Text = dpath + "|筆"; rh.Flags = 1; rh.Vk = 2;
                MacroEvent rn = Ev(EventType.ReadData); rn.Text = dpath + "|列"; rn.Flags = 0; rn.Vk = 2;
                r = Run(h, new List<MacroEvent> { rh, Type("{姓名};"), rn, Type("{1};") }, 1);
                Check("資料：同一個檔案、欄位名稱設定不同，分開讀", h.Typed() == "王小明;姓名;", h.Typed());
                h = new FakeHost();
                List<MacroEvent> rdev = new List<MacroEvent> { rh, Type("{姓名};") };
                FlowInfo rdfl; MacroFlow.Analyze(rdev, out rdfl);
                PlayJob rdj = new PlayJob(); rdj.Label = "#T"; rdj.Macro = rdev.ToArray(); rdj.Flow = rdfl; rdj.Windows = new Dictionary<int, WindowRef>(); rdj.Loops = 3;
                Player rdp = new Player(h);
                // 第 1 輪之後改檔（時間戳記一定不同）
                PlayResult rdres = null;
                Thread rdt2 = new Thread(() => { rdres = rdp.Run(rdj); });
                rdj.Gap = 400;
                rdt2.Start();
                Thread.Sleep(200);
                File.WriteAllText(dpath, "姓名,電話\r\n新的人,0999\r\n", new UTF8Encoding(true));
                File.SetLastWriteTimeUtc(dpath, DateTime.UtcNow.AddMinutes(1));
                rdt2.Join(5000);
                int typedSemis = h.Typed().Split(';').Length - 1;
                Check("資料：播放中檔案改過了就重新讀", rdres != null && h.Typed().StartsWith("王小明;") && h.Typed().Contains("新的人;") && typedSemis == 3
                    && h.LogCount(L.T("重新讀取", "reloaded")) == 1, h.Typed());
                File.Delete(dpath);

                Check("資料：存檔讀回來", MacroEvent.FromLine(rd.ToLine()).Text == rd.Text && MacroEvent.FromLine(rd.ToLine()).Detail().Contains("筆"));
            }

            // ---------- 中斷點與單步 ----------
            {
                Func<List<MacroEvent>, bool, bool, PlayJob> mk = delegate(List<MacroEvent> bevs, bool stepping, bool bps)
                {
                    FlowInfo bf; MacroFlow.Analyze(bevs, out bf);
                    PlayJob bj = new PlayJob(); bj.Label = "#T"; bj.Macro = bevs.ToArray(); bj.Flow = bf; bj.Windows = new Dictionary<int, WindowRef>();
                    bj.PauseResumeMs = 50; bj.StartStepping = stepping; bj.UseBreakpoints = bps;
                    return bj;
                };
                List<MacroEvent> be = new List<MacroEvent> { Type("a"), Type("b"), Type("c") };
                be[1].Breakpoint = true;
                h = new FakeHost();
                Player bp = new Player(h);
                PlayResult bres = null;
                PlayJob bjob = mk(be, false, true);
                Thread bt = new Thread(delegate() { bres = bp.Run(bjob); });
                bt.Start();
                Thread.Sleep(300);
                string atBp = h.Typed() + " " + string.Join(",", h.PausedAt.ToArray()) + " " + bp.Paused;
                h.Fg = new IntPtr(99);     // 停著的時候點了別的視窗
                bp.TogglePause();
                bt.Join(3000);
                Check("中斷點：停在那個動作之前，繼續後播完", atBp == "a 1:2 True" && bres != null && bres.Error == "" && h.Typed() == "abc", atBp + " / " + h.Typed());

                h = new FakeHost(); h.Fg = new IntPtr(77);
                bp = new Player(h);
                bres = null;
                bjob = mk(new List<MacroEvent> { Type("a"), Type("b"), Type("c") }, true, true);
                bt = new Thread(delegate() { bres = bp.Run(bjob); });
                bt.Start();
                Thread.Sleep(200);
                string s0 = h.Typed();
                h.Fg = new IntPtr(88);
                bp.Step();
                Thread.Sleep(200);
                string s1 = h.Typed();
                int fronts = h.BringToFrontCalls;
                bp.Step();
                Thread.Sleep(200);
                string s2 = h.Typed();
                bp.TogglePause();
                bt.Join(3000);
                Check("單步：一次執行一個動作，再繼續播完", s0 == "" && s1 == "a" && s2 == "ab" && h.Typed() == "abc"
                    && string.Join(",", h.PausedAt.ToArray()) == "2:1,2:2,2:3", s0 + "|" + s1 + "|" + s2 + "|" + string.Join(",", h.PausedAt.ToArray()));
                Check("單步：繼續前切回原本的前景視窗", fronts >= 1, fronts.ToString());

                h = new FakeHost();
                be = new List<MacroEvent> { Type("a"), Type("b") };
                be[1].Breakpoint = true;
                r = new Player(h).Run(mk(be, false, false));
                Check("中斷點：定時執行時不停", r.Error == "" && h.Typed() == "ab" && h.PausedAt.Count == 0);

                MacroEvent bpe = Type("x"); bpe.Breakpoint = true;
                Check("熱鍵：中斷點鍵也要檢查", HotkeyUtil.Validate(HotkeyUtil.DefaultRecord, HotkeyUtil.DefaultPlay, HotkeyUtil.DefaultStop, HotkeyUtil.DefaultPause, HotkeyUtil.DefaultStep, HotkeyUtil.DefaultBreakpoint) == ""
                    && HotkeyUtil.Validate(HotkeyUtil.DefaultRecord, HotkeyUtil.DefaultPlay, HotkeyUtil.DefaultStop, HotkeyUtil.DefaultPause, Keys.F8, Keys.F8) != ""
                    && HotkeyUtil.DefaultStep == Keys.F8);
                Check("中斷點：不存檔", !MacroEvent.FromLine(bpe.ToLine()).Breakpoint && bpe.Clone().Breakpoint);
                Check("熱鍵：單步鍵也要檢查", HotkeyUtil.Validate(Keys.F9, Keys.F10, Keys.F11, Keys.Pause, Keys.F10) != ""
                    && HotkeyUtil.Validate(HotkeyUtil.DefaultRecord, HotkeyUtil.DefaultPlay, HotkeyUtil.DefaultStop, HotkeyUtil.DefaultPause, HotkeyUtil.DefaultStep) == "");
            }

            // ---------- 暫停時按著的鍵 ----------
            {
                h = new FakeHost();
                List<MacroEvent> de = new List<MacroEvent> { Click(EventType.LeftDown, 10, 20), Ev(EventType.Wait), Click(EventType.MouseMove, 30, 40), Click(EventType.LeftUp, 30, 40) };
                de[1].Data = 400;
                FlowInfo dfl; MacroFlow.Analyze(de, out dfl);
                PlayJob dj = new PlayJob(); dj.Label = "#T"; dj.Macro = de.ToArray(); dj.Flow = dfl; dj.Windows = new Dictionary<int, WindowRef>();
                dj.PauseResumeMs = 50;
                Player dp = new Player(h);
                PlayResult dres = null;
                Thread dt = new Thread(delegate() { dres = dp.Run(dj); });
                dt.Start();
                Thread.Sleep(150);
                dp.TogglePause();
                Thread.Sleep(250);
                h.CurX = 10; h.CurY = 20;
                string dmid = J(h.Log);
                dp.TogglePause();
                dt.Join(3000);
                string dall = J(h.Log);
                Check("暫停：拖曳到一半暫停，繼續時移回原位、再按下去", dres != null && dres.Error == "" && dmid == "M10,20:LD B:LU"
                    && dall.StartsWith("M10,20:LD B:LU M10,20:move B:LD") && dall.EndsWith("M30,40:LU"), dmid + " / " + dall);

                int[] big = Noise(400, 300, 3);
                ImageTemplate bt2 = Crop(big, 400, 390, 290, 8, 8);
                int bfx, bfy;
                int asked = 0;
                bool bfound = ImageSearch.Find(big, 400, 300, bt2, 0, 100, false, () => { asked++; return true; }, out bfx, out bfy);
                Check("找圖：掃描中可以中止", !bfound && asked == 1);
            }

            // ---------- 執行程式、等待視窗、切換視窗 ----------
            {
                string cf, ca;
                MacroEvent.SplitCommand(MacroEvent.JoinCommand(" C:\\Tools\\a b.exe ", "-x | y"), out cf, out ca);
                Check("執行程式：程式和參數分開存", cf == "C:\\Tools\\a b.exe" && ca == "-x | y" && MacroEvent.JoinCommand("notepad", "") == "notepad", cf + " / " + ca);

                h = new FakeHost();
                MacroEvent rp = Ev(EventType.RunProgram); rp.Text = MacroEvent.JoinCommand("notepad.exe", "a.txt");
                r = Run(h, new List<MacroEvent> { rp, Type("x") });
                Check("執行程式：呼叫並繼續", r.Error == "" && J(h.Log).StartsWith("RUN:notepad.exe|a.txt") && h.Typed() == "x", J(h.Log));
                h = new FakeHost(); h.StartError = "找不到檔案";
                r = Run(h, new List<MacroEvent> { rp, Type("x") });
                Check("執行程式：失敗就停止", r.Error.Contains("找不到檔案") && h.Typed() == "", r.Error);

                Dictionary<int, WindowRef> ww = new Dictionary<int, WindowRef>();
                WindowRef wr0 = new WindowRef(); wr0.Id = 0; wr0.Process = "notepad"; wr0.ClassName = "Notepad"; ww[0] = wr0;
                MacroEvent wwv = Ev(EventType.WaitWindow); wwv.Win = 0; wwv.Param = 3000; wwv.Text = "a.txt";
                h = new FakeHost(); h.Present = n => n >= 3;
                PlayJob wj = new PlayJob(); wj.Label = "#T"; wj.Windows = ww; wj.WindowPollMs = 10;
                List<MacroEvent> wl = new List<MacroEvent> { wwv, Type("x") };
                FlowInfo wflow; MacroFlow.Analyze(wl, out wflow); wj.Macro = wl.ToArray(); wj.Flow = wflow;
                r = new Player(h).Run(wj);
                Check("等待視窗：出現後繼續、標題條件有傳下去", r.Error == "" && h.Typed() == "x" && h.PresentChecks == 3 && h.LastTitlePart == "a.txt", h.PresentChecks + " " + r.Error);

                h = new FakeHost(); h.Present = n => n < 4;
                wwv.Flags = 1;
                r = new Player(h).Run(wj);
                Check("等待視窗：等它關閉", r.Error == "" && h.Typed() == "x" && h.PresentChecks == 4, h.PresentChecks.ToString());

                h = new FakeHost(); h.Present = n => false;
                wwv.Flags = 0; wwv.Param = 80; wwv.Vk = 0;
                r = new Player(h).Run(wj);
                Check("等待視窗：等不到就停止", r.Error.Contains(L.T("視窗還是沒有出現", "did not appear")) && h.Typed() == "", r.Error);
                h = new FakeHost(); h.Present = n => false;
                wwv.Vk = 1;
                r = new Player(h).Run(wj);
                Check("等待視窗：等不到就繼續", r.Error == "" && h.Typed() == "x", r.Error);

                MacroEvent aw = Ev(EventType.ActivateWindow); aw.Win = 0; aw.Vk = 2; aw.X = 10; aw.Y = 20; aw.Data = 800; aw.Param = 600;
                h = new FakeHost();
                r = Run(h, new List<MacroEvent> { aw, Type("x") }, wins: ww);
                Check("切換視窗：設定位置大小", r.Error == "" && J(h.Log).StartsWith("WIN:2:10,20,800,600") && h.Typed() == "x", J(h.Log));
                h = new FakeHost(); h.WindowExists = false;
                r = Run(h, new List<MacroEvent> { aw, Type("x") }, findWaitMs: 50, wins: ww);
                Check("切換視窗：找不到就停止", r.Error.Contains(L.T("找不到視窗", "Window not found")) && h.Typed() == "", r.Error);

                MacroEvent wback = MacroEvent.FromLine(aw.ToLine());
                Check("切換視窗：存檔讀回來", wback.Type == EventType.ActivateWindow && wback.Win == 0 && wback.Vk == 2 && wback.Data == 800 && wback.Param == 600
                    && wback.HasPosition && wback.Detail().Contains("800"), wback.Detail());

                // 呼叫巨集時，視窗動作的視窗編號也會重新對應
                MacroSlot[] ws = Slots();
                WindowRef wa = new WindowRef(); wa.Id = 0; wa.Process = "a"; ws[0].Windows.Add(wa);
                WindowRef wb = new WindowRef(); wb.Id = 0; wb.Process = "b"; ws[1].Windows.Add(wb);
                MacroEvent w1 = Ev(EventType.WaitWindow); w1.Win = 0;
                MacroEvent w2 = Ev(EventType.ActivateWindow); w2.Win = 0;
                ws[0].Events.AddRange(new MacroEvent[] { w1, Call(2) });
                ws[1].Events.Add(w2);
                PlayPlan wplan;
                string werr = PlayBuilder.Build(ws, 1, PlayRange.All, null, out wplan);
                Check("呼叫巨集：視窗動作的視窗重新編號", werr == "" && wplan.Events[0].Win == 0 && wplan.Events[2].Win == 1 && wplan.Windows[1].Process == "b", werr);

                Check("熱鍵：暫停鍵也要檢查", HotkeyUtil.Validate(Keys.F9, Keys.F10, Keys.F11, Keys.Pause) == ""
                    && HotkeyUtil.Validate(Keys.F9, Keys.F10, Keys.F11, Keys.F11) != "" && HotkeyUtil.Validate(Keys.F9, Keys.F10, Keys.F11, Keys.B) != "");
            }

            // ---------- 播完通知的文字 ----------
            {
                Check("通知：耗時格式", PlayNotice.Duration(TimeSpan.FromSeconds(44.6)) == L.T("45 秒", "45 s")
                    && PlayNotice.Duration(TimeSpan.FromSeconds(185)) == L.T("3 分 05 秒", "3 min 05 s")
                    && PlayNotice.Duration(TimeSpan.FromMinutes(62)) == L.T("1 小時 02 分", "1 h 02 min"),
                    PlayNotice.Duration(TimeSpan.FromSeconds(185)));
                string nt, nx;
                PlayNotice.Build("#1 e", 5, "", L.T("中獎 2（40%）", "win 2 (40%)"), TimeSpan.FromSeconds(83), out nt, out nx);
                Check("通知：播完", nt == L.T("#1 e 播放完成", "#1 e finished") && nx.Contains("5") && nx.Contains(L.T("1 分 23 秒", "1 min 23 s"))
                    && nx.Contains(L.T("中獎 2", "win 2")), nt + " / " + nx);
                PlayNotice.Build("#1 e", 0, new string('錯', 400) + "\n" + "more", "", TimeSpan.FromSeconds(3), out nt, out nx);
                Check("通知：出錯的訊息太長會截斷，保留「按這裡開啟播放紀錄」", nx.Length <= PlayNotice.MaxText
                    && nx.EndsWith(L.T("按這裡開啟播放紀錄", "Click here to open the playback log")) && nx.Contains("…"), nx.Length.ToString());
                PlayNotice.Build(new string('長', 100), 1, "", "", TimeSpan.Zero, out nt, out nx);
                Check("通知：標題最多 63 字", nt.Length == PlayNotice.MaxTitle && nt.EndsWith("…"), nt.Length.ToString());
                PlayNotice.Build("#2", 1, L.T("第 3 個動作：找不到視窗\n第二行", "action 3: window not found\nsecond line"), "", TimeSpan.FromSeconds(9), out nt, out nx);
                Check("通知：錯誤訊息的換行改成空格", nx.Split('\n').Length == 2, nx);
            }

            // ---------- 輸入被 Windows 擋掉 ----------
            {
                h = new FakeHost();
                h.BlockChar = 'b';
                r = Run(h, new List<MacroEvent> { Type("ab"), Type("cb"), Type("d") });
                Check("送不出去：只提醒一次，結束時記總數", r.Error == "" && h.Typed() == "abcbd" && h.Warnings.Count == 1
                    && h.LogCount(L.T("共有 4 個模擬的按鍵", "4 simulated key")) == 1, h.Warnings.Count + " / " + string.Join(" / ", h.LogLines));
                h = new FakeHost();
                r = Run(h, new List<MacroEvent> { Type("ab") });
                Check("送不出去：正常時不提醒也不記", h.Warnings.Count == 0 && h.LogCount(L.T("擋掉", "blocked")) == 0);
            }

            // ---------- 安全寫檔 ----------
            {
                string sdir = Path.Combine(Path.GetTempPath(), "mr_safe_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(sdir);
                string sp = Path.Combine(sdir, "a.mcr");
                AppPaths.WriteAllTextSafe(sp, "第一版");
                AppPaths.WriteAllTextSafe(sp, "第二版\n");
                byte[] sb2 = File.ReadAllBytes(sp);
                Check("安全寫檔：新檔與覆蓋、UTF-8 BOM、不留暫存檔", File.ReadAllText(sp, Encoding.UTF8) == "第二版\n" && sb2[0] == 0xEF
                    && !File.Exists(sp + ".tmp") && Directory.GetFiles(sdir).Length == 1, string.Join(",", Directory.GetFiles(sdir)));
                Directory.Delete(sdir, true);
                // FAT 隨身碟：刪掉原檔後、改名前斷電 → 只剩完整的 .tmp，讀檔前改名救回
                sdir = Path.Combine(Path.GetTempPath(), "mr_safe_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(sdir);
                sp = Path.Combine(sdir, "b.mcr");
                File.WriteAllText(sp + ".tmp", "救回來", new UTF8Encoding(true));
                lock (AppPaths.Recovered) AppPaths.Recovered.Clear();
                bool rescued = AppPaths.FileExists(sp);
                Check("安全寫檔：只剩 .tmp 時改名救回", rescued && File.ReadAllText(sp, Encoding.UTF8) == "救回來" && !File.Exists(sp + ".tmp")
                    && AppPaths.Recovered.Count == 1 && AppPaths.Recovered[0] == sp);
                // 原檔還在：不動（.tmp 是沒換成功的，原檔才是上一次完整存好的）
                File.WriteAllText(sp + ".tmp", "新的", new UTF8Encoding(true));
                Check("安全寫檔：原檔還在時不拿 .tmp 蓋掉", AppPaths.FileExists(sp) && File.ReadAllText(sp, Encoding.UTF8) == "救回來" && File.Exists(sp + ".tmp"));
                AppPaths.WriteAllTextSafe(sp, "再存一次");
                Check("安全寫檔：下次存檔清掉舊的 .tmp", File.ReadAllText(sp, Encoding.UTF8) == "再存一次" && !File.Exists(sp + ".tmp") && !File.Exists(sp + ".part"));
                // 啟動時掃資料夾：只處理這支程式的檔案類型；沒寫完的 .part 刪掉
                File.WriteAllText(Path.Combine(sdir, "c.counters.tmp"), "n\t1");
                File.WriteAllText(Path.Combine(sdir, "d.mcr.part"), "寫到一半");
                File.WriteAllText(Path.Combine(sdir, "other.txt.tmp"), "別的程式的");
                File.WriteAllText(Path.Combine(sdir, "e.slots.part"), "寫到一半");
                File.WriteAllText(Path.Combine(sdir, "e.slots"), "完整的");
                AppPaths.RecoverFolder(sdir);
                Check("安全寫檔：啟動時救回 .tmp、刪掉 .part、不碰別的程式的檔案", File.Exists(Path.Combine(sdir, "c.counters"))
                    && !File.Exists(Path.Combine(sdir, "d.mcr.part")) && !File.Exists(Path.Combine(sdir, "d.mcr"))
                    && File.Exists(Path.Combine(sdir, "other.txt.tmp")) && !File.Exists(Path.Combine(sdir, "other.txt"))
                    && !File.Exists(Path.Combine(sdir, "e.slots.part")) && File.ReadAllText(Path.Combine(sdir, "e.slots")) == "完整的",
                    string.Join(",", Directory.GetFiles(sdir)));
                // 原檔已經不在、只剩唯一完整的 .tmp 時又存檔，寫完 .part 就斷電：.tmp 要先救回成原檔，不能被刪掉
                lock (AppPaths.Recovered) AppPaths.Recovered.Clear();
                string sq = Path.Combine(sdir, "f.mcr");
                File.WriteAllText(sq + ".tmp", "唯一的一份", new UTF8Encoding(true));
                AppPaths.TestAfterPart = delegate { throw new IOException("模擬斷電"); };
                bool cut = false;
                try { AppPaths.WriteAllTextSafe(sq, "新的內容"); }
                catch (IOException) { cut = true; }
                AppPaths.TestAfterPart = null;
                bool partLeft = File.Exists(sq + ".part");
                AppPaths.RecoverFolder(sdir);     // 下次啟動：沒換成的 .part 刪掉
                Check("安全寫檔：只剩 .tmp 時再存檔又斷電，原本的內容還在", cut && partLeft && File.Exists(sq) && File.ReadAllText(sq, Encoding.UTF8) == "唯一的一份"
                    && !File.Exists(sq + ".tmp") && !File.Exists(sq + ".part") && AppPaths.Recovered.Count == 0, string.Join(",", Directory.GetFiles(sdir)));
                // 救不回來（.tmp 被鎖住）：這次存檔失敗，.tmp 不能被刪掉
                string sr = Path.Combine(sdir, "g.mcr");
                File.WriteAllText(sr + ".tmp", "唯一的一份", new UTF8Encoding(true));
                AppPaths.TestBeforeRecover = delegate { throw new IOException("被鎖住"); };
                string lockErr = "";
                try { AppPaths.WriteAllTextSafe(sr, "新的內容"); }
                catch (IOException lex) { lockErr = lex.Message; }
                AppPaths.TestBeforeRecover = null;
                Check("安全寫檔：.tmp 救不回來時存檔失敗，不刪唯一的一份", lockErr.Contains("g.mcr.tmp") && lockErr.Contains("被鎖住")
                    && File.Exists(sr + ".tmp") && File.ReadAllText(sr + ".tmp", Encoding.UTF8) == "唯一的一份" && !File.Exists(sr) && !File.Exists(sr + ".part"), lockErr);
                AppPaths.WriteAllTextSafe(sr, "新的內容");
                Check("安全寫檔：解鎖後再存：先救回再寫新的", File.ReadAllText(sr, Encoding.UTF8) == "新的內容" && !File.Exists(sr + ".tmp") && !File.Exists(sr + ".part"));
                // Replace 失敗：一般錯誤不能走「刪掉再搬」；只有檔案系統不支援才走
                string st = Path.Combine(sdir, "h.mcr");
                AppPaths.WriteAllTextSafe(st, "舊的");
                AppPaths.TestReplace = delegate { throw new IOException("被鎖住", unchecked((int)0x80070020)); };   // ERROR_SHARING_VIOLATION
                string repErr = "";
                try { AppPaths.WriteAllTextSafe(st, "新的"); }
                catch (IOException rex) { repErr = rex.Message; }
                Check("安全寫檔：Replace 一般錯誤時存檔失敗，原檔不動、新內容留在 .tmp", repErr.Contains("32") && repErr.Contains("h.mcr.tmp")
                    && File.ReadAllText(st, Encoding.UTF8) == "舊的" && File.ReadAllText(st + ".tmp", Encoding.UTF8) == "新的", repErr);
                AppPaths.TestReplace = delegate { throw new IOException("不支援", unchecked((int)0x80070032)); };  // ERROR_NOT_SUPPORTED
                try { AppPaths.WriteAllTextSafe(st, "第三版"); }
                catch (IOException) { }      // 沒走替代流程：下面的檢查會失敗，不要讓整個測試當掉
                bool viaFallback = File.ReadAllText(st, Encoding.UTF8) == "第三版" && !File.Exists(st + ".tmp");
                AppPaths.TestReplace = delegate { throw new IOException("不提供這個功能", unchecked((int)0x80070001)); };   // ERROR_INVALID_FUNCTION
                try { AppPaths.WriteAllTextSafe(st, "第三版之二"); }
                catch (IOException) { }      // 沒走替代流程：下面的檢查會失敗，不要讓整個測試當掉
                bool viaFallback1 = File.ReadAllText(st, Encoding.UTF8) == "第三版之二" && !File.Exists(st + ".tmp");
                AppPaths.TestReplace = delegate { throw new NotSupportedException(); };
                try { AppPaths.WriteAllTextSafe(st, "第四版"); }
                catch (IOException) { }      // 沒走替代流程：下面的檢查會失敗，不要讓整個測試當掉
                AppPaths.TestReplace = null;
                Check("安全寫檔：檔案系統不支援 Replace 時改成刪掉再搬（錯誤碼 50、1、NotSupported）", viaFallback && viaFallback1 && File.ReadAllText(st, Encoding.UTF8) == "第四版" && !File.Exists(st + ".tmp") && !File.Exists(st + ".part"));

                // 刪掉自動備份時連 .tmp / .part 一起刪，下次啟動不會被救回來
                string rdir = Path.Combine(sdir, "recovery");
                Directory.CreateDirectory(rdir);
                foreach (string rn in new string[] { "slot03.mcr", "slot03.info", "slot03.mcr.tmp", "slot03.info.tmp", "slot03.mcr.part" })
                    File.WriteAllText(Path.Combine(rdir, rn), "x");
                Recovery.Delete(rdir, 3);
                AppPaths.RecoverFolder(rdir);
                Check("自動備份：刪除時連暫存檔一起刪，不會再被救回", Directory.GetFiles(rdir).Length == 0, string.Join(",", Directory.GetFiles(rdir)));

                AppPaths.WriteAllTextSafe(sq, "新的內容");
                Check("安全寫檔：之後正常存檔", File.ReadAllText(sq, Encoding.UTF8) == "新的內容" && !File.Exists(sq + ".tmp") && !File.Exists(sq + ".part"));
                lock (AppPaths.Recovered) AppPaths.Recovered.Clear();
                Directory.Delete(sdir, true);
            }

            // ---------- 紀錄檔：寫不進去時留著下次再寫 ----------
            {
                string fdir = Path.Combine(Path.GetTempPath(), "mr_logfail_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(fdir, "blocker");       // 資料夾的位置被檔案佔住 → 寫不進去
                PlaybackLog flog = new PlaybackLog(fdir);
                flog.Write("keep me");
                flog.Flush();
                File.Delete(fdir);
                flog.Write("after");
                flog.Flush();
                string ff = PlaybackLog.LatestFile(fdir);
                string[] fl = ff != "" ? File.ReadAllLines(ff, Encoding.UTF8) : new string[0];
                flog.Close();
                Check("紀錄檔：寫不進去的內容不會丟掉，下次一起寫", fl.Length == 2 && fl[0].EndsWith("  keep me") && fl[1].EndsWith("  after"), string.Join(" / ", fl));
                if (Directory.Exists(fdir)) Directory.Delete(fdir, true);
            }

            // ---------- 紀錄檔 ----------
            string logDir = Path.Combine(Path.GetTempPath(), "mr_log_test_" + Process.GetCurrentProcess().Id);
            if (Directory.Exists(logDir)) Directory.Delete(logDir, true);
            PlaybackLog plog = new PlaybackLog(logDir);
            plog.Write("first line");
            plog.Write("two\nlines");
            plog.Flush();
            string today = PlaybackLog.LatestFile(logDir);
            byte[] raw = today != "" ? File.ReadAllBytes(today) : new byte[0];
            string[] got = today != "" ? File.ReadAllLines(today, Encoding.UTF8) : new string[0];
            Check("紀錄檔：UTF-8 BOM 與內容", raw.Length > 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF
                && got.Length == 3 && got[0].EndsWith("  first line") && got[2].Trim() == "lines", string.Join(" / ", got));
            plog.Write("more");
            plog.Close();
            got = File.ReadAllLines(today, Encoding.UTF8);
            Check("紀錄檔：接著寫在後面", got.Length == 4 && got[3].EndsWith("  more"), string.Join(" / ", got));
            File.WriteAllText(Path.Combine(logDir, "playback_20260101.log"), "old");
            File.WriteAllText(Path.Combine(logDir, "playback_20260101_2.log"), "old");
            File.WriteAllText(Path.Combine(logDir, "playback_20261001.log"), "new");
            File.WriteAllText(Path.Combine(logDir, "notes.txt"), "keep");
            int gone = PlaybackLog.Cleanup(logDir, 30, new DateTime(2026, 10, 16));
            Check("清掉 30 天前的紀錄", gone == 2 && File.Exists(Path.Combine(logDir, "playback_20261001.log"))
                && File.Exists(Path.Combine(logDir, "notes.txt")), gone.ToString());
            Directory.Delete(logDir, true);

            Console.WriteLine();
            Console.WriteLine(L.T("通過 ", "Passed ") + pass + L.T("，失敗 ", ", failed ") + fail);
            Environment.Exit(fail == 0 ? 0 : 1);
        }
    }
}
