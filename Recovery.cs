// 自動備份與當機還原
// 沒存檔的巨集每分鐘備份到 %LocalAppData%\MacroRecorder\recovery；
// 正常結束會刪掉，程式當掉或 Windows 關機時留著，下次開啟時詢問要不要還原。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MacroRecorder
{
    internal class RecoveryEntry
    {
        public int Slot;                // 1 ~ 12
        public string OriginalFile = "";  // 原本的巨集檔（沒存過是 ""）
        public string SavedAt = "";       // 備份時間
        public string DataPath = "";
    }

    internal static class Recovery
    {
        // 程式資料夾\recovery（不能寫入時改用 %LocalAppData%\MacroRecorder\recovery）
        public static string DefaultDir()
        {
            return AppPaths.DataDir("recovery", "recovery");
        }

        static string DataPath(string dir, int slot)
        {
            return Path.Combine(dir, "slot" + slot.ToString("00", CultureInfo.InvariantCulture) + ".mcr");
        }

        static string InfoPath(string dir, int slot)
        {
            return Path.Combine(dir, "slot" + slot.ToString("00", CultureInfo.InvariantCulture) + ".info");
        }

        // text 是 slot.ToText() 的結果（呼叫端用它判斷內容有沒有變）
        public static void Write(string dir, MacroSlot slot, string text)
        {
            Directory.CreateDirectory(dir);
            AppPaths.WriteAllTextSafe(DataPath(dir, slot.Number), text);
            AppPaths.WriteAllTextSafe(InfoPath(dir, slot.Number),
                "file\t" + slot.File + "\nsaved\t" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "\n");
        }

        public static void Delete(string dir, int slot)
        {
            // 連同寫到一半的 .tmp / .part 一起刪：不然下次啟動會被當成「只剩 .tmp」救回來，放棄的備份又出現
            foreach (string p in new string[] { DataPath(dir, slot), InfoPath(dir, slot) })
            {
                try { File.Delete(p); } catch { }
                try { File.Delete(p + ".tmp"); } catch { }
                try { File.Delete(p + ".part"); } catch { }
            }
        }

        public static void DeleteAll(string dir)
        {
            for (int i = 1; i <= 12; i++) Delete(dir, i);
        }

        public static List<RecoveryEntry> Find(string dir)
        {
            List<RecoveryEntry> r = new List<RecoveryEntry>();
            for (int i = 1; i <= 12; i++)
            {
                string data = DataPath(dir, i);
                AppPaths.RecoverTmp(InfoPath(dir, i));
                if (!AppPaths.FileExists(data)) continue;
                RecoveryEntry e = new RecoveryEntry();
                e.Slot = i;
                e.DataPath = data;
                try
                {
                    foreach (string line in File.ReadAllLines(InfoPath(dir, i), Encoding.UTF8))
                    {
                        string[] p = line.Split(new char[] { '\t' }, 2);
                        if (p.Length < 2) continue;
                        if (p[0] == "file") e.OriginalFile = p[1];
                        else if (p[0] == "saved") e.SavedAt = p[1];
                    }
                }
                catch { }
                r.Add(e);
            }
            return r;
        }

        // 把備份讀回巨集格；檔名維持原本的，標成「有修改尚未存檔」
        public static bool Restore(MacroSlot slot, RecoveryEntry e, out string error)
        {
            error = "";
            try
            {
                slot.Load(e.DataPath);
                slot.File = e.OriginalFile;
                slot.MissingFile = "";
                slot.Dirty = true;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // 錯誤紀錄（給除錯用）
        public static string WriteErrorLog(string dir, Exception ex)
        {
            string path = Path.Combine(dir, "error.log");
            try
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(path, "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + "  v" + Program.Version + "\r\n" + ex + "\r\n\r\n", Encoding.UTF8);
            }
            catch { }
            return path;
        }
    }

    // 沒有被攔到的錯誤：先備份、記錄，再告訴使用者
    internal static class CrashHandler
    {
        static int handling;      // 0 / 1：同一時間只處理一個（可能兩個執行緒同時出錯）

        public static void Install()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                Handle(e.Exception, true);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Handle(e.ExceptionObject as Exception, false);
            };
        }

        static void Handle(Exception ex, bool canContinue)
        {
            // 處理錯誤時又出錯、或兩個執行緒同時出錯：只處理第一個，不要無限循環
            if (System.Threading.Interlocked.CompareExchange(ref handling, 1, 0) != 0) return;
            try
            {
                // 每一步各自保護：備份失敗也要留下錯誤紀錄、顯示訊息
                string log = "";
                try { log = Recovery.WriteErrorLog(Recovery.DefaultDir(), ex ?? new Exception("unknown error")); }
                catch { }
                try { if (MainForm.Instance != null) MainForm.Instance.EmergencyAutosave(); }
                catch { }
                // 程式要結束了（背景執行緒的錯誤救不回來）：如果正在播放，先放開按著的滑鼠鍵和修飾鍵
                if (!canContinue)
                {
                    try { if (MainForm.Instance != null) MainForm.Instance.StopPlaybackForCrash(); }
                    catch { }
                    Native.ReleaseStuckInput();
                }
                string msg = L.Fmt(
                    "程式發生錯誤：{0}\n\n還沒存檔的巨集已經備份，下次開啟程式時可以還原。\n錯誤紀錄：{1}",
                    "An error occurred: {0}\n\nUnsaved macros have been backed up and can be restored the next time the program starts.\nError log: {1}",
                    ex != null ? ex.Message : "?", log);
                if (canContinue)
                    msg += L.T("\n\n程式會繼續執行，建議先存檔再重新啟動。", "\n\nThe program will keep running; save your work and restart it.");
                MessageBox.Show(msg, L.T("按鍵精靈", "Macro Recorder"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
            finally
            {
                System.Threading.Interlocked.Exchange(ref handling, 0);
            }
        }
    }
}
