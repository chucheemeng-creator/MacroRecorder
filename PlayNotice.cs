using System;
using System.Globalization;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 播完通知（右下角）的文字：標題最多 63 字、內容最多 255 字（Windows 的限制）
    // 只組文字，不碰 Windows，可以做自動測試
    // ------------------------------------------------------------------

    internal static class PlayNotice
    {
        public const int MaxTitle = 63;
        public const int MaxText = 255;

        // 例如「45 秒」「3 分 05 秒」「1 小時 02 分」
        public static string Duration(TimeSpan t)
        {
            long s = (long)Math.Round(t.TotalSeconds);
            if (s < 60) return L.Fmt("{0} 秒", "{0} s", s);
            if (s < 3600) return L.Fmt("{0} 分 {1:00} 秒", "{0} min {1:00} s", s / 60, s % 60);
            return L.Fmt("{0} 小時 {1:00} 分", "{0} h {1:00} min", s / 3600, (s % 3600) / 60);
        }

        // error = "" 是正常播完
        public static void Build(string label, int rounds, string error, string counters, TimeSpan elapsed,
                                 out string title, out string text)
        {
            if (error != "")
            {
                title = Cut(label + L.T(" 播放中斷", " stopped with an error"), MaxTitle);
                string tail = "\n" + L.T("按這裡開啟播放紀錄", "Click here to open the playback log");
                string head = L.Fmt("完成 {0} 輪，{1} 後中斷：", "{0} rounds done, stopped after {1}: ", rounds, Duration(elapsed));
                text = Cut(head + OneLine(error), MaxText - tail.Length) + tail;
                return;
            }
            title = Cut(label + L.T(" 播放完成", " finished"), MaxTitle);
            string body = L.Fmt("共 {0} 輪，耗時 {1}", "{0} rounds in {1}", rounds, Duration(elapsed));
            if (counters != "") body += "\n" + L.T("計數：", "Counters: ") + counters;
            text = Cut(body, MaxText);
        }

        // 錯誤訊息裡的換行改成空格，通知比較好讀
        static string OneLine(string s)
        {
            return s.Replace("\r", "").Replace("\n", " ").Trim();
        }

        public static string Cut(string s, int max)
        {
            if (s.Length <= max) return s;
            return s.Substring(0, max - 1) + "…";
        }
    }
}
