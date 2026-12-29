using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using Leafline.Core;

namespace Leafline.App
{
    partial class PdfViewerControl
    {
        readonly Selection selection;
        public ITextSelection TextSelection => selection;
        internal void SelectAll() { if (sizes.Length > 0) { if (Continuous) selection.SelectDocument(); else selection.SelectPage(current); } }
        internal bool HasSelection => !selection.IsEmpty;
        internal string SelectionTextWithProgress()
        {
            string text = null; return shell.RunWithProgress("Copying text", (p, ct) => text = selection.Collect(p, ct)) ? text : null;
        }

        /// <summary>Selection between two caret positions (page, character index).</summary>
        sealed class Selection : ITextSelection
        {
            readonly PdfViewerControl v; public Selection(PdfViewerControl owner) { v = owner; }
            struct Caret { public int Page, Index; public static bool operator <(Caret a, Caret b) => a.Page < b.Page || (a.Page == b.Page && a.Index < b.Index); public static bool operator >(Caret a, Caret b) => b < a; }
            Caret anchor = new Caret { Page = -1 }, focus = new Caret { Page = -1 };
            Caret First => focus < anchor ? focus : anchor;
            Caret Last => focus < anchor ? anchor : focus;
            public bool IsEmpty => anchor.Page < 0 || (anchor.Page == focus.Page && anchor.Index == focus.Index);

            /// <summary>Selected characters of a page as [from, to).</summary>
            public bool TryGetRange(int page, out int from, out int to)
            {
                from = to = 0; if (IsEmpty || page < First.Page || page > Last.Page) return false;
                from = page == First.Page ? First.Index : 0; to = page == Last.Page ? Last.Index : int.MaxValue; return to > from;
            }
            public IReadOnlyList<TextSpan> Spans
            {
                get
                {
                    var l = new List<TextSpan>(); if (IsEmpty) return l;
                    for (int p = First.Page; p <= Last.Page; p++)
                    {
                        if (!TryGetRange(p, out int a, out int b)) continue; b = Math.Min(b, v.Document.Text.GetCharCount(p)); if (b <= a) continue;
                        l.Add(new TextSpan { Page = p, Start = a, Length = b - a, Rects = v.Document.Text.GetRects(p, a, b - a) });
                    }
                    return l;
                }
            }
            public string GetText() => Collect(null, default);
            public string Collect(IProgress<double> progress, System.Threading.CancellationToken ct)
            {
                var sb = new StringBuilder(); if (IsEmpty) return ""; int a0 = First.Page, b0 = Last.Page;
                for (int p = a0; p <= b0; p++)
                {
                    ct.ThrowIfCancellationRequested(); if (!TryGetRange(p, out int a, out int b)) continue;
                    b = Math.Min(b, v.Document.Text.GetCharCount(p)); if (b <= a) continue;
                    if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append("\r\n");
                    sb.Append(v.Document.Text.GetText(p, a, b - a)); progress?.Report((p - a0 + 1.0) / (b0 - a0 + 1));
                }
                return sb.ToString().Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n").Replace("\0", "");
            }
            void Set(Caret a, Caret f)
            {
                bool any = !IsEmpty; if (a.Equals(anchor) && f.Equals(focus)) return; anchor = a; focus = f; v.canvas.Invalidate(); if (any || !IsEmpty) v.SelectionChanged?.Invoke();
            }
            public void Clear() => Set(new Caret { Page = -1 }, new Caret { Page = -1 });
            public void Begin(PageHit h) { var c = CaretAt(h.Page, h.Point); Set(c, c); }
            public void ExtendTo(PageHit h) { if (anchor.Page < 0) Begin(h); else Set(anchor, CaretAt(h.Page, h.Point)); }
            public void Finish() { if (IsEmpty) Clear(); }
            public void SelectPage(int p) => Set(new Caret { Page = p }, new Caret { Page = p, Index = v.Document.Text.GetCharCount(p) });
            public void SelectDocument() => Set(new Caret { Page = 0 }, new Caret { Page = v.sizes.Length - 1, Index = v.Document.Text.GetCharCount(v.sizes.Length - 1) });
            public void SelectUnit(int page, PointF at, bool line)
            {
                int i = NearestChar(page, at, 12); if (i < 0) { Clear(); return; }
                int start, length; if (line) v.Document.Text.GetLineAt(page, i, out start, out length); else v.Document.Text.GetWordAt(page, i, out start, out length);
                Set(new Caret { Page = page, Index = start }, new Caret { Page = page, Index = start + length });
            }
            int NearestChar(int page, PointF p, float limit)
            {
                var ch = v.Chars(page); int best = -1; float score = float.MaxValue;
                for (int i = 0; i < ch.Length; i++)
                {
                    var r = ch[i]; if (r.Height <= 0) continue;
                    float dx = p.X < r.X ? r.X - p.X : p.X > r.Right ? p.X - r.Right : 0, dy = p.Y < r.Y ? r.Y - p.Y : p.Y > r.Bottom ? p.Y - r.Bottom : 0;
                    if (dx > limit || dy > limit) continue; float s = dx + dy * 6; if (s < score) { score = s; best = i; if (s == 0) break; }
                }
                return best;
            }
            Caret CaretAt(int page, PointF p)
            {
                int i = NearestChar(page, p, float.MaxValue); if (i < 0) return new Caret { Page = page };
                var r = v.Chars(page)[i]; return new Caret { Page = page, Index = p.X > r.X + r.Width / 2 ? i + 1 : i };
            }
            /// <summary>Shift+arrows.</summary>
            public void MoveFocus(int dx, int dy, bool word)
            {
                if (focus.Page < 0) return; var ch = v.Chars(focus.Page); var f = focus;
                if (dy != 0)
                {
                    if (ch.Length == 0) return; var r = ch[Math.Max(0, Math.Min(ch.Length - 1, f.Index))]; if (r.Height <= 0) r = ch.LastOrDefault(c => c.Height > 0);
                    f = CaretAt(f.Page, new PointF(r.X + 0.1f, r.Y + r.Height / 2 + dy * r.Height * 1.6f));
                }
                else if (word)
                {
                    var t = v.Document.Text.GetText(f.Page); int i = Math.Min(f.Index, t.Length);
                    if (dx > 0) { while (i < t.Length && !char.IsWhiteSpace(t[i])) i++; while (i < t.Length && char.IsWhiteSpace(t[i])) i++; }
                    else { while (i > 0 && char.IsWhiteSpace(t[i - 1])) i--; while (i > 0 && !char.IsWhiteSpace(t[i - 1])) i--; }
                    if (i == f.Index) Cross(ref f, dx); else f.Index = i;
                }
                else if (f.Index + dx < 0 || f.Index + dx > ch.Length) Cross(ref f, dx); else f.Index += dx;
                Set(anchor, f); var at = v.Chars(f.Page); if (at.Length > 0) v.Reveal(f.Page, at[Math.Max(0, Math.Min(at.Length - 1, f.Index))]);
            }
            void Cross(ref Caret f, int d) { int p = f.Page + d; if (p < 0 || p >= v.sizes.Length) return; f = new Caret { Page = p, Index = d > 0 ? 0 : v.Chars(p).Length }; }

            /// <summary>Joins character boxes into one rectangle per line fragment.</summary>
            public static IEnumerable<RectangleF> Merge(RectangleF[] ch, int from, int to)
            {
                var run = RectangleF.Empty; bool any = false;
                for (int i = Math.Max(0, from); i < Math.Min(to, ch.Length); i++)
                {
                    var r = ch[i]; if (r.Height <= 0) continue;
                    if (any)
                    {
                        float overlap = Math.Min(run.Bottom, r.Bottom) - Math.Max(run.Top, r.Top), h = Math.Max(run.Height, r.Height);
                        if (overlap > Math.Min(run.Height, r.Height) * 0.4f && r.X < run.Right + 2 * h && r.Right > run.X - 2 * h) { run = RectangleF.Union(run, r); continue; }
                        yield return run;
                    }
                    run = r; any = true;
                }
                if (any) yield return run;
            }
        }
    }
}
