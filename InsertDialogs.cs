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
    // 插入對話框的共用部分
    // ------------------------------------------------------------------

    public class InsertDialogBase : Form
    {
        protected TableLayoutPanel table;
        protected Button okButton;
        FlowLayoutPanel buttonBar;
        Panel scroller;
        bool loaded;            // 對話框比螢幕高時，內容放進可捲動的面板，按鈕固定在最下面

        protected InsertDialogBase(string title)
        {
            Text = title;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = L.UiFont();
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(0, 0, 10, 10);

            table = new TableLayoutPanel();
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnCount = 2;
            table.Location = new Point(10, 10);
            Controls.Add(table);
            UiFit.WrapLabels(this, table);
        }

        protected Label AddRow(string label, Control control)
        {
            Label l = MainForm.NewLabel(label);
            control.Margin = new Padding(3, 3, 3, 3);
            table.Controls.Add(l);
            table.Controls.Add(control);
            return l;
        }

        protected void AddWide(Control control)
        {
            table.Controls.Add(control);
            table.SetColumnSpan(control, 2);
        }

        protected Label AddHint(string text)
        {
            Label l = MainForm.NewLabel(text);
            l.ForeColor = SystemColors.GrayText;
            l.MaximumSize = new Size(460, 0);
            AddWide(l);
            return l;
        }

        protected void AddButtons()
        {
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.AutoSize = true;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;
            buttons.Margin = new Padding(0, 8, 0, 0);
            Button cancel = new Button();
            cancel.Text = L.T("取消", "Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            okButton = new Button();
            okButton.Text = L.T("插入", "Insert");
            okButton.Click += delegate
            {
                if (ValidateInput()) DialogResult = DialogResult.OK;
            };
            UiFit.Buttons(okButton, cancel);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(okButton);
            AddWide(buttons);
            buttonBar = buttons;
            AcceptButton = okButton;
            CancelButton = cancel;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            loaded = true;
            FitScreen();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (loaded) FitScreen();     // 切換選項後內容變多，也可能超出螢幕
        }

        // 太高就改成：內容可捲動、按鈕固定在底部，整個對話框不超出工作區（不含工作列）
        void FitScreen()
        {
            if (scroller != null) return;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            if (Height <= wa.Height) return;
            SuspendLayout();
            int width = Width;
            AutoSize = false;
            scroller = new Panel();
            scroller.AutoScroll = true;
            scroller.Dock = DockStyle.Fill;
            scroller.AutoScrollMargin = new Size(0, 10);
            Controls.Remove(table);
            scroller.Controls.Add(table);
            Controls.Add(scroller);
            if (buttonBar != null)
            {
                table.Controls.Remove(buttonBar);
                buttonBar.Dock = DockStyle.Bottom;
                buttonBar.Margin = new Padding(0);
                buttonBar.Padding = new Padding(0, 6, 0, 0);
                Controls.Add(buttonBar);            // 後加的先停靠：先佔住底部，捲動面板再填滿剩下的
            }
            Width = width + SystemInformation.VerticalScrollBarWidth;
            Height = wa.Height;
            Top = wa.Top;
            if (Right > wa.Right) Left = Math.Max(wa.Left, wa.Right - Width);
            GuardWheel(scroller);
            ResumeLayout(true);
        }

        // 捲動時滑鼠剛好經過數字框或下拉選單，不要改到它的值：沒有游標在裡面就改成捲動整頁
        void GuardWheel(Control c)
        {
            foreach (Control child in c.Controls)
            {
                if (child is NumericUpDown || child is ComboBox) child.MouseWheel += WheelToPage;
                GuardWheel(child);
            }
        }

        void WheelToPage(object sender, MouseEventArgs e)
        {
            Control c = (Control)sender;
            if (c.ContainsFocus || scroller == null) return;
            HandledMouseEventArgs h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;
            // Windows 設成「一次捲動一整個畫面」時，MouseWheelScrollLines 是 -1：改捲動可見的高度
            int lines = SystemInformation.MouseWheelScrollLines;
            int step = lines < 0 ? scroller.ClientSize.Height : lines * c.Font.Height;
            int y = -scroller.AutoScrollPosition.Y - e.Delta * step / 120;
            scroller.AutoScrollPosition = new Point(0, Math.Max(0, y));
        }

        protected virtual bool ValidateInput()
        {
            return true;
        }

        protected void Warn(string text)
        {
            MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // 建立一個按鍵動作（掃描碼與延伸鍵旗標自動算好）
        public static MacroEvent KeyEvent(EventType type, Keys key, int delay)
        {
            MacroEvent e = new MacroEvent();
            e.Type = type;
            e.Vk = (int)key;
            e.Scan = (int)Native.MapVirtualKey((uint)key, 0);
            e.Flags = Native.IsExtendedKey(key) ? EventFlag.ExtendedKey : 0;
            e.Delay = delay;
            return e;
        }
    }

    // ------------------------------------------------------------------
    // 抓取位置時跟著滑鼠的小提示（不搶焦點、滑鼠可穿透）
    // ------------------------------------------------------------------

    public class PickTip : Form
    {
        Label label;

        public PickTip()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = SystemColors.Info;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(8, 6, 8, 6);
            Font = L.UiFont();
            Opacity = 0.95;

            label = new Label();
            label.AutoSize = true;
            label.ForeColor = SystemColors.InfoText;
            label.Location = new Point(8, 6);
            label.MaximumSize = new Size(420, 0);
            Controls.Add(label);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080      // WS_EX_TOOLWINDOW
                            | 0x08000000      // WS_EX_NOACTIVATE
                            | 0x00000020;     // WS_EX_TRANSPARENT（滑鼠穿透）
                return cp;
            }
        }

        public void SetText(string text)
        {
            if (label.Text != text) label.Text = text;
        }

        Panel swatch;

        // 在文字右邊顯示一塊顏色（rgb < 0 表示讀不到）
        public void SetColor(int rgb)
        {
            if (swatch == null)
            {
                swatch = new Panel();
                swatch.Size = new Size(30, 30);
                swatch.BorderStyle = BorderStyle.FixedSingle;
                Controls.Add(swatch);
            }
            swatch.BackColor = rgb >= 0
                ? Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF)
                : SystemColors.Control;
            swatch.Location = new Point(label.Right + 10, 6);
        }

        // 放在游標右下方，靠近螢幕邊緣時改放到另一邊
        public void FollowCursor(Point cursor)
        {
            Rectangle wa = Screen.FromPoint(cursor).WorkingArea;
            int x = cursor.X + 20;
            int y = cursor.Y + 20;
            if (x + Width > wa.Right) x = cursor.X - Width - 12;
            if (y + Height > wa.Bottom) y = cursor.Y - Height - 12;
            Location = new Point(x, y);
        }
    }

    // ------------------------------------------------------------------
    // 插入滑鼠動作
    // ------------------------------------------------------------------

    public class InsertMouseForm : InsertDialogBase
    {
        // 用方法而不是靜態欄位，確保在選好介面語言之後才建立
        static string[] ActionNames()
        {
            return new string[] {
                L.T("左鍵點一下", "Left click"), L.T("左鍵點兩下", "Left double-click"), L.T("右鍵點一下", "Right click"), L.T("中鍵點一下", "Middle click"),
                L.T("只移動滑鼠", "Move mouse only"), L.T("左鍵按下（不放開，用來拖曳）", "Left button down (hold, for dragging)"), L.T("左鍵放開", "Left button up"), L.T("滾輪", "Wheel")
            };
        }
        const int ActMove = 4, ActWheel = 7;

        ComboBox cboAction;
        NumericUpDown numWheel, numX, numY, numDelay, numRepeat, numInterval;
        Label lblWheel, lblX, lblY, lblRepeat, lblInterval;
        RadioButton rbWindow, rbScreen, rbCursor;
        Button btnPick;

        // 位置：兩組座標都記著，依「基準」顯示其中一組
        int screenX, screenY, relX, relY;
        bool loading;

        // 結果：沿用巨集裡已有的視窗（WinId），或剛抓到的視窗（WinRoot）
        public int WinId = -1;
        public IntPtr WinRoot = IntPtr.Zero;

        // 抓取位置
        PointPicker picker;
        Dictionary<uint, string> pidNames = new Dictionary<uint, string>();

        public bool UseWindow
        {
            get { return rbWindow.Checked; }
        }

        public bool UseCursor
        {
            get { return rbCursor.Checked; }
        }

        // prev：插入位置之前最近的一個滑鼠動作，用來預先帶入位置；可以是 null
        public InsertMouseForm(MacroEvent prev, WindowRef prevWin) : base(L.T("插入滑鼠動作", "Insert mouse action"))
        {
            picker = new PointPicker(this, false, ApplyPick);
            cboAction = new ComboBox();
            cboAction.DropDownStyle = ComboBoxStyle.DropDownList;
            cboAction.Width = 260;
            cboAction.Items.AddRange(ActionNames());
            cboAction.SelectedIndex = 0;
            AddRow(L.T("動作", "Action"), cboAction);

            numWheel = MainForm.NewNumber(-100, 100, 1, 0, 1);
            lblWheel = AddRow(L.T("滾輪格數（正數往上，負數往下）", "Wheel notches (positive = up, negative = down)"), numWheel);

            btnPick = new Button();
            btnPick.Text = L.T("抓取位置…（移到目標後按 Ctrl）", "Pick position… (move to the target, then press Ctrl)");
            btnPick.AutoSize = true;
            btnPick.Click += delegate { picker.Start(); };
            AddWide(btnPick);

            rbWindow = new RadioButton();
            rbWindow.AutoSize = true;
            rbScreen = new RadioButton();
            rbScreen.AutoSize = true;
            rbScreen.Text = L.T("螢幕絕對座標", "Absolute screen coordinates");
            rbCursor = new RadioButton();
            rbCursor.AutoSize = true;
            rbCursor.Text = L.T("目前游標位置（播放時不移動滑鼠，由你自己移動）", "Current cursor position (mouse is not moved; you move it yourself)");
            AddWide(rbWindow);
            AddWide(rbScreen);
            AddWide(rbCursor);

            numX = MainForm.NewNumber(-100000, 100000, 0, 0, 1);
            numY = MainForm.NewNumber(-100000, 100000, 0, 0, 1);
            lblX = AddRow("X", numX);
            lblY = AddRow("Y", numY);

            numRepeat = MainForm.NewNumber(1, 100000, 1, 0, 1);
            lblRepeat = AddRow(L.T("點幾次", "Clicks"), numRepeat);
            numInterval = MainForm.NewNumber(0, 3600000, 100, 0, 10);
            lblInterval = AddRow(L.T("每次間隔（毫秒）", "Interval (ms)"), numInterval);

            numDelay = MainForm.NewNumber(0, 3600000, 300, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);
            AddHint(L.T("指定位置時，點擊會先移到該位置再按下、放開。", "With a position, a click first moves there, then presses and releases.")
                + L.T("\n連點器：位置選「目前游標位置」，再把這一格的重複次數設成 0（無限），用熱鍵開始 / 停止。", "\nAuto-clicker: choose \"Current cursor position\", set this slot's repeat count to 0 (forever), and start / stop it with its hotkey."));
            AddButtons();

            // 預先帶入位置
            bool startAtCursor = prev != null && prev.Win == MacroEvent.AtCursor;
            if (prev != null && !startAtCursor)
            {
                screenX = prev.X;
                screenY = prev.Y;
                if (prev.Win >= 0 && prevWin != null)
                {
                    WinId = prev.Win;
                    relX = prev.RelX;
                    relY = prev.RelY;
                    SetWindowLabel(prevWin.Describe());
                }
            }
            else
            {
                Point c = Cursor.Position;
                screenX = c.X;
                screenY = c.Y;
            }
            if (WinId < 0) SetWindowLabel("");
            if (startAtCursor) rbCursor.Checked = true;
            else if (rbWindow.Enabled) rbWindow.Checked = true;
            else rbScreen.Checked = true;
            ShowPosition();

            cboAction.SelectedIndexChanged += delegate { UpdateFields(); };
            rbCursor.CheckedChanged += delegate { UpdateFields(); };
            rbWindow.CheckedChanged += delegate { if (rbWindow.Checked) SwitchBase(true); };
            rbScreen.CheckedChanged += delegate { if (rbScreen.Checked) SwitchBase(false); };
            numX.ValueChanged += delegate { StorePosition(); };
            numY.ValueChanged += delegate { StorePosition(); };
            UpdateFields();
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

        bool Repeatable
        {
            get
            {
                int a = cboAction.SelectedIndex;
                return a <= 3 || a == ActWheel;    // 點擊與滾輪可以重複
            }
        }

        void UpdateFields()
        {
            bool wheel = cboAction.SelectedIndex == ActWheel;
            lblWheel.Visible = wheel;
            numWheel.Visible = wheel;
            bool xy = !rbCursor.Checked;
            lblX.Enabled = xy;
            numX.Enabled = xy;
            lblY.Enabled = xy;
            numY.Enabled = xy;
            bool rep = Repeatable;
            lblRepeat.Enabled = rep;
            numRepeat.Enabled = rep;
            lblInterval.Enabled = rep;
            numInterval.Enabled = rep;
        }

        void ShowPosition()
        {
            loading = true;
            try
            {
                numX.Value = Clamp(numX, rbWindow.Checked ? relX : screenX);
                numY.Value = Clamp(numY, rbWindow.Checked ? relY : screenY);
            }
            finally
            {
                loading = false;
            }
        }

        static decimal Clamp(NumericUpDown n, int v)
        {
            return Math.Max(n.Minimum, Math.Min(n.Maximum, v));
        }

        void StorePosition()
        {
            if (loading) return;
            if (rbCursor.Checked) return;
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

        // 切換基準時，視窗還開著就重新換算，讓兩組座標指向同一點
        void SwitchBase(bool toWindow)
        {
            if (rbCursor.Checked) return;
            if (WinRoot != IntPtr.Zero && Native.IsWindow(WinRoot))
            {
                Native.POINT o = new Native.POINT();
                if (Native.ClientToScreen(WinRoot, ref o))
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
            }
            ShowPosition();
        }

        // ---------- 抓取位置 ----------

        void ApplyPick(Native.POINT pt, IntPtr root, int rgb)
        {
            screenX = pt.X;
            screenY = pt.Y;
            WinId = -1;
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
            rbWindow.Checked = rbWindow.Enabled;
            rbScreen.Checked = !rbWindow.Enabled;
            loading = false;
            ShowPosition();
        }

        // 抓取中不要讓 Esc / Enter 關掉對話框
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (picker.Active) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            picker.Stop();
            base.OnFormClosed(e);
        }

        // ---------- 產生動作 ----------

        MacroEvent Make(EventType type, int delay, int win)
        {
            MacroEvent e = new MacroEvent();
            e.Type = type;
            e.Delay = delay;
            e.Win = win;
            if (win == MacroEvent.AtCursor) return e;
            e.X = screenX;
            e.Y = screenY;
            if (win >= 0)
            {
                e.RelX = relX;
                e.RelY = relY;
            }
            return e;
        }

        // win：視窗編號（-1 = 螢幕座標，MacroEvent.AtCursor = 目前游標位置）
        public List<MacroEvent> BuildEvents(int win)
        {
            List<MacroEvent> r = new List<MacroEvent>();
            bool atCursor = win == MacroEvent.AtCursor;
            int next = (int)numDelay.Value;
            if (!atCursor)
            {
                r.Add(Make(EventType.MouseMove, next, win));
                next = 30;
            }

            int repeat = Repeatable ? (int)numRepeat.Value : 1;
            for (int i = 0; i < repeat; i++)
            {
                if (i > 0) next = (int)numInterval.Value;
                switch (cboAction.SelectedIndex)
                {
                    case 0:
                        r.Add(Make(EventType.LeftDown, next, win));
                        r.Add(Make(EventType.LeftUp, 60, win));
                        break;
                    case 1:
                        r.Add(Make(EventType.LeftDown, next, win));
                        r.Add(Make(EventType.LeftUp, 60, win));
                        r.Add(Make(EventType.LeftDown, 80, win));
                        r.Add(Make(EventType.LeftUp, 60, win));
                        break;
                    case 2:
                        r.Add(Make(EventType.RightDown, next, win));
                        r.Add(Make(EventType.RightUp, 60, win));
                        break;
                    case 3:
                        r.Add(Make(EventType.MiddleDown, next, win));
                        r.Add(Make(EventType.MiddleUp, 60, win));
                        break;
                    case ActMove:
                        break;
                    case 5:
                        r.Add(Make(EventType.LeftDown, next, win));
                        break;
                    case 6:
                        r.Add(Make(EventType.LeftUp, next, win));
                        break;
                    case ActWheel:
                        MacroEvent w = Make(EventType.Wheel, next, win);
                        w.Data = (int)numWheel.Value * 120;
                        r.Add(w);
                        break;
                }
            }
            return r;
        }

        protected override bool ValidateInput()
        {
            if (cboAction.SelectedIndex == ActWheel && numWheel.Value == 0)
            {
                Warn(L.T("滾輪格數不能是 0。", "Wheel notches cannot be 0."));
                return false;
            }
            if (cboAction.SelectedIndex == ActMove && rbCursor.Checked)
            {
                Warn(L.T("「只移動滑鼠」需要指定位置，不能選「目前游標位置」。", "\"Move mouse only\" needs a position; it cannot use \"Current cursor position\"."));
                return false;
            }
            return true;
        }
    }

    // ------------------------------------------------------------------
    // 插入鍵盤動作：按鍵（可加 Ctrl/Shift/Alt/Win），或直接輸入一段文字
    // ------------------------------------------------------------------

    public class InsertKeyForm : InsertDialogBase
    {
        class KeyItem
        {
            public Keys Key;
            public string Name;
            public KeyItem(Keys k, string n) { Key = k; Name = n; }
            public override string ToString() { return Name; }
        }

        RadioButton rbKey, rbText;
        TextBox txtKey, txtText;
        ComboBox cboKeys, cboMode;
        CheckBox chkCtrl, chkShift, chkAlt, chkWin;
        NumericUpDown numRepeat, numInterval, numCharGap, numDelay;
        List<Control> keyControls = new List<Control>();
        List<Control> textControls = new List<Control>();
        List<Control> modControls = new List<Control>();
        Keys key = Keys.None;

        public InsertKeyForm() : base(L.T("插入鍵盤動作", "Insert keyboard action"))
        {
            rbKey = new RadioButton();
            rbKey.Text = L.T("按鍵（例如 Enter、Ctrl+S、Alt+Tab）", "Key (for example Enter, Ctrl+S, Alt+Tab)");
            rbKey.AutoSize = true;
            rbKey.Checked = true;
            rbText = new RadioButton();
            rbText.Text = L.T("輸入一段文字（中文也可以）", "Type text (any language)");
            rbText.AutoSize = true;
            AddWide(rbKey);

            // ---- 按鍵 ----
            txtKey = new TextBox();
            txtKey.ReadOnly = true;
            txtKey.Width = 200;
            txtKey.BackColor = SystemColors.Window;
            txtKey.PreviewKeyDown += delegate(object s, PreviewKeyDownEventArgs e) { e.IsInputKey = true; };
            txtKey.KeyDown += TxtKey_KeyDown;
            keyControls.Add(AddRow(L.T("按鍵（點這裡後按下按鍵）", "Key (click here, then press the key)"), txtKey));
            keyControls.Add(txtKey);

            cboKeys = new ComboBox();
            cboKeys.DropDownStyle = ComboBoxStyle.DropDownList;
            cboKeys.Width = 200;
            cboKeys.Items.Add(L.T("（從清單選）", "(choose from list)"));
            foreach (KeyItem k in SpecialKeys()) cboKeys.Items.Add(k);
            cboKeys.SelectedIndex = 0;
            cboKeys.SelectedIndexChanged += delegate
            {
                KeyItem k = cboKeys.SelectedItem as KeyItem;
                if (k != null) SetKey(k.Key);
            };
            keyControls.Add(AddRow(L.T("或從清單選", "Or choose from list"), cboKeys));
            keyControls.Add(cboKeys);

            FlowLayoutPanel mods = new FlowLayoutPanel();
            mods.AutoSize = true;
            mods.WrapContents = false;
            mods.Margin = new Padding(0);
            chkCtrl = ModCheck("Ctrl");
            chkShift = ModCheck("Shift");
            chkAlt = ModCheck("Alt");
            chkWin = ModCheck("Win");
            mods.Controls.AddRange(new Control[] { chkCtrl, chkShift, chkAlt, chkWin });
            Label lblMods = AddRow(L.T("同時按住", "Hold down"), mods);
            keyControls.Add(lblMods);
            modControls.AddRange(new Control[] { lblMods, chkCtrl, chkShift, chkAlt, chkWin });

            cboMode = new ComboBox();
            cboMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cboMode.Width = 200;
            cboMode.Items.AddRange(new object[] { L.T("按一下（按下再放開）", "Press (down and up)"), L.T("只按下（不放開）", "Key down only (hold)"), L.T("只放開", "Key up only") });
            cboMode.SelectedIndex = 0;
            cboMode.SelectedIndexChanged += delegate { UpdateFields(); };
            keyControls.Add(AddRow(L.T("動作", "Action"), cboMode));
            keyControls.Add(cboMode);

            numRepeat = MainForm.NewNumber(1, 1000, 1, 0, 1);
            Label lblRepeat = AddRow(L.T("按幾次", "Times"), numRepeat);
            numInterval = MainForm.NewNumber(0, 60000, 100, 0, 10);
            Label lblInterval = AddRow(L.T("每次間隔（毫秒）", "Interval (ms)"), numInterval);
            keyControls.AddRange(new Control[] { lblRepeat, numRepeat, lblInterval, numInterval });

            // ---- 文字 ----
            AddWide(rbText);
            txtText = new TextBox();
            txtText.Multiline = true;
            txtText.AcceptsReturn = true;
            txtText.ScrollBars = ScrollBars.Vertical;
            txtText.Width = 300;
            txtText.Height = 80;
            textControls.Add(AddRow(L.T("文字（換行會按 Enter）", "Text (line breaks press Enter)"), txtText));
            textControls.Add(txtText);
            numCharGap = MainForm.NewNumber(0, 10000, 20, 0, 10);
            textControls.Add(AddRow(L.T("每個字間隔（毫秒）", "Delay per character (ms)"), numCharGap));
            textControls.Add(numCharGap);

            numDelay = MainForm.NewNumber(0, 3600000, 200, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);
            AddHint(L.T("輸入文字不經過輸入法，直接把字送給目前的視窗；記得先插入一個點擊，讓目標視窗取得焦點。", "Text is sent directly to the active window, bypassing the input method. Insert a click first so the target window has focus."));
            AddButtons();

            rbKey.CheckedChanged += delegate { UpdateFields(); };
            rbText.CheckedChanged += delegate { UpdateFields(); };
            UpdateFields();
        }

        static CheckBox ModCheck(string text)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.AutoSize = true;
            c.Margin = new Padding(3, 5, 8, 3);
            return c;
        }

        static KeyItem[] SpecialKeys()
        {
            List<KeyItem> r = new List<KeyItem>();
            r.Add(new KeyItem(Keys.Enter, "Enter"));
            r.Add(new KeyItem(Keys.Tab, "Tab"));
            r.Add(new KeyItem(Keys.Escape, "Esc"));
            r.Add(new KeyItem(Keys.Space, L.T("空白鍵", "Space")));
            r.Add(new KeyItem(Keys.Back, "Backspace"));
            r.Add(new KeyItem(Keys.Delete, "Delete"));
            r.Add(new KeyItem(Keys.Insert, "Insert"));
            r.Add(new KeyItem(Keys.Home, "Home"));
            r.Add(new KeyItem(Keys.End, "End"));
            r.Add(new KeyItem(Keys.PageUp, "PageUp"));
            r.Add(new KeyItem(Keys.PageDown, "PageDown"));
            r.Add(new KeyItem(Keys.Up, "↑"));
            r.Add(new KeyItem(Keys.Down, "↓"));
            r.Add(new KeyItem(Keys.Left, "←"));
            r.Add(new KeyItem(Keys.Right, "→"));
            for (int i = 0; i < 12; i++)
                r.Add(new KeyItem(Keys.F1 + i, "F" + (i + 1)));
            r.Add(new KeyItem(Keys.LWin, "Win"));
            r.Add(new KeyItem(Keys.Apps, L.T("選單鍵", "Menu key")));
            r.Add(new KeyItem(Keys.PrintScreen, "PrintScreen"));
            r.Add(new KeyItem(Keys.LControlKey, L.T("Ctrl（單獨）", "Ctrl (alone)")));
            r.Add(new KeyItem(Keys.LShiftKey, L.T("Shift（單獨）", "Shift (alone)")));
            r.Add(new KeyItem(Keys.LMenu, L.T("Alt（單獨）", "Alt (alone)")));
            return r.ToArray();
        }

        void SetKey(Keys k)
        {
            key = k;
            txtKey.Text = k.ToString();
        }

        void TxtKey_KeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Keys k = e.KeyCode;
            // 修飾鍵本身：當成單獨的按鍵，不改「同時按住」的勾選
            if (k == Keys.ControlKey) { SetKey(Keys.LControlKey); return; }
            if (k == Keys.ShiftKey) { SetKey(Keys.LShiftKey); return; }
            if (k == Keys.Menu) { SetKey(Keys.LMenu); return; }
            if (k == Keys.None) return;
            SetKey(k);
            chkCtrl.Checked = e.Control;
            chkShift.Checked = e.Shift;
            chkAlt.Checked = e.Alt;
            cboKeys.SelectedIndex = 0;
        }

        void UpdateFields()
        {
            bool keyMode = rbKey.Checked;
            bool press = cboMode.SelectedIndex == 0;
            foreach (Control c in keyControls) c.Enabled = keyMode;
            foreach (Control c in textControls) c.Enabled = !keyMode;
            // 只按下 / 只放開：不加修飾鍵、不重複
            foreach (Control c in modControls) c.Enabled = keyMode && press;
            numRepeat.Enabled = keyMode && press;
            numInterval.Enabled = keyMode && press;
        }

        protected override bool ValidateInput()
        {
            if (rbKey.Checked && key == Keys.None)
            {
                Warn(L.T("請先選擇按鍵：點一下「按鍵」欄位後按下鍵盤上的鍵，或從清單選。", "Choose a key first: click the \"Key\" box and press a key, or choose one from the list."));
                return false;
            }
            if (rbText.Checked && txtText.Text == "")
            {
                Warn(L.T("請輸入要打的文字。", "Enter the text to type."));
                return false;
            }
            return true;
        }

        public List<MacroEvent> BuildEvents()
        {
            List<MacroEvent> r = new List<MacroEvent>();
            int delay = (int)numDelay.Value;

            if (rbText.Checked)
            {
                MacroEvent t = new MacroEvent();
                t.Type = EventType.TypeText;
                t.Text = txtText.Text.Replace("\r\n", "\n").Replace("\r", "\n");
                t.Data = (int)numCharGap.Value;
                t.Delay = delay;
                r.Add(t);
                return r;
            }

            if (cboMode.SelectedIndex == 1)
            {
                r.Add(KeyEvent(EventType.KeyDown, key, delay));
                return r;
            }
            if (cboMode.SelectedIndex == 2)
            {
                r.Add(KeyEvent(EventType.KeyUp, key, delay));
                return r;
            }

            List<Keys> mods = new List<Keys>();
            if (chkCtrl.Checked) mods.Add(Keys.LControlKey);
            if (chkAlt.Checked) mods.Add(Keys.LMenu);
            if (chkShift.Checked) mods.Add(Keys.LShiftKey);
            if (chkWin.Checked) mods.Add(Keys.LWin);
            mods.Remove(key);   // 例如按鍵本身就是 Ctrl

            int next = delay;
            foreach (Keys m in mods)
            {
                r.Add(KeyEvent(EventType.KeyDown, m, next));
                next = 30;
            }
            int repeat = (int)numRepeat.Value;
            for (int i = 0; i < repeat; i++)
            {
                if (i > 0) next = (int)numInterval.Value;
                r.Add(KeyEvent(EventType.KeyDown, key, next));
                r.Add(KeyEvent(EventType.KeyUp, key, 40));
                next = 30;
            }
            for (int i = mods.Count - 1; i >= 0; i--)
            {
                r.Add(KeyEvent(EventType.KeyUp, mods[i], 30));
            }
            return r;
        }
    }
}
