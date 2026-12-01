using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 定時執行：什麼時候自動播放哪一格巨集
    //   每天     指定時間，可以選星期幾
    //   一次     指定日期時間，執行後自動停用
    //   每隔     每隔幾秒 / 分鐘 / 小時，可以限定星期幾與時段（例如 09:00–18:00）
    // 這個檔案只有計算，不碰 Windows，可以做自動測試
    // ------------------------------------------------------------------

    internal enum ScheduleKind { Daily, Once, Interval }

    internal enum ScheduleAction
    {
        None,          // 還沒到
        Run,           // 現在執行
        Wait,          // 到了，但程式正在忙：先等（最多 5 分鐘）
        SkippedBusy,   // 程式一直在忙，這一次略過
        Missed         // 錯過太久（例如電腦睡眠），這一次略過
    }

    internal class ScheduleEntry
    {
        public bool Enabled = true;
        public int Slot = 1;                    // 第幾格巨集（1～12）
        public ScheduleKind Kind = ScheduleKind.Daily;
        public int TimeOfDay = 8 * 60;          // 每天：幾點幾分（從 0 點起算的分鐘數）
        public int Days = 127;                  // 星期幾：bit0 = 星期一 … bit6 = 星期日
        public DateTime At = DateTime.Today.AddDays(1).AddHours(8);   // 一次：日期時間
        public int IntervalSec = 600;           // 每隔：秒數
        public int WindowStart = -1;            // 每隔：只在這段時間內（分鐘數），-1 = 不限
        public int WindowEnd = -1;

        // 執行中的狀態（不存檔）
        public DateTime Next = DateTime.MinValue;   // 下次執行；MinValue = 還沒算，MaxValue = 不會再執行
        public bool Waiting;                        // 到了但在等程式空閒
        public DateTime LastRun = DateTime.MinValue;

        public ScheduleEntry Clone()
        {
            return (ScheduleEntry)MemberwiseClone();
        }

        public bool HasWindow { get { return WindowStart >= 0 && WindowEnd >= 0 && WindowStart != WindowEnd; } }

        // 設定改了：下次執行時間重算
        public void Reset()
        {
            Next = DateTime.MinValue;
            Waiting = false;
        }

        // ---------------- 顯示 ----------------

        public static string TimeText(int minutes)
        {
            return (minutes / 60).ToString("00") + ":" + (minutes % 60).ToString("00");
        }

        static readonly string[] DayZh = { "一", "二", "三", "四", "五", "六", "日" };
        static readonly string[] DayEn = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

        public static string DayName(int i)
        {
            return L.En ? DayEn[i] : DayZh[i];
        }

        public string DaysText()
        {
            int d = Days & 127;
            if (d == 127) return L.T("每天", "every day");
            if (d == 31) return L.T("星期一到五", "Mon–Fri");
            if (d == 96) return L.T("週末", "weekends");
            if (d == 0) return L.T("（沒有選星期）", "(no days selected)");
            List<string> names = new List<string>();
            for (int i = 0; i < 7; i++)
                if ((d & (1 << i)) != 0) names.Add(DayName(i));
            return (L.En ? "" : "星期") + string.Join(L.T("、", ", "), names.ToArray());
        }

        public static string IntervalText(int sec)
        {
            if (sec % 3600 == 0) return L.Fmt("{0} 小時", "{0} h", sec / 3600);
            if (sec % 60 == 0) return L.Fmt("{0} 分鐘", "{0} min", sec / 60);
            return L.Fmt("{0} 秒", "{0} s", sec);
        }

        public string Describe()
        {
            switch (Kind)
            {
                case ScheduleKind.Daily:
                    string d = DaysText();
                    if (L.En && d.Length > 0) d = char.ToUpperInvariant(d[0]) + d.Substring(1);   // 英文句首大寫
                    return d + " " + TimeText(TimeOfDay);
                case ScheduleKind.Once:
                    return L.T("一次 ", "Once ") + At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                default:
                    string s = L.Fmt("每隔 {0}", "Every {0}", IntervalText(IntervalSec));
                    if ((Days & 127) != 127) s += L.T("，", ", ") + DaysText();
                    if (HasWindow) s += L.T("，", ", ") + TimeText(WindowStart) + "–" + TimeText(WindowEnd);
                    return s;
            }
        }

        public static string NextText(DateTime t)
        {
            if (t == DateTime.MinValue) return "";
            if (t == DateTime.MaxValue) return L.T("（不會再執行）", "(will not run again)");
            DateTime today = DateTime.Today;
            if (t.Date == today) return t.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            if (t.Date == today.AddDays(1)) return L.T("明天 ", "tomorrow ") + t.ToString("HH:mm", CultureInfo.InvariantCulture);
            return t.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        // ---------------- 存檔（設定檔的 sch 行） ----------------
        // sch  啟用  格  種類  時間  星期  日期時間  間隔秒數  時段開始  時段結束

        public string ToLine()
        {
            return string.Join("\t", new string[] {
                "sch",
                Enabled ? "1" : "0",
                Slot.ToString(CultureInfo.InvariantCulture),
                Kind == ScheduleKind.Daily ? "daily" : Kind == ScheduleKind.Once ? "once" : "every",
                TimeText(TimeOfDay),
                Days.ToString(CultureInfo.InvariantCulture),
                At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                IntervalSec.ToString(CultureInfo.InvariantCulture),
                WindowStart >= 0 ? TimeText(WindowStart) : "",
                WindowEnd >= 0 ? TimeText(WindowEnd) : ""
            });
        }

        // 格式不對傳回 null
        public static ScheduleEntry FromLine(string line)
        {
            try
            {
                string[] p = line.Split('\t');
                if (p.Length < 10 || p[0] != "sch") return null;
                ScheduleEntry e = new ScheduleEntry();
                e.Enabled = p[1] == "1";
                e.Slot = int.Parse(p[2], CultureInfo.InvariantCulture);
                if (e.Slot < 1 || e.Slot > 12) return null;
                e.Kind = p[3] == "once" ? ScheduleKind.Once : p[3] == "every" ? ScheduleKind.Interval : ScheduleKind.Daily;
                e.TimeOfDay = ParseTime(p[4]);
                if (e.TimeOfDay < 0) e.TimeOfDay = 8 * 60;
                e.Days = int.Parse(p[5], CultureInfo.InvariantCulture) & 127;
                e.At = DateTime.ParseExact(p[6], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                e.IntervalSec = Math.Max(1, int.Parse(p[7], CultureInfo.InvariantCulture));
                e.WindowStart = ParseTime(p[8]);
                e.WindowEnd = ParseTime(p[9]);
                return e;
            }
            catch
            {
                return null;
            }
        }

        // "08:30" → 510；空白或格式不對傳回 -1
        public static int ParseTime(string s)
        {
            s = (s ?? "").Trim();
            string[] p = s.Split(':');
            int h, m;
            if (p.Length != 2 || !int.TryParse(p[0], out h) || !int.TryParse(p[1], out m)) return -1;
            if (h < 0 || h > 23 || m < 0 || m > 59) return -1;
            return h * 60 + m;
        }
    }

    internal static class Scheduler
    {
        public const int LateLimitMinutes = 5;   // 錯過超過 5 分鐘（例如電腦睡眠）就不補做
        public const int BusyWaitMinutes = 5;    // 程式忙碌時最多等 5 分鐘

        static bool DayAllowed(ScheduleEntry e, DateTime t)
        {
            int bit = ((int)t.DayOfWeek + 6) % 7;     // 星期一 = 0 … 星期日 = 6
            return (e.Days & (1 << bit)) != 0;
        }

        static bool InWindow(ScheduleEntry e, DateTime t)
        {
            if (!e.HasWindow) return true;
            int m = t.Hour * 60 + t.Minute;
            if (e.WindowStart < e.WindowEnd) return m >= e.WindowStart && m < e.WindowEnd;
            return m >= e.WindowStart || m < e.WindowEnd;   // 跨過半夜，例如 22:00–06:00
        }

        // from 之後（不含 from）第一個執行時間；不會再執行傳回 MaxValue
        public static DateTime NextRun(ScheduleEntry e, DateTime from)
        {
            switch (e.Kind)
            {
                case ScheduleKind.Once:
                    return e.At > from ? e.At : DateTime.MaxValue;

                case ScheduleKind.Daily:
                    if ((e.Days & 127) == 0) return DateTime.MaxValue;
                    for (int d = 0; d <= 7; d++)
                    {
                        DateTime t = from.Date.AddDays(d).AddMinutes(e.TimeOfDay);
                        if (t > from && DayAllowed(e, t)) return t;
                    }
                    return DateTime.MaxValue;

                default:
                    if ((e.Days & 127) == 0 || e.IntervalSec <= 0) return DateTime.MaxValue;
                    DateTime c = from.AddSeconds(e.IntervalSec);
                    if (DayAllowed(e, c) && InWindow(e, c)) return c;
                    // 不在允許的星期 / 時段：等到下一個時段開始（沒有時段就是那一天的 0 點）
                    bool crossing = e.HasWindow && e.WindowStart > e.WindowEnd;      // 跨過半夜的時段，例如 22:00–06:00
                    for (int d = 0; d <= 8; d++)
                    {
                        // 跨夜時段在「允許的那一天」的 0 點～結束也算（星期五 23:55 之後，星期一 00:00 就在時段裡）
                        if (crossing)
                        {
                            DateTime m = c.Date.AddDays(d);
                            if (m >= c && DayAllowed(e, m) && InWindow(e, m)) return m;
                        }
                        DateTime s = c.Date.AddDays(d).AddMinutes(e.HasWindow ? e.WindowStart : 0);
                        if (s >= c && DayAllowed(e, s) && InWindow(e, s)) return s;
                    }
                    return DateTime.MaxValue;
            }
        }

        // 每秒呼叫一次：決定這個排程現在要做什麼，並更新下次執行時間
        public static ScheduleAction Check(ScheduleEntry e, DateTime now, bool busy)
        {
            if (!e.Enabled) return ScheduleAction.None;
            if (e.Next == DateTime.MinValue) e.Next = NextRun(e, now);
            if (e.Next == DateTime.MaxValue || now < e.Next) return ScheduleAction.None;

            DateTime due = e.Next;
            bool tooLate = (now - due).TotalMinutes > LateLimitMinutes;

            // 到時間時沒有在等（例如電腦睡眠醒來才發現）而且太晚了：是「錯過」，不管現在忙不忙
            if (tooLate && !e.Waiting)
            {
                Advance(e, due, now);
                return ScheduleAction.Missed;
            }
            // 到時間時程式在忙，等了一陣子：等太久就算「忙碌略過」
            if (busy || (tooLate && e.Waiting))
            {
                // 每隔一段時間執行的：上一次還沒播完（或在忙）就略過這一次，不排隊
                if (e.Kind == ScheduleKind.Interval || (now - due).TotalMinutes > BusyWaitMinutes)
                {
                    Advance(e, due, now);
                    return ScheduleAction.SkippedBusy;
                }
                e.Waiting = true;
                return ScheduleAction.Wait;
            }
            Advance(e, due, now);
            e.LastRun = now;
            return ScheduleAction.Run;
        }

        static void Advance(ScheduleEntry e, DateTime due, DateTime now)
        {
            e.Waiting = false;
            if (e.Kind == ScheduleKind.Once)
            {
                e.Next = DateTime.MaxValue;
                e.Enabled = false;          // 一次的排程：做過（或略過）就停用
                return;
            }
            // 每隔：從預定時間往後算，避免越跑越晚；如果已經落後（例如睡眠後）就從現在算
            DateTime n = NextRun(e, e.Kind == ScheduleKind.Interval ? due : now);
            if (n <= now) n = NextRun(e, now);
            e.Next = n;
        }

        // 所有啟用的排程裡，最早的下次執行時間（狀態列顯示用）；沒有傳回 MaxValue
        public static DateTime Earliest(List<ScheduleEntry> list, out ScheduleEntry which)
        {
            DateTime best = DateTime.MaxValue;
            which = null;
            foreach (ScheduleEntry e in list)
            {
                if (!e.Enabled || e.Next == DateTime.MinValue || e.Next == DateTime.MaxValue) continue;
                if (e.Next < best) { best = e.Next; which = e; }
            }
            return best;
        }
    }
}
