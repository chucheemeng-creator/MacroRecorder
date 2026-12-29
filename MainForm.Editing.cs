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
    // 主視窗：編輯、插入、復原 / 重做、移動、複製貼上
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        // ---------------- 編輯 ----------------

        void EditSelected()
        {
            if (recording || playing) return;
            List<int> rows = SelectedRows();
            if (rows.Count == 0)
            {
                SetStatus(L.T("請先在清單中選取要修改的動作。", "Select an action in the list first."));
                return;
            }

            if (rows.Count == 1 && cur.Events[rows[0]].Type == EventType.Counter)
            {
                using (CounterForm dlg = new CounterForm(cur.Events[rows[0]], CounterNames()))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.BuildEvent();
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            if (rows.Count == 1 && cur.Events[rows[0]].Type == EventType.ReadData)
            {
                using (ReadDataForm dlg = new ReadDataForm(cur.Events[rows[0]], CounterNames()))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.BuildEvent();
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            if (rows.Count == 1 && cur.Events[rows[0]].Type == EventType.RunProgram)
            {
                using (RunProgramForm dlg = new RunProgramForm(cur.Events[rows[0]]))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.BuildEvent();
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            if (rows.Count == 1 && cur.Events[rows[0]].IsWindowAction)
            {
                MacroEvent ev = cur.Events[rows[0]];
                WindowRef cw = ev.Win >= 0 ? cur.FindWindowRef(ev.Win) : null;
                using (WindowActionForm dlg = new WindowActionForm(ev.Type, ev, cw))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.BuildEvent(WindowActionId(dlg));
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            if (rows.Count == 1 && cur.Events[rows[0]].Type == EventType.CallMacro)
            {
                using (CallMacroForm dlg = new CallMacroForm(cur.Events[rows[0]], slots, cur.Number))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.BuildEvent();
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            if (rows.Count == 1 && cur.Events[rows[0]].Type == EventType.ClickImage)
            {
                MacroEvent ev = cur.Events[rows[0]];
                WindowRef cw = ev.Win >= 0 ? cur.FindWindowRef(ev.Win) : null;
                using (ImageClickForm dlg = new ImageClickForm(ev, cw))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.BuildEvent(ImageWindowId(dlg.Setup));
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            if (rows.Count == 1 && (cur.Events[rows[0]].Type == EventType.WaitColor
                || cur.Events[rows[0]].Type == EventType.If || cur.Events[rows[0]].Type == EventType.Loop))
            {
                MacroEvent ev = cur.Events[rows[0]];
                WindowRef cw = ev.Win >= 0 ? cur.FindWindowRef(ev.Win) : null;
                ConditionKind k = ev.Type == EventType.WaitColor ? ConditionKind.WaitColor
                    : ev.Type == EventType.If ? ConditionKind.If : ConditionKind.Loop;
                using (ConditionForm dlg = new ConditionForm(k, ev, cw, false, CounterNames()))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.BuildEvent(DialogWindowId(dlg));
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            if (rows.Count == 1)
            {
                MacroEvent ev = cur.Events[rows[0]];
                WindowRef w = ev.IsMouse && ev.Win >= 0 ? cur.FindWindowRef(ev.Win) : null;
                using (EditEventForm dlg = new EditEventForm(ev, w))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.Fmt("修改第 {0} 個動作", "Edit action {0}", rows[0] + 1));
                    cur.Events[rows[0]] = dlg.Result;
                }
                MarkDirty();
                UpdateUi();
                SetStatus(L.Fmt("已修改第 {0} 個動作。", "Action {0} changed.", rows[0] + 1));
                return;
            }

            // 多選：一次調整延遲
            int mode, value;
            if (!Dialogs.PromptDelay(this, rows.Count, cur.Events[rows[0]].Delay, out mode, out value, ref modalDepth))
                return;
            List<int> changed = new List<int>();
            foreach (int i in rows)
                if (DelayEdit.Apply(cur.Events[i].Delay, mode, value) != cur.Events[i].Delay) changed.Add(i);
            if (changed.Count == 0)
            {
                SetStatus(L.T("延遲沒有變動。", "No delays changed."));
                return;
            }
            SaveUndo(L.Fmt("修改 {0} 個動作的延遲", "Change delay of {0} actions", changed.Count));
            foreach (int i in changed) cur.Events[i].Delay = DelayEdit.Apply(cur.Events[i].Delay, mode, value);
            MarkDirty();
            UpdateUi();
            SetStatus(L.Fmt("已修改 {0} 個動作的延遲。", "Delay changed on {0} actions.", changed.Count));
        }

        // 插在選取列之前；沒選取就加在最後
        int InsertPosition()
        {
            List<int> rows = SelectedRows();
            return rows.Count > 0 ? rows[0] : cur.Events.Count;
        }

        void InsertEvent(MacroEvent e)
        {
            List<MacroEvent> one = new List<MacroEvent>();
            one.Add(e);
            InsertEvents(one);
        }

        void InsertEvents(List<MacroEvent> evs)
        {
            if (evs.Count == 0) return;
            int pos = InsertPosition();
            bool atEnd = pos == cur.Events.Count;
            cur.Events.InsertRange(pos, evs);
            MarkDirty();
            UpdateUi();
            list.SelectedIndices.Clear();
            if (atEnd)
            {
                // 加到最後：選取留在「加到最後」那一行，連續插入就會一直往後接；新加的就在它正上方
                int end = cur.Events.Count;
                list.SelectedIndices.Add(end);
                list.FocusedItem = list.Items[end];
                list.EnsureVisible(pos);
                list.EnsureVisible(end);
                return;
            }
            for (int i = 0; i < evs.Count; i++) list.SelectedIndices.Add(pos + i);
            list.FocusedItem = list.Items[pos];
            list.EnsureVisible(pos + evs.Count - 1);
            list.EnsureVisible(pos);
        }

        void InsertMouse()
        {
            if (recording || playing) return;
            int pos = InsertPosition();

            // 用插入位置之前最近的滑鼠動作預先帶入位置
            MacroEvent prev = null;
            for (int i = pos - 1; i >= 0; i--)
            {
                if (cur.Events[i].IsMouse) { prev = cur.Events[i]; break; }
            }
            WindowRef prevWin = prev != null && prev.Win >= 0 ? cur.FindWindowRef(prev.Win) : null;

            using (InsertMouseForm dlg = new InsertMouseForm(prev, prevWin))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                SaveUndo(L.T("插入滑鼠動作", "Insert mouse action"));
                int win = -1;
                if (dlg.UseCursor)
                {
                    win = MacroEvent.AtCursor;
                }
                else if (dlg.UseWindow)
                {
                    if (dlg.WinRoot != IntPtr.Zero && Native.IsWindow(dlg.WinRoot))
                        win = EnsureWindowRef(cur, dlg.WinRoot);
                    else if (dlg.WinId >= 0)
                        win = dlg.WinId;
                }
                List<MacroEvent> evs = dlg.BuildEvents(win);
                InsertEvents(evs);
                SetStatus(L.Fmt("已插入 {0} 個滑鼠動作。", "Inserted {0} mouse actions.", evs.Count));
            }
        }

        int DialogWindowId(ConditionForm dlg)
        {
            if (dlg.NeedsPosition && dlg.CounterMode) return -1;
            if (dlg.NeedsPosition && dlg.ImageMode) return ImageWindowId(dlg.Image);
            if (!dlg.NeedsPosition || !dlg.UseWindow) return -1;
            if (dlg.WinRoot != IntPtr.Zero && Native.IsWindow(dlg.WinRoot))
                return EnsureWindowRef(cur, dlg.WinRoot);
            return dlg.WinId;
        }

        // 找圖設定用的視窗編號（-1 = 螢幕座標）
        int ImageWindowId(ImageSetup s)
        {
            if (!s.UseWindow) return -1;
            if (s.WinRoot != IntPtr.Zero && Native.IsWindow(s.WinRoot))
                return EnsureWindowRef(cur, s.WinRoot);
            return s.WinId;
        }

        // 這個巨集裡已經用到的計數名稱
        List<string> CounterNames()
        {
            List<string> r = new List<string>();
            foreach (MacroEvent e in cur.Events)
                if (e.Type == EventType.Counter && e.Text != "" && !r.Contains(e.Text)) r.Add(e.Text);
            foreach (MacroEvent e in cur.Events)
            {
                if (e.Type != EventType.ReadData) continue;
                string f, c;
                MacroEvent.SplitCommand(e.Text, out f, out c);
                if (c != "" && !r.Contains(c)) r.Add(c);
            }
            return r;
        }

        void InsertCounter()
        {
            if (recording || playing) return;
            using (CounterForm dlg = new CounterForm(null, CounterNames()))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                SaveUndo(L.T("插入計數", "Insert counter"));
                InsertEvent(dlg.BuildEvent());
                SetStatus(L.T("已插入計數。", "Inserted counter."));
            }
        }

        void InsertClickImage()
        {
            if (recording || playing) return;
            using (ImageClickForm dlg = new ImageClickForm(null, null))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                SaveUndo(L.T("插入找圖點擊", "Insert find and click image"));
                InsertEvents(new List<MacroEvent>(new MacroEvent[] { dlg.BuildEvent(ImageWindowId(dlg.Setup)) }));
                SetStatus(L.T("已插入找圖點擊。", "Inserted find and click image."));
            }
        }

        // 等待顏色 / 圖片：插一個動作。如果 / 迴圈：插入整個區塊；有選取時把選取的動作包在裡面
        // image：新增時預設判斷圖片
        void InsertCondition(ConditionKind kind, bool image = false)
        {
            if (recording || playing) return;
            List<int> rows = SelectedRows();
            using (ConditionForm dlg = new ConditionForm(kind, null, null, image, CounterNames()))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                string name = kind == ConditionKind.WaitColor ? (dlg.ImageMode ? L.T("等待圖片", "wait for image") : L.T("等待顏色", "wait for color"))
                    : kind == ConditionKind.If ? L.T("如果", "if") : L.T("迴圈", "loop");
                FlowInfo dummy;
                bool wasValid = MacroFlow.Analyze(cur.Events, out dummy) == "";
                MacroSlot.UndoMark mark = cur.Mark();
                SaveUndo(L.T("插入", "Insert ") + name);
                MacroEvent head = dlg.BuildEvent(DialogWindowId(dlg));

                if (kind == ConditionKind.WaitColor)
                {
                    InsertEvents(new List<MacroEvent>(new MacroEvent[] { head }));
                    SetStatus(dlg.ImageMode ? L.T("已插入等待圖片。", "Inserted wait for image.") : L.T("已插入等待顏色。", "Inserted wait for color."));
                    return;
                }

                List<MacroEvent> tail = new List<MacroEvent>();
                if (kind == ConditionKind.If && dlg.AddElse) tail.Add(FlowMarker(EventType.Else));
                tail.Add(FlowMarker(kind == ConditionKind.If ? EventType.EndIf : EventType.EndLoop));

                if (rows.Count == 0)
                {
                    int pos = InsertPosition();
                    List<MacroEvent> all = new List<MacroEvent>();
                    all.Add(head);
                    all.AddRange(tail);
                    cur.Events.InsertRange(pos, all);
                    MarkDirty();
                    UpdateUi();
                    SelectRow(pos);
                    SetStatus(L.Fmt("已插入{0}區塊。把要做的動作插在「{0}」和「{1}」之間。",
                        "Inserted the {0} block. Put the actions between \"{2}\" and \"{1}\".",
                        name, MacroEvent.NameOf(all[1].Type), MacroEvent.NameOf(head.Type)));
                    return;
                }

                // 包住選取的範圍（從第一個選取到最後一個選取）
                int first = rows[0];
                int last = rows[rows.Count - 1];
                cur.Events.InsertRange(last + 1, tail);
                cur.Events.Insert(first, head);
                string err = MacroFlow.Analyze(cur.Events, out dummy);
                if (wasValid && err != "")
                {
                    // 包的範圍跨過了別的區塊的開頭或結尾：還原
                    // （復原 / 重做也回到原樣，不會因為這次失敗的嘗試而丟掉重做的紀錄）
                    cur.Rollback(mark);
                    UpdateUi();
                    Ask(L.Fmt("無法把選取的動作包進{0}：選取的範圍跨過了其他「如果 / 迴圈」區塊的開頭或結尾。\n\n請重新選取完整的一段再試。",
                        "Cannot wrap the selected actions in {0}: the selection crosses the start or end of another if / loop block.\n\nSelect a complete section and try again.", name),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                MarkDirty();
                UpdateUi();
                SelectRow(first);
                if (!wasValid && err != "")
                {
                    // 原本的結構就有錯（例如還在拼一個區塊，少了結尾）：照樣包進去，但要說清楚現在還不能播放
                    SetStatus(L.Fmt("已把第 {0}～{1} 個動作包進{2}，但這一格原本的「如果 / 迴圈」結構就有錯，還不能播放：{3}",
                        "Wrapped actions {0}–{1} in the {2} block, but this macro already had an if / loop structure error and cannot play yet: {3}",
                        first + 1, last + 1, name, err));
                    return;
                }
                SetStatus(L.Fmt("已把第 {0}～{1} 個動作包進{2}。", "Wrapped actions {0}–{1} in the {2} block.", first + 1, last + 1, name));
            }
        }

        static MacroEvent FlowMarker(EventType t)
        {
            MacroEvent e = new MacroEvent();
            e.Type = t;
            e.Delay = 0;
            return e;
        }

        // 等待視窗 / 切換視窗用的視窗編號
        int WindowActionId(WindowActionForm dlg)
        {
            if (dlg.WinRoot != IntPtr.Zero && Native.IsWindow(dlg.WinRoot))
                return EnsureWindowRef(cur, dlg.WinRoot);
            return dlg.WinId;
        }

        // 執行程式、等待視窗、切換視窗
        void InsertWindowAction(EventType kind)
        {
            if (recording || playing) return;
            if (kind == EventType.RunProgram)
            {
                using (RunProgramForm dlg = new RunProgramForm(null))
                {
                    if (ShowModal(dlg) != DialogResult.OK) return;
                    SaveUndo(L.T("插入執行程式", "Insert run program"));
                    InsertEvent(dlg.BuildEvent());
                    SetStatus(L.T("已插入執行程式。後面通常接「等待視窗」，等程式的視窗出現再操作。", "Inserted run program. Usually follow it with \"Wait for window\"."));
                }
                return;
            }
            using (WindowActionForm dlg = new WindowActionForm(kind, null, null))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                int win = WindowActionId(dlg);
                SaveUndo(kind == EventType.WaitWindow ? L.T("插入等待視窗", "Insert wait for window") : L.T("插入切換視窗", "Insert switch window"));
                InsertEvent(dlg.BuildEvent(win));
                SetStatus(kind == EventType.WaitWindow ? L.T("已插入等待視窗。", "Inserted wait for window.") : L.T("已插入切換視窗。", "Inserted switch window."));
            }
        }

        void InsertReadData()
        {
            if (recording || playing) return;
            using (ReadDataForm dlg = new ReadDataForm(null, CounterNames()))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                SaveUndo(L.T("插入讀取資料", "Insert read data"));
                InsertEvent(dlg.BuildEvent());
                SetStatus(L.T("已插入讀取資料。在「輸入文字」裡用 {欄位名稱} 帶入這一筆的內容。", "Inserted read data. Use {field name} in \"Type text\" to type this row's values."));
            }
        }

        void InsertCallMacro()
        {
            if (recording || playing) return;
            using (CallMacroForm dlg = new CallMacroForm(null, slots, cur.Number))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                SaveUndo(L.T("插入呼叫巨集", "Insert macro call"));
                InsertEvent(dlg.BuildEvent());
                SetStatus(L.Fmt("已插入呼叫巨集：播放到這裡時執行 {0}。", "Inserted a macro call: playback runs {0} here.", slots[dlg.SlotNumber - 1].Label()));
            }
        }

        // ---------------- 停用 / 啟用 ----------------

        // 選取的動作停用（播放時跳過）；全部已停用時改成啟用。
        // 選到「如果 / 否則 / 結束如果 / 迴圈 / 結束迴圈」時，整個區塊一起切換，結構才不會被拆開
        void ToggleDisabled()
        {
            if (recording || playing) return;
            List<int> rows = SelectedRows();
            if (rows.Count == 0)
            {
                SetStatus(L.T("請先在清單中選取要停用或啟用的動作。", "Select the actions to disable or enable first."));
                return;
            }
            List<MacroEvent> ev = cur.Events;
            SortedSet<int> set = new SortedSet<int>(rows);
            FlowInfo f;
            bool blocks = false;
            if (MacroFlow.Analyze(ev, out f) == "")
            {
                foreach (int r in rows)
                {
                    int start = -1;
                    EventType t = ev[r].Type;
                    if (t == EventType.If || t == EventType.Loop) start = r;
                    else if (t == EventType.EndLoop) start = f.StartOf[r];
                    else if (t == EventType.Else || t == EventType.EndIf)
                        for (int i = r - 1; i >= 0 && start < 0; i--)
                            if (ev[i].Type == EventType.If && (f.EndOf[i] == r || f.ElseOf[i] == r)) start = i;
                    if (start < 0 || f.EndOf[start] < 0) continue;
                    for (int i = start; i <= f.EndOf[start]; i++)
                        if (set.Add(i)) blocks = true;
                }
            }

            bool disable = false;
            foreach (int i in set) if (!ev[i].Disabled) { disable = true; break; }

            // 先算切換後的樣子：去掉停用的動作之後，流程還要完整
            List<MacroEvent> enabled = new List<MacroEvent>();
            for (int i = 0; i < ev.Count; i++)
                if (!(set.Contains(i) ? disable : ev[i].Disabled)) enabled.Add(ev[i]);
            FlowInfo ef;
            if (MacroFlow.Analyze(ev, out f) == "" && MacroFlow.Analyze(enabled, out ef) != "")
            {
                Ask(L.T("這樣會把「如果 / 迴圈」區塊拆開（例如只停用了「結束如果」）。\n\n區塊的開頭和結尾要一起停用或一起啟用：選取「如果」或「迴圈」那一行，整個區塊會一起切換。",
                    "This would split an \"If / Loop\" block (for example, only its \"End if\" is disabled).\n\nDisable or enable the start and end of a block together: select the \"If\" or \"Loop\" line and the whole block is switched."),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SaveUndo(disable ? L.T("停用動作", "Disable actions") : L.T("啟用動作", "Enable actions"));
            foreach (int i in set) ev[i].Disabled = disable;
            MarkDirty();
            list.Invalidate();
            SelectRows(new List<int>(set));
            UpdateUi();
            SetStatus(disable
                ? L.Fmt("已停用 {0} 個動作{1}，播放時會跳過（再按 Ctrl+D 啟用）。", "Disabled {0} actions{1}; playback skips them (Ctrl+D again to enable).",
                    set.Count, blocks ? L.T("（包含整個區塊）", " (whole blocks included)") : "")
                : L.Fmt("已啟用 {0} 個動作{1}。", "Enabled {0} actions{1}.",
                set.Count, blocks ? L.T("（包含整個區塊）", " (whole blocks included)") : ""));
        }

        // ---------------- 從選取處播放 / 只播放選取的動作 ----------------

        void PlayFromSelection()
        {
            if (recording || playing) return;
            List<int> rows = SelectedRows();
            if (rows.Count == 0)
            {
                SetStatus(L.T("請先選取要從哪一個動作開始播放。", "Select the action to start playing from first."));
                return;
            }
            StartPlayback(cur, PlayRange.FromRow, new List<int>(new int[] { rows[0] }));
        }

        void PlaySelection()
        {
            if (recording || playing) return;
            List<int> rows = SelectedRows();
            if (rows.Count == 0)
            {
                SetStatus(L.T("請先選取要播放的動作。", "Select the actions to play first."));
                return;
            }
            StartPlayback(cur, PlayRange.Selection, rows);
        }

        void InsertBreak()
        {
            if (recording || playing) return;
            SaveUndo(L.T("插入跳出迴圈", "Insert break loop"));
            InsertEvent(FlowMarker(EventType.Break));
            SetStatus(L.T("已插入跳出迴圈。它要放在迴圈裡面（通常放在「如果」裡）。", "Inserted break loop. It must be inside a loop (usually inside an \"If\")."));
        }

        void InsertKey()
        {
            if (recording || playing) return;
            using (InsertKeyForm dlg = new InsertKeyForm())
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                SaveUndo(L.T("插入鍵盤動作", "Insert keyboard action"));
                List<MacroEvent> evs = dlg.BuildEvents();
                InsertEvents(evs);
                SetStatus(L.Fmt("已插入 {0} 個鍵盤動作。", "Inserted {0} keyboard actions.", evs.Count));
            }
        }

        void InsertWait()
        {
            if (recording || playing) return;
            int ms = 1000;
            if (!Dialogs.PromptNumber(this, L.T("插入等待", "Insert wait"),
                    L.T("等待多少毫秒？（固定時間，不受速度倍率影響）\n會插在選取的動作之前；沒選取就加在最後。", "How many milliseconds to wait? (fixed, not affected by speed)\nIt is inserted before the selected action, or at the end if nothing is selected."),
                    0, 3600000, ref ms, ref modalDepth))
                return;
            SaveUndo(L.T("插入等待", "Insert wait"));
            MacroEvent e = new MacroEvent();
            e.Type = EventType.Wait;
            e.Data = ms;
            InsertEvent(e);
            SetStatus(L.Fmt("已插入等待 {0} ms。", "Inserted a {0} ms wait.", ms));
        }

        void InsertComment()
        {
            if (recording || playing) return;
            string text = "";
            if (!Dialogs.PromptText(this, L.T("插入註解", "Insert comment"),
                    L.T("註解內容（播放到這裡時會顯示在狀態列）：\n會插在選取的動作之前；沒選取就加在最後。", "Comment (shown in the status bar when playback reaches it):\nIt is inserted before the selected action, or at the end if nothing is selected."),
                    ref text, ref modalDepth))
                return;
            SaveUndo(L.T("插入註解", "Insert comment"));
            MacroEvent e = new MacroEvent();
            e.Type = EventType.Comment;
            e.Text = MacroEvent.Clean(text);
            InsertEvent(e);
            SetStatus(L.T("已插入註解。", "Inserted comment."));
        }

        // ---------------- 復原 / 重做 ----------------

        // 在修改目前巨集之前呼叫，記下修改前的樣子
        void SaveUndo(string desc)
        {
            cur.PushUndo(cur.Take(desc));
        }

        void UndoStep()
        {
            if (recording || playing) return;
            if (cur.UndoStack.Count == 0)
            {
                SetStatus(L.T("沒有可以復原的動作。", "Nothing to undo."));
                return;
            }
            MacroSlot.Snapshot s = cur.UndoStack[cur.UndoStack.Count - 1];
            cur.UndoStack.RemoveAt(cur.UndoStack.Count - 1);
            cur.RedoStack.Add(cur.Take(s.Desc));
            cur.Restore(s);
            AfterHistoryChange();
            SetStatus(L.Fmt("已復原：{0}（還可以復原 {1} 步）", "Undone: {0} ({1} more steps can be undone)", s.Desc, cur.UndoStack.Count));
        }

        void RedoStep()
        {
            if (recording || playing) return;
            if (cur.RedoStack.Count == 0)
            {
                SetStatus(L.T("沒有可以重做的動作。", "Nothing to redo."));
                return;
            }
            MacroSlot.Snapshot s = cur.RedoStack[cur.RedoStack.Count - 1];
            cur.RedoStack.RemoveAt(cur.RedoStack.Count - 1);
            cur.UndoStack.Add(cur.Take(s.Desc));
            cur.Restore(s);
            AfterHistoryChange();
            SetStatus(L.T("已重做：", "Redone: ") + s.Desc);
        }

        void AfterHistoryChange()
        {
            MarkDirty();
            list.SelectedIndices.Clear();
            list.VirtualListSize = ListRows;
            UpdateUi();
        }

        // Ctrl+S 存檔、Ctrl+Shift+S 另存
        // Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z：游標不在文字或數字欄位時，就是巨集的復原 / 重做
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // 中斷點、單步（熱鍵設定裡可以改）：在按鍵精靈視窗裡按。
            // 單步放在這裡，F10 之類會被視窗拿去切換選單列的鍵也能用；播放中由全域熱鍵處理
            if (keyData == hkBreak && !recording && !cur.IsEmpty)
            {
                ToggleBreakpoint();
                return true;
            }
            if (keyData == hkStep && !recording && !playing && !cur.IsEmpty)
            {
                StepPlayback();
                return true;
            }

            // 搜尋：Ctrl+F 開啟搜尋列；F3 / Shift+F3 下一個 / 上一個（只在主視窗本身，不攔對話框）
            if (keyData == (Keys.Control | Keys.F) && !recording && !cur.IsEmpty)
            {
                ShowFind();
                return true;
            }
            if ((keyData == Keys.F3 || keyData == (Keys.Shift | Keys.F3)) && !recording && !cur.IsEmpty)
            {
                if (txtFind.Text == "") ShowFind();
                else FindStep(keyData == Keys.F3, false);
                return true;
            }

            if (keyData == (Keys.Control | Keys.S) || keyData == (Keys.Control | Keys.Shift | Keys.S))
            {
                if (recording || playing)
                {
                    SetStatus(L.T("錄製或播放中不能存檔。", "Cannot save while recording or playing."));
                }
                else if (cur.IsEmpty)
                {
                    SetStatus(cur.Hotkey() + L.T(" 沒有動作，不需要存檔。", " has no actions; nothing to save."));
                }
                else
                {
                    CommitPendingEdit();
                    SaveFile(keyData == (Keys.Control | Keys.Shift | Keys.S));
                }
                return true;
            }

            if (keyData == (Keys.Control | Keys.Z) || keyData == (Keys.Control | Keys.Y)
                || keyData == (Keys.Control | Keys.Shift | Keys.Z))
            {
                Control a = ActiveControl;
                while (a is ContainerControl && ((ContainerControl)a).ActiveControl != null)
                    a = ((ContainerControl)a).ActiveControl;
                bool editing = a is TextBoxBase || a is UpDownBase
                    || (a != null && a.Parent is UpDownBase);
                if (!editing)
                {
                    if (keyData == (Keys.Control | Keys.Z)) UndoStep();
                    else RedoStep();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // 數字欄位剛打完、還沒離開時，數值還沒生效；存檔前先讓它生效
        void CommitPendingEdit()
        {
            Control a = ActiveControl;
            while (a is ContainerControl && ((ContainerControl)a).ActiveControl != null)
                a = ((ContainerControl)a).ActiveControl;
            NumericUpDown n = a as NumericUpDown;
            if (n == null && a != null) n = a.Parent as NumericUpDown;
            if (n != null)
            {
                decimal touch = n.Value;   // 讀取 Value 會先確認輸入中的文字
            }
        }

        // ---------------- 上移 / 下移 / 複製 / 剪下 / 貼上 ----------------

        void SelectRows(List<int> rows)
        {
            list.BeginUpdate();
            try
            {
                list.SelectedIndices.Clear();
                foreach (int i in rows)
                    if (i >= 0 && i < cur.Events.Count) list.SelectedIndices.Add(i);
            }
            finally
            {
                list.EndUpdate();
            }
            if (rows.Count > 0)
            {
                list.FocusedItem = list.Items[rows[0]];
                list.EnsureVisible(rows[rows.Count - 1]);
                list.EnsureVisible(rows[0]);
            }
        }

        void SelectAllRows()
        {
            if (recording) return;
            List<int> all = new List<int>();
            for (int i = 0; i < cur.Events.Count; i++) all.Add(i);
            SelectRows(all);
        }

        // dir = -1 上移，+1 下移；選取的動作一起移動一格（可以不連續）
        void MoveSelected(int dir)
        {
            if (recording || playing) return;
            List<int> rows = SelectedRows();
            if (rows.Count == 0) return;
            List<MacroEvent> ev = cur.Events;
            if (dir < 0 && rows[0] == 0) return;
            if (dir > 0 && rows[rows.Count - 1] == ev.Count - 1) return;
            SaveUndo(dir < 0 ? L.T("上移", "Move up") : L.T("下移", "Move down"));

            List<int> moved = new List<int>();
            if (dir < 0)
            {
                foreach (int i in rows)
                {
                    MacroEvent t = ev[i - 1];
                    ev[i - 1] = ev[i];
                    ev[i] = t;
                    moved.Add(i - 1);
                }
            }
            else
            {
                for (int j = rows.Count - 1; j >= 0; j--)
                {
                    int i = rows[j];
                    MacroEvent t = ev[i + 1];
                    ev[i + 1] = ev[i];
                    ev[i] = t;
                    moved.Insert(0, i + 1);
                }
            }
            MarkDirty();
            UpdateUi();
            SelectRows(moved);
        }

        // 複製成 .mcr 的文字格式：可以貼到其他巨集格，也可以貼到記事本修改後再貼回來
        bool CopySelected()
        {
            if (recording || playing) return false;
            List<int> rows = SelectedRows();
            if (rows.Count == 0)
            {
                SetStatus(L.T("請先選取要複製的動作。", "Select the actions to copy first."));
                return false;
            }

            HashSet<int> used = new HashSet<int>();
            foreach (int i in rows)
                if (cur.Events[i].HasPosition && cur.Events[i].Win >= 0) used.Add(cur.Events[i].Win);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(L.T("# MacroRecorder 動作（", "# MacroRecorder actions (") + rows.Count + L.T(" 個）", ")"));
            foreach (WindowRef w in cur.Windows)
                if (used.Contains(w.Id)) sb.AppendLine(w.ToLine());
            foreach (int i in rows) sb.AppendLine(cur.Events[i].ToLine());

            try
            {
                Clipboard.SetDataObject(sb.ToString(), true, 5, 100);
                lastCopied = sb.ToString();
            }
            catch (Exception ex)
            {
                SetStatus(L.T("無法放到剪貼簿：", "Could not copy to the clipboard: ") + ex.Message);
                return false;
            }
            SetStatus(L.Fmt("已複製 {0} 個動作。", "Copied {0} actions.", rows.Count));
            return true;
        }

        void CutSelected()
        {
            if (recording || playing) return;
            int n = SelectedRows().Count;
            if (!CopySelected()) return;
            DeleteSelected();
            SetStatus(L.Fmt("已剪下 {0} 個動作。", "Cut {0} actions.", n));
        }

        string lastCopied = "";     // 本程式自己複製的內容：貼回來不用再確認「執行程式」

        void PasteEvents()
        {
            if (recording || playing) return;
            string text = "";
            try
            {
                if (Clipboard.ContainsText()) text = Clipboard.GetText();
            }
            catch (Exception ex)
            {
                SetStatus(L.T("無法讀取剪貼簿：", "Could not read the clipboard: ") + ex.Message);
                return;
            }

            List<WindowRef> wins = new List<WindowRef>();
            List<MacroEvent> evs = new List<MacroEvent>();
            int lineNo = 0;
            try
            {
                foreach (string raw0 in text.Split('\n'))
                {
                    lineNo++;
                    string raw = raw0.TrimEnd('\r');
                    string line = raw.Trim();
                    if (line == "" || line.StartsWith("#")) continue;
                    if (raw.StartsWith("W\t")) wins.Add(WindowRef.FromLine(raw));
                    else if (raw.StartsWith("S\t")) continue;     // 整個 .mcr 貼進來時的播放設定：略過
                    else evs.Add(MacroEvent.FromLine(raw));
                }
            }
            catch (Exception ex)
            {
                SetStatus(L.Fmt("剪貼簿的內容不是巨集動作（第 {0} 行：{1}）", "The clipboard does not contain macro actions (line {0}: {1})", lineNo, ex.Message));
                return;
            }
            List<string> progs = MacroSlot.ProgramTargetsOf(evs);
            if (progs.Count > 0 && text != lastCopied && !ConfirmProgramTargets(L.T("剪貼簿", "Clipboard"), progs)) return;

            if (evs.Count == 0)
            {
                SetStatus(L.T("剪貼簿裡沒有巨集動作。", "The clipboard has no macro actions."));
                return;
            }

            SaveUndo(L.Fmt("貼上 {0} 個動作", "Paste {0} actions", evs.Count));

            // 把動作用到的視窗併進這一格的視窗表，編號重新對應
            Dictionary<int, int> map = new Dictionary<int, int>();
            foreach (WindowRef w in wins) map[w.Id] = MergeWindowRef(cur, w);
            foreach (MacroEvent e in evs)
            {
                if (!e.HasPosition || e.Win < 0) continue;
                int n;
                e.Win = map.TryGetValue(e.Win, out n) ? n : -1;   // 找不到視窗定義：改用螢幕座標
            }

            InsertEvents(evs);
            SetStatus(L.Fmt("已貼上 {0} 個動作。", "Pasted {0} actions.", evs.Count));
        }

        // 同一個視窗（程式、類別、視窗代碼相同；舊檔沒有代碼時再比標題）沿用原編號，否則新增
        static int MergeWindowRef(MacroSlot slot, WindowRef w)
        {
            int maxId = -1;
            foreach (WindowRef o in slot.Windows)
            {
                if (o.Id > maxId) maxId = o.Id;
                if (string.Equals(o.Process, w.Process, StringComparison.OrdinalIgnoreCase)
                    && o.ClassName == w.ClassName && o.Hwnd == w.Hwnd
                    && (w.Hwnd != 0 || o.Title == w.Title))
                    return o.Id;
            }
            WindowRef n = new WindowRef();
            n.Id = maxId + 1;
            n.Process = w.Process;
            n.ClassName = w.ClassName;
            n.Title = w.Title;
            n.Hwnd = w.Hwnd;
            n.Left = w.Left;
            n.Top = w.Top;
            n.Width = w.Width;
            n.Height = w.Height;
            slot.Windows.Add(n);
            return n.Id;
        }

        void DeleteSelected()
        {
            if (recording || playing) return;
            List<int> idx = SelectedRows();
            if (idx.Count == 0) return;
            SaveUndo(L.Fmt("刪除 {0} 個動作", "Delete {0} actions", idx.Count));
            for (int j = idx.Count - 1; j >= 0; j--)
                cur.Events.RemoveAt(idx[j]);
            list.SelectedIndices.Clear();
            MarkDirty();
            UpdateUi();
            if (cur.Events.Count > 0) SelectRow(Math.Min(idx[0], cur.Events.Count - 1));
            SetStatus(L.Fmt("已刪除 {0} 個動作，剩 {1} 個。", "Deleted {0} actions, {1} left.", idx.Count, cur.Events.Count));
        }

        void ClearSlot()
        {
            if (recording || playing) return;
            if (cur.IsEmpty && cur.File == "" && cur.MissingFile == "") return;
            string msg = L.Fmt("確定要清空 {0} 嗎？", "Clear {0}?", cur.Label());
            if (cur.File != "") msg += L.T("\n\n（只是從這一格移除，不會刪除巨集檔）", "\n\n(This only removes it from the slot; the macro file is not deleted.)");
            if (Ask(msg, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            cur.Clear();
            ClearRecovery(cur);
            LoadSettingsToUi();
            list.SelectedIndices.Clear();
            SaveSlotConfig();
            UpdateUi();
            SetStatus(cur.Hotkey() + L.T(" 已清空。", " cleared."));
        }
    }
}
