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
    // 巨集格：每一格放一個巨集，對應 Ctrl+Alt+F1 ~ F12
    // ------------------------------------------------------------------

    public class MacroSlot
    {
        public int Number;                  // 1 ~ 12
        public List<MacroEvent> Events = new List<MacroEvent>();
        public List<WindowRef> Windows = new List<WindowRef>();
        public string File = "";
        public string MissingFile = "";     // 啟動時找不到的檔案（例如網路磁碟還沒連上），保留在設定裡
        public bool Dirty;                  // 有修改尚未存檔

        // ---------- 復原 / 重做 ----------
        public const int MaxUndo = 50;

        public class Snapshot
        {
            public List<MacroEvent> Events;
            public List<WindowRef> Windows;
            public string Desc;     // 這一步做了什麼（顯示在狀態列）
        }

        public List<Snapshot> UndoStack = new List<Snapshot>();
        public List<Snapshot> RedoStack = new List<Snapshot>();

        // 複製目前的動作與視窗表（每個物件都複製，之後就地修改也不會影響快照）
        public Snapshot Take(string desc)
        {
            Snapshot s = new Snapshot();
            s.Desc = desc;
            s.Events = new List<MacroEvent>(Events.Count);
            foreach (MacroEvent e in Events) s.Events.Add(e.Clone());
            s.Windows = new List<WindowRef>(Windows.Count);
            foreach (WindowRef w in Windows) s.Windows.Add(w.Clone());
            return s;
        }

        public void Restore(Snapshot s)
        {
            Events = s.Events;
            Windows = s.Windows;
        }

        public void PushUndo(Snapshot s)
        {
            UndoStack.Add(s);
            if (UndoStack.Count > MaxUndo) UndoStack.RemoveAt(0);
            RedoStack.Clear();
        }

        // 試著修改前記下復原 / 重做的狀態；修改不成立時用 Rollback 完全回到原樣
        // （PushUndo 會清掉重做、超過 50 步時丟掉最舊的一步，這兩樣都要還原）
        public class UndoMark
        {
            public Snapshot Dropped;                       // PushUndo 會丟掉的最舊一步
            public List<Snapshot> Redo = new List<Snapshot>();
        }

        public UndoMark Mark()
        {
            UndoMark m = new UndoMark();
            m.Dropped = UndoStack.Count >= MaxUndo ? UndoStack[0] : null;
            m.Redo.AddRange(RedoStack);
            return m;
        }

        // 在 Mark、PushUndo 之後呼叫：內容回到 PushUndo 時的樣子，復原 / 重做也回到 Mark 時的樣子
        public void Rollback(UndoMark m)
        {
            if (UndoStack.Count == 0) return;
            Snapshot s = UndoStack[UndoStack.Count - 1];
            UndoStack.RemoveAt(UndoStack.Count - 1);
            Restore(s);
            if (m.Dropped != null) UndoStack.Insert(0, m.Dropped);
            RedoStack.Clear();
            RedoStack.AddRange(m.Redo);
        }

        public void ClearHistory()
        {
            UndoStack.Clear();
            RedoStack.Clear();
        }

        // 播放設定（跟著巨集檔一起存）
        public int Loops = 1;
        public decimal Speed = 1M;
        public int Gap = 0;
        public int FindWait = 5;
        public bool ImeAuto = true;     // 播放時輸入法自動切成英數
        public int RandomPct = 0;       // 延遲隨機 ±幾 %（0 = 不隨機）
        public int ClickJitter = 0;     // 點擊位置隨機偏移，最多幾個像素（0 = 不偏移）
        public bool HumanMove = false;  // 滑鼠擬人移動
        public bool KeepCounters = false;   // 計數跨次累積（存在巨集檔旁邊的 .counters）
        public bool MoveAway = false;   // 找圖前，游標在搜尋範圍裡就先移開（滑鼠經過會變色的圖示用）
        public bool BindForeground = false; // 播放時才綁定視窗：用開始播放當下的前景視窗，不用錄製時的那一個

        // 計數跨次累積：巨集還沒存檔時先放在記憶體
        public List<KeyValuePair<string, long>> MemCounters;

        // 巨集檔旁邊的計數檔，例如 抽獎.mcr → 抽獎.counters；巨集還沒存檔傳回 ""
        public string CountersPath()
        {
            return File == "" ? "" : Path.ChangeExtension(File, ".counters");
        }

        // 讀取累積的計數：先讀檔案，沒有檔案就用記憶體裡的
        public List<KeyValuePair<string, long>> LoadCounters()
        {
            List<KeyValuePair<string, long>> r = new List<KeyValuePair<string, long>>();
            string p = CountersPath();
            if (p != "" && AppPaths.FileExists(p))
            {
                try
                {
                    foreach (string raw in System.IO.File.ReadAllLines(p, Encoding.UTF8))
                    {
                        // 標題的註解行沒有 Tab；名稱用 # 開頭的計數有
                        if (raw.Trim() == "" || (raw.StartsWith("#") && raw.IndexOf('\t') < 0)) continue;
                        string[] f = raw.Split('\t');
                        long v;
                        if (f.Length >= 2 && f[0].Trim() != "" && long.TryParse(f[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                            r.Add(new KeyValuePair<string, long>(f[0].Trim(), v));
                    }
                    MemCounters = r;
                    return r;
                }
                catch { }
            }
            if (MemCounters != null) r.AddRange(MemCounters);
            return r;
        }

        // 存回累積的計數；巨集還沒存檔時只放在記憶體。寫檔失敗傳回錯誤訊息，成功傳回 ""
        public string SaveCounters(List<KeyValuePair<string, long>> values)
        {
            MemCounters = new List<KeyValuePair<string, long>>(values);
            string p = CountersPath();
            if (p == "") return "";
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# MacroRecorder counters  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                foreach (KeyValuePair<string, long> kv in values)
                    sb.AppendLine(kv.Key + "\t" + kv.Value.ToString(CultureInfo.InvariantCulture));
                AppPaths.WriteAllTextSafe(p, sb.ToString());
                return "";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        // 計數歸零：刪掉計數檔、清掉記憶體
        public string ResetCounters()
        {
            MemCounters = null;
            string p = CountersPath();
            if (p == "") return "";
            try
            {
                // 連寫到一半的暫存檔一起刪，不然下次讀取會把舊數字救回來
                System.IO.File.Delete(p + ".tmp");
                System.IO.File.Delete(p + ".part");
                System.IO.File.Delete(p);
                return "";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public bool IsEmpty
        {
            get { return Events.Count == 0; }
        }

        public string Hotkey()
        {
            return "Ctrl+Alt+F" + Number;
        }

        public string Name()
        {
            if (File != "") return Path.GetFileNameWithoutExtension(File);
            if (Events.Count > 0) return L.T("（未存檔）", "(not saved)");
            if (MissingFile != "") return L.T("（找不到）", "(missing) ") + Path.GetFileNameWithoutExtension(MissingFile);
            return "";
        }

        public string Label()
        {
            string n = Name();
            return "#" + Number + (n != "" ? " " + n : "");
        }

        public void Clear()
        {
            Events = new List<MacroEvent>();
            Windows = new List<WindowRef>();
            File = "";
            MissingFile = "";
            Dirty = false;
            ClearHistory();
            Loops = 1;
            Speed = 1M;
            Gap = 0;
            FindWait = 5;
            ImeAuto = true;
            RandomPct = 0;
            ClickJitter = 0;
            HumanMove = false;
            KeepCounters = false;
            BindForeground = false;
            MoveAway = false;
            MemCounters = null;
        }

        public WindowRef FindWindowRef(int id)
        {
            foreach (WindowRef w in Windows)
                if (w.Id == id) return w;
            return null;
        }

        public long TotalMs()
        {
            long t = 0;
            foreach (MacroEvent e in Events)
            {
                t += e.Delay;
                if (e.Type == EventType.Wait) t += e.Data;
                if (e.Type == EventType.TypeText) t += (long)e.Data * e.Text.Length;
            }
            return t;
        }

        // .mcr 檔的完整內容（存檔、自動備份都用這個）
        public string ToText()
        {
            // 只存有用到的視窗
            HashSet<int> used = new HashSet<int>();
            foreach (MacroEvent e in Events)
                if (e.HasPosition && e.Win >= 0) used.Add(e.Win);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# MacroRecorder v3");
            sb.AppendLine(L.T("# 設定：S\tLoops\tSpeed\tGap\tFindWait\tImeAuto\tRandomPct\tClickJitter\tHumanMove\tKeepCounters\tBindForeground\tMoveAway", "# Settings: S\tLoops\tSpeed\tGap\tFindWait\tImeAuto\tRandomPct\tClickJitter\tHumanMove\tKeepCounters\tBindForeground\tMoveAway"));
            sb.AppendLine(string.Join("\t", new string[] {
                "S",
                Loops.ToString(CultureInfo.InvariantCulture),
                Speed.ToString(CultureInfo.InvariantCulture),
                Gap.ToString(CultureInfo.InvariantCulture),
                FindWait.ToString(CultureInfo.InvariantCulture),
                ImeAuto ? "1" : "0",
                RandomPct.ToString(CultureInfo.InvariantCulture),
                ClickJitter.ToString(CultureInfo.InvariantCulture),
                HumanMove ? "1" : "0",
                KeepCounters ? "1" : "0",
                BindForeground ? "1" : "0",
                MoveAway ? "1" : "0"
            }));
            sb.AppendLine(L.T("# 視窗：W\tId\tProcess\tClass\tTitle\tHwnd\tLeft\tTop\tWidth\tHeight", "# Windows: W\tId\tProcess\tClass\tTitle\tHwnd\tLeft\tTop\tWidth\tHeight"));
            foreach (WindowRef w in Windows)
                if (used.Contains(w.Id)) sb.AppendLine(w.ToLine());
            sb.AppendLine(L.T("# 動作：Delay\tType\tX\tY\tVk\tScan\tFlags\tData\tWin\tRelX\tRelY\tText\tParam\tDisabled", "# Actions: Delay\tType\tX\tY\tVk\tScan\tFlags\tData\tWin\tRelX\tRelY\tText\tParam\tDisabled"));
            foreach (MacroEvent e in Events) sb.AppendLine(e.ToLine());
            return sb.ToString();
        }

        public void Save(string path)
        {
            AppPaths.WriteAllTextSafe(path, ToText());
            bool first = File == "";
            // 另存成別的檔名：記憶體裡的計數是原本那個檔的，不帶過去
            if (!first && !string.Equals(File, path, StringComparison.OrdinalIgnoreCase)) MemCounters = null;
            File = path;
            MissingFile = "";
            Dirty = false;
            // 還沒存檔時累積的計數：現在寫成檔案（原本就有計數檔的話不蓋掉）
            if (first && MemCounters != null && !AppPaths.FileExists(CountersPath())) SaveCounters(MemCounters);
        }

        // 讀檔失敗時丟出例外，原本的內容不會被動到
        // 這個巨集裡所有「執行程式」動作要執行的程式 / 檔案 / 網址（載入別人給的巨集時提醒用）
        public List<string> ProgramTargets()
        {
            return ProgramTargetsOf(Events);
        }

        // 重複的只列一次（停用的也列：之後可能被啟用）
        public static List<string> ProgramTargetsOf(IEnumerable<MacroEvent> events)
        {
            List<string> r = new List<string>();
            foreach (MacroEvent e in events)
            {
                if (e.Type != EventType.RunProgram) continue;
                string f, a;
                MacroEvent.SplitCommand(e.Text, out f, out a);
                string t = a == "" ? f : f + " " + a;
                if (!r.Contains(t)) r.Add(t);
            }
            return r;
        }

        // 把另一格讀好的內容搬過來（開檔時：使用者確認過的就是這一份，不重讀檔案）
        public void Adopt(MacroSlot p)
        {
            Events = p.Events;
            Windows = p.Windows;
            Loops = p.Loops;
            Speed = p.Speed;
            Gap = p.Gap;
            FindWait = p.FindWait;
            ImeAuto = p.ImeAuto;
            RandomPct = p.RandomPct;
            ClickJitter = p.ClickJitter;
            HumanMove = p.HumanMove;
            KeepCounters = p.KeepCounters;
            BindForeground = p.BindForeground;
            MoveAway = p.MoveAway;
            MemCounters = null;
            File = p.File;
            MissingFile = "";
            Dirty = false;
            ClearHistory();
        }

        public void Load(string path)
        {
            AppPaths.RecoverTmp(path);
            List<MacroEvent> ev = new List<MacroEvent>();
            List<WindowRef> win = new List<WindowRef>();
            int loops = 1, gap = 0, findWait = 5;
            bool imeAuto = true;      // 舊檔案沒有這一欄：預設開啟
            int randomPct = 0;        // 舊檔案沒有這一欄：不隨機
            int clickJitter = 0;      // 舊檔案沒有這一欄：不偏移
            bool humanMove = false;   // 舊檔案沒有這一欄：關閉
            bool keepCounters = false;   // 舊檔案沒有這一欄：每次從 0 開始
            bool bindForeground = false; // 舊檔案沒有這一欄：關閉
            bool moveAway = false;       // 舊檔案沒有這一欄：關閉
            decimal speed = 1M;
            int lineNo = 0;
            string[] all = System.IO.File.ReadAllLines(path, Encoding.UTF8);     // 讀不到檔案的錯誤原樣丟出去
            try
            {
                foreach (string raw in all)
                {
                    lineNo++;
                    string line = raw.Trim();
                    if (line == "" || line.StartsWith("#")) continue;
                    if (raw.StartsWith("W\t"))
                    {
                        win.Add(WindowRef.FromLine(raw));
                    }
                    else if (raw.StartsWith("S\t"))
                    {
                        string[] p = raw.Split('\t');
                        if (p.Length >= 5)
                        {
                            loops = Math.Max(0, MacroEvent.ParseInt(p, 1, "Loops"));
                            if (!decimal.TryParse(p[2], NumberStyles.Number, CultureInfo.InvariantCulture, out speed))
                                throw new FormatException(L.Fmt("第 3 欄（Speed）應該是數字，但看到「{0}」", "Field 3 (Speed) should be a number, but found \"{0}\"", p[2]));
                            gap = Math.Max(0, MacroEvent.ParseInt(p, 3, "Gap"));
                            findWait = Math.Max(0, MacroEvent.ParseInt(p, 4, "FindWait"));
                        }
                        if (p.Length >= 6) imeAuto = p[5].Trim() != "0";
                        if (p.Length >= 7) int.TryParse(p[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out randomPct);
                        if (p.Length >= 8) int.TryParse(p[7].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out clickJitter);
                        if (p.Length >= 9) humanMove = p[8].Trim() == "1";
                        if (p.Length >= 10) keepCounters = p[9].Trim() == "1";
                        if (p.Length >= 11) bindForeground = p[10].Trim() == "1";
                        if (p.Length >= 12) moveAway = p[11].Trim() == "1";
                    }
                    else
                    {
                        ev.Add(MacroEvent.FromLine(raw));
                    }
                }
            }
            catch (Exception ex)
            {
                throw new FormatException(L.Fmt("第 {0} 行：{1}", "Line {0}: {1}", lineNo, ex.Message));
            }

            Events = ev;
            Windows = win;
            Loops = Math.Min(999999, loops);
            Speed = Math.Max(0.1M, Math.Min(10M, speed));
            Gap = Math.Min(3600000, gap);
            FindWait = Math.Min(600, findWait);
            ImeAuto = imeAuto;
            RandomPct = Math.Max(0, Math.Min(Player.MaxRandomPct, randomPct));
            ClickJitter = Math.Max(0, Math.Min(Player.MaxClickJitter, clickJitter));
            HumanMove = humanMove;
            KeepCounters = keepCounters;
            BindForeground = bindForeground;
            MoveAway = moveAway;
            MemCounters = null;
            File = path;
            MissingFile = "";
            Dirty = false;
            ClearHistory();
        }
    }
}
