using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 主視窗：開啟與儲存巨集檔
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        // ---------------- 檔案 ----------------

        void SaveFile(bool saveAs)
        {
            if (recording || playing || cur.IsEmpty) return;
            string path = cur.File;
            if (saveAs || path == "")
            {
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Filter = L.T("巨集檔 (*.mcr)|*.mcr|所有檔案 (*.*)|*.*", "Macro files (*.mcr)|*.mcr|All files (*.*)|*.*");
                    dlg.DefaultExt = "mcr";
                    if (cur.File != "")
                    {
                        dlg.InitialDirectory = Path.GetDirectoryName(cur.File);
                        dlg.FileName = Path.GetFileName(cur.File);
                    }
                    if (ShowModalDialog(dlg) != DialogResult.OK) return;
                    path = dlg.FileName;
                }
            }

            try
            {
                cur.Save(path);
                SaveSlotConfig();
                UpdateUi();
                SetStatus(L.Fmt("{0} 已存檔：{1}", "{0} saved: {1}", cur.Hotkey(), path));
            }
            catch (Exception ex)
            {
                Ask(L.T("存檔失敗：", "Save failed: ") + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // 可以多選：第一個檔放進目前這格，其餘依序放進後面的空格
        void OpenFiles()
        {
            if (recording || playing) return;
            string[] files;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter = L.T("巨集檔 (*.mcr)|*.mcr|所有檔案 (*.*)|*.*", "Macro files (*.mcr)|*.mcr|All files (*.*)|*.*");
                dlg.Multiselect = true;
                if (cur.File != "") dlg.InitialDirectory = Path.GetDirectoryName(cur.File);
                if (ShowModalDialog(dlg) != DialogResult.OK) return;
                files = dlg.FileNames;
            }
            if (files.Length == 0) return;

            if (cur.Dirty && !cur.IsEmpty)
            {
                if (Ask(L.Fmt("{0} 有修改尚未存檔，要用開啟的檔案取代嗎？", "{0} has unsaved changes. Replace it with the opened file?", cur.Label()),
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
                    return;
            }

            // 決定每個檔案放哪一格
            List<MacroSlot> targets = new List<MacroSlot>();
            targets.Add(cur);
            for (int i = 1; i < SlotCount && targets.Count < files.Length; i++)
            {
                MacroSlot s = slots[(cur.Number - 1 + i) % SlotCount];
                if (s.IsEmpty && s.File == "" && s.MissingFile == "") targets.Add(s);     // 找不到檔案的格（例如網路磁碟還沒連上）不算空格
            }

            List<string> loaded = new List<string>();
            List<string> problems = new List<string>();
            int ti = 0;      // 下一個要用的巨集格：被拒絕或讀不進來的檔案不佔格子
            for (int i = 0; i < files.Length; i++)
            {
                if (ti >= targets.Count)
                {
                    problems.Add(Path.GetFileName(files[i]) + L.T("：沒有空的巨集格了", ": no empty slot left"));
                    continue;
                }
                // 巨集裡有「執行程式」動作：先讓使用者看過要執行什麼，再決定要不要載入（別人給的巨集檔可以執行任何程式）
                try
                {
                    MacroSlot probe = new MacroSlot();
                    probe.Load(files[i]);
                    List<string> progs = probe.ProgramTargets();
                    if (progs.Count > 0 && !ConfirmProgramTargets(files[i], progs))
                    {
                        problems.Add(Path.GetFileName(files[i]) + L.T("：因為含有「執行程式」動作，你選擇不載入", ": not loaded because it contains Run program actions"));
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(Path.GetFileName(files[i]) + L.T("：", ": ") + ex.Message);
                    continue;
                }
                try
                {
                    targets[ti].Load(files[i]);
                    loaded.Add(targets[ti].Hotkey() + " ← " + Path.GetFileName(files[i]));
                    ti++;
                }
                catch (Exception ex)
                {
                    problems.Add(Path.GetFileName(files[i]) + L.T("：", ": ") + ex.Message);
                }
            }

            SaveSlotConfig();
            LoadSettingsToUi();
            list.SelectedIndices.Clear();
            list.VirtualListSize = ListRows;
            UpdateUi();

            if (problems.Count > 0)
            {
                string msg = "";
                if (loaded.Count > 0) msg += L.T("已載入：\n", "Loaded:\n") + string.Join("\n", loaded.ToArray()) + "\n\n";
                msg += L.T("沒有載入：\n", "Not loaded:\n") + string.Join("\n", problems.ToArray());
                Ask(msg, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            SetStatus(loaded.Count > 0 ? L.T("已載入：", "Loaded: ") + string.Join(L.T("、", ", "), loaded.ToArray()) : L.T("沒有載入任何檔案。", "No files were loaded."));
        }

        // 載入含有「執行程式」動作的巨集前，列出它會執行什麼；傳回 true = 要載入
        bool ConfirmProgramTargets(string file, List<string> progs)
        {
            const int Show = 8;
            List<string> shown = new List<string>();
            for (int k = 0; k < progs.Count && k < Show; k++) shown.Add("  • " + progs[k]);
            if (progs.Count > Show) shown.Add(L.Fmt("  …還有 {0} 個", "  …and {0} more", progs.Count - Show));
            string msg = L.Fmt("「{0}」有 {1} 個「執行程式」動作，播放時會執行下面的程式、開啟檔案或網址：\n\n{2}\n\n別人給的巨集檔可以執行任何程式，請只載入你信任的檔案。\n要載入嗎？",
                "\"{0}\" has {1} \"Run program\" actions. Playing it will run these programs or open these files or URLs:\n\n{2}\n\nA macro file from someone else can run any program. Only load files you trust.\nLoad it?",
                Path.GetFileName(file), progs.Count, string.Join("\n", shown.ToArray()));
            return Ask(msg, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }
    }
}
