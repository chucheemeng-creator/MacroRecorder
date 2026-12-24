using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 讀取資料：CSV 或文字檔，一行一筆
    //   .csv：逗號分隔（支援 "..." 引號、引號裡的逗號和換行）
    //   其他：有 Tab 就用 Tab 分隔（從 Excel 複製貼上的就是這種），沒有就整行算一欄
    //   第一行可以當欄位名稱；不管有沒有，{1} {2} {3}… 也都可以用
    //   編碼：UTF-8（有沒有 BOM 都可以），不是 UTF-8 就當成系統預設編碼（中文 Windows 的 Excel CSV）
    // 這個檔案不碰介面，可以做自動測試
    // ------------------------------------------------------------------

    internal class DataFile
    {
        public string[] Names = new string[0];               // 欄位名稱
        public List<string[]> Rows = new List<string[]>();    // 資料（不含欄位名稱那一行）

        public static DataFile Load(string path, bool header)
        {
            byte[] b = ReadShared(path);
            string text;
            // Excel 另存「Unicode 文字」是 UTF-16（開頭有 BOM）
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) text = Encoding.Unicode.GetString(b, 2, b.Length - 2);
            else if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) text = Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            else try
            {
                text = new UTF8Encoding(false, true).GetString(b);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            }
            catch (DecoderFallbackException)
            {
                text = Ansi().GetString(b);
            }
            bool csv = string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase);
            return Parse(text, csv, header);
        }

        // Excel 開著的檔案也要讀得到
        static byte[] ReadShared(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (MemoryStream ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern int GetACP();

        // 不是 UTF-8 的檔案（例如 Excel 存的 Big5 CSV）用系統的 ANSI 編碼讀。
        // .NET Framework 的 Encoding.Default 就是它；.NET Core / .NET 5+ 的 Encoding.Default 是 UTF-8，
        // 要先註冊 CodePagesEncodingProvider 才拿得到 950 之類的編碼。用反射註冊，csc.exe（.NET Framework）也能編譯。
        static Encoding ansi;
        static Encoding Ansi()
        {
            if (ansi != null) return ansi;
            Encoding enc = Encoding.Default;
            try
            {
                Type t = Type.GetType("System.Text.CodePagesEncodingProvider, System.Text.Encoding.CodePages", false);
                if (t != null)
                {
                    EncodingProvider p = t.GetProperty("Instance").GetValue(null, null) as EncodingProvider;
                    if (p != null) Encoding.RegisterProvider(p);
                }
                int cp = GetACP();
                if (cp > 0 && cp != 65001) enc = Encoding.GetEncoding(cp);
            }
            catch { }       // 不是 Windows（測試）或拿不到：維持 Encoding.Default
            ansi = enc;
            return ansi;
        }

        public static DataFile Parse(string text, bool csv, bool header)
        {
            List<string[]> all;
            if (csv) all = ParseCsv(text, ',');
            else
            {
                string first = "";
                foreach (string l in text.Split('\n'))
                    if (l.Trim() != "") { first = l; break; }
                all = first.IndexOf('\t') >= 0 ? ParseCsv(text, '\t') : Lines(text);
            }
            DataFile d = new DataFile();
            int start = 0;
            if (header && all.Count > 0)
            {
                d.Names = all[0];
                for (int i = 0; i < d.Names.Length; i++) d.Names[i] = d.Names[i].Trim();
                start = 1;
            }
            for (int i = start; i < all.Count; i++) d.Rows.Add(all[i]);
            return d;
        }

        // 第 row 筆的欄位：名稱 → 內容（另外還有 1、2、3… 代表第幾欄）
        public Dictionary<string, string> Fields(int row)
        {
            Dictionary<string, string> f = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] r = Rows[row];
            int n = Math.Max(r.Length, Names.Length);
            for (int i = 0; i < n; i++)
            {
                string v = i < r.Length ? r[i] : "";
                f[(i + 1).ToString()] = v;
                if (i < Names.Length && Names[i] != "" && !f.ContainsKey(Names[i])) f[Names[i]] = v;
            }
            return f;
        }

        // 欄位名稱的說明，例如「{姓名} {電話}」；沒有名稱就是「{1} {2}」
        public string NamesText()
        {
            int cols = Names.Length;
            foreach (string[] r in Rows) cols = Math.Max(cols, r.Length);
            List<string> p = new List<string>();
            for (int i = 0; i < cols; i++)
                p.Add("{" + (i < Names.Length && Names[i] != "" ? Names[i] : (i + 1).ToString()) + "}");
            return string.Join(" ", p.ToArray());
        }

        static List<string[]> Lines(string text)
        {
            List<string[]> r = new List<string[]>();
            foreach (string raw in text.Split('\n'))
            {
                string l = raw.TrimEnd('\r');
                if (l.Trim() == "") continue;
                r.Add(new string[] { l });
            }
            return r;
        }

        static List<string[]> ParseCsv(string text, char sep)
        {
            List<string[]> rows = new List<string[]>();
            List<string> cur = new List<string>();
            StringBuilder cell = new StringBuilder();
            bool quoted = false, any = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                        else quoted = false;
                    }
                    else cell.Append(c);
                    continue;
                }
                if (c == '"' && cell.Length == 0) { quoted = true; any = true; }
                else if (c == sep) { cur.Add(cell.ToString()); cell.Length = 0; any = true; }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    EndRow(rows, cur, cell, any);
                    cur = new List<string>();
                    any = false;
                }
                else { cell.Append(c); any = true; }
            }
            EndRow(rows, cur, cell, any);
            return rows;
        }

        static void EndRow(List<string[]> rows, List<string> cur, StringBuilder cell, bool any)
        {
            cur.Add(cell.ToString());
            cell.Length = 0;
            bool empty = !any;
            if (!empty)
            {
                empty = true;
                foreach (string s in cur) if (s.Trim() != "") { empty = false; break; }
            }
            if (!empty) rows.Add(cur.ToArray());
        }

        // 相對路徑先找程式資料夾（放在 USB 也找得到）
        public static string Resolve(string file)
        {
            string f = Environment.ExpandEnvironmentVariables(file ?? "");
            try
            {
                if (f != "" && !Path.IsPathRooted(f)) f = Path.Combine(AppPaths.BaseDir, f);
            }
            catch { }
            return f;
        }
    }
}
