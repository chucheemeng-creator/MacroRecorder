using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 框選畫面上的一塊範圍：先把畫面定格（截圖），蓋一層半透明的黑，
    // 用滑鼠拖曳框出範圍；Esc 或右鍵取消
    // ------------------------------------------------------------------

    internal class RegionPicker : Form
    {
        readonly Bitmap shot;          // 定格的畫面
        readonly Bitmap dim;           // 變暗的畫面（背景）
        readonly Rectangle virt;       // 所有螢幕合起來的範圍（螢幕座標）
        readonly string hint;
        Point start;
        Rectangle sel;                 // 目前框選的範圍（這個視窗的座標）
        bool dragging;

        public Rectangle Selected;     // 結果（螢幕座標）

        RegionPicker(Bitmap shot, Rectangle virt, string hint)
        {
            this.shot = shot;
            this.virt = virt;
            this.hint = hint;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            Bounds = virt;

            dim = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dim))
            {
                g.DrawImage(shot, 0, 0, shot.Width, shot.Height);      // 指定像素大小：DrawImageUnscaled 會按 DPI 縮放
                using (SolidBrush b = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
                    g.FillRectangle(b, 0, 0, dim.Width, dim.Height);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = virt;          // 有些系統第一次設定時會被調整，再設一次
            Activate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImage(dim, 0, 0, dim.Width, dim.Height);
            if (sel.Width > 0 && sel.Height > 0)
            {
                g.DrawImage(shot, sel, sel, GraphicsUnit.Pixel);
                using (Pen p = new Pen(Color.Red, 1))
                    g.DrawRectangle(p, sel.X, sel.Y, sel.Width - 1, sel.Height - 1);
                string size = sel.Width + " × " + sel.Height;
                DrawLabel(g, size, sel.X, sel.Bottom + 4 < Height - 20 ? sel.Bottom + 4 : sel.Y - 22);
            }
            // 說明文字放在主螢幕上方中間
            Rectangle prim = Screen.PrimaryScreen.Bounds;
            prim.Offset(-virt.X, -virt.Y);
            SizeF hs = g.MeasureString(hint, Font);
            DrawLabel(g, hint, prim.X + (int)((prim.Width - hs.Width) / 2), prim.Y + 20);
        }

        void DrawLabel(Graphics g, string text, int x, int y)
        {
            SizeF s = g.MeasureString(text, Font);
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(220, 255, 255, 225)))
                g.FillRectangle(bg, x, y, s.Width + 8, s.Height + 4);
            g.DrawRectangle(Pens.Gray, x, y, s.Width + 8, s.Height + 4);
            g.DrawString(text, Font, Brushes.Black, x + 4, y + 2);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                DialogResult = DialogResult.Cancel;
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            start = InShot(e.Location);
            SetSelection(new Rectangle(start, Size.Empty));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            Point at = InShot(e.Location);
            int x1 = Math.Min(start.X, at.X), y1 = Math.Min(start.Y, at.Y);
            int x2 = Math.Max(start.X, at.X), y2 = Math.Max(start.Y, at.Y);
            SetSelection(new Rectangle(x1, y1, x2 - x1 + 1, y2 - y1 + 1));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragging || e.Button != MouseButtons.Left) return;
            dragging = false;
            if (sel.Width < 4 || sel.Height < 4)
            {
                SetSelection(Rectangle.Empty);     // 太小（可能只是點一下）：重新框
                return;
            }
            Selected = new Rectangle(sel.X + virt.X, sel.Y + virt.Y, sel.Width, sel.Height);
            DialogResult = DialogResult.OK;
        }

        // 拖到截圖外面時停在邊上：超出 1 個像素，裁切圖片就會出錯
        Point InShot(Point p)
        {
            return new Point(Math.Max(0, Math.Min(shot.Width - 1, p.X)), Math.Max(0, Math.Min(shot.Height - 1, p.Y)));
        }

        void SetSelection(Rectangle r)
        {
            Rectangle old = sel;
            sel = r;
            Rectangle dirty = Rectangle.Union(old, r);
            dirty.Inflate(120, 30);      // 尺寸標籤比很窄的選取框寬
            Invalidate(dirty);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) dim.Dispose();
            base.Dispose(disposing);
        }

        static bool picking;

        // 框選一塊範圍。成功時 rect 是螢幕座標，shot 是當時整個畫面的截圖（呼叫的人要 Dispose），virtOrigin 是截圖左上角的螢幕座標
        public static bool Pick(Form dialog, string hint, out Rectangle rect, out Bitmap shot, out Point virtOrigin)
        {
            rect = Rectangle.Empty;
            shot = null;
            virtOrigin = Point.Empty;
            if (picking) return false;      // 下面的 DoEvents 可能又處理到同一顆按鈕
            picking = true;
            Form owner = dialog.Owner;
            PointPicker.Ghost(dialog, true);
            if (owner != null) PointPicker.Ghost(owner, true);
            try
            {
                Application.DoEvents();
                Thread.Sleep(250);                  // 等自己的視窗變透明、畫面重畫
                Rectangle v = ScreenGrab.VirtualScreen();
                Bitmap s = ScreenGrab.Capture(v.X, v.Y, v.Width, v.Height);
                if (s == null) return false;
                bool handedOver = false;
                try
                {
                    using (RegionPicker f = new RegionPicker(s, v, hint))
                    {
                        if (f.ShowDialog() != DialogResult.OK) return false;
                        rect = f.Selected;
                    }
                    shot = s;
                    virtOrigin = v.Location;
                    handedOver = true;           // 交給呼叫的人釋放
                    return true;
                }
                finally
                {
                    if (!handedOver) s.Dispose();   // 取消或發生錯誤：在這裡釋放
                }
            }
            finally
            {
                picking = false;
                if (owner != null && !owner.IsDisposed) PointPicker.Ghost(owner, false);
                if (!dialog.IsDisposed)
                {
                    PointPicker.Ghost(dialog, false);
                    dialog.Activate();
                }
            }
        }
    }
}
