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
    // 主視窗
    // ------------------------------------------------------------------

    public partial class MainForm : Form
    {
        // 錄製 / 播放 / 停止的熱鍵（可以在「熱鍵設定」裡改）
        Keys hkRecord = HotkeyUtil.DefaultRecord;
        Keys hkPlay = HotkeyUtil.DefaultPlay;
        Keys hkStop = HotkeyUtil.DefaultStop;
        Keys hkPause = HotkeyUtil.DefaultPause;
        Keys hkStep = HotkeyUtil.DefaultStep;
        Keys hkBreak = HotkeyUtil.DefaultBreakpoint;
        bool unattendedStart;      // 定時執行、啟動時自動執行：不停在中斷點
        bool capturingHotkeys;           // 熱鍵設定視窗開著時，掛鉤不攔截熱鍵，讓設定視窗收得到
        const int SlotCount = 12;
        const int MoveThrottleMs = 15;   // 滑鼠移動最多每 15ms 記一次，避免檔案過大
        const string SlotConfigName = "MacroRecorder.slots";
        const int AutoRunSlot = 12;       // 這一格的巨集在程式啟動時自動執行
        const int AutoRunDelaySec = 5;    // 自動執行前的倒數秒數

        // 巨集
        MacroSlot[] slots = new MacroSlot[SlotCount];
        MacroSlot cur;        // 目前選取的巨集（顯示、編輯、錄製都對它）
        MacroSlot recSlot;    // 正在錄製的巨集
        MacroSlot playSlot;   // 正在播放的巨集

        // 狀態
        bool recording;
        bool playing;
        bool recordMoves;
        bool recordRelative;
        bool loadingSettings;
        int modalDepth;                  // 有對話框開著時不處理熱鍵
        Player player;                   // 播放中的引擎（沒在播放時是 null）
        Thread playThread;
        Stopwatch recWatch = new Stopwatch();
        long lastEventMs;
        long lastMoveMs;
        int recStartCount;
        MacroSlot.Snapshot recSnapshot;   // 錄製前的狀態（有錄到東西才放進復原紀錄）
        bool recCleared;
        HashSet<int> heldHotkeys = new HashSet<int>();
        int heldStamp;             // heldHotkeys 最後一次有動靜的時間；放開時的 KeyUp 漏收（UAC、鎖定畫面…）時，過幾秒自動清掉，不會一直吃掉那個鍵
        Dictionary<int, MacroEvent> recDownKeys = new Dictionary<int, MacroEvent>();   // 錄製中按下、還沒放開的鍵（值：錄下來的按下動作；沒錄到是 null）
        HashSet<int> recDownMouse = new HashSet<int>();     // 錄製中按下、還沒放開的滑鼠鍵（有錄到按下的才算）：1 左、2 右、4 中、5 / 6 側鍵
        Dictionary<int, uint> recPendingPid = new Dictionary<int, uint>();   // 視窗編號 → 還沒查程式名稱的 pid
        int hookReinstalls;              // 錄製中滑鼠掛鉤失效、重新安裝的次數
        int lastMouseHookTick;           // 最後一次收到滑鼠掛鉤通知的時間（Environment.TickCount）
        Point lastCursor;
        int uiTicks;
        Dictionary<IntPtr, int> recWinCache = new Dictionary<IntPtr, int>();

        // 掛鉤（委派必須存成欄位，避免被 GC 回收）
        Native.HookProc kbProc;
        Native.HookProc msProc;
        IntPtr kbHook = IntPtr.Zero;
        IntPtr msHook = IntPtr.Zero;
        IntPtr myHandle = IntPtr.Zero;

        // 控制項
        Button btnRecord, btnPlay, btnPause, btnStep, btnStop;
        ContextMenuStrip insMenu;
        Button btnEdit, btnInsert, btnDelete, btnUndo, btnRedo, btnDisable, btnFind;
        FlowLayoutPanel settingsPanel;     // 左下：此巨集的設定
        ToolTip tips;
        int[] depthCache;      // 清單縮排（如果 / 迴圈 裡面的動作往右縮）
        NumericUpDown numLoops, numSpeed, numGap, numFindWait, numRandom, numJitter;
        CheckBox chkMoves, chkRelative, chkMinimize, chkTopMost, chkImeAuto, chkHumanMove, chkKeepCounters, chkBindForeground, chkMoveAway;
        Button btnResetCounters;
        int langChoice;            // 介面語言：0 自動、1 中文、2 English
        SplitContainer split;
        ListView slotList;
        ListView list;
        ToolStripStatusLabel lblStatus;
        System.Windows.Forms.Timer uiTimer;
        System.Windows.Forms.Timer autoRunTimer;
        int autoRunLeft;

        // 系統匣
        NotifyIcon tray;
        Icon iconIdle, iconRecord, iconPlay, iconPause;
        CheckBox chkTray, chkStartHidden, chkNotify, chkLockPause, chkQuiet;
        bool reallyExit;          // true = 真的要結束程式（不是收進系統匣）
        bool trayTipShown;

        // 設定檔內容（建構時讀入，OnLoad 時載入巨集）
        Dictionary<string, string> options = new Dictionary<string, string>();
        List<KeyValuePair<int, string>> configSlots = new List<KeyValuePair<int, string>>();
        bool configReady;         // 巨集載入完成前不寫設定檔，避免把設定洗掉
        FormWindowState lastNonMinState = FormWindowState.Normal;   // 縮小前是一般還是最大化

        internal static MainForm Instance;    // 當機處理時用來做緊急備份

        public MainForm()
        {
            Instance = this;
            for (int i = 0; i < SlotCount; i++)
            {
                slots[i] = new MacroSlot();
                slots[i].Number = i + 1;
            }
            cur = slots[0];

            ReadConfig();
            L.Apply(OptionText("lang"));      // 先決定介面語言，再建立介面
            LoadHotkeys();
            BuildUi();
            kbProc = KeyboardHookCallback;
            msProc = MouseHookCallback;

            // 啟動時直接縮到系統匣：先設成透明，OnShown 時再隱藏，避免視窗閃一下
            if (chkStartHidden.Checked) Opacity = 0;
        }

        // ---------------- 介面 ----------------

        void BuildUi()
        {
            Text = L.T("按鍵精靈 v", "Macro Recorder v") + Program.Version + AdminSuffix();
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = L.UiFont();
            ClientSize = new Size(1000, 580);
            MinimumSize = new Size(760, 420);
            StartPosition = FormStartPosition.CenterScreen;

            // ---- 整個程式共用的選項：在選單「錄製 / 播放 / 工具 → 選項」裡改，這些勾選框只用來存放設定值（要在選單之前建立） ----
            chkMoves = NewCheck(L.T("記錄滑鼠移動軌跡", "Record mouse movement"), true);
            chkRelative = NewCheck(L.T("以視窗為基準記錄座標", "Record positions relative to windows"), true);
            chkMinimize = NewCheck(L.T("錄製 / 播放時縮小視窗", "Minimize while recording / playing"), false);
            chkTopMost = NewCheck(L.T("視窗置頂", "Always on top"), false);
            chkTray = NewCheck(L.T("關閉 / 縮小時收到系統匣", "Close / minimize to tray"), true);
            chkStartHidden = NewCheck(L.T("啟動時直接縮到系統匣", "Start in tray"), false);
            chkNotify = NewCheck(L.T("播完通知", "Notify when done"), true);
            chkLockPause = NewCheck(L.T("螢幕鎖定時暫停（解鎖後繼續）", "Pause while the screen is locked"), true);
            chkQuiet = NewCheck(L.T("安靜模式（只通知出錯）", "Quiet mode (notify errors only)"), false);
            string langPref = OptionText("lang");
            langChoice = langPref == "zh" ? 1 : langPref == "en" ? 2 : 0;

            // 套用上次的勾選，之後有變動就存起來
            chkMoves.Checked = Option("moves", chkMoves.Checked);
            chkRelative.Checked = Option("relative", chkRelative.Checked);
            chkMinimize.Checked = Option("minimize", chkMinimize.Checked);
            chkTopMost.Checked = Option("topmost", chkTopMost.Checked);
            chkTray.Checked = Option("tray", chkTray.Checked);
            chkStartHidden.Checked = Option("startHidden", chkStartHidden.Checked);
            chkNotify.Checked = Option("notifyDone", chkNotify.Checked);
            chkLockPause.Checked = Option("lockPause", chkLockPause.Checked);
            chkQuiet.Checked = Option("quiet", chkQuiet.Checked);
            chkQuiet.CheckedChanged += delegate { UpdateTray(); };
            TopMost = chkTopMost.Checked;
            chkTopMost.CheckedChanged += delegate { TopMost = chkTopMost.Checked; };
            foreach (CheckBox c in AppOptions())
                c.CheckedChanged += delegate { SaveConfig(); };

            // ---- 選單列：所有指令都在這裡（快捷鍵寫在項目旁邊） ----
            logVerbose = Option("logVerbose", false);
            MenuStrip menu = BuildMenus();
            tips = new ToolTip();

            // ---- 工具列：只放最常按的 ----
            FlowLayoutPanel bar = NewRow();
            btnRecord = NewButton("", delegate { ToggleRecording(); });
            btnPlay = NewButton("", delegate { StartPlayback(cur); });
            btnPause = NewButton("", delegate { TogglePause(); });
            btnStep = NewButton(L.T("⇥ 單步", "⇥ Step"), delegate { StepPlayback(); });
            btnStop = NewButton("", delegate { StopAll(); });
            btnEdit = NewButton(L.T("修改…", "Edit…"), delegate { EditSelected(); });
            btnInsert = NewButton(L.T("插入 ▾", "Insert ▾"), null);
            insMenu = new ContextMenuStrip();
            AddInsertItems(insMenu.Items);
            insMenu.Opening += delegate { RefreshMenuState(); };
            btnInsert.Click += delegate { insMenu.Show(btnInsert, new Point(0, btnInsert.Height)); };
            btnDelete = NewButton(L.T("刪除", "Delete"), delegate { DeleteSelected(); });
            btnUndo = NewButton(L.T("↶ 復原", "↶ Undo"), delegate { UndoStep(); });
            btnRedo = NewButton(L.T("↷ 重做", "↷ Redo"), delegate { RedoStep(); });
            btnDisable = NewButton(L.T("停用 / 啟用", "Disable / enable"), delegate { ToggleDisabled(); });
            btnFind = NewButton(L.T("搜尋…", "Find…"), delegate { ShowFind(); });
            bar.Controls.AddRange(new Control[] { btnRecord, btnPlay, btnPause, btnStep, btnStop, Sep(), btnEdit, btnInsert, btnDelete, Sep(),
                btnUndo, btnRedo, Sep(), btnDisable, btnFind });
            tips.SetToolTip(btnEdit, L.T("修改選取的動作（Enter、按兩下）；選好幾個可以一次改延遲", "Edit the selected action (Enter, double-click); select several to change their delay at once"));
            tips.SetToolTip(btnInsert, L.T("插入滑鼠、鍵盤、等待、註解、流程、找圖、計數、呼叫巨集（插在選取的那一行前面；選最後一行「加到最後」就加在最後面）", "Insert mouse, keyboard, wait, comment, flow, image, counter or macro call (before the selected row; select the last row, \"add at the end\", to append)"));
            tips.SetToolTip(btnDelete, L.T("刪除選取的動作（Delete）", "Delete the selected actions (Delete)"));
            tips.SetToolTip(btnUndo, "Ctrl+Z");
            tips.SetToolTip(btnRedo, "Ctrl+Y");
            tips.SetToolTip(btnDisable, L.T("停用的動作播放時跳過（Ctrl+D）", "Disabled actions are skipped during playback (Ctrl+D)"));
            tips.SetToolTip(btnFind, L.T("在動作清單裡搜尋（Ctrl+F；F3 下一個）", "Find in the action list (Ctrl+F; F3 next)"));

            // ---- 此巨集的設定（放在左邊巨集格下面；跟著巨集存在 .mcr 裡） ----
            numLoops = NewNumber(0, 999999, 1, 0, 1);
            numSpeed = NewNumber(0.1M, 10M, 1M, 1, 0.1M);
            numGap = NewNumber(0, 3600000, 0, 0, 100);
            numFindWait = NewNumber(0, 600, 5, 0, 1);
            numRandom = NewNumber(0, Player.MaxRandomPct, 0, 0, 5);
            numJitter = NewNumber(0, Player.MaxClickJitter, 0, 0, 1);
            chkHumanMove = NewCheck(L.T("滑鼠擬人移動", "Human-like mouse moves"), false);
            chkKeepCounters = NewCheck(L.T("計數跨次累積", "Keep counters between runs"), false);
            chkBindForeground = NewCheck(L.T("播放時綁定前景視窗", "Bind to the foreground window at play"), false);
            chkMoveAway = NewCheck(L.T("找圖前先移開滑鼠", "Move the mouse away before finding images"), false);
            btnResetCounters = NewButton(L.T("計數歸零…", "Reset counters…"), delegate { ResetCounters(); });
            chkImeAuto = NewCheck(L.T("播放時輸入法切成英數", "Switch IME to alphanumeric while playing"), true);
            settingsPanel = new FlowLayoutPanel();
            settingsPanel.Dock = DockStyle.Bottom;
            settingsPanel.AutoSize = true;
            settingsPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            settingsPanel.WrapContents = true;
            settingsPanel.Padding = new Padding(2, 0, 2, 4);
            settingsPanel.Controls.Add(Setting(L.T("重複", "Repeat"), numLoops, L.T("次", "times"),
                L.T("整個巨集播幾輪；0 = 一直重複", "How many rounds to play; 0 = forever")));
            settingsPanel.Controls.Add(Setting(L.T("速度", "Speed"), numSpeed, L.T("倍", "x"),
                L.T("延遲按倍率縮短或拉長；「等待」動作不受影響", "Delays are scaled by this factor; \"Wait\" actions are not")));
            settingsPanel.Controls.Add(Setting(L.T("每輪間隔", "Gap"), numGap, L.T("毫秒", "ms"),
                L.T("一輪播完到下一輪開始等多久", "Pause between rounds")));
            settingsPanel.Controls.Add(Setting(L.T("找視窗等", "Window wait"), numFindWait, L.T("秒", "s"),
                L.T("以視窗為基準的動作找不到視窗時，最多等幾秒", "How long to wait for a window that is not found")));
            settingsPanel.Controls.Add(Setting(L.T("延遲隨機 ±", "Random ±"), numRandom, "%",
                L.T("每個延遲隨機加減幾 %，比較像真人", "Randomly vary each delay by up to this percentage")));
            settingsPanel.Controls.Add(Setting(L.T("點擊偏移 ±", "Offset ±"), numJitter, L.T("像素", "px"),
                L.T("每次點擊位置隨機偏移最多幾個像素", "Randomly move each click by up to this many pixels")));
            settingsPanel.Controls.AddRange(new Control[] { chkHumanMove, chkImeAuto, chkBindForeground, chkMoveAway, chkKeepCounters, btnResetCounters });
            tips.SetToolTip(chkHumanMove, L.T("按下前沿彎曲、有快有慢的路線滑過去", "Glide along a curved path with varying speed before pressing"));
            tips.SetToolTip(chkBindForeground, L.T("開始播放時，把「目前在最前面的視窗」當成巨集的目標視窗（視窗類別相同，或標題相符就行，程式檔名不同也可以，例如 Sandboxie 裡的），不再固定用錄製時的那一個。兩個視窗可以共用同一個巨集：先點選要用的視窗，再按熱鍵播放（按本程式的播放按鈕時，用最近操作過、類別相符的那個視窗）。找不到符合的視窗時不會播放。",
                "When playing starts, the window that is in front becomes the macro's target (it only has to have the same window class or a matching title; the program name may differ, e.g. inside Sandboxie), instead of the one that was recorded. Two windows can share one macro: click the one you want, then press the play hotkey (with the play button in this program, the most recently used matching window is taken). Nothing is played if no window matches."));
            tips.SetToolTip(chkMoveAway, L.T("找圖（找圖點擊、如果找到圖片、等待圖片）之前，滑鼠如果停在搜尋範圍裡，先移到螢幕角落再找。有些圖示滑鼠經過會變色：截圖和測試時滑鼠本來就不在圖示上，播放時也一樣，顏色才對得上。滑鼠已經在範圍外就不動。",
                "Before an image search (click image, if image found, wait for image), if the mouse is inside the search area it is first moved to a screen corner. Some icons change colour when hovered: capturing and testing already happen without the mouse on the icon, and this makes playback the same, so the colours match. Nothing moves if the mouse is already outside the area."));
            tips.SetToolTip(chkKeepCounters, L.T("計數存在巨集檔旁邊的 .counters，下次播放接著算", "Counters are saved next to the macro file and continue next time"));
            foreach (NumericUpDown n in new NumericUpDown[] { numLoops, numSpeed, numGap, numFindWait, numRandom, numJitter })
                n.ValueChanged += Settings_Changed;
            foreach (CheckBox c in new CheckBox[] { chkHumanMove, chkKeepCounters, chkImeAuto, chkBindForeground, chkMoveAway })
                c.CheckedChanged += Settings_Changed;
            Label settingsTitle = NewLabel(L.T("此巨集的設定（存在巨集檔裡）", "This macro's settings (saved in the macro file)"));
            settingsTitle.Dock = DockStyle.Bottom;
            settingsTitle.AutoSize = false;
            settingsTitle.Height = 24;
            settingsTitle.Font = new Font(Font, FontStyle.Bold);
            settingsTitle.TextAlign = ContentAlignment.BottomLeft;
            settingsTitle.Padding = new Padding(2, 0, 0, 2);

            BuildTray();

            // 左邊：12 個巨集格
            slotList = new ListView();
            slotList.Dock = DockStyle.Fill;
            slotList.View = View.Details;
            slotList.FullRowSelect = true;
            slotList.HideSelection = false;
            slotList.MultiSelect = false;
            slotList.GridLines = true;
            slotList.Columns.Add(L.T("熱鍵", "Hotkey"), 165);
            slotList.Columns.Add(L.T("巨集", "Macro"), 140);
            slotList.Columns.Add(L.T("動作", "Action"), 55, HorizontalAlignment.Right);
            for (int i = 0; i < SlotCount; i++)
            {
                string hk = slots[i].Hotkey() + (i + 1 == AutoRunSlot ? L.T("（啟動時）", " (at startup)") : "");
                slotList.Items.Add(new ListViewItem(new string[] { hk, "", "" }));
            }
            slotList.SelectedIndexChanged += SlotList_SelectedIndexChanged;
            EnableFileDrop(slotList);

            ContextMenuStrip slotMenu = new ContextMenuStrip();
            slotMenu.Items.Add(L.T("播放", "Play"), null, delegate { StartPlayback(cur); });
            slotMenu.Items.Add(new ToolStripSeparator());
            slotMenu.Items.Add(L.T("開啟到此格…", "Open into this slot…"), null, delegate { OpenFiles(); });
            slotMenu.Items.Add(L.T("存檔", "Save"), null, delegate { SaveFile(false); });
            slotMenu.Items.Add(L.T("另存…", "Save as…"), null, delegate { SaveFile(true); });
            slotMenu.Items.Add(new ToolStripSeparator());
            slotMenu.Items.Add(L.T("清空此格", "Clear this slot"), null, delegate { ClearSlot(); });
            slotMenu.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (recording || playing) e.Cancel = true;
            };
            slotList.ContextMenuStrip = slotMenu;

            // 右邊：目前巨集的動作
            list = new ListView();
            EnableFileDrop(list);
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.GridLines = true;
            list.HideSelection = false;
            list.VirtualMode = true;
            list.Columns.Add("#", 55, HorizontalAlignment.Right);
            list.Columns.Add(L.T("延遲 (ms)", "Delay (ms)"), 75, HorizontalAlignment.Right);
            list.Columns.Add(L.T("動作", "Action"), 85);
            list.Columns.Add(L.T("內容", "Details"), 220);
            list.Columns.Add(L.T("視窗", "Window"), 260);
            list.RetrieveVirtualItem += List_RetrieveVirtualItem;
            list.DoubleClick += delegate
            {
                if (EndRowSelected && btnInsert.Enabled)
                {
                    Point pt = list.PointToClient(Cursor.Position);
                    insMenu.Show(list, pt);
                }
                else EditSelected();
            };
            list.KeyDown += List_KeyDown;

            ContextMenuStrip listMenu = new ContextMenuStrip();
            ToolStripMenuItem miPlayFrom = MenuItem(L.T("▶ 從這裡開始播放（一輪）", "▶ Play from here (one round)"), "", delegate { PlayFromSelection(); });
            ToolStripMenuItem miPlaySel = MenuItem(L.T("▶ 只播放選取的動作（一輪）", "▶ Play only the selected actions (one round)"), "", delegate { PlaySelection(); });
            listMenu.Items.Add(miPlayFrom);
            listMenu.Items.Add(miPlaySel);
            listMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem miUndo = MenuItem(L.T("復原", "Undo"), "Ctrl+Z", delegate { UndoStep(); });
            ToolStripMenuItem miRedo = MenuItem(L.T("重做", "Redo"), "Ctrl+Y", delegate { RedoStep(); });
            listMenu.Items.Add(miUndo);
            listMenu.Items.Add(miRedo);
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add(L.T("修改…", "Edit…"), null, delegate { EditSelected(); });
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add(L.T("插入滑鼠動作…", "Insert mouse action…"), null, delegate { InsertMouse(); });
            listMenu.Items.Add(L.T("插入鍵盤動作…", "Insert keyboard action…"), null, delegate { InsertKey(); });
            listMenu.Items.Add(L.T("插入等待…", "Insert wait…"), null, delegate { InsertWait(); });
            listMenu.Items.Add(L.T("插入註解…", "Insert comment…"), null, delegate { InsertComment(); });
            ToolStripMenuItem flowMenu = new ToolStripMenuItem(L.T("流程控制", "Flow control"));
            flowMenu.DropDownItems.Add(L.T("等待顏色…", "Wait for color…"), null, delegate { InsertCondition(ConditionKind.WaitColor); });
            flowMenu.DropDownItems.Add(L.T("如果…", "If…"), null, delegate { InsertCondition(ConditionKind.If); });
            flowMenu.DropDownItems.Add(L.T("迴圈…", "Loop…"), null, delegate { InsertCondition(ConditionKind.Loop); });
            flowMenu.DropDownItems.Add(L.T("跳出迴圈", "Break loop"), null, delegate { InsertBreak(); });
            flowMenu.DropDownItems.Add(L.T("計數…", "Counter…"), null, delegate { InsertCounter(); });
            flowMenu.DropDownItems.Add(L.T("讀取資料…", "Read data…"), null, delegate { InsertReadData(); });
            flowMenu.DropDownItems.Add(L.T("呼叫巨集…", "Call macro…"), null, delegate { InsertCallMacro(); });
            flowMenu.DropDownItems.Add(new ToolStripSeparator());
            flowMenu.DropDownItems.Add(L.T("執行程式…", "Run program…"), null, delegate { InsertWindowAction(EventType.RunProgram); });
            flowMenu.DropDownItems.Add(L.T("等待視窗…", "Wait for window…"), null, delegate { InsertWindowAction(EventType.WaitWindow); });
            flowMenu.DropDownItems.Add(L.T("切換視窗…", "Switch window…"), null, delegate { InsertWindowAction(EventType.ActivateWindow); });
            flowMenu.DropDownItems.Add(new ToolStripSeparator());
            flowMenu.DropDownItems.Add(L.T("等待圖片…", "Wait for image…"), null, delegate { InsertCondition(ConditionKind.WaitColor, true); });
            flowMenu.DropDownItems.Add(L.T("找圖點擊…", "Find and click image…"), null, delegate { InsertClickImage(); });
            listMenu.Items.Add(flowMenu);
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add(MenuItem(L.T("上移", "Move up"), "Alt+↑", delegate { MoveSelected(-1); }));
            listMenu.Items.Add(MenuItem(L.T("下移", "Move down"), "Alt+↓", delegate { MoveSelected(1); }));
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add(MenuItem(L.T("複製", "Copy"), "Ctrl+C", delegate { CopySelected(); }));
            listMenu.Items.Add(MenuItem(L.T("剪下", "Cut"), "Ctrl+X", delegate { CutSelected(); }));
            listMenu.Items.Add(MenuItem(L.T("貼上", "Paste"), "Ctrl+V", delegate { PasteEvents(); }));
            listMenu.Items.Add(MenuItem(L.T("全選", "Select all"), "Ctrl+A", delegate { SelectAllRows(); }));
            listMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem miDisable = MenuItem(L.T("停用 / 啟用", "Disable / enable"), "Ctrl+D", delegate { ToggleDisabled(); });
            listMenu.Items.Add(miDisable);
            listMenu.Items.Add(MenuItem(L.T("刪除選取", "Delete selected"), "Delete", delegate { DeleteSelected(); }));
            listMenu.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (recording || playing) { e.Cancel = true; return; }
                miUndo.Enabled = cur.UndoStack.Count > 0;
                miRedo.Enabled = cur.RedoStack.Count > 0;
                bool sel = HasSelection;
                miPlayFrom.Enabled = sel;
                miPlaySel.Enabled = sel;
                miDisable.Enabled = sel;
                // 選取的全部都停用了 → 顯示「啟用」
                bool allOff = sel;
                foreach (int i in list.SelectedIndices)
                    if (i >= 0 && i < cur.Events.Count && !cur.Events[i].Disabled) { allOff = false; break; }
                miDisable.Text = allOff ? L.T("啟用", "Enable") : L.T("停用（播放時跳過）", "Disable (skip when playing)");
            };
            list.ContextMenuStrip = listMenu;

            split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.FixedPanel = FixedPanel.Panel1;
            split.Panel1.Controls.Add(slotList);
            split.Panel1.Controls.Add(settingsTitle);
            split.Panel1.Controls.Add(settingsPanel);     // 最後加入的停靠在最下面
            split.Panel2.Controls.Add(list);
            BuildFindBar(split.Panel2);       // 搜尋列（Ctrl+F 才出現），放在清單上面

            StatusStrip status = new StatusStrip();
            lblStatus = new ToolStripStatusLabel(L.Fmt("就緒。{0} 錄製、{1} 播放選取的巨集；Ctrl+Alt+F1~F12 播放對應的巨集；第 12 格會在程式啟動時自動執行。",
                "Ready. {0} records, {1} plays the selected macro; Ctrl+Alt+F1~F12 plays the matching macro; slot 12 runs automatically at startup.",
                HotkeyUtil.Text(hkRecord), HotkeyUtil.Text(hkPlay)));
            lblStatus.Spring = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            status.Items.Add(lblStatus);
            lblNext = new ToolStripStatusLabel("");
            lblNext.BorderSides = ToolStripStatusLabelBorderSides.Left;
            status.Items.Add(lblNext);

            // Dock 的加入順序：Fill 要最先加入
            Controls.Add(split);
            Controls.Add(bar);
            Controls.Add(menu);
            Controls.Add(status);
            MainMenuStrip = menu;

            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 250;
            uiTimer.Tick += delegate { OnUiTick(); };
            uiTimer.Start();

            // 版面有變動就存起來（拖動 / 調整視窗、分隔線、欄寬）
            ResizeEnd += delegate { SaveConfig(); };
            split.SplitterMoved += delegate { SaveConfig(); };
            slotList.ColumnWidthChanged += delegate { SaveConfig(); };
            list.ColumnWidthChanged += delegate { SaveConfig(); };
        }

        static FlowLayoutPanel NewRow()
        {
            FlowLayoutPanel p = new FlowLayoutPanel();
            p.Dock = DockStyle.Top;
            p.AutoSize = true;
            p.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            p.WrapContents = true;
            p.Padding = new Padding(4, 4, 4, 0);
            return p;
        }

        // 提示文字有變才設定（UpdateUi 常常呼叫，避免提示一直閃）
        void SetTip(Control c, string text)
        {
            if (tips.GetToolTip(c) != text) tips.SetToolTip(c, text);
        }

        // 工具列上的分隔線
        static Label Sep()
        {
            Label l = new Label();
            l.Text = "│";
            l.AutoSize = true;
            l.ForeColor = SystemColors.GrayText;
            l.Margin = new Padding(0, 7, 0, 3);
            return l;
        }

        // 左下設定的一組：說明 + 數字 + 單位（不換行，整組一起排到下一行）
        FlowLayoutPanel Setting(string label, NumericUpDown num, string unit, string tip)
        {
            FlowLayoutPanel p = new FlowLayoutPanel();
            p.AutoSize = true;
            p.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            p.WrapContents = false;
            p.Margin = new Padding(0, 0, 6, 0);
            Label l = NewLabel(label);
            num.Width = 66;
            num.Margin = new Padding(0, 3, 0, 3);
            Label u = NewLabel(unit);
            u.Margin = new Padding(2, 7, 0, 3);
            p.Controls.AddRange(new Control[] { l, num, u });
            tips.SetToolTip(l, tip);
            tips.SetToolTip(num, tip);
            return p;
        }

        // 整個程式共用的勾選選項（選項對話框、存設定用）
        CheckBox[] AppOptions()
        {
            return new CheckBox[] { chkMoves, chkRelative, chkMinimize, chkTopMost, chkTray, chkStartHidden, chkNotify, chkLockPause, chkQuiet };
        }

        static Button NewButton(string text, EventHandler onClick)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(4, 2, 4, 2);
            b.Click += onClick;
            return b;
        }

        internal static Label NewLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Margin = new Padding(3, 7, 3, 3);
            return l;
        }

        internal static NumericUpDown NewNumber(decimal min, decimal max, decimal value, int decimals, decimal step)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min;
            n.Maximum = max;
            n.DecimalPlaces = decimals;
            n.Increment = step;
            n.Value = Math.Max(min, Math.Min(max, value));
            n.Width = 80;
            n.TextAlign = HorizontalAlignment.Right;
            return n;
        }

        static CheckBox NewCheck(string text, bool isChecked)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.AutoSize = true;
            c.Checked = isChecked;
            c.Margin = new Padding(3, 5, 12, 3);
            return c;
        }

        void UpdateUi()
        {
            bool idle = !recording && !playing;
            bool has = !cur.IsEmpty;
            // 熱鍵寫在提示和選單裡，按鈕上只寫動作，工具列才排得下一排
            btnRecord.Text = recording ? L.T("■ 停止錄製", "■ Stop recording") : L.T("● 錄製", "● Record");
            btnPlay.Text = L.T("▶ 播放", "▶ Play");
            btnStop.Text = L.T("■ 停止", "■ Stop");
            bool paused = playing && player != null && player.Paused;
            bool recPause = recording && recPaused;
            btnPause.Text = paused || recPause ? L.T("▶ 繼續", "▶ Continue") : L.T("❚❚ 暫停", "❚❚ Pause");
            btnPause.Enabled = playing || recording;
            btnStep.Enabled = playing || (idle && has);
            SetTip(btnStep, L.T("單步執行：執行一個動作就停下來（", "Step: run one action, then stop (") + HotkeyUtil.Text(hkStep)
                + L.Fmt("）。還沒播放時，從選取的那一行（沒選就從頭）開始單步。{0} 設中斷點。", "). When not playing, starts stepping from the selected row (or the start). {0} sets a breakpoint.", HotkeyUtil.Text(hkBreak)));
            SetTip(btnPause, (recording ? (recPause ? L.T("繼續錄製", "Resume recording") : L.T("暫停錄製（輸入密碼等不想錄下來的時候）", "Pause recording (for passwords and the like)")) : (paused ? L.T("繼續播放", "Continue playback") : L.T("暫停播放", "Pause playback"))) + L.T("（", " (") + HotkeyUtil.Text(hkPause) + L.T("）", ")"));
            SetTip(btnRecord, (recording ? L.T("停止錄製", "Stop recording") : L.T("開始錄製", "Start recording")) + L.T("（", " (") + HotkeyUtil.Text(hkRecord) + L.T("）", ")"));
            SetTip(btnPlay, L.T("播放目前這一格", "Play the selected slot") + L.T("（", " (") + HotkeyUtil.Text(hkPlay) + L.T("；Ctrl+Alt+F1～F12 播放第 1～12 格）", "; Ctrl+Alt+F1–F12 plays slot 1–12)"));
            SetTip(btnStop, L.T("停止錄製或播放", "Stop recording or playback") + L.T("（", " (") + HotkeyUtil.Text(hkStop) + L.T("）", ")"));
            btnRecord.Enabled = !playing;
            btnPlay.Enabled = idle && has;
            btnStop.Enabled = recording || playing;
            btnEdit.Enabled = idle && has;
            btnInsert.Enabled = idle;
            btnDelete.Enabled = idle && has;
            btnUndo.Enabled = idle && cur.UndoStack.Count > 0;
            btnRedo.Enabled = idle && cur.RedoStack.Count > 0;
            btnDisable.Enabled = idle && has;
            btnFind.Enabled = !recording && has;
            settingsPanel.Enabled = idle;
            slotList.Enabled = !recording;

            Text = L.T("按鍵精靈 v", "Macro Recorder v") + Program.Version + " - " + cur.Label() + (cur.Dirty ? " *" : "") + AdminSuffix()
                + (paused ? L.T("（暫停中）", " (paused)") : recPause ? L.T("（錄製暫停中）", " (recording paused)") : "");

            depthCache = null;
            if (!recording && list.VirtualListSize != ListRows)
                list.VirtualListSize = ListRows;
            list.Invalidate();
            RefreshSlotList();
            UpdateTray();
        }

        void RefreshSlotList()
        {
            for (int i = 0; i < SlotCount; i++)
            {
                MacroSlot s = slots[i];
                ListViewItem item = slotList.Items[i];
                string name = s.Name() + (s.Dirty ? " *" : "");
                if (playing && s == playSlot) name = "▶ " + name;
                if (recording && s == recSlot) name = "● " + name;
                string count = s.IsEmpty ? "" : s.Events.Count.ToString();
                if (item.SubItems[1].Text != name) item.SubItems[1].Text = name;
                if (item.SubItems[2].Text != count) item.SubItems[2].Text = count;
                Color fore = s.IsEmpty && s.File == "" ? SystemColors.GrayText : SystemColors.WindowText;
                if (item.ForeColor != fore) item.ForeColor = fore;
            }
            int idx = cur.Number - 1;
            if (slotList.SelectedIndices.Count != 1 || slotList.SelectedIndices[0] != idx)
            {
                slotList.SelectedIndices.Clear();
                slotList.SelectedIndices.Add(idx);
            }
        }

        void SlotList_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (slotList.SelectedIndices.Count != 1 || recording) return;
            MacroSlot s = slots[slotList.SelectedIndices[0]];
            if (s == cur) return;
            cur = s;
            if (lblFind != null) lblFind.Text = "";
            LoadSettingsToUi();
            list.SelectedIndices.Clear();
            list.VirtualListSize = ListRows;
            UpdateUi();
            if (!playing && autoRunTimer == null)
            {
                string msg = cur.IsEmpty
                    ? L.Fmt("{0} 是空的。按 {1} 錄製，或按「開啟…」載入巨集檔。", "{0} is empty. Press {1} to record, or \"Open…\" to load a macro file.", cur.Hotkey(), HotkeyUtil.Text(hkRecord))
                    : L.Fmt("{0}：{1} 個動作，總長約 {2:0.0} 秒。", "{0}: {1} actions, about {2:0.0} s.", cur.Label(), cur.Events.Count, cur.TotalMs() / 1000.0);
                if (cur.Number == AutoRunSlot) msg += L.T("　這一格的巨集會在程式啟動時自動執行。", "  This slot runs automatically when the program starts.");
                SetStatus(msg);
            }
        }

        void LoadSettingsToUi()
        {
            loadingSettings = true;
            try
            {
                numLoops.Value = Math.Max(numLoops.Minimum, Math.Min(numLoops.Maximum, cur.Loops));
                numSpeed.Value = Math.Max(numSpeed.Minimum, Math.Min(numSpeed.Maximum, cur.Speed));
                numGap.Value = Math.Max(numGap.Minimum, Math.Min(numGap.Maximum, cur.Gap));
                numFindWait.Value = Math.Max(numFindWait.Minimum, Math.Min(numFindWait.Maximum, cur.FindWait));
                chkImeAuto.Checked = cur.ImeAuto;
                numRandom.Value = Math.Max(numRandom.Minimum, Math.Min(numRandom.Maximum, cur.RandomPct));
                numJitter.Value = Math.Max(numJitter.Minimum, Math.Min(numJitter.Maximum, cur.ClickJitter));
                chkHumanMove.Checked = cur.HumanMove;
                chkKeepCounters.Checked = cur.KeepCounters;
                chkBindForeground.Checked = cur.BindForeground;
                chkMoveAway.Checked = cur.MoveAway;
            }
            finally
            {
                loadingSettings = false;
            }
        }

        void Settings_Changed(object sender, EventArgs e)
        {
            if (loadingSettings) return;
            cur.Loops = (int)numLoops.Value;
            cur.Speed = numSpeed.Value;
            cur.Gap = (int)numGap.Value;
            cur.FindWait = (int)numFindWait.Value;
            cur.ImeAuto = chkImeAuto.Checked;
            cur.RandomPct = (int)numRandom.Value;
            cur.ClickJitter = (int)numJitter.Value;
            cur.HumanMove = chkHumanMove.Checked;
            cur.KeepCounters = chkKeepCounters.Checked;
            cur.BindForeground = chkBindForeground.Checked;
            cur.MoveAway = chkMoveAway.Checked;
            if (!cur.IsEmpty && !cur.Dirty)
            {
                cur.Dirty = true;
                UpdateUi();
            }
        }

        void MarkDirty()
        {
            cur.Dirty = !cur.IsEmpty || cur.File != "";
        }

        void SetStatus(string text)
        {
            lblStatus.Text = text;
        }

        void OnUiTick()
        {
            uiTicks++;
            if (heldHotkeys.Count > 0 && unchecked(Environment.TickCount - heldStamp) > 5000) heldHotkeys.Clear();
            if (recording)
            {
                ResolvePendingWindows();
                if (!recPaused) CheckRecordingTarget();      // 暫停時多半就是去操作別的程式：不提醒
                CheckMouseHook();
            }
            // 每 60 秒重新安裝一次鍵盤掛鉤：萬一被 Windows 悄悄移除，熱鍵也會自己恢復
            if (uiTicks % 240 == 0) RefreshKeyboardHook();
            // 每 60 秒自動備份沒存檔的巨集（和上面錯開 30 秒）
            if (uiTicks % 240 == 120) Autosave(false);
            // 每秒檢查一次定時執行
            if (uiTicks % 4 == 0) CheckSchedules();
            RefreshRecordingView();
        }

        void RefreshRecordingView()
        {
            if (!recording) return;
            if (list.VirtualListSize != recSlot.Events.Count)
            {
                list.VirtualListSize = recSlot.Events.Count;
                if (recSlot.Events.Count > 0)
                    list.EnsureVisible(recSlot.Events.Count - 1);
            }
            if (recPaused) return;       // 暫停中：狀態列留著「錄製暫停中」的說明
            SetStatus(L.Fmt("{0} 錄製中… 已記錄 {1} 個動作（按 {2} 停止）", "{0} recording… {1} actions so far ({2} to stop)",
                recSlot.Label(), recSlot.Events.Count, HotkeyUtil.Text(hkRecord)));
        }

        void List_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            List<MacroEvent> events = cur.Events;
            if (!recording && e.ItemIndex == events.Count)
            {
                // 最後一行：選它再插入 = 加到最後
                e.Item = new ListViewItem(new string[] { "", "", L.T("（加到最後）", "(add at the end)"),
                    L.T("選這一行再插入，動作會加在最後面；雙擊直接開插入選單", "Select this row and insert to add at the end; double-click to open the Insert menu"), "" });
                e.Item.ForeColor = SystemColors.GrayText;
                return;
            }
            if (e.ItemIndex < 0 || e.ItemIndex >= events.Count)
            {
                e.Item = new ListViewItem(new string[] { "", "", "", "", "" });
                return;
            }
            MacroEvent ev = events[e.ItemIndex];
            string win = RowWindow(ev);
            if (depthCache == null || depthCache.Length != events.Count)
                depthCache = MacroFlow.Depths(events);
            string indent = new string(' ', Math.Min(depthCache[e.ItemIndex], 20) * 4);
            string detail = RowDetail(ev);
            ListViewItem item = new ListViewItem(new string[] {
                (ev.Breakpoint ? "● " : "") + (e.ItemIndex + 1).ToString(),
                ev.Delay.ToString(),
                indent + (ev.Disabled ? L.T("（停用）", "(off) ") : "") + ev.DisplayName(),
                detail,
                win
            });
            if (ev.Breakpoint) item.BackColor = Color.MistyRose;
            if (ev.Disabled) item.ForeColor = Color.DarkGray;
            else if (ev.Type == EventType.Comment) item.ForeColor = Color.ForestGreen;
            else if (ev.Type == EventType.Wait) item.ForeColor = Color.RoyalBlue;
            else if (ev.IsFlow) item.ForeColor = Color.Purple;
            else if (ev.Type == EventType.WaitColor || ev.Type == EventType.ClickImage) item.ForeColor = Color.DarkOrange;
            else if (ev.Type == EventType.Counter || ev.Type == EventType.ReadData) item.ForeColor = Color.Teal;
            else if (ev.Type == EventType.CallMacro) item.ForeColor = Color.SaddleBrown;
            else if (ev.Type == EventType.RunProgram || ev.IsWindowAction) item.ForeColor = Color.SteelBlue;
            e.Item = item;
        }

        // 清單「內容」欄
        string RowDetail(MacroEvent ev)
        {
            string detail = ev.Detail();
            if (ev.Type == EventType.CallMacro && ev.Param >= 1 && ev.Param <= SlotCount)
            {
                // 顯示被呼叫的那一格現在放的是哪個巨集
                MacroSlot target = slots[ev.Param - 1];
                detail += "  → " + (target.IsEmpty ? L.T("（空的）", "(empty)") : target.Label());
            }
            return detail;
        }

        // 清單「視窗」欄
        string RowWindow(MacroEvent ev)
        {
            if (!ev.HasPosition || ev.Win < 0) return "";
            WindowRef w = cur.FindWindowRef(ev.Win);
            return w != null ? w.Describe() : L.T("（視窗 #", "(window #") + ev.Win + L.T(" 不存在）", " missing)");
        }

        void List_KeyDown(object sender, KeyEventArgs e)
        {
            bool handled = true;
            if (e.KeyCode == Keys.Delete && e.Modifiers == Keys.None) DeleteSelected();
            else if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None)
            {
                if (EndRowSelected && btnInsert.Enabled)
                {
                    // 鍵盤：選單開在「加到最後」那一行下面
                    int end = cur.Events.Count;
                    Rectangle r = list.GetItemRect(end);
                    insMenu.Show(list, new Point(r.Left + 40, r.Bottom));
                    e.Handled = true;
                }
                else EditSelected();
            }
            else if (e.KeyCode == Keys.Up && e.Modifiers == Keys.Alt) MoveSelected(-1);
            else if (e.KeyCode == Keys.Down && e.Modifiers == Keys.Alt) MoveSelected(1);
            else if (e.KeyCode == Keys.C && e.Modifiers == Keys.Control) CopySelected();
            else if (e.KeyCode == Keys.X && e.Modifiers == Keys.Control) CutSelected();
            else if (e.KeyCode == Keys.V && e.Modifiers == Keys.Control) PasteEvents();
            else if (e.KeyCode == Keys.A && e.Modifiers == Keys.Control) SelectAllRows();
            else if (e.KeyCode == Keys.D && e.Modifiers == Keys.Control) ToggleDisabled();
            else handled = false;
            if (handled)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        static ToolStripMenuItem MenuItem(string text, string shortcut, EventHandler onClick)
        {
            ToolStripMenuItem m = new ToolStripMenuItem(text, null, onClick);
            m.ShortcutKeyDisplayString = shortcut;
            return m;
        }

        // 清單行數：動作 + 最後一行「加到最後」（錄製中不加）
        int ListRows { get { return cur.Events.Count + 1; } }

        bool EndRowSelected { get { return list.SelectedIndices.Count > 0 && SelectedRows().Count == 0; } }

        List<int> SelectedRows()
        {
            List<int> idx = new List<int>();
            foreach (int i in list.SelectedIndices)
                if (i >= 0 && i < cur.Events.Count) idx.Add(i);
            idx.Sort();
            return idx;
        }

        void SelectRow(int index)
        {
            list.SelectedIndices.Clear();
            if (index < 0 || index >= cur.Events.Count) return;
            list.SelectedIndices.Add(index);
            list.FocusedItem = list.Items[index];
            list.EnsureVisible(index);
        }

        // ---------------- 視窗生命週期 ----------------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            myHandle = Handle;
            // 本程式以系統管理員身分執行時，Windows 預設會擋掉一般權限程式送來的訊息
            Native.AllowMessage(Handle, Native.WM_SHOWME);
        }

        // 另一份程式啟動時送來的「把視窗叫出來」
        protected override void WndProc(ref Message m)
        {
            if (Native.WM_SHOWME != 0 && m.Msg == Native.WM_SHOWME)
            {
                if (tray != null)
                {
                    ShowFromTray();
                    SetStatus(L.T("程式已經在執行中（同時只能執行一份）。", "The program is already running (only one copy can run at a time)."));
                }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            using (Graphics g = CreateGraphics())
                split.SplitterDistance = (int)(380 * g.DpiX / 96F);
            ApplyWindowLayout();

            LoadSlotsFromConfig();
            LoadSchedulesFromConfig();     // 要在任何對話框之前：不然暫停中的排程會偷跑，設定還可能被蓋掉
            configReady = true;
            CheckRecovery();
            LoadSettingsToUi();
            UpdateUi();

            // 鍵盤掛鉤一直開著，用來接收全域熱鍵
            kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, Native.GetModuleHandle(null), 0);
            if (kbHook == IntPtr.Zero)
                Ask(L.T("無法安裝鍵盤掛鉤，錯誤碼 ", "Could not install the keyboard hook. Error code ") + Marshal.GetLastWin32Error(), MessageBoxButtons.OK, MessageBoxIcon.Error);

            CleanupLogsLater();
            StartAutoRunCountdown();
            CheckSchedules();
        }
    }
}
