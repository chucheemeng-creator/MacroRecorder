using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 定時執行：排程清單
    // ------------------------------------------------------------------

    internal class ScheduleListForm : Form
    {
        public List<ScheduleEntry> Result = new List<ScheduleEntry>();
        public bool Paused;

        readonly string[] slotLabels;
        readonly ListView list;
        readonly CheckBox chkPaused;
        bool filling;

        public ScheduleListForm(List<ScheduleEntry> current, bool paused, string[] slotLabels)
        {
            this.slotLabels = slotLabels;
            foreach (ScheduleEntry e in current) Result.Add(e.Clone());
            Paused = paused;

            Text = L.T("定時執行", "Scheduled runs");
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = L.UiFont();
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            ClientSize = new Size(640, 360);
            MinimumSize = new Size(520, 300);

            list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.GridLines = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.CheckBoxes = true;
            list.Columns.Add(L.T("巨集", "Macro"), 170);
            list.Columns.Add(L.T("時間", "When"), 270);
            list.Columns.Add(L.T("下次執行", "Next run"), 150);
            list.ItemChecked += delegate(object s, ItemCheckedEventArgs e)
            {
                if (filling) return;
                ScheduleEntry se = (ScheduleEntry)e.Item.Tag;
                se.Enabled = e.Item.Checked;
                se.Reset();
                RefreshRow(e.Item);
            };
            list.DoubleClick += delegate { EditSelected(); };

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.Padding = new Padding(4);
            Button add = Btn(L.T("新增…", "Add…"), delegate { AddNew(); });
            Button edit = Btn(L.T("修改…", "Edit…"), delegate { EditSelected(); });
            Button del = Btn(L.T("刪除", "Delete"), delegate { DeleteSelected(); });
            chkPaused = new CheckBox();
            chkPaused.Text = L.T("暫停全部定時執行", "Pause all scheduled runs");
            chkPaused.AutoSize = true;
            chkPaused.Checked = paused;
            chkPaused.Margin = new Padding(16, 7, 3, 3);
            buttons.Controls.AddRange(new Control[] { add, edit, del, chkPaused });

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Bottom;
            bottom.AutoSize = true;
            bottom.FlowDirection = FlowDirection.RightToLeft;
            bottom.Padding = new Padding(4);
            Button cancel = Btn(L.T("取消", "Cancel"), null);
            cancel.DialogResult = DialogResult.Cancel;
            Button ok = Btn(L.T("確定", "OK"), delegate
            {
                Paused = chkPaused.Checked;
                DialogResult = DialogResult.OK;
            });
            bottom.Controls.Add(cancel);
            bottom.Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = cancel;

            Label hint = MainForm.NewLabel(L.Fmt(
                "程式要開著（可以縮在系統匣）才會執行。到時間會先倒數 {0} 秒，可以按停止鍵取消；程式忙碌時最多等 {1} 分鐘；電腦睡眠等原因錯過超過 {2} 分鐘就不補做。",
                "The program must be running (it can be in the tray). A {0}-second countdown comes first; press the stop key to cancel. If the program is busy it waits up to {1} minutes; runs missed by more than {2} minutes (for example during sleep) are skipped.",
                5, Scheduler.BusyWaitMinutes, Scheduler.LateLimitMinutes));
            hint.Dock = DockStyle.Bottom;
            hint.ForeColor = SystemColors.GrayText;
            hint.Padding = new Padding(6, 4, 6, 0);
            hint.MaximumSize = new Size(620, 0);
            Resize += delegate { if (ClientSize.Width > 0) hint.MaximumSize = new Size(ClientSize.Width, 0); };

            Controls.Add(list);
            Controls.Add(hint);
            Controls.Add(buttons);
            Controls.Add(bottom);

            Fill();
        }

        static Button Btn(string text, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.Padding = new Padding(4, 1, 4, 1);
            if (click != null) b.Click += click;
            return b;
        }

        string SlotText(int slot)
        {
            return slot >= 1 && slot <= slotLabels.Length ? slotLabels[slot - 1] : "#" + slot;
        }

        void Fill()
        {
            filling = true;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (ScheduleEntry e in Result)
            {
                ListViewItem it = new ListViewItem(new string[] { "", "", "" });
                it.Tag = e;
                it.Checked = e.Enabled;
                list.Items.Add(it);
                RefreshRow(it);
            }
            list.EndUpdate();
            filling = false;
        }

        void RefreshRow(ListViewItem it)
        {
            ScheduleEntry e = (ScheduleEntry)it.Tag;
            it.SubItems[0].Text = SlotText(e.Slot);
            it.SubItems[1].Text = e.Describe();
            DateTime next = e.Next;
            if (next == DateTime.MinValue) next = Scheduler.NextRun(e, DateTime.Now);
            it.SubItems[2].Text = e.Enabled ? ScheduleEntry.NextText(next) : L.T("（停用）", "(disabled)");
        }

        void AddNew()
        {
            ScheduleEntry e = new ScheduleEntry();
            if (list.SelectedItems.Count > 0) e.Slot = ((ScheduleEntry)list.SelectedItems[0].Tag).Slot;
            using (ScheduleEditForm f = new ScheduleEditForm(e, slotLabels, true))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                f.Entry.Reset();
                Result.Add(f.Entry);
            }
            Fill();
            list.Items[list.Items.Count - 1].Selected = true;
        }

        void EditSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            int i = list.SelectedIndices[0];
            using (ScheduleEditForm f = new ScheduleEditForm(Result[i].Clone(), slotLabels, false))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                f.Entry.Reset();
                Result[i] = f.Entry;
            }
            Fill();
            list.Items[i].Selected = true;
        }

        void DeleteSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            Result.RemoveAt(list.SelectedIndices[0]);
            Fill();
        }
    }

    // ------------------------------------------------------------------
    // 定時執行：新增 / 修改一個排程
    // ------------------------------------------------------------------

    internal class ScheduleEditForm : InsertDialogBase
    {
        public ScheduleEntry Entry;

        readonly ComboBox cboSlot;
        readonly RadioButton rbDaily, rbOnce, rbEvery;
        readonly DateTimePicker dtTime, dtAt, dtWinStart, dtWinEnd;
        readonly CheckBox[] chkDays = new CheckBox[7];
        readonly NumericUpDown numEvery;
        readonly ComboBox cboUnit;
        readonly CheckBox chkWindow;
        readonly Control dayRow, everyRow, windowRow;

        public ScheduleEditForm(ScheduleEntry e, string[] slotLabels, bool isNew)
            : base(isNew ? L.T("新增定時執行", "Add scheduled run") : L.T("修改定時執行", "Edit scheduled run"))
        {
            Entry = e;

            cboSlot = new ComboBox();
            cboSlot.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSlot.Width = 260;
            cboSlot.Items.AddRange(slotLabels);
            cboSlot.SelectedIndex = Math.Max(0, Math.Min(slotLabels.Length - 1, e.Slot - 1));
            AddRow(L.T("播放巨集", "Play macro"), cboSlot);

            FlowLayoutPanel kinds = Flow();
            rbDaily = Radio(L.T("每天 / 每週", "Daily / weekly"));
            rbOnce = Radio(L.T("只執行一次", "Once"));
            rbEvery = Radio(L.T("每隔一段時間", "Repeatedly"));
            kinds.Controls.AddRange(new Control[] { rbDaily, rbOnce, rbEvery });
            AddRow(L.T("方式", "Type"), kinds);

            dtTime = TimePicker(e.TimeOfDay);
            AddRow(L.T("時間", "Time"), dtTime);

            FlowLayoutPanel days = Flow();
            for (int i = 0; i < 7; i++)
            {
                chkDays[i] = new CheckBox();
                chkDays[i].Text = ScheduleEntry.DayName(i);
                chkDays[i].AutoSize = true;
                chkDays[i].Checked = (e.Days & (1 << i)) != 0;
                chkDays[i].Margin = new Padding(0, 3, 6, 0);
                days.Controls.Add(chkDays[i]);
            }
            dayRow = days;
            AddRow(L.T("星期", "Days"), days);

            dtAt = new DateTimePicker();
            dtAt.Format = DateTimePickerFormat.Custom;
            dtAt.CustomFormat = "yyyy-MM-dd HH:mm";
            dtAt.Width = 170;
            dtAt.Value = e.At > DateTime.Now.AddYears(-1) ? e.At : DateTime.Today.AddDays(1).AddHours(8);
            AddRow(L.T("日期時間", "Date and time"), dtAt);

            FlowLayoutPanel every = Flow();
            numEvery = new NumericUpDown();
            numEvery.Minimum = 1;
            numEvery.Maximum = 99999;
            numEvery.Width = 80;
            cboUnit = new ComboBox();
            cboUnit.DropDownStyle = ComboBoxStyle.DropDownList;
            cboUnit.Width = 90;
            cboUnit.Items.AddRange(new object[] { L.T("秒", "seconds"), L.T("分鐘", "minutes"), L.T("小時", "hours") });
            int sec = Math.Max(1, e.IntervalSec);
            if (sec % 3600 == 0) { cboUnit.SelectedIndex = 2; numEvery.Value = Math.Min(99999, sec / 3600); }
            else if (sec % 60 == 0) { cboUnit.SelectedIndex = 1; numEvery.Value = Math.Min(99999, sec / 60); }
            else { cboUnit.SelectedIndex = 0; numEvery.Value = Math.Min(99999, sec); }
            every.Controls.Add(numEvery);
            every.Controls.Add(cboUnit);
            everyRow = every;
            AddRow(L.T("每隔", "Every"), every);

            FlowLayoutPanel window = Flow();
            chkWindow = new CheckBox();
            chkWindow.Text = L.T("只在", "Only between");
            chkWindow.AutoSize = true;
            chkWindow.Checked = e.HasWindow;
            chkWindow.Margin = new Padding(0, 5, 3, 0);
            dtWinStart = TimePicker(e.WindowStart >= 0 ? e.WindowStart : 9 * 60);
            dtWinEnd = TimePicker(e.WindowEnd >= 0 ? e.WindowEnd : 18 * 60);
            window.Controls.Add(chkWindow);
            window.Controls.Add(dtWinStart);
            window.Controls.Add(MainForm.NewLabel(L.T("到", "and")));
            window.Controls.Add(dtWinEnd);
            window.Controls.Add(MainForm.NewLabel(L.T("之間", "")));
            windowRow = window;
            AddRow(L.T("時段", "Hours"), window);

            AddHint(L.T("「每隔一段時間」：上一次還在播放時，這一次會略過，不會排隊。時段可以跨過半夜，例如 22:00 到 06:00。",
                "\"Repeatedly\": if the previous run is still playing, that run is skipped, not queued. The hours may cross midnight, for example 22:00 and 06:00."));

            if (e.Kind == ScheduleKind.Once) rbOnce.Checked = true;
            else if (e.Kind == ScheduleKind.Interval) rbEvery.Checked = true;
            else rbDaily.Checked = true;
            foreach (RadioButton r in new RadioButton[] { rbDaily, rbOnce, rbEvery })
                r.CheckedChanged += delegate { UpdateEnabled(); };
            chkWindow.CheckedChanged += delegate { UpdateEnabled(); };
            UpdateEnabled();

            AddButtons();
            okButton.Text = L.T("確定", "OK");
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

        static RadioButton Radio(string text)
        {
            RadioButton r = new RadioButton();
            r.Text = text;
            r.AutoSize = true;
            r.Margin = new Padding(0, 3, 12, 0);
            return r;
        }

        static DateTimePicker TimePicker(int minutes)
        {
            DateTimePicker d = new DateTimePicker();
            d.Format = DateTimePickerFormat.Custom;
            d.CustomFormat = "HH:mm";
            d.ShowUpDown = true;
            d.Width = 75;
            d.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, minutes)));
            return d;
        }

        static int MinutesOf(DateTimePicker d)
        {
            return d.Value.Hour * 60 + d.Value.Minute;
        }

        void UpdateEnabled()
        {
            dtTime.Enabled = rbDaily.Checked;
            dayRow.Enabled = rbDaily.Checked || rbEvery.Checked;
            dtAt.Enabled = rbOnce.Checked;
            everyRow.Enabled = rbEvery.Checked;
            windowRow.Enabled = rbEvery.Checked;
            dtWinStart.Enabled = dtWinEnd.Enabled = rbEvery.Checked && chkWindow.Checked;
        }

        int DaysMask()
        {
            int m = 0;
            for (int i = 0; i < 7; i++) if (chkDays[i].Checked) m |= 1 << i;
            return m;
        }

        protected override bool ValidateInput()
        {
            if ((rbDaily.Checked || rbEvery.Checked) && DaysMask() == 0)
            {
                Warn(L.T("請至少選一個星期。", "Choose at least one day."));
                return false;
            }
            DateTime at = dtAt.Value;
            at = new DateTime(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0);
            if (rbOnce.Checked && at <= DateTime.Now)
            {
                Warn(L.T("這個時間已經過了，請選以後的時間。", "That time has already passed. Choose a later time."));
                return false;
            }
            int unit = cboUnit.SelectedIndex == 2 ? 3600 : cboUnit.SelectedIndex == 1 ? 60 : 1;
            int sec = (int)Math.Min(int.MaxValue / 2, (long)numEvery.Value * unit);
            if (rbEvery.Checked && sec < 10)
            {
                Warn(L.T("間隔至少 10 秒（執行前還有 5 秒倒數）。", "The interval must be at least 10 seconds (there is a 5-second countdown before each run)."));
                return false;
            }
            if (rbEvery.Checked && chkWindow.Checked && MinutesOf(dtWinStart) == MinutesOf(dtWinEnd))
            {
                Warn(L.T("時段的開始和結束不能一樣。", "The start and end of the hours cannot be the same."));
                return false;
            }

            Entry.Slot = cboSlot.SelectedIndex + 1;
            Entry.Kind = rbOnce.Checked ? ScheduleKind.Once : rbEvery.Checked ? ScheduleKind.Interval : ScheduleKind.Daily;
            Entry.TimeOfDay = MinutesOf(dtTime);
            Entry.Days = DaysMask();
            Entry.At = at;
            Entry.IntervalSec = sec;
            Entry.WindowStart = chkWindow.Checked ? MinutesOf(dtWinStart) : -1;
            Entry.WindowEnd = chkWindow.Checked ? MinutesOf(dtWinEnd) : -1;
            Entry.Enabled = true;
            return true;
        }
    }
}
