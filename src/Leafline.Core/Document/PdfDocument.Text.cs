using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using Leafline.Core.Cos;
using Leafline.Core.Native;

namespace Leafline.Core
{
    /// <summary>Managed snapshot of a page's text. Indices are UTF-16 positions, so they match GetText.</summary>
    internal sealed class TextPage
    {
        public char[] Chars; public RectangleF[] Boxes;    // page space; empty for generated characters
        public bool[] Hyphens;                              // line-end hyphens; null when there are none
        public List<TextSpan> Spans;                        // characters without places of their own; null when there are none
        public string String(int start, int length)
        {
            start = Math.Max(0, Math.Min(start, Chars.Length)); length = Math.Max(0, Math.Min(length, Chars.Length - start));
            return new string(Chars, start, length);
        }
        public string AllText => new string(Chars);
    }

    internal sealed partial class PdfDocument : IPdfText
    {
        private readonly Dictionary<int, TextPage> _textCache = new Dictionary<int, TextPage>();
        private readonly List<int> _textOrder = new List<int>();
        private const int MaxTextPages = 24;

        internal TextPage LoadText(int page)
        {
            CheckPage(page);
            lock (_textCache) if (_textCache.TryGetValue(page, out var t)) return t;
            var geo = Geometry(page); int version = _version;
            var r = Native(h => ReadText(h.Text(page), geo));
            if (HasReplacements(page)) r = Correct(r, ReadShown(page));
            lock (_textCache)
            {
                if (version != _version) return r;
                _textCache[page] = r; _textOrder.Remove(page); _textOrder.Add(page);
                while (_textOrder.Count > MaxTextPages) { _textCache.Remove(_textOrder[0]); _textOrder.RemoveAt(0); }
            }
            return r;
        }

        /// <summary>geo null skips the boxes.</summary>
        private static TextPage ReadText(IntPtr tp, PageGeometry geo)
        {
            int n = tp == IntPtr.Zero ? 0 : Math.Max(0, Pdfium.FPDFText_CountChars(tp));
            var chars = new List<char>(n); var boxes = geo == null ? null : new List<RectangleF>(n); List<int> hyphens = null;
            for (int i = 0; i < n; i++)
            {
                uint u = Pdfium.FPDFText_GetUnicode(tp, i);
                if (u == 2 || u == 0xFFFE || u == 0xAD || (u == '-' && Pdfium.FPDFText_IsHyphen(tp, i) == 1)) { u = '-'; (hyphens = hyphens ?? new List<int>()).Add(chars.Count); }
                else if (u == 0 || u > 0x10FFFF || u >= 0xD800 && u < 0xE000) u = 0xFFFD;
                var box = RectangleF.Empty;
                if (geo != null)
                {
                    if (Pdfium.FPDFText_GetLooseCharBox(tp, i, out var b) != 0 && b.Right > b.Left && b.Top > b.Bottom && !float.IsInfinity(b.Right - b.Left)) box = geo.ToPageRect(new Box(b.Left, b.Bottom, b.Right, b.Top));
                    if (u == '\r' || u == '\n') box = RectangleF.Empty;
                }
                if (u >= 0x10000)
                {
                    var s = char.ConvertFromUtf32((int)u);
                    chars.Add(s[0]); chars.Add(s[1]); boxes?.Add(box); boxes?.Add(box);
                }
                else { chars.Add((char)u); boxes?.Add(box); }
            }
            var r = new TextPage { Chars = chars.ToArray(), Boxes = boxes?.ToArray() };
            if (hyphens != null) { r.Hyphens = new bool[chars.Count]; foreach (var h in hyphens) r.Hyphens[h] = true; }
            return r;
        }

        int IPdfText.GetCharCount(int page) => LoadText(page).Chars.Length;
        string IPdfText.GetText(int page) => LoadText(page).AllText;
        string IPdfText.GetText(int page, int start, int length) => LoadText(page).String(start, length);

        int IPdfText.GetCharIndexAt(int page, PointF p, float tolerance)
        {
            var t = LoadText(page);
            int best = -1; double bestD = Math.Max(0, tolerance) + 1e-3;
            for (int i = 0; i < t.Boxes.Length; i++)
            {
                var b = t.Boxes[i];
                if (b.Width <= 0) continue;
                double dx = Math.Max(0, Math.Max(b.Left - p.X, p.X - b.Right)), dy = Math.Max(0, Math.Max(b.Top - p.Y, p.Y - b.Bottom));
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d == 0) return i;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        RectangleF[] IPdfText.GetRects(int page, int start, int length) => Rects(LoadText(page), start, length);
        internal static RectangleF[] Rects(TextPage t, int start, int length)
        {
            var r = new List<RectangleF>();
            int end = (int)Math.Min(t.Chars.Length, (long)Math.Max(0, start) + Math.Max(0, length));
            var cur = RectangleF.Empty; bool open = false; var last = RectangleF.Empty;
            for (int i = Math.Max(0, start); i < end; i++)
            {
                if (t.Chars[i] == '\r' || t.Chars[i] == '\n') { if (open) r.Add(cur); open = false; continue; }
                var b = t.Boxes[i];
                if (b.Width <= 0 || b.Height <= 0 || t.Spans != null && t.Spans.Any(s => i >= s.Start && i < s.End)) continue;
                if (open)
                {
                    float oy = Math.Min(last.Bottom, b.Bottom) - Math.Max(last.Top, b.Top), ox = Math.Min(last.Right, b.Right) - Math.Max(last.Left, b.Left);
                    float em = Math.Max(last.Height, b.Height), emx = Math.Max(last.Width, b.Width);
                    bool row = oy > .4f * Math.Min(last.Height, b.Height) && -ox < 2.5f * em;
                    bool column = ox > .4f * Math.Min(last.Width, b.Width) && -oy < 2.5f * emx;
                    if (!row && !column) { r.Add(cur); open = false; }
                }
                cur = open ? RectangleF.Union(cur, b) : b;
                open = true; last = b;
            }
            if (open) r.Add(cur);
            if (t.Spans != null) foreach (var s in t.Spans) if (s.Start < end && s.End > start) r.AddRange(s.Rects);
            return r.ToArray();
        }

        private static int CharClass(char c) =>
            c >= 0x2E80 && c < 0xAC00 || c >= 0xF900 && c < 0xFB00 ? 3 : char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c) || c == '\'' || c == '\u2019'
            || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark ? 1 : char.IsWhiteSpace(c) ? 0 : 2;

        void IPdfText.GetWordAt(int page, int charIndex, out int start, out int length)
        {
            var c = LoadText(page).Chars;
            start = charIndex; length = 0;
            if (charIndex < 0 || charIndex >= c.Length) { start = 0; return; }
            int k = CharClass(c[charIndex]), e = charIndex + 1;
            if (k == 1 || k == 3) { while (start > 0 && CharClass(c[start - 1]) == k) start--; while (e < c.Length && CharClass(c[e]) == k) e++; }
            length = e - start;
        }
        void IPdfText.GetLineAt(int page, int charIndex, out int start, out int length)
        {
            var c = LoadText(page).Chars;
            start = charIndex; length = 0;
            if (charIndex < 0 || charIndex >= c.Length) { start = 0; return; }
            int e = charIndex;
            while (start > 0 && c[start - 1] != '\n' && c[start - 1] != '\r') start--;
            while (e < c.Length && c[e] != '\n' && c[e] != '\r') e++;
            length = e - start;
        }

        // ---- search ----

        IEnumerable<SearchHit> IPdfText.Search(string query, SearchOptions options, int startPage, CancellationToken ct)
        {
            options = options ?? new SearchOptions();
            var needle = Normalize((query ?? "").ToCharArray(), null, options.MatchCase, out _).Trim();
            if (needle.Length == 0) yield break;
            int count = PageCount;
            startPage = Math.Max(0, Math.Min(startPage, count - 1));
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                int page = (startPage + i) % count;
                if (page >= PageCount) continue;      // pages were removed while searching
                TextPage t;
                lock (_textCache) _textCache.TryGetValue(page, out t);
                bool replaced = HasReplacements(page); var found = new List<SearchHit>();
                if (t == null && replaced) t = LoadText(page);
                if (t == null) t = Native(h => h.WithText(page, tp => ReadText(tp, null)));
                foreach (var m in FindIn(t, needle, options))
                {
                    if (t.Boxes == null) t = LoadText(page);
                    var hit = new SearchHit { Page = page, CharIndex = m.Key, Length = m.Value, Rects = Rects(t, m.Key, m.Value), Context = Context(t, m.Key, m.Value) };
                    found.Add(hit); yield return hit;
                    ct.ThrowIfCancellationRequested();
                }
                if (replaced) foreach (var hit in HiddenHits(page, needle, options, found, t)) { yield return hit; ct.ThrowIfCancellationRequested(); }
            }
        }

        private static IEnumerable<KeyValuePair<int, int>> FindIn(TextPage t, string needle, SearchOptions o)
        {
            var hay = Normalize(t.Chars, t.Hyphens, o.MatchCase, out var map);
            for (int at = 0; at <= hay.Length - needle.Length;)
            {
                int i = hay.IndexOf(needle, at, StringComparison.Ordinal);
                if (i < 0) yield break;
                int e = i + needle.Length;
                bool word = !o.WholeWord || !(i > 0 && CharClass(hay[i - 1]) == 1 && CharClass(hay[i]) == 1) && !(e < hay.Length && CharClass(hay[e]) == 1 && CharClass(hay[e - 1]) == 1);
                if (word) yield return new KeyValuePair<int, int>(map[i], map[e - 1] + 1 - map[i]);
                at = word ? e : i + 1;
            }
        }

        /// <summary>Folds case, white space, quotes, ligatures and line-end hyphens; map gives the original index of each character.</summary>
        private static string Normalize(char[] s, bool[] hyphens, bool matchCase, out List<int> map)
        {
            var sb = new StringBuilder(s.Length); map = new List<int>(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (hyphens != null && hyphens[i])
                {
                    int j = i + 1;
                    while (j < s.Length && (s[j] == '\r' || s[j] == '\n')) j++;
                    if (j > i + 1 || s.Length == j) { i = j - 1; continue; }
                }
                if (char.IsWhiteSpace(c)) { if (sb.Length > 0 && sb[sb.Length - 1] == ' ') continue; c = ' '; }
                string lig = null;
                switch (c)
                {
                    case '\u2018': case '\u2019': c = '\''; break;
                    case '\u201C': case '\u201D': c = '"'; break;
                    case '\u2010': case '\u2011': c = '-'; break;
                    case '\uFB00': lig = "ff"; break; case '\uFB01': lig = "fi"; break; case '\uFB02': lig = "fl"; break;
                    case '\uFB03': lig = "ffi"; break; case '\uFB04': lig = "ffl"; break;
                }
                if (lig != null) { foreach (var l in lig) { sb.Append(l); map.Add(i); } continue; }
                sb.Append(matchCase ? c : char.ToLowerInvariant(char.ToUpperInvariant(c))); map.Add(i);
            }
            return sb.ToString();
        }

        private static string Context(TextPage t, int start, int len)
        {
            int a = Math.Max(0, start - 40), b = Math.Min(t.Chars.Length, start + len + 40);
            while (a > 0 && a < start && !char.IsWhiteSpace(t.Chars[a - 1])) a++;
            while (b < t.Chars.Length && b > start + len && !char.IsWhiteSpace(t.Chars[b])) b--;
            return System.Text.RegularExpressions.Regex.Replace(new string(t.Chars, a, b - a), "\\s+", " ").Trim();
        }

        // ---- links ----

        IReadOnlyList<PdfLink> IPdfText.GetLinks(int page)
        {
            CheckPage(page);
            var geo = Geometry(page);
            var links = Read(() =>
            {
                var r = new List<PdfLink>();
                foreach (var a in AnnotDicts(page))
                {
                    if (Cos.Name(a.Value, "Subtype") != "Link" || (Cos.Int(a.Value, "F") & 2) != 0) continue;
                    var box = Box.From(Cos.Nums(a.Value, "Rect"));
                    if (box.IsEmpty) continue;
                    var l = new PdfLink { Bounds = geo.ToPageRect(box) };
                    ReadTarget(a.Value, out l.TargetPage, out l.TargetPoint, out l.Uri, out l.TargetView);
                    if (l.TargetPage >= 0 || l.Uri != null) r.Add(l);
                }
                return r;
            });
            var web = Native(h =>
            {
                var r = new List<PdfLink>();
                var tp = h.Text(page);
                if (tp == IntPtr.Zero) return r;
                var wl = Pdfium.FPDFLink_LoadWebLinks(tp);
                if (wl == IntPtr.Zero) return r;
                try
                {
                    int n = Pdfium.FPDFLink_CountWebLinks(wl);
                    for (int i = 0; i < n; i++)
                    {
                        int len = Pdfium.FPDFLink_GetURL(wl, i, null, 0);
                        if (len <= 1 || len > 8192) continue;
                        var buf = new char[len];
                        Pdfium.FPDFLink_GetURL(wl, i, buf, len);
                        var url = new string(buf, 0, len - 1);
                        for (int k = 0; k < Pdfium.FPDFLink_CountRects(wl, i); k++)
                            if (Pdfium.FPDFLink_GetRect(wl, i, k, out var x0, out var y1, out var x1, out var y0) != 0)
                                r.Add(new PdfLink { Uri = url, Bounds = geo.ToPageRect(new Box(x0, y0, x1, y1)) });
                    }
                }
                finally { Pdfium.FPDFLink_CloseWebLinks(wl); }
                return r;
            });
            foreach (var w in web)
            {
                var c = new PointF(w.Bounds.X + w.Bounds.Width / 2, w.Bounds.Y + w.Bounds.Height / 2);
                if (!links.Any(l => l.Bounds.Contains(c))) links.Add(w);
            }
            return links;
        }
    }
}
