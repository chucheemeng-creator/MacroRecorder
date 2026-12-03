// 熱鍵：錄製 / 播放 / 停止 / 暫停 四組可以自訂
// 熱鍵用 Keys 表示，例如 Keys.Control | Keys.Shift | Keys.F9

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MacroRecorder
{
    internal static class HotkeyUtil
    {
        public const Keys DefaultRecord = Keys.Control | Keys.Shift | Keys.F9;
        public const Keys DefaultPlay = Keys.Control | Keys.Shift | Keys.F10;
        public const Keys DefaultStop = Keys.F11;     // 只在錄製、播放中才攔截，平常不影響其他程式
        public const Keys DefaultPause = Keys.Pause;  // 暫停 / 繼續：只在錄製或播放中才攔截
        public const Keys DefaultStep = Keys.F8;      // 單步：只在播放中攔截；按鍵精靈視窗裡也可以用來開始單步
                                                      //（不用 F10：Windows 視窗按 F10 會跳到選單列）
        public const Keys DefaultBreakpoint = Keys.F9; // 中斷點：只在按鍵精靈視窗裡有效

        // 顯示用，例如 "Ctrl+Shift+F9"
        public static string Text(Keys hk)
        {
            string s = "";
            if ((hk & Keys.Control) != 0) s += "Ctrl+";
            if ((hk & Keys.Shift) != 0) s += "Shift+";
            if ((hk & Keys.Alt) != 0) s += "Alt+";
            Keys k = hk & Keys.KeyCode;
            string name;
            if (k >= Keys.D0 && k <= Keys.D9) name = ((int)(k - Keys.D0)).ToString();
            else if (k == Keys.Scroll) name = "ScrollLock";
            else if (k == Keys.Pause) name = "Pause";
            else name = k.ToString();
            return s + name;
        }

        // 按下的鍵（vk）與當時的 Ctrl / Shift / Alt 狀態，是否剛好是這組熱鍵
        public static bool Matches(Keys hk, int vk, bool ctrl, bool shift, bool alt)
        {
            return (int)(hk & Keys.KeyCode) == vk
                && ((hk & Keys.Control) != 0) == ctrl
                && ((hk & Keys.Shift) != 0) == shift
                && ((hk & Keys.Alt) != 0) == alt;
        }

        // vk 是不是熱鍵 hk 裡用到的修飾鍵（Ctrl / Shift / Alt，不分左右）
        public static bool IsHotkeyModifier(Keys hk, int vk)
        {
            if (vk == 0x11 || vk == 0xA2 || vk == 0xA3) return (hk & Keys.Control) != 0;
            if (vk == 0x10 || vk == 0xA0 || vk == 0xA1) return (hk & Keys.Shift) != 0;
            if (vk == 0x12 || vk == 0xA4 || vk == 0xA5) return (hk & Keys.Alt) != 0;
            return false;
        }

        public static bool IsModifierVk(int vk)
        {
            return (vk >= 0x10 && vk <= 0x12)        // Shift / Ctrl / Alt
                || (vk >= 0xA0 && vk <= 0xA5)        // 左右 Shift / Ctrl / Alt
                || vk == 0x5B || vk == 0x5C;         // 左右 Win
        }

        // Windows 的系統快捷鍵：設成熱鍵會被按鍵精靈攔截，原本的功能就沒了（例如 Alt+F4 關不了視窗）。
        // Win 鍵的組合（Win+L 等）本來就不能設成熱鍵
        public static string SystemShortcut(Keys combo)
        {
            Keys k = combo & Keys.KeyCode;
            bool ctrl = (combo & Keys.Control) != 0, alt = (combo & Keys.Alt) != 0, shift = (combo & Keys.Shift) != 0;
            if (alt && !ctrl && !shift && k == Keys.F4) return L.T("關閉視窗", "close window");
            if (alt && !ctrl && (k == Keys.Tab)) return L.T("切換視窗", "switch windows");
            if (alt && !ctrl && !shift && k == Keys.Escape) return L.T("切換視窗", "switch windows");
            if (alt && !ctrl && !shift && k == Keys.Space) return L.T("視窗選單", "window menu");
            if (ctrl && !alt && shift && k == Keys.Escape) return L.T("工作管理員", "Task Manager");
            if (ctrl && !alt && !shift && k == Keys.Escape) return L.T("開始功能表", "Start menu");
            if (ctrl && alt && k == Keys.Delete) return L.T("安全性選項", "security options");
            if (ctrl && alt && !shift && k == Keys.Tab) return L.T("切換視窗", "switch windows");
            return "";
        }

        static bool IsFunctionLike(Keys k)
        {
            return (k >= Keys.F1 && k <= Keys.F24) || k == Keys.Pause || k == Keys.Scroll;
        }

        // 檢查三組熱鍵；沒問題傳回 ""
        public static string Validate(Keys rec, Keys play, Keys stop)
        {
            return Check(new Keys[] { rec, play, stop });
        }

        // 檢查四組熱鍵（含暫停）
        public static string Validate(Keys rec, Keys play, Keys stop, Keys pause)
        {
            return Check(new Keys[] { rec, play, stop, pause });
        }

        // 檢查五組熱鍵（含暫停、單步）
        public static string Validate(Keys rec, Keys play, Keys stop, Keys pause, Keys step)
        {
            return Check(new Keys[] { rec, play, stop, pause, step });
        }

        // 檢查六組熱鍵（含暫停、單步、中斷點）
        public static string Validate(Keys rec, Keys play, Keys stop, Keys pause, Keys step, Keys breakpoint)
        {
            return Check(new Keys[] { rec, play, stop, pause, step, breakpoint });
        }

        static string Check(Keys[] all)
        {
            string[] names = { L.T("錄製", "Record"), L.T("播放", "Play"), L.T("停止", "Stop"), L.T("暫停 / 繼續", "Pause / continue"), L.T("單步", "Step"), L.T("中斷點", "Breakpoint") };
            for (int i = 0; i < all.Length; i++)
            {
                Keys k = all[i] & Keys.KeyCode;
                bool ctrl = (all[i] & Keys.Control) != 0;
                bool alt = (all[i] & Keys.Alt) != 0;
                if (k == Keys.None || IsModifierVk((int)k))
                    return L.Fmt("「{0}」還沒有設定按鍵。", "\"{0}\" has no key yet.", names[i]);
                if (ctrl && alt && k >= Keys.F1 && k <= Keys.F12)
                    return L.Fmt("「{0}」的 {1} 和巨集格的 Ctrl+Alt+F1～F12 衝突。",
                        "\"{0}\": {1} conflicts with the slot hotkeys Ctrl+Alt+F1–F12.", names[i], Text(all[i]));
                if (!ctrl && !alt && !IsFunctionLike(k))
                    return L.Fmt("「{0}」的 {1} 會影響打字。沒有 Ctrl 或 Alt 時，只能用 F1～F24、Pause、ScrollLock。",
                        "\"{0}\": {1} would interfere with typing. Without Ctrl or Alt, only F1–F24, Pause and ScrollLock are allowed.",
                        names[i], Text(all[i]));
                string sys = SystemShortcut(all[i]);
                if (sys != "")
                    return L.Fmt("「{0}」的 {1} 是 Windows 的系統快捷鍵（{2}），請換一組。",
                        "\"{0}\": {1} is a Windows shortcut ({2}). Choose another combination.", names[i], Text(all[i]), sys);
                for (int j = 0; j < i; j++)
                {
                    if (all[j] == all[i])
                        return L.Fmt("「{0}」和「{1}」都設成 {2}。", "\"{0}\" and \"{1}\" are both set to {2}.",
                            names[j], names[i], Text(all[i]));
                }
            }
            return "";
        }

        // 用含 Ctrl / Shift 的熱鍵停止錄製時，按下的 Ctrl / Shift 會被錄在最後面：把它們去掉
        // （只看 from 之後的動作，接著錄製時不會動到原本的部分）
        public static int TrimTrailingModifierDowns(List<MacroEvent> events, int from)
        {
            int removed = 0;
            int i = events.Count - 1;
            while (i >= from)
            {
                MacroEvent e = events[i];
                // 按停止鍵前滑鼠稍微動了一下：滑鼠移動保留，繼續往前找按著的 Ctrl / Shift
                if (e.Type == EventType.MouseMove) { i--; continue; }
                if (e.Type != EventType.KeyDown || !IsModifierVk(e.Vk)) break;
                events.RemoveAt(i);
                removed++;
                i--;
            }
            return removed;
        }
    }

    // ------------------------------------------------------------------
    // 熱鍵設定對話框
    // ------------------------------------------------------------------

    public class HotkeyForm : InsertDialogBase
    {
        TextBox txtRec, txtPlay, txtStop, txtPause, txtStep, txtBreak;
        public Keys Record, Play, Stop, Pause, StepKey, BreakKey;

        public HotkeyForm(Keys rec, Keys play, Keys stop, Keys pause, Keys step, Keys breakpoint) : base(L.T("熱鍵設定", "Hotkeys"))
        {
            StepKey = step;
            BreakKey = breakpoint;
            Record = rec;
            Play = play;
            Stop = stop;
            Pause = pause;
            txtRec = KeyBox(rec);
            txtPlay = KeyBox(play);
            txtStop = KeyBox(stop);
            txtPause = KeyBox(pause);
            txtStep = KeyBox(step);
            txtBreak = KeyBox(breakpoint);
            AddRow(L.T("開始 / 停止錄製", "Start / stop recording"), txtRec);
            AddRow(L.T("播放選取的巨集", "Play the selected macro"), txtPlay);
            AddRow(L.T("停止（只在錄製、播放中有效）", "Stop (only while recording or playing)"), txtStop);
            AddRow(L.T("暫停 / 繼續（錄製或播放中有效）", "Pause / continue (while recording or playing)"), txtPause);
            AddRow(L.T("單步（播放中；或在按鍵精靈視窗裡開始單步）", "Step (while playing; or start stepping in the Macro Recorder window)"), txtStep);
            AddRow(L.T("中斷點（只在按鍵精靈視窗裡有效）", "Breakpoint (only in the Macro Recorder window)"), txtBreak);
            AddHint(L.T("點一下欄位，再按下想要的組合鍵。巨集格固定使用 Ctrl+Alt+F1～F12。",
                "Click a box, then press the key combination you want. Slots always use Ctrl+Alt+F1–F12."));
            AddHint(L.T("避開系統快捷鍵（Alt+F4、Alt+Tab、Ctrl+Esc、Ctrl+Shift+Esc、Ctrl+Alt+Del 等，會被擋下）；Win 鍵的組合（例如 Win+L）不能設定。也盡量避開常用程式的快捷鍵（例如 Ctrl+C、Ctrl+S）：錄製、播放鍵隨時都會被按鍵精靈攔截，那個程式就收不到了。",
                "Avoid Windows shortcuts (Alt+F4, Alt+Tab, Ctrl+Esc, Ctrl+Shift+Esc, Ctrl+Alt+Del and so on are refused); Win key combinations (such as Win+L) cannot be used. Also avoid common program shortcuts (such as Ctrl+C, Ctrl+S): the record and play keys are always captured, so that program would no longer receive them."));
            AddHint(L.T("「停止」只在錄製、播放或倒數中才會攔截，平常這個鍵照常給其他程式使用。",
                "\"Stop\" is only captured while recording, playing or counting down; otherwise the key works normally in other programs."));
            AddHint(L.T("「暫停 / 繼續」只在錄製或播放中攔截。播放時按「繼續」後會倒數 3 秒才接著播；錄製時暫停，現在做的事（例如輸入密碼）都不會錄下來。",
                "\"Pause / continue\" is only captured while recording or playing. When playing, it resumes after a 3-second countdown. When recording, nothing you do while paused (for example typing a password) is recorded."));

            Button reset = new Button();
            reset.Text = L.T("還原預設值", "Restore defaults");
            reset.AutoSize = true;
            reset.Click += delegate
            {
                Record = HotkeyUtil.DefaultRecord;
                Play = HotkeyUtil.DefaultPlay;
                Stop = HotkeyUtil.DefaultStop;
                Pause = HotkeyUtil.DefaultPause;
                StepKey = HotkeyUtil.DefaultStep;
                txtStep.Text = HotkeyUtil.Text(StepKey);
                BreakKey = HotkeyUtil.DefaultBreakpoint;
                txtBreak.Text = HotkeyUtil.Text(BreakKey);
                txtRec.Text = HotkeyUtil.Text(Record);
                txtPlay.Text = HotkeyUtil.Text(Play);
                txtStop.Text = HotkeyUtil.Text(Stop);
                txtPause.Text = HotkeyUtil.Text(Pause);
            };
            AddWide(reset);
            AddButtons();
            okButton.Text = L.T("確定", "OK");
        }

        TextBox KeyBox(Keys initial)
        {
            TextBox t = new TextBox();
            t.ReadOnly = true;
            t.Width = 200;
            t.BackColor = SystemColors.Window;
            t.Text = HotkeyUtil.Text(initial);
            t.PreviewKeyDown += delegate(object s, PreviewKeyDownEventArgs e) { e.IsInputKey = true; };
            t.KeyDown += delegate(object s, KeyEventArgs e)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Keys k = e.KeyCode;
                if (k == Keys.None || HotkeyUtil.IsModifierVk((int)k)) return;   // 只按了 Ctrl / Shift / Alt：等主要的鍵
                Keys hk = k | (e.Modifiers & (Keys.Control | Keys.Shift | Keys.Alt));
                t.Text = HotkeyUtil.Text(hk);
                if (t == txtRec) Record = hk;
                else if (t == txtPlay) Play = hk;
                else if (t == txtStop) Stop = hk;
                else if (t == txtPause) Pause = hk;
                else if (t == txtStep) StepKey = hk;
                else BreakKey = hk;
            };
            return t;
        }

        protected override bool ValidateInput()
        {
            string err = HotkeyUtil.Validate(Record, Play, Stop, Pause, StepKey, BreakKey);
            if (err != "")
            {
                Warn(err);
                return false;
            }
            return true;
        }
    }
}
