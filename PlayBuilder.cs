using System;
using System.Collections.Generic;
using System.Globalization;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 播放前把巨集整理成真正要播的動作清單：
    //   1. 去掉停用的動作
    //   2. 依範圍取出：全部 / 從某一行開始 / 只播選取的動作
    //   3. 把「呼叫巨集」展開成那一格的動作（像副程式），視窗編號重新對應，防止互相呼叫成無限迴圈
    //   4. 每個動作記下原本在清單裡的編號（紀錄用），例如 "12" 或 "3→#2:5"（第 3 行呼叫的第 2 格的第 5 行）
    // 這個檔案只有整理，不碰 Windows，可以做自動測試
    // ------------------------------------------------------------------

    internal enum PlayRange { All, FromRow, Selection }

    internal class PlayPlan
    {
        public List<MacroEvent> Events = new List<MacroEvent>();
        public List<string> Lines = new List<string>();
        public Dictionary<int, WindowRef> Windows = new Dictionary<int, WindowRef>();
        public FlowInfo Flow;
        public int StartPc;            // 從第幾個動作開始（從選取處開始播放用）
        public int Calls;              // 展開了幾次「呼叫巨集」
    }

    internal static class PlayBuilder
    {
        public const int MaxDepth = 10;             // 呼叫巨集最多一層包一層 10 層
        public const int MaxEvents = 2000000;       // 展開後最多 200 萬個動作

        // slots：12 格巨集（索引 0 = 第 1 格）；rows：選取的行（FromRow 用第一個，Selection 用全部）。
        // 有錯傳回說明，沒錯傳回 ""
        public static string Build(MacroSlot[] slots, int slotNo, PlayRange range, IList<int> rows, out PlayPlan plan)
        {
            plan = new PlayPlan();
            MacroSlot top = slots[slotNo - 1];
            string err = CheckSlot(top);
            if (err != "") return err;

            // 這一格要播的行（原本的索引）
            List<int> picked = new List<int>();
            if (range == PlayRange.Selection)
            {
                List<int> sel = new List<int>(rows ?? new int[0]);
                sel.Sort();
                foreach (int i in sel)
                    if (i >= 0 && i < top.Events.Count && !top.Events[i].Disabled) picked.Add(i);
                if (picked.Count == 0) return L.T("選取的動作都停用了，或沒有選取任何動作。", "The selected actions are all disabled, or nothing is selected.");
                List<MacroEvent> part = new List<MacroEvent>();
                foreach (int i in picked) part.Add(top.Events[i]);
                FlowInfo pf;
                if (MacroFlow.Analyze(part, out pf) != "")
                    return L.T("選取的動作不是完整的區塊：「如果」要連同「結束如果」、「迴圈」要連同「結束迴圈」一起選。",
                        "The selection is not a complete block: select an \"If\" together with its \"End if\", and a \"Loop\" together with its \"End loop\".");
            }
            else
            {
                for (int i = 0; i < top.Events.Count; i++)
                    if (!top.Events[i].Disabled) picked.Add(i);
            }

            // 視窗：最上層用原本的編號，被呼叫的巨集重新編號，避免和最上層撞號
            int nextWin = 0;
            foreach (WindowRef w in top.Windows)
            {
                plan.Windows[w.Id] = w.Clone();
                nextWin = Math.Max(nextWin, w.Id + 1);
            }

            List<int> stack = new List<int>();
            stack.Add(slotNo);
            int startRow = range == PlayRange.FromRow && rows != null && rows.Count > 0 ? rows[0] : -1;
            plan.StartPc = -1;
            foreach (int i in picked)
            {
                if (startRow >= 0 && plan.StartPc < 0 && i >= startRow) plan.StartPc = plan.Events.Count;
                MacroEvent e = top.Events[i];
                string line = (i + 1).ToString(CultureInfo.InvariantCulture);
                // 「呼叫巨集」本身留著（延遲照算、紀錄寫「執行第 N 格巨集」），後面接著那一格的動作
                plan.Events.Add(e.Clone());
                plan.Lines.Add(line);
                if (e.Type == EventType.CallMacro)
                {
                    err = Expand(slots, e.Param, line, stack, plan, ref nextWin);
                    if (err != "") return L.Fmt("第 {0} 個動作：{1}", "Action {0}: {1}", line, err);
                }
                if (plan.Events.Count > MaxEvents)
                    return L.Fmt("展開後超過 {0} 個動作，太多了（可能呼叫太多層）。", "More than {0} actions after expanding calls (too many nested calls?).", MaxEvents);
            }
            if (startRow >= 0 && plan.StartPc < 0)
                return L.T("選取處之後沒有可以播放的動作。", "There is nothing to play after the selected action.");
            if (plan.StartPc < 0) plan.StartPc = 0;
            if (plan.Events.Count == 0) return L.T("沒有可以播放的動作（可能全部都停用了）。", "Nothing to play (all actions may be disabled).");

            // 每一格自己的結構都檢查過，展開後應該也是完整的；保險起見再檢查一次
            FlowInfo flow;
            err = MacroFlow.Analyze(plan.Events, out flow);
            if (err != "") return L.T("整理後的流程有錯：", "The flow is invalid after preparing it: ") + err;
            plan.Flow = flow;

            // 只留實際用到的視窗：刪掉、停用的動作留下的視窗，會讓「播放時綁定前景視窗」綁錯或誤擋
            HashSet<int> used = new HashSet<int>();
            foreach (MacroEvent e in plan.Events)
                if (e.HasPosition && e.Win >= 0) used.Add(e.Win);
            foreach (int id in new List<int>(plan.Windows.Keys))
                if (!used.Contains(id)) plan.Windows.Remove(id);
            return "";
        }

        // 一格巨集的結構：先用完整的清單檢查（錯誤訊息的行號和畫面一致），再檢查去掉停用動作後的
        static string CheckSlot(MacroSlot s)
        {
            FlowInfo f;
            string err = MacroFlow.Analyze(s.Events, out f);
            if (err != "") return err;
            // 停用了「如果」卻留著它的「否則」：會悄悄掛到外層的「如果」上
            Stack<bool> offIf = new Stack<bool>();
            foreach (MacroEvent e in s.Events)
            {
                if (e.Type == EventType.If) offIf.Push(e.Disabled);
                else if (e.Type == EventType.Else && offIf.Count > 0 && offIf.Peek() && !e.Disabled)
                    return L.T("「如果」停用了，它的「否則」沒有停用：請一起停用。", "An \"If\" is disabled but its \"Else\" is not: disable them together.");
                else if (e.Type == EventType.EndIf && offIf.Count > 0) offIf.Pop();
            }

            List<MacroEvent> enabled = new List<MacroEvent>();
            foreach (MacroEvent e in s.Events) if (!e.Disabled) enabled.Add(e);
            if (MacroFlow.Analyze(enabled, out f) != "")
                return L.T("停用的動作把「如果 / 迴圈」區塊拆開了：區塊的開頭和結尾要一起停用或一起啟用。",
                    "Disabled actions split an \"If / Loop\" block: disable or enable the start and end of a block together.");
            return "";
        }

        // 第 from 格（直接或間接）會不會呼叫到第 target 格（插入「呼叫巨集」時檢查互相呼叫用）
        public static bool Reaches(MacroSlot[] slots, int from, int target)
        {
            List<int> seen = new List<int>();
            Stack<int> todo = new Stack<int>();
            todo.Push(from);
            while (todo.Count > 0)
            {
                int n = todo.Pop();
                if (n == target) return true;
                if (n < 1 || n > slots.Length || seen.Contains(n)) continue;
                seen.Add(n);
                foreach (MacroEvent e in slots[n - 1].Events)
                    if (e.Type == EventType.CallMacro && !e.Disabled) todo.Push(e.Param);
            }
            return false;
        }

        // 把第 slotNo 格的動作展開放進 plan
        static string Expand(MacroSlot[] slots, int slotNo, string prefix, List<int> stack, PlayPlan plan, ref int nextWin)
        {
            if (slotNo < 1 || slotNo > slots.Length)
                return L.Fmt("沒有第 {0} 格巨集。", "There is no slot {0}.", slotNo);
            MacroSlot s = slots[slotNo - 1];
            if (stack.Contains(slotNo))
            {
                List<string> chain = new List<string>();
                foreach (int n in stack) chain.Add("#" + n);
                chain.Add("#" + slotNo);
                return L.Fmt("巨集互相呼叫，會變成無限迴圈：{0}", "Macros call each other in a cycle: {0}", string.Join(" → ", chain.ToArray()));
            }
            if (stack.Count >= MaxDepth)
                return L.Fmt("呼叫巨集超過 {0} 層。", "More than {0} levels of macro calls.", MaxDepth);
            if (s.IsEmpty)
                return L.Fmt("要呼叫的第 {0} 格巨集是空的。", "Slot {0}, which is called, is empty.", slotNo);
            string err = CheckSlot(s);
            if (err != "") return L.Fmt("被呼叫的 {0} 流程有錯：{1}", "The called macro {0} has a flow error: {1}", s.Label(), err);

            // 這一格的視窗重新編號
            Dictionary<int, int> map = new Dictionary<int, int>();
            foreach (WindowRef w in s.Windows)
            {
                WindowRef c = w.Clone();
                c.Id = nextWin++;
                map[w.Id] = c.Id;
                plan.Windows[c.Id] = c;
            }

            stack.Add(slotNo);
            plan.Calls++;
            for (int i = 0; i < s.Events.Count; i++)
            {
                MacroEvent e = s.Events[i];
                if (e.Disabled) continue;
                string line = prefix + "→#" + slotNo + ":" + (i + 1).ToString(CultureInfo.InvariantCulture);
                MacroEvent c = e.Clone();
                int nw;
                if (c.HasPosition && c.Win >= 0)
                {
                    if (!map.TryGetValue(c.Win, out nw))      // 改成螢幕座標會點到不相干的地方
                    {
                        stack.RemoveAt(stack.Count - 1);
                        return L.Fmt("{0}：找不到這個動作記錄的視窗資料（編號 {1}）。", "{0}: the window data for this action (number {1}) is missing.", line, c.Win);
                    }
                    c.Win = nw;
                }
                plan.Events.Add(c);
                plan.Lines.Add(line);
                if (e.Type == EventType.CallMacro)
                {
                    err = Expand(slots, e.Param, line, stack, plan, ref nextWin);
                    if (err != "") { stack.RemoveAt(stack.Count - 1); return err; }
                }
                if (plan.Events.Count > MaxEvents) break;
            }
            stack.RemoveAt(stack.Count - 1);
            return "";
        }
    }
}
