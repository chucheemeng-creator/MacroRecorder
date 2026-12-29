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
            CommitPendingEdit();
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
                ClearRecovery(cur);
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
            LoadFiles(files);
        }

        // ---------------- 拖放載入 ----------------

        static string[] DroppedMacros(IDataObject data)
        {
            List<string> r = new List<string>();
            string[] all = data.GetDataPresent(DataFormats.FileDrop) ? data.GetData(DataFormats.FileDrop) as string[] : null;
            if (all != null)
                foreach (string f in all)
                    if (string.Equals(Path.GetExtension(f), ".mcr", StringComparison.OrdinalIgnoreCase)) r.Add(f);
            r.Sort(StringComparer.CurrentCultureIgnoreCase);      // 多檔時照檔名依序放，不看拖曳時點的是哪一個
            return r.ToArray();
        }

        void EnableFileDrop(ListView target)
        {
            target.AllowDrop = true;
            target.DragEnter += Macro_DragEnter;
            target.DragOver += Macro_DragOver;
            target.DragDrop += Macro_DragDrop;
        }

        bool CanDropMacros()
        {
            return !recording && !playing && modalDepth == 0;
        }

        bool dragHasMacros;      // 拖進來時看一次就好，滑鼠每動一下不用重讀檔案清單

        void Macro_DragEnter(object sender, DragEventArgs e)
        {
            dragHasMacros = DroppedMacros(e.Data).Length > 0;
            Macro_DragOver(sender, e);
        }

        void Macro_DragOver(object sender, DragEventArgs e)
        {
            e.Effect = CanDropMacros() && dragHasMacros ? DragDropEffects.Copy : DragDropEffects.None;
        }

        // 拖到左側某一格 = 載入那一格；拖到其他地方 = 載入目前這格
        void Macro_DragDrop(object sender, DragEventArgs e)
        {
            string[] files = DroppedMacros(e.Data);
            if (files.Length == 0 || !CanDropMacros()) return;
            int slot = -1;
            if (sender == slotList)
            {
                Point p = slotList.PointToClient(new Point(e.X, e.Y));
                ListViewItem item = slotList.GetItemAt(p.X, p.Y);
                if (item != null) slot = item.Index;
            }
            // 拖放還沒結束時跳對話框會讓檔案總管卡住：等放完再載入
            BeginInvoke(new MethodInvoker(delegate
            {
                if (!CanDropMacros()) return;
                Activate();
                CommitPendingEdit();     // 剛打的次數、速度先存進原本那一格，再切換
                if (slot >= 0) slotList.Items[slot].Selected = true;     // 會切換目前的巨集格
                LoadFiles(files);
            }));
        }

        // 把巨集檔載入：第一個放進目前這格，其餘依序放進後面的空格
        void LoadFiles(string[] files)
        {
            if (recording || playing || files.Length == 0) return;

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
                MacroSlot probe = new MacroSlot();
                try
                {
                    probe.Load(files[i]);
                    List<string> progs = probe.ProgramTargets();
                    if (progs.Count > 0 && !ConfirmProgramTargets(Path.GetFileName(files[i]), progs))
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
                    targets[ti].Adopt(probe);
                    ClearRecovery(targets[ti]);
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

        // 載入、貼上含有「執行程式」動作的內容前，列出它會執行什麼；傳回 true = 要載入
        bool ConfirmProgramTargets(string source, List<string> progs)
        {
            List<string> shown = new List<string>();
            foreach (string p in progs) shown.Add("  • " + p);
            string head = L.Fmt("「{0}」的「執行程式」動作會執行下面的程式、開啟檔案或網址（共 {1} 個）：",
                "The \"Run program\" actions in \"{0}\" run these programs or open these files or URLs ({1} in total):", source, progs.Count);
            string tail = L.T("別人給的巨集可以執行任何程式，請只載入你信任的內容。\n要載入嗎？",
                "A macro from someone else can run any program. Only load content you trust.\nLoad it?");
            if (progs.Count <= 10)
                return Ask(head + "\n\n" + string.Join("\n", shown.ToArray()) + "\n\n" + tail,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

            // 太多時用可以捲動的視窗，全部看得到（不能只列前幾個）
            using (Font font = L.UiFont())
            using (Form f = new Form())
            {
                f.Text = L.T("按鍵精靈", "Macro Recorder");
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.AutoScaleDimensions = new SizeF(96F, 96F);
                f.Font = font;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.MinimizeBox = false;
                f.ClientSize = new Size(640, 420);

                TextBox box = new TextBox();
                box.Multiline = true;
                box.ReadOnly = true;
                box.WordWrap = false;
                box.ScrollBars = ScrollBars.Both;
                box.Dock = DockStyle.Fill;
                box.Text = string.Join("\r\n", shown.ToArray());

                Label top = new Label();
                top.Text = head;
                top.Dock = DockStyle.Top;
                top.AutoSize = true;      // 高度跟著文字（換行、螢幕縮放）
                top.MaximumSize = new Size(640, 0);
                top.Padding = new Padding(6);
                Label bottom = new Label();
                bottom.Text = tail;
                bottom.Dock = DockStyle.Bottom;
                bottom.AutoSize = true;      // 高度跟著文字（換行、螢幕縮放）
                bottom.MaximumSize = new Size(640, 0);
                bottom.Padding = new Padding(6);

                Button yes = new Button();
                yes.Text = L.T("載入", "Load");
                yes.DialogResult = DialogResult.Yes;
                yes.AutoSize = true;
                Button no = new Button();
                no.Text = L.T("不要載入", "Do not load");
                no.DialogResult = DialogResult.No;
                no.AutoSize = true;
                FlowLayoutPanel buttons = new FlowLayoutPanel();
                buttons.Dock = DockStyle.Bottom;
                buttons.FlowDirection = FlowDirection.RightToLeft;
                buttons.AutoSize = true;
                buttons.Controls.Add(no);
                buttons.Controls.Add(yes);

                f.Controls.Add(box);
                f.Controls.Add(top);
                f.Controls.Add(bottom);
                f.Controls.Add(buttons);
                f.CancelButton = no;
                f.ActiveControl = no;
                return ShowModalDialog(f) == DialogResult.Yes;
            }
        }
    }
}
