using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace Leafline.Core
{
    /// <summary>Takes writing out of a part of a picture and puts nearby paper in its place.</summary>
    internal static class ImageHealer
    {
        /// <summary>False when the part shows nothing that stands out.</summary>
        /// <param name="word">Size of the whole word in pixels; larger than the part when a scan is cut into strips.</param>
        public static unsafe bool Remove(Bitmap b, Rectangle part, SizeF word)
        {
            if (part.Width < 1 || part.Height < 1) return false;
            // Look a little further than the word itself, so that paper is the larger class even under heavy type.
            int m = Math.Max(3, (int)(word.Height / 3)); var area = Rectangle.Intersect(Rectangle.Inflate(part, m, m), new Rectangle(0, 0, b.Width, b.Height));
            int w = area.Width, h = area.Height; var ink = new bool[w * h]; var light = new byte[w * h];
            var d = b.LockBits(area, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                var hist = new int[256];
                for (int y = 0; y < h; y++) { byte* p = (byte*)d.Scan0 + (long)y * d.Stride; for (int x = 0; x < w; x++, p += 4) { byte l = (byte)((p[2] * 77 + p[1] * 150 + p[0] * 29) >> 8); light[y * w + x] = l; hist[l]++; } }
                if (!Split(hist, w * h, out int cut, out double low, out double high) || high - low < 24) return false;
                int dark = 0; for (int i = 0; i <= cut; i++) dark += hist[i]; bool darkInk = dark * 2 <= w * h;
                // Soft edges and compression noise belong to the letters: the limit lies closer to the paper.
                double paper = darkInk ? high : low, limit = paper + ((darkInk ? low : high) - paper) * .28;
                for (int i = 0; i < ink.Length; i++) ink[i] = darkInk ? light[i] < limit : light[i] > limit;
                int soft = Math.Max(1, (int)(word.Height / 22)); var rules = Grow(TakeRules(ink, w, h, word), w, h, soft); ink = Grow(ink, w, h, soft); // rules are neither writing nor paper
                var inner = new Rectangle(part.X - area.X, part.Y - area.Y, part.Width, part.Height); var random = new Random(part.X * 7919 + part.Y); int reach = Math.Max(6, (int)word.Height);
                for (int y = inner.Top; y < inner.Bottom; y++)
                    for (int x = inner.Left; x < inner.Right; x++)
                    {
                        if (!ink[y * w + x] || rules[y * w + x]) continue; int sx = -1, sy = -1;
                        // A pixel of the paper close by keeps grain and shading.
                        for (int t = 0, r = Math.Max(3, reach / 3); t < 40; t++, r = Math.Min(reach * 2, r + reach / 8 + 1)) { int nx = x + random.Next(-r, r + 1), ny = y + random.Next(-r, r + 1); if (nx >= 0 && ny >= 0 && nx < w && ny < h && !ink[ny * w + nx] && !rules[ny * w + nx]) { sx = nx; sy = ny; break; } }
                        byte* to = (byte*)d.Scan0 + (long)y * d.Stride + 4 * x;
                        if (sx >= 0) *(int*)to = *(int*)((byte*)d.Scan0 + (long)sy * d.Stride + 4 * sx); else to[0] = to[1] = to[2] = (byte)paper;
                    }
                return true;
            }
            finally { b.UnlockBits(d); }
        }

        /// <summary>Moves the lines of a form or table that run through the area out of the ink.</summary>
        private static bool[] TakeRules(bool[] ink, int w, int h, SizeF word)
        {
            var rules = new bool[ink.Length]; int longRun = (int)Math.Max(Math.Max(w, word.Width) * .6f, word.Height * 2);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w;)
                {
                    if (!ink[y * w + x]) { x++; continue; } int s = x; while (x < w && ink[y * w + x]) x++;
                    if (x - s >= longRun) for (int i = s; i < x; i++) { ink[y * w + i] = false; rules[y * w + i] = true; }
                }
            if (h >= word.Height * 1.25f) for (int x = 0; x < w; x++) { int y = 0; while (y < h && (ink[y * w + x] || rules[y * w + x])) y++; if (y == h) for (y = 0; y < h; y++) { ink[y * w + x] = false; rules[y * w + x] = true; } }
            return rules;
        }
        private static bool[] Grow(bool[] a, int w, int h, int r)
        {
            var row = new bool[a.Length]; var r2 = new bool[a.Length];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (a[y * w + x]) for (int i = Math.Max(0, x - r); i <= Math.Min(w - 1, x + r); i++) row[y * w + i] = true;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (row[y * w + x]) for (int i = Math.Max(0, y - r); i <= Math.Min(h - 1, y + r); i++) r2[i * w + x] = true;
            return r2;
        }

        /// <summary>Otsu's threshold: the two classes of brightness that differ most, with their means.</summary>
        public static bool Split(int[] hist, int count, out int cut, out double low, out double high)
        {
            double sum = 0; for (int i = 0; i < 256; i++) sum += (double)i * hist[i]; double below = 0, n = 0, best = -1; cut = 0; low = high = 0;
            for (int i = 0; i < 255; i++)
            {
                n += hist[i]; below += (double)i * hist[i]; if (n == 0) continue; double rest = count - n; if (rest == 0) break;
                double a = below / n, z = (sum - below) / rest, v = n * rest * (z - a) * (z - a); if (v > best) { best = v; cut = i; low = a; high = z; }
            }
            return best > 0;
        }
    }
}
