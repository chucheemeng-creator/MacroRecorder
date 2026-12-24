using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 主視窗：動作清單搜尋（Ctrl+F 開啟，F3 / Shift+F3 下一個 / 上一個，Esc 關閉）
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        FlowLayoutPanel findBar;
        TextBox txtFind;
        Label lblFind;
        Button btnFindAll;

        void BuildFindBar(Control parent)
        {
            findBar = new FlowLayoutPanel();
            findBar.Dock = DockStyle.Top;
            findBar.AutoSize = true;
            findBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            findBar.WrapContents = true;
            findBar.Padding = new Padding(0, 2, 0, 2);
            findBar.Visible = false;

            txtFind = new TextBox();
            txtFind.Width = 220;
            txtFind.Margin = new Padding(3, 4, 3, 3);
            txtFind.TextChanged += delegate { FindStep(true, true); };
            txtFind.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { FindStep(!e.Shift, false); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { HideFind(); e.SuppressKeyPress = true; }
            };

            Button prev = NewButton(L.T("▲ 上一個", "▲ Previous"), delegate { FindStep(false, false); });
            Button next = NewButton(L.T("▼ 下一個", "▼ Next"), delegate { FindStep(true, false); });
            btnFindAll = NewButton(L.T("全選符合的", "Select all matches"), delegate { SelectAllMatches(); });
            Button close = NewButton("✕", delegate { HideFind(); });
            lblFind = NewLabel("");

            findBar.Controls.Add(NewLabel(L.T("搜尋：", "Find:")));
            findBar.Controls.AddRange(new Control[] { txtFind, prev, next, btnFindAll, close, lblFind });
            findBar.Controls.Add(NewLabel(L.T("（Enter / F3 下一個，Shift+F3 上一個，#12 跳到第 12 行，Esc 關閉）",
                "(Enter / F3 next, Shift+F3 previous, #12 goes to row 12, Esc closes)")));
            parent.Controls.Add(findBar);
        }

        void ShowFind()
        {
            findBar.Visible = true;
            txtFind.Focus();
            txtFind.SelectAll();
            if (txtFind.Text != "") FindStep(true, true);
        }

        void HideFind()
        {
            findBar.Visible = false;
            list.Focus();
        }

        // 每一行給搜尋用的文字：和清單上看到的一樣
        string RowSearchText(MacroEvent ev)
        {
            return (ev.Disabled ? L.T("（停用）", "(off) ") : "") + ev.DisplayName() + "  " + RowDetail(ev) + "  " + RowWindow(ev);
        }

        List<int> FindHits()
        {
            List<string> rows = new List<string>(cur.Events.Count);
            foreach (MacroEvent ev in cur.Events) rows.Add(RowSearchText(ev));
            return ListSearch.FindAll(rows, txtFind.Text);
        }

        // forward：往下找；include：目前這一行也算（打字時邊打邊找）
        void FindStep(bool forward, bool include)
        {
            if (recording) return;      // 錄製中清單的筆數比資料慢一拍
            if (!findBar.Visible)
            {
                if (include || txtFind.Text == "") { ShowFind(); return; }
                findBar.Visible = true;      // 搜尋列關著按 F3：打開並照方向找下一個
            }
            lblFind.ForeColor = SystemColors.ControlText;
            string q = txtFind.Text;
            if (ListSearch.Terms(q).Length == 0)
            {
                lblFind.Text = "";
                return;
            }

            int jump = ListSearch.RowJump(q, cur.Events.Count);
            if (jump >= 0)
            {
                SelectRow(jump);
                lblFind.Text = L.Fmt("第 {0} 行", "Row {0}", jump + 1);
                return;
            }

            List<int> hits = FindHits();
            if (hits.Count == 0)
            {
                lblFind.ForeColor = Color.Firebrick;
                lblFind.Text = L.T("找不到", "Not found");
                return;
            }
            List<int> sel = SelectedRows();
            int current = sel.Count > 0 ? (forward ? sel[0] : sel[sel.Count - 1]) : -1;
            bool wrapped;
            int k = ListSearch.Pick(hits, current, forward, include, out wrapped);
            SelectRow(hits[k]);
            lblFind.Text = L.Fmt("第 {0} / {1} 個", "{0} of {1}", k + 1, hits.Count)
                + (wrapped ? (forward ? L.T("（從頭再找）", " (wrapped to the top)") : L.T("（從尾再找）", " (wrapped to the bottom)")) : "");
        }

        // 把符合的全部選起來（之後可以一起停用、刪除、改延遲…）
        void SelectAllMatches()
        {
            if (recording || ListSearch.Terms(txtFind.Text).Length == 0) return;
            List<int> hits = FindHits();
            lblFind.ForeColor = hits.Count == 0 ? Color.Firebrick : SystemColors.ControlText;
            if (hits.Count == 0)
            {
                lblFind.Text = L.T("找不到", "Not found");
                return;
            }
            SelectRows(hits);
            lblFind.Text = L.Fmt("已選取 {0} 個", "{0} selected", hits.Count);
            list.Focus();
        }
    }
}
