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
    // 主視窗：啟動時自動執行、系統匣、設定檔與版面
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        // ---------------- 啟動時自動執行第 12 格 ----------------

        void StartAutoRunCountdown()
        {
            MacroSlot s = slots[AutoRunSlot - 1];
            if (s.IsEmpty) return;

            // 啟動時按住 Shift：跳過自動執行（啟動巨集出問題時的逃生口）
            if (Native.IsKeyDown(Native.VK_SHIFT))
            {
                SetStatus(L.Fmt("按住 Shift 啟動，已跳過自動執行 {0}。", "Started with Shift held: skipped auto-run of {0}.", s.Label()));
                return;
            }

            StartCountdown(AutoRunSlot, null);
        }

        // 倒數中的是哪一格、是不是定時執行（null = 啟動時自動執行）
        int countdownSlot = AutoRunSlot;
        ScheduleEntry countdownSchedule;

        // 自動執行前倒數 5 秒：啟動時自動執行與定時執行共用，倒數中按停止鍵取消
        void StartCountdown(int slotNo, ScheduleEntry sch)
        {
            CancelAutoRun(null);
            countdownSlot = slotNo;
            countdownSchedule = sch;
            autoRunLeft = AutoRunDelaySec;
            autoRunTimer = new System.Windows.Forms.Timer();
            autoRunTimer.Interval = 1000;
            autoRunTimer.Tick += AutoRunTimer_Tick;
            ShowAutoRunStatus();
            autoRunTimer.Start();
            if (sch != null && tray != null)
                ShowTip(4000, L.T("按鍵精靈", "Macro Recorder"),
                    L.Fmt("{0} 秒後定時執行 {1}（{2}）。按 {3} 取消。", "Scheduled run of {1} ({2}) in {0} s. Press {3} to cancel.",
                        autoRunLeft, slots[slotNo - 1].Label(), sch.Describe(), HotkeyUtil.Text(hkStop)),
                    ToolTipIcon.Info, null);
        }

        void ShowAutoRunStatus()
        {
            string label = slots[countdownSlot - 1].Label();
            if (countdownSchedule != null)
                SetStatus(L.Fmt("{0} 秒後定時執行 {1}…（按 {2} 取消）", "Scheduled run of {1} in {0} s… ({2} to cancel)",
                    autoRunLeft, label, HotkeyUtil.Text(hkStop)));
            else
                SetStatus(L.Fmt("{0} 秒後自動執行 {1}…（按 {2} 取消）", "Running {1} in {0} s… ({2} to cancel)",
                    autoRunLeft, label, HotkeyUtil.Text(hkStop)));
        }

        void AutoRunTimer_Tick(object sender, EventArgs e)
        {
            autoRunLeft--;
            if (autoRunLeft > 0)
            {
                ShowAutoRunStatus();
                return;
            }
            ScheduleEntry sch = countdownSchedule;
            countdownSchedule = null;          // 倒數完成，不算取消
            CancelAutoRun(null);

            MacroSlot s = slots[countdownSlot - 1];
            if (recording || playing || modalDepth > 0 || s.IsEmpty)
            {
                if (sch != null)
                    ScheduleNote(L.Fmt("定時執行 {0}：倒數完時程式正在忙，這一次略過。", "Scheduled run of {0}: busy when the countdown ended, skipped.", s.Label()));
                else
                    SetStatus(L.T("忙碌中，已略過啟動時自動執行。", "Busy, so the startup auto-run was skipped."));
                return;
            }
            if (sch != null)
                playLog.Write(L.Fmt("定時執行：{0}（{1}）", "Scheduled run: {0} ({1})", s.Label(), sch.Describe()));
            // 沒有人在看：不停在中斷點，免得一直停著
            unattendedStart = true;
            try { StartPlayback(s); }
            finally { unattendedStart = false; }
        }

        // 取消倒數；原本有在倒數就傳回 true
        bool CancelAutoRun(string message)
        {
            if (autoRunTimer == null) return false;
            autoRunTimer.Stop();
            autoRunTimer.Dispose();
            autoRunTimer = null;
            if (countdownSchedule != null)
            {
                // 定時執行在倒數中被取消（按停止鍵，或手動開始錄製 / 播放）
                playLog.Write(L.Fmt("定時執行 {0}（{1}）：倒數中取消。", "Scheduled run of {0} ({1}): cancelled during the countdown.",
                    slots[countdownSlot - 1].Label(), countdownSchedule.Describe()));
                countdownSchedule = null;
                if (message != null) message = L.T("已取消這次定時執行。", "This scheduled run was cancelled.");
            }
            if (message != null) SetStatus(message);
            return true;
        }

        bool closingNow;
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (closingNow) { e.Cancel = true; return; }
            closingNow = true;
            try { CloseForm(e); }
            finally { closingNow = false; }
        }

        void CloseForm(FormClosingEventArgs e)
        {
            CommitPendingEdit();
            if (e.CloseReason == CloseReason.UserClosing)
            {
                // 按 X：收進系統匣，程式繼續在背景執行
                if (!reallyExit && chkTray.Checked)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
            }

            // 真的要結束：錄到一半的先收尾（補上視窗的程式名稱、標記未存檔），才不會漏掉、也不會把下面對話框的操作錄進去
            if (recording) StopRecording();

            if (e.CloseReason == CloseReason.UserClosing)
            {
                List<string> unsaved = new List<string>();
                foreach (MacroSlot s in slots)
                    if (s.Dirty && !s.IsEmpty) unsaved.Add(s.Label());
                if (unsaved.Count > 0)
                {
                    ShowFromTray();
                    DialogResult r = Ask(L.T("下列巨集有修改尚未存檔：\n\n", "These macros have unsaved changes:\n\n") + string.Join("\n", unsaved.ToArray())
                        + L.T("\n\n確定要結束嗎？（未存檔的修改會遺失）", "\n\nExit anyway? (Unsaved changes will be lost.)"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes)
                    {
                        reallyExit = false;
                        e.Cancel = true;
                        return;
                    }
                }
            }

            SaveConfig();
            // 使用者自己結束：要存的都已經存了（或選擇不存），備份可以刪掉。
            // Windows 關機等其他原因：先備份起來，下次開啟時詢問要不要還原
            if (e.CloseReason == CloseReason.UserClosing) Recovery.DeleteAll(recoveryDir);
            else Autosave(true);
            if (tray != null)
            {
                tray.Visible = false;
                tray.Dispose();
                tray = null;
            }
            CancelAutoRun(null);
            // 先卸載掛鉤再等播放執行緒：掛鉤在本執行緒上，下面的 Join 期間它送按鍵時 Windows 會等掛鉤回應，整個桌面卡住
            if (uiTimer != null) uiTimer.Stop();
            RemoveMouseHook();
            if (kbHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(kbHook);
                kbHook = IntPtr.Zero;
            }
            if (player != null) player.Stop();
            if (playThread != null && playThread.IsAlive && !playThread.Join(3000))
            {
                // 播放執行緒來不及收尾（不應該發生）：替它放開滑鼠鍵和修飾鍵，免得結束後卡住
                Native.ReleaseStuckInput();
            }
            SavePendingCounters();      // 播放中結束程式：播放執行緒收尾後，來不及由 Ui(...) 存的計數在這裡存
            playLog.Close();
            base.OnFormClosing(e);
        }

        // 從背景執行緒安全地呼叫 UI
        void Ui(MethodInvoker action)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(action);
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        void RestoreWindow()
        {
            ShowFromTray();
        }

        // ---------------- 系統匣 ----------------

        void BuildTray()
        {
            iconIdle = MakeIcon(Color.FromArgb(37, 99, 175));      // 藍：待命
            iconRecord = MakeIcon(Color.FromArgb(200, 40, 40));    // 紅：錄製中
            iconPlay = MakeIcon(Color.FromArgb(30, 140, 60));      // 綠：播放中
            iconPause = MakeIcon(Color.FromArgb(230, 150, 0));     // 橘：暫停中
            Icon = AppIcon() ?? iconIdle;      // 視窗、工作列用程式圖示；系統匣用會變色的狀態圖示

            tray = new NotifyIcon();
            tray.Icon = iconIdle;
            tray.Text = L.T("按鍵精靈", "Macro Recorder");
            tray.ContextMenuStrip = new ContextMenuStrip();
            tray.ContextMenuStrip.Opening += TrayMenu_Opening;
            tray.MouseDoubleClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ShowFromTray();
            };
            // 按一下通知：做通知指定的事（例如開啟播放紀錄），沒有指定就開啟視窗
            tray.BalloonTipClicked += delegate
            {
                MethodInvoker a = tipClick;
                tipClick = null;
                if (a != null) a();
                else ShowFromTray();
            };
            tray.Visible = true;
        }

        MethodInvoker tipClick;     // 目前這則通知被按下時要做的事
        Font trayBold;

        // 右下角通知（Windows 10 / 11 會顯示成通知卡片，也會留在通知中心）
        // 播放中的提示（暫停、中斷點、提醒）：主視窗開著（沒有縮小）時，狀態列就看得到，不另外跳出
        void ShowPlayTip(int ms, string title, string text, ToolTipIcon icon, MethodInvoker onClick, bool force = false)
        {
            // 狀態列看得到才不另外跳。force（一定要讓使用者知道的提醒）：視窗開著但被別的視窗蓋住時，狀態列也看不到，還是要跳
            if (Visible && WindowState != FormWindowState.Minimized && Opacity > 0 && (!force || Form.ActiveForm == this)) return;
            ShowTip(ms, title, text, icon, onClick, force);
        }

        // 安靜模式：一般通知都不跳（播完、暫停、中斷點、定時執行倒數、提醒…），內容照樣寫在狀態列和播放紀錄裡；
        // 播放出錯的通知照樣跳（按一下開啟播放紀錄）
        // force = true：安靜模式也跳（系統管理員程式的提醒）
        void ShowTip(int ms, string title, string text, ToolTipIcon icon, MethodInvoker onClick, bool force = false)
        {
            if (tray == null) return;
            if (chkQuiet.Checked && icon != ToolTipIcon.Error && !force) return;
            tipClick = onClick;
            tray.ShowBalloonTip(ms, PlayNotice.Cut(title, PlayNotice.MaxTitle), PlayNotice.Cut(text, PlayNotice.MaxText), icon);
        }

        // 選單每次打開時重建，才能列出目前載入的巨集
        void TrayMenu_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ContextMenuStrip m = tray.ContextMenuStrip;
            List<ToolStripItem> oldItems = new List<ToolStripItem>();
            foreach (ToolStripItem it in m.Items) oldItems.Add(it);
            m.Items.Clear();
            foreach (ToolStripItem it in oldItems) it.Dispose();

            ToolStripMenuItem show = new ToolStripMenuItem(L.T("顯示視窗", "Show window"), null, delegate { ShowFromTray(); });
            if (trayBold == null) trayBold = new Font(show.Font, FontStyle.Bold);
            show.Font = trayBold;
            m.Items.Add(show);
            m.Items.Add(new ToolStripSeparator());

            bool any = false;
            foreach (MacroSlot s in slots)
            {
                if (s.IsEmpty) continue;
                any = true;
                MacroSlot target = s;
                ToolStripMenuItem item = new ToolStripMenuItem(
                    L.T("播放 ", "Play ") + s.Label() + L.T("　(", "  (") + s.Hotkey() + ")", null,
                    delegate { StartPlayback(target); });
                item.Enabled = !recording && !playing && modalDepth == 0;
                if (playing && s == playSlot) item.Checked = true;
                m.Items.Add(item);
            }
            if (!any)
            {
                ToolStripMenuItem none = new ToolStripMenuItem(L.T("（沒有載入巨集）", "(no macros loaded)"));
                none.Enabled = false;
                m.Items.Add(none);
            }

            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem sch = new ToolStripMenuItem(L.T("定時執行…", "Scheduled runs…"), null, delegate { ShowFromTray(); EditSchedules(); });
            sch.Enabled = !recording && modalDepth == 0;
            m.Items.Add(sch);
            ToolStripMenuItem pause = new ToolStripMenuItem(L.T("暫停定時執行", "Pause scheduled runs"), null, delegate { SetSchedulePaused(!schedulePaused); });
            pause.Checked = schedulePaused;
            pause.Enabled = schedules.Count > 0;
            m.Items.Add(pause);
            ToolStripMenuItem quiet = new ToolStripMenuItem(L.T("安靜模式（只通知出錯）", "Quiet mode (errors only)"), null, delegate { chkQuiet.Checked = !chkQuiet.Checked; });
            quiet.Checked = chkQuiet.Checked;
            m.Items.Add(quiet);
            m.Items.Add(new ToolStripSeparator());

            if (playing || recording)
            {
                bool paused = recording ? recPaused : player != null && player.Paused;
                m.Items.Add(new ToolStripMenuItem(string.Format(paused ? L.T("繼續 ({0})", "Continue ({0})") : L.T("暫停 ({0})", "Pause ({0})"),
                    HotkeyUtil.Text(hkPause)), null, delegate { TogglePause(); }));
            }
            ToolStripMenuItem stop = new ToolStripMenuItem(L.Fmt("停止 ({0})", "Stop ({0})", HotkeyUtil.Text(hkStop)), null, delegate { StopAll(); });
            stop.Enabled = recording || playing || autoRunTimer != null;
            m.Items.Add(stop);
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem exit = new ToolStripMenuItem(L.T("結束", "Exit"), null, delegate { ExitApp(); });
            exit.Enabled = modalDepth == 0;      // 有對話框開著時先處理完
            m.Items.Add(exit);
            e.Cancel = false;
        }

        void UpdateTray()
        {
            if (tray == null) return;
            bool paused = playing && player != null && player.Paused;
            Icon want = recording ? (recPaused ? iconPause : iconRecord) : paused ? iconPause : playing ? iconPlay : iconIdle;
            if (tray.Icon != want) tray.Icon = want;

            string text = L.T("按鍵精靈", "Macro Recorder") + AdminSuffix() + (chkQuiet.Checked ? L.T("（安靜）", " (quiet)") : "");
            if (recording) text += (recPaused ? L.T(" - 錄製暫停中 ", " - recording paused ") : L.T(" - 錄製中 ", " - recording ")) + recSlot.Label();
            else if (paused && playSlot != null) text += L.T(" - 暫停中 ", " - paused ") + playSlot.Label();
            else if (playing && playSlot != null) text += L.T(" - 播放中 ", " - playing ") + playSlot.Label();
            if (text.Length > 63) text = text.Substring(0, 63);   // 系統匣提示最多 63 字
            if (tray.Text != text) tray.Text = text;
        }

        void HideToTray()
        {
            Hide();
            if (!trayTipShown && tray != null)
            {
                trayTipShown = true;
                ShowTip(3000, L.T("按鍵精靈", "Macro Recorder"),
                    L.T("程式仍在背景執行，熱鍵照常有效。\n按兩下這個圖示可開啟視窗；要結束請在圖示上按右鍵。", "Still running in the background; hotkeys keep working.\nDouble-click this icon to open the window. Right-click it to exit."),
                    ToolTipIcon.Info, null);
            }
        }

        void ShowFromTray()
        {
            Opacity = 1;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = lastNonMinState;
            Activate();
        }

        bool minimizedByUs;

        // 「錄製 / 播放時縮小視窗」：只在視窗本來開著時縮小，結束後也只還原自己縮小的
        void MinimizeForWork()
        {
            if (chkMinimize.Checked && Visible && WindowState != FormWindowState.Minimized)
            {
                minimizedByUs = true;
                WindowState = FormWindowState.Minimized;
            }
        }

        void RestoreAfterWork()
        {
            if (!minimizedByUs) return;
            minimizedByUs = false;
            RestoreWindow();
        }

        void ExitApp()
        {
            reallyExit = true;
            Close();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            // 最大化 / 還原（按標題列按鈕不會觸發 ResizeEnd）
            if (WindowState != FormWindowState.Minimized && WindowState != lastNonMinState)
            {
                lastNonMinState = WindowState;
                SaveConfig();
            }
            if (WindowState == FormWindowState.Minimized && chkTray != null && chkTray.Checked && Visible)
                HideToTray();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplySplitterLayout();
            if (chkStartHidden.Checked)
            {
                Hide();
                Opacity = 1;
                trayTipShown = true;
                string msg = autoRunTimer != null
                    ? L.Fmt("已在背景執行。{0} 秒後自動執行 {1}（按 {2} 取消）。", "Running in the background. {1} starts in {0} s ({2} to cancel).",
                        autoRunLeft, slots[AutoRunSlot - 1].Label(), HotkeyUtil.Text(hkStop))
                    : L.T("已在背景執行，熱鍵照常有效。按兩下圖示可開啟視窗。", "Running in the background; hotkeys work. Double-click the icon to open the window.");
                ShowTip(3000, L.T("按鍵精靈", "Macro Recorder"), msg, ToolTipIcon.Info, null);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr hIcon);

        // 畫一個鍵帽樣式的圖示。GetHicon 建立的 HICON 不會被 Icon 物件釋放：
        // 複製一份由 Icon 自己管理的，原本的 HICON 馬上釋放
        // 程式圖示（app.ico 編進 .exe 的資源，包含 16～256 各種大小）；讀不到傳回 null
        static Icon AppIcon()
        {
            try
            {
                using (System.IO.Stream s = typeof(MainForm).Assembly.GetManifestResourceStream("MacroRecorder.app.ico"))
                    return s != null ? new Icon(s) : null;
            }
            catch
            {
                return null;
            }
        }

        static Icon MakeIcon(Color color)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (System.Drawing.Drawing2D.GraphicsPath path = new System.Drawing.Drawing2D.GraphicsPath())
                using (Brush fill = new SolidBrush(color))
                using (Font f = new Font("Arial", 17F, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    int r = 8;
                    Rectangle rc = new Rectangle(1, 1, 29, 29);
                    path.AddArc(rc.X, rc.Y, r, r, 180, 90);
                    path.AddArc(rc.Right - r, rc.Y, r, r, 270, 90);
                    path.AddArc(rc.Right - r, rc.Bottom - r, r, r, 0, 90);
                    path.AddArc(rc.X, rc.Bottom - r, r, r, 90, 90);
                    path.CloseFigure();
                    g.FillPath(fill, path);
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("M", f, Brushes.White, new RectangleF(0, 1, 32, 32), sf);
                }
                IntPtr h = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h))
                        return (Icon)tmp.Clone();
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
        }

        DialogResult ShowModal(Form dlg)
        {
            modalDepth++;
            try { return dlg.ShowDialog(this); }
            finally { modalDepth--; }
        }

        DialogResult ShowModalDialog(CommonDialog dlg)
        {
            modalDepth++;
            try { return dlg.ShowDialog(this); }
            finally { modalDepth--; }
        }

        DialogResult ShowModalDialog(Form dlg)
        {
            modalDepth++;
            try { return dlg.ShowDialog(this); }
            finally { modalDepth--; }
        }

        DialogResult Ask(string text, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            modalDepth++;
            try { return MessageBox.Show(this, text, L.T("按鍵精靈", "Macro Recorder"), buttons, icon); }
            finally { modalDepth--; }
        }

        // ---------------- 自動備份與還原 ----------------

        readonly string recoveryDir = Recovery.DefaultDir();
        readonly Dictionary<int, string> lastAutosave = new Dictionary<int, string>();   // 每一格上次備份的內容

        // force = true：不管內容有沒有變都寫（當機、關機時）
        void Autosave(bool force)
        {
            lock (lastAutosave)      // 當機時背景執行緒也會呼叫
            foreach (MacroSlot s in slots)
            {
                if (!s.Dirty || s.IsEmpty)
                {
                    // 已經存檔（或清空）了：備份不再需要
                    if (lastAutosave.Remove(s.Number)) Recovery.Delete(recoveryDir, s.Number);
                    continue;
                }
                try
                {
                    string text = s.ToText();
                    string last;
                    if (!force && lastAutosave.TryGetValue(s.Number, out last) && last == text) continue;
                    Recovery.Write(recoveryDir, s, text);
                    lastAutosave[s.Number] = text;
                }
                catch { }
            }
        }

        // 啟動時救回了只剩 .tmp 的檔案：寫進紀錄、顯示在狀態列，也跳一次提示（縮在系統匣時看得到）
        void ReportRecoveredFiles()
        {
            List<string> names;
            lock (AppPaths.Recovered)
            {
                names = new List<string>(AppPaths.Recovered);
                AppPaths.Recovered.Clear();
            }
            if (names.Count == 0) return;
            foreach (string n in names)
                playLog.Write(L.T("上次存檔沒有完成（可能是斷電或拔掉隨身碟），已從暫存檔救回：", "The last save did not finish (power loss or USB removed?); recovered from the temporary file: ") + n);
            List<string> shortNames = new List<string>();
            foreach (string n in names) shortNames.Add(Path.GetFileName(n));
            string msg = L.T("上次存檔沒有完成，已從暫存檔救回：", "The last save did not finish; recovered from the temporary file: ") + string.Join(L.T("、", ", "), shortNames.ToArray());
            SetStatus(msg);
            ShowTip(8000, L.T("按鍵精靈", "Macro Recorder"), msg, ToolTipIcon.Warning, null);
        }

        // 存檔、換掉或清空這一格之後：舊的自動備份立刻刪掉，不然當機還原會用舊版蓋掉新版
        void ClearRecovery(MacroSlot s)
        {
            lock (lastAutosave)
            {
                lastAutosave.Remove(s.Number);
                Recovery.Delete(recoveryDir, s.Number);
            }
        }

        internal void EmergencyAutosave()
        {
            try { Autosave(true); }
            catch { }
        }

        // 當機處理（背景執行緒）：要求播放停止，最多等 1 秒讓它自己放開按著的鍵
        internal void StopPlaybackForCrash()
        {
            Player p = player;
            Thread t = playThread;
            if (p != null) p.Stop();
            if (t != null && t != Thread.CurrentThread && t.IsAlive) t.Join(1000);
        }

        // 啟動時：上次沒有正常結束，留下了備份
        void CheckRecovery()
        {
            List<RecoveryEntry> found = Recovery.Find(recoveryDir);
            if (found.Count == 0) return;

            List<string> lines = new List<string>();
            foreach (RecoveryEntry e in found)
            {
                string name = e.OriginalFile != "" ? Path.GetFileName(e.OriginalFile) : L.T("（未存檔）", "(not saved)");
                lines.Add(string.Format("#{0}  {1}  ({2})", e.Slot, name, e.SavedAt));
            }
            DialogResult r = Ask(L.Fmt(
                "上次程式沒有正常結束，找到下列還沒存檔的巨集：\n\n{0}\n\n要還原嗎？\n（是 = 還原，記得之後存檔；否 = 放棄這些備份）",
                "The program did not close normally last time. These unsaved macros were found:\n\n{0}\n\nRestore them?\n(Yes = restore, remember to save afterwards; No = discard the backups)",
                string.Join("\n", lines.ToArray())), MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes)
            {
                Recovery.DeleteAll(recoveryDir);
                return;
            }

            List<string> problems = new List<string>();
            int restored = 0;
            foreach (RecoveryEntry e in found)
            {
                MacroSlot s = slots[e.Slot - 1];
                string err;
                if (Recovery.Restore(s, e, out err))
                {
                    restored++;
                    lastAutosave[s.Number] = s.ToText();   // 備份檔留著，直到存檔為止
                }
                else
                {
                    problems.Add("#" + e.Slot + ": " + err);
                }
            }
            if (problems.Count > 0)
                Ask(L.T("下列備份無法還原：\n\n", "These backups could not be restored:\n\n") + string.Join("\n", problems.ToArray()),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetStatus(L.Fmt("已還原 {0} 個巨集，記得存檔。", "Restored {0} macros. Remember to save them.", restored));
        }

        // ---------------- 設定檔：勾選框設定與每一格載入的檔案 ----------------
        // 優先存在程式旁邊；那裡不能寫入時改存到 %AppData%\MacroRecorder

        static string AppDataConfigPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MacroRecorder");
            return Path.Combine(dir, SlotConfigName);
        }

        static string LocalConfigPath()
        {
            return Path.Combine(Application.StartupPath, SlotConfigName);
        }

        bool Option(string name, bool defaultValue)
        {
            string v;
            if (!options.TryGetValue(name, out v)) return defaultValue;
            return v == "1";
        }

        string OptionText(string name)
        {
            string v;
            return options.TryGetValue(name, out v) ? v : "";
        }

        static int[] ParseInts(string text)
        {
            if (text == "") return new int[0];
            string[] parts = text.Split(',');
            int[] r = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out r[i]))
                    return new int[0];
            }
            return r;
        }

        static string ColumnWidths(ListView lv)
        {
            string[] w = new string[lv.Columns.Count];
            for (int i = 0; i < w.Length; i++) w[i] = lv.Columns[i].Width.ToString(CultureInfo.InvariantCulture);
            return string.Join(",", w);
        }

        static void ApplyColumnWidths(ListView lv, string text)
        {
            int[] w = ParseInts(text);
            for (int i = 0; i < w.Length && i < lv.Columns.Count; i++)
                lv.Columns[i].Width = Math.Max(20, w[i]);
        }

        // 標題列至少有一段在某個螢幕裡，才算看得到（避免外接螢幕拔掉後視窗跑到畫面外）
        static bool IsOnScreen(Rectangle r)
        {
            Rectangle title = new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 80), 30);
            int need = Math.Min(80, title.Width);
            foreach (Screen sc in Screen.AllScreens)
            {
                Rectangle i = Rectangle.Intersect(sc.WorkingArea, title);
                if (i.Width >= need && i.Height >= 10) return true;
            }
            return false;
        }

        void ApplyWindowLayout()
        {
            int[] b = ParseInts(OptionText("bounds"));
            if (b.Length == 4)
            {
                Rectangle r = new Rectangle(b[0], b[1],
                    Math.Max(b[2], MinimumSize.Width), Math.Max(b[3], MinimumSize.Height));
                if (IsOnScreen(r))
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = r;
                }
            }
            if (OptionText("max") == "1")
            {
                lastNonMinState = FormWindowState.Maximized;
                WindowState = FormWindowState.Maximized;
            }
            ApplyColumnWidths(slotList, OptionText("colsSlots"));
            ApplyColumnWidths(list, OptionText("colsList"));
        }

        // 視窗顯示後（最大化已生效）才設分隔線，才不會被當時的寬度限制住
        void ApplySplitterLayout()
        {
            int d;
            if (!int.TryParse(OptionText("split"), out d)) return;
            int max = split.Width - split.Panel2MinSize - split.SplitterWidth;
            d = Math.Max(split.Panel1MinSize, Math.Min(d, max));
            try { split.SplitterDistance = d; }
            catch { }
        }

        // 為了少改呼叫的地方，保留原本的名稱
        void SaveSlotConfig()
        {
            SaveConfig();
        }

        void SaveConfig()
        {
            if (!configReady) return;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(L.T("# 按鍵精靈設定", "# Macro Recorder settings"));
            sb.AppendLine("opt\tmoves\t" + (chkMoves.Checked ? "1" : "0"));
            sb.AppendLine("opt\trelative\t" + (chkRelative.Checked ? "1" : "0"));
            sb.AppendLine("opt\tminimize\t" + (chkMinimize.Checked ? "1" : "0"));
            sb.AppendLine("opt\ttopmost\t" + (chkTopMost.Checked ? "1" : "0"));
            sb.AppendLine("opt\ttray\t" + (chkTray.Checked ? "1" : "0"));
            sb.AppendLine("opt\tstartHidden\t" + (chkStartHidden.Checked ? "1" : "0"));
            sb.AppendLine("opt\tnotifyDone\t" + (chkNotify.Checked ? "1" : "0"));
            sb.AppendLine("opt\tlockPause\t" + (chkLockPause.Checked ? "1" : "0"));
            sb.AppendLine("opt\tquiet\t" + (chkQuiet.Checked ? "1" : "0"));
            sb.AppendLine("opt\tlogVerbose\t" + (logVerbose ? "1" : "0"));
            sb.AppendLine("opt\tschPaused\t" + (schedulePaused ? "1" : "0"));
            sb.AppendLine("opt\tlang\t" + (langChoice == 1 ? "zh" : langChoice == 2 ? "en" : ""));
            sb.AppendLine("opt\thkRecord\t" + ((int)hkRecord).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("opt\thkPlay\t" + ((int)hkPlay).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("opt\thkStop\t" + ((int)hkStop).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("opt\thkPause\t" + ((int)hkPause).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("opt\thkStep\t" + ((int)hkStep).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("opt\thkBreak\t" + ((int)hkBreak).ToString(CultureInfo.InvariantCulture));
            // 視窗版面（實體像素）。最大化或縮小時，記的是還原後的位置與大小
            Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (b.Width > 0 && b.Height > 0)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "opt\tbounds\t{0},{1},{2},{3}", b.X, b.Y, b.Width, b.Height));
            sb.AppendLine("opt\tmax\t" + (lastNonMinState == FormWindowState.Maximized ? "1" : "0"));
            sb.AppendLine("opt\tsplit\t" + split.SplitterDistance.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("opt\tcolsSlots\t" + ColumnWidths(slotList));
            sb.AppendLine("opt\tcolsList\t" + ColumnWidths(list));
            sb.AppendLine(L.T("# 定時執行：sch 啟用 格 種類 時間 星期 日期時間 間隔秒數 時段開始 時段結束",
                              "# Schedules: sch enabled slot kind time days datetime intervalSec windowStart windowEnd"));
            foreach (ScheduleEntry se in schedules) sb.AppendLine(se.ToLine());
            sb.AppendLine(L.T("# 每一格載入的巨集檔", "# Macro file loaded in each slot"));
            foreach (MacroSlot s in slots)
            {
                string f = s.File != "" ? s.File : s.MissingFile;
                if (f != "") sb.AppendLine(s.Number + "\t" + AppPaths.ToStored(f));   // 程式資料夾裡的檔案記相對路徑
            }
            string text = sb.ToString();

            try
            {
                AppPaths.WriteAllTextSafe(LocalConfigPath(), text);
                return;
            }
            catch { }
            try
            {
                string p = AppDataConfigPath();
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                AppPaths.WriteAllTextSafe(p, text);
            }
            catch (Exception ex)
            {
                SetStatus(L.T("無法儲存設定：", "Could not save settings: ") + ex.Message);
            }
        }

        // 只讀檔，不動介面（在建構函式裡呼叫）
        // 設定檔的一行「opt<Tab>名稱<Tab>值」。用原本的行來切（不先 Trim）：值是空的時候（例如 lang 自動）
        // 結尾的 Tab 也要保留，讀回來才是 ""，不會被當成沒有這個設定
        internal static bool ParseOption(string raw, out string key, out string value)
        {
            key = "";
            value = "";
            if (raw == null) return false;
            string[] o = raw.TrimEnd('\r', '\n').Split('\t');
            if (o.Length < 2 || o[0].Trim() != "opt" || o[1].Trim() == "") return false;
            key = o[1].Trim();
            value = o.Length >= 3 ? o[2].Trim() : "";
            return true;
        }

        void ReadConfig()
        {
            // 上次存檔斷電只剩 .tmp 的檔案先救回來（程式資料夾、Macros、備份、AppData 的設定）
            AppPaths.RecoverFolder(AppPaths.BaseDir);
            AppPaths.RecoverFolder(Path.Combine(AppPaths.BaseDir, "Macros"));
            AppPaths.RecoverFolder(recoveryDir);
            AppPaths.RecoverFolder(Path.GetDirectoryName(AppDataConfigPath()));
            string path = LocalConfigPath();
            string alt = AppDataConfigPath();
            if (!AppPaths.FileExists(path)) path = alt;
            // 程式資料夾不能寫入時設定存在 AppData：兩邊都有的話用比較新的那一個（不然永遠讀到唯讀資料夾裡的舊檔）
            else if (AppPaths.FileExists(alt) && File.GetLastWriteTimeUtc(alt) > File.GetLastWriteTimeUtc(path)) path = alt;
            if (!AppPaths.FileExists(path)) return;

            try
            {
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line == "" || line.StartsWith("#")) continue;
                    if (raw.StartsWith("sch\t"))
                    {
                        // 用 raw：最後幾欄可能是空的，Trim 會把結尾的 Tab 去掉
                        ScheduleEntry se = ScheduleEntry.FromLine(raw.TrimEnd('\r', '\n'));
                        if (se != null) schedules.Add(se);
                        continue;
                    }
                    if (line.StartsWith("opt\t"))
                    {
                        string key, value;
                        if (ParseOption(raw, out key, out value)) options[key] = value;
                        continue;
                    }
                    string[] p = line.Split(new char[] { '\t' }, 2);
                    int n;
                    if (p.Length < 2 || !int.TryParse(p[0], out n) || n < 1 || n > SlotCount) continue;
                    configSlots.Add(new KeyValuePair<int, string>(n, p[1]));
                }
            }
            catch { }
        }

        void LoadSlotsFromConfig()
        {
            int loaded = 0;
            List<string> problems = new List<string>();
            foreach (KeyValuePair<int, string> kv in configSlots)
            {
                MacroSlot s = slots[kv.Key - 1];
                string file = AppPaths.FromStored(kv.Value);
                if (!AppPaths.FileExists(file))
                {
                    s.MissingFile = file;
                    problems.Add(L.Fmt("#{0} 找不到 {1}", "#{0} not found: {1}", kv.Key, file));
                    continue;
                }
                try
                {
                    s.Load(file);
                    loaded++;
                }
                catch (Exception ex)
                {
                    s.MissingFile = file;
                    problems.Add(L.Fmt("#{0} {1}：{2}", "#{0} {1}: {2}", kv.Key, Path.GetFileName(file), ex.Message));
                }
            }

            if (problems.Count > 0)
                SetStatus(L.Fmt("已載入 {0} 個巨集；有問題：{1}", "Loaded {0} macros; problems: {1}", loaded, string.Join(L.T("；", "; "), problems.ToArray())));
            else if (loaded > 0)
                SetStatus(L.Fmt("已載入 {0} 個巨集。Ctrl+Alt+F1~F12 播放對應的巨集。", "Loaded {0} macros. Ctrl+Alt+F1~F12 plays the matching macro.", loaded));
            ReportRecoveredFiles();
        }
    }
}
