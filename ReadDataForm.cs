using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 讀取資料：每執行一次讀檔案的下一筆，欄位用 {名稱} 帶進「輸入文字」
    // ------------------------------------------------------------------

    internal class ReadDataForm : InsertDialogBase
    {
        readonly MacroEvent source;
        readonly TextBox txtFile;
        readonly CheckBox chkHeader;
        readonly ComboBox cboCounter, cboEnd;
        readonly NumericUpDown numDelay;
        readonly Label lblPreview;

        public ReadDataForm(MacroEvent source, List<string> counterNames)
            : base(source != null ? L.T("修改讀取資料", "Edit read data") : L.T("插入讀取資料", "Insert read data"))
        {
            this.source = source;
            bool editing = source != null && source.Type == EventType.ReadData;
            string f = "", c = "";
            if (editing) MacroEvent.SplitCommand(source.Text, out f, out c);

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
                    d.Filter = L.T("資料檔 (*.csv;*.txt;*.tsv)|*.csv;*.txt;*.tsv|所有檔案 (*.*)|*.*", "Data files (*.csv;*.txt;*.tsv)|*.csv;*.txt;*.tsv|All files (*.*)|*.*");
                    if (d.ShowDialog(this) == DialogResult.OK) txtFile.Text = StoredPath(d.FileName);
                }
            };
            FlowLayoutPanel fp = new FlowLayoutPanel();
            fp.AutoSize = true;
            fp.WrapContents = false;
            fp.Margin = new Padding(0);
            fp.Controls.AddRange(new Control[] { txtFile, browse });
            AddRow(L.T("資料檔（CSV 或文字檔）", "Data file (CSV or text)"), fp);

            chkHeader = new CheckBox();
            chkHeader.Text = L.T("第一行是欄位名稱", "The first row has the field names");
            chkHeader.AutoSize = true;
            chkHeader.Checked = editing ? (source.Flags & EventFlag.HeaderRow) != 0 : true;
            AddRow("", chkHeader);

            lblPreview = MainForm.NewLabel("");
            lblPreview.MaximumSize = new Size(460, 0);
            AddRow(L.T("內容", "Contents"), lblPreview);

            cboCounter = new ComboBox();
            cboCounter.DropDownStyle = ComboBoxStyle.DropDown;
            cboCounter.Width = 200;
            foreach (string n in counterNames) cboCounter.Items.Add(n);
            cboCounter.Text = c != "" ? c : L.T("第幾筆", "row");
            AddRow(L.T("讀到第幾筆記在計數", "Keep the position in counter"), cboCounter);

            cboEnd = new ComboBox();
            cboEnd.DropDownStyle = ComboBoxStyle.DropDownList;
            cboEnd.Width = 300;
            cboEnd.Items.AddRange(new object[] { L.T("跳出所在的迴圈", "Break out of the loop"), L.T("結束播放", "End playback"), L.T("從第一筆再讀", "Start over from the first row") });
            cboEnd.SelectedIndex = editing ? Math.Max(ReadEnd.BreakLoop, Math.Min(ReadEnd.Restart, source.Vk)) : ReadEnd.BreakLoop;   // 選單順序就是 ReadEnd
            AddRow(L.T("讀完時", "When all rows are read"), cboEnd);

            numDelay = MainForm.NewNumber(0, 3600000, editing ? source.Delay : 0, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);

            AddHint(L.T("每執行一次讀下一筆。「輸入文字」裡用 {欄位名稱} 帶入，例如 {姓名}；也可以用 {1} {2} 代表第幾欄。通常放在「迴圈（0 = 一直重複）」的最前面，讀完自動跳出迴圈。",
                "Each time it runs, it reads the next row. Use {field name} in \"Type text\", such as {name}; {1} {2} mean column 1, 2. Usually put it first inside a \"Loop (0 = forever)\": the loop ends when all rows are read."));
            AddHint(L.T("讀到第幾筆記在計數裡：勾選「計數跨次累積」就能下次接著讀；「計數歸零…」或「計數 設為 0」從頭開始。從 Excel 另存成 CSV（UTF-8 或一般的都可以），或直接複製貼上存成 .txt（Tab 分隔）。",
                "The position is kept in a counter: tick \"Keep counters between runs\" to continue next time; \"Reset counters…\" or \"Counter set to 0\" starts over. Save from Excel as CSV (UTF-8 or regular), or paste into a .txt file (tab-separated)."));
            AddButtons();
            if (editing) okButton.Text = L.T("確定", "OK");

            txtFile.TextChanged += delegate { Preview(); };
            chkHeader.CheckedChanged += delegate { Preview(); };
            Preview();
        }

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

        // 讀一次檔案，顯示筆數、欄位和第一筆
        void Preview()
        {
            string f = txtFile.Text.Trim();
            if (f == "")
            {
                lblPreview.Text = L.T("（選擇資料檔後會顯示筆數和欄位）", "(choose a data file to see its rows and fields)");
                return;
            }
            try
            {
                string path = DataFile.Resolve(f);
                if (!File.Exists(path))
                {
                    lblPreview.Text = L.T("找不到這個檔案", "File not found");
                    return;
                }
                DataFile d = DataFile.Load(path, chkHeader.Checked);
                string first = "";
                if (d.Rows.Count > 0)
                {
                    List<string> p = new List<string>();
                    foreach (KeyValuePair<string, string> kv in d.Fields(0))
                    {
                        int dummy;
                        if (int.TryParse(kv.Key, out dummy) && d.Names.Length > 0) continue;
                        p.Add("{" + kv.Key + "} = " + (kv.Value.Length > 24 ? kv.Value.Substring(0, 24) + "…" : kv.Value));
                    }
                    first = "\n" + L.T("第一筆：", "First row: ") + string.Join(L.T("，", ", "), p.ToArray());
                }
                lblPreview.Text = L.Fmt("{0} 筆，欄位：{1}", "{0} rows, fields: {1}", d.Rows.Count, d.NamesText()) + first;
            }
            catch (Exception ex)
            {
                lblPreview.Text = L.T("無法讀取：", "Could not read: ") + ex.Message;
            }
        }

        static string CleanName(string s)
        {
            return MacroEvent.CleanCounterName(s);
        }

        protected override bool ValidateInput()
        {
            string f = txtFile.Text.Trim();
            if (f == "" || f.IndexOf('|') >= 0)
            {
                Warn(L.T("請選擇資料檔（路徑不能有 | 字元）。", "Choose a data file (the path cannot contain |)."));
                return false;
            }
            if (CleanName(cboCounter.Text) == "")
            {
                Warn(L.T("請輸入記位置用的計數名稱。", "Enter the name of the counter that keeps the position."));
                return false;
            }
            return true;
        }

        public MacroEvent BuildEvent()
        {
            MacroEvent e = source != null ? source.Clone() : new MacroEvent();
            e.Type = EventType.ReadData;
            e.Delay = (int)numDelay.Value;
            e.Text = txtFile.Text.Trim() + "|" + CleanName(cboCounter.Text);
            e.Flags = chkHeader.Checked ? EventFlag.HeaderRow : 0;
            e.Vk = cboEnd.SelectedIndex;
            e.Win = -1;
            e.X = e.Y = e.RelX = e.RelY = 0;
            e.Data = e.Scan = e.Param = 0;
            return e;
        }
    }
}
