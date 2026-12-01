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
    // 修改單一動作的對話框
    // ------------------------------------------------------------------

    public class EditEventForm : Form
    {
        class TypeItem
        {
            public EventType Type;
            public TypeItem(EventType t) { Type = t; }
            public override string ToString() { return MacroEvent.NameOf(Type); }
        }

        readonly MacroEvent source;
        public MacroEvent Result;

        ComboBox cboType;
        NumericUpDown numDelay, numX, numY, numWheel, numWait, numCharGap;
        ComboBox cboXButton;
        TextBox txtKey, txtText;
        Label lblPos;
        int keyVk, keyScan, keyFlags;
        TableLayoutPanel table;
        List<Control[]> keyRows = new List<Control[]>();
        List<Control[]> posRows = new List<Control[]>();
        List<Control[]> xRows = new List<Control[]>();
        List<Control[]> wheelRows = new List<Control[]>();
        List<Control[]> waitRows = new List<Control[]>();
        List<Control[]> textRows = new List<Control[]>();
        List<Control[]> charGapRows = new List<Control[]>();
        List<Control[]> xyRows = new List<Control[]>();

        public EditEventForm(MacroEvent ev, WindowRef win)
        {
            source = ev;
            keyVk = ev.Vk;
            keyScan = ev.Scan;
            keyFlags = ev.Flags;

            Text = L.T("修改動作", "Edit action");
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

            // 動作類型：只能換成同一類的動作
            cboType = new ComboBox();
            cboType.DropDownStyle = ComboBoxStyle.DropDownList;
            cboType.Width = 180;
            foreach (EventType t in SameCategory(ev.Type))
            {
                // 「目前游標位置」的點擊沒有座標，不能改成「滑鼠移動」（插入對話框也不允許）
                if (t == EventType.MouseMove && ev.Win == MacroEvent.AtCursor) continue;
                int i = cboType.Items.Add(new TypeItem(t));
                if (t == ev.Type) cboType.SelectedIndex = i;
            }
            AddRow(L.T("動作", "Action"), cboType, null);

            numDelay = MainForm.NewNumber(0, 3600000, ev.Delay, 0, 10);
            AddRow(L.T("延遲（毫秒）", "Delay (ms)"), numDelay, null);

            // 按鍵
            txtKey = new TextBox();
            txtKey.ReadOnly = true;
            txtKey.Width = 180;
            txtKey.BackColor = SystemColors.Window;
            txtKey.Text = ((Keys)keyVk).ToString();
            txtKey.PreviewKeyDown += delegate(object s, PreviewKeyDownEventArgs e) { e.IsInputKey = true; };
            txtKey.KeyDown += TxtKey_KeyDown;
            AddRow(L.T("按鍵（點這裡後按下新按鍵）", "Key (click here, then press the new key)"), txtKey, keyRows);

            // 座標
            bool rel = ev.Win >= 0;
            lblPos = MainForm.NewLabel(ev.Win == MacroEvent.AtCursor ? L.T("位置：播放時的目前游標位置（不移動滑鼠）", "Position: the cursor position at playback time (mouse is not moved)")
                : rel ? L.T("座標相對於視窗：", "Coordinates relative to window: ") + (win != null ? win.Describe() : "#" + ev.Win)
                : L.T("座標為螢幕絕對座標", "Absolute screen coordinates"));
            lblPos.ForeColor = SystemColors.GrayText;
            table.Controls.Add(lblPos);
            table.SetColumnSpan(lblPos, 2);
            posRows.Add(new Control[] { lblPos });
            numX = MainForm.NewNumber(-100000, 100000, rel ? ev.RelX : ev.X, 0, 1);
            numY = MainForm.NewNumber(-100000, 100000, rel ? ev.RelY : ev.Y, 0, 1);
            AddRow("X", numX, xyRows);
            AddRow("Y", numY, xyRows);

            // 側鍵
            cboXButton = new ComboBox();
            cboXButton.DropDownStyle = ComboBoxStyle.DropDownList;
            cboXButton.Items.Add(L.T("X1（上一頁）", "X1 (Back)"));
            cboXButton.Items.Add(L.T("X2（下一頁）", "X2 (Forward)"));
            cboXButton.SelectedIndex = ev.Vk == 2 ? 1 : 0;
            AddRow(L.T("側鍵", "Side button"), cboXButton, xRows);

            // 滾輪
            numWheel = MainForm.NewNumber(-12000, 12000, ev.Data, 0, 120);
            AddRow(L.T("刻度（一格 = 120，負數往下/往左）", "Delta (one notch = 120; negative = down / left)"), numWheel, wheelRows);

            // 等待
            numWait = MainForm.NewNumber(0, 3600000, ev.Data, 0, 100);
            AddRow(L.T("等待（毫秒，不受速度影響）", "Wait (ms, not affected by speed)"), numWait, waitRows);

            // 註解 / 輸入文字
            bool typing = ev.Type == EventType.TypeText;
            txtText = new TextBox();
            txtText.Width = 320;
            if (typing)
            {
                txtText.Multiline = true;
                txtText.AcceptsReturn = true;
                txtText.ScrollBars = ScrollBars.Vertical;
                txtText.Height = 80;
                txtText.Text = ev.Text.Replace("\n", "\r\n");
            }
            else
            {
                txtText.Text = ev.Text;
            }
            AddRow(typing ? L.T("文字（換行會按 Enter）", "Text (line breaks press Enter)") : L.T("註解", "Comment"), txtText, textRows);
            numCharGap = MainForm.NewNumber(0, 10000, typing ? ev.Data : 20, 0, 10);
            AddRow(L.T("每個字間隔（毫秒）", "Delay per character (ms)"), numCharGap, charGapRows);

            // 按鈕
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
            ok.Click += Ok_Click;
            UiFit.Buttons(ok, cancel);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            table.Controls.Add(buttons);
            table.SetColumnSpan(buttons, 2);
            AcceptButton = ok;
            CancelButton = cancel;

            Controls.Add(table);
            UiFit.WrapLabels(this, table);
            cboType.SelectedIndexChanged += delegate { ShowFieldsFor(SelectedType()); };
            ShowFieldsFor(ev.Type);
        }

        void AddRow(string label, Control control, List<Control[]> group)
        {
            Label l = MainForm.NewLabel(label);
            control.Margin = new Padding(3, 3, 3, 3);
            table.Controls.Add(l);
            table.Controls.Add(control);
            if (group != null) group.Add(new Control[] { l, control });
        }

        static void SetVisible(List<Control[]> rows, bool visible)
        {
            foreach (Control[] row in rows)
                foreach (Control c in row) c.Visible = visible;
        }

        EventType SelectedType()
        {
            TypeItem item = cboType.SelectedItem as TypeItem;
            return item != null ? item.Type : source.Type;
        }

        void ShowFieldsFor(EventType t)
        {
            bool key = t == EventType.KeyDown || t == EventType.KeyUp;
            bool x = t == EventType.XDown || t == EventType.XUp;
            bool wheel = t == EventType.Wheel || t == EventType.HWheel;
            bool wait = t == EventType.Wait;
            bool text = t == EventType.Comment || t == EventType.TypeText;
            bool marker = t == EventType.Else || t == EventType.EndIf || t == EventType.EndLoop || t == EventType.Break;
            bool pos = !key && !wait && !text && !marker;
            SetVisible(keyRows, key);
            SetVisible(posRows, pos);
            SetVisible(xyRows, pos && source.Win != MacroEvent.AtCursor);
            SetVisible(xRows, x);
            SetVisible(wheelRows, wheel);
            SetVisible(waitRows, wait);
            SetVisible(textRows, text);
            SetVisible(charGapRows, t == EventType.TypeText);
        }

        static EventType[] SameCategory(EventType t)
        {
            switch (t)
            {
                case EventType.KeyDown:
                case EventType.KeyUp:
                    return new EventType[] { EventType.KeyDown, EventType.KeyUp };
                case EventType.XDown:
                case EventType.XUp:
                    return new EventType[] { EventType.XDown, EventType.XUp };
                case EventType.Wheel:
                case EventType.HWheel:
                    return new EventType[] { EventType.Wheel, EventType.HWheel };
                case EventType.Wait:
                    return new EventType[] { EventType.Wait };
                case EventType.Comment:
                    return new EventType[] { EventType.Comment };
                case EventType.TypeText:
                    return new EventType[] { EventType.TypeText };
                case EventType.Else:
                case EventType.EndIf:
                case EventType.EndLoop:
                case EventType.Break:
                    return new EventType[] { t };
            }
            return new EventType[] {
                EventType.MouseMove,
                EventType.LeftDown, EventType.LeftUp,
                EventType.RightDown, EventType.RightUp,
                EventType.MiddleDown, EventType.MiddleUp
            };
        }

        void TxtKey_KeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Keys k = e.KeyCode;
            // WinForms 不分左右，預設當成左邊的鍵
            if (k == Keys.ControlKey) k = Keys.LControlKey;
            else if (k == Keys.ShiftKey) k = Keys.LShiftKey;
            else if (k == Keys.Menu) k = Keys.LMenu;
            if (k == Keys.None) return;

            keyVk = (int)k;
            keyScan = (int)Native.MapVirtualKey((uint)keyVk, 0);
            keyFlags = Native.IsExtendedKey(k) ? EventFlag.ExtendedKey : 0;
            txtKey.Text = k.ToString();
        }

        void Ok_Click(object sender, EventArgs e)
        {
            MacroEvent r = source.Clone();
            r.Type = SelectedType();
            r.Delay = (int)numDelay.Value;

            if (r.IsKeyboard)
            {
                r.Vk = keyVk;
                r.Scan = keyScan;
                r.Flags = keyFlags;
            }
            else if (r.Type == EventType.Wait)
            {
                r.Data = (int)numWait.Value;
            }
            else if (r.Type == EventType.Comment)
            {
                r.Text = MacroEvent.Clean(txtText.Text);
            }
            else if (r.Type == EventType.TypeText)
            {
                r.Text = txtText.Text.Replace("\r\n", "\n").Replace("\r", "\n");
                r.Data = (int)numCharGap.Value;
            }
            else if (r.IsFlow)
            {
                // 只有延遲可以改
            }
            else
            {
                if (r.Win == MacroEvent.AtCursor)
                {
                    // 沒有座標
                }
                else if (r.Win >= 0)
                {
                    r.RelX = (int)numX.Value;
                    r.RelY = (int)numY.Value;
                }
                else
                {
                    r.X = (int)numX.Value;
                    r.Y = (int)numY.Value;
                }
                if (r.Type == EventType.XDown || r.Type == EventType.XUp)
                    r.Vk = cboXButton.SelectedIndex == 1 ? 2 : 1;
                if (r.Type == EventType.Wheel || r.Type == EventType.HWheel)
                    r.Data = (int)numWheel.Value;
            }

            Result = r;
            DialogResult = DialogResult.OK;
        }
    }
}
