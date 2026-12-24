using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MacroRecorder
{
    // ------------------------------------------------------------------
    // 找圖：在畫面的一塊範圍裡找一張小圖（樣本）
    //   樣本以 PNG 存在動作的 Text 欄位裡（不用另外帶圖片檔）：
    //   img:範圍寬,範圍高,相似度,點擊偏移X,點擊偏移Y,樣本寬,樣本高,旗標,DPI:base64（旗標 bit0 = 忽略底色；舊格式沒有旗標、DPI）
    //   其他縮放下截的圖接在後面：|DPI,寬,高,base64|DPI,寬,高,base64…（base64 裡不會有 | 和逗號）
    //   範圍和點擊偏移都是第一張（主要的圖）截圖時的單位
    //   範圍寬 / 高 = 0 表示整個視窗（Win >= 0）或整個螢幕（Win = -1）
    //   範圍左上角用動作原本的位置欄位：螢幕 X / Y，或視窗內 RelX / RelY
    // ------------------------------------------------------------------

    internal class ImageTemplate
    {
        public int W, H;
        public int[] Px;        // 0xRRGGBB，一列一列排

        // 上一次的比對計畫（等待圖片時每 0.1 秒找一次，條件一樣就不用重算）。
        // 整組一起換掉（一次指派），別的執行緒讀到的不會是一半新、一半舊
        internal PlanEntry PlanCache;

        internal class PlanEntry
        {
            public int[] Px;
            public int Hw, Sim;
            public bool Bg;
            public SearchPlan Plan;
        }

        public const int MaxSide = 300;     // 樣本最大 300 × 300 像素

        // ---------------- 文字模式（黑白比對） ----------------
        // 半透明背景上的文字：背景會透出後面的畫面，顏色一直變，逐色比對不穩定。
        // 改成先把圖和畫面都轉成黑白（比門檻亮 = 白、暗 = 黑）再比，只比「這裡是不是字」。
        // 樣本裡亮度接近門檻的像素（字的邊緣，混了背景色）標成 -1：不比

        public const int TextBand = 24;      // 門檻上下這個範圍內的像素算「邊緣」，不比
        public const int TextWhite = 0xFFFFFF;

        public static int Luma(int c)
        {
            return (((c >> 16) & 0xFF) * 77 + ((c >> 8) & 0xFF) * 150 + (c & 0xFF) * 29) >> 8;
        }

        // 門檻和黑白圖放在同一個物件裡一次指派：別的執行緒讀到的不會是「新門檻配舊圖」
        sealed class TextEntry
        {
            public int Thr;
            public ImageTemplate Tpl;
        }
        TextEntry textEntry;

        // 這張圖的黑白版本（同一個門檻只算一次）
        public ImageTemplate TextVersion(int thr)
        {
            TextEntry te = textEntry;
            if (te != null && te.Thr == thr) return te.Tpl;
            ImageTemplate c = new ImageTemplate();
            c.W = W;
            c.H = H;
            c.Px = new int[Px.Length];
            for (int i = 0; i < Px.Length; i++)
            {
                int l = Luma(Px[i]);
                c.Px[i] = Math.Abs(l - thr) < TextBand ? -1 : l >= thr ? TextWhite : 0;
            }
            te = new TextEntry();
            te.Thr = thr;
            te.Tpl = c;
            textEntry = te;
            return c;
        }

        // 自動門檻（Otsu）：讓「字」和「背景」兩群亮度分得最開的那一條；1～254
        public static int AutoThreshold(ImageTemplate t)
        {
            int[] hist = new int[256];
            foreach (int c in t.Px) hist[Luma(c)]++;
            long total = t.Px.Length, sumAll = 0;
            for (int i = 0; i < 256; i++) sumAll += (long)i * hist[i];
            long wB = 0, sumB = 0;
            double best = -1;
            int first = -1, last = -1;
            for (int i = 0; i < 255; i++)
            {
                wB += hist[i];
                if (wB == 0) continue;
                long wF = total - wB;
                if (wF == 0) break;
                sumB += (long)i * hist[i];
                double mB = (double)sumB / wB, mF = (double)(sumAll - sumB) / wF;
                double between = (double)wB * wF * (mB - mF) * (mB - mF);
                // 字和背景之間沒有其他亮度時，最大值是一整段平的：取中間，不能取最左端
                // （取最左端時，暗的那一群整片落在「邊緣不比」的範圍裡，樣本變成一片空白，到處都「找得到」）
                if (between > best) { best = between; first = last = i; }
                else if (between == best && i == last + 1) last = i;
            }
            int thr = first < 0 ? 128 : (first + last) / 2 + 1;
            return Math.Max(1, Math.Min(254, thr));
        }

        public static ImageTemplate FromBitmap(Bitmap b)
        {
            ImageTemplate t = new ImageTemplate();
            t.W = b.Width;
            t.H = b.Height;
            t.Px = ReadPixels(b);
            return t;
        }

        // 讀出點陣圖每個像素的顏色（0xRRGGBB）
        public static int[] ReadPixels(Bitmap b)
        {
            int[] px = new int[b.Width * b.Height];
            ReadPixelsInto(b, px);
            return px;
        }

        // 讀進呼叫的人準備好的陣列（長度至少 寬 × 高），重複使用同一個陣列就不用每次配置新的
        public static void ReadPixelsInto(Bitmap b, int[] px)
        {
            int w = b.Width, h = b.Height;
            Rectangle r = new Rectangle(0, 0, w, h);
            using (Bitmap c = b.PixelFormat == PixelFormat.Format32bppArgb || b.PixelFormat == PixelFormat.Format32bppRgb
                ? null : b.Clone(r, PixelFormat.Format32bppArgb))
            {
                Bitmap src = c ?? b;
                BitmapData d = src.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    // 一列一列直接複製進目標陣列，再去掉透明度
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), px, y * w, w);
                    int n = w * h;
                    for (int i = 0; i < n; i++) px[i] &= 0xFFFFFF;
                }
                finally
                {
                    src.UnlockBits(d);
                }
            }
        }

        public Bitmap ToBitmap()
        {
            Bitmap b = new Bitmap(W, H, PixelFormat.Format32bppArgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int[] row = new int[W];
                for (int y = 0; y < H; y++)
                {
                    for (int x = 0; x < W; x++)
                    {
                        int c = Px[y * W + x];
                        row[x] = unchecked((int)0xFF000000) | (c < 0 ? 0x808080 : c);     // 文字模式的「不比」顯示成灰色
                    }
                    Marshal.Copy(row, 0, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), W);
                }
            }
            finally
            {
                b.UnlockBits(d);
            }
            return b;
        }

        public string ToBase64()
        {
            using (Bitmap b = ToBitmap())
            using (MemoryStream ms = new MemoryStream())
            {
                b.Save(ms, ImageFormat.Png);
                return Convert.ToBase64String(ms.ToArray());
            }
        }

        // 格式不對傳回 null
        public static ImageTemplate FromBase64(string s)
        {
            try
            {
                byte[] data = Convert.FromBase64String(s);
                using (MemoryStream ms = new MemoryStream(data))
                using (Bitmap b = new Bitmap(ms))
                    return FromBitmap(b);
            }
            catch
            {
                return null;
            }
        }
    }

    // 某個縮放下截的一張圖
    internal class ImageVariant
    {
        public int Dpi, W, H;
        public bool IsPrimary;       // 主要的圖（範圍、點擊偏移用它截圖時的單位）

        // 圖片資料等真的需要時才從原文切出來（清單每次重畫都會解析說明文字）
        string raw;
        int start, length;
        string base64;
        public string Base64
        {
            get
            {
                if (base64 == null)
                {
                    base64 = raw != null ? raw.Substring(start, length) : "";
                    raw = null;
                }
                return base64;
            }
            set { base64 = value ?? ""; raw = null; }
        }

        public ImageVariant() { }

        public ImageVariant(int dpi, int w, int h, string b64)
        {
            Dpi = dpi; W = w; H = h; base64 = b64 ?? "";
        }

        internal static ImageVariant Lazy(int dpi, int w, int h, string raw, int start, int length)
        {
            ImageVariant v = new ImageVariant();
            v.Dpi = dpi; v.W = w; v.H = h;
            v.raw = raw; v.start = start; v.length = length;
            return v;
        }

        public ImageVariant Clone()
        {
            return new ImageVariant(Dpi, W, H, Base64);
        }
    }

    // 動作 Text 欄位裡的找圖設定
    internal class ImageSpec
    {
        public const string Prefix = "img:";

        public int RegionW, RegionH;      // 0 = 整個視窗 / 整個螢幕
        public int Similarity = 95;       // 至少幾 % 的像素要對得上
        public int ClickDX, ClickDY;      // 找圖點擊：點擊位置相對圖片中心的偏移
        public int TplW, TplH;            // 樣本大小（顯示用，不用解開圖片）
        public bool IgnoreBackground;     // 忽略底色：只比對圖示本身（底色會隨狀態改變時用）
        public int Dpi;                   // 截圖時那個螢幕的 DPI（96 = 縮放 100%、120 = 125%）；0 = 不知道（舊檔案）
        public int TextThreshold;         // 文字模式（黑白比對）的亮度門檻 1～254；0 = 不用（一般的逐色比對）

        // DPI 換成縮放百分比，例如 120 → 125
        public static int ScalePct(int dpi)
        {
            return (dpi * 100 + 48) / 96;
        }

        // 其他縮放下截的圖（主要的圖是 Dpi / TplW / TplH / Base64）
        public List<ImageVariant> Extra = new List<ImageVariant>();

        // 主要的圖 + 其他縮放的圖
        public List<ImageVariant> All()
        {
            List<ImageVariant> a = new List<ImageVariant>();
            a.Add(PrimaryVariant());
            a.AddRange(Extra);
            return a;
        }

        // 主要的圖（每次呼叫產生一個新的；圖片資料還沒切出來時也不會先切）
        public ImageVariant PrimaryVariant()
        {
            ImageVariant v = dataStart >= 0
                ? ImageVariant.Lazy(Dpi, TplW, TplH, raw, dataStart, dataEnd - dataStart)
                : new ImageVariant(Dpi, TplW, TplH, base64);
            v.IsPrimary = true;
            return v;
        }

        // 現在的縮放要用哪一張：有同一個縮放截的就用那張；沒有就用縮放最接近的（之後再縮放成現在的大小）；
        // 不知道現在的縮放、或都不知道截圖時的縮放：用主要的圖
        public ImageVariant Pick(int nowDpi)
        {
            ImageVariant p = PrimaryVariant();
            if (nowDpi <= 0) return p;
            if (Dpi == nowDpi) return p;
            foreach (ImageVariant v in Extra) if (v.Dpi == nowDpi) return v;
            ImageVariant best = Dpi > 0 ? p : null;
            double bestGap = Dpi > 0 ? Math.Abs(Math.Log((double)nowDpi / Dpi)) : double.MaxValue;
            foreach (ImageVariant v in Extra)
            {
                if (v.Dpi <= 0) continue;
                double gap = Math.Abs(Math.Log((double)nowDpi / v.Dpi));
                if (gap < bestGap) { best = v; bestGap = gap; }
            }
            return best ?? p;
        }

        // 截圖時和現在的縮放不同時的說明（播放時會自動把圖片縮放成現在的大小再找）；相同或不知道傳回 ""
        public string ScaleHint(int currentDpi)
        {
            return ScaleHint(Pick(currentDpi), currentDpi);
        }

        public static string ScaleHint(ImageVariant v, int currentDpi)
        {
            double f = ImageScale.Factor(v.Dpi, currentDpi);
            if (f == 1) return "";
            return L.Fmt("圖片是在顯示縮放 {0}% 時截的，現在這個螢幕是 {1}%：已自動把圖片{2}成 {3}×{4} 再找，相似度會比較低；找不到時請在這台電腦上加截一張 {1}% 用的圖片",
                "the image was captured at {0}% display scaling, but this screen is now at {1}%: the image was {2} to {3}×{4} automatically, so the similarity is lower; if it is not found, capture an extra image for {1}% on this computer",
                ScalePct(v.Dpi), ScalePct(currentDpi), f > 1 ? L.T("放大", "enlarged") : L.T("縮小", "shrunk"),
                ImageScale.Size(v.W, f), ImageScale.Size(v.H, f));
        }

        // 圖片資料：清單每次重畫都會讀說明文字，所以等真的需要時才從原文切出來
        string raw;
        int dataStart = -1, dataEnd = -1;
        string base64 = "";
        public string Base64
        {
            get
            {
                if (dataStart >= 0)
                {
                    base64 = raw.Substring(dataStart, dataEnd - dataStart);
                    dataStart = -1;
                    raw = null;
                }
                return base64;
            }
            set
            {
                base64 = value ?? "";
                dataStart = -1;
                raw = null;
            }
        }

        public static bool IsImageText(string text)
        {
            return text != null && text.StartsWith(Prefix, StringComparison.Ordinal);
        }

        // 格式不對傳回 null
        public static ImageSpec Parse(string text)
        {
            if (!IsImageText(text)) return null;
            int colon = text.IndexOf(':', Prefix.Length);
            if (colon < 0) return null;
            string[] p = text.Substring(Prefix.Length, colon - Prefix.Length).Split(',');
            if (p.Length < 7) return null;
            ImageSpec s = new ImageSpec();
            int[] v = new int[7];
            for (int i = 0; i < 7; i++)
                if (!int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i])) return null;
            s.RegionW = Math.Max(0, v[0]);
            s.RegionH = Math.Max(0, v[1]);
            s.Similarity = Math.Max(50, Math.Min(100, v[2]));
            s.ClickDX = v[3];
            s.ClickDY = v[4];
            s.TplW = v[5];
            s.TplH = v[6];
            int flags;
            if (p.Length >= 8 && int.TryParse(p[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out flags))
                s.IgnoreBackground = (flags & 1) != 0;
            int dpi;
            if (p.Length >= 9 && int.TryParse(p[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out dpi) && dpi >= 48 && dpi <= 960)
                s.Dpi = dpi;
            int thr;
            if (p.Length >= 10 && int.TryParse(p[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out thr) && thr >= 1 && thr <= 254)
                s.TextThreshold = thr;
            s.raw = text;
            s.dataStart = colon + 1;
            int bar = text.IndexOf('|', colon + 1);
            s.dataEnd = bar < 0 ? text.Length : bar;
            // 其他縮放的圖：|DPI,寬,高,base64
            while (bar >= 0)
            {
                int next = text.IndexOf('|', bar + 1);
                int end = next < 0 ? text.Length : next;
                int c1 = text.IndexOf(',', bar + 1), c2 = c1 < 0 ? -1 : text.IndexOf(',', c1 + 1), c3 = c2 < 0 ? -1 : text.IndexOf(',', c2 + 1);
                int vd, vw, vh;
                if (c3 > 0 && c3 < end
                    && int.TryParse(text.Substring(bar + 1, c1 - bar - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out vd)
                    && int.TryParse(text.Substring(c1 + 1, c2 - c1 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out vw)
                    && int.TryParse(text.Substring(c2 + 1, c3 - c2 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out vh)
                    && vd >= 48 && vd <= 960 && vw > 0 && vh > 0)
                    s.Extra.Add(ImageVariant.Lazy(vd, vw, vh, text, c3 + 1, end - c3 - 1));
                bar = next;
            }
            return s;
        }

        public string ToText()
        {
            return Prefix + string.Join(",", new string[] {
                RegionW.ToString(CultureInfo.InvariantCulture),
                RegionH.ToString(CultureInfo.InvariantCulture),
                Similarity.ToString(CultureInfo.InvariantCulture),
                ClickDX.ToString(CultureInfo.InvariantCulture),
                ClickDY.ToString(CultureInfo.InvariantCulture),
                TplW.ToString(CultureInfo.InvariantCulture),
                TplH.ToString(CultureInfo.InvariantCulture),
                IgnoreBackground ? "1" : "0",
                Dpi.ToString(CultureInfo.InvariantCulture)
            }) + (TextThreshold > 0 ? "," + TextThreshold.ToString(CultureInfo.InvariantCulture) : "")
              + ":" + Base64 + ExtraText();
        }

        string ExtraText()
        {
            if (Extra.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            foreach (ImageVariant v in Extra)
                sb.Append('|').Append(v.Dpi.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(v.W.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(v.H.ToString(CultureInfo.InvariantCulture)).Append(',').Append(v.Base64);
            return sb.ToString();
        }

        // 例如「22×22」；有其他縮放的圖時「22×22（另有 150%）」
        public string SizeText()
        {
            string t = TplW + "×" + TplH;
            if (Extra.Count == 0) return t;
            List<string> pcts = new List<string>();
            foreach (ImageVariant v in Extra) pcts.Add(ScalePct(v.Dpi) + "%");
            return t + L.Fmt("（另有 {0}）", " (also {0})", string.Join(L.T("、", ", "), pcts.ToArray()));
        }
    }

    // ------------------------------------------------------------------
    // 截圖時和現在的顯示縮放不同（例如在 100% 的電腦截圖，帶到 150% 的電腦播放）：
    // 畫面上的圖示變大了，原本的圖片一個像素一個像素比對一定找不到。
    // 這時把圖片縮放成現在的大小，搜尋範圍（視窗內的位置和大小）也照比例換算
    // ------------------------------------------------------------------
    internal static class ImageScale
    {
        public const int Pad = 2;      // 換算後的範圍四周多留幾個像素（四捨五入的誤差）

        // 比例 = 現在的 DPI ÷ 截圖時的 DPI；不知道或相同傳回 1
        public static double Factor(int capturedDpi, int nowDpi)
        {
            if (capturedDpi <= 0 || nowDpi <= 0 || capturedDpi == nowDpi) return 1;
            return (double)nowDpi / capturedDpi;
        }

        public static int Size(int v, double f)
        {
            return Math.Max(1, (int)Math.Round(v * f));
        }

        public static int Pos(int v, double f)
        {
            return (int)Math.Round(v * f);
        }

        // 搜尋範圍換算：rel = 範圍（截圖時的單位）；scalePos = 位置也要換算（以視窗為基準時；
        // 螢幕座標的位置和縮放沒有固定關係，只換算大小）；origin = 視窗工作區左上角（scalePos 時）
        public static Rectangle Region(Point origin, Rectangle rel, double f, bool scalePos)
        {
            if (f == 1) return new Rectangle(origin.X + rel.X, origin.Y + rel.Y, rel.Width, rel.Height);
            int x = scalePos ? origin.X + Pos(rel.X, f) : origin.X + rel.X;
            int y = scalePos ? origin.Y + Pos(rel.Y, f) : origin.Y + rel.Y;
            return new Rectangle(x - Pad, y - Pad, Size(rel.Width, f) + Pad * 2, Size(rel.Height, f) + Pad * 2);
        }

        // 把圖片縮放 f 倍：放大用雙線性內插（和 Windows 放大舊程式畫面的效果接近），縮小用區域平均
        public static ImageTemplate Resize(ImageTemplate t, double f)
        {
            if (f == 1) return t;
            int w = Size(t.W, f), h = Size(t.H, f);
            ImageTemplate r = new ImageTemplate();
            r.W = w;
            r.H = h;
            r.Px = new int[w * h];
            double sx = (double)t.W / w, sy = (double)t.H / h;     // 新圖一個像素對應原圖多少
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    r.Px[y * w + x] = f > 1 ? Bilinear(t, (x + 0.5) * sx - 0.5, (y + 0.5) * sy - 0.5)
                                            : AreaAverage(t, x * sx, y * sy, (x + 1) * sx, (y + 1) * sy);
            return r;
        }

        static int Bilinear(ImageTemplate t, double fx, double fy)
        {
            fx = Math.Max(0, Math.Min(t.W - 1, fx));
            fy = Math.Max(0, Math.Min(t.H - 1, fy));
            int x0 = (int)fx, y0 = (int)fy;
            int x1 = Math.Min(x0 + 1, t.W - 1), y1 = Math.Min(y0 + 1, t.H - 1);
            double ax = fx - x0, ay = fy - y0;
            int c00 = t.Px[y0 * t.W + x0], c10 = t.Px[y0 * t.W + x1], c01 = t.Px[y1 * t.W + x0], c11 = t.Px[y1 * t.W + x1];
            int result = 0;
            for (int shift = 16; shift >= 0; shift -= 8)
            {
                double v = ((c00 >> shift) & 255) * (1 - ax) * (1 - ay) + ((c10 >> shift) & 255) * ax * (1 - ay)
                         + ((c01 >> shift) & 255) * (1 - ax) * ay + ((c11 >> shift) & 255) * ax * ay;
                result |= Math.Max(0, Math.Min(255, (int)Math.Round(v))) << shift;
            }
            return result;
        }

        // 原圖 (x0, y0)～(x1, y1) 這一塊（可以是小數）的平均顏色
        static int AreaAverage(ImageTemplate t, double x0, double y0, double x1, double y1)
        {
            double r = 0, g = 0, b = 0, total = 0;
            for (int y = (int)Math.Floor(y0); y < Math.Min(t.H, (int)Math.Ceiling(y1)); y++)
            {
                double wy = Math.Min(y + 1, y1) - Math.Max(y, y0);
                if (wy <= 0) continue;
                for (int x = (int)Math.Floor(x0); x < Math.Min(t.W, (int)Math.Ceiling(x1)); x++)
                {
                    double wx = Math.Min(x + 1, x1) - Math.Max(x, x0);
                    if (wx <= 0) continue;
                    double wgt = wx * wy;
                    int c = t.Px[y * t.W + x];
                    r += ((c >> 16) & 255) * wgt;
                    g += ((c >> 8) & 255) * wgt;
                    b += (c & 255) * wgt;
                    total += wgt;
                }
            }
            if (total <= 0) return 0;
            return ((int)Math.Round(r / total) << 16) | ((int)Math.Round(g / total) << 8) | (int)Math.Round(b / total);
        }
    }

    // 截取螢幕畫面（只在 Windows 上播放、截圖時用）
    internal static class ScreenGrab
    {
        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr h, out Native.RECT r);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(Native.POINT pt, uint flags);

        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        // (x, y) 所在螢幕的 DPI（96 = 縮放 100%）；讀不到傳回 0
        public static int DpiAt(int x, int y)
        {
            try
            {
                Native.POINT p = new Native.POINT();
                p.X = x;
                p.Y = y;
                IntPtr mon = MonitorFromPoint(p, 2 /* MONITOR_DEFAULTTONEAREST */);
                uint dx, dy;
                if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out dx, out dy) == 0 && dx > 0) return (int)dx;
            }
            catch { }
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return (int)Math.Round(g.DpiX);
            }
            catch
            {
                return 0;
            }
        }

        // 失敗（例如鎖定畫面、UAC 提示時）傳回 null
        public static Bitmap Capture(int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return null;
            Bitmap b = null;
            try
            {
                b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(b))
                    g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                return b;
            }
            catch
            {
                if (b != null) b.Dispose();
                return null;
            }
        }

        public static int[] CapturePixels(int x, int y, int w, int h)
        {
            using (Bitmap b = Capture(x, y, w, h))
                return b == null ? null : ImageTemplate.ReadPixels(b);
        }

        public static Rectangle VirtualScreen()
        {
            return SystemInformation.VirtualScreen;
        }

        public static bool ClientSize(IntPtr h, out int w, out int hh)
        {
            Native.RECT r;
            w = hh = 0;
            if (h == IntPtr.Zero || !GetClientRect(h, out r)) return false;
            w = r.Right - r.Left;
            hh = r.Bottom - r.Top;
            return w > 0 && hh > 0;
        }
    }

    // 比對用的樣本資料：要比的像素（忽略底色時跳過底色）與先比的特色點
    internal class SearchPlan
    {
        public int Count;          // 要比的像素數
        public int[] Off;          // 每個像素在畫面陣列裡的相對位置（dy * 畫面寬 + dx）
        public int[] Col;          // 每個像素的顏色
        public int SampleCount;
        public int[] SampleOff, SampleCol;
        public int MaxMiss;        // 最多可以有幾個像素對不上
    }

    // 重複使用的截圖緩衝區：播放中每 0.1 秒找一次圖，範圍大小沒變就沿用同一張點陣圖與陣列，
    // 不會每次都配置幾 MB 的新記憶體（大型物件要等完整回收才清得掉，會讓記憶體忽高忽低）。
    // 注意：傳回的陣列下次截圖會被覆蓋
    internal class ScreenBuffer : IDisposable
    {
        Bitmap bmp;
        int[] px;

        public int[] Capture(int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return null;
            try
            {
                if (bmp == null || bmp.Width != w || bmp.Height != h)
                {
                    Dispose();
                    bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    px = new int[w * h];
                }
                using (Graphics g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                ImageTemplate.ReadPixelsInto(bmp, px);
                return px;
            }
            catch
            {
                Dispose();       // 配置到一半失敗時不要留下半套的緩衝區
                return null;     // 例如鎖定畫面、UAC 提示時截不到
            }
        }

        public void Dispose()
        {
            if (bmp != null) bmp.Dispose();
            bmp = null;
            px = null;
        }
    }

    internal static class ImageSearch
    {
        // 文字模式：畫面轉成黑白（放進 buf，大小不夠才重新配置；傳回的陣列下次會被覆蓋）
        public static int[] ToText(int[] hay, int len, int thr, ref int[] buf)
        {
            if (buf == null || buf.Length < len) buf = new int[len];
            for (int i = 0; i < len; i++) buf[i] = ImageTemplate.Luma(hay[i]) >= thr ? ImageTemplate.TextWhite : 0;
            return buf;
        }

        // 找圖前的準備：文字模式時把畫面和圖都換成黑白，容差變 0、不用忽略底色
        public static void ForText(int thr, ref int[] hay, int len, ref ImageTemplate t, ref int tol, ref bool ignoreBg, ref int[] buf)
        {
            if (thr <= 0 || hay == null || t == null) return;
            hay = ToText(hay, len, thr, ref buf);
            t = t.TextVersion(thr);
            tol = 0;
            ignoreBg = false;
        }

        public const int BackgroundRange = 32;   // 忽略底色：跟主要底色相差 32 以內的像素都不比

        static int Dist(int a, int b)
        {
            int dr = Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF));
            int dg = Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF));
            int db = Math.Abs((a & 0xFF) - (b & 0xFF));
            return Math.Max(dr, Math.Max(dg, db));
        }

        // 樣本主要的底色：每個顏色取高 4 位元分組，最多的那一組
        public static int DominantColor(ImageTemplate t)
        {
            Dictionary<int, int> count = new Dictionary<int, int>();
            int mode = t.Px[0] < 0 ? 0 : t.Px[0], best = 0;
            for (int i = 0; i < t.Px.Length; i++)
            {
                if (t.Px[i] < 0) continue;          // 文字模式的「不比」
                int q = t.Px[i] & 0xF0F0F0;
                int c;
                count.TryGetValue(q, out c);
                count[q] = ++c;
                if (c > best) { best = c; mode = t.Px[i]; }
            }
            return mode;
        }

        // 建立比對計畫。ignoreBg：不比跟主要底色相近的像素（剩下太少時就全部都比）
        public static SearchPlan Plan(ImageTemplate t, int hw, int similarity, bool ignoreBg)
        {
            // 同一個樣本、同樣的畫面寬度、相似度、忽略底色：沿用上一次的計畫
            ImageTemplate.PlanEntry c = t.PlanCache;
            if (c != null && c.Px == t.Px && c.Hw == hw && c.Sim == similarity && c.Bg == ignoreBg)
                return c.Plan;
            ImageTemplate.PlanEntry n = new ImageTemplate.PlanEntry();
            n.Px = t.Px;
            n.Hw = hw;
            n.Sim = similarity;
            n.Bg = ignoreBg;
            n.Plan = MakePlan(t, hw, similarity, ignoreBg);
            t.PlanCache = n;
            return n.Plan;
        }

        static SearchPlan MakePlan(ImageTemplate t, int hw, int similarity, bool ignoreBg)
        {
            int tw = t.W, th = t.H;
            int[] tp = t.Px;
            int mode = DominantColor(t);
            bool[] use = new bool[tp.Length];
            int n = 0;
            for (int i = 0; i < tp.Length; i++)
            {
                use[i] = tp[i] >= 0 && (!ignoreBg || Dist(tp[i], mode) > BackgroundRange);     // 負數 = 文字模式的邊緣，不比
                if (use[i]) n++;
            }
            if (n < 8)
            {
                n = 0;
                for (int i = 0; i < tp.Length; i++) { use[i] = tp[i] >= 0; if (use[i]) n++; }
            }
            if (n == 0)
            {
                // 整張都是「不比」：沒有東西可以比對，當作找不到（不能把 -1 當成純白拿去比）
                SearchPlan none = new SearchPlan();
                none.Off = new int[0]; none.Col = new int[0];
                none.SampleOff = new int[0]; none.SampleCol = new int[0];
                return none;
            }

            SearchPlan p = new SearchPlan();
            p.Count = n;
            p.Off = new int[n];
            p.Col = new int[n];
            int k = 0;
            for (int y = 0; y < th; y++)
                for (int x = 0; x < tw; x++)
                {
                    int i = y * tw + x;
                    if (!use[i]) continue;
                    p.Off[k] = y * hw + x;
                    p.Col[k] = tp[i];
                    k++;
                }
            p.MaxMiss = (int)Math.Floor(n * (100 - Math.Max(50, Math.Min(100, similarity))) / 100.0);

            // 先比的點：樣本切成 4×4 格，每格取離底色最遠（而且要比）的像素，再挑最遠的 9 個；
            // 大部分位置第一、二點就不符合，很快跳過，不會因為底色一樣而每個位置都要完整比對
            List<int> picks = new List<int>();
            List<int> score = new List<int>();
            for (int gy = 0; gy < 4; gy++)
                for (int gx = 0; gx < 4; gx++)
                {
                    int x0 = gx * tw / 4, x1 = Math.Max(x0 + 1, (gx + 1) * tw / 4);
                    int y0 = gy * th / 4, y1 = Math.Max(y0 + 1, (gy + 1) * th / 4);
                    int bi = -1, bd = -1;
                    for (int y = y0; y < y1 && y < th; y++)
                        for (int x = x0; x < x1 && x < tw; x++)
                        {
                            int i = y * tw + x;
                            if (!use[i]) continue;
                            int d = Dist(tp[i], mode);
                            if (d > bd) { bd = d; bi = i; }
                        }
                    if (bi >= 0 && !picks.Contains(bi)) { picks.Add(bi); score.Add(bd); }
                }
            int[] order = new int[picks.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, delegate(int a, int b) { return score[b].CompareTo(score[a]); });
            List<int> chosen = new List<int>();
            foreach (int i in order)
            {
                if (chosen.Count >= 9) break;
                if (score[i] > 0) chosen.Add(picks[i]);
            }
            // 單一顏色的樣本（或特色點不夠）：補上分散的位置
            int[][] spread = {
                new int[] { tw / 2, th / 2 }, new int[] { 0, 0 }, new int[] { tw - 1, th - 1 },
                new int[] { tw - 1, 0 }, new int[] { 0, th - 1 }, new int[] { tw / 4, th / 4 }, new int[] { tw * 3 / 4, th * 3 / 4 } };
            foreach (int[] c in spread)
            {
                if (chosen.Count >= 9) break;
                int idx = c[1] * tw + c[0];
                if (use[idx] && !chosen.Contains(idx)) chosen.Add(idx);
            }
            if (chosen.Count == 0)
            {
                // 一個都沒挑到：用第一個要比的像素（不能用 0：文字模式的「不比」是 -1，會被當成純白）
                int first = 0;
                for (int fi = 0; fi < use.Length; fi++) if (use[fi]) { first = fi; break; }
                chosen.Add(first);
            }
            p.SampleCount = chosen.Count;
            p.SampleOff = new int[chosen.Count];
            p.SampleCol = new int[chosen.Count];
            for (int i = 0; i < chosen.Count; i++)
            {
                p.SampleOff[i] = (chosen[i] / tw) * hw + chosen[i] % tw;
                p.SampleCol[i] = tp[chosen[i]];
            }
            return p;
        }

        static bool Close(int a, int b, int tol)
        {
            int dr = ((a >> 16) & 0xFF) - ((b >> 16) & 0xFF);
            int dg = ((a >> 8) & 0xFF) - ((b >> 8) & 0xFF);
            int db = (a & 0xFF) - (b & 0xFF);
            return dr <= tol && dr >= -tol && dg <= tol && dg >= -tol && db <= tol && db >= -tol;
        }

        // 數 origin 位置對不上的像素，超過 limit 就停（傳回 limit + 1）
        static int Mismatch(int[] hay, SearchPlan p, int tol, int origin, int limit)
        {
            int miss = 0;
            int[] off = p.Off, col = p.Col;
            for (int k = 0; k < p.Count; k++)
            {
                int a = hay[origin + off[k]], b = col[k];
                int dr = ((a >> 16) & 0xFF) - ((b >> 16) & 0xFF);
                int dg = ((a >> 8) & 0xFF) - ((b >> 8) & 0xFF);
                int db = (a & 0xFF) - (b & 0xFF);
                if (dr > tol || dr < -tol || dg > tol || dg < -tol || db > tol || db < -tol)
                    if (++miss > limit) return limit + 1;
            }
            return miss;
        }

        public static bool Find(int[] hay, int hw, int hh, ImageTemplate t, int tol, int similarity, out int fx, out int fy)
        {
            return Find(hay, hw, hh, t, tol, similarity, false, out fx, out fy);
        }

        // 在 hay（寬 hw、高 hh）裡找 t；容差：紅綠藍各差多少以內算同色；相似度：至少幾 % 像素要對得上；
        // ignoreBg：不比圖示的底色。從上到下、從左到右，傳回第一個符合的位置（樣本左上角）
        public static bool Find(int[] hay, int hw, int hh, ImageTemplate t, int tol, int similarity, bool ignoreBg, out int fx, out int fy)
        {
            return Find(hay, hw, hh, t, tol, similarity, ignoreBg, null, out fx, out fy);
        }

        // cancel：每掃 8 列、每列每 64 個位置問一次要不要中止（播放中按了停止；範圍很寬、圖片很大時一列也要很久）；中止就當作找不到
        public static bool Find(int[] hay, int hw, int hh, ImageTemplate t, int tol, int similarity, bool ignoreBg, Func<bool> cancel, out int fx, out int fy)
        {
            fx = fy = -1;
            if (hay == null || t == null || t.Px == null) return false;
            int tw = t.W, th = t.H;
            if (tw <= 0 || th <= 0 || tw > hw || th > hh || hay.Length < hw * hh) return false;
            SearchPlan p = Plan(t, hw, similarity, ignoreBg);
            if (p.Count == 0) return false;
            int sn = p.SampleCount;
            int[] sOff = p.SampleOff, sCol = p.SampleCol;
            // 先比的點是最有特色的幾個點：相似度設得低時，允許不合的點數也要跟著放寬（以前最多只允許 1/3，相似度低於 67% 時反而更嚴）
            int simAllow = (sn * (100 - Math.Max(50, Math.Min(100, similarity))) + 99) / 100;
            int sampleAllow = Math.Min(p.MaxMiss, Math.Max(sn / 3, simAllow));

            for (int y = 0; y + th <= hh; y++)
            {
                if (cancel != null && (y & 7) == 0 && cancel()) return false;
                int rowBase = y * hw;
                for (int x = 0; x + tw <= hw; x++)
                {
                    if (cancel != null && (x & 63) == 63 && cancel()) return false;
                    int origin = rowBase + x;
                    int miss = 0;
                    bool skip = false;
                    for (int i = 0; i < sn; i++)
                    {
                        if (!Close(hay[origin + sOff[i]], sCol[i], tol) && ++miss > sampleAllow) { skip = true; break; }
                    }
                    if (skip) continue;
                    miss = Mismatch(hay, p, tol, origin, p.MaxMiss);
                    if (miss > p.MaxMiss) continue;
                    fx = x;
                    fy = y;
                    // 相似度不是 100% 時，偏幾個像素的位置也可能算符合（從上往下找會先碰到）：
                    // 在附近（一個圖片大小以內）找對不上的像素最少的位置
                    if (miss > 0) Refine(hay, hw, hh, t, p, tol, miss, ref fx, ref fy);
                    return true;
                }
            }
            return false;
        }

        static void Refine(int[] hay, int hw, int hh, ImageTemplate t, SearchPlan p, int tol, int bestMiss, ref int fx, ref int fy)
        {
            int x0 = Math.Max(0, fx - t.W), x1 = Math.Min(hw - t.W, fx + t.W);
            int y0 = fy, y1 = Math.Min(hh - t.H, fy + t.H);
            int bx = fx, by = fy;
            for (int y = y0; y <= y1 && bestMiss > 0; y++)
                for (int x = x0; x <= x1 && bestMiss > 0; x++)
                {
                    if (x == fx && y == fy) continue;
                    int m = Mismatch(hay, p, tol, y * hw + x, bestMiss - 1);
                    if (m < bestMiss) { bestMiss = m; bx = x; by = y; }
                }
            fx = bx;
            fy = by;
        }

        // (x, y) 位置的相似度（%）
        public static int SimilarityAt(int[] hay, int hw, ImageTemplate t, int tol, bool ignoreBg, int x, int y)
        {
            SearchPlan p = Plan(t, hw, 100, ignoreBg);
            if (p.Count == 0) return 0;
            int m = Mismatch(hay, p, tol, y * hw + x, p.Count);
            return (int)Math.Floor(100.0 * (p.Count - m) / p.Count);
        }

        // 找不到時查原因：整個範圍裡最接近的位置與相似度（%）。比較慢，只在找不到時用一次
        public static int BestMatch(int[] hay, int hw, int hh, ImageTemplate t, int tol, bool ignoreBg, out int bx, out int by)
        {
            return BestMatch(hay, hw, hh, t, tol, ignoreBg, null, out bx, out by);
        }

        public static int BestMatch(int[] hay, int hw, int hh, ImageTemplate t, int tol, bool ignoreBg, Func<bool> cancel, out int bx, out int by)
        {
            bx = by = -1;
            if (hay == null || t == null || t.Px == null || t.W <= 0 || t.H <= 0 || t.W > hw || t.H > hh || hay.Length < hw * hh) return 0;
            SearchPlan p = Plan(t, hw, 100, ignoreBg);
            if (p.Count == 0) { bx = 0; by = 0; return 0; }
            int best = p.Count;          // 最少對不上幾個
            for (int y = 0; y + t.H <= hh && best > 0; y++)
            {
                if (cancel != null && (y & 7) == 0 && cancel()) break;
                for (int x = 0; x + t.W <= hw && best > 0; x++)
                {
                    if (cancel != null && (x & 63) == 63 && cancel()) { y = hh; break; }
                    int m = Mismatch(hay, p, tol, y * hw + x, best - 1);
                    if (m < best) { best = m; bx = x; by = y; }
                }
            }
            if (bx < 0) { bx = 0; by = 0; }
            return (int)Math.Floor(100.0 * (p.Count - best) / p.Count);
        }
    }
}
