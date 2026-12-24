using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 程式資料放在哪裡：可攜式（例如放在 USB 隨身碟）
    //   紀錄檔      程式資料夾\log\
    //   自動備份    程式資料夾\recovery\
    //   設定檔      程式資料夾\MacroRecorder.slots
    // 程式資料夾不能寫入時（例如防寫的隨身碟、Program Files），改存到 %LocalAppData%\MacroRecorder
    //
    // 設定檔裡的巨集路徑：在程式資料夾裡面的，記成相對路徑（例如 Macros\f.mcr），
    // 換一台電腦、隨身碟的磁碟代號變了也找得到
    // ------------------------------------------------------------------

    internal static class AppPaths
    {
        // 程式所在的資料夾（結尾沒有 \）
        public static string BaseDir
        {
            get
            {
                string d = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
                return TrimBase(d);
            }
        }

        // 去掉結尾的 \；磁碟根目錄要留著（"F:" 是「F 槽目前的資料夾」，不是 F:\）
        public static string TrimBase(string d)
        {
            string t = d.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return t.Length == 2 && t[1] == ':' ? t + Path.DirectorySeparatorChar : t;
        }

        // 接在路徑前面比對用：保證以分隔字元結尾
        public static string BasePrefix
        {
            get
            {
                string b = BaseDir;
                return b[b.Length - 1] == Path.DirectorySeparatorChar ? b : b + Path.DirectorySeparatorChar;
            }
        }

        public static string FallbackRoot()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MacroRecorder");
        }

        // 程式資料夾\sub；不能寫入就用 %LocalAppData%\MacroRecorder\fallbackSub
        public static string DataDir(string sub, string fallbackSub)
        {
            string dir = Path.Combine(BaseDir, sub);
            if (CanWrite(dir)) return dir;
            return Path.Combine(FallbackRoot(), fallbackSub);
        }

        static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string t = Path.Combine(dir, ".write_test_" + Process.GetCurrentProcess().Id);
                File.WriteAllText(t, "");
                File.Delete(t);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // 安全地寫檔：寫到一半斷電或拔掉 USB 時，原本的檔案還是完整的（不會變成只有一半）
        //   1. 先寫「檔名.part」並確實寫進磁碟
        //   2. 寫完才改名成「檔名.tmp」：有 .tmp 就表示內容是完整的（.part 是沒寫完的，不能用）
        //   3. 用 .tmp 換掉原本的檔案
        // 用 Replace 一次換掉；只有確定是檔案系統不支援 Replace 時，才改成「刪掉原檔再改名」，
        // 這中間斷電會只剩 .tmp，下次讀取時由 RecoverTmp 改名救回。
        // 其他錯誤（被鎖住、沒有權限、隨身碟斷線…）不走這條：原檔不動、新內容留在 .tmp，這次存檔失敗
        public static void WriteAllTextSafe(string path, string text)
        {
            string part = path + ".part";
            string tmp = path + ".tmp";
            // 上次換檔失敗、原檔已經刪掉時，.tmp 是唯一完整的一份：先改名救回，
            // 後面要刪的 .tmp 就只會是「原檔還在、沒換成功」的多餘檔。
            // 救不回來（例如 .tmp 被別的程式鎖住）就讓這次存檔失敗，不能往下把唯一的一份刪掉
            if (!File.Exists(path) && File.Exists(tmp))
            {
                try
                {
                    if (TestBeforeRecover != null) TestBeforeRecover();
                    File.Move(tmp, path);
                }
                catch (Exception ex)
                {
                    throw new IOException(L.Fmt(
                        "上次沒存完的暫存檔 {0} 救不回來（{1}），這次先不存檔，免得把它蓋掉。請關掉正在使用它的程式後再存一次。",
                        "The temporary file {0} left by an unfinished save could not be restored ({1}). Not saving now so it is not overwritten. Close any program using it and save again.",
                        Path.GetFileName(tmp), ex.Message), ex);
                }
            }
            byte[] data = Encoding.UTF8.GetPreamble();
            byte[] body = Encoding.UTF8.GetBytes(text);
            using (FileStream fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(data, 0, data.Length);
                fs.Write(body, 0, body.Length);
                fs.Flush(true);
            }
            if (File.Exists(tmp))
            {
                // 原檔還在時，.tmp 是上次沒換成功的多餘檔：以這次的內容為準。
                // 原檔不在就不能刪（它是唯一完整的一份），上面應該已經救回了；保險起見再擋一次
                if (!File.Exists(path))
                    throw new IOException(L.Fmt("原檔不見了，只剩暫存檔 {0}：這次先不存檔，免得把它刪掉。",
                        "The original file is missing and only {0} is left. Not saving now so it is not deleted.", Path.GetFileName(tmp)));
                File.Delete(tmp);
            }
            if (TestAfterPart != null) TestAfterPart();
            File.Move(part, tmp);
            if (!File.Exists(path))
            {
                File.Move(tmp, path);
                return;
            }
            try
            {
                if (TestReplace != null) TestReplace();
                File.Replace(tmp, path, null, true);
            }
            catch (Exception ex)
            {
                if (!ReplaceUnsupported(ex))
                    throw new IOException(L.Fmt(
                        "換掉原檔失敗（錯誤碼 {0}）：{1}\n原檔沒有動，這次的內容留在 {2}。",
                        "Could not replace the file (error {0}): {1}\nThe original was not changed; this content was left in {2}.",
                        ErrorCode(ex), ex.Message, Path.GetFileName(tmp)), ex);
                // 檔案系統不支援 Replace：改成刪掉再搬，失敗的話 .tmp 還在（下次存檔或啟動時救回）
                File.Delete(path);
                File.Move(tmp, path);
            }
        }

        // Replace 失敗是不是因為檔案系統不支援（而不是一般的讀寫錯誤）
        static bool ReplaceUnsupported(Exception ex)
        {
            if (ex is PlatformNotSupportedException || ex is NotSupportedException) return true;
            int code = ErrorCode(ex);
            return code == 1        // ERROR_INVALID_FUNCTION：檔案系統不提供這個功能
                || code == 50;      // ERROR_NOT_SUPPORTED
        }

        // Windows 的錯誤碼（不是 Windows 錯誤傳回 0）
        static int ErrorCode(Exception ex)
        {
            int hr = Marshal.GetHRForException(ex);
            if ((hr & unchecked((int)0xFFFF0000)) != unchecked((int)0x80070000)) return 0;
            return hr & 0xFFFF;
        }

        // 測試用：.part 寫完、舊的 .tmp 刪掉之後，改名之前呼叫（丟出例外模擬這時斷電）
        internal static Action TestAfterPart = null;
        // 測試用：存檔前救回 .tmp、改名之前呼叫（丟出例外模擬 .tmp 被鎖住）
        internal static Action TestBeforeRecover = null;
        // 測試用：呼叫 Replace 之前（丟出例外模擬 Replace 失敗）
        internal static Action TestReplace = null;

        // 這次啟動救回來的檔案（啟動完成後寫進紀錄、顯示在狀態列）
        public static readonly List<string> Recovered = new List<string>();

        // 原本的檔案不見了、只剩寫完的「檔名.tmp」（上次存檔在刪掉原檔和改名之間斷電）→ 改名救回來。
        // 原本的檔案還在時不動（.tmp 是沒換成功的新內容，原檔是上一次完整存好的）
        public static bool RecoverTmp(string path)
        {
            return RecoverTmp(path, true);
        }

        // record = false：存檔時順手救回的（不用再跳啟動提示）
        static bool RecoverTmp(string path, bool record)
        {
            try
            {
                if (path == "" || File.Exists(path)) return false;
                string tmp = path + ".tmp";
                if (!File.Exists(tmp)) return false;
                File.Move(tmp, path);
                if (record) lock (Recovered) Recovered.Add(path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // 讀檔前用：先救回只剩 .tmp 的檔案，再看檔案在不在
        public static bool FileExists(string path)
        {
            RecoverTmp(path);
            return File.Exists(path);
        }

        // 啟動時掃一個資料夾（不含子資料夾）：只剩 .tmp 的救回來，沒寫完的 .part 刪掉。
        // 只處理這支程式會寫的檔案類型，別的程式的 .tmp 不碰
        static readonly string[] OwnTypes = { ".mcr", ".counters", ".slots", ".info" };

        public static void RecoverFolder(string dir)
        {
            try
            {
                if (dir == "" || !Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir, "*.tmp"))
                {
                    string orig = f.Substring(0, f.Length - 4);
                    if (IsOwnType(orig)) RecoverTmp(orig);
                }
                foreach (string f in Directory.GetFiles(dir, "*.part"))
                {
                    string orig = f.Substring(0, f.Length - 5);
                    if (IsOwnType(orig))
                    {
                        try { File.Delete(f); }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static bool IsOwnType(string path)
        {
            string ext = Path.GetExtension(path);
            foreach (string t in OwnTypes)
                if (string.Equals(ext, t, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // 存進設定檔：在程式資料夾裡面的改成相對路徑
        public static string ToStored(string path)
        {
            if (path == "") return "";
            try
            {
                string full = Path.GetFullPath(path);
                string prefix = BasePrefix;
                if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(prefix.Length);
                return full;
            }
            catch
            {
                return path;
            }
        }

        // 從設定檔讀出：相對路徑接在程式資料夾後面；
        // 舊的完整路徑找不到時，試試看換成程式所在的磁碟代號（隨身碟從 E: 變成 F:）
        public static string FromStored(string stored)
        {
            if (stored == "") return "";
            try
            {
                if (!Path.IsPathRooted(stored)) return Path.Combine(BaseDir, stored);
                if (FileExists(stored)) return stored;
                string baseDir = BaseDir;
                if (stored.Length > 2 && stored[1] == ':' && baseDir.Length >= 2 && baseDir[1] == ':'
                    && char.ToUpperInvariant(stored[0]) != char.ToUpperInvariant(baseDir[0]))
                {
                    string other = baseDir.Substring(0, 2) + stored.Substring(2);
                    if (FileExists(other)) return other;
                }
            }
            catch { }
            return stored;
        }
    }
}
