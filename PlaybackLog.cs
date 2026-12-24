using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 播放紀錄：程式資料夾\log\playback_yyyyMMdd.log（不能寫入時改用 %LocalAppData%\MacroRecorder\logs）
    //   每天一個檔案，保留 30 天；單一檔案超過 50 MB 就換下一個（_2、_3…，一天最多 10 個）
    //   寫入先放在記憶體，每 0.5 秒批次寫出，播放時不會因為寫檔而卡住
    // ------------------------------------------------------------------

    internal class PlaybackLog
    {
        public const int KeepDays = 30;
        public const long MaxFileBytes = 50L * 1024 * 1024;
        public const int MaxFilesPerDay = 10;
        public const int MaxPending = 5000;         // 寫不進去時最多留幾行等下次再寫

        readonly string dir;
        readonly object gate = new object();        // 保護 pending
        readonly object fileGate = new object();    // 同一時間只有一個執行緒寫檔
        List<string> pending = new List<string>();
        readonly Timer timer;
        string fullDay = "";                        // 這一天的檔案已經寫滿

        public PlaybackLog(string dir)
        {
            this.dir = dir;
            timer = new Timer(delegate { Flush(); }, null, 500, 500);
        }

        public string Dir { get { return dir; } }

        public static string DefaultDir()
        {
            return AppPaths.DataDir("log", "logs");
        }

        // 可以從任何執行緒呼叫；前面自動加上時間
        public void Write(string text)
        {
            string stamp = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string[] lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
            lock (gate)
            {
                pending.Add(stamp + "  " + lines[0]);
                for (int i = 1; i < lines.Length; i++)
                    pending.Add("              " + lines[i]);    // 多行內容對齊時間後面
            }
        }

        // 把記憶體裡的內容寫進檔案（播放結束、程式結束時也會呼叫）
        public void Flush()
        {
            lock (fileGate)
            {
                List<string> batch;
                lock (gate)
                {
                    if (pending.Count == 0) return;
                    batch = pending;
                    pending = new List<string>();
                }
                try
                {
                    string day = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    if (day == fullDay) return;
                    Directory.CreateDirectory(dir);
                    string path = WritablePath(day);
                    if (path == "")
                    {
                        // 今天已經寫了 10 個 50 MB 的檔案：最後補一行說明，之後不再寫
                        fullDay = day;
                        path = FilePath(day, MaxFilesPerDay);
                        batch = new List<string>();
                        batch.Add(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  "
                            + L.T("紀錄太多，今天之後的內容不再記錄（可以關掉「詳細紀錄」）。",
                                  "Too much logging. Nothing more will be written today (try turning off \"Detailed log\")."));
                    }
                    using (FileStream fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamWriter w = new StreamWriter(fs, new UTF8Encoding(fs.Position == 0)))   // 新檔案加 BOM，記事本才不會亂碼
                    {
                        foreach (string s in batch) w.WriteLine(s);
                    }
                }
                catch
                {
                    // 紀錄寫不進去（磁碟滿、沒有權限、隨身碟暫時斷線）不能影響播放；
                    // 這一批放回去，下次再寫（最多留 5000 行，免得一直寫不進去時越積越多）
                    lock (gate)
                    {
                        batch.AddRange(pending);
                        if (batch.Count > MaxPending) batch.RemoveRange(0, batch.Count - MaxPending);
                        pending = batch;
                    }
                }
            }
        }

        public void Close()
        {
            timer.Dispose();
            Flush();
        }

        string FilePath(string day, int part)
        {
            return Path.Combine(dir, "playback_" + day + (part > 1 ? "_" + part : "") + ".log");
        }

        string WritablePath(string day)
        {
            for (int part = 1; part <= MaxFilesPerDay; part++)
            {
                string p = FilePath(day, part);
                FileInfo fi = new FileInfo(p);
                if (!fi.Exists || fi.Length < MaxFileBytes) return p;
            }
            return "";
        }

        // 最新的紀錄檔；沒有就傳回 ""
        public static string LatestFile(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return "";
                string best = "";
                DateTime bestTime = DateTime.MinValue;
                foreach (string f in Directory.GetFiles(dir, "playback_*.log"))
                {
                    DateTime t = File.GetLastWriteTime(f);
                    if (t > bestTime) { bestTime = t; best = f; }
                }
                return best;
            }
            catch
            {
                return "";
            }
        }

        // 刪掉超過 keepDays 天的紀錄檔，傳回刪了幾個（依檔名的日期判斷）
        public static int Cleanup(string dir, int keepDays, DateTime now)
        {
            int removed = 0;
            try
            {
                if (!Directory.Exists(dir)) return 0;
                DateTime oldest = now.Date.AddDays(-keepDays);
                foreach (string f in Directory.GetFiles(dir, "playback_*.log"))
                {
                    string name = Path.GetFileNameWithoutExtension(f);    // playback_20261016 或 playback_20261016_2
                    if (name.Length < 17) continue;
                    DateTime d;
                    if (!DateTime.TryParseExact(name.Substring(9, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) continue;
                    if (d >= oldest) continue;
                    try { File.Delete(f); removed++; } catch { }
                }
            }
            catch { }
            return removed;
        }
    }

    // ------------------------------------------------------------------
    // 送出按鍵當下的鍵盤狀態：前景程式、輸入語言、輸入法模式、CapsLock
    // 用來查「按鍵被輸入法吃掉」之類的問題
    // ------------------------------------------------------------------

    internal class KeyboardInfo
    {
        public string Process = "";     // 前景程式
        public string Title = "";       // 前景視窗標題
        public string Language = "";    // 輸入語言，例如 zh-TW、en-US
        public int Ime = -1;            // -1 = 沒有輸入法或讀不到，0 = 關閉，1 = 英數模式，2 = 中文（母語）模式，
                                        // 3 = 簡體中文輸入法回報「關閉」但轉換模式是中文（微軟拼音會這樣），當成中文處理
        public bool FullShape;          // 全形
        public bool CapsLock;
        public IntPtr Window;           // 讀取的是哪個視窗（切換、切回輸入法時用）
        public IntPtr Focus;            // 視窗裡真正有焦點的控制項（輸入法狀態跟著它）；讀不到是 Zero
        public bool Open;               // 輸入法開啟狀態（原始值，切回時用）
        public int Conversion;          // 輸入法轉換模式（原始值，切回時用）
        public long Layout;             // 鍵盤配置代碼（HKL），切換輸入語言時用
        public bool ImeRead;            // 有讀到輸入法的原始值

        public KeyboardInfo Clone()
        {
            return (KeyboardInfo)MemberwiseClone();
        }

        // 輸入法的部分沿用另一次讀到的（同一個視窗、焦點、輸入語言時，省掉問輸入法）
        public void CopyImeFrom(KeyboardInfo k)
        {
            Ime = k.Ime;
            Open = k.Open;
            Conversion = k.Conversion;
            FullShape = k.FullShape;
            ImeRead = k.ImeRead;
        }

        // 中日韓文的鍵盤配置（只有這些有「把按鍵轉成文字」的輸入法）
        public static bool IsCjkLayout(long hkl)
        {
            int primary = (int)(hkl & 0x3FF);
            return primary == 0x04 || primary == 0x11 || primary == 0x12;
        }

        // 輸入法正在把按鍵轉成中文字（注音、倉頡、日文假名等）
        public bool ImeComposing { get { return Ime == 2 || Ime == 3; } }

        // 依開啟狀態與轉換模式判斷。langId：輸入語言，例如 0x0404 繁體中文、0x0804 簡體中文
        // 微軟拼音（簡體中文）不管中英文都回報「關閉」，只能看轉換模式；
        // 其他輸入法（例如注音）關閉時轉換模式可能還留著中文，所以只看開啟狀態
        public static int Classify(bool open, int conversion, int langId)
        {
            bool native = (conversion & IME_CMODE_NATIVE) != 0;
            if (open) return native ? 2 : 1;
            return native && (langId & 0xFFFF) == 0x0804 ? 3 : 0;
        }

        // 原始值，查問題用，例如 [open 0, mode 0x0401]
        public string RawText()
        {
            return ImeRead ? " [open " + (Open ? 1 : 0) + ", mode 0x" + Conversion.ToString("X4") + "]" : "";
        }

        // 用來判斷狀態有沒有改變（標題會隨著打字改變，不算）
        public string Key()
        {
            return Process + "|" + Language + "|" + Ime + "|" + FullShape + "|" + CapsLock;
        }

        public string ImeText()
        {
            switch (Ime)
            {
                case 0: return L.T("關閉", "off");
                case 1: return L.T("英數", "alphanumeric");
                case 2:
                case 3: return L.T("中文", "native (e.g. Chinese)") + (FullShape ? L.T("、全形", ", full-width") : "");
            }
            return L.T("無", "none");
        }

        public string Describe()
        {
            string t = Title;
            if (t.Length > 40) t = t.Substring(0, 40) + "…";
            return L.Fmt("前景：{0}{1}　輸入語言：{2}　輸入法：{3}　CapsLock：{4}",
                                     "foreground: {0}{1}   input language: {2}   IME: {3}   CapsLock: {4}",
                Process == "" ? "?" : Process,
                t == "" ? "" : L.T("「", " \"") + t + L.T("」", "\""),
                Language == "" ? "?" : Language,
                ImeText() + RawText(),
                CapsLock ? L.T("開", "on") : L.T("關", "off"));
        }

        // ---- 讀取（只在 Windows 上播放時用） ----

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint threadId);
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);
        // InternalGetWindowText：直接讀標題，不送 WM_GETTEXT 給對方（對方忙碌或沒有回應時不會卡住）
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int InternalGetWindowText(IntPtr h, StringBuilder s, int max);
        [DllImport("imm32.dll")] static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int GetKeyboardLayoutList(int n, [Out] IntPtr[] list);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO info);

        [StructLayout(LayoutKind.Sequential)]
        struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public int left, top, right, bottom;
        }
        const uint WM_INPUTLANGCHANGEREQUEST = 0x50;
        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr wp, IntPtr lp, uint flags, uint timeout, out IntPtr result);

        const uint WM_IME_CONTROL = 0x283;
        const int IMC_GETCONVERSIONMODE = 1;
        const int IMC_SETCONVERSIONMODE = 2;
        const int IMC_GETOPENSTATUS = 5;
        const int IMC_SETOPENSTATUS = 6;
        const uint SMTO_ABORTIFHUNG = 2;
        const int IME_CMODE_NATIVE = 1;
        const int IME_CMODE_FULLSHAPE = 8;
        public const int CmodeNativeBits = 1 | 2 | 8;     // 母語、片假名、全形：切成英數時都要清掉

        // 前景視窗的鍵盤狀態
        public static KeyboardInfo Read(Dictionary<uint, string> pidNames)
        {
            return Read(pidNames, true);
        }

        // readIme = false：只讀不用問對方程式的部分（前景、焦點、輸入語言、CapsLock），不問輸入法
        // （問輸入法要送兩個訊息給對方，對方忙碌時每個最多等 100 毫秒）
        public static KeyboardInfo Read(Dictionary<uint, string> pidNames, bool readIme)
        {
            KeyboardInfo k = new KeyboardInfo();
            try
            {
                k.CapsLock = (GetKeyState(0x14) & 1) != 0;
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return k;
                k.Process = Native.GetProcessName(fg, pidNames);
                StringBuilder sb = new StringBuilder(256);
                InternalGetWindowText(fg, sb, sb.Capacity);
                k.Title = sb.ToString();
                ReadIme(fg, k, true, readIme);
            }
            catch { }
            return k;
        }

        // 某個視窗的輸入語言與輸入法狀態；視窗已經關閉傳回 null
        public static KeyboardInfo ReadWindow(IntPtr h)
        {
            return ReadWindow(h, true);
        }

        // useFocus = false：只讀視窗本身（舊的讀法，測試工具比較用）
        public static KeyboardInfo ReadWindow(IntPtr h, bool useFocus)
        {
            if (h == IntPtr.Zero || !Native.IsWindow(h)) return null;
            KeyboardInfo k = new KeyboardInfo();
            try { ReadIme(h, k, useFocus, true); }
            catch { }
            return k;
        }

        // 輸入法的狀態跟著「真正有焦點、接收打字的控制項」，不一定和主視窗一樣
        // （例如 Windows 11 記事本：主視窗回報關閉，文字區 RichEditD2DPT 才是真正的中文模式）
        static IntPtr ImeTarget(IntPtr h)
        {
            IntPtr f = FocusWindow(h);
            lock (lastFocus)
            {
                if (f != IntPtr.Zero)
                {
                    // 常駐很多天：偶爾清掉已經關閉的視窗
                    if (lastFocus.Count > 256)
                        foreach (IntPtr old in new List<IntPtr>(lastFocus.Keys))
                            if (!Native.IsWindow(old)) lastFocus.Remove(old);
                    lastFocus[h] = f;
                    return f;
                }
                // 視窗不在前景時問不到焦點：用上次看到的那個控制項（還原輸入法時常常是這種情況）
                if (lastFocus.TryGetValue(h, out f) && Native.IsWindow(f) && Native.GetAncestor(f, Native.GA_ROOT) == h) return f;
            }
            return h;
        }
        static readonly Dictionary<IntPtr, IntPtr> lastFocus = new Dictionary<IntPtr, IntPtr>();

        static void ReadIme(IntPtr top, KeyboardInfo k, bool useFocus, bool readIme)
        {
            k.Window = top;          // 切回時用主視窗找回來；實際讀寫時再找一次焦點控制項
            k.Focus = useFocus ? ImeTarget(top) : IntPtr.Zero;
            if (k.Focus == top) k.Focus = IntPtr.Zero;
            IntPtr h = k.Focus != IntPtr.Zero ? k.Focus : top;
            uint pid;
            uint tid = GetWindowThreadProcessId(h, out pid);
            k.Layout = (long)GetKeyboardLayout(tid);
            int langId = (int)(k.Layout & 0xFFFF);
            if (langId != 0)
            {
                try { k.Language = CultureInfo.GetCultureInfo(langId).Name; }
                catch { k.Language = "0x" + langId.ToString("X4"); }
            }

            // 只有中、日、韓文才有「把按鍵轉成文字」的輸入法
            int primary = langId & 0x3FF;
            if (primary != 0x04 && primary != 0x11 && primary != 0x12) return;
            if (!readIme) return;

            IntPtr ime = ImmGetDefaultIMEWnd(h);
            if (ime == IntPtr.Zero) return;
            IntPtr open, conv;
            if (SendMessageTimeout(ime, WM_IME_CONTROL, (IntPtr)IMC_GETOPENSTATUS, IntPtr.Zero, SMTO_ABORTIFHUNG, 100, out open) == IntPtr.Zero)
                return;
            if (SendMessageTimeout(ime, WM_IME_CONTROL, (IntPtr)IMC_GETCONVERSIONMODE, IntPtr.Zero, SMTO_ABORTIFHUNG, 100, out conv) == IntPtr.Zero)
                return;
            k.Open = open != IntPtr.Zero;
            k.Conversion = (int)(long)conv;
            k.ImeRead = true;
            k.Ime = Classify(k.Open, k.Conversion, langId);
            k.FullShape = k.Ime >= 2 && (k.Conversion & IME_CMODE_FULLSHAPE) != 0;
        }

        static bool IsCjk(long hkl)
        {
            int primary = (int)(hkl & 0x3FF);
            return primary == 0x04 || primary == 0x11 || primary == 0x12;
        }

        // 已安裝的鍵盤裡，挑一個不是中日韓文的（優先英文）；沒有傳回 0
        public static long EnglishLayout()
        {
            try
            {
                IntPtr[] list = new IntPtr[64];
                int n = GetKeyboardLayoutList(list.Length, list);
                long other = 0;
                for (int i = 0; i < n; i++)
                {
                    long h = (long)list[i];
                    if ((h & 0x3FF) == 0x09) return h;
                    if (other == 0 && !IsCjk(h)) other = h;
                }
                return other;
            }
            catch
            {
                return 0;
            }
        }

        // 要求視窗切換輸入語言（非同步，切換後要等一下才看得到）
        public static bool SetLayout(IntPtr h, long hkl)
        {
            try { return PostMessage(ImeTarget(h), WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, (IntPtr)hkl); }
            catch { return false; }
        }

        // 視窗裡真正有焦點的控制項（查問題用）
        public static IntPtr FocusWindow(IntPtr top)
        {
            try
            {
                uint pid;
                uint tid = GetWindowThreadProcessId(top, out pid);
                GUITHREADINFO gi = new GUITHREADINFO();
                gi.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
                return GetGUIThreadInfo(tid, ref gi) ? gi.hwndFocus : IntPtr.Zero;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        // 設定視窗的輸入法：open = 1 開 / 0 關 / -1 不變；conversion = -1 不變
        public static bool SetIme(IntPtr h, int open, int conversion)
        {
            try
            {
                IntPtr ime = ImmGetDefaultIMEWnd(ImeTarget(h));
                if (ime == IntPtr.Zero) return false;
                IntPtr r;
                bool ok = true;
                if (open >= 0)
                    ok &= SendMessageTimeout(ime, WM_IME_CONTROL, (IntPtr)IMC_SETOPENSTATUS, (IntPtr)open, SMTO_ABORTIFHUNG, 200, out r) != IntPtr.Zero;
                if (conversion >= 0)
                    ok &= SendMessageTimeout(ime, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)conversion, SMTO_ABORTIFHUNG, 200, out r) != IntPtr.Zero;
                return ok;
            }
            catch
            {
                return false;
            }
        }
    }
}
