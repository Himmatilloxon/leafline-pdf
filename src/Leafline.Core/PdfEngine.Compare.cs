using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;

namespace Leafline.Core
{
    public static partial class PdfEngine
    {
        private sealed class Words { public string[] Text; public int[] Start; public Dictionary<string, int> Bag; public string All; }

        private static Words ReadWords(PdfDocument d, int page)
        {
            var t = d.LoadText(page); var w = new List<string>(); var s = new List<int>(); int i = 0; var c = t.Chars;
            while (i < c.Length)
            {
                if (char.IsWhiteSpace(c[i])) { i++; continue; }
                int b = i; while (i < c.Length && !char.IsWhiteSpace(c[i])) { i++; if (c[i - 1] >= 0x2E80 && c[i - 1] < 0xAC00) break; }
                w.Add(new string(c, b, i - b)); s.Add(b);
            }
            var r = new Words { Text = w.ToArray(), Start = s.ToArray(), Bag = new Dictionary<string, int>() }; foreach (var x in w) r.Bag[x] = r.Bag.TryGetValue(x, out int n) ? n + 1 : 1; r.All = string.Join(" ", w); return r;
        }
        private static double Alike(Words a, Words b)
        {
            if (a.All == b.All) return 1; int n = a.Text.Length + b.Text.Length; if (n == 0) return 1; int same = 0;
            foreach (var kv in a.Bag) if (b.Bag.TryGetValue(kv.Key, out int m)) same += Math.Min(kv.Value, m);
            return 2.0 * same / n * .999;
        }

        /// <summary>Pairs of pages; -1 where a page has no partner.</summary>
        private static List<KeyValuePair<int, int>> Align(List<Words> a, List<Words> b)
        {
            var r = new List<KeyValuePair<int, int>>(); int s = 0, ea = a.Count, eb = b.Count;
            void Pair(int x, int y) => r.Add(new KeyValuePair<int, int>(x, y));
            while (s < ea && s < eb && a[s].All == b[s].All) { Pair(s, s); s++; }
            int tail = 0; while (ea - tail > s && eb - tail > s && a[ea - tail - 1].All == b[eb - tail - 1].All) tail++;
            int n = ea - tail - s, m = eb - tail - s;
            if ((long)n * m > 400000) { for (int i = 0; i < Math.Max(n, m); i++) Pair(i < n ? s + i : -1, i < m ? s + i : -1); }
            else
            {
                var best = new double[n + 1, m + 1]; var sim = new double[n, m];
                for (int i = n - 1; i >= 0; i--) for (int j = m - 1; j >= 0; j--)
                    {
                        // Pages at the same place are assumed to belong together unless another match is clearly better.
                        sim[i, j] = Alike(a[s + i], b[s + j]); double q = sim[i, j] > .3 ? sim[i, j] : i == j && n == m ? .05 : -1;
                        best[i, j] = Math.Max(Math.Max(best[i + 1, j], best[i, j + 1]), q + best[i + 1, j + 1]); sim[i, j] = q;
                    }
                for (int i = 0, j = 0; i < n || j < m;)
                    if (i < n && j < m && sim[i, j] >= 0 && Math.Abs(best[i, j] - sim[i, j] - best[i + 1, j + 1]) < 1e-12) Pair(s + i++, s + j++);
                    else if (i < n && (j >= m || best[i + 1, j] >= best[i, j + 1])) Pair(s + i++, -1); else Pair(-1, s + j++);
            }
            for (int i = 0; i < tail; i++) Pair(ea - tail + i, eb - tail + i);
            return r;
        }

        /// <summary>Marks the words that are not part of the longest common sequence (Myers).</summary>
        private static void Diff(string[] a, string[] b, out bool[] ca, out bool[] cb)
        {
            ca = new bool[a.Length]; cb = new bool[b.Length]; int s = 0, ea = a.Length, eb = b.Length;
            while (s < ea && s < eb && a[s] == b[s]) s++; while (ea > s && eb > s && a[ea - 1] == b[eb - 1]) { ea--; eb--; }
            int n = ea - s, m = eb - s, max = Math.Min(n + m, 4000); var v = new int[2 * max + 3]; var trace = new List<int[]>(); int off = max + 1; bool found = false;
            for (int d = 0; d <= max && !found; d++)
            {
                trace.Add((int[])v.Clone());
                for (int k = -d; k <= d; k += 2)
                {
                    int x = k == -d || k != d && v[off + k - 1] < v[off + k + 1] ? v[off + k + 1] : v[off + k - 1] + 1, y = x - k;
                    while (x < n && y < m && a[s + x] == b[s + y]) { x++; y++; }
                    v[off + k] = x; if (x >= n && y >= m) { found = true; break; }
                }
                if ((long)trace.Count * v.Length > 60000000) break;
            }
            if (!found) { for (int i = s; i < ea; i++) ca[i] = true; for (int i = s; i < eb; i++) cb[i] = true; return; }
            for (int d = trace.Count - 1, x = n, y = m; d > 0; d--)
            {
                var w = trace[d]; int k = x - y, pk = k == -d || k != d && w[off + k - 1] < w[off + k + 1] ? k + 1 : k - 1, px = w[off + pk], py = px - pk;
                while (x > px && y > py) { x--; y--; }
                if (x == px) cb[s + --y] = true; else ca[s + --x] = true;
            }
        }

        private static RectangleF[] Changed(PdfDocument d, int page, Words w, bool[] c)
        {
            var t = d.LoadText(page); var r = new List<RectangleF>();
            for (int i = 0; i < c.Length;) { if (!c[i]) { i++; continue; } int b = i; while (i < c.Length && c[i]) i++; r.AddRange(PdfDocument.Rects(t, w.Start[b], w.Start[i - 1] + w.Text[i - 1].Length - w.Start[b])); }
            return r.ToArray();
        }

        /// <summary>Areas where two pages with the same text look different.</summary>
        private static List<RectangleF> Look(PdfDocument a, int pa, PdfDocument b, int pb, CancellationToken ct)
        {
            var s = a.GetPageSize(pa); float scale = Math.Min(1.2f, 1200 / Math.Max(s.Width, s.Height)); int w = Math.Max(1, (int)(s.Width * scale)), h = Math.Max(1, (int)(s.Height * scale)); const int Cell = 8;
            int gw = (w + Cell - 1) / Cell, gh = (h + Cell - 1) / Cell; var hit = new int[gw * gh];
            using (var x = a.Render(pa, scale, new Rectangle(0, 0, w, h), 0, RenderFlags.Default, ct)) using (var y = b.Render(pb, scale, new Rectangle(0, 0, w, h), 0, RenderFlags.Default, ct))
            {
                var all = new Rectangle(0, 0, w, h); var dx = x.LockBits(all, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb); var dy = y.LockBits(all, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var rx = new byte[w * 4]; var ry = new byte[w * 4];
                for (int j = 0; j < h; j++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(dx.Scan0 + j * dx.Stride, rx, 0, rx.Length); System.Runtime.InteropServices.Marshal.Copy(dy.Scan0 + j * dy.Stride, ry, 0, ry.Length);
                    for (int i = 0; i < w; i++) if (Math.Abs(rx[i * 4] - ry[i * 4]) + Math.Abs(rx[i * 4 + 1] - ry[i * 4 + 1]) + Math.Abs(rx[i * 4 + 2] - ry[i * 4 + 2]) > 96) hit[j / Cell * gw + i / Cell]++;
                }
                x.UnlockBits(dx); y.UnlockBits(dy);
            }
            var r = new List<RectangleF>(); var stack = new Stack<int>();
            for (int i = 0; i < hit.Length; i++)
            {
                if (hit[i] < 3) continue; int x0 = int.MaxValue, y0 = x0, x1 = -1, y1 = -1; stack.Push(i); hit[i] = 0;
                while (stack.Count > 0)
                {
                    int p = stack.Pop(), cx = p % gw, cy = p / gw; x0 = Math.Min(x0, cx); y0 = Math.Min(y0, cy); x1 = Math.Max(x1, cx); y1 = Math.Max(y1, cy);
                    for (int ny = Math.Max(0, cy - 1); ny <= Math.Min(gh - 1, cy + 1); ny++) for (int nx = Math.Max(0, cx - 1); nx <= Math.Min(gw - 1, cx + 1); nx++) if (hit[ny * gw + nx] >= 3) { hit[ny * gw + nx] = 0; stack.Push(ny * gw + nx); }
                }
                r.Add(new RectangleF(x0 * Cell / scale, y0 * Cell / scale, (x1 - x0 + 1) * Cell / scale, (y1 - y0 + 1) * Cell / scale));
            }
            return r;
        }

        private static PdfDocument Own(IPdfDocument d) => d as PdfDocument ?? throw new ArgumentException("The document does not belong to this engine.");

        /// <summary>Only pages that differ are listed.</summary>
        public static IReadOnlyList<PageDifference> Compare(IPdfDocument a, IPdfDocument b, IProgress<double> progress, CancellationToken ct)
        {
            PdfDocument x = Own(a), y = Own(b); int total = x.PageCount + y.PageCount, done = 0; var none = new RectangleF[0];
            List<Words> Load(PdfDocument d) { var l = new List<Words>(); for (int i = 0, n = d.PageCount; i < n; i++) { ct.ThrowIfCancellationRequested(); l.Add(ReadWords(d, i)); if (++done % 8 == 0) progress?.Report(.4 * done / total); } return l; }
            var wa = Load(x); var wb = Load(y); var pairs = Align(wa, wb); var r = new List<PageDifference>();
            for (int i = 0; i < pairs.Count; i++)
            {
                ct.ThrowIfCancellationRequested(); progress?.Report(.4 + .6 * i / pairs.Count); int pa = pairs[i].Key, pb = pairs[i].Value;
                if (pa < 0 || pb < 0) { r.Add(new PageDifference { PageA = pa, PageB = pb, Summary = pa < 0 ? "Page added" : "Page removed", RectsA = none, RectsB = none }); continue; }
                Diff(wa[pa].Text, wb[pb].Text, out var ca, out var cb); int gone = ca.Count(c => c), added = cb.Count(c => c); var sa = x.GetPageSize(pa); var sb = y.GetPageSize(pb);
                bool size = Math.Abs(sa.Width - sb.Width) > 1 || Math.Abs(sa.Height - sb.Height) > 1; var notes = new List<string>(); if (size) notes.Add("page size changed");
                RectangleF[] ra = none, rb = none;
                if (gone + added > 0)
                {
                    ra = Changed(x, pa, wa[pa], ca); rb = Changed(y, pb, wb[pb], cb);
                    if (gone > 0) notes.Add(gone + (gone == 1 ? " word" : " words") + " removed"); if (added > 0) notes.Add(added + (added == 1 ? " word" : " words") + " added");
                }
                else if (!size) { var l = Look(x, pa, y, pb, ct); if (l.Count > 0) { ra = rb = l.ToArray(); notes.Add("pictures, drawings or formatting changed"); } }
                if (notes.Count == 0) continue;
                var text = string.Join(", ", notes); r.Add(new PageDifference { PageA = pa, PageB = pb, Summary = char.ToUpperInvariant(text[0]) + text.Substring(1), RectsA = ra, RectsB = rb });
            }
            progress?.Report(1); return r;
        }
    }
}
