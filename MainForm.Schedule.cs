using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 主視窗：定時執行（計算在 Schedule.cs）
    // 每秒檢查一次；到時間先倒數 5 秒（和啟動時自動執行同一套倒數，按停止鍵取消）
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        List<ScheduleEntry> schedules = new List<ScheduleEntry>();
        bool schedulePaused;
        ToolStripStatusLabel lblNext;      // 狀態列右邊：下次定時執行

        string[] SlotLabels()
        {
            string[] r = new string[SlotCount];
            for (int i = 0; i < SlotCount; i++) r[i] = slots[i].Label() + "  (" + slots[i].Hotkey() + ")";
            return r;
        }

        void EditSchedules()
        {
            using (ScheduleListForm f = new ScheduleListForm(schedules, schedulePaused, SlotLabels()))
            {
                List<ScheduleEntry> live = new List<ScheduleEntry>(schedules);
                List<string> before = new List<string>();
                foreach (ScheduleEntry x in live) before.Add(x.ToLine());
                modalDepth++;
                DialogResult r;
                try { r = f.ShowDialog(this); }
                finally { modalDepth--; }
                if (r != DialogResult.OK) return;
                bool wasPaused = schedulePaused;
                // 對話框開著時原本的排程還在走：沒有改過的那幾個沿用現在的狀態，不要用打開時的複本蓋回去
                List<ScheduleEntry> merged = new List<ScheduleEntry>();
                foreach (ScheduleEntry x in f.Result)
                {
                    int i = before.IndexOf(x.ToLine());
                    merged.Add(i >= 0 ? live[i] : x);
                    if (i >= 0) before[i] = null;
                }
                schedules = merged;
                schedulePaused = f.Paused;
                if (wasPaused && !schedulePaused) foreach (ScheduleEntry e in schedules) e.Reset();
            }
            SaveConfig();
            CheckSchedules();
            SetStatus(schedulePaused
                ? L.T("定時執行已暫停。", "Scheduled runs are paused.")
                : L.Fmt("定時執行：{0} 個排程。", "Scheduled runs: {0}.", schedules.Count));
        }

        void SetSchedulePaused(bool paused)
        {
            if (paused == schedulePaused) return;
            schedulePaused = paused;
            if (!paused) foreach (ScheduleEntry e in schedules) e.Reset();   // 恢復時從現在重新算，不補做暫停期間的
            SaveConfig();
            CheckSchedules();
            SetStatus(paused ? L.T("定時執行已暫停。", "Scheduled runs are paused.") : L.T("定時執行已恢復。", "Scheduled runs resumed."));
        }

        // 正在做別的事：錄製、播放、倒數、對話框開著
        bool BusyForSchedule()
        {
            return recording || playing || autoRunTimer != null || modalDepth > 0
                || Application.OpenForms.Count > 1;
        }

        // 每秒呼叫一次
        void CheckSchedules()
        {
            if (lblNext == null) return;
            if (schedules.Count == 0)
            {
                lblNext.Text = "";
                return;
            }
            if (schedulePaused)
            {
                lblNext.Text = L.T("定時執行：暫停中", "Schedule: paused");
                return;
            }

            DateTime now = DateTime.Now;
            bool busy = BusyForSchedule();
            bool changed = false;
            foreach (ScheduleEntry e in schedules.ToArray())
            {
                bool wasEnabled = e.Enabled;
                bool wasWaiting = e.Waiting;
                ScheduleAction a = Scheduler.Check(e, now, busy);
                if (e.Enabled != wasEnabled) changed = true;
                string label = slots[e.Slot - 1].Label();
                switch (a)
                {
                    case ScheduleAction.Run:
                        MacroSlot s = slots[e.Slot - 1];
                        if (s.IsEmpty)
                        {
                            ScheduleNote(L.Fmt("定時執行 {0}（{1}）：這一格沒有巨集，略過。", "Scheduled run of {0} ({1}): the slot is empty, skipped.", label, e.Describe()));
                            break;
                        }
                        StartCountdown(e.Slot, e);
                        busy = true;          // 同一秒只開始一個
                        break;
                    case ScheduleAction.Wait:
                        if (!wasWaiting)
                            ScheduleNote(L.Fmt("定時執行 {0}：程式忙碌中，等空閒再執行（最多等 {1} 分鐘）。", "Scheduled run of {0}: busy, will run when idle (waiting up to {1} min).", label, Scheduler.BusyWaitMinutes));
                        break;
                    case ScheduleAction.SkippedBusy:
                        // 兩種情況會走到這裡：到時間時程式忙碌（「每隔」不排隊），或已經等了太久（等的期間忙碌可能已經結束）
                        if (wasWaiting)
                            ScheduleNote(L.Fmt("定時執行 {0}（{1}）：等了超過 {2} 分鐘還沒能執行，這一次略過。", "Scheduled run of {0} ({1}): could not run after waiting more than {2} min, skipped.",
                                label, e.Describe(), Scheduler.BusyWaitMinutes));
                        else
                            ScheduleNote(L.Fmt("定時執行 {0}（{1}）：程式忙碌中，這一次略過。", "Scheduled run of {0} ({1}): busy, skipped this time.", label, e.Describe()));
                        break;
                    case ScheduleAction.Missed:
                        ScheduleNote(L.Fmt("定時執行 {0}（{1}）：錯過超過 {2} 分鐘（例如電腦睡眠），這一次略過。", "Scheduled run of {0} ({1}): missed by more than {2} min (for example during sleep), skipped.", label, e.Describe(), Scheduler.LateLimitMinutes));
                        break;
                }
            }
            if (changed) SaveConfig();
            UpdateNextLabel();
        }

        void UpdateNextLabel()
        {
            ScheduleEntry which;
            DateTime t = Scheduler.Earliest(schedules, out which);
            lblNext.Text = which == null ? L.T("定時執行：沒有排定", "Schedule: nothing pending")
                : L.Fmt("下次定時：{0}  {1}", "Next scheduled: {0}  {1}", ScheduleEntry.NextText(t), slots[which.Slot - 1].Label());
        }

        // 狀態列 + 播放紀錄
        void ScheduleNote(string text)
        {
            SetStatus(text);
            playLog.Write(text);
        }

        void LoadSchedulesFromConfig()
        {
            schedulePaused = Option("schPaused", false);
        }
    }
}
