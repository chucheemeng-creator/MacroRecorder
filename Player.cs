using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 播放引擎
    // 只透過 IPlaybackHost 和 Windows 打交道，所以可以換成假的來做自動測試
    // ------------------------------------------------------------------

    internal interface IPlaybackHost
    {
        void Status(string text);                       // 顯示在狀態列（可以從背景執行緒呼叫）
        bool AnyModifierDown();                         // Ctrl / Alt / Shift / Win 是否還按著
        void HighResolutionTimer(bool on);              // 1 毫秒的計時精度

        void SendKey(int vk, int scan, bool extended, bool keyUp);
        void SendUnicode(char c, bool keyUp);
        int ScanCode(int vk);
        void SendMouse(int x, int y, uint flags, int data);   // 移到 (x, y) 並送出 flags
        void SendMouseButton(uint flags, int data);           // 在目前游標位置送出 flags

        int ScreenColor(int x, int y);                  // 0xRRGGBB；讀不到傳回 -1

        IntPtr FindWindow(WindowRef w);                 // 找不到傳回 IntPtr.Zero
        bool SameKind(IntPtr h, WindowRef w);           // 這個視窗和 w 是同一種視窗（播放時綁定前景視窗用：類別相同，或標題相符；不比程式名稱，Sandboxie 裡的程式檔名可能不同）
        string DescribeWindow(IntPtr h);                // 視窗的說明：程式「標題」（紀錄、錯誤訊息用）
        bool WindowAlive(IntPtr h);                     // 視窗還在而且看得到
        bool RestoreIfMinimized(IntPtr h);              // 傳回 true 表示剛從縮小還原
        bool ClientToScreen(IntPtr h, ref Native.POINT p);
        bool IsTopAt(IntPtr h, Native.POINT p);         // 這個點最上層的是不是這個視窗
        void BringToFront(IntPtr h);
        string WindowAtDescription(Native.POINT p);     // 這個點上的視窗（錯誤訊息用）

        // 輸入要送去的程式疑似以系統管理員身分執行（而本程式不是）時，傳回程式名稱；否則 ""
        // mode：0 = 這個點上的視窗，1 = 游標所在的視窗，2 = 目前的前景視窗（鍵盤）
        string ElevatedTargetAt(Native.POINT p, int mode);
        void Warn(string text);                         // 提醒使用者，但不中斷播放
        void WarnImportant(string text);                // 同上，但安靜模式也要通知

        void WriteLog(string text);                     // 寫進播放紀錄（前面會自動加上時間）
        KeyboardInfo Keyboard(bool readIme);            // 目前的前景程式、輸入語言、輸入法狀態；readIme = false 不問輸入法（快）；讀不到傳回 null
        KeyboardInfo ImeStateOf(IntPtr window);         // 某個視窗的輸入法狀態；視窗已經關閉傳回 null
        bool SetIme(IntPtr window, int open, int conversion);   // open：1 / 0 / -1 不變；conversion：-1 不變
        long EnglishLayout();                           // 已安裝的英文（非中日韓）鍵盤；沒有傳回 0
        bool SetLayout(IntPtr window, long layout);     // 要求視窗切換輸入語言
        Native.POINT CursorPosition();                  // 目前游標位置（螢幕座標）
        bool AwayPoint(int x, int y, int w, int h, out int px, out int py);   // 找圖前把游標移開用：離這塊範圍最遠的螢幕角落（優先選不在範圍裡的）；找不到傳回 false

        int[] CaptureScreen(int x, int y, int w, int h);           // 截取一塊畫面（0xRRGGBB）；失敗傳回 null
        bool VirtualScreen(out int x, out int y, out int w, out int h);   // 所有螢幕合起來的範圍
        string InputBlocked();                          // 螢幕鎖定等送不出輸入的狀況："" = 正常，否則是原因
        int DpiAt(int x, int y);                        // (x, y) 所在螢幕的 DPI（96 = 縮放 100%）；讀不到傳回 0
        string StartProgram(string file, string args);  // 執行程式或開啟檔案；成功傳回 ""，否則是原因
        IntPtr FindWindowTitled(WindowRef w, string titlePart);   // 和 FindWindow 一樣，但標題要包含 titlePart
        bool SetWindowState(IntPtr h, int mode, int x, int y, int w, int hh);   // 切換視窗（見 EventType.ActivateWindow）
        IntPtr ForegroundWindow();                      // 目前的前景視窗（暫停後切回去用）
        void Paused(string line, string info, int why); // 停下來了（line = 下一個動作的編號，why 0 暫停 / 1 中斷點 / 2 單步）；繼續時 line = ""
        bool ClientSize(IntPtr window, out int w, out int h);      // 視窗工作區的大小
        int TakeSendFailures();                         // 上次問到現在，有幾個模擬的按鍵 / 滑鼠被 Windows 擋掉（問完歸零）
    }

    internal class PlayJob
    {
        public string Label = "";
        public MacroEvent[] Macro;
        public FlowInfo Flow;
        public Dictionary<int, WindowRef> Windows;
        public int Loops = 1;          // 0 = 無限
        public double Speed = 1;
        public int Gap;                // 每輪間隔毫秒
        public int FindWaitMs;         // 找視窗最多等幾毫秒
        public int RandomPct;          // 延遲隨機 ±幾 %（0 = 不隨機）
        public int ClickJitter;        // 點擊位置隨機偏移，最多幾個像素（0 = 不偏移）
        public bool HumanMove;         // 滑鼠擬人移動：按下前沿彎曲、有快有慢的路線滑過去
        public ICollection<string> ElevatedWarned;   // 播放前已經提醒過（或問過）的系統管理員程式：播放中不再提醒第二次
        public bool MoveAway;          // 找圖前，游標在搜尋範圍裡就先移到螢幕角落（避免滑鼠經過變色的圖示對不上）
        public bool BindForeground;    // 播放時才綁定視窗：和 ForegroundAtStart 視窗類別相同的視窗，都改用那一個視窗
        public IntPtr ForegroundAtStart = IntPtr.Zero;   // 按下播放的當下，最前面的視窗（或程式猜的：本程式在最前面時，是最近操作過、類別相符的視窗）
        public int BindCountdownMs;    // 綁定前先倒數幾毫秒，讓使用者點選要操作的視窗（0 = 不倒數）；倒數結束時最前面的視窗優先，不符再用 ForegroundAtStart
        public List<KeyValuePair<string, long>> StartCounters;   // 計數跨次累積：上次的計數（null = 從 0 開始）
        public Random Rng = null;      // 測試時可以指定種子；null = 自動
        public string StopKeyText = "F11";   // 狀態列提示用
        public bool VerboseLog;        // 詳細紀錄：每個動作都記下來
        public string Source = "";     // 巨集檔案（紀錄用）
        public bool Elevated;          // 本程式是不是系統管理員身分（紀錄用）
        public bool ImeAutoEnglish;    // 要按字母鍵時，輸入法在中文模式就切成英數，播完切回來
        public string[] Lines;         // 每個動作在清單裡的編號（紀錄用，例如 "12"、"3→#2:5"）；null = 依順序 1、2、3…
        public int StartPc;            // 第一輪從第幾個動作開始（從選取處開始播放）
        public string RangeNote = "";  // 播放範圍說明（紀錄用），例如「從第 5 個動作開始」
        public bool LockPause = true;  // 螢幕鎖定時：true = 暫停，解鎖後繼續；false = 停止播放
        public int LockPollMs = 500;   // 鎖定中每隔多久看一次解鎖了沒有
        public int ResumeDelayMs = 5000;   // 解鎖後等幾毫秒才繼續（讓使用者有時間按停止）
        public int PauseResumeMs = 3000;   // 使用者按「繼續」後倒數幾毫秒才繼續（讓手離開鍵盤滑鼠）
        public string PauseKeyText = "Pause";   // 狀態列提示用
        public int WindowPollMs = 200;     // 等待視窗：每隔多久找一次
        public bool UseBreakpoints = true; // 中斷點有效（定時執行、啟動時自動執行不停在中斷點）
        public bool StartStepping;         // 單步執行：第一個動作之前就停下來
        public string StepKeyText = "F10"; // 狀態列提示用
    }

    internal class PlayResult
    {
        public int Rounds;             // 完整跑完幾輪
        public bool Cancelled;         // 被停止
        public string Error = "";      // 中斷原因；正常結束是 ""
        public string Counters = "";   // 計數結果（沒有用到計數是 ""）
        public List<KeyValuePair<string, long>> CounterValues = new List<KeyValuePair<string, long>>();   // 計數結果（存檔用）
    }

    internal class Player
    {
        readonly IPlaybackHost host;
        volatile bool stopRequested;
        volatile bool pauseRequested;      // 使用者按了暫停（播放執行緒會在下一個安全的地方停下來）
        volatile bool stepPending;         // 單步：下一個動作之前停下來
        volatile bool stepResume;          // 這次是按「單步」繼續的（不倒數）
        int pauseWhy;                      // 0 使用者暫停 / 1 中斷點 / 2 單步
        bool useBreakpoints;
        string stepKeyText = "";
        MacroEvent[] curMacro;             // 這次播放的動作（暫停時顯示下一個動作用）
        readonly Dictionary<int, IntPtr> winCache = new Dictionary<int, IntPtr>();
        readonly HashSet<int> boundWins = new HashSet<int>();    // 播放時綁定前景視窗：這些視窗編號固定用 winCache 裡的視窗，不再重找
        readonly HashSet<string> warnedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ---- 播放紀錄 ----
        bool verbose;
        int curRound, curPc;               // 目前執行到哪裡（紀錄用）
        string[] lines;                    // 每個動作在清單裡的編號
        int[] enclosingLoop;               // 每個動作所在的（最內層）迴圈開頭；-1 = 不在迴圈裡
        int[] curLoopIter;                 // 這一輪每個迴圈已經跑完幾圈
        string lastKeyboard = "";          // 上次記下的鍵盤狀態
        bool imeWarned;
        int randomPct;
        int clickJitter;
        int jitterX, jitterY;              // 這次按下滑鼠用的偏移（放開前都用同一個）
        bool humanMove;
        bool moveAway;
        readonly HashSet<MacroEvent> moveAwayNoted = new HashSet<MacroEvent>();
        double playSpeed = 1;

        // ---- 螢幕鎖定 ----
        bool lockPause;
        int lockPollMs, resumeMs;
        string lockError = "";             // 鎖定而停止播放的原因
        double lockPausedMs;               // 因為鎖定暫停了多久（全部加起來）
        int lockPauses;                    // 暫停了幾次
        double userPausedMs;               // 使用者暫停了多久
        int userPauses;
        double pausedMs;                   // 鎖定 + 使用者暫停，全部加起來（後面的延遲往後延這麼多）
        int pauseResumeMs, windowPollMs;
        string pauseKeyText = "";
        Dictionary<string, MacroEvent> pressedRef;   // 目前按著的鍵（解鎖後放開）
        string playLabel = "", stopKeyText = "";

        // ---- 找圖 ----
        IntPtr resolvedWindow;             // ResolvePoint 最後找到的視窗
        string lastImageNote = "";         // 最後一次找圖的結果（紀錄用）
        bool lastCond;                     // 最後一次條件判斷的結果
        readonly Dictionary<MacroEvent, KeyValuePair<int, ImageTemplate>> tplCache = new Dictionary<MacroEvent, KeyValuePair<int, ImageTemplate>>();
        // 最後一次找圖用的畫面（找不到時查最接近的位置）
        int[] lastHay;
        int[] textBuf;                     // 文字模式：轉成黑白的畫面（重複使用）
        int lastRX, lastRY, lastRW, lastRH, lastTol, lastSim;
        bool lastIgnoreBg;
        ImageTemplate lastTpl;
        string lastScaleHint = "";         // 最後一次找圖：截圖時和現在的縮放不同的提醒
        readonly HashSet<MacroEvent> scaleWarned = new HashSet<MacroEvent>();   // 已經在紀錄裡提醒過縮放的動作
        Random rng = new Random();
        bool imeAuto;
        // 播放中切成英數的視窗 → 原本的輸入法狀態（播完切回來）
        readonly Dictionary<IntPtr, KeyboardInfo> imeSaved = new Dictionary<IntPtr, KeyboardInfo>();
        readonly Dictionary<IntPtr, int> imeRepeats = new Dictionary<IntPtr, int>();     // 播放中又跳回中文、重新切換的次數
        const int TrailSize = 20;          // 一般紀錄不記每個動作，但出錯時列出最後 20 個
        readonly string[] trail = new string[TrailSize];
        int trailCount, trailNext;

        public Player(IPlaybackHost host)
        {
            this.host = host;
        }

        public void Stop()
        {
            stopRequested = true;
        }

        // 暫停 / 繼續；傳回切換後是不是暫停中（繼續 = 一直播到下一個中斷點）
        public bool TogglePause()
        {
            stepPending = false;
            stepResume = false;
            if (!pauseRequested) pauseWhy = 0;
            pauseRequested = !pauseRequested;
            return pauseRequested;
        }

        // 單步：停著的話執行一個動作再停；播放中的話在下一個動作之前停
        public void Step()
        {
            stepPending = true;
            if (pauseRequested)
            {
                stepResume = true;
                pauseRequested = false;
            }
        }

        public bool Paused
        {
            get { return pauseRequested; }
        }

        public PlayResult Run(PlayJob job)
        {
            PlayResult result = new PlayResult();
            MacroEvent[] macro = job.Macro;
            curMacro = macro;
            FlowInfo flow = job.Flow;
            string label = job.Label;
            int loops = job.Loops;
            double speed = job.Speed > 0 ? job.Speed : 1;

            // 記錄目前「按下但還沒放開」的鍵，停止時統一放開，避免卡鍵
            Dictionary<string, MacroEvent> pressed = new Dictionary<string, MacroEvent>();
            bool abort = false;
            pressedRef = pressed;
            lockPause = job.LockPause;
            lockPollMs = Math.Max(10, job.LockPollMs);
            resumeMs = Math.Max(0, job.ResumeDelayMs);
            lockError = "";
            lockPausedMs = 0;
            lockPauses = 0;
            userPausedMs = 0;
            userPauses = 0;
            pausedMs = 0;
            // 不重設暫停狀態：剛啟動就按的暫停 / 單步要保留（每次播放都是新的 Player）
            if (job.StartStepping) stepPending = true;
            useBreakpoints = job.UseBreakpoints;
            stepKeyText = job.StepKeyText;
            pauseResumeMs = Math.Max(0, job.PauseResumeMs);
            windowPollMs = Math.Max(10, job.WindowPollMs);
            pauseKeyText = job.PauseKeyText;
            playLabel = label;
            stopKeyText = job.StopKeyText;
            winCache.Clear();
            boundWins.Clear();
            warnedTargets.Clear();
            if (job.ElevatedWarned != null) foreach (string n in job.ElevatedWarned) warnedTargets.Add(n);
            verbose = job.VerboseLog;
            lines = job.Lines != null && job.Lines.Length == macro.Length ? job.Lines : null;
            curRound = 0;
            curPc = -1;
            imeWarned = false;
            imeAuto = job.ImeAutoEnglish;
            randomPct = Math.Max(0, Math.Min(MaxRandomPct, job.RandomPct));
            if (job.Rng != null) rng = job.Rng;
            clickJitter = Math.Max(0, Math.Min(MaxClickJitter, job.ClickJitter));
            jitterX = jitterY = 0;
            humanMove = job.HumanMove;
            moveAway = job.MoveAway;
            moveAwayNoted.Clear();
            tplCache.Clear();
            scaleWarned.Clear();
            scaledCache.Clear();
            lastScale = 1;
            lastScaleHint = "";
            playSpeed = job.Speed > 0 ? job.Speed : 1;
            imeSaved.Clear();
            imeRepeats.Clear();
            ResetImeCache();
            trailCount = 0;
            trailNext = 0;
            Stopwatch total = Stopwatch.StartNew();
            counters.Clear();
            counterOrder.Clear();
            startCounters.Clear();
            // 計數跨次累積：接著上次的數字
            if (job.StartCounters != null)
                foreach (KeyValuePair<string, long> kv in job.StartCounters)
                {
                    CounterRef(kv.Key);
                    counters[kv.Key.Trim()] = kv.Value;
                    startCounters[kv.Key.Trim()] = kv.Value;
                }
            // 巨集裡用到的計數先登記為 0：結果才會列出「中獎 0」這種一次都沒加到的
            dataFiles.Clear();
            dataStamps.Clear();
            dataFields.Clear();
            host.TakeSendFailures();      // 之前留下的不算這一次
            sendFailures = 0;
            sendWarned = false;
            dataCounters.Clear();
            stopAfterRound = false;
            foreach (MacroEvent ce in macro)
            {
                if (ce.Type == EventType.Counter && ce.Vk != CounterOp.Log) CounterRef(ce.Text);
                if (ce.Type == EventType.ReadData)
                {
                    string df, dc;
                    MacroEvent.SplitCommand(ce.Text, out df, out dc);
                    if (dc == "") dc = L.T("第幾筆", "row");      // 和 ReadData 的預設名稱一樣
                    CounterRef(dc);
                    dataCounters.Add(dc);
                }
            }
            LogStart(job);
            if (job.StartCounters != null)
                Log(startCounters.Count > 0
                    ? L.T("計數跨次累積，延續上次的計數：", "Counters carried over from last time: ") + CounterSummary()
                    : L.T("計數跨次累積：第一次，從 0 開始", "Counters carried over: first run, starting from 0"));

            // 用 Ctrl+Alt+Fn 啟動時，手指還按著 Ctrl / Alt；
            // 要等放開才開始，否則巨集打的字會變成 Ctrl+Alt+字
            if (host.AnyModifierDown())
            {
                host.Status(label + L.T("：請放開 Ctrl / Alt / Shift / Win，放開後開始播放…", ": release Ctrl / Alt / Shift / Win to start playing…"));
                while (host.AnyModifierDown() && !stopRequested)
                    Thread.Sleep(20);
                Thread.Sleep(50);
                Log(L.Fmt("等使用者放開 Ctrl / Alt / Shift / Win：{0} 毫秒", "Waited for Ctrl / Alt / Shift / Win to be released: {0} ms",
                    total.ElapsedMilliseconds));
            }

            if (job.BindForeground)
            {
                IntPtr liveFg = IntPtr.Zero;
                if (job.BindCountdownMs > 0)
                {
                    if (!BindCountdown(job, out liveFg))
                    {
                        result.Cancelled = true;
                        Log(L.T("播放前倒數時被停止", "Stopped during the countdown before playing"));
                        LogEnd(job, result, total);
                        return result;
                    }
                }
                string bindError = BindForegroundWindows(job, liveFg);
                if (bindError != "")
                {
                    Log(bindError);
                    result.Error = bindError;
                    LogEnd(job, result, total);
                    return result;
                }
            }

            host.HighResolutionTimer(true);
            try
            {
                // 每個動作在哪個迴圈裡（紀錄寫「第幾圈」用）
                enclosingLoop = new int[macro.Length];
                Stack<int> openLoops = new Stack<int>();
                for (int i = 0; i < macro.Length; i++)
                {
                    enclosingLoop[i] = openLoops.Count > 0 ? openLoops.Peek() : -1;
                    if (macro[i].Type == EventType.Loop) openLoops.Push(i);
                    else if (macro[i].Type == EventType.EndLoop && openLoops.Count > 0) openLoops.Pop();
                }

                while (!stopRequested && !abort && (loops == 0 || result.Rounds < loops))
                {
                    int round = result.Rounds + 1;
                    curRound = round;
                    string roundText = loops == 0
                        ? L.Fmt("{0} 第 {1} 輪（無限重複）", "{0} round {1} (repeating forever)", label, round)
                        : L.Fmt("{0} 第 {1} / {2} 輪", "{0} round {1} / {2}", label, round, loops);
                    host.Status(L.Fmt("播放中… {0}（按 {1} 停止）", "Playing… {0} ({1} to stop)", roundText, job.StopKeyText));

                    Stopwatch sw = Stopwatch.StartNew();
                    double target = 0;
                    int n = macro.Length;
                    int[] loopIter = new int[n];          // 迴圈已經跑了幾圈
                    curLoopIter = loopIter;
                    bool[] loopReentry = new bool[n];     // true = 從「結束迴圈」跳回來的
                    double[] loopStartMs = new double[n];
                    bool[] commentLogged = new bool[n];   // 一般紀錄：同一個註解每輪只記一次
                    int pc = 0;                           // 目前執行到第幾個動作
                    if (round == 1 && job.StartPc > 0 && job.StartPc < n) pc = job.StartPc;   // 從選取處開始播放
                    bool retry = false;                   // 做到一半碰上螢幕鎖定，解鎖後重做同一個動作（延遲不再加一次）
                    while (pc < n)
                    {
                        MacroEvent e = macro[pc];
                        curPc = pc;
                        EventType t = e.Type;
                        bool reentry = t == EventType.Loop && loopReentry[pc];
                        if (!reentry && !retry) target += Jitter(e.Delay / speed);
                        bool redo = retry;      // 解鎖後重做的同一個動作：中斷點不再停第二次
                        retry = false;
                        if (!WaitUntil(sw, ref target)) break;

                        // 單步、中斷點：在執行這個動作之前停下來（下面的 LockGate 會停）
                        if (stepPending)
                        {
                            stepPending = false;
                            pauseWhy = 2;
                            pauseRequested = true;
                        }
                        else if (e.Breakpoint && useBreakpoints && !redo)
                        {
                            pauseWhy = 1;
                            pauseRequested = true;
                        }

                        // 螢幕鎖定：暫停到解鎖（之後的延遲照原本的間隔），或停止播放
                        double paused0 = pausedMs;
                        if (!LockGate()) break;
                        target += pausedMs - paused0;

                        if (t == EventType.Wait)
                        {
                            Trace(ActionText(e));
                            target += Jitter(e.Data);   // 固定等待，不受速度倍率影響（隨機延遲照樣套用）
                            if (!WaitUntil(sw, ref target)) break;
                            pc++;
                            continue;
                        }

                        if (t == EventType.TypeText)
                        {
                            CheckElevated(0, 0, 2);
                            Trace(ActionText(e) + CheckKeyboard(e, pressed));
                            // 打字要花時間，花掉的時間不算進後面動作的延遲
                            double t0 = sw.Elapsed.TotalMilliseconds;
                            TypeText(ExpandCounters(e.Text), e.Data / speed);
                            target += sw.Elapsed.TotalMilliseconds - t0;
                            CheckSendFailures();
                            if (stopRequested) break;
                            pc++;
                            continue;
                        }

                        if (t == EventType.Counter)
                        {
                            DoCounter(e, roundText);
                            pc++;
                            continue;
                        }

                        // ---- 讀取資料：讀下一筆，欄位放進 {名稱} ----
                        if (t == EventType.ReadData)
                        {
                            string fail;
                            int got = ReadData(e, out fail);
                            if (got < 0)
                            {
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc), fail);
                                abort = true;
                                break;
                            }
                            if (got == 0)
                            {
                                // 讀完了：跳出所在的迴圈；不在迴圈裡、或選了「結束播放」就馬上結束。
                                // 這一輪後面的動作不做：它們是處理「這一筆」的，已經沒有資料了（要收尾就用「跳出迴圈」，收尾放在迴圈後面）
                                int s = enclosingLoop != null && pc < enclosingLoop.Length ? enclosingLoop[pc] : -1;
                                if (e.Vk == ReadEnd.BreakLoop && s >= 0)
                                {
                                    loopReentry[s] = false;
                                    pc = flow.EndOf[s] + 1;
                                }
                                else
                                {
                                    stopAfterRound = true;
                                    pc = n;
                                }
                                continue;
                            }
                            pc++;
                            continue;
                        }

                        if (t == EventType.CallMacro)
                        {
                            // 被呼叫的巨集已經在播放前展開，接在這個動作後面；這裡只記下來
                            Trace(ActionText(e));
                            pc++;
                            continue;
                        }

                        if (t == EventType.Comment)
                        {
                            host.Status(L.Fmt("播放中… {0}  #{1}：{2}", "Playing… {0}  #{1}: {2}", roundText, Line(pc), e.Text));
                            if (verbose || !commentLogged[pc])
                            {
                                commentLogged[pc] = true;
                                Log(At() + "  " + L.T("註解：", "Comment: ") + e.Text);
                            }
                            pc++;
                            continue;
                        }

                        // ---- 流程控制 ----
                        if (t == EventType.Else)
                        {
                            pc = flow.EndOf[pc] + 1;          // 「如果」成立的部分做完了，跳過「否則」
                            continue;
                        }
                        if (t == EventType.EndIf)
                        {
                            pc++;
                            continue;
                        }
                        if (t == EventType.Break)
                        {
                            int s = flow.StartOf[pc];
                            Trace(ActionText(e));
                            loopReentry[s] = false;
                            pc = flow.EndOf[s] + 1;
                            continue;
                        }
                        if (t == EventType.EndLoop)
                        {
                            int s = flow.StartOf[pc];
                            loopIter[s]++;
                            // 每一圈至少 10 毫秒，避免迴圈空轉吃光 CPU
                            if (target < loopStartMs[s] + 10) target = loopStartMs[s] + 10;
                            if (!WaitUntil(sw, ref target)) break;
                            loopReentry[s] = true;
                            pc = s;
                            continue;
                        }
                        if (t == EventType.WaitColor || t == EventType.If || t == EventType.Loop)
                        {
                            double t0 = sw.Elapsed.TotalMilliseconds, p0 = pausedMs;
                            string fail = "";
                            bool ok = true;
                            bool cond = true;
                            int seen = -1;
                            if (t == EventType.WaitColor)
                                ok = WaitForColor(e, job, roundText, Line(pc), out fail, out seen);
                            else if (t == EventType.If && e.Param > 0 && !e.IsCounterCheck)
                                cond = WaitForCondition(e, job, roundText, Line(pc), out ok, out fail, out seen);
                            else if (e.IsColorCheck)
                                cond = CheckColor(e, job, out ok, out fail, out seen);
                            double spent = sw.Elapsed.TotalMilliseconds - t0;      // 推進時間軸用（含暫停）
                            double waitedMs = spent - (pausedMs - p0);              // 紀錄裡寫的「等了幾毫秒」：不含暫停、鎖定
                            // 讀顏色、等顏色花掉的時間不算進後面動作的延遲
                            target += spent;
                            if (stopRequested) break;
                            // 判斷到一半螢幕鎖定了：截到的畫面是黑的，結果不能用；解鎖後重新判斷這個動作
                            if (!e.IsCounterCheck && Blocked())
                            {
                                if (!LockRetry(ref target)) break;
                                retry = true;
                                continue;
                            }
                            if (!ok)
                            {
                                if (seen >= 0) Trace(ActionText(e) + "  → " + SeenText(seen));
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc), fail);
                                abort = true;
                                break;
                            }

                            if (t == EventType.WaitColor)
                            {
                                // 一般紀錄：真的有等（或等不到就繼續）才記
                                bool met = lastCond;
                                if (verbose || waitedMs >= 100 || !met)
                                    Log(At() + "  " + ActionText(e) + "  → " + (met
                                        ? L.Fmt("成立，等了 {0} 毫秒", "met after {0} ms", (int)waitedMs)
                                        : L.Fmt("等了 {0} 毫秒還是沒有，繼續（{1}）", "not met after {0} ms, continuing ({1})", (int)waitedMs, SeenText(seen))));
                                pc++;
                            }
                            else if (t == EventType.If)
                            {
                                string waited = e.Param > 0
                                    ? (cond ? L.Fmt("，等了 {0} 毫秒", ", after {0} ms", (int)waitedMs)
                                            : L.Fmt("，{0} 毫秒內都沒有成立", ", not true within {0} ms", e.Param))
                                    : "";
                                string ifLine = ActionText(e) + "  → " + (cond ? L.T("成立", "true") : L.T("不成立", "false")) + waited + Paren(SeenText(seen));
                                // 有等待的「如果」：真的有等過才寫進一般紀錄（和等待顏色一樣）
                                if (!verbose && e.Param > 0 && (waitedMs >= 100 || !cond)) Log(At() + "  " + ifLine);
                                else Trace(ifLine);
                                if (cond) pc++;
                                else pc = flow.ElseOf[pc] >= 0 ? flow.ElseOf[pc] + 1 : flow.EndOf[pc] + 1;
                            }
                            else
                            {
                                if (!reentry) loopIter[pc] = 0;
                                loopReentry[pc] = false;
                                loopStartMs[pc] = sw.Elapsed.TotalMilliseconds;
                                bool enter;
                                if (e.Vk == LoopMode.Until) enter = !cond;              // 直到條件成立才停
                                else if (e.Vk == LoopMode.While) enter = cond;          // 條件成立時重複
                                else enter = e.Param == 0 || loopIter[pc] < e.Param;
                                Trace(ActionText(e) + "  → " + (enter
                                    ? L.Fmt("第 {0} 圈", "pass {0}", loopIter[pc] + 1)
                                    : L.T("結束", "done")) + (e.IsColorCheck ? Paren(SeenText(seen)) : ""));
                                pc = enter ? pc + 1 : flow.EndOf[pc] + 1;
                            }
                            continue;
                        }

                        // ---- 找圖點擊 ----
                        if (t == EventType.ClickImage)
                        {
                            double t0 = sw.Elapsed.TotalMilliseconds;
                            string fail;
                            bool ok;
                            int fx, fy;
                            bool found = WaitForImage(e, job, roundText, Line(pc), out ok, out fail, out fx, out fy);
                            if (stopRequested) break;
                            if (Blocked())
                            {
                                target += sw.Elapsed.TotalMilliseconds - t0;
                                if (!LockRetry(ref target)) break;
                                retry = true;
                                continue;
                            }
                            if (!ok)
                            {
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc), fail);
                                abort = true;
                                break;
                            }
                            if (!found)
                            {
                                string best = BestNote();
                                if (best != "") lastImageNote += L.T("；", "; ") + best;
                                target += sw.Elapsed.TotalMilliseconds - t0;
                                if (e.Vk == OnTimeout.Continue)
                                {
                                    Log(At() + "  " + ActionText(e) + "  → " + L.T("找不到圖片，繼續", "image not found, continuing") + L.T("（", " (") + lastImageNote + L.T("）", ")"));
                                    pc++;
                                    continue;
                                }
                                Trace(ActionText(e) + "  → " + lastImageNote);
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc),
                                    (e.Param > 0
                                        ? L.Fmt("等了 {0} 毫秒還是找不到圖片，已停止播放。", "Waited {0} ms but the image was not found. Playback stopped.", e.Param)
                                        : L.T("找不到圖片，已停止播放。", "The image was not found. Playback stopped."))
                                    + (best != "" ? "\n" + best : ""));
                                abort = true;
                                break;
                            }
                            ImageSpec cs = ImageSpec.Parse(e.Text);
                            string note = ClickAt(e.Data, fx + (cs != null ? ImageScale.Pos(cs.ClickDX, lastScale) : 0),
                                fy + (cs != null ? ImageScale.Pos(cs.ClickDY, lastScale) : 0));
                            Trace(ActionText(e) + "  → " + lastImageNote + note);
                            target += sw.Elapsed.TotalMilliseconds - t0;
                            CheckSendFailures();
                            if (stopRequested) break;
                            pc++;
                            continue;
                        }

                        // ---- 執行程式 ----
                        if (t == EventType.RunProgram)
                        {
                            string file, args;
                            MacroEvent.SplitCommand(e.Text, out file, out args);
                            string err;
                            try { err = host.StartProgram(file, args); }
                            catch (Exception ex) { err = ex.Message; }
                            Trace(ActionText(e) + (err == "" ? "" : "  → " + err));
                            if (err != "")
                            {
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc),
                                    L.T("無法執行程式：", "Could not run the program: ") + err);
                                abort = true;
                                break;
                            }
                            pc++;
                            continue;
                        }

                        // ---- 等待視窗 ----
                        if (t == EventType.WaitWindow)
                        {
                            double t0 = sw.Elapsed.TotalMilliseconds, p0 = pausedMs;
                            string fail;
                            bool met = WaitForWindow(e, job, roundText, Line(pc), out fail);
                            double spent = sw.Elapsed.TotalMilliseconds - t0;
                            double waitedMs = spent - (pausedMs - p0);      // 紀錄用：不含暫停、鎖定
                            target += spent;
                            if (stopRequested) break;
                            if (!met)
                            {
                                if (fail == "" && e.Vk == OnTimeout.Continue)
                                {
                                    Log(At() + "  " + ActionText(e) + "  → " + L.Fmt("等了 {0} 毫秒還是沒有，繼續", "not met after {0} ms, continuing", (int)waitedMs));
                                    pc++;
                                    continue;
                                }
                                Trace(ActionText(e));
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc),
                                    fail != "" ? fail : L.Fmt("等了 {0} 毫秒，視窗還是沒有{1}，已停止播放。", "Waited {0} ms, but the window did not {1}. Playback stopped.",
                                        e.Param, (e.Flags & EventFlag.WaitClose) != 0 ? L.T("關閉", "close") : L.T("出現", "appear")));
                                abort = true;
                                break;
                            }
                            string wl = ActionText(e) + "  → " + L.Fmt("成立，等了 {0} 毫秒", "met after {0} ms", (int)waitedMs);
                            if (!verbose && waitedMs >= 100) Log(At() + "  " + wl);
                            else Trace(wl);
                            pc++;
                            continue;
                        }

                        // ---- 切換視窗 ----
                        if (t == EventType.ActivateWindow)
                        {
                            double t0 = sw.Elapsed.TotalMilliseconds;
                            string fail;
                            IntPtr h = FindWindowWaiting(e, job, job.FindWaitMs, out fail);
                            if (stopRequested) break;
                            if (h == IntPtr.Zero)
                            {
                                Trace(ActionText(e));
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc), fail);
                                abort = true;
                                break;
                            }
                            bool okw = host.SetWindowState(h, e.Vk, e.X, e.Y, e.Data, e.Param);
                            WaitUntil(Stopwatch.StartNew(), 150);      // 等視窗切換完成、重畫
                            target += sw.Elapsed.TotalMilliseconds - t0;
                            Trace(ActionText(e) + (okw ? "" : L.T("  → 沒有成功（視窗可能不接受）", "  → did not succeed (the window may refuse)")));
                            pc++;
                            continue;
                        }

                        // ---- 滑鼠 / 鍵盤 ----
                        int x = e.X;
                        int y = e.Y;
                        if (e.IsMouse && e.Win >= 0)
                        {
                            // 找視窗可能要等，等掉的時間不算進原本的延遲
                            double t0 = sw.Elapsed.TotalMilliseconds;
                            string fail;
                            Native.POINT p;
                            bool ok = ResolvePoint(e, job, out p, out fail);
                            target += sw.Elapsed.TotalMilliseconds - t0;
                            if (stopRequested) break;
                            if (!ok && Blocked())
                            {
                                if (!LockRetry(ref target)) break;
                                retry = true;
                                continue;
                            }

                            if (ok)
                            {
                                x = p.X;
                                y = p.Y;
                            }
                            else if (e.Type != EventType.MouseMove)
                            {
                                // 點擊找不到目標就停下來，避免點到不該點的地方
                                result.Error = L.Fmt("{0} 第 {1} 個動作：{2}", "{0} action {1}: {2}", label, Line(pc), fail);
                                abort = true;
                                break;
                            }
                            // 滑鼠移動找不到視窗時，用錄製時的螢幕座標代替
                        }

                        // 點擊位置隨機偏移：按下時決定偏移，按住期間（拖曳的移動、放開）都用同一個，
                        // 點擊才不會變成拖曳；一般的滑鼠移動、目前游標位置的點擊不偏移
                        if (clickJitter > 0 && e.IsMouse && e.Win != MacroEvent.AtCursor)
                        {
                            bool down = t == EventType.LeftDown || t == EventType.RightDown
                                || t == EventType.MiddleDown || t == EventType.XDown;
                            bool held = MouseHeld(pressed);
                            if (down && !held) PickOffset(clickJitter, rng, out jitterX, out jitterY);
                            if (down || held)
                            {
                                x += jitterX;
                                y += jitterY;
                            }
                        }

                        // 滑鼠擬人移動：游標還離目標有一段距離時，先滑過去再按（花掉的時間不算進後面的延遲）
                        int glideMs = 0;
                        if (humanMove && NeedsGlide(e, pressed))
                        {
                            double g0 = sw.Elapsed.TotalMilliseconds;
                            glideMs = Glide(x, y);
                            target += sw.Elapsed.TotalMilliseconds - g0;
                            if (stopRequested) break;
                        }

                        string extra = glideMs > 0 ? L.Fmt("  （滑過去 {0} 毫秒）", "  (glided {0} ms)", glideMs) : "";
                        if (t == EventType.KeyDown)
                        {
                            CheckElevated(0, 0, 2);
                            extra = CheckKeyboard(e, pressed);
                        }
                        else if (t == EventType.LeftDown || t == EventType.RightDown || t == EventType.MiddleDown
                                 || t == EventType.XDown || t == EventType.Wheel || t == EventType.HWheel)
                            CheckElevated(x, y, e.Win == MacroEvent.AtCursor ? 1 : 0);

                        // 滑鼠移動太多了，紀錄裡不寫
                        if (t != EventType.MouseMove)
                            Trace(ActionText(e) + (e.IsMouse && e.Win >= 0
                                ? L.Fmt("  → 螢幕 ({0}, {1})", "  → screen ({0}, {1})", x, y) : "") + extra);

                        Execute(e, x, y, pressed);
                        NoteImeEffect(e, pressed);
                        CheckSendFailures();
                        pc++;
                    }
                    ReleaseAll(pressed);
                    if (stopRequested || abort) break;
                    result.Rounds++;
                    if (stopAfterRound)
                    {
                        curPc = -1;
                        Log(L.Fmt("第 {0} 輪完成，資料讀完了，結束播放", "Round {0} finished; all data has been read, playback ends", round));
                        break;
                    }
                    curPc = -1;

                    // 一般紀錄：重複 1～100 輪時每輪都記；無限或超過 100 輪時，前 10 輪每輪都記，之後每 100 輪記一次
                    bool everyRound = verbose || (loops >= 1 && loops <= 100);
                    if (everyRound || round <= 10 || round % 100 == 0)
                        Log(L.Fmt("第 {0} 輪完成，耗時 {1} 秒", "Round {0} finished in {1} s",
                            round, sw.Elapsed.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture))
                            + (!everyRound && round == 10
                                ? L.T("（之後每 100 輪記一次）", " (from now on, every 100th round is logged)") : ""));

                    if ((loops == 0 || result.Rounds < loops) && job.Gap > 0)
                        WaitUntil(Stopwatch.StartNew(), Jitter(job.Gap));
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                Log(At() + "  " + L.T("程式錯誤：", "Program error: ") + ex.ToString());
            }
            finally
            {
                ReleaseAll(pressed);
                RestoreIme();
                host.HighResolutionTimer(false);
                // 找圖：不再需要最後一張截圖與圖片樣本，播放結束就放掉（不要留到下次播放）
                lastHay = null;
                lastTpl = null;
                tplCache.Clear();
                scaledCache.Clear();
            }

            if (lockError != "" && result.Error == "") result.Error = lockError;
            result.Cancelled = stopRequested && lockError == "";
            CheckSendFailures();
            // 問輸入法花的時間：詳細紀錄、或總共超過 0.3 秒時記下來（查「為什麼播得比較慢」用）
            if (imeQueries > 0 && (verbose || imeQueryMs >= 300))
                Log(L.Fmt("輸入法狀態：問了 {0} 次，共 {1} 秒（最久一次 {2} 毫秒）；另外 {3} 個字沿用剛問到的結果",
                    "IME state: queried {0} times, {1} s in total (longest {2} ms); {3} keystrokes reused a recent result",
                    imeQueries, (imeQueryMs / 1000).ToString("0.00", CultureInfo.InvariantCulture), (int)Math.Round(imeQueryMax), imeReused));
            if (sendFailures > 0)
                Log(L.Fmt("共有 {0} 個模擬的按鍵 / 滑鼠被 Windows 擋掉，沒有送出", "Blocked by Windows and not sent: {0} simulated key / mouse inputs", sendFailures));
            if (userPauses > 0)
                Log(L.Fmt("使用者暫停了 {0} 次，共 {1}", "Paused by the user {0} times, {1} in total",
                    userPauses, PlayNotice.Duration(TimeSpan.FromMilliseconds(userPausedMs))));
            if (lockPauses > 0)
                Log(L.Fmt("螢幕鎖定暫停了 {0} 次，共 {1}", "Screen-lock pauses: {0}, {1} in total",
                    lockPauses, PlayNotice.Duration(TimeSpan.FromMilliseconds(lockPausedMs))));
            result.Counters = CounterSummary();
            foreach (string n in counterOrder) result.CounterValues.Add(new KeyValuePair<string, long>(n, counters[n]));
            if (job.StartCounters != null && result.Counters != "") result.Counters += CounterDelta();
            LogEnd(job, result, total);
            return result;
        }

        // ---------------- 計數 ----------------

        readonly Dictionary<string, long> counters = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> counterOrder = new List<string>();     // 第一次出現的順序（顯示用）
        readonly Dictionary<string, long> startCounters = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);   // 跨次累積：開始時的數字

        // 這次播放增加多少，例如「（這次：中獎 +2、沒中 +40）」
        string CounterDelta()
        {
            List<string> parts = new List<string>();
            foreach (string n in counterOrder)
            {
                long s0;
                startCounters.TryGetValue(n, out s0);
                long d = counters[n] - s0;
                parts.Add(n + " " + (d >= 0 ? "+" : "") + d.ToString(CultureInfo.InvariantCulture));
            }
            return L.T("（這次：", " (this run: ") + string.Join(L.T("、", ", "), parts.ToArray()) + L.T("）", ")");
        }

        void CounterRef(string name)
        {
            name = (name ?? "").Trim();
            if (name == "" || counters.ContainsKey(name)) return;
            counters[name] = 0;
            counterOrder.Add(name);
        }

        void DoCounter(MacroEvent e, string roundText)
        {
            if (e.Vk == CounterOp.Log)
            {
                Log(At() + "  " + L.T("計數：", "Counters: ") + (counterOrder.Count > 0 ? CounterSummary() : L.T("（沒有計數）", "(none)")));
                return;
            }
            string name = (e.Text ?? "").Trim();
            if (name == "") return;
            CounterRef(name);
            long v = counters[name];
            if (e.Vk == CounterOp.Sub) v -= e.Param;
            else if (e.Vk == CounterOp.Set) v = e.Param;
            else v += e.Param;
            counters[name] = v;
            Trace(ActionText(e) + "  → " + name + " = " + v);
            host.Status(L.Fmt("播放中… {0}  {1}", "Playing… {0}  {1}", roundText, CounterSummary()));
        }

        // ---------------- 送出失敗 ----------------

        int sendFailures;          // 這一次播放被 Windows 擋掉的輸入
        bool sendWarned;           // 只提醒一次

        void CheckSendFailures()
        {
            int f = host.TakeSendFailures();
            if (f <= 0) return;
            sendFailures += f;
            if (sendWarned) return;
            sendWarned = true;
            string m = L.T("模擬的按鍵 / 滑鼠被 Windows 擋掉了（可能是目標程式以系統管理員身分執行，或正顯示 UAC / 安全畫面）。",
                "Windows blocked the simulated key / mouse input (the target may be running as administrator, or a UAC / secure screen is showing).");
            Log(At() + "  " + m);
            host.WarnImportant(m);      // 輸入送不出去，巨集等於沒效果：安靜模式也要通知
        }

        // ---------------- 讀取資料 ----------------

        // 讀過的資料檔：用「路徑 + 第一行是不是欄位名稱」當作索引；檔案在播放中被改過就重新讀
        readonly Dictionary<string, DataFile> dataFiles = new Dictionary<string, DataFile>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> dataStamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> dataFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // 目前這一筆的欄位
        readonly HashSet<string> dataCounters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 記資料位置的計數（不算比例）
        bool stopAfterRound;               // 資料讀完了：這一輪做完就結束

        // 讀下一筆：1 = 讀到了；0 = 讀完了（ReadEnd.Restart 從頭再讀時，沒有資料才會是 0）；-1 = 錯誤
        int ReadData(MacroEvent e, out string fail)
        {
            fail = "";
            string file, cname;
            MacroEvent.SplitCommand(e.Text, out file, out cname);
            if (cname == "") cname = L.T("第幾筆", "row");
            string path = DataFile.Resolve(file);
            bool header = (e.Flags & EventFlag.HeaderRow) != 0;
            string key = path + (header ? "|1" : "|0");
            DateTime stamp = DateTime.MinValue;
            try { if (File.Exists(path)) stamp = File.GetLastWriteTimeUtc(path); }
            catch { }
            DataFile d;
            DateTime old;
            bool have = dataFiles.TryGetValue(key, out d);
            bool changed = have && stamp != DateTime.MinValue && dataStamps.TryGetValue(key, out old) && old != stamp;
            if (!have || changed)
            {
                DataFile nd;
                try { nd = DataFile.Load(path, header); }
                catch (Exception ex)
                {
                    // 已經讀過、只是改檔中途讀不到（例如正在存檔）：先繼續用舊的內容
                    if (have)
                    {
                        Trace(L.T("資料檔改過了，但現在讀不到，先用原本的內容：", "The data file changed but cannot be read now; using the previous content: ") + ex.Message);
                        nd = null;
                    }
                    else
                    {
                        fail = L.T("無法讀取資料檔：", "Could not read the data file: ") + ex.Message;
                        return -1;
                    }
                }
                if (nd != null)
                {
                    d = nd;
                    dataFiles[key] = d;
                    dataStamps[key] = stamp;
                    Log(At() + "  " + (changed
                        ? L.Fmt("資料檔 {0} 改過了，重新讀取：{1} 筆，欄位 {2}", "Data file {0} changed, reloaded: {1} rows, fields {2}",
                            Path.GetFileName(path), d.Rows.Count, d.NamesText())
                        : L.Fmt("資料檔 {0}：{1} 筆，欄位 {2}", "Data file {0}: {1} rows, fields {2}",
                            Path.GetFileName(path), d.Rows.Count, d.NamesText())));
                }
            }
            CounterRef(cname);
            dataCounters.Add(cname);
            long idx = counters[cname];
            if (idx < 0) idx = 0;
            if (idx >= d.Rows.Count)
            {
                if (e.Vk == ReadEnd.Restart && d.Rows.Count > 0) idx = 0;
                else
                {
                    Log(At() + "  " + L.Fmt("資料讀完了（共 {0} 筆）", "All data has been read ({0} rows)", d.Rows.Count));
                    return 0;
                }
            }
            Dictionary<string, string> f = d.Fields((int)idx);
            dataFields.Clear();
            foreach (KeyValuePair<string, string> kv in f) dataFields[kv.Key] = kv.Value;
            counters[cname] = idx + 1;
            List<string> show = new List<string>();
            foreach (KeyValuePair<string, string> kv in f)
            {
                int dummy;
                if (int.TryParse(kv.Key, out dummy) && d.Names.Length > 0) continue;   // 有欄位名稱時不重複列出 1、2、3
                show.Add(kv.Key + "=" + (kv.Value.Length > 20 ? kv.Value.Substring(0, 20) + "…" : kv.Value));
            }
            Trace(ActionText(e) + "  → " + L.Fmt("第 {0} 筆：", "row {0}: ", idx + 1) + string.Join(", ", show.ToArray()));
            return 1;
        }

        // 例如「中獎 37、沒中 963（合計 1000：中獎 3.7%、沒中 96.3%）」；只有一個計數時不算比例
        // （記資料位置的計數不算進比例）
        public string CounterSummary()
        {
            if (counterOrder.Count == 0) return "";
            List<string> parts = new List<string>();
            List<string> ratio = new List<string>();
            long sum = 0;
            bool negative = false;
            foreach (string n in counterOrder)
            {
                parts.Add(n + " " + counters[n].ToString(CultureInfo.InvariantCulture));
                if (dataCounters.Contains(n)) continue;
                ratio.Add(n);
                sum += counters[n];
                if (counters[n] < 0) negative = true;
            }
            string s = string.Join(L.T("、", ", "), parts.ToArray());
            if (ratio.Count < 2 || sum <= 0 || negative) return s;
            List<string> pct = new List<string>();
            foreach (string n in ratio)
                pct.Add(n + " " + (100.0 * counters[n] / sum).ToString("0.0", CultureInfo.InvariantCulture) + "%");
            return s + L.Fmt("（合計 {0}：{1}）", " (total {0}: {1})", sum, string.Join(L.T("、", ", "), pct.ToArray()));
        }

        // 輸入文字裡的 {名稱} 換成目前的數字；{名稱:000} 補零。沒有這個計數就照原樣
        static readonly Regex CounterPattern = new Regex(@"\{([^{}:]+)(?::([0#]+))?\}");

        public string ExpandCounters(string text)
        {
            if ((counters.Count == 0 && dataFields.Count == 0) || text.IndexOf('{') < 0) return text;
            return CounterPattern.Replace(text, delegate(Match m)
            {
                string key = m.Groups[1].Value.Trim();
                string field;
                if (!m.Groups[2].Success && dataFields.TryGetValue(key, out field)) return field;   // 資料欄位優先
                long v;
                if (!counters.TryGetValue(key, out v)) return m.Value;
                if (m.Groups[2].Success)
                {
                    try { return v.ToString(m.Groups[2].Value, CultureInfo.InvariantCulture); }
                    catch (FormatException) { }      // 寫錯的格式（例如 {次數:Z}）：照一般數字顯示，不要中斷播放
                }
                return v.ToString(CultureInfo.InvariantCulture);
            });
        }

        // ---------------- 隨機延遲 ----------------

        public const int MaxRandomPct = 50;
        public const int MaxClickJitter = 20;

        // ---------------- 滑鼠擬人移動 ----------------

        public const int GlideMinDistance = 5;      // 離目標不到 5 像素就不用滑

        // 按下滑鼠、滾輪前要不要先滑過去：按住按鍵的拖曳、目前游標位置的點擊不處理
        static bool NeedsGlide(MacroEvent e, Dictionary<string, MacroEvent> pressed)
        {
            if (!e.IsMouse || e.Win == MacroEvent.AtCursor || MouseHeld(pressed)) return false;
            switch (e.Type)
            {
                case EventType.LeftDown:
                case EventType.RightDown:
                case EventType.MiddleDown:
                case EventType.XDown:
                case EventType.Wheel:
                case EventType.HWheel:
                    return true;
            }
            return false;
        }

        // 距離越遠滑得越久：約 0.1～0.7 秒，跟著速度倍率，每次再隨機快慢 ±15%
        public static double GlideDuration(double dist, double speed, Random rnd)
        {
            double ms = Math.Min(700, 100 + dist * 0.35);
            ms *= 0.85 + rnd.NextDouble() * 0.3;
            return ms / (speed > 0 ? speed : 1);
        }

        // 從 (x0, y0) 到 (x1, y1) 的路線：三次貝茲曲線，往左或往右彎，起步慢、中段快、最後減慢。
        // 傳回每一小段的位置（最後一點就是終點）
        public static List<Native.POINT> GlidePath(int x0, int y0, int x1, int y1, int steps, Random rnd)
        {
            List<Native.POINT> pts = new List<Native.POINT>();
            double dx = x1 - x0, dy = y1 - y0;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 0.5 || steps < 1)
            {
                Native.POINT only = new Native.POINT();
                only.X = x1;
                only.Y = y1;
                pts.Add(only);
                return pts;
            }
            double nx = -dy / dist, ny = dx / dist;                       // 垂直方向
            double side = rnd.Next(2) == 0 ? 1 : -1;
            double bend1 = dist * (0.05 + rnd.NextDouble() * 0.15) * side;  // 彎曲幅度：距離的 5%～20%
            double bend2 = bend1 * (0.3 + rnd.NextDouble() * 0.7);
            double c1x = x0 + dx * 0.3 + nx * bend1, c1y = y0 + dy * 0.3 + ny * bend1;
            double c2x = x0 + dx * 0.7 + nx * bend2, c2y = y0 + dy * 0.7 + ny * bend2;
            for (int i = 1; i <= steps; i++)
            {
                double t = (double)i / steps;
                t = t * t * (3 - 2 * t);          // 慢 → 快 → 慢
                double u = 1 - t;
                double px = u * u * u * x0 + 3 * u * u * t * c1x + 3 * u * t * t * c2x + t * t * t * x1;
                double py = u * u * u * y0 + 3 * u * u * t * c1y + 3 * u * t * t * c2y + t * t * t * y1;
                Native.POINT p = new Native.POINT();
                p.X = i == steps ? x1 : (int)Math.Round(px);
                p.Y = i == steps ? y1 : (int)Math.Round(py);
                pts.Add(p);
            }
            return pts;
        }

        // 從目前游標位置滑到 (x, y)；傳回花了幾毫秒（不用滑傳回 0）
        int Glide(int x, int y)
        {
            Native.POINT c = host.CursorPosition();
            double dx = x - c.X, dy = y - c.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < GlideMinDistance) return 0;
            double dur = GlideDuration(dist, playSpeed, rng);
            int steps = Math.Max(5, (int)(dur / 10));          // 大約每 10 毫秒移動一次
            List<Native.POINT> path = GlidePath(c.X, c.Y, x, y, steps, rng);
            const uint abs = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;
            Stopwatch gs = Stopwatch.StartNew();
            double glideP0 = pausedMs;
            for (int i = 0; i < path.Count; i++)
            {
                if (stopRequested) break;
                host.SendMouse(path[i].X, path[i].Y, abs, 0);
                // 中途暫停的時間加回去，繼續後照原本的速度滑完
                double due = dur * (i + 1) / path.Count + (pausedMs - glideP0);
                if (i < path.Count - 1 && !WaitUntil(gs, due)) break;
            }
            return (int)Math.Max(0, gs.ElapsedMilliseconds - (pausedMs - glideP0));      // 不含暫停的時間
        }

        // 在半徑 r 像素的圓裡平均取一點（四捨五入後超出半徑就重取，保證不會超過設定）
        public static void PickOffset(int r, Random rnd, out int dx, out int dy)
        {
            dx = dy = 0;
            if (r <= 0) return;
            for (int tries = 0; tries < 20; tries++)
            {
                double angle = rnd.NextDouble() * 2 * Math.PI;
                double dist = r * Math.Sqrt(rnd.NextDouble());
                dx = (int)Math.Round(dist * Math.Cos(angle));
                dy = (int)Math.Round(dist * Math.Sin(angle));
                if (dx * dx + dy * dy <= r * r) return;
            }
            dx = dy = 0;
        }

        // 有滑鼠按鍵還按著
        static bool MouseHeld(Dictionary<string, MacroEvent> pressed)
        {
            foreach (string k in pressed.Keys)
                if (!k.StartsWith("K")) return true;
            return false;
        }

        // 在 ms × (1 − pct%) 到 ms × (1 + pct%) 之間平均取一個值；0 維持 0
        double Jitter(double ms)
        {
            return Jitter(ms, randomPct, rng);
        }

        public static double Jitter(double ms, int pct, Random r)
        {
            if (pct <= 0 || ms <= 0) return ms;
            double f = 1 + (r.NextDouble() * 2 - 1) * pct / 100.0;
            return Math.Max(0, ms * f);
        }

        // ---------------- 播放紀錄 ----------------

        void Log(string text)
        {
            try { host.WriteLog(text); }
            catch { }     // 紀錄失敗不能影響播放
        }

        // 目前位置，例如「第 3 輪 #12」
        // 目前位置，例如「第 1 輪 #5」；在迴圈裡時加上第幾圈（由外到內），例如「第 1 輪 第 2 圈 第 3 圈 #5」
        // 第 pc 個動作在清單裡的編號
        string Line(int pc)
        {
            if (lines != null && pc >= 0 && pc < lines.Length) return lines[pc];
            return (pc + 1).ToString(CultureInfo.InvariantCulture);
        }

        string At()
        {
            if (curRound == 0) return L.T("開始前", "before start");
            if (curPc < 0) return L.Fmt("第 {0} 輪", "round {0}", curRound);
            string passes = "";
            if (enclosingLoop != null && curLoopIter != null && curPc < enclosingLoop.Length)
            {
                for (int s = enclosingLoop[curPc]; s >= 0; s = enclosingLoop[s])
                    passes = L.Fmt(" 第 {0} 圈", " pass {0}", curLoopIter[s] + 1) + passes;
            }
            return L.Fmt("第 {0} 輪{1} #{2}", "round {0}{1} #{2}", curRound, passes, Line(curPc));
        }

        static string ActionText(MacroEvent e)
        {
            string d = e.Detail();
            return e.DisplayName() + (d == "" ? "" : "  " + d);
        }

        string lastCounterNote = "";

        // seen = -2：找圖（顯示找圖結果）；-3：計數條件（顯示目前的數字）
        string SeenText(int seen)
        {
            if (seen == -2) return lastImageNote;
            if (seen == -3) return lastCounterNote;
            return seen < 0 ? L.T("讀不到顏色", "could not read the color") : L.T("實際 ", "actual ") + MacroEvent.ColorText(seen);
        }

        static string Paren(string text)
        {
            return L.T("（", " (") + text + L.T("）", ")");
        }

        // 顏色條件成不成立：seen = 讀到的顏色（-1 = 讀不到，當作「不是那個顏色」）；Flags bit0 = 「不是」
        static bool CondHolds(MacroEvent e, int seen)
        {
            bool same = seen >= 0 && MacroEvent.ColorsClose(seen, e.Data, e.Scan);
            return (e.Flags & EventFlag.Negate) != 0 ? !same : same;
        }

        // 執行了一個動作：詳細紀錄直接寫，一般紀錄先存著，出錯時才列出來
        void Trace(string text)
        {
            string line = At() + "  " + text;
            if (verbose)
            {
                Log(line);
                return;
            }
            trail[trailNext] = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line;
            trailNext = (trailNext + 1) % TrailSize;
            if (trailCount < TrailSize) trailCount++;
        }

        void DumpTrail()
        {
            if (verbose || trailCount == 0) return;
            StringBuilder sb = new StringBuilder();
            sb.Append(L.Fmt("出錯前最後 {0} 個動作（不含滑鼠移動）：", "Last {0} actions before the error (mouse moves not included):", trailCount));
            int first = (trailNext - trailCount + TrailSize) % TrailSize;
            for (int i = 0; i < trailCount; i++)
                sb.Append("\n    ").Append(trail[(first + i) % TrailSize]);
            Log(sb.ToString());
        }

        void LogStart(PlayJob job)
        {
            Log("========== " + job.Label + L.T(" 開始播放 ", " started ") + "==========");
            Log(L.Fmt("按鍵精靈 v{0}{1}　{2} 個動作　重複 {3}　速度 {4} 倍　每輪間隔 {5} 毫秒　{6}",
                                  "Macro Recorder v{0}{1}   {2} actions   repeat {3}   speed {4}x   gap {5} ms   {6}",
                Program.Version,
                job.Elevated ? L.T("（系統管理員）", " (administrator)") : "",
                job.Macro.Length,
                job.Loops == 0 ? L.T("無限", "forever") : job.Loops.ToString(CultureInfo.InvariantCulture),
                job.Speed.ToString("0.##", CultureInfo.InvariantCulture),
                job.Gap,
                (job.VerboseLog ? L.T("詳細紀錄", "detailed log") : L.T("一般紀錄", "normal log"))
                + (job.ImeAutoEnglish ? L.T("　輸入法自動切英數", "   IME auto-switch") : "")
                + (job.RandomPct > 0 ? L.Fmt("　延遲隨機 ±{0}%", "   random delay ±{0}%", job.RandomPct) : "")
                + (job.ClickJitter > 0 ? L.Fmt("　點擊偏移 ±{0} 像素", "   click offset ±{0} px", job.ClickJitter) : "")
                + (job.HumanMove ? L.T("　滑鼠擬人移動", "   human-like mouse moves") : "")
                + (job.MoveAway ? L.T("　找圖前移開滑鼠", "   move the mouse away before finding images") : "")
                + (job.BindForeground ? L.T("　播放時綁定前景視窗", "   bind to the foreground window") : "")));
            if (job.Source != "") Log(L.T("檔案：", "File: ") + job.Source);
            if (job.RangeNote != "") Log(L.T("播放範圍：", "Range: ") + job.RangeNote);
            KeyboardInfo kb = null;
            try { kb = host.Keyboard(true); } catch { }
            if (kb != null)
            {
                lastKeyboard = kb.Key();
                Log(L.T("鍵盤狀態：", "Keyboard: ") + kb.Describe());
            }
            else lastKeyboard = "";
        }

        void LogEnd(PlayJob job, PlayResult result, Stopwatch total)
        {
            string secs = total.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
            if (result.Counters != "") Log(L.T("計數結果：", "Counter results: ") + result.Counters);
            if (result.Error != "")
            {
                DumpTrail();
                Log(At() + "  " + L.T("錯誤：", "Error: ") + result.Error);
                Log(L.Fmt("========== 中斷：完成 {0} 輪，共 {1} 秒 ==========", "========== Aborted: {0} rounds done, {1} s ==========", result.Rounds, secs));
            }
            else if (result.Cancelled)
            {
                Log(L.Fmt("使用者停止（{0}）", "Stopped by user ({0})", At()));
                Log(L.Fmt("========== 已停止：完成 {0} 輪，共 {1} 秒 ==========", "========== Stopped: {0} rounds done, {1} s ==========", result.Rounds, secs));
            }
            else
                Log(L.Fmt("========== 完成：{0} 輪，共 {1} 秒 ==========", "========== Finished: {0} rounds, {1} s ==========", result.Rounds, secs));
        }

        // 送出按鍵前看一下鍵盤狀態：一般紀錄只在狀態改變時記；
        // 輸入法在中文模式時，按字母鍵會被轉成注音，提醒一次。傳回詳細紀錄要附加的內容
        string CheckKeyboard(MacroEvent e, Dictionary<string, MacroEvent> pressed)
        {
            bool typing = e.Type == EventType.KeyDown && IsTypingKey(e.Vk) && !ShortcutHeld(pressed);
            KeyboardInfo kb = ReadKeyboard(typing);
            if (kb == null) return "";
            string key = kb.Key();
            bool changed = key != lastKeyboard;
            lastKeyboard = key;
            bool needSwitch = kb.ImeComposing && typing;
            // 這個視窗已經切過，輸入法又跳回中文（微軟拼音每打一個字就會這樣）：一般紀錄不再逐次寫，播完寫總結
            bool repeat = needSwitch && imeAuto && kb.Window != IntPtr.Zero && imeSaved.ContainsKey(kb.Window);
            if (changed && !verbose && !repeat)
                Log(At() + "  " + L.T("鍵盤狀態改變：", "Keyboard changed: ") + kb.Describe());

            if (needSwitch)
            {
                if (repeat) imeUnstable.Add(kb.Window);       // 切過又跳回中文：這個視窗之後每個字都要問
                KeyboardInfo after = imeAuto ? SwitchToAlphanumeric(kb, repeat && !verbose) : null;
                imeCache = null;                               // 切換過：重新開始累積
                if (after != null)
                {
                    kb = after;
                    lastKeyboard = kb.Key();
                }
                else if (!imeWarned)
                {
                    imeWarned = true;
                    string proc = kb.Process == "" ? "?" : kb.Process;
                    if (imeAuto)
                        Warn(L.Fmt(
                            "{0}：「{2}」的輸入法在中文模式，自動切成英數沒有成功，按 {1} 可能被轉成注音或中文字。請在播放前手動切成英數模式；要打一段文字，可以改用「插入鍵盤… → 輸入文字」（不經過輸入法）。",
                            "{0}: the IME in \"{2}\" is in native (e.g. Chinese) mode and could not be switched to alphanumeric automatically, so {1} may be turned into phonetic input. Switch the IME to alphanumeric mode before playing, or use \"Insert key… → Type text\" for text (it bypasses the IME).",
                            At(), (Keys)e.Vk, proc), true);
                    else
                        Warn(L.Fmt(
                            "{0}：按下 {1} 時，「{2}」的輸入法在中文模式，按鍵可能被轉成注音或中文字，而不是英文字母。可以勾選「播放時輸入法切成英數」，或在播放前手動切成英數模式；要打一段文字，可以改用「插入鍵盤… → 輸入文字」（不經過輸入法）。",
                            "{0}: when {1} was pressed, the IME in \"{2}\" was in native (e.g. Chinese) mode, so keys may be turned into phonetic input instead of letters. Turn on \"Switch IME to alphanumeric while playing\", switch it yourself before playing, or use \"Insert key… → Type text\" for text (it bypasses the IME).",
                            At(), (Keys)e.Vk, proc), true);
                }
            }
            return verbose ? "  | " + kb.Describe() : "";
        }

        // ---------------- 讀鍵盤狀態（少問輸入法） ----------------
        // 問輸入法狀態要送兩個訊息給對方程式，對方正在處理剛送出的按鍵時要等它（每個最多 100 毫秒）。
        // 連續打字時，同一個視窗、同一個焦點控制項、同一個輸入語言，中間也沒有按會切換輸入法的鍵
        // （Shift、Ctrl、Alt、CapsLock、輸入法鍵、Ctrl+空白）或點滑鼠，輸入法狀態不會自己改變，
        // 所以連續 3 次讀到一樣的英數 / 關閉狀態後，1 秒內的字沿用結果，不再問。
        // 不沿用的情況：簡體中文（微軟拼音會自己跳回中文）、切過又跳回中文的視窗、中文模式（每次都要切）

        public const int ImeStableReads = 3;
        public const int ImeCacheMs = 1000;
        KeyboardInfo imeCache;             // 最後一次問到的輸入法狀態（含視窗、焦點、輸入語言）
        int imeStable;                     // 同樣的情況連續讀到幾次一樣的狀態
        long imeCacheAt;                   // 什麼時候問的（imeClock 毫秒）
        int imeEpoch, imeCacheEpoch;       // 送出會切換輸入法的鍵、點滑鼠時加一
        readonly HashSet<IntPtr> imeUnstable = new HashSet<IntPtr>();
        readonly Stopwatch imeClock = new Stopwatch();
        int imeQueries, imeReused;         // 統計：問了幾次、沿用幾次
        double imeQueryMs, imeQueryMax;

        void ResetImeCache()
        {
            imeCache = null;
            imeStable = 0;
            imeEpoch = imeCacheEpoch = 0;
            imeUnstable.Clear();
            imeQueries = imeReused = 0;
            imeQueryMs = imeQueryMax = 0;
            imeClock.Reset();
            imeClock.Start();
        }

        // typing = 要送出的是會被輸入法轉換的字（需要正確的輸入法狀態）
        KeyboardInfo ReadKeyboard(bool typing)
        {
            KeyboardInfo light = null;
            try { light = host.Keyboard(false); } catch { }
            if (light == null) return null;
            // 不是中日韓文的鍵盤：沒有輸入法，不用問
            if (light.Layout != 0 && !KeyboardInfo.IsCjkLayout(light.Layout)) return light;

            bool same = imeCache != null && light.Window != IntPtr.Zero && light.Window == imeCache.Window
                && light.Focus == imeCache.Focus && light.Layout == imeCache.Layout && imeEpoch == imeCacheEpoch;
            long now = imeClock.ElapsedMilliseconds;
            bool reuse = same && (!typing
                || (imeStable >= ImeStableReads && !imeCache.ImeComposing && now - imeCacheAt < ImeCacheMs
                    && (light.Layout & 0xFFFF) != 0x0804 && !imeUnstable.Contains(light.Window)));
            if (reuse)
            {
                // 不是打字的鍵（Enter、方向鍵、快捷鍵…）只用來記紀錄，沿用最後一次的就好
                light.CopyImeFrom(imeCache);
                if (typing) imeReused++;
                return light;
            }

            double t0 = imeClock.Elapsed.TotalMilliseconds;
            KeyboardInfo full = null;
            try { full = host.Keyboard(true); } catch { }
            double spent = imeClock.Elapsed.TotalMilliseconds - t0;
            imeQueries++;
            imeQueryMs += spent;
            if (spent > imeQueryMax) imeQueryMax = spent;
            if (full == null) return light;

            bool sameState = same && full.Ime == imeCache.Ime && full.Open == imeCache.Open && full.Conversion == imeCache.Conversion;
            imeStable = !full.ImeRead ? 0 : sameState ? imeStable + 1 : 1;     // 讀不到輸入法時不要沿用
            imeCache = full.Clone();
            imeCacheAt = now;
            imeCacheEpoch = imeEpoch;
            return full;
        }

        // 送出的動作會不會改變輸入法狀態（之後要重新問）
        void NoteImeEffect(MacroEvent e, Dictionary<string, MacroEvent> pressed)
        {
            EventType t = e.Type;
            if (t == EventType.KeyDown || t == EventType.KeyUp)
            {
                int vk = e.Vk;
                bool toggles = (vk >= 0x10 && vk <= 0x12) || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x14
                    || (vk >= 0x15 && vk <= 0x1F) || vk == 0xE5 || vk == 0x5B || vk == 0x5C
                    || (vk == 0x20 && ShortcutHeld(pressed));
                if (toggles) imeEpoch++;
            }
            else if (t == EventType.LeftDown || t == EventType.RightDown || t == EventType.MiddleDown || t == EventType.XDown)
                imeEpoch++;
        }

        // 把前景視窗的輸入法切成英數，依序試三種方法，前一種沒效才試下一種：
        //   1. 只換成英數模式（輸入法保持開啟）
        //   2. 關掉輸入法
        //   3. 輸入語言暫時切到已安裝的英文鍵盤
        // 成功傳回切換後的狀態，失敗傳回 null。每一步的結果都寫進紀錄，方便查不同輸入法的反應
        // quiet = true：重複切換，成功時不寫紀錄（只算次數）；失敗照樣寫
        KeyboardInfo SwitchToAlphanumeric(KeyboardInfo kb, bool quiet)
        {
            if (kb.Window == IntPtr.Zero) return null;
            IntPtr h = kb.Window;
            KeyboardInfo after = null;
            long layoutUsed = 0;
            List<string> steps = new List<string>();
            try
            {
                bool sent = host.SetIme(h, -1, kb.Conversion & ~KeyboardInfo.CmodeNativeBits);
                after = ReadImeAgain(h);
                steps.Add(StepText(L.T("1 換模式", "1 mode"), sent, after));
                if (Composing(after))
                {
                    sent = host.SetIme(h, 0, -1);
                    after = ReadImeAgain(h);
                    steps.Add(StepText(L.T("2 關閉", "2 close"), sent, after));
                }
                if (Composing(after))
                {
                    long en = host.EnglishLayout();
                    if (en == 0)
                        steps.Add(L.T("3 沒有安裝英文鍵盤，無法切換輸入語言", "3 no English keyboard installed"));
                    else
                    {
                        host.SetIme(h, kb.Open ? 1 : 0, kb.Conversion);     // 先把前兩步的改動還原
                        sent = host.SetLayout(h, en);
                        after = WaitForLayout(h, en);
                        steps.Add(StepText(L.T("3 切換輸入語言", "3 language"), sent, after));
                        if (!Composing(after)) layoutUsed = en;
                    }
                }
            }
            catch { after = null; }
            bool failed = Composing(after);
            if (!quiet || failed)
                Log(At() + "  " + L.T("切換輸入法：", "IME switch: ") + string.Join("  →  ", steps.ToArray()));
            if (failed) return null;

            if (!imeSaved.ContainsKey(h)) imeSaved[h] = kb.Clone();     // 只記第一次的原始狀態
            after.Process = kb.Process;
            after.Title = kb.Title;
            after.CapsLock = kb.CapsLock;
            if (quiet)
            {
                int n;
                imeRepeats.TryGetValue(h, out n);
                imeRepeats[h] = n + 1;
                return after;
            }
            Log(At() + "  " + L.Fmt("已把「{0}」的輸入法從中文切成{1}（播放結束後切回來）",
                "Switched the IME in \"{0}\" from native mode to {1} (it will be switched back after playback)",
                kb.Process == "" ? "?" : kb.Process,
                layoutUsed != 0 ? after.Language : after.ImeText()));
            return after;
        }

        static bool Composing(KeyboardInfo k)
        {
            return k == null || k.ImeComposing;
        }

        // 例如「1 換模式：zh-CN 英數 [open 1, mode 0x0400]」
        static string StepText(string step, bool sent, KeyboardInfo k)
        {
            string r = k == null ? L.T("讀不到", "unreadable")
                : (k.Language != "" ? k.Language + " " : "") + k.ImeText() + k.RawText();
            return step + L.T("：", ": ") + (sent ? "" : L.T("（送出失敗）", "(send failed) ")) + r;
        }

        // 輸入法有時要一點時間才反應：讀不到變化就稍等再讀一次
        KeyboardInfo ReadImeAgain(IntPtr h)
        {
            KeyboardInfo k = host.ImeStateOf(h);
            if (k != null && k.ImeComposing)
            {
                Thread.Sleep(30);
                k = host.ImeStateOf(h);
            }
            return k;
        }

        // 切換輸入語言是非同步的：最多等 0.5 秒
        KeyboardInfo WaitForLayout(IntPtr h, long layout)
        {
            KeyboardInfo k = null;
            for (int i = 0; i < 10; i++)
            {
                k = host.ImeStateOf(h);
                if (k == null || k.Layout == layout) return k;
                Thread.Sleep(50);
            }
            return k;
        }

        // 播放結束（正常、停止、出錯都一樣）：把切成英數的視窗切回原本的狀態
        void RestoreIme()
        {
            foreach (KeyValuePair<IntPtr, KeyboardInfo> kv in imeSaved)
            {
                string proc = kv.Value.Process == "" ? "?" : kv.Value.Process;
                int repeats;
                if (imeRepeats.TryGetValue(kv.Key, out repeats) && repeats > 0)
                    Log(L.Fmt("播放中「{0}」的輸入法又跳回中文 {1} 次，每次都已重新切成英數",
                        "During playback the IME in \"{0}\" went back to native mode {1} times; each time it was switched to alphanumeric again",
                        proc, repeats));
                try
                {
                    KeyboardInfo now = host.ImeStateOf(kv.Key);
                    if (now == null)
                    {
                        Log(L.Fmt("「{0}」的視窗已經關閉，輸入法不用切回", "The window of \"{0}\" is closed; nothing to switch back", proc));
                        continue;
                    }
                    if (now.Layout != kv.Value.Layout)
                    {
                        // 輸入語言被換掉了（第 3 種方法，或切換模式時輸入法自己換的）：先切回原本的輸入語言
                        host.SetLayout(kv.Key, kv.Value.Layout);
                        now = WaitForLayout(kv.Key, kv.Value.Layout);
                        if (now == null) continue;
                        // 輸入法重新啟動時會套用自己的預設模式（微軟拼音預設是英文），等它穩定再設回去
                        Thread.Sleep(300);
                        now = host.ImeStateOf(kv.Key);
                        if (now == null) continue;
                    }
                    else if (now.ImeComposing)
                    {
                        // 使用者自己切回中文了
                        Log(L.Fmt("「{0}」的輸入法已經是中文模式，不用切回", "The IME in \"{0}\" is already in native mode; nothing to switch back", proc));
                        continue;
                    }
                    // 設回原本的模式；沒生效就再試，最多 5 次
                    for (int i = 0; i < 5 && now != null && !now.ImeComposing; i++)
                    {
                        host.SetIme(kv.Key, kv.Value.Open ? 1 : 0, kv.Value.Conversion);
                        Thread.Sleep(i == 0 ? 30 : 100);
                        now = host.ImeStateOf(kv.Key);
                    }
                    if (now != null && now.ImeComposing)
                        Log(L.Fmt("已把「{0}」的輸入法切回中文", "Switched the IME in \"{0}\" back to native mode", proc)
                            + "  " + now.Language + now.RawText());
                    else
                        Warn(L.Fmt("「{0}」的輸入法沒有切回中文，請手動切換。", "Could not switch the IME in \"{0}\" back to native mode. Please switch it yourself.", proc));
                }
                catch { }
            }
            imeSaved.Clear();
            imeRepeats.Clear();
        }

        // 會被輸入法轉換的鍵：數字、字母、空白、標點
        static bool IsTypingKey(int vk)
        {
            return (vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A) || vk == 0x20
                || (vk >= 0xBA && vk <= 0xC0) || (vk >= 0xDB && vk <= 0xDF);
        }

        // Ctrl / Alt / Win 還按著：是快捷鍵（例如 Ctrl+C），輸入法不會攔
        static bool ShortcutHeld(Dictionary<string, MacroEvent> pressed)
        {
            foreach (int vk in new int[] { 0x11, 0xA2, 0xA3, 0x12, 0xA4, 0xA5, 0x5B, 0x5C })
                if (pressed.ContainsKey("K" + vk)) return true;
            return false;
        }

        // atInText = true：提醒內容已經寫了第幾輪第幾個動作，紀錄裡不再重複
        // important = true：安靜模式也要通知的提醒（目標程式是系統管理員身分，整個巨集可能沒效果）
        void Warn(string text, bool atInText = false, bool important = false)
        {
            if (important) host.WarnImportant(text); else host.Warn(text);
            Log((atInText ? "" : At() + "  ") + L.T("提醒：", "Warning: ") + text);
        }

        // 每個程式只提醒一次
        void CheckElevated(int x, int y, int mode)
        {
            Native.POINT p = new Native.POINT();
            p.X = x;
            p.Y = y;
            string target = host.ElevatedTargetAt(p, mode);
            if (target == "" || !warnedTargets.Add(target)) return;
            Warn(L.Fmt(
                "「{0}」可能是以系統管理員身分執行的，Windows 會擋掉送給它的按鍵和滑鼠，播放可能沒有效果。請在按鍵精靈上按右鍵，選「以系統管理員身分執行」。",
                "\"{0}\" may be running as administrator. Windows blocks keys and clicks sent to it, so playback may have no effect. Right-click Macro Recorder and choose \"Run as administrator\".",
                target), false, true);
        }

        // 讀條件位置現在的顏色，傳回條件是否成立；ok = false 表示找不到視窗等錯誤
        bool CheckColor(MacroEvent e, PlayJob job, out bool ok, out string fail, out int seen)
        {
            if (e.IsCounterCheck)
            {
                // 計數條件：沒有這個計數就當作 0
                seen = -3;
                ok = true;
                fail = "";
                string cn; int cop; long target;
                if (!MacroEvent.ParseCounterCond(e.Text, out cn, out cop, out target))
                {
                    ok = false;
                    fail = L.T("計數條件損壞，請重新設定。", "The counter condition is damaged. Set it again.");
                    lastCond = false;
                    return false;
                }
                long v;
                counters.TryGetValue(cn.Trim(), out v);
                lastCond = MacroEvent.Compare(v, cop, target);
                lastCounterNote = cn.Trim() + " = " + v.ToString(CultureInfo.InvariantCulture);
                return lastCond;
            }
            if (e.IsImage)
            {
                seen = -2;
                int fx, fy;
                bool found = FindImage(e, job, out ok, out fail, out fx, out fy);
                lastCond = ok && ((e.Flags & EventFlag.Negate) != 0 ? !found : found);
                return lastCond;
            }
            Native.POINT p;
            fail = "";
            seen = -1;
            if (e.Win >= 0)
            {
                ok = ResolvePoint(e, job, out p, out fail);
                if (!ok) return false;
            }
            else
            {
                p = new Native.POINT();
                p.X = e.X;
                p.Y = e.Y;
                ok = true;
            }
            seen = host.ScreenColor(p.X, p.Y);
            lastCond = CondHolds(e, seen);
            return lastCond;
        }

        // ---------------- 找圖 ----------------

        // 動作的某一張圖（同一個動作可能有好幾個縮放的圖）：解開一次就留著
        ImageTemplate TemplateOf(MacroEvent e, ImageSpec spec, ImageVariant v)
        {
            int key = v.IsPrimary ? 0 : v.Dpi;
            KeyValuePair<int, ImageTemplate> c;
            if (tplCache.TryGetValue(e, out c) && c.Key == key) return c.Value;
            ImageTemplate t = ImageTemplate.FromBase64(v.Base64);
            tplCache[e] = new KeyValuePair<int, ImageTemplate>(key, t);
            return t;
        }

        // 縮放過的圖片：同一個動作、同一個 DPI 只縮放一次（等待圖片時每 0.1 秒找一次）
        readonly Dictionary<MacroEvent, KeyValuePair<int, ImageTemplate>> scaledCache = new Dictionary<MacroEvent, KeyValuePair<int, ImageTemplate>>();
        double lastScale = 1;              // 最後一次找圖：範圍用的縮放比例（點擊偏移跟著換算）

        ImageTemplate ScaledTemplateOf(MacroEvent e, ImageTemplate t, int key, double f)
        {
            KeyValuePair<int, ImageTemplate> c;
            if (scaledCache.TryGetValue(e, out c) && c.Key == key) return c.Value;
            ImageTemplate s = ImageScale.Resize(t, f);
            scaledCache[e] = new KeyValuePair<int, ImageTemplate>(key, s);
            return s;
        }

        // 在動作設定的範圍裡找圖一次。找到時 (fx, fy) 是圖片中心的螢幕座標；ok = false 表示找不到視窗、圖片損壞等錯誤
        bool FindImage(MacroEvent e, PlayJob job, out bool ok, out string fail, out int fx, out int fy)
        {
            fx = fy = -1;
            fail = "";
            ok = true;
            lastHay = null;      // 這次沒截到圖時，不要拿上一個找圖動作的畫面來報「最接近的位置」
            lastTpl = null;
            ImageSpec spec = ImageSpec.Parse(e.Text);
            if (spec == null)
            {
                ok = false;
                fail = L.T("圖片資料損壞，請重新截取圖片。", "The image data is damaged. Capture the image again.");
                return false;
            }

            int rx, ry, rw, rh;
            Point origin = Point.Empty;          // 指定範圍：以視窗為基準時是工作區左上角，螢幕座標時是 (0, 0)
            Rectangle rel = Rectangle.Empty;     // 指定範圍（截圖時的單位）；空的 = 整個視窗 / 整個螢幕
            if (e.Win >= 0)
            {
                Native.POINT p;
                ok = ResolvePoint(e, job, out p, out fail);
                if (!ok) return false;
                if (spec.RegionW > 0 && spec.RegionH > 0)
                {
                    rx = p.X; ry = p.Y; rw = spec.RegionW; rh = spec.RegionH;
                    origin = new Point(p.X - e.RelX, p.Y - e.RelY);
                    rel = new Rectangle(e.RelX, e.RelY, spec.RegionW, spec.RegionH);
                }
                else
                {
                    // 整個視窗：ResolvePoint 算出的是工作區左上角 + (RelX, RelY)
                    int cw, ch;
                    if (!host.ClientSize(resolvedWindow, out cw, out ch))
                    {
                        ok = false;
                        fail = L.T("無法取得視窗的大小", "Could not get the size of the window");
                        return false;
                    }
                    rx = p.X - e.RelX; ry = p.Y - e.RelY; rw = cw; rh = ch;
                }
            }
            else if (spec.RegionW > 0 && spec.RegionH > 0)
            {
                rx = e.X; ry = e.Y; rw = spec.RegionW; rh = spec.RegionH;
                rel = new Rectangle(e.X, e.Y, spec.RegionW, spec.RegionH);
            }
            else if (!host.VirtualScreen(out rx, out ry, out rw, out rh))
            {
                lastImageNote = L.T("無法取得螢幕範圍", "could not get the screen size");
                return false;
            }

            // 用哪一張圖：有在現在的縮放下截的就用那張；沒有就用縮放最接近的，縮放成現在的大小再找。
            // 指定範圍和點擊偏移是主要的圖截圖時的單位，照「現在 ÷ 主要的圖」的比例換算（以視窗為基準時連位置一起換算）。
            // 紀錄裡每個動作說明一次；不跳右下角通知（找得到就沒事，找不到時錯誤訊息會說明）
            lastScaleHint = "";
            lastScale = 1;
            int nowDpi = 0;
            if (spec.Dpi > 0 || spec.Extra.Count > 0)
            {
                // 視窗為基準時看「視窗」在哪個螢幕：還沒換算的位置可能落到隔壁縮放不同的螢幕
                int dx = rx + rw / 2, dy = ry + rh / 2;
                if (e.Win >= 0)
                {
                    int cw, ch;
                    if (host.ClientSize(resolvedWindow, out cw, out ch) && cw > 0 && ch > 0)
                    {
                        dx = origin.X + cw / 2;
                        dy = origin.Y + ch / 2;
                        if (rel.IsEmpty) { dx = rx + cw / 2; dy = ry + ch / 2; }
                    }
                }
                try { nowDpi = host.DpiAt(dx, dy); } catch { }
            }
            ImageVariant v = spec.Pick(nowDpi);
            ImageTemplate tpl = TemplateOf(e, spec, v);
            if (tpl == null)
            {
                ok = false;
                fail = L.T("圖片資料損壞，請重新截取圖片。", "The image data is damaged. Capture the image again.");
                return false;
            }
            double fr = ImageScale.Factor(spec.Dpi, nowDpi);     // 範圍、點擊偏移
            double ft = ImageScale.Factor(v.Dpi, nowDpi);        // 圖片
            if (fr != 1)
            {
                lastScale = fr;
                if (!rel.IsEmpty)
                {
                    Rectangle sr = ImageScale.Region(origin, rel, fr, e.Win >= 0);
                    rx = sr.X; ry = sr.Y; rw = sr.Width; rh = sr.Height;
                }
            }
            if (ft != 1)
            {
                lastScaleHint = ImageSpec.ScaleHint(v, nowDpi);
                tpl = ScaledTemplateOf(e, tpl, (v.IsPrimary ? 0 : v.Dpi) * 10000 + nowDpi, ft);
                if (scaleWarned.Add(e))
                    Log(At() + "  " + L.T("找圖：", "Image: ") + lastScaleHint);
            }
            else if (!v.IsPrimary && scaleWarned.Add(e))
                Trace(L.Fmt("找圖：用縮放 {0}% 時截的圖片", "Image: using the image captured at {0}% scaling", ImageSpec.ScalePct(v.Dpi)));

            // 只找螢幕看得到的部分
            int vx, vy, vw, vh;
            if (host.VirtualScreen(out vx, out vy, out vw, out vh))
            {
                int x2 = Math.Min(rx + rw, vx + vw), y2 = Math.Min(ry + rh, vy + vh);
                rx = Math.Max(rx, vx);
                ry = Math.Max(ry, vy);
                rw = x2 - rx;
                rh = y2 - ry;
            }
            if (rw < tpl.W || rh < tpl.H)
            {
                lastImageNote = L.T("範圍比圖片小（可能在螢幕外）", "the area is smaller than the image (it may be off screen)")
                    + (lastScaleHint != "" ? L.T("；", "; ") + lastScaleHint : "");
                return false;
            }

            MoveCursorAway(e, rx, ry, rw, rh);
            if (stopRequested) return false;
            int[] px = host.CaptureScreen(rx, ry, rw, rh);
            if (px == null)
            {
                lastImageNote = L.T("無法擷取畫面", "could not capture the screen");
                return false;
            }
            int ix, iy;
            Stopwatch fsw = Stopwatch.StartNew();
            // 全螢幕、大圖時一次掃描可能要好幾秒：中途按停止要馬上停
            // 文字模式：畫面和圖都轉成黑白再比
            int ftol = e.Scan;
            bool fbg = spec.IgnoreBackground;
            ImageSearch.ForText(spec.TextThreshold, ref px, rw * rh, ref tpl, ref ftol, ref fbg, ref textBuf);
            bool found = ImageSearch.Find(px, rw, rh, tpl, ftol, spec.Similarity, fbg, () => stopRequested, out ix, out iy);
            lastHay = px; lastRX = rx; lastRY = ry; lastRW = rw; lastRH = rh;
            lastTpl = tpl; lastTol = ftol; lastSim = spec.Similarity; lastIgnoreBg = fbg;
            if (found)
            {
                fx = rx + ix + tpl.W / 2;
                fy = ry + iy + tpl.H / 2;
                lastImageNote = L.Fmt("找到 ({0}, {1})，比對 {2} 毫秒", "found at ({0}, {1}), search took {2} ms", fx, fy, fsw.ElapsedMilliseconds);
            }
            else
                lastImageNote = L.Fmt("沒找到（範圍 {0}×{1}，比對 {2} 毫秒）", "not found (area {0}×{1}, search took {2} ms)", rw, rh, fsw.ElapsedMilliseconds);
            return found;
        }

        // 找圖前：游標停在搜尋範圍裡的話，先移到離範圍最遠的螢幕角落（有些圖示滑鼠經過會變色，截圖時滑鼠不在上面，
        // 播放時也要一樣）。游標已經在範圍外就不動；等一下讓圖示重畫成「滑鼠不在上面」的樣子
        void MoveCursorAway(MacroEvent e, int rx, int ry, int rw, int rh)
        {
            if (!moveAway || stopRequested) return;
            // 按著滑鼠鍵（拖曳中）：移開會把拖曳拉走，不動
            if (pressedRef != null && MouseHeld(pressedRef)) return;
            Native.POINT c = host.CursorPosition();
            if (c.X < rx || c.X >= rx + rw || c.Y < ry || c.Y >= ry + rh) return;
            int ax, ay;
            if (!host.AwayPoint(rx, ry, rw, rh, out ax, out ay)) return;
            // 已經在那個角落了（搜尋範圍是整個螢幕時，角落也在範圍裡）：等圖時每 0.1 秒找一次，不要每次都再移一次、再等
            if (Math.Abs(c.X - ax) <= 2 && Math.Abs(c.Y - ay) <= 2) return;
            host.SendMouse(ax, ay, Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK, 0);
            if (moveAwayNoted.Add(e))
                Trace(L.Fmt("找圖前把滑鼠從 ({0}, {1}) 移到 ({2}, {3})", "Before finding the image, moved the mouse from ({0}, {1}) to ({2}, {3})", c.X, c.Y, ax, ay));
            Thread.Sleep(150);
        }

        // 找不到時：最後一次截到的畫面裡，最接近的位置與相似度（方便調整相似度、容差）
        // 縮放和截圖時不同時，加上提醒（找不到多半是這個原因）
        string BestNote()
        {
            string hint = lastScaleHint != "" ? L.T("；", "; ") + lastScaleHint : "";
            if (lastHay == null || lastTpl == null) return lastScaleHint;
            int bx, by;
            if (stopRequested) return lastScaleHint;
            int pct = ImageSearch.BestMatch(lastHay, lastRW, lastRH, lastTpl, lastTol, lastIgnoreBg, () => stopRequested, out bx, out by);
            return L.Fmt("最接近的位置：螢幕 ({0}, {1})，相似度 {2}%（設定要 {3}%）", "closest match: screen ({0}, {1}), {2}% similar ({3}% required)",
                lastRX + bx + lastTpl.W / 2, lastRY + by + lastTpl.H / 2, pct, lastSim) + hint;
        }

        // 找圖點擊：每 0.1 秒找一次，最多等 Param 毫秒（0 = 只找一次）
        bool WaitForImage(MacroEvent e, PlayJob job, string roundText, string line, out bool ok, out string fail, out int fx, out int fy)
        {
            host.Status(L.Fmt("播放中… {0}  #{1}：找圖 {2}", "Playing… {0}  #{1}: looking for {2}", roundText, line, e.ImageText()));
            Stopwatch w = Stopwatch.StartNew();  double wP = pausedMs;      // 暫停、螢幕鎖定的時間不算進最多等
            while (true)
            {
                if (!LockGate()) { ok = true; fail = ""; fx = fy = 0; return false; }
                bool found = FindImage(e, job, out ok, out fail, out fx, out fy);
                if (!ok || found || stopRequested) return found;
                if (e.Param <= 0 || Waited(w, wP) >= e.Param) return false;
                Thread.Sleep(100);
            }
        }

        // 在 (x, y) 點一下：kind 0 左鍵 / 1 右鍵 / 2 左鍵雙擊 / 3 只移過去。套用點擊偏移與擬人移動
        string ClickAt(int kind, int x, int y)
        {
            imeEpoch++;          // 點滑鼠可能換了焦點：之後重新問輸入法
            if (clickJitter > 0)
            {
                int dx, dy;
                PickOffset(clickJitter, rng, out dx, out dy);
                x += dx;
                y += dy;
            }
            int glided = humanMove ? Glide(x, y) : 0;
            if (stopRequested) return "";
            CheckElevated(x, y, 0);
            const uint abs = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;
            if (kind == ClickKind.MoveOnly)
                host.SendMouse(x, y, abs, 0);
            else
            {
                uint down = kind == ClickKind.Right ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_LEFTDOWN;
                uint up = kind == ClickKind.Right ? Native.MOUSEEVENTF_RIGHTUP : Native.MOUSEEVENTF_LEFTUP;
                int n = kind == ClickKind.Double ? 2 : 1;
                for (int i = 0; i < n; i++)
                {
                    if (i > 0 && stopRequested) break;      // 雙擊的第一下之後按了停止：不要再點第二下
                    host.SendMouse(x, y, abs | down, 0);
                    Hold(Jitter(50));        // 按住一下才放開，像真的點擊
                    host.SendMouse(x, y, abs | up, 0);
                    if (i + 1 < n) WaitUntil(Stopwatch.StartNew(), Jitter(80));
                }
            }
            return (kind == ClickKind.MoveOnly ? L.Fmt("，移到 ({0}, {1})", ", moved to ({0}, {1})", x, y)
                              : L.Fmt("，點擊 ({0}, {1})", ", clicked ({0}, {1})", x, y))
                + (glided > 0 ? L.Fmt("（滑過去 {0} 毫秒）", " (glided {0} ms)", glided) : "");
        }

        // 如果（有等待時間）：每 0.1 秒（顏色 0.05 秒）看一次，條件成立就傳回 true；時間到還不成立傳回 false
        bool WaitForCondition(MacroEvent e, PlayJob job, string roundText, string line, out bool ok, out string fail, out int seen)
        {
            host.Status(L.Fmt("播放中… {0}  #{1}：如果 {2}（最多等 {3} 毫秒）", "Playing… {0}  #{1}: if {2} (waiting up to {3} ms)",
                roundText, line, e.ConditionText(), e.Param));
            Stopwatch w = Stopwatch.StartNew();  double wP = pausedMs;      // 暫停、螢幕鎖定的時間不算進最多等
            while (true)
            {
                if (!LockGate()) { ok = true; fail = ""; seen = -1; return false; }
                bool cond = CheckColor(e, job, out ok, out fail, out seen);
                if (!ok || cond || stopRequested) return cond;
                if (Waited(w, wP) >= e.Param)
                {
                    // 等圖片出現卻沒等到：紀錄寫出最接近的位置
                    if (e.IsImage && (e.Flags & EventFlag.Negate) == 0)
                    {
                        string best = BestNote();
                        if (best != "") lastImageNote += L.T("；", "; ") + best;
                    }
                    return false;
                }
                Thread.Sleep(e.IsImage ? 100 : 50);
            }
        }

        // 每 50 毫秒看一次，直到條件成立或逾時
        bool WaitForColor(MacroEvent e, PlayJob job, string roundText, string line, out string fail, out int seen)
        {
            fail = "";
            seen = -1;
            string what = e.IsImage ? ((e.Flags & EventFlag.Negate) != 0 ? L.T("圖片消失：", "the image disappears: ") : L.T("圖片出現：", "the image appears: ")) + e.ImageText()
                : e.PositionText() + ((e.Flags & EventFlag.Negate) != 0 ? L.T(" 不再是 ", " is no longer ") : L.T(" 變成 ", " becomes ")) + MacroEvent.ColorText(e.Data);
            host.Status(L.Fmt("播放中… {0}  #{1}：等待 {2}", "Playing… {0}  #{1}: waiting until {2}", roundText, line, what));
            Stopwatch w = Stopwatch.StartNew();  double wP = pausedMs;      // 暫停、螢幕鎖定的時間不算進最多等
            while (true)
            {
                if (!LockGate()) return true;
                bool ok;
                bool cond = CheckColor(e, job, out ok, out fail, out seen);
                if (stopRequested) return true;
                if (!ok) return false;
                if (cond) return true;
                if (e.Param > 0 && Waited(w, wP) >= e.Param)
                {
                    // 等圖片出現卻等不到：找出最接近的位置，寫進紀錄與錯誤訊息
                    string best = e.IsImage && (e.Flags & EventFlag.Negate) == 0 ? BestNote() : "";
                    if (best != "") lastImageNote += L.T("；", "; ") + best;
                    if (e.Vk == OnTimeout.Continue) return true;        // 等不到就繼續
                    if (e.IsImage)
                    {
                        fail = L.Fmt("等了 {0} 毫秒，{1}還是沒有發生，已停止播放。", "Waited {0} ms, but {1} did not happen. Playback stopped.",
                            e.Param, (e.Flags & EventFlag.Negate) != 0 ? L.T("圖片消失", "the image disappearing") : L.T("圖片出現", "the image appearing"))
                            + (best != "" ? "\n" + best : "");
                        return false;
                    }
                    fail = L.Fmt("等了 {0} 毫秒，{1} 還是沒有{2}，已停止播放。", "Waited {0} ms, but {1} still did not {2}. Playback stopped.",
                        e.Param, e.PositionText(),
                        (e.Flags & EventFlag.Negate) != 0 ? L.T("離開 ", "leave ") + MacroEvent.ColorText(e.Data) : L.T("變成 ", "become ") + MacroEvent.ColorText(e.Data));
                    return false;
                }
                Thread.Sleep(e.IsImage ? 100 : 50);    // 找圖比讀一個點的顏色費工，0.1 秒找一次
            }
        }

        // ---------------- 視窗動作 ----------------

        WindowRef WindowOf(MacroEvent e, PlayJob job, out string fail)
        {
            fail = "";
            WindowRef w;
            if (e.Win < 0 || job.Windows == null || !job.Windows.TryGetValue(e.Win, out w))
            {
                fail = L.T("檔案裡沒有視窗 #", "The file has no definition for window #") + e.Win + L.T(" 的定義", "");
                return null;
            }
            return w;
        }

        // 播放時綁定前景視窗：開始播放當下最前面的視窗，和巨集裡哪些視窗是同程式、同類別，那些視窗就固定用它。
        // 一個都不符合就不播放（不要偷偷改去操作錄製時的那一個視窗）。傳回 "" = 成功
        // 倒數：讓使用者點選要操作的視窗（用播放按鈕開始時，本程式在最前面）。傳回 false = 倒數中被停止
        bool BindCountdown(PlayJob job, out IntPtr liveFg)
        {
            liveFg = IntPtr.Zero;
            Stopwatch cd = Stopwatch.StartNew();
            host.Warn(L.Fmt("{0} 秒內請點選要操作的視窗，時間到就開始播放（按 {1} 取消）", "Click the window you want within {0} s; playback starts when time is up ({1} to cancel)",
                (job.BindCountdownMs + 999) / 1000, stopKeyText));
            int shownLeft = -1;
            while (cd.ElapsedMilliseconds < job.BindCountdownMs)
            {
                if (stopRequested) return false;
                int left = (int)((job.BindCountdownMs - cd.ElapsedMilliseconds + 999) / 1000);
                if (left != shownLeft)
                {
                    shownLeft = left;
                    host.Status(L.Fmt("{0}：請點選要操作的視窗，{1} 秒後開始播放（按 {2} 取消）", "{0}: click the window you want; playing in {1} s ({2} to cancel)", playLabel, left, stopKeyText));
                }
                Thread.Sleep(50);
            }
            if (stopRequested) return false;
            liveFg = host.ForegroundWindow();
            return true;
        }

        string BindForegroundWindows(PlayJob job, IntPtr liveFg)
        {
            // 候選：倒數結束時最前面的視窗優先，沒有符合的再用按下播放時記下（或猜的）那一個
            IntPtr fg = job.ForegroundAtStart;
            if (liveFg != IntPtr.Zero && liveFg != job.ForegroundAtStart && job.Windows != null)
                foreach (WindowRef lw in job.Windows.Values)
                    if (host.WindowAlive(liveFg) && host.SameKind(liveFg, lw)) { fg = liveFg; break; }
            List<string> names = new List<string>();
            int bound = 0;
            if (job.Windows != null)
                foreach (KeyValuePair<int, WindowRef> kv in job.Windows)
                {
                    names.Add(kv.Value.Describe() + L.T("，類別 ", ", class ") + kv.Value.ClassName);
                    if (fg != IntPtr.Zero && host.WindowAlive(fg) && host.SameKind(fg, kv.Value))
                    {
                        winCache[kv.Key] = fg;
                        boundWins.Add(kv.Key);
                        bound++;
                    }
                }
            if (job.Windows == null || job.Windows.Count == 0)
            {
                Log(L.T("播放時綁定前景視窗：這個巨集沒有以視窗為基準的動作，不需要綁定", "Bind to the foreground window: this macro has no window-based actions, nothing to bind"));
                return "";
            }
            if (bound == 0)
                return L.Fmt("「播放時綁定前景視窗」已開啟，但現在最前面的視窗（{0}）和這個巨集的目標視窗（{1}）的類別、標題都對不上，沒有播放。請先點選要操作的視窗，再用熱鍵播放。",
                    "\"Bind to the foreground window\" is on, but the window in front ({0}) matches neither the class nor the title of the macro's target ({1}), so nothing was played. Click the window you want, then use the play hotkey.",
                    fg == IntPtr.Zero ? L.T("沒有", "none") : host.DescribeWindow(fg), string.Join(L.T("、", ", "), names.ToArray()));
            Log(L.Fmt("播放時綁定前景視窗：{0} → {1}（{2} 個視窗編號）", "Bound to the foreground window: {0} → {1} ({2} window ids)",
                string.Join(L.T("、", ", "), names.ToArray()), host.DescribeWindow(fg), bound));
            return "";
        }

        bool IsBound(MacroEvent e) { return boundWins.Contains(e.Win) && string.IsNullOrEmpty(e.Text); }

        // 綁定的視窗還在就傳回它（等待 / 切換視窗有指定標題時不用綁定的視窗，照標題找）；否則 Zero
        IntPtr BoundWindow(MacroEvent e)
        {
            IntPtr b;
            if (IsBound(e) && winCache.TryGetValue(e.Win, out b) && host.WindowAlive(b)) return b;
            return IntPtr.Zero;
        }

        // 找視窗，最多等 waitMs 毫秒（切換視窗用）
        IntPtr FindWindowWaiting(MacroEvent e, PlayJob job, int waitMs, out string fail)
        {
            WindowRef w = WindowOf(e, job, out fail);
            if (w == null) return IntPtr.Zero;
            Stopwatch sw = Stopwatch.StartNew();  double swP = pausedMs;      // 暫停、螢幕鎖定的時間不算進最多等
            while (true)
            {
                if (!LockGate()) return IntPtr.Zero;
                IntPtr h = IsBound(e) ? BoundWindow(e) : host.FindWindowTitled(w, e.Text);
                if (h != IntPtr.Zero) return h;
                if (Waited(sw, swP) >= waitMs)
                {
                    fail = L.Fmt("找不到視窗：{0}（等了 {1} 秒）", "Window not found: {0} (waited {1} s)",
                        w.Describe() + (e.Text != "" ? L.Fmt("，標題包含「{0}」", ", title contains \"{0}\"", e.Text) : ""), waitMs / 1000);
                    return IntPtr.Zero;
                }
                Thread.Sleep(windowPollMs);
            }
        }

        // 等待視窗出現（或關閉）；fail 不是 "" 表示設定有錯
        bool WaitForWindow(MacroEvent e, PlayJob job, string roundText, string line, out string fail)
        {
            WindowRef w = WindowOf(e, job, out fail);
            if (w == null) return false;
            bool close = (e.Flags & EventFlag.WaitClose) != 0;
            host.Status(L.Fmt("播放中… {0}  #{1}：等待視窗{2} {3}", "Playing… {0}  #{1}: waiting for the window to {2}: {3}",
                roundText, line, close ? L.T("關閉", "close") : L.T("出現", "appear"), w.Describe()));
            Stopwatch sw = Stopwatch.StartNew();  double swP = pausedMs;      // 暫停、螢幕鎖定的時間不算進最多等
            while (true)
            {
                if (!LockGate()) return false;
                bool present = IsBound(e) ? BoundWindow(e) != IntPtr.Zero : host.FindWindowTitled(w, e.Text) != IntPtr.Zero;
                if (present != close) return true;
                if (e.Param > 0 && Waited(sw, swP) >= e.Param) return false;
                Thread.Sleep(windowPollMs);
            }
        }

        // 找到動作所屬的視窗，把相對座標換成目前的螢幕座標
        bool ResolvePoint(MacroEvent e, PlayJob job, out Native.POINT p, out string fail)
        {
            p = new Native.POINT();
            fail = "";
            WindowRef w;
            if (!job.Windows.TryGetValue(e.Win, out w))
            {
                fail = L.T("檔案裡沒有視窗 #", "The file has no definition for window #") + e.Win + L.T(" 的定義", "");
                return false;
            }

            bool isMove = e.Type == EventType.MouseMove;
            bool needsTop = e.Type == EventType.LeftDown || e.Type == EventType.RightDown
                || e.Type == EventType.MiddleDown || e.Type == EventType.XDown
                || e.Type == EventType.Wheel || e.Type == EventType.HWheel
                || e.IsColorCheck;     // 讀顏色時也必須看得到

            IntPtr h = IntPtr.Zero;
            Stopwatch waitSw = Stopwatch.StartNew();  double waitSwP = pausedMs;      // 暫停、螢幕鎖定的時間不算進最多等
            while (true)
            {
                // 等視窗等到一半螢幕鎖定（或按了暫停）：先停下來，不要一路等到逾時報錯
                if (!LockGate()) return false;
                IntPtr cached;
                if (winCache.TryGetValue(e.Win, out cached) && host.WindowAlive(cached))
                {
                    h = cached;
                    break;
                }
                if (boundWins.Contains(e.Win))
                {
                    fail = L.T("播放時綁定的視窗已經關閉或看不到了：", "The window bound at the start of playback is gone: ") + w.Describe() + L.T("，已停止播放。", ". Playback stopped.");
                    return false;
                }
                h = host.FindWindow(w);
                if (h != IntPtr.Zero)
                {
                    winCache[e.Win] = h;
                    if (Waited(waitSw, waitSwP) >= 200)
                        Log(At() + "  " + L.Fmt("等了 {0} 毫秒才找到視窗 {1}", "Window {1} found after {0} ms", (long)Waited(waitSw, waitSwP), w.Describe()));
                    break;
                }
                if (isMove || stopRequested || Waited(waitSw, waitSwP) >= job.FindWaitMs)
                {
                    fail = L.T("找不到視窗 ", "Window not found: ") + w.Describe() + L.T("（類別 ", " (class ") + w.ClassName + L.T("），已停止播放。", "). Playback stopped.");
                    return false;
                }
                Thread.Sleep(100);
            }

            resolvedWindow = h;
            if (host.RestoreIfMinimized(h))
            {
                Log(At() + "  " + L.Fmt("視窗 {0} 原本縮小，已還原", "Window {0} was minimized; restored it", w.Describe()));
                Thread.Sleep(300);
            }

            p.X = e.RelX;
            p.Y = e.RelY;
            if (!host.ClientToScreen(h, ref p))
            {
                fail = L.T("無法取得視窗 ", "Could not get the position of window ") + w.Describe() + L.T(" 的位置", "");
                return false;
            }

            // 按下滑鼠前，確認那個位置真的是目標視窗，沒有被別的視窗擋住。
            // 找圖：p 是搜尋範圍的左上角，「截圖位置附近 ±50」可能伸到視窗外（標題列、桌面），
            // 拿它來測會誤判成被擋住：改用搜尋範圍的中心，並限制在視窗工作區裡面
            Native.POINT cp = p;
            if (needsTop && e.IsImage) cp = ImageCheckPoint(e, h, p);
            if (needsTop && !host.IsTopAt(h, cp))
            {
                Log(At() + "  " + L.Fmt("視窗 {0} 被「{1}」擋住，移到最前面", "Window {0} was covered by \"{1}\"; bringing it to the front",
                    w.Describe(), host.WindowAtDescription(cp)));
                host.BringToFront(h);
                Stopwatch coverSw = Stopwatch.StartNew();
                while (!host.IsTopAt(h, cp))
                {
                    if (stopRequested) return false;
                    if (coverSw.ElapsedMilliseconds >= 1500)
                    {
                        fail = L.Fmt("視窗 {0} 在點擊位置被「{1}」擋住，已停止播放。", "Window {0} is covered by \"{1}\" at the click position. Playback stopped.",
                            w.Describe(), host.WindowAtDescription(cp));
                        return false;
                    }
                    Thread.Sleep(100);
                }
            }
            return true;
        }

        // 找圖要檢查有沒有被擋住的那一點：搜尋範圍（截圖時的單位，照縮放換算）的中心，限制在視窗工作區裡面；
        // 整個視窗時用工作區中心。p = 工作區左上角 + (RelX, RelY)
        Native.POINT ImageCheckPoint(MacroEvent e, IntPtr h, Native.POINT p)
        {
            int cw, ch;
            if (!host.ClientSize(h, out cw, out ch) || cw <= 0 || ch <= 0) return p;
            int ox = p.X - e.RelX, oy = p.Y - e.RelY;           // 工作區左上角
            ImageSpec spec = ImageSpec.Parse(e.Text);
            int cx, cy;
            if (spec != null && spec.RegionW > 0 && spec.RegionH > 0)
            {
                double f = 1;
                if (spec.Dpi > 0)
                {
                    int now = 0;
                    try { now = host.DpiAt(p.X, p.Y); } catch { }
                    f = ImageScale.Factor(spec.Dpi, now);
                }
                cx = ImageScale.Pos(e.RelX + spec.RegionW / 2, f);
                cy = ImageScale.Pos(e.RelY + spec.RegionH / 2, f);
            }
            else
            {
                cx = cw / 2;
                cy = ch / 2;
            }
            Native.POINT r = new Native.POINT();
            r.X = ox + Math.Max(0, Math.Min(cw - 1, cx));
            r.Y = oy + Math.Max(0, Math.Min(ch - 1, cy));
            return r;
        }

        // 一個字一個字送出 Unicode 字元（不經過輸入法）；換行按 Enter、Tab 按 Tab
        void TypeText(string text, double gapMs)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (stopRequested) return;
                if (!LockGate()) return;      // 打字打到一半鎖定：解鎖後接著打
                char c = text[i];
                if (c == '\r') continue;
                if (c == '\n' || c == '\t')
                {
                    int vk = c == '\n' ? 0x0D : 0x09;
                    int scan = host.ScanCode(vk);
                    host.SendKey(vk, scan, false, false);
                    host.SendKey(vk, scan, false, true);
                }
                else if (char.IsHighSurrogate(c) && i + 1 < text.Length)
                {
                    // 罕用字（例如部分 Unicode 擴充區漢字）由兩個 UTF-16 單位組成
                    char lo = text[i + 1];
                    host.SendUnicode(c, false);
                    host.SendUnicode(lo, false);
                    host.SendUnicode(c, true);
                    host.SendUnicode(lo, true);
                    i++;
                }
                else
                {
                    host.SendUnicode(c, false);
                    host.SendUnicode(c, true);
                }
                if (gapMs > 0) WaitUntil(Stopwatch.StartNew(), Jitter(gapMs));
            }
        }

        // ---------------- 螢幕鎖定 ----------------

        bool Blocked()
        {
            string why;
            try { why = host.InputBlocked(); } catch { why = ""; }
            return why != "";
        }

        // 沒有鎖定：傳回 true。鎖定了：
        //   暫停模式：等到解鎖，倒數幾秒（可以按停止）再傳回 true；停著的時間不算進等待動作的「最多等」（見 Waited）
        //   停止模式：記下原因、停止播放，傳回 false
        // 等待動作已經等了多久：扣掉中間暫停、螢幕鎖定的時間（p0 = 開始等時的 pausedMs）。
        // 例如「最多等 5 秒」，等了 2 秒後鎖定 10 分鐘，解鎖（倒數）後還會再等 3 秒
        double Waited(Stopwatch sw, double p0)
        {
            return sw.Elapsed.TotalMilliseconds - (pausedMs - p0);
        }

        bool LockGate()
        {
            if (stopRequested) return false;
            if (pauseRequested && !UserPause()) return false;
            string why;
            try { why = host.InputBlocked(); } catch { why = ""; }
            if (why == "") return true;

            if (!lockPause)
            {
                lockError = L.Fmt("{0}，按鍵和滑鼠送不出去，已停止播放。", "{0}; keys and mouse actions cannot be sent. Playback stopped.", Cap(why));
                Log(At() + "  " + lockError);
                stopRequested = true;
                return false;
            }

            imeEpoch++;          // 鎖定期間可能有人動過輸入法：解鎖後重新問
            Stopwatch ps = Stopwatch.StartNew();
            HeldState held = RememberHeld();       // 鎖定中送不出放開，解鎖後才放開；繼續時再按回去
            Log(At() + "  " + L.Fmt("{0}，暫停播放，解鎖後繼續", "{0}; playback paused until it is unlocked", Cap(why)));
            while (true)
            {
                while (true)
                {
                    host.Status(L.Fmt("{0}：{1}，暫停中，解鎖後繼續…", "{0}: {1}; paused, continues after unlocking…", playLabel, why));
                    while (!stopRequested && Blocked()) Thread.Sleep(lockPollMs);
                    if (stopRequested) return false;

                    // 解鎖了：先放開播放中按著的鍵，倒數之後再繼續（中途又鎖定就回去等）
                    if (pressedRef != null) ReleaseAll(pressedRef);
                    if (resumeMs > 0)
                        host.Warn(L.Fmt("已解鎖：{0} 秒後繼續播放 {1}（按 {2} 停止）", "Unlocked: {1} continues in {0} s ({2} to stop)",
                            (resumeMs + 999) / 1000, playLabel, stopKeyText));
                    Stopwatch cd = Stopwatch.StartNew();
                    bool again = false;
                    while (!stopRequested && !pauseRequested && cd.ElapsedMilliseconds < resumeMs)
                    {
                        if (Blocked()) { again = true; break; }
                        long left = (resumeMs - cd.ElapsedMilliseconds + 999) / 1000;
                        host.Status(L.Fmt("{0}：已解鎖，{1} 秒後繼續播放（按 {2} 停止）", "{0}: unlocked, continuing in {1} s ({2} to stop)", playLabel, left, stopKeyText));
                        Thread.Sleep(Math.Min(lockPollMs, 200));
                    }
                    if (stopRequested) return false;
                    if (!again) break;
                }
                // 鎖定的時間在這裡結算：之後使用者暫停的時間由 UserPause 自己算，不能算兩次
                lockPauses++;
                lockPausedMs += ps.Elapsed.TotalMilliseconds;
                pausedMs += ps.Elapsed.TotalMilliseconds;
                Log(At() + "  " + L.Fmt("已解鎖，暫停了 {0}，繼續播放", "Unlocked after {0}; playback continues",
                    PlayNotice.Duration(ps.Elapsed)));

                if (!pauseRequested) break;
                if (!UserPause()) return false;     // 解鎖倒數中按了暫停
                if (!Blocked()) break;
                try { why = host.InputBlocked(); } catch { }      // 暫停期間又鎖定了：回去等
                ps = Stopwatch.StartNew();
            }
            PressHeldAgain(held);
            return true;
        }

        // 使用者按了暫停：放開按著的鍵，等到按「繼續」，倒數幾秒（可以再按暫停或停止）再傳回 true；
        // 停止播放傳回 false。停著的時間加進 pausedMs：等待中的動作用 Waited() 扣掉，暫停的時間不算進「最多等」
        bool UserPause()
        {
            imeEpoch++;          // 停著的時候使用者可能自己切了輸入法：繼續後重新問
            // 放開按著的鍵（使用者暫停時要能用電腦），繼續時移回游標、再按回去，拖曳才接得上
            HeldState held = RememberHeld();
            if (pressedRef != null) ReleaseAll(pressedRef);
            Stopwatch ps = Stopwatch.StartNew();
            IntPtr fg = IntPtr.Zero;
            try { fg = host.ForegroundWindow(); } catch { }
            int why = pauseWhy;
            string line = curPc >= 0 ? Line(curPc) : "";
            string next = curPc >= 0 && curMacro != null && curPc < curMacro.Length ? ActionText(curMacro[curPc]) : "";
            if (why == 1) Log(At() + "  " + L.T("停在中斷點：", "Stopped at a breakpoint: ") + next);
            else if (why == 2) Trace(L.T("單步，下一個：", "Step, next: ") + next);
            else Log(At() + "  " + L.T("使用者暫停", "Paused by the user"));
            while (true)
            {
                why = pauseWhy;      // 倒數繼續時又按了暫停：狀態文字要跟著變成「已暫停」
                string cnt = CounterSummary();
                string info = why == 0
                    ? L.Fmt("{0}：已暫停（按 {1} 繼續、按 {2} 停止）", "{0}: paused ({1} to continue, {2} to stop)",
                        playLabel, pauseKeyText, stopKeyText)
                    : L.Fmt("{0}：{1} #{2}，下一個：{3}{4}　（{5} 單步、{6} 繼續、{7} 停止）", "{0}: {1} #{2}, next: {3}{4}   ({5} step, {6} continue, {7} stop)",
                        playLabel, why == 1 ? L.T("停在中斷點", "breakpoint at") : L.T("單步", "step at"), line, next,
                        cnt != "" ? L.T("；計數：", "; counters: ") + cnt : "", stepKeyText, pauseKeyText, stopKeyText);
                host.Status(info);
                try { host.Paused(line, info, why); } catch { }
                while (pauseRequested && !stopRequested) Thread.Sleep(30);
                if (stopRequested) { try { host.Paused("", "", why); } catch { } return false; }
                try { host.Paused("", "", why); } catch { }

                // 停著的時候可能點了別的視窗（例如按鍵精靈的按鈕）：切回原本的前景視窗，按鍵才會送到對的地方
                try
                {
                    if (fg != IntPtr.Zero && host.ForegroundWindow() != fg && host.WindowAlive(fg))
                    {
                        host.BringToFront(fg);
                        Thread.Sleep(100);
                    }
                }
                catch { }
                if (stepResume)
                {
                    stepResume = false;     // 單步：不倒數，馬上執行下一個動作
                    break;
                }

                Stopwatch cd = Stopwatch.StartNew();
                bool again = false;
                while (!stopRequested && cd.ElapsedMilliseconds < pauseResumeMs)
                {
                    if (pauseRequested) { again = true; break; }
                    if (stepPending) break;      // 倒數中按單步：不等了，做一個動作就停
                    long left = (pauseResumeMs - cd.ElapsedMilliseconds + 999) / 1000;
                    host.Status(L.Fmt("{0}：{1} 秒後繼續播放（按 {2} 再暫停、按 {3} 停止）", "{0}: continuing in {1} s ({2} to pause again, {3} to stop)",
                        playLabel, left, pauseKeyText, stopKeyText));
                    Thread.Sleep(Math.Min(100, Math.Max(10, pauseResumeMs)));
                }
                if (stopRequested) return false;
                if (!again) break;
            }
            PressHeldAgain(held);
            pausedMs += ps.Elapsed.TotalMilliseconds;
            if (why != 2)
            {
                userPauses++;
                userPausedMs += ps.Elapsed.TotalMilliseconds;
                Log(At() + "  " + L.Fmt("繼續播放（暫停了 {0}）", "Continued (paused for {0})", PlayNotice.Duration(ps.Elapsed)));
            }
            pauseWhy = 0;
            return true;
        }

        // ---- 暫停 / 鎖定時按著的鍵 ----

        class HeldState
        {
            public List<MacroEvent> Keys = new List<MacroEvent>();
            public Native.POINT Cursor;
        }

        // 記下目前按著的鍵和游標位置（不放開）
        HeldState RememberHeld()
        {
            HeldState s = new HeldState();
            if (pressedRef == null || pressedRef.Count == 0) return s;
            s.Keys.AddRange(pressedRef.Values);
            try { s.Cursor = host.CursorPosition(); } catch { }
            return s;
        }

        // 繼續播放前：游標移回暫停時的位置，再把原本按著的鍵按回去（拖曳到一半暫停也接得上）
        void PressHeldAgain(HeldState s)
        {
            if (s == null || s.Keys.Count == 0 || pressedRef == null || stopRequested) return;
            if (pressedRef.Count > 0) ReleaseAll(pressedRef);
            bool mouse = false;
            foreach (MacroEvent e in s.Keys) if (e.Type != EventType.KeyDown) mouse = true;
            if (mouse)
                host.SendMouse(s.Cursor.X, s.Cursor.Y, Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK, 0);
            List<string> names = new List<string>();
            foreach (MacroEvent e in s.Keys)
            {
                switch (e.Type)
                {
                    case EventType.KeyDown: host.SendKey(e.Vk, e.Scan, (e.Flags & EventFlag.ExtendedKey) != 0, false); break;
                    case EventType.LeftDown: host.SendMouseButton(Native.MOUSEEVENTF_LEFTDOWN, 0); break;
                    case EventType.RightDown: host.SendMouseButton(Native.MOUSEEVENTF_RIGHTDOWN, 0); break;
                    case EventType.MiddleDown: host.SendMouseButton(Native.MOUSEEVENTF_MIDDLEDOWN, 0); break;
                    case EventType.XDown: host.SendMouseButton(Native.MOUSEEVENTF_XDOWN, e.Vk); break;
                    default: continue;
                }
                pressedRef[PressKey(e)] = e;
                names.Add(e.DisplayName() + (e.IsKeyboard ? " " + e.Detail() : ""));
            }
            if (names.Count > 0)
                Log(At() + "  " + L.T("再按回暫停前按著的：", "Pressed again what was held before the pause: ") + string.Join(L.T("、", ", "), names.ToArray()));
        }

        // 句首的英文字母改大寫（中文不受影響）
        static string Cap(string s)
        {
            return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s.Substring(1) : s;
        }

        // 主迴圈用：等待中暫停的話，target 往後延（後面動作的間隔不變）
        // 動作做到一半碰上螢幕鎖定：等到解鎖，鎖定的時間補進時間軸（之後的延遲照原本的間隔），
        // 呼叫的地方再回到迴圈頂端重做同一個動作。停止播放傳回 false
        bool LockRetry(ref double target)
        {
            double p0 = pausedMs;
            if (!LockGate()) return false;
            target += pausedMs - p0;
            return true;
        }

        // 滑鼠鍵按著的短暫停留：只看停止，不處理暫停（這顆鍵沒有登記在「按著的鍵」裡，停在這裡暫停的話會一直按著）
        void Hold(double ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!stopRequested && sw.Elapsed.TotalMilliseconds < ms) Thread.Sleep(2);
        }

        bool WaitUntil(Stopwatch sw, ref double target)
        {
            double p0 = pausedMs;
            bool ok = WaitUntil(sw, target);
            target += pausedMs - p0;
            return ok;
        }

        bool WaitUntil(Stopwatch sw, double targetMs)
        {
            while (true)
            {
                if (stopRequested) return false;
                if (pauseRequested)
                {
                    // 長的等待中也可以暫停；暫停的時間不算在等待裡
                    double b = pausedMs;
                    if (!UserPause()) return false;
                    targetMs += pausedMs - b;
                    continue;
                }
                double remain = targetMs - sw.Elapsed.TotalMilliseconds;
                if (remain <= 0) return true;
                if (remain > 20) Thread.Sleep((int)Math.Min(remain - 10, 50));
                else if (remain > 2) Thread.Sleep(1);
                else Thread.Yield();
            }
        }

        static string PressKey(MacroEvent e)
        {
            switch (e.Type)
            {
                case EventType.KeyDown:
                case EventType.KeyUp: return "K" + e.Vk;
                case EventType.LeftDown:
                case EventType.LeftUp: return "L";
                case EventType.RightDown:
                case EventType.RightUp: return "R";
                case EventType.MiddleDown:
                case EventType.MiddleUp: return "M";
                case EventType.XDown:
                case EventType.XUp: return "X" + e.Vk;
            }
            return "";
        }

        void Execute(MacroEvent e, int x, int y, Dictionary<string, MacroEvent> pressed)
        {
            const uint abs = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;
            bool ext = (e.Flags & EventFlag.ExtendedKey) != 0;

            if (e.IsMouse && e.Win == MacroEvent.AtCursor)
            {
                // 目前游標位置：只按 / 放按鍵，不移動滑鼠
                switch (e.Type)
                {
                    case EventType.LeftDown: host.SendMouseButton(Native.MOUSEEVENTF_LEFTDOWN, 0); break;
                    case EventType.LeftUp: host.SendMouseButton(Native.MOUSEEVENTF_LEFTUP, 0); break;
                    case EventType.RightDown: host.SendMouseButton(Native.MOUSEEVENTF_RIGHTDOWN, 0); break;
                    case EventType.RightUp: host.SendMouseButton(Native.MOUSEEVENTF_RIGHTUP, 0); break;
                    case EventType.MiddleDown: host.SendMouseButton(Native.MOUSEEVENTF_MIDDLEDOWN, 0); break;
                    case EventType.MiddleUp: host.SendMouseButton(Native.MOUSEEVENTF_MIDDLEUP, 0); break;
                    case EventType.XDown: host.SendMouseButton(Native.MOUSEEVENTF_XDOWN, e.Vk); break;
                    case EventType.XUp: host.SendMouseButton(Native.MOUSEEVENTF_XUP, e.Vk); break;
                    case EventType.Wheel: host.SendMouseButton(Native.MOUSEEVENTF_WHEEL, e.Data); break;
                    case EventType.HWheel: host.SendMouseButton(Native.MOUSEEVENTF_HWHEEL, e.Data); break;
                }
            }
            else switch (e.Type)
            {
                case EventType.KeyDown: host.SendKey(e.Vk, e.Scan, ext, false); break;
                case EventType.KeyUp: host.SendKey(e.Vk, e.Scan, ext, true); break;
                case EventType.MouseMove: host.SendMouse(x, y, abs, 0); break;
                case EventType.LeftDown: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_LEFTDOWN, 0); break;
                case EventType.LeftUp: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_LEFTUP, 0); break;
                case EventType.RightDown: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_RIGHTDOWN, 0); break;
                case EventType.RightUp: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_RIGHTUP, 0); break;
                case EventType.MiddleDown: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_MIDDLEDOWN, 0); break;
                case EventType.MiddleUp: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_MIDDLEUP, 0); break;
                case EventType.XDown: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_XDOWN, e.Vk); break;
                case EventType.XUp: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_XUP, e.Vk); break;
                case EventType.Wheel: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_WHEEL, e.Data); break;
                case EventType.HWheel: host.SendMouse(x, y, abs | Native.MOUSEEVENTF_HWHEEL, e.Data); break;
            }

            string key = PressKey(e);
            if (key == "") return;
            switch (e.Type)
            {
                case EventType.KeyDown:
                case EventType.LeftDown:
                case EventType.RightDown:
                case EventType.MiddleDown:
                case EventType.XDown:
                    pressed[key] = e;
                    break;
                default:
                    pressed.Remove(key);
                    break;
            }
        }

        void ReleaseAll(Dictionary<string, MacroEvent> pressed)
        {
            foreach (MacroEvent e in pressed.Values)
            {
                switch (e.Type)
                {
                    case EventType.KeyDown: host.SendKey(e.Vk, e.Scan, (e.Flags & EventFlag.ExtendedKey) != 0, true); break;
                    case EventType.LeftDown: host.SendMouseButton(Native.MOUSEEVENTF_LEFTUP, 0); break;
                    case EventType.RightDown: host.SendMouseButton(Native.MOUSEEVENTF_RIGHTUP, 0); break;
                    case EventType.MiddleDown: host.SendMouseButton(Native.MOUSEEVENTF_MIDDLEUP, 0); break;
                    case EventType.XDown: host.SendMouseButton(Native.MOUSEEVENTF_XUP, e.Vk); break;
                }
            }
            pressed.Clear();
        }
    }
}
