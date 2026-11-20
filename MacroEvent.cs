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
    // 資料
    // ------------------------------------------------------------------

    public enum EventType
    {
        KeyDown, KeyUp,
        MouseMove,
        LeftDown, LeftUp,
        RightDown, RightUp,
        MiddleDown, MiddleUp,
        XDown, XUp,
        Wheel, HWheel,
        Wait,
        Comment,
        TypeText,       // 輸入一段文字：Text = 文字，Data = 每個字的間隔毫秒
        // 以下是流程控制。顏色條件：位置（Win/X/Y/RelX/RelY）、Data = 顏色 0xRRGGBB、
        // Scan = 容差、Flags bit0 = 反向（不是這個顏色）
        WaitColor,      // 等待顏色：Param = 最多等幾毫秒（0 = 一直等），Vk = 等不到時 0 停止 / 1 繼續
        If,
        Else,
        EndIf,
        Loop,           // Vk = 0 固定次數（Param = 次數，0 = 無限）/ 1 直到條件成立 / 2 條件成立時
        EndLoop,
        Break,
        // 找圖點擊：Text = 找圖設定（見 ImageSearch.cs），Data = 0 左鍵 / 1 右鍵 / 2 左鍵雙擊 / 3 只移過去，
        // Param = 最多等幾毫秒（0 = 只找一次），Vk = 找不到時 0 停止 / 1 繼續，Scan = 容差
        ClickImage,
        // 計數：Text = 名稱，Vk = 0 加 / 1 減 / 2 設為 / 3 把所有計數寫進紀錄，Param = 數值
        Counter,
        // 呼叫巨集：Param = 第幾格（1～12）。播放前會把那一格的動作展開放進來，像副程式一樣
        CallMacro,
        // 執行程式：Text = 程式或檔案 + "|" + 參數（檔名不能有 |，所以用它分隔）
        RunProgram,
        // 等待視窗：Win = 視窗編號，Text = 標題要包含的字（"" = 不限），Flags bit0 = 等它關閉，
        // Param = 最多等幾毫秒（0 = 一直等），Vk = 等不到時 0 停止 / 1 繼續
        WaitWindow,
        // 切換視窗：Win = 視窗編號，Text = 標題要包含的字，Vk = 0 叫到前景 / 1 叫到前景並最大化 /
        // 2 叫到前景並設定位置大小（X, Y, 寬 = Data, 高 = Param）/ 3 最小化
        ActivateWindow,
        // 讀取資料：Text = 檔案 + "|" + 記位置的計數名稱，Flags bit0 = 第一行是欄位名稱，
        // Vk = 讀完時 0 跳出迴圈 / 1 結束播放 / 2 從頭再讀
        ReadData
    }

    // ------------------------------------------------------------------
    // Vk / Data / Flags 在不同動作裡的意思（存檔還是數字，這裡只是給名字，避免寫錯）
    // ------------------------------------------------------------------

    // 迴圈（Loop 的 Vk）
    internal static class LoopMode
    {
        public const int Fixed = 0;        // 固定次數（Param = 次數，0 = 無限）
        public const int Until = 1;        // 直到條件成立
        public const int While = 2;        // 條件成立時
    }

    // 計數（Counter 的 Vk）
    internal static class CounterOp
    {
        public const int Add = 0;
        public const int Sub = 1;
        public const int Set = 2;
        public const int Log = 3;          // 把所有計數寫進紀錄
    }

    // 切換視窗（ActivateWindow 的 Vk）
    internal static class ActivateMode
    {
        public const int Front = 0;        // 叫到前景
        public const int Maximize = 1;     // 叫到前景並最大化
        public const int Move = 2;         // 叫到前景並設定位置大小（X, Y, 寬 = Data, 高 = Param）
        public const int Minimize = 3;
    }

    // 讀取資料讀完時（ReadData 的 Vk）
    internal static class ReadEnd
    {
        public const int BreakLoop = 0;
        public const int StopPlayback = 1;
        public const int Restart = 2;      // 從頭再讀
    }

    // 等不到 / 找不到時（WaitColor、ClickImage、WaitWindow 的 Vk）
    internal static class OnTimeout
    {
        public const int Stop = 0;
        public const int Continue = 1;
    }

    // 找圖點擊（ClickImage 的 Data）
    internal static class ClickKind
    {
        public const int Left = 0;
        public const int Right = 1;
        public const int Double = 2;
        public const int MoveOnly = 3;
    }

    // Flags 的 bit0 在不同動作裡的意思
    internal static class EventFlag
    {
        public const int ExtendedKey = 1;  // 鍵盤：延伸鍵
        public const int Negate = 1;       // 顏色 / 圖片條件：反向（不是這個顏色、圖片沒找到 / 消失）
        public const int WaitClose = 1;    // 等待視窗：等它關閉
        public const int HeaderRow = 1;    // 讀取資料：第一行是欄位名稱
    }

    // 錄製時遇到的視窗。播放時找回同一個視窗的順序：
    //   1. 錄製時的視窗代碼（Hwnd）還在，而且程式與類別相同 → 就是它
    //   2. 否則在同程式、同類別的視窗中，挑標題相同、大小與位置最接近的
    public class WindowRef
    {
        public int Id;
        public string Process = "";
        public string ClassName = "";
        public string Title = "";
        public long Hwnd;        // 視窗代碼：視窗沒關閉之前都不會變
        public int Left;         // 錄製時的視窗位置與大小
        public int Top;
        public int Width;
        public int Height;

        public WindowRef Clone()
        {
            return (WindowRef)MemberwiseClone();
        }

        public string Describe()
        {
            string s = Title == "" ? Process : Process + L.T("「", " \"") + Title + L.T("」", "\"");
            return s + "  #" + Id;
        }

        public string ToLine()
        {
            return string.Join("\t", new string[] {
                "W",
                Id.ToString(CultureInfo.InvariantCulture),
                MacroEvent.Clean(Process),
                MacroEvent.Clean(ClassName),
                MacroEvent.Clean(Title),
                Hwnd.ToString(CultureInfo.InvariantCulture),
                Left.ToString(CultureInfo.InvariantCulture),
                Top.ToString(CultureInfo.InvariantCulture),
                Width.ToString(CultureInfo.InvariantCulture),
                Height.ToString(CultureInfo.InvariantCulture)
            });
        }

        // 相容舊版的 5 欄格式
        public static WindowRef FromLine(string line)
        {
            string[] p = line.Split('\t');
            if (p.Length < 5) throw new FormatException(L.T("視窗定義欄位數不足（至少需要 5 欄）", "Window line has too few fields (at least 5 needed)"));
            WindowRef w = new WindowRef();
            w.Id = MacroEvent.ParseInt(p, 1, "Id");
            w.Process = p[2];
            w.ClassName = p[3];
            w.Title = p[4];
            if (p.Length >= 10)
            {
                long hv;
                w.Hwnd = long.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out hv) ? hv : 0;   // 視窗代碼只是「錄製時那個視窗」的提示，壞了就當作沒有
                w.Left = MacroEvent.ParseInt(p, 6, "Left");
                w.Top = MacroEvent.ParseInt(p, 7, "Top");
                w.Width = MacroEvent.ParseInt(p, 8, "Width");
                w.Height = MacroEvent.ParseInt(p, 9, "Height");
            }
            return w;
        }
    }

    public class MacroEvent
    {
        public int Delay;       // 與上一個動作相隔的毫秒數（受速度倍率影響）
        public EventType Type;
        public int X;           // 螢幕座標（實體像素）
        public int Y;
        public int Vk;          // 鍵盤：虛擬鍵碼；側鍵：1 或 2
        public int Scan;        // 鍵盤：掃描碼
        public int Flags;       // 鍵盤：1 = 延伸鍵（方向鍵、右 Ctrl 等）
        public int Data;        // 滾輪刻度（一格 = 120）；等待：毫秒數
        public int Win = -1;    // 視窗編號，-1 = 使用螢幕絕對座標，-2 = 目前游標位置（不移動滑鼠）
        public const int AtCursor = -2;
        public int RelX;        // 相對於視窗工作區左上角的座標
        public int RelY;
        public string Text = "";   // 註解文字
        public int Param;          // 等待顏色：最多等幾毫秒；迴圈：次數
        public bool Disabled;      // 停用：播放時跳過（存檔的第 14 欄）
        public bool Breakpoint;    // 中斷點：播放到這裡先停下來（除錯用，不存檔）

        public MacroEvent Clone()
        {
            return (MacroEvent)MemberwiseClone();
        }

        public bool IsKeyboard
        {
            get { return Type == EventType.KeyDown || Type == EventType.KeyUp; }
        }

        public bool IsMouse
        {
            get
            {
                switch (Type)
                {
                    case EventType.MouseMove:
                    case EventType.LeftDown: case EventType.LeftUp:
                    case EventType.RightDown: case EventType.RightUp:
                    case EventType.MiddleDown: case EventType.MiddleUp:
                    case EventType.XDown: case EventType.XUp:
                    case EventType.Wheel: case EventType.HWheel:
                        return true;
                }
                return false;
            }
        }

        // 會讀螢幕畫面（某個位置的顏色，或某個範圍裡找圖）
        public bool IsColorCheck
        {
            get
            {
                return Type == EventType.WaitColor || Type == EventType.If
                    || (Type == EventType.Loop && Vk != LoopMode.Fixed) || Type == EventType.ClickImage;
            }
        }

        // ---- 計數條件：Text = "var:比較方式:數值:名稱"（比較方式 0 = 1 ≠ 2 > 3 ≥ 4 < 5 ≤） ----
        public const string CounterPrefix = "var:";
        public static readonly string[] CompareOps = { "=", "≠", ">", "≥", "<", "≤" };

        public bool IsCounterCheck
        {
            get
            {
                return (Type == EventType.If || (Type == EventType.Loop && Vk != LoopMode.Fixed))
                    && Text != null && Text.StartsWith(CounterPrefix, StringComparison.Ordinal);
            }
        }

        public static string CounterCondText(string name, int op, long value)
        {
            return CounterPrefix + op.ToString(CultureInfo.InvariantCulture) + ":" + value.ToString(CultureInfo.InvariantCulture) + ":" + name;
        }

        public static bool ParseCounterCond(string text, out string name, out int op, out long value)
        {
            name = "";
            op = 0;
            value = 0;
            if (text == null || !text.StartsWith(CounterPrefix, StringComparison.Ordinal)) return false;
            string[] p = text.Substring(CounterPrefix.Length).Split(new char[] { ':' }, 3);
            if (p.Length < 3) return false;
            if (!int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out op) || op < 0 || op >= CompareOps.Length) return false;
            if (!long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return false;
            name = p[2];
            return name.Trim() != "";
        }

        public static bool Compare(long v, int op, long target)
        {
            switch (op)
            {
                case 0: return v == target;
                case 1: return v != target;
                case 2: return v > target;
                case 3: return v >= target;
                case 4: return v < target;
                default: return v <= target;
            }
        }

        // 條件或動作是找圖（不是顏色）
        public bool IsImage
        {
            get { return IsColorCheck && ImageSpec.IsImageText(Text); }
        }

        // 清單與紀錄顯示的名稱（等待顏色改判斷圖片時顯示「等待圖片」）
        public string DisplayName()
        {
            if (Type == EventType.WaitColor && IsImage) return L.T("等待圖片", "Wait for image");
            return NameOf(Type);
        }

        // 找圖的範圍，例如「視窗內 (10, 20) 300×200」「整個視窗」「整個螢幕」
        public string ImageRegionText()
        {
            ImageSpec s = ImageSpec.Parse(Text);
            if (s == null) return "";
            if (s.RegionW <= 0 || s.RegionH <= 0)
                return Win >= 0 ? L.T("整個視窗", "whole window") : L.T("整個螢幕", "whole screen");
            if (Win >= 0) return L.Fmt("視窗內 ({0}, {1}) {2}×{3}", "in window ({0}, {1}) {2}×{3}", RelX, RelY, s.RegionW, s.RegionH);
            return L.Fmt("螢幕 ({0}, {1}) {2}×{3}", "screen ({0}, {1}) {2}×{3}", X, Y, s.RegionW, s.RegionH);
        }

        // 例如「圖片 32×20（相似度 95%、容差 16），範圍：整個視窗」
        public string ImageText()
        {
            ImageSpec s = ImageSpec.Parse(Text);
            if (s == null) return L.T("（圖片資料損壞）", "(image data damaged)");
            if (s.TextThreshold > 0)
                return L.Fmt("圖片 {0}（文字模式，門檻 {1}，相似度 {2}%），範圍：{3}", "image {0} (text mode, threshold {1}, similarity {2}%), area: {3}",
                    s.SizeText(), s.TextThreshold, s.Similarity, ImageRegionText());
            return L.Fmt("圖片 {0}（相似度 {1}%、容差 {2}{3}），範圍：{4}", "image {0} (similarity {1}%, tolerance {2}{3}), area: {4}",
                s.SizeText(), s.Similarity, Scan, s.IgnoreBackground ? L.T("、忽略底色", ", background ignored") : "", ImageRegionText());
        }

        // 有位置或用到視窗（可能用到視窗表）
        public bool HasPosition
        {
            get { return IsMouse || IsColorCheck || IsWindowAction; }
        }

        // 等待視窗、切換視窗
        public bool IsWindowAction
        {
            get { return Type == EventType.WaitWindow || Type == EventType.ActivateWindow; }
        }

        // 執行程式的 Text：程式或檔案 | 參數
        public static string JoinCommand(string file, string args)
        {
            file = Clean(file ?? "").Trim();
            args = Clean(args ?? "").Trim();
            return args == "" ? file : file + "|" + args;
        }

        public static void SplitCommand(string text, out string file, out string args)
        {
            text = text ?? "";
            int bar = text.IndexOf('|');
            file = (bar < 0 ? text : text.Substring(0, bar)).Trim();
            args = bar < 0 ? "" : text.Substring(bar + 1).Trim();
        }

        public bool IsFlow
        {
            get
            {
                return Type == EventType.If || Type == EventType.Else || Type == EventType.EndIf
                    || Type == EventType.Loop || Type == EventType.EndLoop || Type == EventType.Break;
            }
        }

        // 紅、綠、藍三個值都相差在容差以內，就算同一個顏色
        public static bool ColorsClose(int a, int b, int tolerance)
        {
            return Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF)) <= tolerance
                && Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) <= tolerance
                && Math.Abs((a & 0xFF) - (b & 0xFF)) <= tolerance;
        }

        public static string ColorText(int rgb)
        {
            return "#" + (rgb & 0xFFFFFF).ToString("X6");
        }

        public string PositionText()
        {
            if (Win == AtCursor) return L.T("目前游標位置", "Current cursor position");
            if (Win >= 0) return L.Fmt("視窗內 ({0}, {1})", "In window ({0}, {1})", RelX, RelY);
            return L.Fmt("螢幕 ({0}, {1})", "Screen ({0}, {1})", X, Y);
        }

        public string ConditionText()
        {
            if (IsCounterCheck)
            {
                string cn; int cop; long cv;
                if (!ParseCounterCond(Text, out cn, out cop, out cv)) return L.T("（計數條件損壞）", "(counter condition damaged)");
                return L.T("計數 ", "counter ") + cn + " " + CompareOps[cop] + " " + cv.ToString(CultureInfo.InvariantCulture);
            }
            if (IsImage)
                return ((Flags & EventFlag.Negate) != 0 ? L.T("沒找到", "not found: ") : L.T("找到", "found: ")) + ImageText();
            return PositionText() + ((Flags & EventFlag.Negate) != 0 ? L.T(" 不是 ", " is not ") : L.T(" 是 ", " is ")) + ColorText(Data) + L.T("（容差 ", " (tolerance ") + Scan + L.T("）", ")");
        }

        public static string NameOf(EventType t)
        {
            switch (t)
            {
                case EventType.KeyDown: return L.T("按下按鍵", "Key down");
                case EventType.KeyUp: return L.T("放開按鍵", "Key up");
                case EventType.MouseMove: return L.T("滑鼠移動", "Mouse move");
                case EventType.LeftDown: return L.T("左鍵按下", "Left down");
                case EventType.LeftUp: return L.T("左鍵放開", "Left button up");
                case EventType.RightDown: return L.T("右鍵按下", "Right down");
                case EventType.RightUp: return L.T("右鍵放開", "Right up");
                case EventType.MiddleDown: return L.T("中鍵按下", "Middle down");
                case EventType.MiddleUp: return L.T("中鍵放開", "Middle up");
                case EventType.XDown: return L.T("側鍵按下", "Side button down");
                case EventType.XUp: return L.T("側鍵放開", "Side button up");
                case EventType.Wheel: return L.T("滾輪", "Wheel");
                case EventType.HWheel: return L.T("水平滾輪", "Horizontal wheel");
                case EventType.Wait: return L.T("等待", "Wait");
                case EventType.Comment: return L.T("註解", "Comment");
                case EventType.TypeText: return L.T("輸入文字", "Type text");
                case EventType.WaitColor: return L.T("等待顏色", "Wait for color");
                case EventType.If: return L.T("如果", "If");
                case EventType.Else: return L.T("否則", "Else");
                case EventType.EndIf: return L.T("結束如果", "End if");
                case EventType.Loop: return L.T("迴圈", "Loop");
                case EventType.EndLoop: return L.T("結束迴圈", "End loop");
                case EventType.Break: return L.T("跳出迴圈", "Break loop");
                case EventType.ClickImage: return L.T("找圖點擊", "Find and click image");
                case EventType.Counter: return L.T("計數", "Counter");
                case EventType.CallMacro: return L.T("呼叫巨集", "Call macro");
                case EventType.RunProgram: return L.T("執行程式", "Run program");
                case EventType.WaitWindow: return L.T("等待視窗", "Wait for window");
                case EventType.ActivateWindow: return L.T("切換視窗", "Switch window");
                case EventType.ReadData: return L.T("讀取資料", "Read data");
            }
            return t.ToString();
        }

        string TitleFilterText()
        {
            return Text != "" ? L.Fmt("（標題包含「{0}」）", " (title contains \"{0}\")", Text) : "";
        }

        public string Detail()
        {
            if (IsKeyboard) return ((Keys)Vk).ToString();
            if (Type == EventType.Wait) return Data + L.T(" ms（固定，不受速度影響）", " ms (fixed, not affected by speed)");
            if (Type == EventType.Comment) return Text;
            if (Type == EventType.RunProgram)
            {
                string f, a;
                SplitCommand(Text, out f, out a);
                return f + (a != "" ? "  " + a : "");
            }
            if (Type == EventType.ReadData)
            {
                string f, c;
                SplitCommand(Text, out f, out c);
                string end = Vk == ReadEnd.StopPlayback ? L.T("結束播放", "end playback") : Vk == ReadEnd.Restart ? L.T("從頭再讀", "start over") : L.T("跳出迴圈", "break the loop");
                return L.Fmt("{0}{1}，位置記在「{2}」，讀完時{3}", "{0}{1}, position kept in \"{2}\", when done: {3}",
                    f, (Flags & EventFlag.HeaderRow) != 0 ? L.T("（第一行是欄位名稱）", " (first row has the field names)") : "", c, end);
            }
            if (Type == EventType.WaitWindow)
            {
                string what = (Flags & EventFlag.WaitClose) != 0 ? L.T("等到視窗關閉", "until the window closes") : L.T("等到視窗出現", "until the window appears");
                return what + TitleFilterText()
                    + (Param > 0 ? L.Fmt("，最多等 {0} 毫秒，等不到就{1}", ", up to {0} ms, then {1}", Param,
                        Vk == OnTimeout.Continue ? L.T("繼續", "continue") : L.T("停止", "stop")) : L.T("，一直等", ", no time limit"));
            }
            if (Type == EventType.ActivateWindow)
            {
                string m;
                switch (Vk)
                {
                    case ActivateMode.Maximize: m = L.T("叫到前景並最大化", "bring to front and maximize"); break;
                    case ActivateMode.Move: m = L.Fmt("叫到前景，移到 ({0}, {1})，大小 {2}×{3}", "bring to front, move to ({0}, {1}), size {2}×{3}", X, Y, Data, Param); break;
                    case ActivateMode.Minimize: m = L.T("最小化", "minimize"); break;
                    default: m = L.T("叫到前景", "bring to front"); break;
                }
                return m + TitleFilterText();
            }
            if (Type == EventType.CallMacro) return L.Fmt("執行第 {0} 格巨集（Ctrl+Alt+F{0}）", "Run the macro in slot {0} (Ctrl+Alt+F{0})", Param);
            if (Type == EventType.Counter)
            {
                switch (Vk)
                {
                    case CounterOp.Sub: return L.Fmt("{0} 減 {1}", "{0} minus {1}", Text, Param);
                    case CounterOp.Set: return L.Fmt("{0} 設為 {1}", "{0} set to {1}", Text, Param);
                    case CounterOp.Log: return L.T("把目前所有計數寫進紀錄", "Write all counters to the log");
                    default: return L.Fmt("{0} 加 {1}", "{0} plus {1}", Text, Param);
                }
            }
            if (Type == EventType.TypeText)
            {
                string t = Text.Replace("\n", "⏎");
                if (t.Length > 40) t = t.Substring(0, 40) + "…";
                return L.T("「", "\"") + t + L.T("」  每字 ", "\"  per character ") + Data + " ms";
            }

            if (Type == EventType.ClickImage)
            {
                ImageSpec cs = ImageSpec.Parse(Text);
                string how = Data == ClickKind.Right ? L.T("右鍵點擊", "Right-click") : Data == ClickKind.Double ? L.T("左鍵雙擊", "Double-click")
                    : Data == ClickKind.MoveOnly ? L.T("移過去", "Move to") : L.T("左鍵點擊", "Click");
                string off = cs != null && (cs.ClickDX != 0 || cs.ClickDY != 0)
                    ? L.Fmt("（偏移 {0}, {1}）", " (offset {0}, {1})", cs.ClickDX, cs.ClickDY) : "";
                string wait = Param > 0 ? L.Fmt("，最多等 {0} ms，找不到就{1}", ", wait up to {0} ms, otherwise {1}", Param,
                    Vk == OnTimeout.Continue ? L.T("繼續", "continue") : L.T("停止", "stop"))
                    : L.Fmt("，找不到就{0}", ", if not found {0}", Vk == OnTimeout.Continue ? L.T("繼續", "continue") : L.T("停止", "stop"));
                return how + off + L.T("：", ": ") + ImageText() + wait;
            }
            if (Type == EventType.WaitColor && IsImage)
            {
                string wi = ((Flags & EventFlag.Negate) != 0 ? L.T("等到圖片消失：", "Until the image disappears: ") : L.T("等到圖片出現：", "Until the image appears: ")) + ImageText();
                if (Param > 0) wi += L.T("，最多等 ", ", wait up to ") + Param + L.T(" ms，等不到就", " ms, otherwise ") + (Vk == OnTimeout.Continue ? L.T("繼續", "continue") : L.T("停止", "stop"));
                else wi += L.T("，一直等", ", no time limit");
                return wi;
            }
            if (Type == EventType.WaitColor)
            {
                string w = PositionText() + ((Flags & EventFlag.Negate) != 0 ? L.T(" 不再是 ", " is no longer ") : L.T(" 變成 ", " becomes ")) + ColorText(Data) + L.T("（容差 ", " (tolerance ") + Scan + L.T("）", ")");
                if (Param > 0) w += L.T("，最多等 ", ", wait up to ") + Param + L.T(" ms，等不到就", " ms, otherwise ") + (Vk == OnTimeout.Continue ? L.T("繼續", "continue") : L.T("停止", "stop"));
                else w += L.T("，一直等", ", no time limit");
                return w;
            }
            if (Type == EventType.If)
                return ConditionText() + (Param > 0 ? L.Fmt("，最多等 {0} ms，等不到就做「否則」", ", wait up to {0} ms, otherwise do \"Else\"", Param) : "");
            if (Type == EventType.Loop)
            {
                if (Vk == LoopMode.Until) return L.T("重複，直到 ", "Repeat until ") + ConditionText();
                if (Vk == LoopMode.While) return L.T("當 ", "Repeat while ") + ConditionText() + L.T(" 時重複", "");
                return Param == 0 ? L.T("一直重複", "Repeat forever") : L.Fmt("重複 {0} 次", "Repeat {0} times", Param);
            }
            if (IsFlow) return "";

            string pos = PositionText();
            if (Type == EventType.Wheel || Type == EventType.HWheel)
                return pos + L.T("  刻度 ", "  delta ") + (Data > 0 ? "+" : "") + Data;
            if (Type == EventType.XDown || Type == EventType.XUp)
                return pos + "  X" + Vk;
            return pos;
        }

        // 輸入文字要保留換行與 Tab，存檔時改用 \n \t \\ 表示
        public static string Escape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");
        }

        public static string Unescape(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    if (n == 'n') { sb.Append('\n'); i++; continue; }
                    if (n == 't') { sb.Append('\t'); i++; continue; }
                    if (n == '\\') { sb.Append('\\'); i++; continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        // 存檔時文字裡不能有 Tab 或換行
        // 計數名稱：去掉 Tab / 換行、大括號（{名稱} 是輸出用的）、冒號（條件文字的分隔符號）、
        // 直線 |（讀取資料「檔名|計數名稱」的分隔符號），前後空白。
        // 插入計數、計數條件、讀取資料都用這一個，同一個名稱在每個動作裡才會一樣（例如輸入「{}」會變成空的）
        public static string CleanCounterName(string s)
        {
            return Clean(s).Replace("{", "").Replace("}", "").Replace(":", "").Replace("|", "").Trim();
        }

        public static string Clean(string s)
        {
            if (s == null) return "";
            return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        public string ToLine()
        {
            return string.Join("\t", new string[] {
                Delay.ToString(CultureInfo.InvariantCulture),
                Type.ToString(),
                X.ToString(CultureInfo.InvariantCulture),
                Y.ToString(CultureInfo.InvariantCulture),
                Vk.ToString(CultureInfo.InvariantCulture),
                Scan.ToString(CultureInfo.InvariantCulture),
                Flags.ToString(CultureInfo.InvariantCulture),
                Data.ToString(CultureInfo.InvariantCulture),
                Win.ToString(CultureInfo.InvariantCulture),
                RelX.ToString(CultureInfo.InvariantCulture),
                RelY.ToString(CultureInfo.InvariantCulture),
                Type == EventType.TypeText ? Escape(Text) : Clean(Text),
                Param.ToString(CultureInfo.InvariantCulture),
                Disabled ? "1" : "0"
            });
        }

        // 讀檔用：第 index + 1 欄是整數；不是的話，錯誤訊息說明是第幾欄、欄位名稱、看到什麼
        public static int ParseInt(string[] p, int index, string name)
        {
            int v;
            string s = index < p.Length ? p[index] : "";
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            string shown = s.Length > 20 ? s.Substring(0, 20) + "…" : s;
            throw new FormatException(L.Fmt("第 {0} 欄（{1}）應該是整數，但看到「{2}」", "Field {0} ({1}) should be an integer, but found \"{2}\"", index + 1, name, shown));
        }

        // 動作類型名稱（不分大小寫）是不是認得
        static bool IsEventTypeName(string name)
        {
            foreach (string n in Enum.GetNames(typeof(EventType)))
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // 相容 v1 的 8 欄格式
        public static MacroEvent FromLine(string line)
        {
            string[] p = line.Split('\t');
            if (p.Length < 8)
                throw new FormatException(L.T("欄位數不足（至少需要 8 欄）", "Too few fields (at least 8 needed)"));
            MacroEvent e = new MacroEvent();
            e.Delay = ParseInt(p, 0, "Delay");
            string typeName = p[1].Trim();
            int typeNumber;
            if (typeName == "" || int.TryParse(typeName, NumberStyles.Integer, CultureInfo.InvariantCulture, out typeNumber)
                || !Enum.IsDefined(typeof(EventType), typeName) && !IsEventTypeName(typeName))
                throw new FormatException(L.Fmt("第 2 欄（Type）不認得動作類型「{0}」（檔案可能是比較新版本的程式存的，或內容損壞）",
                    "Field 2 (Type): unknown action type \"{0}\" (the file may come from a newer version, or it is damaged)", typeName));
            e.Type = (EventType)Enum.Parse(typeof(EventType), typeName, true);
            e.X = ParseInt(p, 2, "X");
            e.Y = ParseInt(p, 3, "Y");
            e.Vk = ParseInt(p, 4, "Vk");
            e.Scan = ParseInt(p, 5, "Scan");
            e.Flags = ParseInt(p, 6, "Flags");
            e.Data = ParseInt(p, 7, "Data");
            if (p.Length >= 9) e.Win = ParseInt(p, 8, "Win");
            if (p.Length >= 11)
            {
                e.RelX = ParseInt(p, 9, "RelX");
                e.RelY = ParseInt(p, 10, "RelY");
            }
            if (p.Length >= 12) e.Text = e.Type == EventType.TypeText ? Unescape(p[11]) : p[11];
            if (p.Length >= 13 && p[12] != "") e.Param = ParseInt(p, 12, "Param");
            if (p.Length >= 14) e.Disabled = p[13].Trim() == "1";
            if (e.Delay < 0) e.Delay = 0;
            if (e.Type == EventType.Wait && e.Data < 0) e.Data = 0;
            return e;
        }
    }
}
