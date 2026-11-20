using System;
using System.Drawing;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 找圖點擊：在畫面上找到圖片，點擊它（或只把游標移過去）
    // ------------------------------------------------------------------

    public class ImageClickForm : InsertDialogBase
    {
        readonly MacroEvent source;
        readonly ImageSetup setup;
        readonly ComboBox cboClick, cboNotFound;
        readonly NumericUpDown numDX, numDY, numWait, numDelay;

        public ImageClickForm(MacroEvent source, WindowRef srcWin)
            : base(source != null ? L.T("修改找圖點擊", "Edit find and click image") : L.T("插入找圖點擊", "Insert find and click image"))
        {
            this.source = source;
            bool editing = source != null && source.Type == EventType.ClickImage;
            ImageSpec spec = editing ? ImageSpec.Parse(source.Text) : null;

            setup = new ImageSetup(this, editing ? source : null, srcWin);
            setup.AddTo(AddRow, AddWide, editing ? source.Scan : 16, spec != null ? spec.Similarity : 95, spec != null && spec.IgnoreBackground);

            cboClick = new ComboBox();
            cboClick.DropDownStyle = ComboBoxStyle.DropDownList;
            cboClick.Width = 160;
            cboClick.Items.AddRange(new object[] { L.T("左鍵點擊", "Left click"), L.T("右鍵點擊", "Right click"),
                L.T("左鍵雙擊", "Double-click"), L.T("只把游標移過去", "Only move the cursor there") });
            cboClick.SelectedIndex = editing ? Math.Max(ClickKind.Left, Math.Min(ClickKind.MoveOnly, source.Data)) : ClickKind.Left;   // 選單順序就是 ClickKind
            AddRow(L.T("找到後", "When found"), cboClick);

            FlowLayoutPanel off = new FlowLayoutPanel();
            off.AutoSize = true;
            off.WrapContents = false;
            off.Margin = new Padding(0);
            numDX = MainForm.NewNumber(-2000, 2000, spec != null ? spec.ClickDX : 0, 0, 1);
            numDY = MainForm.NewNumber(-2000, 2000, spec != null ? spec.ClickDY : 0, 0, 1);
            numDX.Width = numDY.Width = 70;
            off.Controls.Add(MainForm.NewLabel("X"));
            off.Controls.Add(numDX);
            off.Controls.Add(MainForm.NewLabel("Y"));
            off.Controls.Add(numDY);
            AddRow(L.T("點擊位置（相對圖片中心，0 = 正中間）", "Click position (from the image center; 0 = center)"), off);
            // 偏移是主要那張圖截圖時的像素，播放時照縮放換算：在別的縮放下量的數字要先換算回來
            lblOffNote = MainForm.NewLabel("");
            lblOffNote.ForeColor = SystemColors.GrayText;
            off.Controls.Add(lblOffNote);
            numDX.ValueChanged += delegate { ShowOffsetNote(); };
            numDY.ValueChanged += delegate { ShowOffsetNote(); };
            ShowOffsetNote();

            numWait = MainForm.NewNumber(0, 86400000, editing ? source.Param : 5000, 0, 500);
            AddRow(L.T("最多等（毫秒，0 = 只找一次）", "Wait at most (ms, 0 = search once)"), numWait);
            cboNotFound = new ComboBox();
            cboNotFound.DropDownStyle = ComboBoxStyle.DropDownList;
            cboNotFound.Width = 200;
            cboNotFound.Items.AddRange(new object[] { L.T("停止播放", "Stop playback"), L.T("繼續下一個動作", "Continue with the next action") });
            cboNotFound.SelectedIndex = editing && source.Vk == OnTimeout.Continue ? OnTimeout.Continue : OnTimeout.Stop;
            AddRow(L.T("找不到時", "If not found"), cboNotFound);

            numDelay = MainForm.NewNumber(0, 3600000, editing ? source.Delay : 200, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);

            AddHint(L.T("每 0.1 秒找一次，找到就點。「點擊偏移」與「滑鼠擬人移動」的設定也會套用。",
                "Searches every 0.1 s and clicks as soon as the image is found. The click offset and human-like mouse settings also apply."));
            AddHint(L.T("圖片是從螢幕畫面找的：播放時目標視窗必須看得到。換到縮放比例不同的電腦（例如 100% → 150%）時，在那台電腦按「截取圖片…」選「是」加一張那個縮放用的圖，原本的圖會保留。",
                "The image is searched on the screen, so the target window must be visible. On a computer with different display scaling (e.g. 100% → 150%), press \"Capture image…\" there and choose \"Yes\" to add an image for that scaling; the existing image is kept."));
            AddButtons();
            if (editing) okButton.Text = L.T("確定", "OK");
        }

        internal ImageSetup Setup { get { return setup; } }

        Label lblOffNote;

        void ShowOffsetNote()
        {
            int d = setup.PrimaryDpi;
            lblOffNote.Text = (numDX.Value != 0 || numDY.Value != 0) && d > 0
                ? L.Fmt("（主要那張圖的像素，縮放 {0}%；播放時照縮放換算）", "(pixels of the main image, {0}% scaling; scaled during playback)", ImageSpec.ScalePct(d))
                : "";
        }

        protected override bool ValidateInput()
        {
            string err = setup.Validate();
            if (err != "")
            {
                Warn(err);
                return false;
            }
            return true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            setup.Dispose();
            base.OnFormClosed(e);
        }

        // win：視窗編號（-1 = 螢幕座標）
        public MacroEvent BuildEvent(int win)
        {
            MacroEvent e = source != null ? source.Clone() : new MacroEvent();
            e.Type = EventType.ClickImage;
            e.Delay = (int)numDelay.Value;
            e.Data = cboClick.SelectedIndex;
            e.Param = (int)numWait.Value;
            e.Vk = cboNotFound.SelectedIndex;
            e.Flags = 0;
            setup.Apply(e, win, (int)numDX.Value, (int)numDY.Value);
            return e;
        }
    }
}
