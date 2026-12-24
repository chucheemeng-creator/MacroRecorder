using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 找圖設定的共用介面（等待圖片 / 如果 / 迴圈 / 找圖點擊 都用這一組）：
    //   截取圖片、預覽、搜尋範圍、相似度、容差、測試
    // ------------------------------------------------------------------

    internal class ImageSetup
    {
        public const int DefaultMargin = 50;     // 「截圖位置附近」：上下左右各多 50 像素

        readonly Form dialog;
        readonly Dictionary<uint, string> pidNames = new Dictionary<uint, string>();
        readonly uint myPid = (uint)Process.GetCurrentProcess().Id;

        ImageTemplate tpl;
        string base64 = "";
        Rectangle captured = Rectangle.Empty;    // 截圖的位置（螢幕座標），「附近」用
        int dpi;                                 // 截圖時那個螢幕的 DPI（0 = 不知道）
        // 其他縮放下截的圖（主要的圖是 tpl / base64 / dpi；範圍用主要的圖截圖時的單位）
        readonly List<ImageVariant> extras = new List<ImageVariant>();
        readonly List<ImageTemplate> extraTpls = new List<ImageTemplate>();
        int shown;                               // 預覽哪一張：0 = 主要的圖，1… = extras

        // 範圍：0 指定範圍、1 整個視窗、2 整個螢幕
        int mode;
        Rectangle screenRect;                    // 指定範圍（螢幕座標）
        Point relPos;                            // 指定範圍左上角（視窗內座標）
        bool relKnown;

        // 視窗：截圖時抓到的（WinRoot），或修改時動作原本用的（WinId / winRef）
        public IntPtr WinRoot = IntPtr.Zero;
        public int WinId = -1;
        WindowRef winRef;

        Button btnCapture, btnRegion, btnNear, btnTest, btnDelVar;
        ComboBox cboVar;
        PictureBox pic;
        Label lblSize, lblRegion, lblTest;
        ComboBox cboRegion;
        NumericUpDown numSim, numTol;
        CheckBox chkIgnoreBg;
        public readonly List<Control> Controls = new List<Control>();
        bool loading;

        public ImageSetup(Form dialog, MacroEvent source, WindowRef srcWin)
        {
            this.dialog = dialog;
            ImageSpec spec = source != null && source.IsImage ? ImageSpec.Parse(source.Text) : null;
            if (spec != null)
            {
                tpl = ImageTemplate.FromBase64(spec.Base64);
                if (tpl != null) base64 = spec.Base64;
                dpi = spec.Dpi;
                textThr = spec.TextThreshold;
                foreach (ImageVariant v in spec.Extra)
                {
                    ImageTemplate t = ImageTemplate.FromBase64(v.Base64);
                    if (t == null) continue;
                    extras.Add(v.Clone());
                    extraTpls.Add(t);
                }
                if (source.Win >= 0 && srcWin != null)
                {
                    WinId = source.Win;
                    winRef = srcWin;
                }
                if (spec.RegionW <= 0 || spec.RegionH <= 0) mode = source.Win >= 0 && winRef != null ? 1 : 2;
                else
                {
                    mode = 0;
                    screenRect = new Rectangle(source.X, source.Y, spec.RegionW, spec.RegionH);
                    if (source.Win >= 0 && winRef != null)
                    {
                        relPos = new Point(source.RelX, source.RelY);
                        relKnown = true;
                        // 視窗開著的話，用視窗目前的位置換算螢幕座標
                        Native.POINT o;
                        if (WindowOrigin(out o)) screenRect.Location = new Point(o.X + relPos.X, o.Y + relPos.Y);
                    }
                }
            }
            else mode = 2;
        }

        public int Similarity { get { return (int)numSim.Value; } }
        public int PrimaryDpi { get { return dpi; } }
        public int Tolerance { get { return (int)numTol.Value; } }
        public bool IgnoreBackground { get { return chkIgnoreBg.Checked; } }
        // 文字模式的門檻；沒勾選時是 0
        public int TextThreshold { get { return chkText != null && chkText.Checked ? (int)numThr.Value : 0; } }

        int textThr;                 // 讀進來的門檻（0 = 沒用文字模式）
        CheckBox chkText;
        NumericUpDown numThr;
        Button btnAutoThr;
        public bool Ready { get { return tpl != null && base64 != ""; } }
        public bool HasWindow { get { return WinRoot != IntPtr.Zero || (WinId >= 0 && winRef != null); } }
        public bool UseWindow { get { return mode != 2 && HasWindow; } }

        // 建立介面；addRow / addWide 是對話框的 AddRow / AddWide
        public void AddTo(Func<string, Control, Label> addRow, Action<Control> addWide, int tolerance, int similarity, bool ignoreBg)
        {
            btnCapture = new Button();
            btnCapture.Text = L.T("截取圖片…（在畫面上拖曳框出要找的圖示）", "Capture image… (drag a box around the icon to find)");
            btnCapture.AutoSize = true;
            btnCapture.Click += delegate { Capture(); };
            addWide(btnCapture);
            Controls.Add(btnCapture);

            FlowLayoutPanel prev = Flow();
            pic = new PictureBox();
            pic.Size = new Size(140, 70);
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            pic.BorderStyle = BorderStyle.FixedSingle;
            pic.BackColor = SystemColors.ControlDark;
            lblSize = MainForm.NewLabel("");
            lblSize.MaximumSize = new Size(360, 0);
            prev.Controls.Add(pic);
            prev.Controls.Add(lblSize);
            Controls.Add(addRow(L.T("圖片", "Image"), prev));
            Controls.Add(prev);

            // 各縮放的圖：在別的縮放（例如另一台電腦是 150%）下按「截取圖片…」可以加一張，播放時用符合縮放的那張
            FlowLayoutPanel vars = Flow();
            cboVar = new ComboBox();
            cboVar.DropDownStyle = ComboBoxStyle.DropDownList;
            cboVar.Width = 220;
            cboVar.SelectedIndexChanged += delegate { if (!loading && cboVar.SelectedIndex >= 0) { shown = cboVar.SelectedIndex; ShowImage(); } };
            btnDelVar = new Button();
            btnDelVar.Text = L.T("刪除這張", "Remove this one");
            btnDelVar.AutoSize = true;
            btnDelVar.Click += delegate { RemoveShown(); };
            vars.Controls.Add(cboVar);
            vars.Controls.Add(btnDelVar);
            Controls.Add(addRow(L.T("各縮放的圖", "Images per scaling"), vars));
            Controls.Add(vars);

            FlowLayoutPanel reg = Flow();
            cboRegion = new ComboBox();
            cboRegion.DropDownStyle = ComboBoxStyle.DropDownList;
            cboRegion.Width = 120;
            cboRegion.Items.AddRange(new object[] { L.T("指定範圍", "Area"), L.T("整個視窗", "Whole window"), L.T("整個螢幕", "Whole screen") });
            btnRegion = new Button();
            btnRegion.Text = L.T("選擇範圍…", "Select area…");
            btnRegion.AutoSize = true;
            btnRegion.Click += delegate { SelectRegion(); };
            btnNear = new Button();
            btnNear.Text = L.Fmt("截圖位置附近 ±{0}", "Around the capture ±{0}", DefaultMargin);
            btnNear.AutoSize = true;
            btnNear.Click += delegate { SetNear(); };
            reg.Controls.Add(cboRegion);
            reg.Controls.Add(btnRegion);
            reg.Controls.Add(btnNear);
            Controls.Add(addRow(L.T("在哪裡找", "Search in"), reg));
            Controls.Add(reg);

            lblRegion = MainForm.NewLabel("");
            lblRegion.ForeColor = SystemColors.GrayText;
            lblRegion.MaximumSize = new Size(460, 0);
            addWide(lblRegion);
            Controls.Add(lblRegion);

            numSim = MainForm.NewNumber(50, 100, similarity, 0, 1);
            Controls.Add(addRow(L.T("相似度 %（100 = 每個像素都要對；有動畫或反鋸齒時用 90～95）", "Similarity % (100 = every pixel; 90–95 for animation or anti-aliasing)"), numSim));
            Controls.Add(numSim);
            numTol = MainForm.NewNumber(0, 255, tolerance, 0, 1);
            Controls.Add(addRow(L.T("容差（每個像素的顏色可以差多少）", "Tolerance (how much each pixel's color may differ)"), numTol));
            Controls.Add(numTol);
            // 勾選框的字不會自動換行（太長會被切掉）：只放短的名稱，說明放在下面會換行的文字裡
            chkIgnoreBg = new CheckBox();
            chkIgnoreBg.Text = L.T("忽略底色（只比對圖示本身）", "Ignore the background (match only the icon itself)");
            chkIgnoreBg.AutoSize = true;
            chkIgnoreBg.Checked = ignoreBg;
            addWide(chkIgnoreBg);
            Controls.Add(chkIgnoreBg);
            Label bgHint = MainForm.NewLabel(L.T("視窗在不在前景、主題不同會讓圖示的底色改變時勾選。",
                "Tick this when the background behind the icon changes, e.g. active / inactive window or theme."));
            bgHint.ForeColor = SystemColors.GrayText;
            bgHint.MaximumSize = new Size(460, 0);
            bgHint.Margin = new Padding(22, 0, 3, 3);
            addWide(bgHint);
            Controls.Add(bgHint);

            // 文字模式：半透明背景上的文字，轉成黑白再比
            chkText = new CheckBox();
            chkText.Text = L.T("文字模式（只比黑白，適合半透明背景上的文字）", "Text mode (black and white only; for text on a translucent background)");
            chkText.AutoSize = true;
            chkText.Checked = textThr > 0;
            addWide(chkText);
            Controls.Add(chkText);
            FlowLayoutPanel thr = Flow();
            numThr = MainForm.NewNumber(1, 254, textThr > 0 ? textThr : 128, 0, 1);
            btnAutoThr = new Button();
            btnAutoThr.Text = L.T("自動", "Auto");
            btnAutoThr.AutoSize = true;
            btnAutoThr.Click += delegate { if (tpl != null) numThr.Value = ImageTemplate.AutoThreshold(tpl); };
            thr.Controls.Add(numThr);
            thr.Controls.Add(btnAutoThr);
            Controls.Add(addRow(L.T("黑白門檻（亮度 1～254，比它亮的算字）", "Threshold (brightness 1–254; brighter counts as text)"), thr));
            Controls.Add(thr);
            Label textHint = MainForm.NewLabel(L.T("勾選後圖片預覽會變成黑白：白 / 黑是要比的地方，灰色是字的邊緣（不比）。字的筆畫要清楚是白色（或黑色）；不清楚就調整門檻。容差和忽略底色在文字模式下不用。",
                "When ticked the preview turns black and white: white / black are compared, gray marks the edges of the text (not compared). The strokes should be clearly white (or black); adjust the threshold if not. Tolerance and Ignore background are not used in text mode."));
            textHint.ForeColor = SystemColors.GrayText;
            textHint.MaximumSize = new Size(460, 0);
            textHint.Margin = new Padding(22, 0, 3, 3);
            addWide(textHint);
            Controls.Add(textHint);
            chkText.CheckedChanged += delegate
            {
                if (chkText.Checked && textThr == 0 && tpl != null)
                {
                    textThr = ImageTemplate.AutoThreshold(tpl);      // 第一次勾選：自動算一個
                    numThr.Value = textThr;
                }
                UpdateTextMode();
            };
            numThr.ValueChanged += delegate { if (!loading) ShowImage(); };

            FlowLayoutPanel test = Flow();
            btnTest = new Button();
            btnTest.Text = L.T("測試", "Test");
            btnTest.AutoSize = true;
            btnTest.Click += delegate { RunTest(); };
            lblTest = MainForm.NewLabel(L.T("目標視窗不在前景、在前景時各找一次", "Searches once with the window in the background and once in front"));
            lblTest.ForeColor = SystemColors.GrayText;
            lblTest.MaximumSize = new Size(470, 0);
            test.Controls.Add(btnTest);
            test.Controls.Add(lblTest);
            addWide(test);
            Controls.Add(test);

            loading = true;
            cboRegion.SelectedIndex = mode;
            loading = false;
            UpdateTextMode();
            cboRegion.SelectedIndexChanged += delegate { if (!loading) ChangeMode(cboRegion.SelectedIndex); };
            // 預覽先顯示這台電腦播放時會用的那張
            if (tpl != null && extras.Count > 0)
            {
                ImageVariant use = CurrentSpec().Pick(CurrentDpi());
                if (!use.IsPrimary) shown = extras.FindIndex(x => x.Dpi == use.Dpi) + 1;
            }
            ShowImage();
            ShowRegion();
        }

        static FlowLayoutPanel Flow()
        {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.AutoSize = true;
            f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            f.WrapContents = false;
            f.Margin = new Padding(0);
            return f;
        }

        // ---------------- 視窗 ----------------

        IntPtr CurrentWindow()
        {
            if (WinRoot != IntPtr.Zero && Native.IsWindow(WinRoot)) return WinRoot;
            if (winRef != null && WinId >= 0) return Native.FindWindowFor(winRef, pidNames);
            return IntPtr.Zero;
        }

        bool WindowOrigin(out Native.POINT o)
        {
            o = new Native.POINT();
            IntPtr h = CurrentWindow();
            return h != IntPtr.Zero && Native.ClientToScreen(h, ref o);
        }

        string WindowText()
        {
            if (WinRoot != IntPtr.Zero) return PointPicker.Describe(WinRoot, pidNames);
            if (winRef != null) return winRef.Describe();
            return "";
        }

        // ---------------- 截圖 ----------------

        void Capture()
        {
            if (grabbing) return;
            Rectangle r;
            Bitmap shot;
            Point origin;
            if (!RegionPicker.Pick(dialog, L.T("拖曳框出要找的圖示（框小一點、只框圖示本身比較準）；Esc 取消",
                "Drag a box around the icon (a tight box around just the icon works best); Esc cancels"), out r, out shot, out origin))
                return;
            ImageTemplate fresh;
            using (shot)
            {
                if (r.Width > ImageTemplate.MaxSide || r.Height > ImageTemplate.MaxSide)
                {
                    MessageBox.Show(dialog, L.Fmt("圖片太大（{0}×{1}）。請框小一點，最大 {2}×{2} 像素；只框住圖示本身最準。",
                        "The image is too big ({0}×{1}). Draw a smaller box, at most {2}×{2} pixels; a box around just the icon works best.",
                        r.Width, r.Height, ImageTemplate.MaxSide), dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                using (Bitmap crop = shot.Clone(new Rectangle(r.X - origin.X, r.Y - origin.Y, r.Width, r.Height), PixelFormat.Format32bppArgb))
                    fresh = ImageTemplate.FromBitmap(crop);
            }
            int freshDpi = ScreenGrab.DpiAt(r.X + r.Width / 2, r.Y + r.Height / 2);

            // 圖片在哪個視窗裡：之後範圍以這個視窗為基準，視窗移動了也找得到
            Native.POINT c = new Native.POINT();
            c.X = r.X + r.Width / 2;
            c.Y = r.Y + r.Height / 2;
            IntPtr root = PointPicker.WindowAt(c, myPid);
            Native.POINT o = new Native.POINT();
            if (root != IntPtr.Zero && !Native.ClientToScreen(root, ref o)) root = IntPtr.Zero;

            // 截圖時前景是這個對話框，目標視窗是「不在前景」的樣子（例如 Chrome 的分頁列顏色比較淡）；
            // 播放時目標通常在前景。所以把目標視窗叫到前景，再截一次同一塊
            bool active = false;
            if (root != IntPtr.Zero)
            {
                Bitmap again = null;
                WithTargetInFront(root, r, delegate { again = ScreenGrab.Capture(r.X, r.Y, r.Width, r.Height); });
                if (again != null)
                {
                    using (again) fresh = ImageTemplate.FromBitmap(again);
                    active = true;
                }
            }

            // 已經有在別的縮放下截的圖：問要「加一張這個縮放用的」還是「全部換掉」
            bool add = false;
            if (tpl != null && dpi > 0 && freshDpi > 0 && (freshDpi != dpi || extras.Count > 0))
            {
                List<string> have = new List<string>();
                have.Add(ImageSpec.ScalePct(dpi) + "%");
                foreach (ImageVariant v in extras) have.Add(ImageSpec.ScalePct(v.Dpi) + "%");
                DialogResult ans = MessageBox.Show(dialog, string.Format(L.T(
                    "已經有縮放 {0} 的圖。這次是在縮放 {1}% 下截的：\n\n" +
                    "是 = 加入（或更新）{1}% 用的圖，保留其他縮放的圖（同一個巨集在不同縮放的電腦上都能用）\n" +
                    "否 = 全部換成這張新圖（要找的圖示換了時選這個）",
                    "There are already images for {0} scaling. This one was captured at {1}%:\n\n" +
                    "Yes = add (or update) the image for {1}% and keep the others (the macro then works on computers with different scaling)\n" +
                    "No = replace everything with this new image (choose this if the icon to find has changed)"),
                    string.Join(L.T("、", ", "), have.ToArray()), ImageSpec.ScalePct(freshDpi)),
                    dialog.Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (ans == DialogResult.Cancel) return;
                add = ans == DialogResult.Yes;
            }

            captured = r;
            if (add)
            {
                // 加一張：範圍、視窗都不動（範圍是主要的圖截圖時的單位，播放時會換算）
                if (freshDpi == dpi)
                {
                    tpl = fresh;
                    base64 = fresh.ToBase64();
                    shown = 0;
                }
                else
                {
                    int i = extras.FindIndex(v => v.Dpi == freshDpi);
                    ImageVariant nv = new ImageVariant(freshDpi, fresh.W, fresh.H, fresh.ToBase64());
                    if (i >= 0) { extras[i] = nv; extraTpls[i] = fresh; }
                    else { extras.Add(nv); extraTpls.Add(fresh); i = extras.Count - 1; }
                    shown = i + 1;
                }
                ShowImage();
                ShowRegion();
                lblTest.Text = L.Fmt("已加入縮放 {0}% 用的圖（其他縮放的圖保留），可以按「測試」確認", "Added the image for {0}% scaling (the others are kept). Press \"Test\" to check.",
                    ImageSpec.ScalePct(freshDpi));
                return;
            }

            // 全部換掉（文字模式時門檻也照新的圖重新算）
            tpl = fresh;
            dpi = freshDpi;
            textThr = 0;      // 換了圖：舊圖的門檻不能沿用（之後才勾文字模式時，會照新的圖重新算）
            if (chkText != null && chkText.Checked) numThr.Value = textThr = ImageTemplate.AutoThreshold(fresh);
            if (btnAutoThr != null) btnAutoThr.Enabled = chkText.Checked;
            base64 = fresh.ToBase64();
            extras.Clear();
            extraTpls.Clear();
            shown = 0;
            WinRoot = root;
            WinId = -1;
            winRef = null;

            SetNear();
            ShowImage();
            lblTest.Text = active
                ? L.T("已截取（先把視窗叫到前景再截，和播放時一樣），可以按「測試」確認", "Captured (with the window in front, as during playback). Press \"Test\" to check.")
                : L.T("已截取，可以按「測試」確認", "Captured. Press \"Test\" to check.");
        }

        // 刪除目前預覽的那張（主要的圖不能刪：範圍是用它的單位）
        void RemoveShown()
        {
            if (shown < 1 || shown > extras.Count) return;
            extras.RemoveAt(shown - 1);
            extraTpls.RemoveAt(shown - 1);
            shown = 0;
            ShowImage();
            ShowRegion();
        }

        // 目前的圖片設定（主要的圖 + 其他縮放的圖），選圖用
        ImageSpec CurrentSpec()
        {
            ImageSpec s = new ImageSpec();
            s.Dpi = dpi;
            if (tpl != null) { s.TplW = tpl.W; s.TplH = tpl.H; }
            s.Base64 = base64;
            s.Extra.AddRange(extras);
            return s;
        }

        // 某一張圖解開後的樣子
        ImageTemplate TemplateFor(ImageVariant v)
        {
            if (v.IsPrimary) return tpl;
            int i = extras.FindIndex(x => x.Dpi == v.Dpi);
            return i >= 0 ? extraTpls[i] : tpl;
        }

        // 把自己的對話框變透明、目標視窗叫到前景，做完事情再切回來。
        // 截圖和測試時游標會停在圖示上（剛框選完，或對話框透明後游標底下就是圖示），有些圖示滑鼠經過會變色，
        // 截到的是「滑鼠經過」的顏色，之後測試、播放時滑鼠不在上面就對不上：所以先把游標移到離 avoid 最遠的螢幕角落，
        // 截完再移回原位。截圖和測試都走這裡，兩邊都是「滑鼠不在圖示上」的樣子
        bool grabbing;      // WithTargetInFront 進行中（裡面的 DoEvents 會處理排隊的事件，不能重複進入）

        void WithTargetInFront(IntPtr target, Rectangle avoid, MethodInvoker action)
        {
            if (grabbing || dialog.IsDisposed) return;
            grabbing = true;
            Point saved = System.Windows.Forms.Cursor.Position;
            Form owner = dialog.Owner;       // 對話框被關掉後就問不到了
            PointPicker.Ghost(dialog, true);
            if (owner != null) PointPicker.Ghost(owner, true);
            try
            {
                System.Windows.Forms.Cursor.Position = FarCorner(avoid);
                if (target != IntPtr.Zero) Native.ForceForeground(target);
                Application.DoEvents();
                Thread.Sleep(target != IntPtr.Zero ? 350 : 200);    // 等視窗重畫成「在前景」、沒有滑鼠經過的樣子
                action();
            }
            finally
            {
                grabbing = false;
                System.Windows.Forms.Cursor.Position = saved;
                // 等待中使用者按了 Esc / Enter 把對話框關掉了：不能再碰已經釋放的視窗
                if (owner != null && !owner.IsDisposed) PointPicker.Ghost(owner, false);
                if (!dialog.IsDisposed)
                {
                    PointPicker.Ghost(dialog, false);
                    dialog.Activate();
                }
            }
        }

        // area 所在螢幕的工作區（不含工作列）裡，離 area 中心最遠的那個角落（往內縮 8 像素）
        static Point FarCorner(Rectangle area)
        {
            Point center = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
            Rectangle wa = Screen.FromPoint(center).WorkingArea;
            Point[] corners = {
                new Point(wa.Left + 8, wa.Top + 8), new Point(wa.Right - 8, wa.Top + 8),
                new Point(wa.Left + 8, wa.Bottom - 8), new Point(wa.Right - 8, wa.Bottom - 8) };
            Point best = corners[0];
            long bestD = -1;
            foreach (Point c in corners)
            {
                long dx = c.X - center.X, dy = c.Y - center.Y;
                long d = dx * dx + dy * dy;
                if (d > bestD) { bestD = d; best = c; }
            }
            return best;
        }

        // 文字模式開關：門檻欄位跟著啟用；容差、忽略底色在文字模式下沒用到
        void UpdateTextMode()
        {
            if (chkText == null) return;
            TextModeStates();
            ShowImage();
        }

        void TextModeStates()
        {
            if (chkText == null) return;
            bool on = chkText.Checked;
            numThr.Enabled = on;
            btnAutoThr.Enabled = on && tpl != null;
            numTol.Enabled = !on;
            chkIgnoreBg.Enabled = !on;
        }

        // 整組啟用 / 停用（例如迴圈改成「固定次數」）；重新啟用時要保留文字模式造成的停用，不能全部一律打開
        public void SetEnabled(bool on)
        {
            foreach (Control c in Controls) c.Enabled = on;
            if (on) TextModeStates();
        }

        void ShowImage()
        {
            if (pic == null) return;
            if (shown < 0 || shown > extras.Count) shown = 0;
            ImageTemplate t = shown == 0 ? tpl : extraTpls[shown - 1];
            int tdpi = shown == 0 ? dpi : extras[shown - 1].Dpi;
            Image old = pic.Image;
            // 文字模式：預覽顯示黑白版本（灰色 = 邊緣，不比）
            pic.Image = t != null ? (TextThreshold > 0 ? t.TextVersion(TextThreshold) : t).ToBitmap() : null;
            if (old != null) old.Dispose();
            lblSize.Text = t != null
                ? t.W + " × " + t.H + L.T(" 像素", " px")
                  + (tdpi > 0 ? L.Fmt("（截圖時縮放 {0}%）", " (captured at {0}% scaling)", ImageSpec.ScalePct(tdpi)) : "")
                  + ScaleText()
                : L.T("（還沒截取）", "(not captured yet)");

            // 各縮放的圖
            loading = true;
            cboVar.Items.Clear();
            if (tpl != null)
            {
                cboVar.Items.Add(dpi > 0
                    ? L.Fmt("{0}%（{1}×{2}，主要）", "{0}% ({1}×{2}, main)", ImageSpec.ScalePct(dpi), tpl.W, tpl.H)
                    : L.Fmt("{0}×{1}（主要）", "{0}×{1} (main)", tpl.W, tpl.H));
                foreach (ImageVariant v in extras)
                    cboVar.Items.Add(L.Fmt("{0}%（{1}×{2}）", "{0}% ({1}×{2})", ImageSpec.ScalePct(v.Dpi), v.W, v.H));
                cboVar.SelectedIndex = shown;
            }
            loading = false;
            cboVar.Enabled = cboVar.Items.Count > 1;
            btnDelVar.Enabled = shown > 0;
        }

        // 現在的縮放：有那個縮放的圖就說會用它；沒有就說會自動縮放哪一張、可以加一張
        string ScaleText()
        {
            if (dpi <= 0) return "";
            int now = CurrentDpi();
            if (now <= 0) return "";
            ImageVariant v = CurrentSpec().Pick(now);
            double f = ImageScale.Factor(v.Dpi, now);
            if (f == 1)
                return extras.Count == 0 ? ""
                    : L.Fmt("\n✓ 現在是 {0}%：播放時用 {0}% 的圖", "\n✓ now {0}%: the {0}% image is used during playback", ImageSpec.ScalePct(now));
            return L.Fmt("\n⚠ 現在是 {0}%，還沒有 {0}% 的圖：播放時會把 {1}% 的圖{2}成 {3}×{4} 再找。按「截取圖片…」可以加一張 {0}% 用的",
                "\n⚠ now {0}% and there is no {0}% image yet: during playback the {1}% image is {2} to {3}×{4}. Use \"Capture image…\" to add one for {0}%",
                ImageSpec.ScalePct(now), ImageSpec.ScalePct(v.Dpi), f > 1 ? L.T("放大", "enlarged") : L.T("縮小", "shrunk"),
                ImageScale.Size(v.W, f), ImageScale.Size(v.H, f));
        }

        // 搜尋範圍所在螢幕現在的 DPI
        int CurrentDpi()
        {
            Rectangle a;
            string why;
            if (!CurrentArea(out a, out why, false) || a.IsEmpty)
                a = !captured.IsEmpty ? captured : screenRect;
            if (a.IsEmpty) return 0;
            return ScreenGrab.DpiAt(a.X + a.Width / 2, a.Y + a.Height / 2);
        }

        // ---------------- 範圍 ----------------

        void SetRect(Rectangle r)
        {
            Rectangle v = ScreenGrab.VirtualScreen();
            r.Intersect(v);
            if (WinRoot != IntPtr.Zero && !Native.IsWindow(WinRoot)) WinRoot = IntPtr.Zero;     // 截圖後目標視窗關掉了
            // 圖片是在別的縮放下截的：範圍要和圖片用同一種單位（截圖時的縮放）存起來，
            // 播放時再一起換算成現在的大小。例如截圖 100%、現在 150% 時，框出的 90×60 存成 60×40
            double back = 1;
            if (tpl != null && dpi > 0)
            {
                double f = ImageScale.Factor(dpi, ScreenGrab.DpiAt(r.X + r.Width / 2, r.Y + r.Height / 2));
                if (f != 1) back = 1 / f;
            }
            screenRect = new Rectangle(r.X, r.Y, ImageScale.Size(r.Width, back), ImageScale.Size(r.Height, back));
            Native.POINT o;
            if (HasWindow && WindowOrigin(out o))
            {
                relPos = new Point(ImageScale.Pos(r.X - o.X, back), ImageScale.Pos(r.Y - o.Y, back));
                relKnown = true;
            }
            else
            {
                relKnown = false;
                if (WinRoot == IntPtr.Zero) { WinId = -1; winRef = null; }   // 視窗沒開著：改用螢幕座標
            }
            loading = true;
            mode = 0;
            cboRegion.SelectedIndex = 0;
            loading = false;
            ShowRegion();
        }

        void SetNear()
        {
            if (captured.IsEmpty)
            {
                lblRegion.Text = L.T("請先截取圖片。", "Capture an image first.");
                return;
            }
            Rectangle r = captured;
            r.Inflate(DefaultMargin, DefaultMargin);
            SetRect(r);
        }

        void SelectRegion()
        {
            if (grabbing) return;
            Rectangle r;
            Bitmap shot;
            Point origin;
            if (!RegionPicker.Pick(dialog, L.T("拖曳框出要搜尋的範圍（比圖片大一些）；Esc 取消", "Drag a box around the area to search (larger than the image); Esc cancels"),
                out r, out shot, out origin))
                return;
            shot.Dispose();
            SetRect(r);
        }

        void ChangeMode(int m)
        {
            if (m == 1 && !HasWindow)
            {
                loading = true;
                cboRegion.SelectedIndex = mode;
                loading = false;
                lblRegion.Text = L.T("不知道是哪個視窗：請先截取圖片（截圖時會記下圖片所在的視窗）。", "No window known: capture the image first (the window under the image is remembered).");
                return;
            }
            if (m == 0 && screenRect.IsEmpty)
            {
                if (!captured.IsEmpty) { SetNear(); return; }
                loading = true;
                cboRegion.SelectedIndex = mode;
                loading = false;
                lblRegion.Text = L.T("請按「選擇範圍…」框出範圍。", "Press \"Select area…\" to draw the area.");
                return;
            }
            mode = m;
            ShowRegion();
        }

        void ShowRegion()
        {
            if (lblRegion == null) return;
            btnNear.Enabled = !captured.IsEmpty;
            string win = WindowText();
            if (mode == 2)
                lblRegion.Text = L.T("在所有螢幕上找（範圍越大越慢，建議用指定範圍）", "Searches all screens (larger areas are slower; an area is recommended)");
            else if (mode == 1)
                lblRegion.Text = L.T("在這個視窗的範圍裡找：", "Searches inside this window: ") + win;
            else if (UseWindow && relKnown)
                lblRegion.Text = L.Fmt("視窗內 ({0}, {1})，{2}×{3}，以視窗為基準：{4}", "In window ({0}, {1}), {2}×{3}, relative to: {4}",
                    relPos.X, relPos.Y, screenRect.Width, screenRect.Height, win) + ScaledRegionText();
            else
                lblRegion.Text = L.Fmt("螢幕 ({0}, {1})，{2}×{3}", "Screen ({0}, {1}), {2}×{3}",
                    screenRect.X, screenRect.Y, screenRect.Width, screenRect.Height) + ScaledRegionText();
        }

        // 指定範圍：縮放和截圖時不同時，說明現在會換算成多大
        string ScaledRegionText()
        {
            int now = CurrentDpi();
            double f = ImageScale.Factor(dpi, now);
            if (f == 1) return "";
            bool rel = UseWindow && relKnown;
            Point at = rel ? new Point(ImageScale.Pos(relPos.X, f), ImageScale.Pos(relPos.Y, f)) : screenRect.Location;
            Rectangle s = new Rectangle(at, new Size(ImageScale.Size(screenRect.Width, f), ImageScale.Size(screenRect.Height, f)));
            return L.Fmt("\n（這是縮放 {0}% 時的大小；現在 {1}% 會換算成{2} ({3}, {4})，{5}×{6}）",
                "\n(sizes at {0}% scaling; at the current {1}% this becomes{2} ({3}, {4}), {5}×{6})",
                ImageSpec.ScalePct(dpi), ImageSpec.ScalePct(now), rel ? L.T("視窗內", " in window") : L.T("螢幕", " screen"),
                s.X, s.Y, s.Width, s.Height)
                + (rel ? "" : L.T("\n螢幕座標的範圍只換算大小，左上角不動（螢幕位置和縮放沒有固定關係）；要帶到別台電腦，建議用以視窗為基準的範圍。",
                    "\nA screen area only has its size scaled; its top-left corner stays (screen positions do not follow the scaling). To move the macro to another computer, use an area relative to a window."));
        }

        // 目前設定的範圍換成螢幕座標（測試用）；scaled = 縮放和截圖時不同時，指定範圍照比例換算（和播放時一樣）
        bool CurrentArea(out Rectangle r, out string why, bool scaled)
        {
            why = "";
            r = Rectangle.Empty;
            if (mode == 2)
            {
                r = ScreenGrab.VirtualScreen();
                return true;
            }
            if (mode == 1)
            {
                IntPtr h = CurrentWindow();
                Native.POINT o = new Native.POINT();
                int w, hh;
                if (h == IntPtr.Zero || !Native.ClientToScreen(h, ref o) || !ScreenGrab.ClientSize(h, out w, out hh))
                {
                    why = L.T("找不到視窗，請確認它有開著", "Window not found. Make sure it is open.");
                    return false;
                }
                r = new Rectangle(o.X, o.Y, w, hh);
                return true;
            }
            r = screenRect;
            Native.POINT org = new Native.POINT();
            int cw = 0, ch = 0;
            bool rel = UseWindow && relKnown && WindowOrigin(out org);
            if (rel) r.Location = new Point(org.X + relPos.X, org.Y + relPos.Y);
            if (scaled)
            {
                // 視窗為基準時看「視窗」在哪個螢幕：還沒換算的位置可能落到隔壁縮放不同的螢幕
                Point probe = rel && ScreenGrab.ClientSize(CurrentWindow(), out cw, out ch)
                    ? new Point(org.X + cw / 2, org.Y + ch / 2) : new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                double f = ImageScale.Factor(dpi, ScreenGrab.DpiAt(probe.X, probe.Y));
                if (f != 1)
                    r = rel ? ImageScale.Region(new Point(org.X, org.Y), new Rectangle(relPos, screenRect.Size), f, true)
                            : ImageScale.Region(Point.Empty, r, f, false);
            }
            r.Intersect(ScreenGrab.VirtualScreen());
            return !r.IsEmpty;
        }

        // 測試：目標視窗「不在前景」和「在前景」各找一次（播放時兩種情況都可能發生），
        // 兩個結果都列出相似度，方便決定相似度要設多少
        void RunTest()
        {
            if (grabbing) return;
            if (!Ready)
            {
                lblTest.Text = L.T("請先截取圖片", "Capture an image first");
                return;
            }
            Rectangle area;
            string why;
            if (!CurrentArea(out area, out why, true))
            {
                lblTest.Text = why != "" ? why : L.T("範圍在螢幕外", "The area is off screen");
                return;
            }
            // 和播放時一樣：有現在這個縮放的圖就用它；沒有就把縮放最接近的那張縮放成現在的大小再找
            int nowDpi = ScreenGrab.DpiAt(area.X + area.Width / 2, area.Y + area.Height / 2);
            ImageVariant useVar = CurrentSpec().Pick(nowDpi);
            double scale = ImageScale.Factor(useVar.Dpi, nowDpi);
            testTpl = ImageScale.Resize(TemplateFor(useVar), scale);
            if (area.Width < testTpl.W || area.Height < testTpl.H)
            {
                lblTest.Text = L.T("範圍比圖片小，請重新選擇範圍", "The area is smaller than the image. Select the area again.");
                return;
            }
            IntPtr target = HasWindow ? CurrentWindow() : IntPtr.Zero;
            lblTest.Text = L.T("測試中…", "Testing…");
            lblTest.Refresh();

            List<string> parts = new List<string>();
            int low = 101;
            if (target != IntPtr.Zero)
            {
                // 先測背景（自己的對話框在前景，目標不在前景），再把目標叫到前景測
                int pb, pf;
                parts.Add(L.T("不在前景：", "In background: ") + TestOnce(area, IntPtr.Zero, out pb));
                parts.Add(L.T("在前景：", "In front: ") + TestOnce(area, target, out pf));
                low = Math.Min(pb, pf);
            }
            else
            {
                int p;
                parts.Add(TestOnce(area, IntPtr.Zero, out p));
                low = p;
            }
            string tip = "";
            if (low >= 0 && low <= 100)
            {
                if (low >= Similarity)
                    tip = target != IntPtr.Zero ? L.T("\n→ 兩種情況都找得到。", "\n→ Found in both cases.") : "";
                else if (scale != 1)
                    // 縮放不同時找不到：多半是縮放後的圖片不夠像，調低相似度容易認錯，不建議
                    tip = L.Fmt("\n→ 圖片從縮放 {0}% {1}成 {2}% 後比對還是不夠像：請按「截取圖片…」加一張 {2}% 用的圖（選「是」，原本的圖會保留）。",
                        "\n→ Even after scaling the image from {0}% to {2}% ({1}), it does not match well enough: press \"Capture image…\" to add an image for {2}% (choose \"Yes\"; the existing image is kept).",
                        ImageSpec.ScalePct(useVar.Dpi), scale > 1 ? L.T("放大", "enlarged") : L.T("縮小", "shrunk"), ImageSpec.ScalePct(nowDpi));
                else if (target != IntPtr.Zero && TextThreshold > 0)
                    tip = L.Fmt("\n→ 相似度設在 {0}% 以下才都找得到（或調整黑白門檻，看預覽裡字的筆畫是不是清楚）。",
                        "\n→ Set the similarity to {0}% or lower to find it in both cases (or adjust the threshold so the strokes are clear in the preview).",
                        Math.Max(50, low - 3));
                else if (target != IntPtr.Zero)
                    tip = L.Fmt("\n→ 相似度設在 {0}% 以下才都找得到（或提高容差、勾選「忽略底色」）。",
                        "\n→ Set the similarity to {0}% or lower to find it in both cases (or raise the tolerance, or tick \"Ignore the background\").",
                        Math.Max(50, low - 3));
            }
            string note = scale != 1
                ? L.Fmt("\n（用縮放 {0}% 的圖，現在 {1}%：已把圖片{2}成 {3}×{4}、範圍照比例換算再找，和播放時一樣）",
                    "\n(using the {0}% image, now {1}%: the image was {2} to {3}×{4} and the area scaled to match, as during playback)",
                    ImageSpec.ScalePct(useVar.Dpi), ImageSpec.ScalePct(nowDpi),
                    scale > 1 ? L.T("放大", "enlarged") : L.T("縮小", "shrunk"), testTpl.W, testTpl.H)
                : !useVar.IsPrimary
                    ? L.Fmt("\n（用縮放 {0}% 時截的圖，和播放時一樣）", "\n(using the image captured at {0}%, as during playback)", ImageSpec.ScalePct(useVar.Dpi))
                    : "";
            lblTest.Text = string.Join("\n", parts.ToArray()) + tip + note;
        }

        ImageTemplate testTpl;     // 測試用的圖片（縮放不同時是縮放過的）

        // 截一次畫面、找一次。front = 要先叫到前景的視窗（IntPtr.Zero = 不叫）；
        // pct = 找到位置（或最接近位置）的相似度，無法截圖時是 -1
        string TestOnce(Rectangle area, IntPtr front, out int pct)
        {
            pct = -1;
            int[] px = null;
            Rectangle a = area;
            WithTargetInFront(front, a, delegate { px = ScreenGrab.CapturePixels(a.X, a.Y, a.Width, a.Height); });
            if (px == null) return L.T("無法擷取畫面", "could not capture the screen");

            int fx, fy;
            Stopwatch sw = Stopwatch.StartNew();
            ImageTemplate t = testTpl ?? tpl;
            // 文字模式：和播放時一樣，畫面和圖都轉成黑白再比
            int tol = Tolerance;
            bool bg = IgnoreBackground;
            int[] tbuf = null;
            ImageSearch.ForText(TextThreshold, ref px, area.Width * area.Height, ref t, ref tol, ref bg, ref tbuf);
            bool found = ImageSearch.Find(px, area.Width, area.Height, t, tol, Similarity, bg, out fx, out fy);
            long ms = sw.ElapsedMilliseconds;
            if (found)
            {
                pct = ImageSearch.SimilarityAt(px, area.Width, t, tol, bg, fx, fy);
                return L.Fmt("找到了 ({0}, {1})，相似度 {2}%，比對 {3} 毫秒", "found at ({0}, {1}), {2}% similar, {3} ms",
                    area.X + fx + t.W / 2, area.Y + fy + t.H / 2, pct, ms);
            }
            int bx, by;
            // 大範圍配大圖片可能要掃很久：最多 5 秒，不要讓視窗一直沒回應
            Stopwatch limit = Stopwatch.StartNew();
            bool partial = false;
            pct = ImageSearch.BestMatch(px, area.Width, area.Height, t, tol, bg, () => partial = limit.ElapsedMilliseconds > 5000, out bx, out by);
            return (partial ? L.T("（只掃了一部分）", "(partial scan) ") : "") + L.Fmt("沒找到；最接近 ({0}, {1})，相似度 {2}%（設定要 {3}%）", "not found; closest ({0}, {1}), {2}% similar ({3}% required)",
                area.X + bx + t.W / 2, area.Y + by + t.H / 2, pct, Similarity);
        }

        // ---------------- 存回動作 ----------------

        public string Validate()
        {
            if (!Ready) return L.T("請先按「截取圖片…」框出要找的圖示。", "Press \"Capture image…\" and draw a box around the icon first.");
            if (mode == 0 && (screenRect.Width < tpl.W || screenRect.Height < tpl.H))
                return L.T("搜尋範圍比圖片還小，請重新選擇範圍。", "The search area is smaller than the image. Select the area again.");
            return "";
        }

        // win：視窗編號（-1 = 螢幕座標）；寫入位置、容差與 Text（找圖設定）
        public void Apply(MacroEvent e, int win, int clickDX, int clickDY)
        {
            ImageSpec s = new ImageSpec();
            s.Similarity = Similarity;
            s.ClickDX = clickDX;
            s.ClickDY = clickDY;
            s.TplW = tpl.W;
            s.TplH = tpl.H;
            s.Base64 = base64;
            s.IgnoreBackground = IgnoreBackground;
            s.Dpi = dpi;
            s.TextThreshold = TextThreshold;
            foreach (ImageVariant v in extras) s.Extra.Add(v.Clone());
            e.Scan = Tolerance;
            e.X = 0; e.Y = 0; e.RelX = 0; e.RelY = 0;
            e.Win = -1;
            if (mode == 1 && win >= 0)
            {
                e.Win = win;
            }
            else if (mode == 0)
            {
                s.RegionW = screenRect.Width;
                s.RegionH = screenRect.Height;
                e.X = screenRect.X;
                e.Y = screenRect.Y;
                if (win >= 0 && relKnown)
                {
                    e.Win = win;
                    e.RelX = relPos.X;
                    e.RelY = relPos.Y;
                }
            }
            e.Text = s.ToText();
        }

        public void Dispose()
        {
            if (pic == null || pic.Image == null) return;
            Image img = pic.Image;
            pic.Image = null;          // 先讓 PictureBox 放掉，再釋放
            img.Dispose();
        }
    }
}
