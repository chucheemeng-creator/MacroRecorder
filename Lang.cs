// 介面語言：中文 / English
// 每個顯示給使用者看的字串都寫成 L.T("中文", "English")，兩種語言放在一起，
// 改文字時一眼就看得到另一種語言要不要跟著改。

using System;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MacroRecorder
{
    internal static class L
    {
        // true = 英文介面。程式啟動時依設定決定，執行中不會改變
        public static bool En;

        public static string T(string zh, string en)
        {
            return En ? en : zh;
        }

        // string.Format(L.T(中文, English), ...) 的簡寫；英文時把「1 actions」這種改成單數「1 action」
        public static string Fmt(string zh, string en, params object[] args)
        {
            string s = string.Format(En ? en : zh, args);
            return En ? Singular(s) : s;
        }

        // 數字剛好是 1 的時候，後面的名詞改成單數（只處理列在這裡的字；中文不用）。
        // 只改名詞，不改動詞：英文句子寫成不需要跟著數量變的動詞，例如「Blocked by Windows: {0} inputs」
        // 而不是「{0} inputs were blocked」。用到新的名詞時加進下面的清單
        static readonly Regex one = new Regex(
            @"(?<![\d.,\-+])\b1 ((?:more |selected |disabled |mouse |keyboard |simulated key / mouse |macro |window |""Run program"" )?)" +
            @"(action|round|time|row|macro|step|minute|second|hour|day|level|keystroke|input|file|backup|counter|match|pass|image" +
            @"|warning|error|problem|item|record|slot|setting|window|field|character|breakpoint|call|id)(es|s)\b");
        static readonly Regex oneEntry = new Regex(@"(?<![\d.,\-])\b1 (entr)ies\b");

        public static string Singular(string s)
        {
            return oneEntry.Replace(one.Replace(s, "1 $1$2"), "1 $1y");
        }

        // pref："zh" = 中文，"en" = 英文，其他（空白）= 跟著 Windows 的介面語言
        public static void Apply(string pref)
        {
            if (pref == "zh") En = false;
            else if (pref == "en") En = true;
            else En = !CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        // 英文用 Segoe UI 比較好看；中文用微軟正黑體
        public static Font UiFont()
        {
            return new Font(En ? "Segoe UI" : "Microsoft JhengHei UI", 9F);
        }
    }
}
