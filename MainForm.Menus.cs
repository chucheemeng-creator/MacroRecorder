using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 主視窗：選單列（檔案、編輯、插入、播放、工具）
    // 快捷鍵只寫在項目旁邊給人看，真正的處理在 ProcessCmdKey / 清單的 KeyDown，不會重複觸發
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        // 每個選單項目什麼時候可以按（打開選單時重新判斷）
        readonly List<KeyValuePair<ToolStripItem, Func<bool>>> menuRules = new List<KeyValuePair<ToolStripItem, Func<bool>>>();
        ToolStripMenuItem miRecord, miDisable, miPlay, miStop, miPause, miStep, miBreak;
        readonly List<KeyValuePair<ToolStripMenuItem, CheckBox>> optionItems = new List<KeyValuePair<ToolStripMenuItem, CheckBox>>();
        readonly List<ToolStripMenuItem> langItems = new List<ToolStripMenuItem>();

        bool Idle { get { return !recording && !playing && !imeTesting; } }
        bool HasActions { get { return !cur.IsEmpty; } }
        bool HasSelection { get { return SelectedRows().Count > 0; } }

        ToolStripMenuItem Mi(ToolStripItemCollection into, string text, string keys, MethodInvoker click, Func<bool> enabled)
        {
            ToolStripMenuItem m = new ToolStripMenuItem(text, null, delegate { click(); });
            if (keys != "") m.ShortcutKeyDisplayString = keys;
            into.Add(m);
            if (enabled != null) menuRules.Add(new KeyValuePair<ToolStripItem, Func<bool>>(m, enabled));
            return m;
        }

        static void Sep(ToolStripItemCollection into)
        {
            into.Add(new ToolStripSeparator());
        }

        ToolStripMenuItem TopMenu(MenuStrip bar, string text)
        {
            ToolStripMenuItem m = new ToolStripMenuItem(text);
            m.DropDownOpening += delegate { RefreshMenuState(); };
            bar.Items.Add(m);
            return m;
        }

        MenuStrip BuildMenus()
        {
            MenuStrip bar = new MenuStrip();
            bar.Dock = DockStyle.Top;

            // ---- 檔案 ----
            ToolStripItemCollection f = TopMenu(bar, L.T("檔案(&F)", "&File")).DropDownItems;
            Mi(f, L.T("開啟…", "Open…"), "", OpenFiles, () => Idle);
            Mi(f, L.T("存檔", "Save"), "Ctrl+S", delegate { SaveFile(false); }, () => Idle && HasActions);
            Mi(f, L.T("另存…", "Save as…"), "Ctrl+Shift+S", delegate { SaveFile(true); }, () => Idle && HasActions);
            Sep(f);
            Mi(f, L.T("結束", "Exit"), "", ExitApp, null);

            // ---- 編輯 ----
            ToolStripItemCollection e = TopMenu(bar, L.T("編輯(&E)", "&Edit")).DropDownItems;
            Mi(e, L.T("修改…", "Edit…"), "Enter", EditSelected, () => Idle && HasActions);
            Sep(e);
            Mi(e, L.T("復原", "Undo"), "Ctrl+Z", UndoStep, () => Idle && cur.UndoStack.Count > 0);
            Mi(e, L.T("重做", "Redo"), "Ctrl+Y", RedoStep, () => Idle && cur.RedoStack.Count > 0);
            Sep(e);
            Mi(e, L.T("剪下", "Cut"), "Ctrl+X", CutSelected, () => Idle && HasSelection);
            Mi(e, L.T("複製", "Copy"), "Ctrl+C", delegate { CopySelected(); }, () => Idle && HasSelection);
            Mi(e, L.T("貼上", "Paste"), "Ctrl+V", PasteEvents, () => Idle);
            Mi(e, L.T("全選", "Select all"), "Ctrl+A", SelectAllRows, () => HasActions);
            Sep(e);
            Mi(e, L.T("上移", "Move up"), "Alt+↑", delegate { MoveSelected(-1); }, () => Idle && HasSelection);
            Mi(e, L.T("下移", "Move down"), "Alt+↓", delegate { MoveSelected(1); }, () => Idle && HasSelection);
            Sep(e);
            miDisable = Mi(e, L.T("停用 / 啟用", "Disable / enable"), "Ctrl+D", ToggleDisabled, () => Idle && HasSelection);
            Mi(e, L.T("搜尋…", "Find…"), "Ctrl+F", ShowFind, () => !recording && HasActions);
            Mi(e, L.T("搜尋下一個", "Find next"), "F3", delegate { FindStep(true, false); }, () => !recording && HasActions);
            Sep(e);
            Mi(e, L.T("刪除選取", "Delete selected"), "Delete", DeleteSelected, () => Idle && HasSelection);
            Mi(e, L.T("清空此巨集", "Clear this macro"), "", ClearSlot, () => Idle && (HasActions || cur.File != "" || cur.MissingFile != ""));

            // ---- 插入 ----
            AddInsertItems(TopMenu(bar, L.T("插入(&I)", "&Insert")).DropDownItems);

            // ---- 錄製 ----
            ToolStripItemCollection r = TopMenu(bar, L.T("錄製(&R)", "&Record")).DropDownItems;
            miRecord = Mi(r, L.T("錄製", "Record"), HotkeyUtil.Text(hkRecord), ToggleRecording, () => !playing);
            Sep(r);
            ToolStripMenuItem rOpt = Sub(r, L.T("選項", "Options"));
            Opt(rOpt, chkMoves, () => Idle);
            Opt(rOpt, chkRelative, () => Idle);

            // ---- 播放 ----
            ToolStripMenuItem playTop = TopMenu(bar, L.T("播放(&P)", "&Play"));
            ToolStripItemCollection p = playTop.DropDownItems;
            miPlay = Mi(p, L.T("播放", "Play"), HotkeyUtil.Text(hkPlay), delegate { StartPlayback(cur); }, () => Idle && HasActions);
            Mi(p, L.T("從這裡開始播放（一輪）", "Play from here (one round)"), "", PlayFromSelection, () => Idle && HasSelection);
            Mi(p, L.T("只播放選取的動作（一輪）", "Play only the selected actions (one round)"), "", PlaySelection, () => Idle && HasSelection);
            miPause = Mi(p, L.T("暫停", "Pause"), HotkeyUtil.Text(hkPause), TogglePause, () => playing || recording);
            miStep = Mi(p, L.T("單步執行", "Step"), HotkeyUtil.Text(hkStep), StepPlayback, () => playing || (Idle && HasActions));
            miStop = Mi(p, L.T("停止", "Stop"), HotkeyUtil.Text(hkStop), StopAll, () => recording || playing || autoRunTimer != null);
            Sep(p);
            miBreak = Mi(p, L.T("中斷點（設定 / 取消）", "Toggle breakpoint"), HotkeyUtil.Text(hkBreak), ToggleBreakpoint, () => HasSelection);
            Mi(p, L.T("清除所有中斷點", "Clear all breakpoints"), "", ClearBreakpoints, () => HasActions);
            Sep(p);
            ToolStripMenuItem logRoot = new ToolStripMenuItem(L.T("播放紀錄", "Playback log"));
            p.Add(logRoot);
            AddLogItems(logRoot);
            ToolStripMenuItem pOpt = Sub(p, L.T("選項", "Options"));
            Opt(pOpt, chkNotify, null);
            Opt(pOpt, chkLockPause, null);

            // ---- 工具 ----
            ToolStripItemCollection t = TopMenu(bar, L.T("工具(&T)", "&Tools")).DropDownItems;
            Mi(t, L.T("熱鍵設定…", "Hotkeys…"), "", EditHotkeys, () => Idle);
            Mi(t, L.T("定時執行…", "Scheduled runs…"), "", EditSchedules, () => !recording);
            Mi(t, L.T("測試輸入法切換…", "Test IME switching…"), "", TestImeSwitch, () => Idle);
            Sep(t);
            ToolStripMenuItem tOpt = Sub(t, L.T("選項", "Options"));
            Opt(tOpt, chkMinimize, null);
            Opt(tOpt, chkTopMost, null);
            Opt(tOpt, chkTray, null);
            Opt(tOpt, chkStartHidden, null);
            Opt(tOpt, chkQuiet, null);

            // ---- 語言：兩種語言都寫出來，看不懂目前語言的人也找得到 ----
            ToolStripMenuItem lang = TopMenu(bar, "語言 / Language");
            string[] langNames = { "自動 / Auto", "中文", "English" };
            for (int i = 0; i < langNames.Length; i++)
            {
                int choice = i;
                ToolStripMenuItem li = new ToolStripMenuItem(langNames[i], null, delegate { SetLanguage(choice); });
                lang.DropDownItems.Add(li);
                langItems.Add(li);
            }
            lang.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem note = new ToolStripMenuItem("重新啟動程式後生效 / Applies after restarting");
            note.Enabled = false;
            lang.DropDownItems.Add(note);
            return bar;
        }

        static ToolStripMenuItem Sub(ToolStripItemCollection into, string text)
        {
            ToolStripMenuItem m = new ToolStripMenuItem(text);
            into.Add(m);
            return m;
        }

        // 勾選式的選項：設定值存在 holder 勾選框裡（它的事件會存設定、套用置頂）
        void Opt(ToolStripMenuItem parent, CheckBox holder, Func<bool> enabled)
        {
            ToolStripMenuItem m = new ToolStripMenuItem(holder.Text);
            m.CheckOnClick = true;
            m.Checked = holder.Checked;
            m.CheckedChanged += delegate
            {
                if (holder.Checked != m.Checked) holder.Checked = m.Checked;
            };
            parent.DropDownItems.Add(m);
            optionItems.Add(new KeyValuePair<ToolStripMenuItem, CheckBox>(m, holder));
            if (enabled != null) menuRules.Add(new KeyValuePair<ToolStripItem, Func<bool>>(m, enabled));
        }

        void SetLanguage(int choice)
        {
            if (choice == langChoice) return;
            langChoice = choice;
            SaveConfig();
            Ask("語言設定已儲存，重新啟動程式後生效。\nLanguage saved. Restart the program to apply it.",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // 插入選單：選單列「插入」、工具列「插入 ▾」共用
        void AddInsertItems(ToolStripItemCollection i)
        {
            Func<bool> idle = () => Idle;
            Mi(i, L.T("滑鼠動作…", "Mouse action…"), "", InsertMouse, idle);
            Mi(i, L.T("鍵盤動作…", "Keyboard action…"), "", InsertKey, idle);
            Mi(i, L.T("等待…", "Wait…"), "", InsertWait, idle);
            Mi(i, L.T("註解…", "Comment…"), "", InsertComment, idle);
            Sep(i);
            Mi(i, L.T("等待顏色…", "Wait for color…"), "", delegate { InsertCondition(ConditionKind.WaitColor); }, idle);
            Mi(i, L.T("如果…", "If…"), "", delegate { InsertCondition(ConditionKind.If); }, idle);
            Mi(i, L.T("迴圈…", "Loop…"), "", delegate { InsertCondition(ConditionKind.Loop); }, idle);
            Mi(i, L.T("跳出迴圈", "Break loop"), "", InsertBreak, idle);
            Mi(i, L.T("計數…", "Counter…"), "", InsertCounter, idle);
            Mi(i, L.T("讀取資料…", "Read data…"), "", InsertReadData, idle);
            Mi(i, L.T("呼叫巨集…", "Call macro…"), "", InsertCallMacro, idle);
            Sep(i);
            Mi(i, L.T("執行程式…", "Run program…"), "", delegate { InsertWindowAction(EventType.RunProgram); }, idle);
            Mi(i, L.T("等待視窗…", "Wait for window…"), "", delegate { InsertWindowAction(EventType.WaitWindow); }, idle);
            Mi(i, L.T("切換視窗…", "Switch window…"), "", delegate { InsertWindowAction(EventType.ActivateWindow); }, idle);
            Sep(i);
            Mi(i, L.T("等待圖片…", "Wait for image…"), "", delegate { InsertCondition(ConditionKind.WaitColor, true); }, idle);
            Mi(i, L.T("找圖點擊…", "Find and click image…"), "", InsertClickImage, idle);
        }

        // 打開選單前：哪些可以按、文字要不要換
        void RefreshMenuState()
        {
            foreach (KeyValuePair<ToolStripItem, Func<bool>> r in menuRules)
                r.Key.Enabled = r.Value();
            foreach (KeyValuePair<ToolStripMenuItem, CheckBox> o in optionItems)
                if (o.Key.Checked != o.Value.Checked) o.Key.Checked = o.Value.Checked;
            for (int i = 0; i < langItems.Count; i++)
                langItems[i].Checked = i == langChoice;
            if (miRecord != null)
            {
                miRecord.Text = recording ? L.T("停止錄製", "Stop recording") : L.T("錄製", "Record");
                miRecord.ShortcutKeyDisplayString = HotkeyUtil.Text(hkRecord);
                miPlay.ShortcutKeyDisplayString = HotkeyUtil.Text(hkPlay);
                miStop.ShortcutKeyDisplayString = HotkeyUtil.Text(hkStop);
                miPause.ShortcutKeyDisplayString = HotkeyUtil.Text(hkPause);
                miStep.ShortcutKeyDisplayString = HotkeyUtil.Text(hkStep);
                miBreak.ShortcutKeyDisplayString = HotkeyUtil.Text(hkBreak);
                miPause.Text = (recording && recPaused) || (playing && player != null && player.Paused) ? L.T("繼續", "Continue") : L.T("暫停", "Pause");
            }
            if (miDisable != null)
            {
                bool allOff = HasSelection;
                foreach (int i in list.SelectedIndices)
                    if (i >= 0 && i < cur.Events.Count && !cur.Events[i].Disabled) { allOff = false; break; }
                miDisable.Text = allOff ? L.T("啟用", "Enable") : L.T("停用（播放時跳過）", "Disable (skip when playing)");
            }
        }
    }
}
