using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Tools
{
    /// <summary>A recognised line of a scan. The place is in page space.</summary>
    internal sealed class ScanLine
    {
        public List<Ocr.Word> Words; public string Text, Lang; public RectangleF Box; public TextLook Look;
        /// <summary>Holds words of two alphabets, which one recogniser alone cannot read again.</summary>
        public bool Merged;
        /// <summary>Letters next to the words were not recognised; the text is not complete.</summary>
        public bool Partial;
        /// <summary>A second reading shows other numbers, or a word is no likely word; not to be changed without a look at it.</summary>
        public bool Unsure;
        public ScanLine(List<Ocr.Word> words) { Words = words; Refresh(); }
        /// <summary>Places of such letters, so that they do not stay behind when the line is replaced.</summary>
        public List<RectangleF> Extra = new List<RectangleF>();
        public void Refresh() { Text = Join(Words); Box = Words.Select(w => w.Box).Aggregate(RectangleF.Union); }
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
        /// <summary>Rating of every font tried.</summary>
        public readonly Dictionary<string, double> Fits = new Dictionary<string, double>();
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

        /// <summary>
        /// Lines of a page. Languages with the same alphabet compete by how well their text fits the picture; between alphabets the letters decide,
        /// line by line, because many Latin and Cyrillic letters look the same and a picture alone cannot tell them apart.
        /// </summary>
        public static List<ScanLine> Read(IPdfDocument doc, int page, IEnumerable<string> languages, CancellationToken ct, IProgress<double> progress = null)
        {
            var langs = languages.Take(4).ToList(); var raw = new List<List<Ocr.Word>>(); List<ScanLine> latin = null, other = null; double topLatin = -1, topOther = -1;
            using (var b = Ocr.Picture(doc, page, ct, out float k))
            {
                int n = 0; var read = new List<List<Ocr.Word>>[langs.Count]; Each(Enumerable.Range(0, langs.Count), i => read[i] = Ocr.Recognize(b, langs[i]), ct);
                for (int at = 0; at < langs.Count; at++)
                {
                    var lang = langs[at]; ct.ThrowIfCancellationRequested(); raw.Add(read[at].SelectMany(x => x).Select(w => new Ocr.Word { Text = w.Text, Box = w.Box }).ToList()); var lines = Join(read[at]).SelectMany(Split).SelectMany(l => Cells(b, l)).Select(l => new ScanLine(l) { Lang = lang }).Where(l => l.Text.Length > 0).ToList(); n++; progress?.Report(n / (langs.Count + .2));
                    bool isLatin = Latin(lang); double score = langs.Count(x => Latin(x) == isLatin) == 1 ? 1 : Score(b, lines) - n * .01; // the earlier language wins a draw
                    if (isLatin) { if (score > topLatin) { topLatin = score; latin = lines; } } else { if (score > topOther) { topOther = score; other = lines; } }
                }
                var best = latin == null ? other : other == null ? latin : Merge(latin, other, w => Fits(b, w)); if (best == null) return new List<ScanLine>(); Numbered(best);
                foreach (var l in best) { Tidy(l.Words); l.Refresh(); }
                foreach (var l in best) l.Unsure = !Agreed(l.Words, l.Lang == null ? raw : raw.Where((x, i) => langs[i] != l.Lang).ToList());
                foreach (var w in best.SelectMany(l => l.Words).Distinct()) w.Box = new RectangleF(w.Box.X / k, w.Box.Y / k, w.Box.Width / k, w.Box.Height / k);
                foreach (var l in best) l.Refresh(); return best;
            }
        }
        /// <summary>One picture of a page to cut lines from. Drawing a page of a scan unpacks its whole picture, which takes too long to do for every line.</summary>
        internal sealed class Sheet : IDisposable
        {
            private readonly Bitmap _all; private readonly float _k;
            public Sheet(IPdfDocument doc, int page, CancellationToken ct) { _all = Ocr.Picture(doc, page, ct, out _k); }
            public Bitmap Tile(float k, Rectangle r)
            {
                var b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb); float s = _k / k; bool same = Math.Abs(s - 1) < 1e-3f;
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(Color.White); g.PixelOffsetMode = PixelOffsetMode.Half; g.InterpolationMode = same ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                    lock (_all) g.DrawImage(_all, new RectangleF(0, 0, r.Width, r.Height), new RectangleF(r.X * s, r.Y * s, r.Width * s, r.Height * s), GraphicsUnit.Pixel);
                }
                return b;
            }
            public void Dispose() => _all.Dispose();
        }
        /// <summary>Works on several things at once and leaves one processor free. The first error comes out as it is.</summary>
        private static void Each<T>(IEnumerable<T> items, Action<T> work, CancellationToken ct)
        {
            try { Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1)), CancellationToken = ct }, work); }
            catch (AggregateException e) { ct.ThrowIfCancellationRequested(); System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.Flatten().InnerExceptions[0]).Throw(); }
        }
        /// <summary>The chosen language first, then one with the other kind of letters for names and numbers.</summary>
        internal static List<string> With(string lang, IEnumerable<string> all) => new[] { lang }.Concat(all.Where(x => Latin(x) != Latin(lang)).Take(1)).ToList();
        /// <summary>The digits of a text and the points between them.</summary>
        private static string Digits(string s)
        {
            var r = new StringBuilder(); for (int i = 0; i < s.Length; i++) if (char.IsDigit(s[i])) r.Append(s[i]); else if ((s[i] == '.' || s[i] == ',') && i > 0 && i + 1 < s.Length && char.IsDigit(s[i - 1]) && char.IsDigit(s[i + 1])) r.Append('.'); return r.ToString();
        }
        /// <summary>"ooo" and "з 000": letters that recognisers put for 0 and 3, when a piece holds nothing else.</summary>
        private static string Plain(string s) => s.All(c => !char.IsLetter(c) || "oOоОзЗ".IndexOf(c) >= 0) ? new string(s.Select(c => "oOоО".IndexOf(c) >= 0 ? '0' : "зЗ".IndexOf(c) >= 0 ? '3' : c).ToArray()) : s;
        /// <summary>Zeros and threes of an amount that were read as letters, and the number sign, which the recognisers do not know.</summary>
        private static void Tidy(List<Ocr.Word> words)
        {
            bool Number(int i) => i >= 0 && i < words.Count && words[i].Text.Any(char.IsDigit) && !words[i].Text.Any(char.IsLetter);
            for (int i = 0; i < words.Count; i++)
            {
                var p = Plain(words[i].Text); if (p != words[i].Text && (p.Length == 3 && Number(i - 1) || p == "3" && Number(i + 1) && words[i + 1].Text.StartsWith("000"))) words[i].Text = p;
                if (i + 1 < words.Count && words[i].Text != "No" && NumberSign.Contains(words[i].Text) && char.IsDigit(words[i + 1].Text.FirstOrDefault())) words[i].Text = "№";
            }
        }
        private static bool Figure(string s) => s.Any(char.IsDigit) && !s.Any(char.IsLetter);
        /// <summary>Whether another reading of the same place shows the same numbers. A wrong amount looks as right as a correct one, so nothing else would tell.</summary>
        private static bool Matches(string own, string other) => own == other || own.Replace(".", "") == other.Replace(".", "") && own.Length > other.Length; // a faint point gets lost, but is hardly ever made up
        internal static bool Agreed(List<Ocr.Word> words, List<List<Ocr.Word>> readings)
        {
            words = words.Select(w => new Ocr.Word { Text = Plain(w.Text), Box = w.Box }).ToList();
            foreach (var other in readings)
            {
                var box = words.Select(w => w.Box).Aggregate(RectangleF.Union); var near = other.Where(o => { float y = o.Box.Y + o.Box.Height / 2; return y > box.Top && y < box.Bottom && o.Box.Right > box.Left && o.Box.Left < box.Right; }).OrderBy(o => o.Box.X).Select(o => new Ocr.Word { Text = Plain(o.Text), Box = o.Box }).ToList();
                if (Matches(Digits(string.Concat(words.Where(w => Figure(w.Text)).Select(w => w.Text))), Digits(string.Concat(near.Where(o => Figure(o.Text)).Select(o => o.Text)))) && !words.Any(w => w.Text.Any(char.IsDigit) && !Figure(w.Text))) continue;
                foreach (var w in words)
                {
                    if (NumberSign.Contains(w.Text)) continue; var same = string.Concat(near.Where(o => { float x = o.Box.X + o.Box.Width / 2, y = o.Box.Y + o.Box.Height / 2; return x > w.Box.Left && x < w.Box.Right && y > w.Box.Top - w.Box.Height * .3f && y < w.Box.Bottom + w.Box.Height * .3f; }).Select(o => o.Text));
                    if (w.Text.Any(char.IsDigit) ? !Matches(Digits(w.Text), Digits(same)) : Figure(same) && same.Count(char.IsDigit) > 1) return false;
                }
            }
            return true;
        }
        /// <summary>A word such as "k0Ma$1t": letters, digits and signs that do not go together.</summary>
        internal static bool Unlikely(string s)
        {
            if (s.Contains("()") || s.Contains("<<") || s.Contains(">>")) return true; if (s.Length < 3) return false; if (s.Any(IsLatin) && s.Any(IsOther)) return true; bool lower = s.Any(char.IsLower);
            if (s != "ООО" && s.Any(char.IsLetter) && s.All(c => "ОоOoЗзЛл01.,".IndexOf(c) >= 0)) return true; // a number read as letters
            for (int i = 1; i < s.Length; i++)
            {
                if ("$\\|^~{}<>?_![=".IndexOf(s[i - 1]) >= 0 && char.IsLetterOrDigit(s[i])) return true;
                if (lower && i + 1 < s.Length && char.IsDigit(s[i]) && char.IsLetter(s[i - 1]) && char.IsLetter(s[i + 1])) return true;
                if (IsOther(s[i]) && char.IsLower(s[i - 1]) && char.IsUpper(s[i])) return true;
                if (i > 2 && char.IsLower(s[i]) && char.IsUpper(s[i - 1]) && char.IsUpper(s[i - 2]) && char.IsUpper(s[i - 3])) return true;
            }
            return false;
        }
        /// <summary>Pieces that stand on one line with no more than a wide space between them belong together.</summary>
        private static List<List<Ocr.Word>> Join(List<List<Ocr.Word>> lines)
        {
            RectangleF Box(List<Ocr.Word> l) => l.Select(w => w.Box).Aggregate(RectangleF.Union); var r = lines.Where(l => l.Count > 0).OrderBy(l => Box(l).X).ToList(); var order = lines.ToList(); // the recogniser's own reading order
            for (int i = 0; i < r.Count; i++) for (int j = i + 1; j < r.Count; j++)
            {
                var a = r[i].OrderBy(w => w.Box.Right).Last().Box; var b = r[j].OrderBy(w => w.Box.X).First().Box; float h = Math.Min(a.Height, b.Height), gap = b.Left - a.Right;
                if (gap > -h * .1f && gap < h * 1.45f && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > h * .6f && Math.Max(a.Height, b.Height) < h * 1.8f) { r[i].AddRange(r[j]); r.RemoveAt(j); j = i; }
            }
            return r.OrderBy(l => order.IndexOf(l)).ToList();
        }
        /// <summary>Cuts a line where a border of a table runs between two words, so that a dash in one cell does not become the minus of the next.</summary>
        private static IEnumerable<List<Ocr.Word>> Cells(Bitmap b, List<Ocr.Word> line)
        {
            var part = new List<Ocr.Word>(); float top = line.Average(w => w.Box.Top), bottom = line.Average(w => w.Box.Bottom), h = Math.Max(line.Max(w => w.Box.Height), 12); if (bottom - top < h) { float mid = (top + bottom) / 2; top = mid - h / 2; bottom = mid + h / 2; }
            foreach (var w in line.OrderBy(w => w.Box.X)) { if (part.Count > 0 && Border(b, part[part.Count - 1].Box.Right, w.Box.Left, top - h * .3f, bottom + h * .3f)) { yield return part; part = new List<Ocr.Word>(); } part.Add(w); }
            if (part.Count > 0) yield return part;
        }
        private static unsafe bool Border(Bitmap b, float left, float right, float top, float bottom)
        {
            var r = Rectangle.Intersect(Rectangle.FromLTRB((int)left - 2, (int)top, (int)right + 3, (int)bottom), new Rectangle(0, 0, b.Width, b.Height)); if (r.Width < 3 || r.Height < 8) return false; var light = new byte[r.Width * r.Height]; var hist = new int[256];
            var d = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb); try { for (int y = 0; y < r.Height; y++) { byte* p = (byte*)d.Scan0 + (long)y * d.Stride; for (int x = 0; x < r.Width; x++, p += 4) { byte l = (byte)((p[2] * 77 + p[1] * 150 + p[0] * 29) >> 8); light[y * r.Width + x] = l; hist[l]++; } } } finally { b.UnlockBits(d); }
            int paper = 255, n = 0; while (paper > 0 && (n += hist[paper]) < light.Length / 4) paper--; int dark = paper - 36;
            for (int x = 1; x + 1 < r.Width; x++) { int c = 0; for (int y = 0; y < r.Height; y++) { int i = y * r.Width + x; if (light[i] < dark || light[i - 1] < dark || light[i + 1] < dark) c++; } if (c >= r.Height * .92) return true; }
            return false;
        }
        /// <summary>Signs that a line was not read as it stands, although it fits its picture. Such a line stays a picture when a whole page is converted.</summary>
        internal static bool Doubtful(ScanLine l, IEnumerable<ScanLine> all)
        {
            var w = l.Words.Where(x => !string.IsNullOrEmpty(x.Text)).ToList(); if (w.Count == 0 || w.Any(x => Unlikely(x.Text))) return true;
            if (w.Count == 1 && w[0].Text.Length == 1 && "зЗIl|OoОо".IndexOf(w[0].Text[0]) >= 0) return true;
            for (int i = 0; i < w.Count; i++)
            {
                var t = w[i].Text; bool one = t.Length == 1 && char.IsDigit(t[0]);
                if ("зЗ".IndexOf(t[0]) >= 0 && !t.Skip(1).Any(char.IsLetter) && !(i > 0 && Three(t)) || t.Length > 1 && "зЗIl".IndexOf(t[0]) >= 0 && (t[1] == '-' || t[1] == ')')) return true; // 3 and 1 read as letters
                if (t.Length > 1 && t[t.Length - 1] == ',' && char.IsDigit(t[t.Length - 2])) return true; // the last, thin digit of an amount may be missing
                if (one && i > 0 && w[i - 1].Text.Length == 1 && char.IsDigit(w[i - 1].Text[0])) return true;
                if (one && i + 1 < w.Count) { int n = w[i + 1].Text.TakeWhile(char.IsDigit).Count(); if (n > 0 && n != 3) return true; } // "1 10-25" is hardly what the paper says; "1 250 000" is
                if (i == 0 && w.Count > 1 && t.All(c => c == '-' || c == '–' || c == '—') && char.IsDigit(w[1].Text[0])) return true;
            }
            var tall = w.Select(x => x.Box.Height).OrderBy(x => x).ToList(); if (tall[tall.Count - 1] > tall[tall.Count / 2] * 1.9f) return true;
            // Taking this line out would take part of another one with it.
            return all.Any(o => o != l && o.Words.Any(q => w.Any(x => { var c = RectangleF.Intersect(x.Box, q.Box); return c.Width > 1 && c.Height > Math.Min(x.Box.Height, q.Box.Height) * .3f; })));
        }
        /// <summary>Cells and columns that stand far apart are separate pieces of text.</summary>
        private static IEnumerable<List<Ocr.Word>> Split(List<Ocr.Word> line)
        {
            float h = line.Max(w => w.Box.Height); var part = new List<Ocr.Word>();
            foreach (var w in line.OrderBy(w => w.Box.X)) { if (part.Count > 0 && w.Box.Left - part.Max(x => x.Box.Right) > h * 1.5f) { yield return part; part = new List<Ocr.Word>(); } part.Add(w); }
            if (part.Count > 0) yield return part;
        }
        private static readonly string[] Foreign = { "ru", "uk", "be", "bg", "mk", "sr-cyrl", "kk", "ky", "mn", "tg", "tt", "el", "zh", "ja", "ko", "ar", "he", "th", "hi" };
        internal static bool Latin(string lang) => lang == null || !Foreign.Any(f => lang.StartsWith(f, StringComparison.OrdinalIgnoreCase));
        private static readonly string[] NumberSign = { "NQ", "Ne", "N2", "N9", "Ng", "NG", "N°", "Nº", "No" };
        private static bool IsLatin(char c) => c < 0x250 && char.IsLetter(c);
        private static bool IsOther(char c) => c >= 0x370 && char.IsLetter(c);
        // Cyrillic letters without a Latin twin: a recogniser made for Russian does not put them into English words.
        private static bool Distinct(char c) => IsOther(c) && (c < 0x400 || c > 0x52F ? "\u03bf\u03c1\u03bd\u03b1\u03c4\u03b9\u03ba\u03c5\u03c7".IndexOf(char.ToLowerInvariant(c)) < 0 && c > 0x3A9 : "жлфцшщъыэюяйёіїєґ".IndexOf(char.ToLowerInvariant(c)) >= 0);
        /// <summary>
        /// Puts the readings of two recognisers together. The picture decides between "Ha" and "на" word by word; where it does not say much, the rest
        /// of the line and of the page does.
        /// </summary>
        internal static List<ScanLine> Merge(List<ScanLine> latin, List<ScanLine> other, Func<Ocr.Word, double> fit)
        {
            var known = new Dictionary<Ocr.Word, double>();
            double Rate(Ocr.Word w)
            {
                if (known.TryGetValue(w, out var v)) return v; bool jump = false; for (int i = 1; i < w.Text.Length; i++) jump |= char.IsLower(w.Text[i - 1]) && char.IsUpper(w.Text[i]);
                return known[w] = Math.Max(0, fit(w)) + (w.Text.Any(Distinct) ? .12 : 0) - (w.Text.Any(IsLatin) && w.Text.Any(IsOther) ? .15 : 0) - (jump ? .12 : 0);
            }
            double Sum(IEnumerable<ScanLine> l) => l.SelectMany(x => x.Words).Sum(w => Rate(w) * w.Text.Length);
            // Groups of lines that lie on each other.
            var free = other.ToList(); var groups = new List<KeyValuePair<List<ScanLine>, List<ScanLine>>>();
            foreach (var l in latin)
            {
                var o = free.Where(x => Cover(x.Box, l.Box) > .5f).ToList(); var with = groups.FirstOrDefault(g => g.Value.Any(x => Cover(x.Box, l.Box) > .5f));
                if (with.Key != null) { with.Key.Add(l); with.Value.AddRange(o); } else groups.Add(new KeyValuePair<List<ScanLine>, List<ScanLine>>(new List<ScanLine> { l }, o)); foreach (var x in o) free.Remove(x);
            }
            foreach (var l in free) // read by one only: after the nearest line above it
            {
                int at = groups.FindLastIndex(g => (g.Key.FirstOrDefault() ?? g.Value[0]).Box is var q && q.Y < l.Box.Y && q.Left < l.Box.Right && q.Right > l.Box.Left); groups.Insert(at + 1, new KeyValuePair<List<ScanLine>, List<ScanLine>>(new List<ScanLine>(), new List<ScanLine> { l }));
            }
            double Lean(KeyValuePair<List<ScanLine>, List<ScanLine>> g) => Sum(g.Value) - Sum(g.Key); double Size(KeyValuePair<List<ScanLine>, List<ScanLine>> g) => Math.Max(1, Math.Max(g.Key.Sum(l => l.Text.Length), g.Value.Sum(l => l.Text.Length)));
            var both = groups.Where(g => g.Key.Count > 0 && g.Value.Count > 0).ToList(); double page = Math.Sign(both.Sum(Lean)) * .02; var r = new List<ScanLine>();
            foreach (var g in groups)
            {
                if (g.Key.Count == 0 || g.Value.Count == 0) { r.AddRange(g.Key); r.AddRange(g.Value); continue; }
                bool foreign = Lean(g) / Size(g) + page > 0; var from = (foreign ? g.Key : g.Value).SelectMany(l => l.Words).ToList();
                foreach (var l in foreign ? g.Value : g.Key)
                {
                    for (int i = 0; i < l.Words.Count; i++)
                    {
                        var w = l.Words[i]; var o = from.FirstOrDefault(x => Cover(x.Box, w.Box) > .8f && Math.Min(x.Box.Width, w.Box.Width) > .75f * Math.Max(x.Box.Width, w.Box.Width)); if (o == null || o.Text == w.Text) continue;
                        // "on" and "оп" look the same: among English words it is the English one.
                        bool twin = foreign && w.Text.Any(IsOther) && !w.Text.Any(Distinct) && o.Text.All(char.IsLetter) && !o.Text.Any(IsOther) && l.Words.Count(x => x != w && x.Text.Any(IsLatin)) > 1 && !l.Words.Any(x => x != w && x.Text.Any(IsOther));
                        if (twin ? Rate(o) > Rate(w) - .05 : Rate(o) > Rate(w) + (o.Text.Length < 4 && o.Text.All(char.IsLetter) && !o.Text.Any(Distinct) ? .18 : .05)) { l.Words[i] = o; l.Merged = true; }
                    }
                    if (foreign) for (int i = 0; i + 1 < l.Words.Count; i++) if (NumberSign.Contains(l.Words[i].Text) && char.IsDigit(l.Words[i + 1].Text.FirstOrDefault())) l.Words[i].Text = "№"; // unknown to the recogniser
                    l.Refresh(); r.Add(l);
                }
            }
            return r;
        }
        /// <summary>"3." before a paragraph is often read as the letter that looks like it. Latin text, or a paragraph 2 or 4 on the page, tells that it is the number.</summary>
        internal static void Numbered(List<ScanLine> lines)
        {
            bool list = lines.Any(l => l.Words.Count > 1 && (l.Words[0].Text == "2." || l.Words[0].Text == "4."));
            foreach (var l in lines) if (l.Words.Count > 1 && Three(l.Words[0].Text) && (list || !l.Words.Skip(1).Any(w => w.Text.Any(IsOther)))) { l.Words[0].Text = "3."; l.Refresh(); }
        }
        private static bool Three(string t) => t == "\u0417." || t == "\u0437.";
        /// <summary>Part of the smaller box that the two share.</summary>
        private static float Cover(RectangleF a, RectangleF b) { var c = RectangleF.Intersect(a, b); return c.IsEmpty ? 0 : c.Width * c.Height / Math.Max(1e-3f, Math.Min(a.Width * a.Height, b.Width * b.Height)); }

        private static double Fits(Bitmap b, Ocr.Word w)
        {
            var ink = Ink.From(b, Rectangle.Round(w.Box)); return ink == null ? 0 : Families.Take(3).Max(f => { var s = Shape.Get(f, FontStyle.Regular, w.Text); if (s == null) return 0; double m = s.Match(ink, out double wider); return m - .3 * Math.Abs(Math.Log(Math.Max(.01, wider))); });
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
            internal static bool Split(int[] hist, int count, out int cut, out double low, out double high)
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
        public static TextLook Look(IPdfDocument doc, int page, ScanLine line, CancellationToken ct, int patience = 2500, Sheet sheet = null)
        {
            if (line.Look != null) return line.Look; var first = Measure(doc, page, line, ct, null, sheet); double best = Value(line, first); if (best >= .72 || line.Merged || line.Lang == null) return line.Look = first;
            var size = doc.GetPageSize(page); var area = line.Box; area.Inflate(area.Height + 4, area.Height * .5f + 1); area.Intersect(new RectangleF(PointF.Empty, size)); var box = line.Box; ScanLine keep = null; TextLook look = first;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var dpi in new[] { 180f, 130f, 240f, 400f }) 
            {
                if (best >= .8 || best < .35 && patience < 1000 || sw.ElapsedMilliseconds > patience) break;
                ct.ThrowIfCancellationRequested(); float k = dpi / 72; int m = 24; var tile = new Rectangle((int)(area.X * k), (int)(area.Y * k), (int)Math.Ceiling(area.Width * k), (int)Math.Ceiling(area.Height * k)); if (tile.Width + 2 * m > 4000 || tile.Height < 5) continue; List<Ocr.Word> words;
                using (var b = sheet?.Tile(k, tile) ?? doc.Render(page, k, tile, 0, RenderFlags.None, ct)) using (var framed = new Bitmap(tile.Width + 2 * m, Math.Max(60, tile.Height + 2 * m), PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(framed)) { g.Clear(first?.Paper ?? Color.White); g.DrawImage(b, new Rectangle(m, m, tile.Width, tile.Height), new Rectangle(0, 0, tile.Width, tile.Height), GraphicsUnit.Pixel); }
                    words = Ocr.Recognize(framed, line.Lang).Where(l => { var y = (l.Average(w => w.Box.Y + w.Box.Height / 2) - m + tile.Y) / k; return y > box.Top + box.Height * .15f && y < box.Bottom - box.Height * .15f; }).SelectMany(l => l).ToList();
                }
                foreach (var w in words) w.Box = new RectangleF((w.Box.X - m + tile.X) / k, (w.Box.Y - m + tile.Y) / k, w.Box.Width / k, w.Box.Height / k);
                words = words.Where(w => w.Box.Right > box.Left && w.Box.Left < box.Right).OrderBy(w => w.Box.X).ToList(); Tidy(words); if (words.Count == 0) continue;
                var other = new ScanLine(words) { Lang = line.Lang }; if (other.Text.Length == 0 || other.Box.Width < box.Width * .85f) continue; var lk = Measure(doc, page, other, ct, null, sheet); double v = Value(other, lk); if (v > best + .02) { best = v; keep = other; look = lk; }
            }
            if (keep != null) { if (Digits(keep.Text) != Digits(line.Text)) line.Unsure = true; line.Words = keep.Words; line.Text = keep.Text; line.Box = keep.Box; line.Partial = keep.Partial; line.Extra = keep.Extra; } return line.Look = look;
        }
        /// <summary>The match, less for characters that the language does not have: a sign of a misreading.</summary>
        private static double Value(ScanLine l, TextLook k)
        {
            if (k == null) return -1; bool wide = l.Lang != null && (l.Lang.StartsWith("zh") || l.Lang.StartsWith("ja") || l.Lang.StartsWith("ko")); int odd = wide ? 0 : l.Text.Count(c => c >= 0x2E80 || c >= 0xE000 && c <= 0xF8FF); bool mixed = l.Text.Any(c => c < 0x250 && char.IsLetter(c)) && l.Text.Any(c => c >= 0x370 && c < 0x530); return k.Match - Math.Min(1, odd * .3) - (mixed && !l.Merged ? .1 : 0) - (l.Partial ? .15 : 0);
        }
        private static TextLook Measure(IPdfDocument doc, int page, ScanLine line, CancellationToken ct, string only = null, Sheet sheet = null)
        {
            var size = doc.GetPageSize(page); float k = 300f / 72; var area = line.Box; area.Inflate(area.Height * .6f + 2, area.Height * .6f + 2); area.Intersect(new RectangleF(PointF.Empty, size));
            var tile = Rectangle.FromLTRB((int)(area.Left * k), (int)(area.Top * k), (int)Math.Ceiling(area.Right * k), (int)Math.Ceiling(area.Bottom * k)); if (tile.Width < 4 || tile.Height < 4) return null;
            using (var b = sheet?.Tile(k, tile) ?? doc.Render(page, k, tile, 0, RenderFlags.None, ct))
            {
                var all = line.Words.Where(w => !string.IsNullOrEmpty(w.Text)).Select(w => { var i = Ink.From(b, Rectangle.Round(new RectangleF(w.Box.X * k - tile.X, w.Box.Y * k - tile.Y, w.Box.Width * k, w.Box.Height * k))); return new { w.Text, Ink = i }; }).Where(x => x.Ink != null).ToList(); if (all.Count == 0) return null;
                line.Extra = Rest(b, line.Words.Select(w => new RectangleF(w.Box.X * k - tile.X, w.Box.Y * k - tile.Y, w.Box.Width * k, w.Box.Height * k)).ToList(), line.Words.Any(w => Figure(w.Text))).Select(q => new RectangleF((q.X + tile.X) / k, (q.Y + tile.Y) / k, q.Width / k, q.Height / k)).ToList(); line.Partial = line.Extra.Count > 0;
                var probe = all.OrderByDescending(x => Math.Min(x.Text.Length, 14)).Take(3).ToList(); var best = new TextLook { Match = -1 }; double top = -9;
                // Every font upright first; bold and italic only of those that come close.
                var close = new List<KeyValuePair<string, double>>(); var styles = new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic };
                for (int round = 0; round < 2; round++) foreach (var f in round == 0 ? Families : close.OrderByDescending(x => x.Value).Select((x, i) => i < 4 || x.Key == "Arial" || x.Key == "Times New Roman" ? x.Key : null).Where(x => x != null).ToArray())
                    foreach (var st in round == 0 ? styles.Take(1) : styles.Skip(1))
                    {
                        if (only != null && TextLook.FontNameOf(f, st) != only) { if (round == 0) close.Add(new KeyValuePair<string, double>(f, only.StartsWith(f + ",") ? 9 : 0)); continue; }
                        double m = 0, off = 0; int n = 0; foreach (var x in probe) { var s = Shape.Get(f, st, x.Text); if (s == null) continue; m += s.Match(x.Ink, out double wider); off += Math.Abs(Math.Log(Math.Max(.01, wider))); n++; } if (n < probe.Count) continue; m /= n; off /= n;
                        double v = m - .5 * off + (f == "Arial" || f == "Times New Roman" ? .03 : f == "Courier New" ? .02 : 0) - ((st & FontStyle.Bold) == 0 ? 0 : f == "Courier New" ? .16 : .07) - ((st & FontStyle.Italic) != 0 ? .02 : 0); // print and scanning make letters heavier
                        var key = TextLook.FontNameOf(f, st); best.Fits[key] = v; if (round == 0) close.Add(new KeyValuePair<string, double>(f, v)); if (v > top) { top = v; best.Family = f; best.Style = st; best.Match = m; }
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
        /// <summary>Writing right beside a word, closer than a space, that belongs to no word.</summary>
        private static unsafe List<RectangleF> Rest(Bitmap b, List<RectangleF> words, bool thin)
        {
            var rest = new List<RectangleF>(); float h = words.Max(w => w.Height), top = words.Average(w => w.Top), bottom = words.Average(w => w.Bottom); int y0 = Math.Max(0, (int)(top - h * .3f)), y1 = Math.Min(b.Height, (int)(bottom + h * .3f)), a = (int)(top + (bottom - top) * .25f), z = (int)(top + (bottom - top) * .75f); if (z - a < 3 || a < 0 || z >= b.Height) return rest;
            var hist = new int[256]; int w1 = b.Width; var light = new byte[w1 * b.Height]; var d = b.LockBits(new Rectangle(0, 0, w1, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < b.Height; y++) { byte* p = (byte*)d.Scan0 + (long)y * d.Stride; for (int x = 0; x < w1; x++, p += 4) { byte l = (byte)((p[2] * 77 + p[1] * 150 + p[0] * 29) >> 8); light[y * w1 + x] = l; if (y >= y0 && y < y1) hist[l]++; } } } finally { b.UnlockBits(d); }
            int count = hist.Sum(); if (!Ink.Split(hist, count, out int cut, out double lo, out double hi) || hi - lo < 24) return rest; int dark = 0; for (int i = 0; i <= cut; i++) dark += hist[i]; bool darkInk = dark * 2 <= count; bool Is(int x, int y) => (light[y * w1 + x] <= cut) == darkInk;
            bool Free(int x) => !words.Any(w => x >= w.Left - h * .05f && x <= w.Right + h * .05f);
            // Inked columns in the middle of the letters; a border of a table runs on above and below and does not count.
            bool Letter(int x) { int n = 0, all = 0; for (int y = y0; y < y1; y++) if (Is(x, y)) { all++; if (y >= a && y < z) n++; } return n > 0 && all < (y1 - y0) * .9; }
            int need = Math.Max(2, (int)(h * (thin ? .07f : .15f))), near = (int)(h * .35f);
            foreach (var w in words) foreach (int side in new[] { -1, 1 })
            {
                int from = side < 0 ? (int)(w.Left - h * .05f) - 1 : (int)(w.Right + h * .05f) + 1, found = 0, last = 0; for (int i = 0; i < h * 4; i++) { int x = from + side * i; if (x < 0 || x >= w1 || !Free(x)) break; if (Letter(x)) { found++; last = i; } else if (found == 0 ? i > near : i - last > near) break; }
                if (found >= need) rest.Add(RectangleF.FromLTRB(side < 0 ? from - last - 1 : from, top - h * .05f, side < 0 ? from + 1 : from + last + 2, bottom + h * .15f));
            }
            return rest;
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
                Words = l.Words.Select(w => w.Box).Concat(l.Extra).Select(b => RectangleF.Inflate(b, grow, grow)).ToArray(), Text = text, Baseline = k.Baseline, Angle = k.Angle, Stretch = other || resized ? 1 : k.Stretch,
                FontName = other ? TextLook.FontNameOf(style.FontName, k.Style) : k.FontName, FontSize = resized ? style.FontSize : k.Size, Color = style?.TextColor ?? k.Ink
            };
        }

        /// <summary>Makes the letters narrower, within reason, when the text would run into the next piece on the same line. False when that is not enough.</summary>
        public static bool Fit(ScannedLine made, ScanLine line, IEnumerable<ScanLine> others)
        {
            var next = others.Where(o => o != line && o.Box.Left > line.Box.Left + line.Box.Width / 2 && Math.Min(o.Box.Bottom, line.Box.Bottom) - Math.Max(o.Box.Top, line.Box.Top) > line.Box.Height * .4f).Select(o => o.Box.Left).DefaultIfEmpty(float.MaxValue).Min(); if (next == float.MaxValue || made.Text.Trim().Length == 0) return true;
            var face = made.FontName.Split(','); var st = FontStyle.Regular; if (face.Length > 1) { if (face[1].Contains("Bold")) st |= FontStyle.Bold; if (face[1].Contains("Italic")) st |= FontStyle.Italic; }
            var shape = Shape.Get(face[0], st, made.Text); if (shape == null) return true; float room = next - made.Baseline.X - made.FontSize * .25f, need = shape.Box.Right * made.FontSize * made.Stretch; if (need <= room) return true;
            float k = Math.Max(.75f, room / need); made.Stretch *= k; return need * k <= room + .5f;
        }
        /// <summary>True when the topmost thing under the middle of a line is a picture.</summary>
        internal static bool InPicture(IPdfDocument doc, int page, RectangleF box) => doc.Content.HitTestObject(page, new PointF(box.X + box.Width / 2, box.Y + box.Height / 2), 0)?.IsImage == true;

        /// <summary>Makes every clearly readable line of the pages editable; one undo step.</summary>
        public static void Convert(IAppHost h, int[] pages, List<string> langs)
        {
            int done = 0, left = 0; var doc = h.Document; var work = new Dictionary<int, List<ScannedLine>>(); var rest = new Dictionary<int, List<ScanLine>>();
            if (!h.RunWithProgress("Making the scan editable", (p, ct) =>
            {
                for (int i = 0; i < pages.Length; i++) { ct.ThrowIfCancellationRequested(); work[pages[i]] = Clear(doc, pages[i], langs, ct, out var skipped); rest[pages[i]] = skipped; left += skipped.Count; p.Report((i + 1.0) / (pages.Length + 1)); }
            })) return;
            done = work.Values.Sum(x => x.Count); if (done == 0) { Kit.Info(h, "Editable text", "No readable text was found in the pictures of these pages."); return; }
            using (doc.BeginEdit("Make scan editable")) foreach (var kv in work) if (kv.Value.Count > 0) Write(doc, kv.Key, kv.Value, rest[kv.Key]);
            h.SetStatus(done + (done == 1 ? " line is" : " lines are") + " now text." + (left > 0 ? " " + left + " unclear " + (left == 1 ? "line" : "lines") + " stayed as a picture." : "") + " Check the result against the original.");
        }
        /// <summary>Writes the text of a page. Lines that stay a picture can still be found and copied; the scanner's own hidden text goes.</summary>
        internal static void Write(IPdfDocument doc, int page, List<ScannedLine> made, List<ScanLine> rest)
        {
            doc.Content.RemoveHiddenText(page); doc.Content.ReplaceScannedText(page, made); if (rest.Count > 0) Ocr.WriteLayer(doc, new Dictionary<int, List<List<Ocr.Word>>> { [page] = rest.Select(l => l.Words).ToList() });
        }
        internal static List<ScannedLine> Lines(IPdfDocument doc, int page, List<string> langs, CancellationToken ct, out int skipped) { var r = Clear(doc, page, langs, ct, out var rest); skipped = rest.Count; return r; }
        internal static List<ScannedLine> Clear(IPdfDocument doc, int page, List<string> langs, CancellationToken ct, out List<ScanLine> skipped)
        {
            var r = new List<ScannedLine>(); skipped = new List<ScanLine>(); var lines = Read(doc, page, langs, ct).Where(l => InPicture(doc, page, l.Box)).ToList();
            using (var sheet = new Sheet(doc, page, ct))
            {
            Each(lines.Where(l => !l.Unsure), l => Look(doc, page, l, ct, 300, sheet), ct);
            // Most pages use one font for the text. A line that fits it nearly as well as its own best font has it too.
            var usual = lines.Where(l => l.Look != null && l.Look.Match >= .5).GroupBy(l => l.Look.FontName).OrderByDescending(x => x.Sum(l => l.Text.Length)).FirstOrDefault()?.Key;
            foreach (var l in lines)
            {
                var k = l.Look; if (k != null && k.FontName != usual && usual != null) { var same = k.Fits.TryGetValue(usual, out var fit) && fit <= k.Fits[k.FontName] - .06 ? null : Measure(doc, page, l, ct, usual, sheet); if (same != null && same.Fits[usual] > k.Fits[k.FontName] - .06) k = l.Look = same; } if (k == null || k.Match < .55 || l.Partial || l.Unsure || Doubtful(l, lines)) skipped.Add(l); else r.Add(Make(l, k, l.Text)); }
            }
            return r;
        }
    }
}
