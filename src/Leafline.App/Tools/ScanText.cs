using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Tools
{
    /// <summary>A recognised line of a scan. The place is in page space.</summary>
    internal sealed class ScanLine
    {
        public List<Ocr.Word> Words; public string Text, Lang; public List<string> Langs; public RectangleF Box; public TextLook Look;
        public ScanLine(List<Ocr.Word> words) { Words = words; Text = Join(words); Box = words.Select(w => w.Box).Aggregate(RectangleF.Union); }
        private static bool Wide(char c) => c >= 0x2E80 && c <= 0x9FFF || c >= 0xF900 && c <= 0xFAFF || c >= 0xFF00 && c <= 0xFFEF;
        private static string Join(List<Ocr.Word> words)
        {
            var s = new StringBuilder(); foreach (var w in words) { if (string.IsNullOrEmpty(w.Text)) continue; if (s.Length > 0 && !(Wide(s[s.Length - 1]) && Wide(w.Text[0]))) s.Append(' '); s.Append(w.Text); } return s.ToString();
        }
    }

    /// <summary>What the letters of a scanned line look like.</summary>
    internal sealed class TextLook
    {
        public string Family = "Arial"; public FontStyle Style; public float Size = 10, Angle, Stretch = 1; public PointF Baseline; public Color Ink = Color.Black, Paper = Color.White;
        /// <summary>0 to 1: how well the recognised text, drawn in this font, matches the picture.</summary>
        public double Match;
        public string FontName => FontNameOf(Family, Style);
        public static string FontNameOf(string family, FontStyle s) => family + ((s & (FontStyle.Bold | FontStyle.Italic)) == 0 ? "" : "," + ((s & FontStyle.Bold) != 0 ? "Bold" : "") + ((s & FontStyle.Italic) != 0 ? "Italic" : ""));
    }

    /// <summary>Turns the words of a scanned page into text that can be edited.</summary>
    internal static class ScanText
    {
        private static readonly string[] Wanted = { "Arial", "Times New Roman", "Calibri", "Cambria", "Georgia", "Garamond", "Verdana", "Tahoma", "Segoe UI", "Courier New", "Consolas", "Century Gothic", "Book Antiqua" };
        private static string[] _families;
        private static string[] Families => _families ?? (_families = Wanted.Where(InPlaceEditor.Families.Contains).ToArray());

        // ---------- reading ----------

        /// <summary>Lines of a page. Every installed language is tried; the one whose text looks most like the picture wins.</summary>
        public static List<ScanLine> Read(IPdfDocument doc, int page, IEnumerable<string> languages, CancellationToken ct, IProgress<double> progress = null)
        {
            var langs = languages.Take(4).ToList(); List<ScanLine> best = null; double top = -1;
            using (var b = Ocr.Picture(doc, page, ct, out float k))
            {
                int n = 0;
                foreach (var lang in langs)
                {
                    ct.ThrowIfCancellationRequested(); var lines = Ocr.Recognize(b, lang).Select(l => new ScanLine(l) { Lang = lang, Langs = langs }).Where(l => l.Text.Length > 0).ToList(); double score = langs.Count == 1 ? 1 : Score(b, lines); progress?.Report(++n / (langs.Count + .2));
                    if (score > top) { top = score; best = lines; }
                }
                foreach (var l in best ?? new List<ScanLine>()) { foreach (var w in l.Words) w.Box = new RectangleF(w.Box.X / k, w.Box.Y / k, w.Box.Width / k, w.Box.Height / k); l.Box = new RectangleF(l.Box.X / k, l.Box.Y / k, l.Box.Width / k, l.Box.Height / k); }
            }
            return best ?? new List<ScanLine>();
        }
        private static double Score(Bitmap b, List<ScanLine> lines)
        {
            var words = lines.SelectMany(l => l.Words).Where(w => w.Text.Length > 3 && w.Text.Length < 25).ToList(); if (words.Count == 0) return 0; double sum = 0; int n = 0, step = Math.Max(1, words.Count / 10);
            var faces = Families.Take(3).ToArray();
            for (int i = 0; i < words.Count; i += step)
            {
                var w = words[i]; n++; bool latin = w.Text.Any(c => c < 0x250 && char.IsLetter(c)), other = w.Text.Any(c => c >= 0x370 && char.IsLetter(c)); if (latin && other) continue; // mixed alphabets inside a word: a misreading
                var ink = Ink.From(b, Rectangle.Round(w.Box)); if (ink == null) continue; sum += faces.Max(f => { var s = Shape.Get(f, FontStyle.Regular, w.Text); return s == null ? 0 : s.Match(ink, out _); });
            }
            return sum / n * (.7 + .3 * Math.Min(1, words.Count / 40.0));
        }

        // ---------- looks ----------

        /// <summary>The ink of one word: a grey picture, 1 = full ink, and where it lies in the bitmap.</summary>
        private sealed class Ink
        {
            public RectangleF Box; public float[] Row; public int W, H; public Color Dark, Paper; public const int Height = 36;
            public static unsafe Ink From(Bitmap b, Rectangle word)
            {
                int pad = Math.Max(2, word.Height / 12); var r = Rectangle.Intersect(Rectangle.Inflate(word, pad, pad), new Rectangle(0, 0, b.Width, b.Height)); if (r.Width < 3 || r.Height < 3) return null; int w = r.Width, h = r.Height;
                var px = new int[w * h]; var light = new byte[w * h]; var hist = new int[256]; var d = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { for (int y = 0; y < h; y++) { int* p = (int*)((byte*)d.Scan0 + (long)y * d.Stride); for (int x = 0; x < w; x++) { int c = p[x]; px[y * w + x] = c; byte l = (byte)(((c >> 16 & 255) * 77 + (c >> 8 & 255) * 150 + (c & 255) * 29) >> 8); light[y * w + x] = l; hist[l]++; } } } finally { b.UnlockBits(d); }
                if (!Split(hist, w * h, out int cut, out double lo, out double hi) || hi - lo < 24) return null;
                // The border of the area is paper.
                int edge = 0, darkEdge = 0; for (int x = 0; x < w; x++) { edge += 2; if (light[x] <= cut) darkEdge++; if (light[(h - 1) * w + x] <= cut) darkEdge++; } bool darkInk = darkEdge * 2 <= edge; double ink = darkInk ? lo : hi, paper = darkInk ? hi : lo;
                bool Is(int i) => darkInk ? light[i] <= cut : light[i] > cut; int x0 = w, x1 = -1, y0 = h, y1 = -1; var core = new List<int>(); var back = new List<int>();
                var rowSum = new int[h]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (Is(y * w + x)) { rowSum[y]++; if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; } else back.Add(px[y * w + x]);
                while (y0 < y1 && rowSum[y0] <= Math.Max(1, w / 200)) y0++; while (y1 > y0 && rowSum[y1] <= Math.Max(1, w / 200)) y1--; if (x1 - x0 < 1 || y1 - y0 < 2) return null;
                for (int i = 0; i < light.Length; i++) if (Is(i) && (darkInk ? light[i] <= lo : light[i] >= hi)) core.Add(px[i]); if (core.Count == 0 || back.Count == 0) return null;
                var o = new Ink { Box = new RectangleF(r.X + x0, r.Y + y0, x1 - x0 + 1, y1 - y0 + 1), Dark = Median(core), Paper = Median(back) };
                if (Math.Max(o.Dark.R, Math.Max(o.Dark.G, o.Dark.B)) - Math.Min(o.Dark.R, Math.Min(o.Dark.G, o.Dark.B)) <= 26) o.Dark = Median(core, darkInk ? .3 : .7); // thin grey strokes never reach their full depth
                o.H = Height; o.W = Math.Max(3, Math.Min(900, (int)Math.Round(o.Box.Width * Height / o.Box.Height))); o.Row = new float[o.W * o.H]; double range = ink - paper;
                // Average of the pixels under each cell of the small picture.
                for (int y = 0; y < o.H; y++) for (int x = 0; x < o.W; x++)
                {
                    int a0 = x0 + (int)(x * o.Box.Width / o.W), a1 = Math.Max(a0 + 1, x0 + (int)((x + 1) * o.Box.Width / o.W)), b0 = y0 + (int)(y * o.Box.Height / o.H), b1 = Math.Max(b0 + 1, y0 + (int)((y + 1) * o.Box.Height / o.H)); double s = 0; int n = 0;
                    for (int yy = b0; yy < b1 && yy < h; yy++) for (int xx = a0; xx < a1 && xx < w; xx++) { s += light[yy * w + xx]; n++; } o.Row[y * o.W + x] = n == 0 ? 0 : (float)Math.Max(0, Math.Min(1, (s / n - paper) / range));
                }
                return o;
            }
            private static Color Median(List<int> l, double part = .5)
            {
                int M(int shift) { var h = new int[256]; foreach (var c in l) h[c >> shift & 255]++; int n = 0; for (int i = 0; i < 256; i++) { n += h[i]; if (n >= l.Count * part) return i; } return 0; } return Color.FromArgb(M(16), M(8), M(0));
            }
            private static bool Split(int[] hist, int count, out int cut, out double low, out double high)
            {
                double sum = 0; for (int i = 0; i < 256; i++) sum += (double)i * hist[i]; double below = 0, n = 0, best = -1; cut = 0; low = high = 0;
                for (int i = 0; i < 255; i++) { n += hist[i]; below += (double)i * hist[i]; if (n == 0) continue; double rest = count - n; if (rest == 0) break; double a = below / n, z = (sum - below) / rest, v = n * rest * (z - a) * (z - a); if (v > best) { best = v; cut = i; low = a; high = z; } }
                return best > 0;
            }
        }

        /// <summary>The outline of a text in a font, at size 1, relative to the start of its baseline.</summary>
        private sealed class Shape
        {
            public RectangleF Box; private GraphicsPath _path;
            public static Shape Get(string family, FontStyle style, string text)
            {
                try
                {
                    using (var f = new FontFamily(family))
                    {
                        if (!f.IsStyleAvailable(style)) return null; const float em = 200; var p = new GraphicsPath();
                        using (var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoClip }) p.AddString(text, f, (int)style, em, new PointF(0, -em * f.GetCellAscent(style) / f.GetEmHeight(style)), sf);
                        if (p.PointCount == 0) { p.Dispose(); return null; } using (var m = new Matrix(1 / em, 0, 0, 1 / em, 0, 0)) p.Transform(m); return new Shape { _path = p, Box = p.GetBounds() };
                    }
                }
                catch (ArgumentException) { return null; }
            }
            /// <summary>Overlap of this outline, stretched onto the ink, with the ink.</summary>
            public unsafe double Match(Ink k, out double wider)
            {
                wider = 1; if (Box.Width <= 0 || Box.Height <= 0) return 0; wider = k.Box.Width / k.Box.Height / (Box.Width / Box.Height);
                using (var b = new Bitmap(k.W, k.H, PixelFormat.Format32bppRgb)) using (var g = Graphics.FromImage(b)) using (var p = (GraphicsPath)_path.Clone()) using (var m = new Matrix(k.W / Box.Width, 0, 0, k.H / Box.Height, -Box.X * k.W / Box.Width, -Box.Y * k.H / Box.Height))
                {
                    g.Clear(Color.Black); g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.Half; p.Transform(m); g.FillPath(Brushes.White, p); g.Flush(); var d = b.LockBits(new Rectangle(0, 0, k.W, k.H), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb); double diff = 0, sum = 1e-6;
                    for (int y = 0; y < k.H; y++) { byte* q = (byte*)d.Scan0 + (long)y * d.Stride; for (int x = 0; x < k.W; x++) { float a = q[x * 4] / 255f, c = k.Row[y * k.W + x]; diff += Math.Abs(a - c); sum += a + c; } } b.UnlockBits(d);
                    return Math.Max(0, 1 - diff / sum);
                }
            }
        }

        /// <summary>
        /// Finds font, size, colour, tilt and place of a line by drawing its words and comparing. Null when the line shows no clear writing.
        /// A line that does not fit its picture well is read again in other sizes; the reading that fits best is kept.
        /// </summary>
        public static TextLook Look(IPdfDocument doc, int page, ScanLine line, CancellationToken ct)
        {
            if (line.Look != null) return line.Look; var first = Measure(doc, page, line, ct); double best = Value(line, first); if (best >= .72 || line.Lang == null) return line.Look = first;
            var size = doc.GetPageSize(page); var area = line.Box; area.Inflate(area.Height + 4, area.Height * .5f + 1); area.Intersect(new RectangleF(PointF.Empty, size)); var box = line.Box; ScanLine keep = null; TextLook look = first;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var dpi in new[] { 180f, 130f, 240f, 400f }) foreach (var lang in line.Langs ?? new List<string> { line.Lang })
            {
                if (best >= .8 || sw.ElapsedMilliseconds > 2500) break;
                ct.ThrowIfCancellationRequested(); float k = dpi / 72; int m = 24; var tile = new Rectangle((int)(area.X * k), (int)(area.Y * k), (int)Math.Ceiling(area.Width * k), (int)Math.Ceiling(area.Height * k)); if (tile.Width + 2 * m > 4000 || tile.Height < 5) continue; List<Ocr.Word> words;
                using (var b = doc.Render(page, k, tile, 0, RenderFlags.None, ct)) using (var framed = new Bitmap(tile.Width + 2 * m, Math.Max(60, tile.Height + 2 * m), PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(framed)) { g.Clear(first?.Paper ?? Color.White); g.DrawImage(b, new Rectangle(m, m, tile.Width, tile.Height), new Rectangle(0, 0, tile.Width, tile.Height), GraphicsUnit.Pixel); }
                    words = Ocr.Recognize(framed, lang).Where(l => { var y = (l.Average(w => w.Box.Y + w.Box.Height / 2) - m + tile.Y) / k; return y > box.Top + box.Height * .15f && y < box.Bottom - box.Height * .15f; }).SelectMany(l => l).ToList();
                }
                foreach (var w in words) w.Box = new RectangleF((w.Box.X - m + tile.X) / k, (w.Box.Y - m + tile.Y) / k, w.Box.Width / k, w.Box.Height / k);
                words = words.Where(w => w.Box.Right > box.Left && w.Box.Left < box.Right).OrderBy(w => w.Box.X).ToList(); if (words.Count == 0) continue;
                var other = new ScanLine(words) { Lang = lang, Langs = line.Langs }; if (other.Text.Length == 0 || other.Box.Width < box.Width * .85f) continue; var lk = Measure(doc, page, other, ct); double v = Value(other, lk); if (v > best + .02) { best = v; keep = other; look = lk; }
            }
            if (keep != null) { line.Words = keep.Words; line.Text = keep.Text; line.Box = keep.Box; line.Lang = keep.Lang; } return line.Look = look;
        }
        /// <summary>The match, less for characters that the language does not have: a sign of a misreading.</summary>
        private static double Value(ScanLine l, TextLook k)
        {
            if (k == null) return -1; bool wide = l.Lang != null && (l.Lang.StartsWith("zh") || l.Lang.StartsWith("ja") || l.Lang.StartsWith("ko")); int odd = wide ? 0 : l.Text.Count(c => c >= 0x2E80 || c >= 0xE000 && c <= 0xF8FF); bool mixed = l.Text.Any(c => c < 0x250 && char.IsLetter(c)) && l.Text.Any(c => c >= 0x370 && c < 0x530); return k.Match - Math.Min(1, odd * .3) - (mixed ? .1 : 0);
        }
        private static TextLook Measure(IPdfDocument doc, int page, ScanLine line, CancellationToken ct)
        {
            var size = doc.GetPageSize(page); float k = 300f / 72; var area = line.Box; area.Inflate(area.Height * .6f + 2, area.Height * .6f + 2); area.Intersect(new RectangleF(PointF.Empty, size));
            var tile = Rectangle.FromLTRB((int)(area.Left * k), (int)(area.Top * k), (int)Math.Ceiling(area.Right * k), (int)Math.Ceiling(area.Bottom * k)); if (tile.Width < 4 || tile.Height < 4) return null;
            using (var b = doc.Render(page, k, tile, 0, RenderFlags.None, ct))
            {
                var all = line.Words.Where(w => !string.IsNullOrEmpty(w.Text)).Select(w => { var i = Ink.From(b, Rectangle.Round(new RectangleF(w.Box.X * k - tile.X, w.Box.Y * k - tile.Y, w.Box.Width * k, w.Box.Height * k))); return new { w.Text, Ink = i }; }).Where(x => x.Ink != null).ToList(); if (all.Count == 0) return null;
                var probe = all.OrderByDescending(x => Math.Min(x.Text.Length, 14)).Take(3).ToList(); var best = new TextLook { Match = -1 }; double top = -9;
                foreach (var f in Families)
                    foreach (var st in new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic })
                    {
                        double m = 0, off = 0; int n = 0; foreach (var x in probe) { var s = Shape.Get(f, st, x.Text); if (s == null) continue; m += s.Match(x.Ink, out double wider); off += Math.Abs(Math.Log(Math.Max(.01, wider))); n++; } if (n < probe.Count) continue; m /= n; off /= n;
                        double v = m - .5 * off + (f == "Arial" || f == "Times New Roman" ? .012 : 0) + (st == FontStyle.Regular ? .01 : 0); if (v > top) { top = v; best.Family = f; best.Style = st; best.Match = m; }
                    }
                if (best.Match < 0) return null;
                // Size from the height of the letters, then where each word stands on the line.
                var shapes = all.Select(x => new { x.Ink, Shape = Shape.Get(best.Family, best.Style, x.Text) }).Where(x => x.Shape != null && x.Shape.Box.Height > .05f).ToList(); if (shapes.Count == 0) return null;
                double px = Mid(shapes.OrderByDescending(x => x.Shape.Box.Height).Take(Math.Max(1, (shapes.Count + 1) * 2 / 3)).Select(x => (double)x.Ink.Box.Height / x.Shape.Box.Height)); float pt = (float)(px / k); float half = (float)Math.Round(pt * 2) / 2; best.Size = half > 0 && Math.Abs(half - pt) < .035f * pt ? half : (float)Math.Round(pt, 1); if (best.Size < 1) best.Size = 1; px = best.Size * k;
                var at = shapes.Select(x => new PointF(x.Ink.Box.X + x.Ink.Box.Width / 2, (float)((x.Ink.Box.Top - x.Shape.Box.Top * px + x.Ink.Box.Bottom - x.Shape.Box.Bottom * px) / 2))).ToList();
                double span = at.Max(p => p.X) - at.Min(p => p.X), slope = 0;
                if (at.Count >= 3 && span > px * 6) { var s = new List<double>(); for (int i = 0; i < at.Count; i++) for (int j = i + 1; j < at.Count; j++) if (Math.Abs(at[j].X - at[i].X) > span / 4) s.Add((at[j].Y - at[i].Y) / (at[j].X - at[i].X)); if (s.Count > 0) slope = Mid(s); if (Math.Abs(slope) > .15 || Math.Abs(slope) * span < 2) slope = 0; }
                double start = Mid(at.Select(p => p.Y - slope * p.X)), left = all.Min(x => x.Ink.Box.Left), right = all.Max(x => x.Ink.Box.Right); var whole = Shape.Get(best.Family, best.Style, line.Text);
                best.Stretch = whole == null ? 1 : (float)Math.Max(.7, Math.Min(1.4, (right - left) / Math.Max(1, whole.Box.Width * px))); left -= (whole?.Box.Left ?? 0) * px * best.Stretch;
                best.Angle = (float)(Math.Atan(slope) * 180 / Math.PI); best.Baseline = new PointF((float)((tile.X + left) / k), (float)((tile.Y + start + slope * left) / k)); best.Ink = Plain(probe[0].Ink.Dark); best.Paper = probe[0].Ink.Paper; best.Match = all.Average(x => { var s = Shape.Get(best.Family, best.Style, x.Text); return s == null ? 0 : s.Match(x.Ink, out _); }); return best;
            }
        }
        private static double Mid(IEnumerable<double> v) { var l = v.OrderBy(x => x).ToList(); return l.Count % 2 == 1 ? l[l.Count / 2] : (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2; }
        /// <summary>Scanners tint black slightly.</summary>
        private static Color Plain(Color c)
        {
            int hi = Math.Max(c.R, Math.Max(c.G, c.B)), lo = Math.Min(c.R, Math.Min(c.G, c.B)); if (hi - lo > 26) return c; int m = (c.R + c.G + c.B) / 3; return m < 14 ? Color.Black : Color.FromArgb(m, m, m);
        }

        // ---------- changing ----------

        public static ScannedLine Make(ScanLine l, TextLook k, string text, ToolStyle style = null)
        {
            bool other = style != null && style.FontName != k.Family, resized = style != null && Math.Abs(style.FontSize - k.Size) > .05f; float grow = l.Box.Height * .06f;
            return new ScannedLine
            {
                Words = l.Words.Select(w => RectangleF.Inflate(w.Box, grow, grow)).ToArray(), Text = text, Baseline = k.Baseline, Angle = k.Angle, Stretch = other || resized ? 1 : k.Stretch,
                FontName = other ? TextLook.FontNameOf(style.FontName, k.Style) : k.FontName, FontSize = resized ? style.FontSize : k.Size, Color = style?.TextColor ?? k.Ink
            };
        }

        /// <summary>Languages to try, the last chosen one first. Tells the user when Windows has none.</summary>
        public static List<string> Languages(IAppHost h)
        {
            var l = Ocr.Languages().Select(x => x.Key).ToList(); var last = h.Settings.Get("ocr.lang"); if (l.Remove(last)) l.Insert(0, last);
            if (l.Count == 0) Kit.Info(h, "Edit scanned text", "Text recognition is not available on this PC. Add a language with \"Optical character recognition\" in Windows Settings > Time & language > Language & region."); return l;
        }
        /// <summary>True when the topmost thing under the middle of a line is a picture.</summary>
        internal static bool InPicture(IPdfDocument doc, int page, RectangleF box) => doc.Content.HitTestObject(page, new PointF(box.X + box.Width / 2, box.Y + box.Height / 2), 0)?.IsImage == true;

        /// <summary>Makes every clearly readable line of the pages editable; one undo step.</summary>
        public static void Convert(IAppHost h, int[] pages)
        {
            var langs = Languages(h); if (langs.Count == 0) return; int done = 0, left = 0; var doc = h.Document; var work = new Dictionary<int, List<ScannedLine>>();
            if (!h.RunWithProgress("Making the scan editable", (p, ct) =>
            {
                for (int i = 0; i < pages.Length; i++) { ct.ThrowIfCancellationRequested(); work[pages[i]] = Lines(doc, pages[i], langs, ct, out int skipped); left += skipped; p.Report((i + 1.0) / (pages.Length + 1)); }
            })) return;
            done = work.Values.Sum(x => x.Count); if (done == 0) { Kit.Info(h, "Editable text", "No readable text was found in the pictures of these pages."); return; }
            using (doc.BeginEdit("Make scan editable")) foreach (var kv in work) if (kv.Value.Count > 0) doc.Content.ReplaceScannedText(kv.Key, kv.Value);
            h.SetStatus(done + (done == 1 ? " line is" : " lines are") + " now text." + (left > 0 ? " " + left + " unclear " + (left == 1 ? "line" : "lines") + " stayed as a picture." : "") + " Check the result against the original.");
        }
        internal static List<ScannedLine> Lines(IPdfDocument doc, int page, List<string> langs, CancellationToken ct, out int skipped)
        {
            var r = new List<ScannedLine>(); skipped = 0;
            foreach (var l in Read(doc, page, langs, ct)) { ct.ThrowIfCancellationRequested(); if (!InPicture(doc, page, l.Box)) continue; var k = Look(doc, page, l, ct); if (k == null || k.Match < .5) skipped++; else r.Add(Make(l, k, l.Text)); }
            return r;
        }
    }
}
