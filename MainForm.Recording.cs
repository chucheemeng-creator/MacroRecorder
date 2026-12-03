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
    // 主視窗：熱鍵與錄製（鍵盤 / 滑鼠掛鉤）
    // ------------------------------------------------------------------

    public partial class MainForm
    {
        // ---------------- 熱鍵 ----------------

        const int HkRecord = 0, HkPlay = 1, HkStop = 2, HkPause = 3, HkStep = 4;

        void OnHotkey(int which)
        {
            if (modalDepth > 0) return;
            if (which == HkRecord)
            {
                if (!playing) ToggleRecording();
            }
            else if (which == HkPlay)
            {
                if (!recording && !playing) StartPlayback(cur);
            }
            else if (which == HkPause)
            {
                TogglePause();
            }
            else if (which == HkStep)
            {
                StepPlayback();
            }
            else
            {
                StopAll();
            }
        }

        // 從設定檔讀熱鍵；不合法就用預設值
        void LoadHotkeys()
        {
            Keys r = HotkeyOption("hkRecord", HotkeyUtil.DefaultRecord);
            Keys p = HotkeyOption("hkPlay", HotkeyUtil.DefaultPlay);
            Keys s = HotkeyOption("hkStop", HotkeyUtil.DefaultStop);
            Keys z = HotkeyOption("hkPause", HotkeyUtil.DefaultPause);
            Keys st = HotkeyOption("hkStep", HotkeyUtil.DefaultStep);
            Keys bp = HotkeyOption("hkBreak", HotkeyUtil.DefaultBreakpoint);
            if (HotkeyUtil.Validate(r, p, s, z, st, bp) != "")
            {
                // 舊設定檔沒有暫停 / 單步 / 中斷點鍵、或剛好和其他熱鍵衝突：先只換掉這三個
                z = HotkeyUtil.DefaultPause;
                st = HotkeyUtil.DefaultStep;
                bp = HotkeyUtil.DefaultBreakpoint;
                if (HotkeyUtil.Validate(r, p, s, z, st, bp) != "")
                {
                    r = HotkeyUtil.DefaultRecord;
                    p = HotkeyUtil.DefaultPlay;
                    s = HotkeyUtil.DefaultStop;
                }
            }
            hkRecord = r;
            hkPlay = p;
            hkStop = s;
            hkPause = z;
            hkStep = st;
            hkBreak = bp;
        }

        Keys HotkeyOption(string name, Keys fallback)
        {
            int v;
            if (int.TryParse(OptionText(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v != 0)
                return (Keys)v;
            return fallback;
        }

        void EditHotkeys()
        {
            if (recording || playing) return;
            using (HotkeyForm dlg = new HotkeyForm(hkRecord, hkPlay, hkStop, hkPause, hkStep, hkBreak))
            {
                capturingHotkeys = true;
                DialogResult r;
                try { r = ShowModal(dlg); }
                finally { capturingHotkeys = false; }
                if (r != DialogResult.OK) return;
                hkRecord = dlg.Record;
                hkPlay = dlg.Play;
                hkStop = dlg.Stop;
                hkPause = dlg.Pause;
                hkStep = dlg.StepKey;
                hkBreak = dlg.BreakKey;
            }
            SaveConfig();
            UpdateUi();
            SetStatus(L.Fmt("熱鍵已更新：錄製 {0}、播放 {1}、停止 {2}、暫停 {3}。", "Hotkeys updated: record {0}, play {1}, stop {2}, pause {3}.",
                HotkeyUtil.Text(hkRecord), HotkeyUtil.Text(hkPlay), HotkeyUtil.Text(hkStop), HotkeyUtil.Text(hkPause)));
        }

        // Ctrl+Alt+F1 ~ F12
        void OnSlotHotkey(int number)
        {
            if (modalDepth > 0 || recording) return;
            MacroSlot s = slots[number - 1];
            if (playing)
            {
                if (s == playSlot)
                {
                    // 再按一次同一個熱鍵 = 停止
                    if (player != null) player.Stop();
                    SetStatus(L.T("正在停止…", "Stopping…"));
                }
                else
                {
                    SetStatus(L.Fmt("{0} 正在播放，請先停止（{2} 或再按一次 {1}）。", "{0} is playing. Stop it first ({2}, or press {1} again).",
                        playSlot.Label(), playSlot.Hotkey(), HotkeyUtil.Text(hkStop)));
                }
                return;
            }
            if (s.IsEmpty)
            {
                SetStatus(L.Fmt("{0} 沒有巨集。", "{0} has no macro.", s.Hotkey()));
                return;
            }
            StartPlayback(s);
        }

        // ---------------- 錄製 ----------------

        void ToggleRecording()
        {
            if (recording) StopRecording();
            else StartRecording();
        }

        void StartRecording()
        {
            if (recording || playing) return;
            CancelAutoRun(null);

            recSnapshot = cur.Take(L.T("錄製", "Record"));
            recCleared = false;
            if (!cur.IsEmpty)
            {
                DialogResult r = Ask(
                    L.Fmt("{0} 目前已有 {1} 個動作。\n\n是 = 清除後重新錄製\n否 = 接在後面繼續錄製", "{0} already has {1} actions.\n\nYes = clear and record again\nNo = keep them and append", cur.Label(), cur.Events.Count),
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.Yes)
                {
                    recCleared = true;
                    cur.Events.Clear();
                    cur.Windows.Clear();
                    // 保留檔名：存檔時直接覆蓋原本的檔案
                    cur.Dirty = cur.File != "";
                }
            }

            recordMoves = chkMoves.Checked;
            recordRelative = chkRelative.Checked;
            recWinCache.Clear();
            recPendingPid.Clear();
            recDownKeys.Clear();
            hookReinstalls = 0;
            recElevWarned.Clear();
            elevCache.Clear();
            lastMouseHookTick = Environment.TickCount;
            lastCursor = Cursor.Position;

            msHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, Native.GetModuleHandle(null), 0);
            if (msHook == IntPtr.Zero)
            {
                if (recCleared) cur.PushUndo(recSnapshot);   // 已經清掉了，至少能復原
                recSnapshot = null;
                UpdateUi();
                Ask(L.T("無法安裝滑鼠掛鉤，錯誤碼 ", "Could not install the mouse hook. Error code ") + Marshal.GetLastWin32Error(), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            recSlot = cur;
            recStartCount = recSlot.Events.Count;
            list.SelectedIndices.Clear();
            recWatch.Reset();
            recWatch.Start();
            lastEventMs = 0;
            lastMoveMs = -100000;
            recStopping = false;
            recPaused = false;
            list.VirtualListSize = recSlot.Events.Count;      // 錄製中清單不顯示「（加到最後）」那一行
            recording = true;
            UpdateUi();
            SetStatus(recSlot.Label() + L.Fmt(" 錄製中…（按 {0} 停止、按 {1} 暫停）", " recording… ({0} to stop, {1} to pause)", HotkeyUtil.Text(hkRecord), HotkeyUtil.Text(hkPause)));

            MinimizeForWork();
        }

        bool recPaused;            // 錄製暫停中：不錄任何動作（輸入密碼之類不想錄下來的時候用，同一個暫停鍵）

        // 錄製中暫停 / 繼續。暫停時先把錄到一半按著的鍵和滑鼠鍵放開（錄進一個放開的動作），
        // 不然巨集裡那個鍵會一直按著；繼續時把暫停的時間從延遲裡扣掉
        void ToggleRecordPause()
        {
            if (!recording || recStopping) return;
            if (!recPaused)
            {
                foreach (int vk in new List<int>(recDownKeys))
                {
                    MacroEvent k = new MacroEvent();
                    k.Type = EventType.KeyUp;
                    k.Vk = vk;
                    k.Scan = (int)Native.MapVirtualKey((uint)vk, 0);
                    k.Flags = Native.IsExtendedKey((Keys)vk) ? EventFlag.ExtendedKey : 0;
                    AddEvent(k);
                }
                recDownKeys.Clear();
                Point cp = Cursor.Position;
                Native.POINT pt = new Native.POINT();
                pt.X = cp.X;
                pt.Y = cp.Y;
                if (!IsOverSelf(pt))
                {
                    if (Native.IsKeyDown(0x01)) AddMouseUp(EventType.LeftUp, pt);
                    if (Native.IsKeyDown(0x02)) AddMouseUp(EventType.RightUp, pt);
                    if (Native.IsKeyDown(0x04)) AddMouseUp(EventType.MiddleUp, pt);
                }
                recPaused = true;
            }
            else
            {
                recPaused = false;
                lastEventMs = recWatch.ElapsedMilliseconds;      // 暫停的時間不算進下一個動作的延遲
                lastMoveMs = -100000;
            }
            string msg = recPaused
                ? L.Fmt("{0} 錄製暫停中：現在做的事都不會錄下來。按 {1} 繼續錄製、按 {2} 停止。", "{0} recording paused: nothing you do is recorded. Press {1} to resume, {2} to stop.",
                    recSlot.Label(), HotkeyUtil.Text(hkPause), HotkeyUtil.Text(hkRecord))
                : L.Fmt("{0} 繼續錄製中…（按 {1} 暫停、按 {2} 停止）", "{0} recording again… ({1} to pause, {2} to stop)",
                    recSlot.Label(), HotkeyUtil.Text(hkPause), HotkeyUtil.Text(hkRecord));
            SetStatus(msg);
            // 視窗縮小或在系統匣時也看得到：右下角提示 + 系統匣圖示變橘色
            ShowPlayTip(3000, recPaused ? L.T("錄製暫停", "Recording paused") : L.T("繼續錄製", "Recording resumed"), msg, ToolTipIcon.Info, null);
            UpdateUi();
        }

        void AddMouseUp(EventType type, Native.POINT pt)
        {
            MacroEvent e = new MacroEvent();
            e.Type = type;
            e.X = pt.X;
            e.Y = pt.Y;
            if (recordRelative) AttachWindow(e, pt);
            AddEvent(e);
        }

        bool recStopping;          // 已經按了錄製 / 停止熱鍵、還沒處理完：不再收新動作（不然放開 Ctrl / Shift 的 KeyUp 會錄進去）

        void StopRecording()
        {
            if (!recording) return;
            recording = false;
            recPaused = false;
            recWatch.Stop();
            RemoveMouseHook();
            ResolvePendingWindows();
            // 用含 Ctrl / Shift 的熱鍵停止時，最後面會多錄到按下的 Ctrl / Shift
            HotkeyUtil.TrimTrailingModifierDowns(recSlot.Events, recStartCount);
            if (recSlot.Events.Count != recStartCount) recSlot.Dirty = true;
            if (recSnapshot != null && (recCleared || recSlot.Events.Count != recStartCount))
                recSlot.PushUndo(recSnapshot);
            recSnapshot = null;
            RestoreAfterWork();
            UpdateUi();
            if (cur.Events.Count > 0)
                list.EnsureVisible(cur.Events.Count - 1);
            string msg = L.Fmt("{0} 錄製完成，共 {1} 個動作，總長約 {2:0.0} 秒。按 {3} 播放，記得存檔。", "{0} recorded: {1} actions, about {2:0.0} s. Press {3} to play, and remember to save.",
                recSlot.Label(), recSlot.Events.Count, recSlot.TotalMs() / 1000.0, HotkeyUtil.Text(hkPlay));
            if (hookReinstalls > 0)
                msg += L.Fmt("　（錄製中滑鼠掛鉤失效、已自動重新安裝 {0} 次，請檢查是否有漏錄。）",
                    "  (The mouse hook stopped working and was reinstalled {0} times; check for missing actions.)", hookReinstalls);
            SetStatus(msg);
        }

        void RemoveMouseHook()
        {
            if (msHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(msHook);
                msHook = IntPtr.Zero;
            }
        }

        void AddEvent(MacroEvent e)
        {
            long now = recWatch.ElapsedMilliseconds;
            long d = now - lastEventMs;
            if (d < 0) d = 0;
            if (d > int.MaxValue) d = int.MaxValue;
            e.Delay = (int)d;
            lastEventMs = now;
            recSlot.Events.Add(e);
        }

        // 點在本程式視窗上的滑鼠動作（例如按「停止」按鈕）不要錄進去
        bool IsOverSelf(Native.POINT pt)
        {
            IntPtr h = Native.WindowFromPoint(pt);
            if (h == IntPtr.Zero) return false;
            return Native.GetAncestor(h, Native.GA_ROOT) == myHandle;
        }

        // 取得視窗編號：每個實際的視窗（視窗代碼）各有一個編號，
        // 所以兩個標題一樣的 Chrome 也會分開記錄
        // 在掛鉤裡呼叫，必須很快：不在這裡查程式名稱（可能要幾十毫秒），
        // 先記下 pid，由計時器在掛鉤外面補上
        int WindowIdFor(IntPtr root)
        {
            int id;
            if (recWinCache.TryGetValue(root, out id)) return id;

            string className = Native.GetClass(root);
            long hv = root.ToInt64();
            WindowRef match = null;
            int maxId = -1;
            foreach (WindowRef o in recSlot.Windows)
            {
                if (o.Id > maxId) maxId = o.Id;
                // 接著錄製時，同一個視窗沿用原本的編號
                if (match == null && o.Hwnd == hv && o.ClassName == className) match = o;
            }
            if (match == null)
            {
                match = new WindowRef();
                match.Id = maxId + 1;
                match.Process = "";
                match.ClassName = className;
                match.Title = MacroEvent.Clean(Native.GetTitle(root));
                match.Hwnd = hv;
                Native.RECT r = Native.GetNormalRect(root);
                match.Left = r.Left;
                match.Top = r.Top;
                match.Width = r.Right - r.Left;
                match.Height = r.Bottom - r.Top;
                recSlot.Windows.Add(match);
                recPendingPid[match.Id] = Native.GetPid(root);
            }
            recWinCache[root] = match.Id;
            return match.Id;
        }

        // 補上錄製中新視窗的程式名稱（在掛鉤外面做）
        void ResolvePendingWindows()
        {
            if (recPendingPid.Count == 0 || recSlot == null) return;
            foreach (KeyValuePair<int, uint> kv in recPendingPid)
            {
                WindowRef w = recSlot.FindWindowRef(kv.Key);
                if (w != null && w.Process == "") w.Process = Native.ProcessNameOf(kv.Value);
            }
            recPendingPid.Clear();
        }

        // 滑鼠一直在動，掛鉤卻超過 1 秒沒有收到通知：多半是被 Windows 移除了，重新安裝
        IntPtr WindowUnderCursor()
        {
            Point c = Cursor.Position;
            Native.POINT p = new Native.POINT();
            p.X = c.X;
            p.Y = c.Y;
            IntPtr h = Native.WindowFromPoint(p);
            return h == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(h, Native.GA_ROOT);
        }

        // 錄製時游標下或前景是系統管理員程式：Windows 不讓本程式收到送給它的按鍵和滑鼠，錄不到。
        // 每個程式提醒一次
        readonly HashSet<string> recElevWarned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void CheckRecordingTarget()
        {
            if (Native.SelfElevated) return;
            string n = ElevatedNameOf(WindowUnderCursor());
            if (n == "") n = ElevatedNameOf(Native.ForegroundWindow());
            if (n == "" || !recElevWarned.Add(n)) return;
            WarnUser(L.Fmt(
                "「{0}」可能是以系統管理員身分執行的：Windows 不讓按鍵精靈錄到在它上面的按鍵和滑鼠。請在按鍵精靈上按右鍵，選「以系統管理員身分執行」再錄製。",
                "\"{0}\" may be running as administrator: Windows does not let Macro Recorder record keys and clicks in it. Right-click Macro Recorder, choose \"Run as administrator\", and record again.",
                n), true);     // 安靜模式也跳：錄不到東西，使用者一定要知道
        }

        void CheckMouseHook()
        {
            Point c = Cursor.Position;
            if (c == lastCursor) return;
            lastCursor = c;
            if (unchecked(Environment.TickCount - lastMouseHookTick) <= 1000) return;
            // 游標在系統管理員程式上時本來就收不到通知，不是掛鉤壞了
            if (ElevatedNameOf(WindowUnderCursor()) != "")
            {
                lastMouseHookTick = Environment.TickCount;
                return;
            }
            IntPtr h = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, Native.GetModuleHandle(null), 0);
            if (h == IntPtr.Zero) return;
            if (msHook != IntPtr.Zero) Native.UnhookWindowsHookEx(msHook);
            msHook = h;
            hookReinstalls++;
            lastMouseHookTick = Environment.TickCount;
        }

        // 先裝新的再拆舊的；兩個呼叫之間不會處理訊息，所以不會重複收到同一個按鍵
        void RefreshKeyboardHook()
        {
            if (kbHook == IntPtr.Zero) return;
            IntPtr h = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, Native.GetModuleHandle(null), 0);
            if (h == IntPtr.Zero) return;
            Native.UnhookWindowsHookEx(kbHook);
            kbHook = h;
        }

        // 在巨集的視窗表裡找到（或新增）這個視窗，傳回編號
        static int EnsureWindowRef(MacroSlot slot, IntPtr root)
        {
            string process = Native.GetProcessName(root, null);
            string className = Native.GetClass(root);
            long hv = root.ToInt64();

            WindowRef match = null;
            int maxId = -1;
            foreach (WindowRef o in slot.Windows)
            {
                if (o.Id > maxId) maxId = o.Id;
                // 接著錄製時，同一個視窗沿用原本的編號
                if (match == null && o.Hwnd == hv && o.ClassName == className
                    && string.Equals(o.Process, process, StringComparison.OrdinalIgnoreCase))
                    match = o;
            }

            if (match == null)
            {
                match = new WindowRef();
                match.Id = maxId + 1;
                match.Process = process;
                match.ClassName = className;
                match.Title = MacroEvent.Clean(Native.GetTitle(root));
                match.Hwnd = hv;
                Native.RECT r = Native.GetNormalRect(root);
                match.Left = r.Left;
                match.Top = r.Top;
                match.Width = r.Right - r.Left;
                match.Height = r.Bottom - r.Top;
                slot.Windows.Add(match);
            }
            return match.Id;
        }

        void AttachWindow(MacroEvent e, Native.POINT pt)
        {
            IntPtr h = Native.WindowFromPoint(pt);
            if (h == IntPtr.Zero) return;
            IntPtr root = Native.GetAncestor(h, Native.GA_ROOT);
            if (root == IntPtr.Zero || root == myHandle) return;

            Native.POINT origin = new Native.POINT();
            if (!Native.ClientToScreen(root, ref origin)) return;

            e.Win = WindowIdFor(root);
            e.RelX = pt.X - origin.X;
            e.RelY = pt.Y - origin.Y;
        }

        IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    Native.KBDLLHOOKSTRUCT k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                    // 略過本程式播放時送出的按鍵
                    if (k.dwExtraInfo != Native.MagicExtraInfo)
                    {
                        int msg = wParam.ToInt32();
                        bool down = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                        bool up = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;
                        int vk = (int)k.vkCode;
                        Keys key = (Keys)vk;

                        // 熱鍵放開、或按住不放的自動重複：吃掉
                        if (up && heldHotkeys.Remove(vk)) return new IntPtr(1);
                        if (down && heldHotkeys.Contains(vk)) { heldStamp = Environment.TickCount; return new IntPtr(1); }

                        if (down && !capturingHotkeys)
                        {
                            bool ctrl = Native.IsKeyDown(Native.VK_CONTROL);
                            bool shift = Native.IsKeyDown(Native.VK_SHIFT);
                            bool alt = Native.IsKeyDown(Native.VK_MENU);

                            // Ctrl+Alt+F1~F12：播放對應的巨集（錄製中不攔截，照常錄進去）
                            if (!recording && key >= Keys.F1 && key <= Keys.F12 && ctrl && alt)
                            {
                                heldHotkeys.Add(vk);
                                heldStamp = Environment.TickCount;
                                int number = vk - (int)Keys.F1 + 1;
                                BeginInvoke(new MethodInvoker(delegate { OnSlotHotkey(number); }));
                                return new IntPtr(1);
                            }

                            // 錄製 / 播放熱鍵一直有效；停止鍵只在忙碌時攔截，平常照常給其他程式使用
                            int which = -1;
                            if (HotkeyUtil.Matches(hkRecord, vk, ctrl, shift, alt)) which = HkRecord;
                            else if (HotkeyUtil.Matches(hkPlay, vk, ctrl, shift, alt)) which = HkPlay;
                            else if (HotkeyUtil.Matches(hkStop, vk, ctrl, shift, alt)
                                     && (recording || playing || autoRunTimer != null)) which = HkStop;
                            else if (HotkeyUtil.Matches(hkPause, vk, ctrl, shift, alt) && (playing || recording)) which = HkPause;
                            else if (HotkeyUtil.Matches(hkStep, vk, ctrl, shift, alt) && playing) which = HkStep;
                            if (which >= 0)
                            {
                                heldHotkeys.Add(vk);
                                heldStamp = Environment.TickCount;
                                if (recording && (which == HkRecord || which == HkStop)) recStopping = true;
                                int w = which;
                                BeginInvoke(new MethodInvoker(delegate { OnHotkey(w); }));
                                return new IntPtr(1);
                            }
                        }

                        // 錄製開始前就按著的鍵，只會收到放開：不錄
                        if (recording && up && !recDownKeys.Remove(vk))
                            return Native.CallNextHookEx(kbHook, nCode, wParam, lParam);
                        if (recording && !recPaused && down) recDownKeys.Add(vk);

                        if (recording && !recStopping && !recPaused && (down || up))
                        {
                            MacroEvent e = new MacroEvent();
                            e.Type = down ? EventType.KeyDown : EventType.KeyUp;
                            e.Vk = vk;
                            e.Scan = (int)k.scanCode;
                            e.Flags = (k.flags & Native.LLKHF_EXTENDED) != 0 ? EventFlag.ExtendedKey : 0;
                            AddEvent(e);
                        }
                    }
                }
            }
            catch { }
            return Native.CallNextHookEx(kbHook, nCode, wParam, lParam);
        }

        IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            lastMouseHookTick = Environment.TickCount;
            try
            {
                if (nCode >= 0 && recording && !recStopping && !recPaused)
                {
                    Native.MSLLHOOKSTRUCT m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    if (m.dwExtraInfo != Native.MagicExtraInfo)
                    {
                        int msg = wParam.ToInt32();
                        int hi = (int)((m.mouseData >> 16) & 0xFFFF);
                        MacroEvent e = null;

                        if (msg == Native.WM_MOUSEMOVE)
                        {
                            if (recordMoves)
                            {
                                long now = recWatch.ElapsedMilliseconds;
                                if (now - lastMoveMs >= MoveThrottleMs)
                                {
                                    lastMoveMs = now;
                                    e = new MacroEvent();
                                    e.Type = EventType.MouseMove;
                                }
                            }
                        }
                        else if (!IsOverSelf(m.pt))
                        {
                            e = new MacroEvent();
                            switch (msg)
                            {
                                case Native.WM_LBUTTONDOWN: e.Type = EventType.LeftDown; break;
                                case Native.WM_LBUTTONUP: e.Type = EventType.LeftUp; break;
                                case Native.WM_RBUTTONDOWN: e.Type = EventType.RightDown; break;
                                case Native.WM_RBUTTONUP: e.Type = EventType.RightUp; break;
                                case Native.WM_MBUTTONDOWN: e.Type = EventType.MiddleDown; break;
                                case Native.WM_MBUTTONUP: e.Type = EventType.MiddleUp; break;
                                case Native.WM_XBUTTONDOWN: e.Type = EventType.XDown; e.Vk = hi; break;
                                case Native.WM_XBUTTONUP: e.Type = EventType.XUp; e.Vk = hi; break;
                                case Native.WM_MOUSEWHEEL: e.Type = EventType.Wheel; e.Data = (short)hi; break;
                                case Native.WM_MOUSEHWHEEL: e.Type = EventType.HWheel; e.Data = (short)hi; break;
                                default: e = null; break;
                            }
                        }

                        if (e != null)
                        {
                            e.X = m.pt.X;
                            e.Y = m.pt.Y;
                            if (recordRelative) AttachWindow(e, m.pt);
                            AddEvent(e);
                        }
                    }
                }
            }
            catch { }
            return Native.CallNextHookEx(msHook, nCode, wParam, lParam);
        }
    }
}
