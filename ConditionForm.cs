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
    // 等待顏色 / 如果 / 迴圈 的設定對話框（條件可以是某個位置的顏色，或畫面上找圖）
    // ------------------------------------------------------------------

    public enum ConditionKind { WaitColor, If, Loop }

    public class ConditionForm : InsertDialogBase
    {
        readonly ConditionKind kind;
        readonly MacroEvent source;     // 修改中的動作；新增時是 null

        ComboBox cboLoopMode, cboTimeout;
        NumericUpDown numCount, numX, numY, numTol, numTimeout, numDelay, numIfWait;
        Label lblCount;
        Button btnPick, btnTest;
        Label lblTest;
        RadioButton rbWindow, rbScreen, rbIs, rbIsNot;
        TextBox txtColor;
        Panel swatch;
        CheckBox chkElse;
        List<Control> condControls = new List<Control>();
        List<Control> colorControls = new List<Control>();     // 只有判斷顏色時顯示
        RadioButton rbSrcColor, rbSrcImage, rbSrcCounter;
        List<Control> counterControls = new List<Control>();   // 只有判斷計數時顯示
        ComboBox cboCntName, cboCntOp;
        NumericUpDown numCntValue;
        FlowLayoutPanel condPanel;
        Label lblIfWait;
        Label head;
        ImageSetup imgSetup;

        int screenX, screenY, relX, relY;
        bool loading;
        WindowRef winRef;                       // 修改時，動作原本用的視窗
        Dictionary<uint, string> pidNames = new Dictionary<uint, string>();
        PointPicker picker;

        public int WinId = -1;
        public IntPtr WinRoot = IntPtr.Zero;

        public bool UseWindow { get { return rbWindow.Checked; } }
        public bool AddElse { get { return chkElse != null && chkElse.Checked; } }
        public bool NeedsPosition { get { return kind != ConditionKind.Loop || cboLoopMode.SelectedIndex != LoopMode.Fixed; } }
        public bool ImageMode { get { return rbSrcImage.Checked; } }
        public bool CounterMode { get { return rbSrcCounter != null && rbSrcCounter.Checked; } }
        internal ImageSetup Image { get { return imgSetup; } }

        static string TitleFor(ConditionKind k, bool editing, bool image)
        {
            if (k == ConditionKind.WaitColor && image)
                return editing ? L.T("修改等待圖片", "Edit wait for image") : L.T("插入等待圖片", "Insert wait for image");
            if (k == ConditionKind.WaitColor)
                return editing ? L.T("修改等待顏色", "Edit wait for color") : L.T("插入等待顏色", "Insert wait for color");
            if (k == ConditionKind.If)
                return editing ? L.T("修改如果", "Edit if") : L.T("插入如果", "Insert if");
            return editing ? L.T("修改迴圈", "Edit loop") : L.T("插入迴圈", "Insert loop");
        }

        // image：新增時預設判斷圖片（修改時跟著原本的動作）；counterNames：這個巨集裡已經用到的計數名稱
        public ConditionForm(ConditionKind kind, MacroEvent source, WindowRef srcWin, bool image = false, List<string> counterNames = null)
            : base(TitleFor(kind, source != null, source != null ? source.IsImage : image))
        {
            if (source != null) image = source.IsImage;
            bool counter = source != null && source.IsCounterCheck;
            this.kind = kind;
            this.source = source;
            this.winRef = srcWin;
            picker = new PointPicker(this, true, ApplyPick);
            bool editing = source != null;

            if (kind == ConditionKind.Loop)
            {
                cboLoopMode = new ComboBox();
                cboLoopMode.DropDownStyle = ComboBoxStyle.DropDownList;
                cboLoopMode.Width = 280;
                cboLoopMode.Items.AddRange(new object[] {
                    L.T("固定次數", "Fixed number of times"), L.T("一直重複，直到條件成立才停", "Repeat until the condition is true"), L.T("條件成立時一直重複", "Repeat while the condition is true") });
                cboLoopMode.SelectedIndex = editing ? Math.Max(LoopMode.Fixed, Math.Min(LoopMode.While, source.Vk)) : LoopMode.Fixed;   // 選單順序就是 LoopMode
                AddRow(L.T("迴圈方式", "Loop type"), cboLoopMode);
                numCount = MainForm.NewNumber(0, 1000000, editing ? source.Param : 5, 0, 1);
                lblCount = AddRow(L.T("次數（0 = 一直重複）", "Times (0 = forever)"), numCount);
            }

            // 判斷顏色還是找圖
            FlowLayoutPanel srcPanel = new FlowLayoutPanel();
            srcPanel.AutoSize = true;
            srcPanel.WrapContents = false;
            srcPanel.Margin = new Padding(0);
            rbSrcColor = NewRadio(L.T("某個位置的顏色", "The color at a position"));
            rbSrcImage = NewRadio(L.T("畫面上的圖片（找圖）", "An image on the screen (image search)"));
            rbSrcColor.Margin = new Padding(3, 3, 16, 3);
            rbSrcImage.Margin = new Padding(3, 3, 16, 3);
            srcPanel.Controls.Add(rbSrcColor);
            srcPanel.Controls.Add(rbSrcImage);
            if (kind != ConditionKind.WaitColor)     // 計數只會被巨集自己改變，等待它沒有意義
            {
                rbSrcCounter = NewRadio(L.T("計數", "A counter"));
                srcPanel.Controls.Add(rbSrcCounter);
            }
            condControls.Add(AddRow(kind == ConditionKind.Loop ? L.T("條件判斷", "Condition") : L.T("判斷", "Check"), srcPanel));
            condControls.Add(srcPanel);

            head = MainForm.NewLabel("");
            head.Font = new Font(Font, FontStyle.Bold);
            AddWide(head);
            condControls.Add(head);
            int before = table.Controls.Count;

            btnPick = new Button();
            btnPick.Text = L.T("抓取位置和顏色…（移到目標後按 Ctrl）", "Pick position and color… (move to the target, then press Ctrl)");
            btnPick.AutoSize = true;
            btnPick.Click += delegate { picker.Start(); };
            AddWide(btnPick);
            condControls.Add(btnPick);

            // 兩組單選鈕要各自放在不同容器，才不會互相影響
            FlowLayoutPanel posPanel = RadioPanel();
            rbWindow = NewRadio("");
            rbScreen = NewRadio(L.T("螢幕絕對座標", "Absolute screen coordinates"));
            posPanel.Controls.Add(rbWindow);
            posPanel.Controls.Add(rbScreen);
            AddWide(posPanel);
            condControls.Add(posPanel);

            numX = MainForm.NewNumber(-100000, 100000, 0, 0, 1);
            numY = MainForm.NewNumber(-100000, 100000, 0, 0, 1);
            condControls.Add(AddRow("X", numX));
            condControls.Add(numX);
            condControls.Add(AddRow("Y", numY));
            condControls.Add(numY);

            FlowLayoutPanel colorPanel = new FlowLayoutPanel();
            colorPanel.AutoSize = true;
            colorPanel.WrapContents = false;
            colorPanel.Margin = new Padding(0);
            txtColor = new TextBox();
            txtColor.Width = 90;
            txtColor.TextChanged += delegate { UpdateSwatch(); };
            swatch = new Panel();
            swatch.Size = new Size(40, 22);
            swatch.BorderStyle = BorderStyle.FixedSingle;
            swatch.Margin = new Padding(6, 3, 3, 3);
            colorPanel.Controls.Add(txtColor);
            colorPanel.Controls.Add(swatch);
            condControls.Add(AddRow(L.T("顏色（#RRGGBB）", "Color (#RRGGBB)"), colorPanel));
            condControls.Add(colorPanel);

            numTol = MainForm.NewNumber(0, 255, editing && source.IsColorCheck && !source.IsImage && !source.IsCounterCheck ? source.Scan : 16, 0, 1);
            condControls.Add(AddRow(L.T("容差（0 = 完全相同；遊戲畫面建議 10～30）", "Tolerance (0 = exact; 10–30 is good for games)"), numTol));
            condControls.Add(numTol);
            for (int i = before; i < table.Controls.Count; i++) colorControls.Add(table.Controls[i]);

            // 找圖的設定（判斷圖片時顯示）
            imgSetup = new ImageSetup(this, source, srcWin);
            ImageSpec srcSpec = editing && source.IsImage ? ImageSpec.Parse(source.Text) : null;
            imgSetup.AddTo(AddRow, AddWide, editing && source.IsImage ? source.Scan : 16, srcSpec != null ? srcSpec.Similarity : 95,
                srcSpec != null && srcSpec.IgnoreBackground);
            // imgSetup 不放進 condControls：它自己管啟用狀態（文字模式時容差、忽略底色要保持停用）

            // 計數條件（判斷計數時顯示）：名稱、比較方式、數值
            if (rbSrcCounter != null)
            {
                string cn = ""; int cop = 3; long cv = 3;
                if (counter) MacroEvent.ParseCounterCond(source.Text, out cn, out cop, out cv);
                FlowLayoutPanel cp = new FlowLayoutPanel();
                cp.AutoSize = true;
                cp.WrapContents = false;
                cp.Margin = new Padding(0);
                cboCntName = new ComboBox();
                cboCntName.DropDownStyle = ComboBoxStyle.DropDown;
                cboCntName.Width = 150;
                if (counterNames != null) foreach (string n in counterNames) cboCntName.Items.Add(n);
                cboCntName.Text = counter ? cn : (counterNames != null && counterNames.Count > 0 ? counterNames[0] : "");
                cboCntOp = new ComboBox();
                cboCntOp.DropDownStyle = ComboBoxStyle.DropDownList;
                cboCntOp.Width = 60;
                cboCntOp.Items.AddRange(MacroEvent.CompareOps);
                cboCntOp.SelectedIndex = cop;
                numCntValue = MainForm.NewNumber(-1000000000, 1000000000, cv, 0, 1);
                cp.Controls.Add(cboCntName);
                cp.Controls.Add(cboCntOp);
                cp.Controls.Add(numCntValue);
                counterControls.Add(AddRow(L.T("名稱、比較、數值", "Name, comparison, value"), cp));
                counterControls.Add(cp);
                Label ch = MainForm.NewLabel(L.T("例如「中獎 ≥ 3」。計數用「計數…」動作來加減；還沒加過的計數當作 0。",
                    "For example \"win ≥ 3\". Counters are changed with the \"Counter…\" action; a counter not changed yet counts as 0."));
                ch.ForeColor = SystemColors.GrayText;
                ch.MaximumSize = new Size(460, 0);
                AddWide(ch);
                counterControls.Add(ch);
                condControls.AddRange(counterControls);
            }

            condPanel = RadioPanel();
            if (kind == ConditionKind.WaitColor)
            {
                rbIs = NewRadio(L.T("等到出現這個顏色", "Wait until this color appears"));
                rbIsNot = NewRadio(L.T("等到這個顏色消失（不再是這個顏色）", "Wait until this color goes away"));
            }
            else if (kind == ConditionKind.If)
            {
                rbIs = NewRadio(L.T("如果是這個顏色", "If it is this color"));
                rbIsNot = NewRadio(L.T("如果不是這個顏色", "If it is not this color"));
            }
            else
            {
                rbIs = NewRadio(L.T("條件：是這個顏色", "Condition: it is this color"));
                rbIsNot = NewRadio(L.T("條件：不是這個顏色", "Condition: it is not this color"));
            }
            condPanel.Controls.Add(rbIs);
            condPanel.Controls.Add(rbIsNot);
            AddWide(condPanel);
            condControls.Add(condPanel);
            bool negate = editing && (source.Flags & EventFlag.Negate) != 0;
            rbIs.Checked = !negate;
            rbIsNot.Checked = negate;

            FlowLayoutPanel testPanel = new FlowLayoutPanel();
            testPanel.AutoSize = true;
            testPanel.WrapContents = false;
            testPanel.Margin = new Padding(0);
            btnTest = new Button();
            btnTest.Text = L.T("測試", "Test");
            btnTest.AutoSize = true;
            btnTest.Click += delegate { RunTest(); };
            lblTest = MainForm.NewLabel(L.T("讀取這個位置現在的顏色，看條件是否成立", "Reads the current color at this position and checks the condition"));
            lblTest.ForeColor = SystemColors.GrayText;
            testPanel.Controls.Add(btnTest);
            testPanel.Controls.Add(lblTest);
            AddWide(testPanel);
            condControls.Add(testPanel);
            colorControls.Add(testPanel);

            if (kind == ConditionKind.WaitColor)
            {
                numTimeout = MainForm.NewNumber(0, 86400000, editing ? source.Param : 10000, 0, 500);
                AddRow(L.T("最多等（毫秒，0 = 一直等）", "Wait at most (ms, 0 = no limit)"), numTimeout);
                cboTimeout = new ComboBox();
                cboTimeout.DropDownStyle = ComboBoxStyle.DropDownList;
                cboTimeout.Width = 200;
                cboTimeout.Items.AddRange(new object[] { L.T("停止播放", "Stop playback"), L.T("繼續下一個動作", "Continue with the next action") });
                cboTimeout.SelectedIndex = editing && source.Vk == OnTimeout.Continue ? OnTimeout.Continue : OnTimeout.Stop;
                AddRow(L.T("等不到時", "If it times out"), cboTimeout);
            }

            if (kind == ConditionKind.If)
            {
                // 如果：可以等一段時間，條件在這段時間內成立就走「如果」，時間到還不成立就走「否則」
                numIfWait = MainForm.NewNumber(0, 86400000, editing ? source.Param : 0, 0, 500);
                lblIfWait = AddRow(L.T("最多等（毫秒，0 = 只看一次）", "Wait at most (ms, 0 = check once)"), numIfWait);
                AddHint(L.T("有設等待時間時：每 0.1 秒看一次，條件一成立就做「如果」裡的動作；時間到還不成立，就做「否則」裡的動作。",
                    "With a wait time: checks every 0.1 s and runs the \"If\" actions as soon as the condition is true; if it is still false when the time is up, runs the \"Else\" actions."));
            }

            if (kind == ConditionKind.If && !editing)
            {
                chkElse = new CheckBox();
                chkElse.Text = L.T("加入「否則」區塊（條件不成立時做的事）", "Add an \"Else\" block (what to do when the condition is false)");
                chkElse.AutoSize = true;
                chkElse.Checked = true;
                AddWide(chkElse);
            }

            numDelay = MainForm.NewNumber(0, 3600000, editing ? source.Delay : 200, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);

            if (!editing && kind != ConditionKind.WaitColor)
                AddHint(L.T("清單裡有選取動作時，會把選取的那幾個動作包在裡面；沒有選取就插入空的區塊。", "If actions are selected in the list, they are wrapped inside the block; otherwise an empty block is inserted."));
            AddHint(L.T("顏色和圖片都是從螢幕畫面讀取的：播放時目標視窗必須看得到，不能被擋住或縮小。", "Colors and images are read from the screen, so during playback the target window must be visible, not covered or minimized."));
            AddButtons();
            if (editing) okButton.Text = L.T("確定", "OK");

            // 帶入原本的位置與顏色
            int color = 0;
            if (editing && source.IsColorCheck)
            {
                color = source.Data;
                screenX = source.X;
                screenY = source.Y;
                if (source.Win >= 0 && srcWin != null)
                {
                    WinId = source.Win;
                    relX = source.RelX;
                    relY = source.RelY;
                }
            }
            else
            {
                Point c = Cursor.Position;
                screenX = c.X;
                screenY = c.Y;
            }
            txtColor.Text = MacroEvent.ColorText(color);
            SetWindowLabel(WinId >= 0 ? srcWin.Describe() : "");
            if (rbWindow.Enabled) rbWindow.Checked = true;
            else rbScreen.Checked = true;
            ShowPosition();

            rbWindow.CheckedChanged += delegate { if (rbWindow.Checked) SwitchBase(true); };
            rbScreen.CheckedChanged += delegate { if (rbScreen.Checked) SwitchBase(false); };
            numX.ValueChanged += delegate { StorePosition(); };
            numY.ValueChanged += delegate { StorePosition(); };
            if (cboLoopMode != null) cboLoopMode.SelectedIndexChanged += delegate { UpdateFields(); };
            if (counter && rbSrcCounter != null) rbSrcCounter.Checked = true;
            else
            {
                rbSrcImage.Checked = image;
                rbSrcColor.Checked = !image;
            }
            rbSrcColor.CheckedChanged += delegate { UpdateFields(); };
            rbSrcImage.CheckedChanged += delegate { UpdateFields(); };
            if (rbSrcCounter != null) rbSrcCounter.CheckedChanged += delegate { UpdateFields(); };
            UpdateFields();
        }

        // 選項文字跟著「顏色 / 圖片」改變
        void UpdateTexts()
        {
            bool img = rbSrcImage.Checked;
            head.Text = CounterMode ? L.T("計數條件", "Counter condition")
                : img ? L.T("要找的圖片", "The image to find") : L.T("位置與顏色", "Position and color");
            if (kind == ConditionKind.WaitColor)
            {
                rbIs.Text = img ? L.T("等到圖片出現", "Wait until the image appears") : L.T("等到出現這個顏色", "Wait until this color appears");
                rbIsNot.Text = img ? L.T("等到圖片消失", "Wait until the image disappears") : L.T("等到這個顏色消失（不再是這個顏色）", "Wait until this color goes away");
            }
            else if (kind == ConditionKind.If)
            {
                rbIs.Text = img ? L.T("如果找到圖片", "If the image is found") : L.T("如果是這個顏色", "If it is this color");
                rbIsNot.Text = img ? L.T("如果沒找到圖片", "If the image is not found") : L.T("如果不是這個顏色", "If it is not this color");
            }
            else
            {
                rbIs.Text = img ? L.T("條件：找到圖片", "Condition: the image is found") : L.T("條件：是這個顏色", "Condition: it is this color");
                rbIsNot.Text = img ? L.T("條件：沒找到圖片", "Condition: the image is not found") : L.T("條件：不是這個顏色", "Condition: it is not this color");
            }
            if (kind == ConditionKind.WaitColor)
                Text = TitleFor(kind, source != null, img);
        }

        static FlowLayoutPanel RadioPanel()
        {
            FlowLayoutPanel p = new FlowLayoutPanel();
            p.AutoSize = true;
            p.FlowDirection = FlowDirection.TopDown;
            p.WrapContents = false;
            p.Margin = new Padding(0);
            return p;
        }

        static RadioButton NewRadio(string text)
        {
            RadioButton r = new RadioButton();
            r.Text = text;
            r.AutoSize = true;
            return r;
        }

        void SetWindowLabel(string describe)
        {
            if (describe == "")
            {
                rbWindow.Text = L.T("以視窗為基準（請先抓取位置）", "Relative to a window (pick a position first)");
                rbWindow.Enabled = false;
            }
            else
            {
                rbWindow.Text = L.T("以視窗為基準：", "Relative to window: ") + describe;
                rbWindow.Enabled = true;
            }
        }

        void UpdateFields()
        {
            bool cond = NeedsPosition;
            bool img = rbSrcImage.Checked;
            bool cnt = CounterMode;
            SuspendLayout();
            foreach (Control c in colorControls) c.Visible = !img && !cnt;
            foreach (Control c in imgSetup.Controls) c.Visible = img;
            foreach (Control c in counterControls) c.Visible = cnt;
            condPanel.Visible = !cnt;         // 計數用比較方式表示，不需要「是 / 不是」
            ResumeLayout();
            if (numIfWait != null)
            {
                // 計數不會自己改變，等待沒有意義
                numIfWait.Enabled = !cnt;
                lblIfWait.Enabled = !cnt;
            }
            UpdateTexts();
            foreach (Control c in condControls) c.Enabled = cond;
            imgSetup.SetEnabled(cond);
            if (WinId < 0 && WinRoot == IntPtr.Zero) rbWindow.Enabled = false;
            if (cboLoopMode != null)
            {
                bool count = cboLoopMode.SelectedIndex == LoopMode.Fixed;
                lblCount.Enabled = count;
                numCount.Enabled = count;
            }
        }

        void UpdateSwatch()
        {
            int rgb;
            swatch.BackColor = ParseColor(txtColor.Text, out rgb)
                ? Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF)
                : SystemColors.Control;
        }

        public static bool ParseColor(string text, out int rgb)
        {
            rgb = 0;
            string s = text.Trim().TrimStart('#');
            if (s.Length != 6) return false;
            return int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
        }

        void ShowPosition()
        {
            loading = true;
            try
            {
                numX.Value = Math.Max(numX.Minimum, Math.Min(numX.Maximum, rbWindow.Checked ? relX : screenX));
                numY.Value = Math.Max(numY.Minimum, Math.Min(numY.Maximum, rbWindow.Checked ? relY : screenY));
            }
            finally
            {
                loading = false;
            }
        }

        void StorePosition()
        {
            if (loading) return;
            if (rbWindow.Checked)
            {
                relX = (int)numX.Value;
                relY = (int)numY.Value;
            }
            else
            {
                screenX = (int)numX.Value;
                screenY = (int)numY.Value;
            }
        }

        IntPtr CurrentWindow()
        {
            if (WinRoot != IntPtr.Zero && Native.IsWindow(WinRoot)) return WinRoot;
            if (winRef != null && WinId >= 0) return Native.FindWindowFor(winRef, pidNames);
            return IntPtr.Zero;
        }

        void SwitchBase(bool toWindow)
        {
            IntPtr h = CurrentWindow();
            Native.POINT o = new Native.POINT();
            if (h != IntPtr.Zero && Native.ClientToScreen(h, ref o))
            {
                if (toWindow)
                {
                    relX = screenX - o.X;
                    relY = screenY - o.Y;
                }
                else
                {
                    screenX = relX + o.X;
                    screenY = relY + o.Y;
                }
            }
            ShowPosition();
        }

        void ApplyPick(Native.POINT pt, IntPtr root, int rgb)
        {
            screenX = pt.X;
            screenY = pt.Y;
            if (rgb >= 0) txtColor.Text = MacroEvent.ColorText(rgb);

            WinId = -1;
            winRef = null;
            WinRoot = IntPtr.Zero;
            Native.POINT o = new Native.POINT();
            if (root != IntPtr.Zero && Native.ClientToScreen(root, ref o))
            {
                WinRoot = root;
                relX = pt.X - o.X;
                relY = pt.Y - o.Y;
                SetWindowLabel(PointPicker.Describe(root, pidNames));
            }
            else
            {
                SetWindowLabel("");
            }
            loading = true;
            if (rbWindow.Enabled) rbWindow.Checked = true;
            else rbScreen.Checked = true;
            loading = false;
            ShowPosition();
            lblTest.Text = L.T("已抓取，可以按「測試」確認", "Picked. Press \"Test\" to check.");
        }

        // 現在讀一次那個位置的顏色（先把自己的視窗變透明，免得讀到自己）
        void RunTest()
        {
            int want;
            if (!ParseColor(txtColor.Text, out want))
            {
                lblTest.Text = L.T("顏色格式不對，請輸入像 #FF8800 這樣的值", "Invalid color. Enter a value like #FF8800");
                return;
            }
            Native.POINT p = new Native.POINT();
            if (rbWindow.Checked)
            {
                IntPtr h = CurrentWindow();
                if (h == IntPtr.Zero)
                {
                    lblTest.Text = L.T("找不到視窗，請確認它有開著", "Window not found. Make sure it is open.");
                    return;
                }
                p.X = relX;
                p.Y = relY;
                if (!Native.ClientToScreen(h, ref p))
                {
                    lblTest.Text = L.T("無法換算視窗裡的位置（視窗可能剛關掉），請重新抓取位置。", "Cannot convert the position in the window (it may have just closed). Pick the position again.");
                    return;
                }
            }
            else
            {
                p.X = screenX;
                p.Y = screenY;
            }

            // 測試中不能再按一次（DoEvents 會處理排著的點擊）；不管中間有沒有出錯，兩個視窗都要恢復
            btnTest.Enabled = false;
            int seen = -1;
            try
            {
                PointPicker.Ghost(this, true);
                if (Owner != null) PointPicker.Ghost(Owner, true);
                Application.DoEvents();
                Thread.Sleep(150);                  // 等畫面重畫，透明效果生效
                seen = Native.GetScreenColor(p.X, p.Y);
            }
            finally
            {
                if (Owner != null)
                {
                    try { PointPicker.Ghost(Owner, false); }
                    catch { }
                }
                try { PointPicker.Ghost(this, false); }
                catch { }
                btnTest.Enabled = true;
            }

            if (seen < 0)
            {
                lblTest.Text = L.T("讀不到這個位置的顏色（可能在螢幕外）", "Cannot read the color here (it may be off screen)");
                return;
            }
            bool same = MacroEvent.ColorsClose(seen, want, (int)numTol.Value);
            bool cond = rbIsNot.Checked ? !same : same;
            lblTest.Text = L.Fmt("現在是 {0}：條件{1}", "Now {0}: condition is {1}", MacroEvent.ColorText(seen), cond ? L.T("成立", "true") : L.T("不成立", "false"));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (picker.Active) return true;     // 抓取中不要讓 Esc / Enter 關掉對話框
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            picker.Stop();
            imgSetup.Dispose();
            base.OnFormClosed(e);
        }

        protected override bool ValidateInput()
        {
            int rgb;
            if (NeedsPosition && CounterMode)
            {
                if (MacroEvent.CleanCounterName(cboCntName.Text) == "")
                {
                    Warn(L.T("請輸入計數的名稱（大括號和冒號會被去掉，不能只有這些）。", "Enter the counter name (braces and colons are removed, so it cannot be only those)."));
                    return false;
                }
                return true;
            }
            if (NeedsPosition && ImageMode)
            {
                string err = imgSetup.Validate();
                if (err != "") { Warn(err); return false; }
                return true;
            }
            if (NeedsPosition && !ParseColor(txtColor.Text, out rgb))
            {
                Warn(L.T("顏色格式不對，請輸入像 #FF8800 這樣的值，或按「抓取位置和顏色」。", "Invalid color. Enter a value like #FF8800, or use \"Pick position and color\"."));
                return false;
            }
            return true;
        }

        // win：視窗編號（-1 = 螢幕座標）
        public MacroEvent BuildEvent(int win)
        {
            MacroEvent e = source != null ? source.Clone() : new MacroEvent();
            e.Type = kind == ConditionKind.WaitColor ? EventType.WaitColor
                   : kind == ConditionKind.If ? EventType.If : EventType.Loop;
            e.Delay = (int)numDelay.Value;
            e.Win = -1;
            e.X = 0; e.Y = 0; e.RelX = 0; e.RelY = 0;
            e.Data = 0; e.Scan = 0; e.Flags = 0; e.Vk = 0; e.Param = 0;
            e.Text = "";

            if (NeedsPosition && CounterMode)
            {
                string name = MacroEvent.CleanCounterName(cboCntName.Text);
                e.Text = MacroEvent.CounterCondText(name, cboCntOp.SelectedIndex, (long)numCntValue.Value);
            }
            else if (NeedsPosition && ImageMode)
            {
                imgSetup.Apply(e, win, 0, 0);
                e.Flags = rbIsNot.Checked ? EventFlag.Negate : 0;
            }
            else if (NeedsPosition)
            {
                int rgb;
                ParseColor(txtColor.Text, out rgb);
                e.Win = win;
                e.X = screenX;
                e.Y = screenY;
                if (win >= 0)
                {
                    e.RelX = relX;
                    e.RelY = relY;
                }
                e.Data = rgb;
                e.Scan = (int)numTol.Value;
                e.Flags = rbIsNot.Checked ? EventFlag.Negate : 0;
            }
            if (kind == ConditionKind.WaitColor)
            {
                e.Param = (int)numTimeout.Value;
                e.Vk = cboTimeout.SelectedIndex;
            }
            else if (kind == ConditionKind.Loop)
            {
                e.Vk = cboLoopMode.SelectedIndex;
                e.Param = (int)numCount.Value;
            }
            else
            {
                e.Param = CounterMode ? 0 : (int)numIfWait.Value;      // 如果：最多等幾毫秒（0 = 只看一次）
            }
            return e;
        }
    }
}
