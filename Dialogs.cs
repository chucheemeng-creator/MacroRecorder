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
    // 簡單的輸入對話框
    // ------------------------------------------------------------------

    // ------------------------------------------------------------------
    // 高縮放（例如 150%）時的版面：
    //   按鈕跟著字的大小長大，不會把字切掉；
    //   會換行的說明文字（設了最大寬度的 Label）用整個對話框的寬度，不要擠在左半邊
    // ------------------------------------------------------------------
    internal static class UiFit
    {
        public static void Buttons(params Button[] buttons)
        {
            foreach (Button b in buttons)
            {
                b.AutoSize = true;
                b.AutoSizeMode = AutoSizeMode.GrowOnly;      // 至少原本的大小，字放不下再長大
            }
        }

        // 對話框顯示前調整一次；container = 決定對話框寬度的那個表格
        public static void WrapLabels(Form f, Control container)
        {
            f.Load += delegate { FitLabels(f, container); };
        }

        static void FitLabels(Form f, Control container)
        {
            List<Label> labels = new List<Label>();
            Collect(container, labels);
            if (labels.Count == 0) return;
            float scale = 1;
            try
            {
                using (Graphics g = f.CreateGraphics()) scale = g.DpiX / 96F;
            }
            catch { }
            // 1. 程式裡寫的最大寬度是 100% 時的像素，先照縮放放大
            if (scale > 1)
                foreach (Label l in labels)
                    l.MaximumSize = new Size((int)(l.MaximumSize.Width * scale), 0);
            container.PerformLayout();
            // 2. 再放寬到表格的寬度（只放寬，不縮小）
            int width = container.ClientSize.Width;
            foreach (Label l in labels)
            {
                if (l.Parent == null) continue;
                Point p = container.PointToClient(l.Parent.PointToScreen(l.Location));
                int w = width - p.X - l.Margin.Right - 2;
                if (w > l.MaximumSize.Width) l.MaximumSize = new Size(w, 0);
            }
        }

        static void Collect(Control c, List<Label> labels)
        {
            foreach (Control child in c.Controls)
            {
                Label l = child as Label;
                if (l != null && l.AutoSize && l.MaximumSize.Width > 0) labels.Add(l);
                Collect(child, labels);
            }
        }
    }

    internal static class Dialogs
    {
        static Form NewDialog(string title, out TableLayoutPanel table)
        {
            Form f = new Form();
            f.Text = title;
            f.AutoScaleMode = AutoScaleMode.Dpi;
            f.AutoScaleDimensions = new SizeF(96F, 96F);
            f.Font = L.UiFont();
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.StartPosition = FormStartPosition.CenterParent;
            f.AutoSize = true;
            f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            f.Padding = new Padding(0, 0, 10, 10);

            table = new TableLayoutPanel();
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnCount = 1;
            table.Location = new Point(10, 10);
            f.Controls.Add(table);
            UiFit.WrapLabels(f, table);
            return f;
        }

        static void AddButtons(Form f, TableLayoutPanel table)
        {
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.AutoSize = true;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;
            buttons.Margin = new Padding(0, 8, 0, 0);
            Button cancel = new Button();
            cancel.Text = L.T("取消", "Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            Button ok = new Button();
            ok.Text = L.T("確定", "OK");
            ok.DialogResult = DialogResult.OK;
            UiFit.Buttons(ok, cancel);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            table.Controls.Add(buttons);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
        }

        static Label PromptLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.MaximumSize = new Size(420, 0);
            l.Margin = new Padding(3, 3, 3, 6);
            return l;
        }

        public static bool PromptNumber(IWin32Window owner, string title, string prompt,
                                        int min, int max, ref int value, ref int modalDepth)
        {
            TableLayoutPanel table;
            using (Form f = NewDialog(title, out table))
            {
                table.Controls.Add(PromptLabel(prompt));
                NumericUpDown n = MainForm.NewNumber(min, max, value, 0, 100);
                n.Width = 140;
                table.Controls.Add(n);
                AddButtons(f, table);
                f.Shown += delegate { n.Select(0, n.Text.Length); n.Focus(); };

                modalDepth++;
                DialogResult r;
                try { r = f.ShowDialog(owner); }
                finally { modalDepth--; }
                if (r != DialogResult.OK) return false;
                value = (int)n.Value;
                return true;
            }
        }

        // 多選時調整延遲：選做法、填數字。value 傳入第一個選取動作的延遲（「改成固定值」的預設）
        public static bool PromptDelay(IWin32Window owner, int count, int firstDelay, out int mode, out int value, ref int modalDepth)
        {
            mode = DelayEdit.Set;
            value = 0;
            TableLayoutPanel table;
            using (Form f = NewDialog(L.T("修改延遲", "Change delay"), out table))
            {
                table.Controls.Add(PromptLabel(L.Fmt("調整選取的 {0} 個動作的延遲：", "Adjust the delay of the {0} selected actions:", count)));

                ComboBox how = new ComboBox();
                how.DropDownStyle = ComboBoxStyle.DropDownList;
                how.Width = 320;
                how.Items.AddRange(new object[] {
                    L.T("全部改成（毫秒）", "Set all to (ms)"),
                    L.T("按比例（%，150 = 放慢 1.5 倍）", "Scale (%, 150 = 1.5 times slower)"),
                    L.T("增加 / 減少（毫秒，負數 = 減少）", "Add / subtract (ms, negative = subtract)"),
                    L.T("上限：超過的改成（毫秒）", "Cap: longer delays become (ms)"),
                    L.T("下限：不到的改成（毫秒）", "Floor: shorter delays become (ms)") });
                table.Controls.Add(how);

                NumericUpDown n = MainForm.NewNumber(-DelayEdit.Max, DelayEdit.Max, 0, 0, 10);
                n.Width = 140;
                table.Controls.Add(n);
                AddButtons(f, table);

                // 錄製或手改的 .mcr 可能有超過 1 小時的延遲：先夾進欄位的範圍
                int[] def = { Math.Max(0, Math.Min(DelayEdit.Max, firstDelay)), 150, 100, 500, 100 };
                how.SelectedIndexChanged += delegate
                {
                    int m = how.SelectedIndex;
                    n.Minimum = -DelayEdit.Max;      // 先放寬再設值
                    n.Value = def[m];
                    n.Minimum = m == DelayEdit.Add ? -DelayEdit.Max : 0;
                };
                how.SelectedIndex = DelayEdit.Set;
                f.Shown += delegate { n.Select(0, n.Text.Length); n.Focus(); };

                modalDepth++;
                DialogResult r;
                try { r = f.ShowDialog(owner); }
                finally { modalDepth--; }
                if (r != DialogResult.OK) return false;
                mode = how.SelectedIndex;
                value = (int)n.Value;
                return true;
            }
        }

        public static bool PromptText(IWin32Window owner, string title, string prompt,
                                      ref string value, ref int modalDepth)
        {
            TableLayoutPanel table;
            using (Form f = NewDialog(title, out table))
            {
                table.Controls.Add(PromptLabel(prompt));
                TextBox t = new TextBox();
                t.Width = 400;
                t.Text = value;
                table.Controls.Add(t);
                AddButtons(f, table);

                modalDepth++;
                DialogResult r;
                try { r = f.ShowDialog(owner); }
                finally { modalDepth--; }
                if (r != DialogResult.OK) return false;
                value = t.Text;
                return true;
            }
        }
    }
}
