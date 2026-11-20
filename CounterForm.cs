using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 計數：加 / 減 / 設為某個數字，或把所有計數寫進紀錄
    // ------------------------------------------------------------------

    public class CounterForm : InsertDialogBase
    {
        readonly MacroEvent source;
        readonly ComboBox cboName, cboOp;
        readonly NumericUpDown numValue, numDelay;

        // names：這個巨集裡已經用到的計數名稱（下拉選單用）
        public CounterForm(MacroEvent source, List<string> names)
            : base(source != null ? L.T("修改計數", "Edit counter") : L.T("插入計數", "Insert counter"))
        {
            this.source = source;
            bool editing = source != null && source.Type == EventType.Counter;

            cboName = new ComboBox();
            cboName.DropDownStyle = ComboBoxStyle.DropDown;
            cboName.Width = 200;
            foreach (string n in names) cboName.Items.Add(n);
            cboName.Text = editing ? source.Text : (names.Count > 0 ? names[0] : L.T("次數", "count"));
            AddRow(L.T("名稱（例如：中獎、沒中）", "Name (e.g. win, lose)"), cboName);

            cboOp = new ComboBox();
            cboOp.DropDownStyle = ComboBoxStyle.DropDownList;
            cboOp.Width = 240;
            cboOp.Items.AddRange(new object[] { L.T("加", "Add"), L.T("減", "Subtract"), L.T("設為", "Set to"),
                L.T("把目前所有計數寫進紀錄", "Write all counters to the log") });
            cboOp.SelectedIndex = editing ? Math.Max(CounterOp.Add, Math.Min(CounterOp.Log, source.Vk)) : CounterOp.Add;   // 選單順序就是 CounterOp
            AddRow(L.T("動作", "Operation"), cboOp);

            numValue = MainForm.NewNumber(-1000000000, 1000000000, editing ? source.Param : 1, 0, 1);
            AddRow(L.T("數值", "Value"), numValue);

            numDelay = MainForm.NewNumber(0, 3600000, editing ? source.Delay : 0, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);

            AddHint(L.T("每次播放開始時，所有計數都從 0 開始；播放結束時，計數結果和比例會寫進播放紀錄、顯示在狀態列。",
                "All counters start at 0 when playback starts; when it ends, the results and percentages are written to the playback log and shown in the status bar."));
            AddHint(L.T("比例是用所有計數的合計來算，所以每個計數要代表一種結果，例如「中獎」和「沒中」。",
                "Percentages use the total of all counters, so each counter should be one outcome, e.g. \"win\" and \"lose\"."));
            AddHint(L.T("「輸入文字」裡可以用 {名稱} 帶入目前的數字，例如 {次數:000} 會打成 007。",
                "In \"Type text\", {name} is replaced by the current value; e.g. {count:000} types 007."));
            AddButtons();
            if (editing) okButton.Text = L.T("確定", "OK");

            cboOp.SelectedIndexChanged += delegate { UpdateFields(); };
            UpdateFields();
        }

        void UpdateFields()
        {
            bool log = cboOp.SelectedIndex == CounterOp.Log;
            cboName.Enabled = !log;
            numValue.Enabled = !log;
        }

        static string CleanName(string s)
        {
            return MacroEvent.CleanCounterName(s);
        }

        protected override bool ValidateInput()
        {
            if (cboOp.SelectedIndex != CounterOp.Log && CleanName(cboName.Text) == "")
            {
                Warn(L.T("請輸入計數的名稱。", "Enter a name for the counter."));
                return false;
            }
            return true;
        }

        public MacroEvent BuildEvent()
        {
            MacroEvent e = source != null ? source.Clone() : new MacroEvent();
            e.Type = EventType.Counter;
            e.Delay = (int)numDelay.Value;
            e.Vk = cboOp.SelectedIndex;
            e.Text = e.Vk == CounterOp.Log ? "" : CleanName(cboName.Text);
            e.Param = e.Vk == CounterOp.Log ? 0 : (int)numValue.Value;
            e.Win = -1;
            e.X = e.Y = e.RelX = e.RelY = 0;
            e.Data = e.Scan = e.Flags = 0;
            return e;
        }
    }
}
