using System;
using System.Collections.Generic;
using System.Globalization;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 動作清單搜尋（Ctrl+F）：在每一行的動作、內容、視窗文字裡找
    //   - 不分大小寫；用空格隔開好幾個字時，每個字都要出現
    //   - 「#12」直接跳到第 12 行
    // 這個檔案只有比對，不碰介面，可以做自動測試
    // ------------------------------------------------------------------

    internal static class ListSearch
    {
        // 拆成要找的字（空白隔開）
        public static string[] Terms(string query)
        {
            List<string> t = new List<string>();
            foreach (string s in (query ?? "").Split(new char[] { ' ', '　', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                t.Add(s);
            return t.ToArray();
        }

        public static bool Matches(string rowText, string[] terms)
        {
            if (terms.Length == 0) return false;
            foreach (string t in terms)
                if (rowText.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        // 所有符合的行（由小到大）
        public static List<int> FindAll(IList<string> rows, string query)
        {
            List<int> hits = new List<int>();
            string[] terms = Terms(query);
            if (terms.Length == 0) return hits;
            for (int i = 0; i < rows.Count; i++)
                if (Matches(rows[i], terms)) hits.Add(i);
            return hits;
        }

        // 從 current 往下（或往上）找下一個符合的；include = 目前這一行也算（剛打字時用）。
        // 傳回 hits 裡的位置，沒有傳回 -1；wrapped = 繞回開頭（或結尾）
        public static int Pick(List<int> hits, int current, bool forward, bool include, out bool wrapped)
        {
            wrapped = false;
            if (hits.Count == 0) return -1;
            if (forward)
            {
                for (int k = 0; k < hits.Count; k++)
                    if (hits[k] > current || (include && hits[k] == current)) return k;
                wrapped = current >= 0;
                return 0;
            }
            for (int k = hits.Count - 1; k >= 0; k--)
                if (hits[k] < current || (include && hits[k] == current)) return k;
            wrapped = current >= 0;
            return hits.Count - 1;
        }

        // 「#12」或「＃12」：跳到第 12 行（傳回索引 11）；不是這種格式或超出範圍傳回 -1
        public static int RowJump(string query, int count)
        {
            string q = (query ?? "").Trim();
            if (q.Length < 2 || (q[0] != '#' && q[0] != '＃')) return -1;
            int n;
            if (!int.TryParse(q.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out n)) return -1;
            return n >= 1 && n <= count ? n - 1 : -1;
        }
    }
}
