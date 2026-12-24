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
    // 主視窗：開始 / 停止播放（播放引擎本身在 Player.cs）
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        // ---------------- 播放 ----------------

        void StartPlayback(MacroSlot slot)
        {
            StartPlayback(slot, PlayRange.All, null);
        }

        // range：全部 / 從選取處開始 / 只播選取的動作（後兩種只播一輪，給寫巨集時試播、除錯用）
        void StartPlayback(MacroSlot slot, PlayRange range, IList<int> rows)
        {
            StartPlayback(slot, range, rows, false);
        }

        // stepping：單步執行（第一個動作之前就停下來）
        void StartPlayback(MacroSlot slot, PlayRange range, IList<int> rows, bool stepping)
        {
            CommitPendingEdit();     // 數字欄位剛打完就按「播放」（所有播放入口都走這裡）
            if (recording || playing) return;
            CancelAutoRun(null);
            if (slot.IsEmpty)
            {
                SetStatus(slot.Label() + L.T(" 沒有可播放的動作。", " has no actions to play."));
                return;
            }

            // 螢幕鎖定中（例如定時執行剛好碰上鎖定）：按鍵和滑鼠送不出去，不開始播放
            string locked = ScreenLock.Reason();
            if (locked != "")
            {
                string msg = slot.Label() + L.T(" 沒有播放：", " was not played: ") + locked + L.T("。", ".");
                SetStatus(msg);
                playLog.Write(msg);
                ShowTip(10000, slot.Label() + L.T(" 沒有播放", " was not played"), msg, ToolTipIcon.Warning, null);
                return;
            }

            // 去掉停用的動作、取出範圍、展開「呼叫巨集」（都是複本，播放中可以繼續編輯）
            PlayPlan plan;
            string flowError = PlayBuilder.Build(slots, slot.Number, range, rows, out plan);
            if (flowError != "")
            {
                SetStatus(slot.Label() + L.T(" 無法播放：", " cannot play: ") + flowError);
                playLog.Write(slot.Label() + L.T(" 無法播放：", " cannot play: ") + flowError);
                if (unattendedStart)
                {
                    // 定時執行、啟動時自動執行：可能沒有人在電腦前，不能跳出要按「確定」的對話框把程式卡住。
                    // 跳右下角通知（出錯一定跳，安靜模式也跳），按一下開啟播放紀錄
                    ShowTip(10000, slot.Label() + L.T(" 無法播放", " cannot play"), flowError, ToolTipIcon.Error, delegate { OpenPlaybackLog(); });
                    return;
                }
                if (!Visible) ShowFromTray();
                Ask(slot.Label() + L.T(" 無法播放。\n\n", " cannot play.\n\n") + flowError, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            PlayJob job = new PlayJob();
            job.Label = slot.Label();
            job.Macro = plan.Events.ToArray();
            job.Flow = plan.Flow;
            job.Windows = plan.Windows;
            job.Lines = plan.Lines.ToArray();
            job.LockPause = chkLockPause.Checked;
            job.UseBreakpoints = !unattendedStart;
            job.StartStepping = stepping;
            job.StepKeyText = HotkeyUtil.Text(hkStep);
            job.StartPc = plan.StartPc;
            job.Loops = slot.Loops;
            job.Speed = (double)slot.Speed;
            job.Gap = slot.Gap;
            job.FindWaitMs = slot.FindWait * 1000;
            job.StopKeyText = HotkeyUtil.Text(hkStop);
            job.PauseKeyText = HotkeyUtil.Text(hkPause);
            job.VerboseLog = logVerbose;
            job.Source = slot.File;
            job.Elevated = Native.SelfElevated;
            job.ImeAutoEnglish = slot.ImeAuto;
            job.RandomPct = slot.RandomPct;
            job.ClickJitter = slot.ClickJitter;
            job.HumanMove = slot.HumanMove;
            job.MoveAway = slot.MoveAway;
            // 播放時才綁定視窗：在最小化本程式之前記下前景視窗（用熱鍵播放時，前景就是使用者選好的目標視窗）
            job.BindForeground = slot.BindForeground;
            if (slot.BindForeground)
            {
                IntPtr fg = Native.ForegroundWindow();
                // 按播放按鈕、從選單播放時，最前面的是本程式自己：改找「Z 順序最上面、視窗類別和巨集目標相同」的視窗
                // （就是你剛剛操作的那一個），不用再改用熱鍵播放
                bool ownFront = fg != IntPtr.Zero && (int)Native.GetPid(fg) == Process.GetCurrentProcess().Id;
                if (ownFront)
                {
                    IntPtr found = IntPtr.Zero;
                    foreach (IntPtr top in Native.TopWindows())
                    {
                        foreach (WindowRef tw in plan.Windows.Values)
                            if (Native.SameWindowKind(top, tw)) { found = top; break; }
                        if (found != IntPtr.Zero) break;
                    }
                    if (found != IntPtr.Zero) fg = found;
                }
                job.ForegroundAtStart = fg;
                // 用播放按鈕、選單開始（本程式在最前面）：倒數 3 秒讓你點選要操作的視窗；定時 / 自動執行沒人在，不倒數
                if (!unattendedStart && ownFront)
                    job.BindCountdownMs = 3000;
            }
            bool keepCounters = slot.KeepCounters;
            if (keepCounters) job.StartCounters = slot.LoadCounters();

            // 範圍說明（寫進紀錄、狀態列）
            List<string> notes = new List<string>();
            int disabled = 0;
            foreach (MacroEvent ev in slot.Events) if (ev.Disabled) disabled++;
            if (range == PlayRange.FromRow)
                notes.Add(L.Fmt("從第 {0} 個動作開始，只播一輪", "from action {0}, one round only", plan.Lines[plan.StartPc]));
            else if (range == PlayRange.Selection)
            {
                int n = 0;
                foreach (int row in rows) if (row >= 0 && row < slot.Events.Count && !slot.Events[row].Disabled) n++;
                notes.Add(L.Fmt("只播放選取的 {0} 個動作，只播一輪", "only the {0} selected actions, one round only", n));
            }
            if (disabled > 0) notes.Add(L.Fmt("跳過 {0} 個停用的動作", "{0} disabled actions skipped", disabled));
            if (plan.Calls > 0) notes.Add(L.Fmt("呼叫巨集 {0} 次（已展開）", "{0} macro calls (expanded)", plan.Calls));
            if (range != PlayRange.All)
            {
                job.Loops = 1;
                // 試播一部分：計數照樣從上次的數字開始（條件判斷才正確），但結果不存檔
                if (keepCounters) notes.Add(L.T("計數這次不存檔", "counters not saved this time"));
                keepCounters = false;
            }
            job.RangeNote = string.Join(L.T("；", "; "), notes.ToArray());

            List<string> elevatedKnown = new List<string>();
            if (!ConfirmElevatedTargets(plan.Events, plan.Windows.Values, elevatedKnown)) return;
            job.ElevatedWarned = elevatedKnown;

            WindowsPlaybackHost host = new WindowsPlaybackHost(
                delegate(string text) { Ui(delegate { SetStatus(text); }); },
                delegate(string text) { Ui(delegate { WarnUser(text); }); },
                playLog);
            host.OnWarnImportant = delegate(string text) { Ui(delegate { WarnUser(text, true); }); };
            host.OnPaused = delegate(string line, string info, int why) { Ui(delegate { OnPlayerPaused(line, info, why); }); };
            Player pl = new Player(host);
            player = pl;
            playing = true;
            playUnattended = unattendedStart;
            playSlot = slot;
            UpdateUi();
            SetStatus(job.Label + (range != PlayRange.All ? L.T("（", " (") + notes[0] + L.T("）", ")") : "")
                + L.Fmt(" 播放中…（按 {0} 停止）", " playing… ({0} to stop)", job.StopKeyText));

            // 綁定前景視窗要倒數時先不縮小：縮小後使用者看不到倒數提示，焦點也會自己跳走
            if (job.BindCountdownMs <= 0) MinimizeForWork();

            playClock = Stopwatch.StartNew();
            playThread = new Thread(delegate()
            {
                // 不管播放引擎發生什麼事，都要回到主執行緒收尾（否則按鈕停在「播放中」、背景執行緒的例外會讓程式當掉）
                PlayResult r = null;
                try { r = pl.Run(job); }
                catch (Exception ex)
                {
                    r = new PlayResult();
                    r.Error = L.T("程式錯誤：", "Program error: ") + ex.Message;
                    try { playLog.Write(L.T("播放時發生程式錯誤：", "Program error during playback: ") + ex); }
                    catch { }
                }
                finally
                {
                    try { host.Dispose(); }       // 釋放找圖用的截圖緩衝區
                    catch { }
                }
                if (r == null) r = new PlayResult();
                // 先記下來：程式在播放中被關掉時，UI 執行緒卡在等播放執行緒結束，下面的 Ui(...) 不會執行，要由 OnFormClosing 補存
                if (keepCounters && r.CounterValues.Count > 0) pendingCounters = new PendingCounters(slot, r.CounterValues);
                Ui(delegate
                {
                    SavePendingCounters();   // 計數跨次累積：不管正常結束、停止或出錯都存起來
                    PlaybackFinished(job.Label, r.Rounds, r.Cancelled, r.Error, r.Counters);
                });
            });
            playThread.IsBackground = true;
            playThread.Start();
        }

        // 格子和數值放在同一個物件裡一次換掉：播放執行緒寫、UI 執行緒讀，不會只看到一半
        class PendingCounters
        {
            public readonly MacroSlot Slot;
            public readonly List<KeyValuePair<string, long>> Values;
            public PendingCounters(MacroSlot slot, List<KeyValuePair<string, long>> values) { Slot = slot; Values = values; }
        }
        PendingCounters pendingCounters;

        // 把播放結束時的計數存起來（只存一次）
        void SavePendingCounters()
        {
            PendingCounters p = Interlocked.Exchange(ref pendingCounters, null);
            if (p == null) return;
            MacroSlot slot = p.Slot;
            List<KeyValuePair<string, long>> values = p.Values;
            string err = slot.SaveCounters(values);
            if (err != "")
                playLog.Write(L.T("計數存檔失敗（這次的計數只保留到程式關閉）：", "Could not save the counters (they are kept only until the program closes): ") + err);
            else if (slot.File == "")
                playLog.Write(L.T("巨集還沒存檔：累積的計數先放在記憶體，存檔後才會寫成檔案。", "The macro is not saved yet: counters are kept in memory and written to a file after you save the macro."));
        }

        Stopwatch playClock = new Stopwatch();   // 這次播放花了多久（通知用）
        bool playUnattended;                      // 這次播放是定時執行 / 啟動時自動執行開始的（可能沒有人在電腦前）

        void PlaybackFinished(string label, int done, bool cancelled, string error, string counterText)
        {
            string cnt = counterText != "" ? L.T("　計數：", "  Counters: ") + counterText : "";
            playClock.Stop();
            NotifyFinished(label, done, cancelled, error, counterText, playClock.Elapsed);
            playing = false;
            playSlot = null;
            player = null;
            playLog.Flush();
            bool unattended = playUnattended;
            playUnattended = false;
            if (error != "" && !unattended) { minimizedByUs = false; RestoreWindow(); }
            else RestoreAfterWork();
            UpdateUi();
            if (error != "" && unattended)
            {
                // 定時執行、啟動時自動執行：不跳要按按鈕的對話框（沒人按會一直卡著），也不把視窗叫出來。
                // 錯誤已經寫進播放紀錄，上面的 NotifyFinished 也跳了錯誤通知（按一下開啟播放紀錄）
                SetStatus(L.T("播放中斷：", "Playback stopped: ") + error);
            }
            else if (error != "")
            {
                SetStatus(L.T("播放中斷：", "Playback stopped: ") + error);
                DialogResult r = Ask(L.T("播放中斷。\n\n", "Playback stopped.\n\n") + error
                    + L.T("\n\n要開啟播放紀錄，看看出錯前做了哪些動作嗎？", "\n\nOpen the playback log to see what happened before the error?"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r == DialogResult.Yes) OpenPlaybackLog();
            }
            else if (cancelled)
                SetStatus(L.Fmt("{0} 已停止，完成 {1} 輪。", "{0} stopped after {1} rounds.", label, done) + cnt);
            else
                SetStatus(L.Fmt("{0} 播放完成，共 {1} 輪。", "{0} finished, {1} rounds.", label, done) + cnt);
        }

        // 播完通知：出錯一定通知（按一下開啟播放紀錄）；正常播完看「播完通知」有沒有勾；
        // 自己按停止的不通知（人就在電腦前）
        void NotifyFinished(string label, int done, bool cancelled, string error, string counterText, TimeSpan elapsed)
        {
            if (error == "" && (cancelled || !chkNotify.Checked)) return;
            string title, text;
            PlayNotice.Build(label, done, error, counterText, elapsed, out title, out text);
            ShowTip(error != "" ? 10000 : 5000, title, text, error != "" ? ToolTipIcon.Error : ToolTipIcon.Info,
                error != "" ? (MethodInvoker)delegate { OpenPlaybackLog(); } : null);
        }

        // 計數歸零：先列出目前累積的數字，確認後刪除
        void ResetCounters()
        {
            if (recording || playing) return;
            List<KeyValuePair<string, long>> now = cur.LoadCounters();
            if (now.Count == 0)
            {
                SetStatus(cur.Label() + L.T(" 沒有累積的計數。", " has no saved counters."));
                return;
            }
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, long> kv in now) parts.Add(kv.Key + " " + kv.Value);
            string list = string.Join(L.T("、", ", "), parts.ToArray());
            if (Ask(L.Fmt("{0} 目前累積的計數：\n\n{1}\n\n確定要歸零嗎？（無法復原）", "Saved counters of {0}:\n\n{1}\n\nReset them to zero? (This cannot be undone.)",
                cur.Label(), list), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            string err = cur.ResetCounters();
            if (err != "")
            {
                SetStatus(L.T("計數歸零失敗：", "Could not reset the counters: ") + err);
                return;
            }
            playLog.Write(cur.Label() + L.T(" 計數歸零（原本：", " counters reset (were: ") + list + L.T("）", ")"));
            SetStatus(cur.Label() + L.T(" 的計數已歸零。", " counters reset to zero."));
        }

        // 這次開程式期間，已經答過「仍要播放」的程式
        readonly HashSet<string> elevatedOk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 巨集要操作的視窗疑似以系統管理員身分執行：播放前先問
        // known：傳回所有找到的系統管理員程式（問過、提醒過的都算），播放中就不再提醒第二次
        bool ConfirmElevatedTargets(IList<MacroEvent> events, IEnumerable<WindowRef> windows, ICollection<string> known)
        {
            if (Native.SelfElevated) return true;
            HashSet<int> used = new HashSet<int>();
            foreach (MacroEvent e in events)
                if (e.HasPosition && e.Win >= 0) used.Add(e.Win);

            List<string> names = new List<string>();
            foreach (WindowRef w in windows)
            {
                if (!used.Contains(w.Id)) continue;
                IntPtr h = Native.FindWindowFor(w, null);
                if (h == IntPtr.Zero) continue;
                if (Native.ProcessElevation(Native.GetPid(h)) != 1) continue;
                string n = w.Process != "" ? w.Process : Native.GetProcessName(h, null);
                if (!known.Contains(n)) known.Add(n);
                if (elevatedOk.Contains(n) || names.Contains(n)) continue;
                names.Add(n);
            }
            if (names.Count == 0) return true;

            string list = string.Join(", ", names.ToArray());
            // 只有使用者正在按鍵精靈視窗上操作時才詢問。
            // 在系統匣、啟動時自動執行、或從其他程式按熱鍵：對話框可能被蓋住，只提醒、照常播放
            bool interactive = Visible && WindowState != FormWindowState.Minimized && Form.ActiveForm == this;
            if (!interactive)
            {
                WarnUser(L.Fmt("「{0}」可能是以系統管理員身分執行的，播放可能沒有效果。",
                    "\"{0}\" may be running as administrator; playback may have no effect.", list), true);
                playLog.Write(L.Fmt("提醒：「{0}」可能是以系統管理員身分執行的，播放可能沒有效果。",
                    "Warning: \"{0}\" may be running as administrator; playback may have no effect.", list));
                return true;
            }
            DialogResult r = Ask(L.Fmt(
                "這個巨集要操作的「{0}」可能是以系統管理員身分執行的。\n按鍵精靈目前不是，Windows 會擋掉送給它的按鍵和滑鼠，播放可能沒有效果。\n\n解決方法：在按鍵精靈上按右鍵，選「以系統管理員身分執行」。\n\n仍要播放嗎？（這次開程式期間，不會再為這個程式詢問）",
                "This macro works with \"{0}\", which may be running as administrator.\nMacro Recorder is not, so Windows blocks the keys and clicks it sends, and playback may have no effect.\n\nFix: right-click Macro Recorder and choose \"Run as administrator\".\n\nPlay anyway? (You will not be asked again for this program until Macro Recorder restarts.)",
                list), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return false;
            foreach (string n in names) elevatedOk.Add(n);
            return true;
        }

        // 本程式以系統管理員身分執行時，標題列加上「 - Admin」
        static string AdminSuffix()
        {
            return Native.SelfElevated ? " - Admin" : "";
        }

        // 每個程式查一次就好（pid → 1 / 0 / -1）
        readonly Dictionary<uint, int> elevCache = new Dictionary<uint, int>();

        // 視窗疑似屬於系統管理員程式（而本程式不是）時傳回程式名稱，否則傳回 ""
        string ElevatedNameOf(IntPtr h)
        {
            if (h == IntPtr.Zero || Native.SelfElevated) return "";
            uint pid = Native.GetPid(h);
            if (pid == 0) return "";
            int el;
            if (!elevCache.TryGetValue(pid, out el))
            {
                el = Native.ProcessElevation(pid);
                elevCache[pid] = el;
            }
            return el == 1 ? Native.GetProcessName(h, null) : "";
        }

        // 狀態列 + 系統匣提示（視窗縮在系統匣時也看得到）
        // important = true：安靜模式也跳通知（系統管理員程式：巨集可能完全沒效果，使用者一定要知道）
        void WarnUser(string text, bool important = false)
        {
            SetStatus(text);
            ShowPlayTip(6000, L.T("按鍵精靈", "Macro Recorder"), text, ToolTipIcon.Warning, null, important);
        }

        // ---------------- 播放紀錄 ----------------

        readonly PlaybackLog playLog = new PlaybackLog(PlaybackLog.DefaultDir());
        bool logVerbose;
        ToolStripMenuItem miLogVerbose;

        ToolStripMenuItem miLogRoot;       // 選單「播放 → 播放紀錄」

        // 播放紀錄的子選單
        void AddLogItems(ToolStripMenuItem root)
        {
            miLogRoot = root;
            ToolStripItemCollection m = root.DropDownItems;
            m.Add(L.T("開啟最新的播放紀錄", "Open the latest playback log"), null, delegate { OpenPlaybackLog(); });
            m.Add(L.T("開啟紀錄資料夾", "Open the log folder"), null, delegate { OpenLogFolder(); });
            m.Add(new ToolStripSeparator());
            miLogVerbose = new ToolStripMenuItem(L.T("詳細紀錄（記下每個動作和輸入法狀態）", "Detailed log (every action and the IME state)"));
            miLogVerbose.CheckOnClick = true;
            miLogVerbose.Checked = logVerbose;
            miLogVerbose.CheckedChanged += delegate
            {
                logVerbose = miLogVerbose.Checked;
                UpdateLogButton();
                SaveConfig();
                SetStatus(logVerbose
                    ? L.T("詳細紀錄已開啟：每個動作都會記下來（滑鼠移動除外），檔案會比較大。", "Detailed log on: every action except mouse moves is logged, so the files get bigger.")
                    : L.T("詳細紀錄已關閉：只記開始、結束、提醒和錯誤；出錯時會列出最後 20 個動作。", "Detailed log off: only start, end, warnings and errors are logged; the last 20 actions are listed when an error occurs."));
            };
            m.Add(miLogVerbose);
            m.Add(new ToolStripSeparator());
            ToolStripMenuItem info = new ToolStripMenuItem(L.Fmt("每天一個檔案，保留 {0} 天", "One file per day, kept for {0} days", PlaybackLog.KeepDays));
            info.Enabled = false;
            m.Add(info);
            UpdateLogButton();
        }

        void UpdateLogButton()
        {
            if (miLogRoot != null)
                miLogRoot.Text = logVerbose ? L.T("播放紀錄（詳細）", "Playback log (detailed)") : L.T("播放紀錄", "Playback log");
        }

        void OpenPlaybackLog()
        {
            playLog.Flush();
            string f = PlaybackLog.LatestFile(playLog.Dir);
            if (f == "")
            {
                SetStatus(L.T("還沒有播放紀錄。播放一次巨集之後就會有。", "No playback log yet. Play a macro once to create one."));
                return;
            }
            try
            {
                Process.Start("notepad.exe", "\"" + f + "\"");
            }
            catch (Exception ex)
            {
                SetStatus(L.T("無法開啟播放紀錄：", "Could not open the playback log: ") + ex.Message);
            }
        }

        void OpenLogFolder()
        {
            try
            {
                System.IO.Directory.CreateDirectory(playLog.Dir);
                Process.Start("explorer.exe", "\"" + playLog.Dir + "\"");
            }
            catch (Exception ex)
            {
                SetStatus(L.T("無法開啟資料夾：", "Could not open the folder: ") + ex.Message);
            }
        }

        // 程式啟動時在背景刪掉舊紀錄
        void CleanupLogsLater()
        {
            string dir = playLog.Dir;
            Thread t = new Thread(delegate() { PlaybackLog.Cleanup(dir, PlaybackLog.KeepDays, DateTime.Now); });
            t.IsBackground = true;
            t.Start();
        }

        // 播放執行緒停下來（暫停、中斷點、單步）或繼續時：更新按鈕、選到下一個動作
        void OnPlayerPaused(string line, string info, int why)
        {
            if (!playing) return;
            UpdateUi();
            if (line == "") return;
            SetStatus(info);
            // 下一個動作在目前看的這一格：選起來（呼叫巨集裡的動作，選呼叫它的那一行）
            if (playSlot == cur)
            {
                string head = line;
                int arrow = head.IndexOf('→');
                if (arrow > 0) head = head.Substring(0, arrow);
                int n;
                if (int.TryParse(head, out n) && n >= 1 && n <= cur.Events.Count) SelectRow(n - 1);
            }
            if (why == 1)
                ShowPlayTip(4000, L.T("中斷點", "Breakpoint"), info, ToolTipIcon.Info, delegate { ShowFromTray(); });
        }

        // 單步：還沒播放 → 從選取的那一行（沒選就從頭）開始單步；播放中 → 執行一個動作再停
        void StepPlayback()
        {
            if (recording) return;
            if (!playing)
            {
                if (cur.IsEmpty) return;
                List<int> rows = SelectedRows();
                if (rows.Count > 0) StartPlayback(cur, PlayRange.FromRow, new List<int>(new int[] { rows[0] }), true);
                else StartPlayback(cur, PlayRange.All, null, true);
                return;
            }
            Player pl = player;
            if (pl == null) return;
            pl.Step();
            UpdateUi();
        }

        // 中斷點鍵（預設 F9）：選取的動作設 / 取消中斷點（不存檔，也不算修改）
        void ToggleBreakpoint()
        {
            List<int> rows = SelectedRows();
            if (rows.Count == 0)
            {
                SetStatus(L.T("請先選取要設中斷點的動作。", "Select the action to set a breakpoint on first."));
                return;
            }
            bool on = false;
            foreach (int i in rows) if (!cur.Events[i].Breakpoint) { on = true; break; }
            foreach (int i in rows) cur.Events[i].Breakpoint = on;
            list.Invalidate();
            SetStatus(on
                ? L.Fmt("已在 {0} 個動作設中斷點：播放到那裡會先停下來（{1} 單步、{2} 繼續）。中斷點不存檔。", "Breakpoint set on {0} actions: playback stops there ({1} step, {2} continue). Breakpoints are not saved.",
                    rows.Count, HotkeyUtil.Text(hkStep), HotkeyUtil.Text(hkPause))
                : L.Fmt("已取消 {0} 個中斷點。", "Removed {0} breakpoints.", rows.Count));
        }

        void ClearBreakpoints()
        {
            int n = 0;
            foreach (MacroEvent e in cur.Events) if (e.Breakpoint) { e.Breakpoint = false; n++; }
            list.Invalidate();
            SetStatus(L.Fmt("已清除 {0} 個中斷點。", "Cleared {0} breakpoints.", n));
        }

        // 暫停 / 繼續播放（熱鍵、工具列、選單、系統匣共用）
        void TogglePause()
        {
            if (recording) { ToggleRecordPause(); return; }      // 錄製中：暫停 / 繼續錄製（輸入密碼時不想錄下來）
            Player pl = player;
            if (!playing || pl == null) return;
            bool paused = pl.TogglePause();
            string label = playSlot != null ? playSlot.Label() : "";
            string msg = paused
                ? L.Fmt("{0} 已暫停。按 {1} 繼續、按 {2} 停止。", "{0} paused. Press {1} to continue, {2} to stop.",
                    label, HotkeyUtil.Text(hkPause), HotkeyUtil.Text(hkStop))
                : L.Fmt("{0} 3 秒後繼續播放（按 {1} 再暫停）。", "{0} continues in 3 s ({1} to pause again).",
                    label, HotkeyUtil.Text(hkPause));
            SetStatus(msg);
            // 視窗縮小或在系統匣時也看得到：右下角提示 + 系統匣圖示變橘色
            ShowPlayTip(3000, paused ? L.T("暫停", "Paused") : L.T("繼續播放", "Continuing"), msg, ToolTipIcon.Info, null);
            UpdateUi();
        }

        void StopAll()
        {
            if (CancelAutoRun(L.T("已取消啟動時自動執行。", "Startup auto-run cancelled."))) return;   // 定時執行的倒數會換成對應的訊息
            if (recording) StopRecording();
            if (playing)
            {
                if (player != null) player.Stop();
                SetStatus(L.T("正在停止…", "Stopping…"));
            }
        }
    }
}
