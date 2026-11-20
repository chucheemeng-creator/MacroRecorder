using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 呼叫巨集：在這裡執行另一格巨集的全部動作（像副程式），做完再接著往下
    // ------------------------------------------------------------------

    internal class CallMacroForm : InsertDialogBase
    {
        readonly MacroEvent source;
        readonly MacroSlot[] slots;
        readonly int current;               // 目前編輯的是第幾格
        readonly ComboBox cboSlot;
        readonly NumericUpDown numDelay;

        public CallMacroForm(MacroEvent source, MacroSlot[] slots, int current)
            : base(source != null ? L.T("修改呼叫巨集", "Edit macro call") : L.T("插入呼叫巨集", "Insert macro call"))
        {
            this.source = source;
            this.slots = slots;
            this.current = current;
            bool editing = source != null && source.Type == EventType.CallMacro;

            cboSlot = new ComboBox();
            cboSlot.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSlot.Width = 340;
            int pick = -1;
            for (int i = 0; i < slots.Length; i++)
            {
                MacroSlot s = slots[i];
                string text = s.Label() + "  " + (s.IsEmpty
                    ? L.T("（空的）", "(empty)")
                    : L.Fmt("（{0} 個動作）", "({0} actions)", s.Events.Count));
                if (s.Number == current) text += L.T("　← 這一格", "   ← this slot");
                cboSlot.Items.Add(text);
                if (pick < 0 && s.Number != current && !s.IsEmpty) pick = i;
            }
            if (editing && source.Param >= 1 && source.Param <= slots.Length) pick = source.Param - 1;
            cboSlot.SelectedIndex = pick >= 0 ? pick : 0;
            AddRow(L.T("要執行的巨集", "Macro to run"), cboSlot);

            numDelay = MainForm.NewNumber(0, 3600000, editing ? source.Delay : 0, 0, 50);
            AddRow(L.T("延遲（與上一個動作相隔，毫秒）", "Delay after the previous action (ms)"), numDelay);

            AddHint(L.T("播放到這裡時，會把那一格巨集的動作從頭到尾做一次，做完再接著做下一個動作。",
                "When playback reaches this action, it runs all actions of that macro once, then continues with the next action."));
            AddHint(L.T("被呼叫的巨集用這一格的設定（速度、隨機延遲、點擊偏移…），它自己的重複次數不算；要做好幾次就放進「迴圈」。計數是共用的。",
                "The called macro uses this macro's settings (speed, random delay, click offset…) and ignores its own repeat count; put the call in a \"Loop\" to run it several times. Counters are shared."));
            AddHint(L.T("呼叫的是「第幾格」：被呼叫的巨集要開啟到那一格，那一格換成別的巨集，呼叫的也跟著換。巨集不能互相呼叫。",
                "The call refers to a slot number: the called macro must be loaded into that slot, and if you load another macro there, the call runs that one. Macros cannot call each other in a cycle."));
            AddButtons();
            if (editing) okButton.Text = L.T("確定", "OK");
        }

        public int SlotNumber
        {
            get { return cboSlot.SelectedIndex + 1; }
        }

        protected override bool ValidateInput()
        {
            int n = SlotNumber;
            if (n == current)
            {
                Warn(L.T("巨集不能呼叫自己。請選另一格。", "A macro cannot call itself. Choose another slot."));
                return false;
            }
            if (PlayBuilder.Reaches(slots, n, current))
            {
                Warn(L.Fmt("{0} 會（直接或間接）呼叫回這一格，變成無限迴圈。請選另一格。",
                    "{0} calls back into this slot (directly or indirectly), which would never end. Choose another slot.", slots[n - 1].Label()));
                return false;
            }
            if (slots[n - 1].IsEmpty)
                Warn(L.Fmt("{0} 目前是空的。播放前請先把巨集開啟到這一格，否則播放時會停下來。",
                    "{0} is empty right now. Load a macro into it before playing, or playback will stop here.", slots[n - 1].Label()));
            return true;
        }

        public MacroEvent BuildEvent()
        {
            MacroEvent e = source != null ? source.Clone() : new MacroEvent();
            e.Type = EventType.CallMacro;
            e.Delay = (int)numDelay.Value;
            e.Param = SlotNumber;
            e.Win = -1;
            e.Text = "";
            e.X = e.Y = e.RelX = e.RelY = 0;
            e.Data = e.Vk = e.Scan = e.Flags = 0;
            return e;
        }
    }
}
