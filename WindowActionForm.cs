using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 執行程式：程式或檔案 + 參數
    // ------------------------------------------------------------------

    internal class RunProgramForm : InsertDialogBase
    {
        readonly MacroEvent source;
        readonly TextBox txtFile, txtArgs;
        readonly NumericUpDown numDelay;

        public RunProgramForm(MacroEvent source)
            : base(source != null ? L.T("修改執行程式", "Edit run program") : L.T("插入執行程式", "Insert run program"))
        {
            this.source = source;
            bool editing = source != null && source.Type == EventType.RunProgram;
            string f = "", a = "";
            if (editing) MacroEvent.SplitCommand(source.Text, out f, out a);

            txtFile = new TextBox();
            txtFile.Width = 360;
            txtFile.Text = f;
            Button browse = new Button();
            browse.Text = L.T("瀏覽…", "Browse…");
            browse.AutoSize = true;
            browse.Click += delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Filter = L.T("程式 (*.exe;*.bat;*.cmd;*.lnk)|*.exe;*.bat;*.cmd;*.lnk|所有檔案 (*.*)|*.*", "Programs (*.exe;*.bat;*.cmd;*.lnk)|*.exe;*.bat;*.cmd;*.lnk|All files (*.*)|*.*");
                    if (d.ShowDialog(this) == DialogResult.OK) txtFile.Text = StoredPath(d.FileName);
                }
            };
            FlowLayoutPanel fp = new FlowLayoutPanel();
            fp.AutoSize = true;
            fp.WrapContents = false;
            fp.Margin = new Padding(0);
            fp.Controls.AddRange(new Control[] { txtFile, browse });
            AddRow(L.T("程式、檔案或網址", "Program, file or URL"), fp);

            txtArgs = new TextBox();
            txtArgs.Width = 360;
            txtArgs.Text = a;
            AddRow(L.T("參數（可留空）", "Arguments (optional)"), txtArgs);

            numDelay = MainForm.NewNumber(0, 3600000, editing ? source.Delay : 0, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);

            AddHint(L.T("文件、資料夾、網址（例如 https://…）會用預設的程式開啟。可以用 %USERPROFILE% 這類環境變數；在按鍵精靈資料夾裡的檔案會記成相對路徑，放在 USB 也找得到。",
                "Documents, folders and URLs (such as https://…) open with their default program. Environment variables such as %USERPROFILE% work; files inside the Macro Recorder folder are stored as relative paths, so they are found from a USB drive too."));
            AddHint(L.T("程式啟動需要時間：後面通常接「等待視窗」，等它的視窗出現再操作。",
                "Programs take time to start: usually follow this with \"Wait for window\" before working in it."));
            AddButtons();
            if (editing) okButton.Text = L.T("確定", "OK");
        }

        // 在程式資料夾裡面的檔案記成相對路徑
        static string StoredPath(string path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                string prefix = AppPaths.BaseDir + Path.DirectorySeparatorChar;
                if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return full.Substring(prefix.Length);
                return full;
            }
            catch
            {
                return path;
            }
        }

        protected override bool ValidateInput()
        {
            if (txtFile.Text.Trim() == "")
            {
                Warn(L.T("請輸入要執行的程式、檔案或網址。", "Enter the program, file or URL to run."));
                return false;
            }
            if (txtFile.Text.IndexOf('|') >= 0)
            {
                Warn(L.T("程式或檔案的路徑不能有 | 字元。", "The program or file path cannot contain the | character."));
                return false;
            }
            return true;
        }

        public MacroEvent BuildEvent()
        {
            MacroEvent e = source != null ? source.Clone() : new MacroEvent();
            e.Type = EventType.RunProgram;
            e.Delay = (int)numDelay.Value;
            e.Text = MacroEvent.JoinCommand(txtFile.Text, txtArgs.Text);
            e.Win = -1;
            e.X = e.Y = e.RelX = e.RelY = 0;
            e.Data = e.Vk = e.Scan = e.Flags = e.Param = 0;
            return e;
        }
    }

    // ------------------------------------------------------------------
    // 等待視窗 / 切換視窗：從目前開著的視窗挑一個
    // ------------------------------------------------------------------

    internal class WindowActionForm : InsertDialogBase
    {
        readonly MacroEvent source;
        readonly EventType kind;
        readonly ComboBox cboWin;
        readonly TextBox txtTitle;
        readonly NumericUpDown numDelay;
        readonly List<IntPtr> handles = new List<IntPtr>();   // 清單第 i 項的視窗（IntPtr.Zero = 原本設定的視窗）
        readonly Dictionary<uint, string> pidNames = new Dictionary<uint, string>();
        readonly WindowRef original;    // 修改時原本設定的視窗

        // 等待視窗
        ComboBox cboMode, cboTimeout;
        NumericUpDown numWait;
        // 切換視窗
        ComboBox cboShow;
        NumericUpDown numX, numY, numW, numH;
        Button btnNow;

        public IntPtr WinRoot = IntPtr.Zero;    // 選了目前開著的視窗
        public int WinId = -1;                  // 沿用原本的視窗編號

        public WindowActionForm(EventType kind, MacroEvent source, WindowRef srcWin)
            : base(Title(kind, source != null))
        {
            this.kind = kind;
            this.source = source;
            bool editing = source != null && source.Type == kind;
            if (editing && srcWin != null)
            {
                original = srcWin;
                WinId = source.Win;
            }

            cboWin = new ComboBox();
            cboWin.DropDownStyle = ComboBoxStyle.DropDownList;
            cboWin.Width = 380;
            cboWin.DropDownWidth = 520;
            Button refresh = new Button();
            refresh.Text = L.T("重新整理", "Refresh");
            refresh.AutoSize = true;
            refresh.Click += delegate { FillWindows(); };
            FlowLayoutPanel wp = new FlowLayoutPanel();
            wp.AutoSize = true;
            wp.WrapContents = false;
            wp.Margin = new Padding(0);
            wp.Controls.AddRange(new Control[] { cboWin, refresh });
            AddRow(L.T("視窗", "Window"), wp);
            FillWindows();

            txtTitle = new TextBox();
            txtTitle.Width = 240;
            txtTitle.Text = editing ? source.Text : "";
            AddRow(L.T("標題要包含（可留空）", "Title contains (optional)"), txtTitle);

            if (kind == EventType.WaitWindow)
            {
                cboMode = Combo(new string[] { L.T("等到視窗出現", "Until the window appears"), L.T("等到視窗關閉", "Until the window closes") },
                    editing && (source.Flags & EventFlag.WaitClose) != 0 ? 1 : 0);
                AddRow(L.T("等待", "Wait"), cboMode);
                numWait = MainForm.NewNumber(0, 3600000, editing ? source.Param : 30000, 0, 1000);
                AddRow(L.T("最多等（毫秒，0 = 一直等）", "Wait at most (ms, 0 = no limit)"), numWait);
                cboTimeout = Combo(new string[] { L.T("停止播放", "Stop playback"), L.T("繼續下一個動作", "Continue with the next action") },
                    editing && source.Vk == OnTimeout.Continue ? OnTimeout.Continue : OnTimeout.Stop);
                AddRow(L.T("等不到時", "If it times out"), cboTimeout);
            }
            else
            {
                cboShow = Combo(new string[] { L.T("叫到前景", "Bring to front"), L.T("叫到前景並最大化", "Bring to front and maximize"),
                    L.T("叫到前景並設定位置和大小", "Bring to front and set position and size"), L.T("最小化", "Minimize") },
                    editing ? Math.Max(ActivateMode.Front, Math.Min(ActivateMode.Minimize, source.Vk)) : ActivateMode.Front);   // 選單順序就是 ActivateMode
                AddRow(L.T("方式", "Action"), cboShow);
                numX = MainForm.NewNumber(-32000, 32000, editing ? source.X : 0, 0, 10);
                numY = MainForm.NewNumber(-32000, 32000, editing ? source.Y : 0, 0, 10);
                numW = MainForm.NewNumber(0, 32000, editing ? source.Data : 800, 0, 10);
                numH = MainForm.NewNumber(0, 32000, editing ? source.Param : 600, 0, 10);
                btnNow = new Button();
                btnNow.Text = L.T("用視窗目前的位置", "Use its current position");
                btnNow.AutoSize = true;
                btnNow.Click += delegate { UseCurrentRect(); };
                FlowLayoutPanel rp = new FlowLayoutPanel();
                rp.AutoSize = true;
                rp.WrapContents = false;
                rp.Margin = new Padding(0);
                rp.Controls.AddRange(new Control[] { MainForm.NewLabel("X"), numX, MainForm.NewLabel("Y"), numY,
                    MainForm.NewLabel(L.T("寬", "W")), numW, MainForm.NewLabel(L.T("高", "H")), numH });
                AddRow(L.T("位置和大小（像素）", "Position and size (px)"), rp);
                AddRow("", btnNow);
                cboShow.SelectedIndexChanged += delegate { UpdateFields(); };
                UpdateFields();
                AddHint(L.T("找不到視窗時，最多等「找視窗等」設定的秒數（主視窗左下角），還是找不到就停止播放。",
                    "If the window is not found, waits up to the \"Window wait\" setting (bottom left of the main window), then stops playback."));
            }

            numDelay = MainForm.NewNumber(0, 3600000, editing ? source.Delay : 0, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);
            AddHint(L.T("同一個程式、同一種視窗就算找到；同時開著好幾個時，優先找標題相同的。標題會變（例如瀏覽器、文件名稱）時，可以填「標題要包含」的一部分文字來分辨。",
                "Any window of the same program and kind counts; when several are open, the one with the same title is preferred. If the title changes (browsers, document names), enter part of it in \"Title contains\" to tell them apart."));
            AddButtons();
            if (editing) okButton.Text = L.T("確定", "OK");
        }

        static string Title(EventType kind, bool edit)
        {
            if (kind == EventType.WaitWindow)
                return edit ? L.T("修改等待視窗", "Edit wait for window") : L.T("插入等待視窗", "Insert wait for window");
            return edit ? L.T("修改切換視窗", "Edit switch window") : L.T("插入切換視窗", "Insert switch window");
        }

        static ComboBox Combo(string[] items, int index)
        {
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Width = 300;
            c.Items.AddRange(items);
            c.SelectedIndex = index;
            return c;
        }

        void FillWindows()
        {
            IntPtr keep = cboWin.SelectedIndex >= 0 && cboWin.SelectedIndex < handles.Count ? handles[cboWin.SelectedIndex] : IntPtr.Zero;
            cboWin.Items.Clear();
            handles.Clear();
            if (original != null)
            {
                cboWin.Items.Add(L.T("（原本設定的）", "(current setting) ") + original.Describe());
                handles.Add(IntPtr.Zero);
            }
            List<IntPtr> wins = new List<IntPtr>();
            try { wins = Native.TopWindows(); } catch { }
            foreach (IntPtr h in wins)
            {
                cboWin.Items.Add(PointPicker.Describe(h, pidNames));
                handles.Add(h);
            }
            int sel = handles.IndexOf(keep);
            if (sel < 0) sel = 0;
            if (cboWin.Items.Count > 0) cboWin.SelectedIndex = sel;
        }

        void UpdateFields()
        {
            bool rect = cboShow.SelectedIndex == ActivateMode.Move;
            numX.Enabled = numY.Enabled = numW.Enabled = numH.Enabled = btnNow.Enabled = rect;
        }

        IntPtr SelectedHandle()
        {
            int i = cboWin.SelectedIndex;
            if (i < 0 || i >= handles.Count) return IntPtr.Zero;
            if (handles[i] != IntPtr.Zero) return handles[i];
            return original != null ? Native.FindWindowFor(original, pidNames) : IntPtr.Zero;
        }

        void UseCurrentRect()
        {
            IntPtr h = SelectedHandle();
            if (h == IntPtr.Zero)
            {
                Warn(L.T("找不到這個視窗，請確認它有開著。", "Window not found. Make sure it is open."));
                return;
            }
            Native.RECT r = Native.GetNormalRect(h);
            numX.Value = Math.Max(numX.Minimum, Math.Min(numX.Maximum, r.Left));
            numY.Value = Math.Max(numY.Minimum, Math.Min(numY.Maximum, r.Top));
            numW.Value = Math.Max(numW.Minimum, Math.Min(numW.Maximum, r.Right - r.Left));
            numH.Value = Math.Max(numH.Minimum, Math.Min(numH.Maximum, r.Bottom - r.Top));
        }

        protected override bool ValidateInput()
        {
            int i = cboWin.SelectedIndex;
            if (i < 0 || i >= handles.Count)
            {
                Warn(L.T("請選擇一個視窗（要先把它開起來）。", "Choose a window (open it first)."));
                return false;
            }
            if (cboShow != null && cboShow.SelectedIndex == ActivateMode.Move && (numW.Value <= 0 || numH.Value <= 0))
            {
                Warn(L.T("請輸入視窗的寬和高。", "Enter the width and height of the window."));
                return false;
            }
            WinRoot = handles[i];
            if (WinRoot != IntPtr.Zero) WinId = -1;
            return true;
        }

        // win：視窗編號（主視窗依 WinRoot / WinId 決定）
        public MacroEvent BuildEvent(int win)
        {
            MacroEvent e = source != null ? source.Clone() : new MacroEvent();
            e.Type = kind;
            e.Delay = (int)numDelay.Value;
            e.Win = win;
            e.Text = MacroEvent.Clean(txtTitle.Text).Trim();
            e.RelX = e.RelY = 0;
            e.Scan = 0;
            if (kind == EventType.WaitWindow)
            {
                e.Flags = cboMode.SelectedIndex == 1 ? EventFlag.WaitClose : 0;
                e.Param = (int)numWait.Value;
                e.Vk = cboTimeout.SelectedIndex;
                e.X = e.Y = e.Data = 0;
            }
            else
            {
                e.Vk = cboShow.SelectedIndex;
                e.Flags = 0;
                bool rect = e.Vk == ActivateMode.Move;
                e.X = rect ? (int)numX.Value : 0;
                e.Y = rect ? (int)numY.Value : 0;
                e.Data = rect ? (int)numW.Value : 0;
                e.Param = rect ? (int)numH.Value : 0;
            }
            return e;
        }
    }
}
