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
    // 抓取位置（可同時讀顏色）：移到目標按 Ctrl，Esc 取消
    // ------------------------------------------------------------------

    internal class PointPicker
    {
        public delegate void PickedHandler(Native.POINT pt, IntPtr root, int rgb);   // rgb：視窗還透明時讀到的顏色；沒讀顏色或讀不到 = -1

        readonly Form dialog;
        readonly bool withColor;
        readonly PickedHandler onPicked;
        System.Windows.Forms.Timer timer;
        PickTip tip;
        bool ctrlWasDown, escWasDown;
        Dictionary<uint, string> pidNames = new Dictionary<uint, string>();
        readonly uint myPid = (uint)Process.GetCurrentProcess().Id;

        public bool Active;

        public PointPicker(Form dialog, bool withColor, PickedHandler onPicked)
        {
            this.dialog = dialog;
            this.withColor = withColor;
            this.onPicked = onPicked;
        }

        public void Start()
        {
            if (Active) return;
            Active = true;
            ctrlWasDown = Native.IsKeyDown(Native.VK_CONTROL);
            escWasDown = Native.IsKeyDown(Native.VK_ESCAPE);
            Ghost(dialog, true);
            if (dialog.Owner != null) Ghost(dialog.Owner, true);
            tip = new PickTip();
            tip.Show();
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 30;
            timer.Tick += Tick;
            timer.Start();
        }

        public void Stop()
        {
            if (!Active) return;
            Active = false;
            timer.Stop();
            timer.Dispose();
            timer = null;
            tip.Close();
            tip.Dispose();
            tip = null;
            if (dialog.Owner != null) Ghost(dialog.Owner, false);
            Ghost(dialog, false);
            dialog.Activate();
        }

        // 讓視窗暫時透明、滑鼠可穿透，才看得到、讀得到後面的畫面
        public static void Ghost(Form f, bool on)
        {
            if (on)
            {
                f.Opacity = 0;
                Native.SetClickThrough(f.Handle, true);
            }
            else
            {
                Native.SetClickThrough(f.Handle, false);
                f.Opacity = 1;
            }
        }

        public static IntPtr WindowAt(Native.POINT pt, uint excludePid)
        {
            IntPtr h = Native.WindowFromPoint(pt);
            IntPtr root = h == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(h, Native.GA_ROOT);
            if (root != IntPtr.Zero && Native.GetPid(root) != excludePid) return root;
            return Native.TopWindowAt(pt, excludePid);
        }

        public static string Describe(IntPtr root, Dictionary<uint, string> pidNames)
        {
            if (root == IntPtr.Zero) return L.T("（桌面）", "(desktop)");
            string title = Native.GetTitle(root);
            if (title.Length > 40) title = title.Substring(0, 40) + "…";
            return Native.GetProcessName(root, pidNames) + (title != "" ? L.T("「", " \"") + title + L.T("」", "\"") : "");
        }

        void Tick(object sender, EventArgs e)
        {
            Point c = Cursor.Position;
            Native.POINT pt = new Native.POINT();
            pt.X = c.X;
            pt.Y = c.Y;
            IntPtr root = WindowAt(pt, myPid);

            string text = L.Fmt("移到目標位置後按 Ctrl；Esc 取消\n螢幕 ({0}, {1})\n{2}", "Move to the target and press Ctrl; Esc cancels\nScreen ({0}, {1})\n{2}",
                pt.X, pt.Y, Describe(root, pidNames));
            int rgb = -1;
            if (withColor)
            {
                rgb = Native.GetScreenColor(pt.X, pt.Y);
                text += L.T("\n顏色 ", "\nColor ") + (rgb >= 0 ? MacroEvent.ColorText(rgb) : L.T("（讀不到）", "(unreadable)"));
                tip.SetText(text);
                tip.SetColor(rgb);
            }
            else
            {
                tip.SetText(text);
            }
            tip.FollowCursor(c);

            bool ctrl = Native.IsKeyDown(Native.VK_CONTROL);
            bool esc = Native.IsKeyDown(Native.VK_ESCAPE);
            if (esc && !escWasDown)
            {
                Stop();
                return;
            }
            if (ctrl && !ctrlWasDown)
            {
                Stop();
                onPicked(pt, root, rgb);
                return;
            }
            ctrlWasDown = ctrl;
            escWasDown = esc;
        }
    }
}
