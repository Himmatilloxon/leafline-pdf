using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    /// <summary>Characters that stand for several glyphs together, so that only the whole area is meaningful.</summary>
    internal sealed class TextSpan { public int Start, End; public RectangleF[] Rects; }

    internal sealed partial class PdfDocument
    {
        /// <summary>
        /// Reads the glyphs a page really shows, in content order, next to the replacement texts (/ActualText) that readers use
        /// instead. PDFium reports only the replacement, in places that are guessed, or nothing at all.
        /// </summary>
        private sealed class ShownText : ContentRewriter
        {
            internal sealed class Span
            {
                public string Actual; public readonly List<char> Chars = new List<char>(); public readonly List<RectangleF> Boxes = new List<RectangleF>(), Other = new List<RectangleF>();
                public RectangleF[] Rects { get { var r = new List<RectangleF>(); var t = new TextPage { Chars = Chars.ToArray(), Boxes = Boxes.ToArray() }; r.AddRange(PdfDocument.Rects(t, 0, t.Chars.Length)); r.AddRange(Other); return r.ToArray(); } }
                /// <summary>One box per character of the replacement when the glyphs show just that, else null.</summary>
                public List<RectangleF> PerChar()
                {
                    var at = new List<int>(); for (int i = 0; i < Chars.Count; i++) if (!char.IsWhiteSpace(Chars[i])) at.Add(i);
                    var want = new string(Actual.Where(c => !char.IsWhiteSpace(c)).ToArray()); int k = want.Length == 0 ? -1 : new string(at.Select(i => Chars[i]).ToArray()).IndexOf(want, StringComparison.Ordinal); if (k < 0) return null;
                    return Actual.Select(c => char.IsWhiteSpace(c) ? RectangleF.Empty : Boxes[at[k++]]).ToList();
                }
            }
            private readonly PageGeometry _geo; private readonly List<Span> _open = new List<Span>();
            private readonly List<char> _s = new List<char>(), _a = new List<char>(); private readonly List<RectangleF> _sb = new List<RectangleF>(), _ab = new List<RectangleF>(); private readonly List<TextSpan> _as = new List<TextSpan>();
            private double _x, _y, _em; private bool _any;
            /// <summary>Outermost replacements in content order.</summary>
            public readonly List<Span> Spans = new List<Span>();
            /// <summary>All replacement and alternative texts and abbreviations found in the content.</summary>
            public readonly List<string> Texts = new List<string>();
            public readonly HashSet<int> Forms = new HashSet<int>();

            public ShownText(PdfDocument d, PageGeometry geo) : base(d) { _geo = geo; VisitMasks = true; }

            public TextPage Shown => new TextPage { Chars = _s.ToArray(), Boxes = _sb.ToArray() };
            /// <summary>The same with the replacements in place of what they replace.</summary>
            public TextPage Replaced => new TextPage { Chars = _a.ToArray(), Boxes = _ab.ToArray(), Spans = _as.Count == 0 ? null : _as };

            protected override bool OnForm(CosStream form, Mx ctm) { if (form.Owner > 0) Forms.Add(form.Owner); return true; }
            private RectangleF Rect(Box b) => _geo == null ? RectangleF.FromLTRB((float)b.X0, (float)b.Y0, (float)b.X1, (float)b.Y1) : _geo.ToPageRect(b);

            private void Put(char c, RectangleF b) { _s.Add(c); _sb.Add(b); foreach (var o in _open) { o.Chars.Add(c); o.Boxes.Add(b); } if (_open.Count == 0) { _a.Add(c); _ab.Add(b); } }
            private void Break(char c) { if (_s.Count > 0 && !char.IsWhiteSpace(_s[_s.Count - 1])) Put(c, RectangleF.Empty); }

            protected override List<ContentOp> OnText(TextOp t, Level l)
            {
                var m = t.Matrix; bool v = t.Vertical; double sx = Math.Sqrt(m.A * m.A + m.B * m.B), sy = Math.Sqrt(m.C * m.C + m.D * m.D), em = Math.Abs(t.S.Size) * (v ? sx : sy);
                double ux = v ? m.C / Math.Max(sy, 1e-12) : m.A / Math.Max(sx, 1e-12), uy = v ? m.D / Math.Max(sy, 1e-12) : m.B / Math.Max(sx, 1e-12);
                foreach (var i in t.Items)
                {
                    if (!i.IsGlyph) continue;
                    m.Apply(v ? 0 : i.At, v ? i.At : 0, out var x, out var y);
                    if (_any)
                    {
                        double dx = x - _x, dy = y - _y, along = dx * ux + dy * uy, off = Math.Abs(dy * ux - dx * uy), e = Math.Max(em, _em); if (v) along = Math.Abs(along);
                        if (off > .5 * e || along < -1.2 * e || along > 3 * e) Break('\n'); else if (along > .18 * e) Break(' ');
                    }
                    double end = i.At + (v ? i.G.Wy / 1000 * t.S.Size : i.G.Width / 1000 * t.S.Size * t.S.Th); m.Apply(v ? 0 : end, v ? end : 0, out _x, out _y); _em = em; _any = true;
                    var b = Box.Empty; foreach (var c in t.Cell(i, Math.Min(-220, t.S.Font?.Descent ?? -220), Math.Max(760, Math.Min(1000, t.S.Font?.Ascent ?? 760)))) b.Add(c.X, c.Y);
                    var r = Rect(b); foreach (var c in i.G.Text ?? "\uFFFD") Put(c, r);
                }
                return null;
            }
            protected override List<ContentOp> OnImage(ImageOp i, Level l) { if (_open.Count > 0) { var r = Rect(i.S.Ctm.Apply(new Box(0, 0, 1, 1))); foreach (var o in _open) o.Other.Add(r); } return null; }

            private readonly Stack<Span> _marks = new Stack<Span>();
            private void Note(CosDict d) { if (d != null) foreach (var k in new[] { "ActualText", "Alt", "E" }) if (Cos.Text(d, k) is string s && s.Length > 0) Texts.Add(s); }
            protected override ContentOp OnPoint(ContentOp op, CosDict props) { Note(props); return null; }
            protected override void OnMarkedOpen(ContentOp op, CosDict props)
            {
                Note(props); var s = props != null && Cos.Text(props, "ActualText") is string a ? new Span { Actual = a } : null; _marks.Push(s); if (s == null) return;
                if (_open.Count == 0) Spans.Add(s); _open.Add(s);
            }
            protected override void OnMarkedClose()
            {
                if (_marks.Count == 0) return; var s = _marks.Pop(); if (s == null) return; _open.Remove(s); if (_open.Count > 0) return;
                // Spacing inside the replacement cannot be known, so it is kept apart only when the glyphs are.
                if (s.Chars.Count > 0 && char.IsWhiteSpace(s.Chars[0]) && _a.Count > 0 && !char.IsWhiteSpace(_a[_a.Count - 1])) { _a.Add(s.Chars[0]); _ab.Add(RectangleF.Empty); }
                int at = _a.Count; var each = s.PerChar(); for (int i = 0; i < s.Actual.Length; i++) { _a.Add(s.Actual[i]); _ab.Add(each?[i] ?? RectangleF.Empty); }
                if (each == null && s.Actual.Length > 0) _as.Add(new TextSpan { Start = at, End = _a.Count, Rects = s.Rects });
            }
        }

        private readonly Dictionary<int, bool> _replaced = new Dictionary<int, bool>();
        /// <summary>Whether the content of a page uses replacement texts.</summary>
        private bool HasReplacements(int page) => Read(() =>
        {
            if (_replaced.TryGetValue(page, out bool known)) return known; bool found = false;
            try
            {
                var p = PageDict(page); var seen = new HashSet<CosDict>();
                bool In(byte[] b) => CosDocument.IndexOf(b, "ActualText", 0) >= 0;
                bool Res(CosDict r)
                {
                    if (r == null || !seen.Add(r)) return false;
                    if (Cos.Dict(r, "Properties") is CosDict pr) foreach (var v in pr.Items.Values) if (Cos.Resolve(v) is CosDict d && d.Has("ActualText")) return true;
                    if (Cos.Dict(r, "XObject") is CosDict xo) foreach (var v in xo.Items.Values) if (Cos.Resolve(v) is CosStream s && Cos.Name(s.Dict, "Subtype") == "Form" && seen.Add(s.Dict) && (In(Cos.Decode(s)) || Res(Cos.Dict(s.Dict, "Resources")))) return true;
                    return false;
                }
                found = p != null && (In(ContentBytes(p)) || Res(Cos.Resolve(Cos.Inherited(p, "Resources")) as CosDict));
            }
            catch (CosDamagedException) { }
            return _replaced[page] = found;
        });

        private ShownText ReadShown(int page) => Read(() => { var s = new ShownText(this, Geometry(page)); try { s.RunPage(page); } catch (CosDamagedException) { } return s; });

        /// <summary>Puts the characters of replacement texts where their glyphs are, and adds shown text that PDFium leaves out.</summary>
        private TextPage Correct(TextPage t, ShownText shown)
        {
            if (shown.Spans.Count == 0) return t;
            var index = new List<int>(); var flat = new StringBuilder(); for (int i = 0; i < t.Chars.Length; i++) if (!char.IsWhiteSpace(t.Chars[i])) { index.Add(i); flat.Append(t.Chars[i]); }
            string Tight(IEnumerable<char> s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
            var hay = flat.ToString(); var used = new bool[hay.Length]; var spans = new List<TextSpan>(); var boxes = (RectangleF[])t.Boxes.Clone(); var more = new List<char>(); var moreBoxes = new List<RectangleF>();
            foreach (var s in shown.Spans)
            {
                var rects = s.Rects; if (rects.Length == 0) continue; var all = rects.Aggregate(RectangleF.Union); var needle = Tight(s.Actual); int best = -1; double far = double.MaxValue;
                int Nearest(string n)
                {
                    best = -1; far = double.MaxValue;
                    for (int i = 0; n.Length > 0 && (i = hay.IndexOf(n, i, StringComparison.Ordinal)) >= 0; i++)
                    {
                        if (used[i]) continue; var b = t.Boxes[index[i]]; if (b.Width <= 0) continue;
                        double x = b.X + b.Width / 2, y = b.Y + b.Height / 2, dx = Math.Max(0, Math.Max(all.Left - x, x - all.Right)), dy = Math.Max(0, Math.Max(all.Top - y, y - all.Bottom)), q = dx * dx + dy * dy; if (q < far) { far = q; best = i; }
                    }
                    return far <= 4 * (double)all.Height * all.Height + 100 ? best : -1;
                }
                if (Nearest(needle) >= 0)
                {
                    var each = s.PerChar()?.Where((b, i) => !char.IsWhiteSpace(s.Actual[i])).ToList(); for (int i = 0; i < needle.Length; i++) used[best + i] = true;
                    if (each != null) for (int i = 0; i < needle.Length; i++) boxes[index[best + i]] = each[i];
                    else spans.Add(new TextSpan { Start = index[best], End = index[best + needle.Length - 1] + 1, Rects = rects });
                    continue;
                }
                var seen = Tight(s.Chars); if (seen.Length < 2 || needle.Length == 0 || Nearest(seen) >= 0) continue;
                if (t.Chars.Length + more.Count > 0) { more.Add('\r'); more.Add('\n'); moreBoxes.Add(RectangleF.Empty); moreBoxes.Add(RectangleF.Empty); }
                more.AddRange(s.Chars); moreBoxes.AddRange(s.Boxes);
            }
            bool[] hy = t.Hyphens; if (hy != null && more.Count > 0) Array.Resize(ref hy, hy.Length + more.Count);
            return new TextPage { Chars = t.Chars.Concat(more).ToArray(), Boxes = boxes.Concat(moreBoxes).ToArray(), Hyphens = hy, Spans = spans.Count == 0 ? null : spans };
        }

        /// <summary>Search hits that PDFium's text does not have: glyphs under a replacement text, and replacements it ignores.</summary>
        private IEnumerable<SearchHit> HiddenHits(int page, string needle, SearchOptions o, List<SearchHit> known, TextPage t)
        {
            var s = ReadShown(page); if (s.Spans.Count == 0) yield break; var got = known.SelectMany(h => h.Rects).ToList();
            foreach (var x in new[] { s.Shown, s.Replaced })
                foreach (var m in FindIn(x, needle, o))
                {
                    var r = Rects(x, m.Key, m.Value); if (r.Length == 0) continue;
                    bool Same(RectangleF a, RectangleF b) { var c = RectangleF.Intersect(a, b); return c.Width * c.Height > .8 * a.Width * a.Height; }
                    if (r.All(a => got.Any(b => Same(a, b)))) continue;
                    got.AddRange(r); int at = ((IPdfText)this).GetCharIndexAt(page, new PointF(r[0].X, r[0].Y + r[0].Height / 2), 1000);
                    yield return new SearchHit { Page = page, CharIndex = Math.Max(0, at), Length = 0, Rects = r, Context = Context(x, m.Key, m.Value) };
                }
        }

        // ------------------------------------------------------------ is anything left?

        IReadOnlyList<SearchHit> IPdfAnnotations.FindRemaining(IEnumerable<string> words)
        {
            string Fold(string s) => Normalize((s ?? "").ToCharArray(), null, false, out _).Trim();
            var list = (words ?? new string[0]).Select(Fold).Where(w => w.Length > 0).Distinct().ToList(); var r = new List<SearchHit>(); if (list.Count == 0) return r;
            bool Whole(string w) => w.Length < 3;       // very short words would be found everywhere
            string Tight(string s) => s.Replace(" ", "");
            return Read(() =>
            {
                var said = new HashSet<string>();
                void Found(int page, string where, string text, RectangleF[] rects = null)
                {
                    var h = Fold(text); if (h.Length == 0) return; var tp = new TextPage { Chars = h.ToCharArray() };
                    foreach (var w in list)
                    {
                        var m = FindIn(tp, w, new SearchOptions { WholeWord = Whole(w) }).Take(1).ToList(); if (m.Count == 0) continue;
                        var c = where + ": " + Context(tp, m[0].Key, m[0].Value); if (said.Add(page + "\n" + w + "\n" + c)) r.Add(new SearchHit { Page = page, Length = w.Length, Rects = rects ?? new RectangleF[0], Context = c });
                    }
                }
                var forms = new HashSet<int>(); int count = AllPages().Count;
                for (int i = 0; i < count; i++)
                {
                    TextPage t = null; try { if (i < PageCount) t = LoadText(i); } catch (PdfException) { }
                    var s = ReadShown(i); forms.UnionWith(s.Forms); var got = new List<RectangleF>(); var there = new HashSet<string>(); var plain = s.Shown;
                    foreach (var x in new[] { t, plain, s.Replaced })
                        if (x != null) foreach (var w in list)
                            {
                                foreach (var m in FindIn(x, w, new SearchOptions { WholeWord = Whole(w) }))
                                {
                                    there.Add(w); var q = Rects(x, m.Key, m.Value); if (q.Length > 0 && q.All(a => got.Any(b => { var c = RectangleF.Intersect(a, b); return c.Width * c.Height > .5 * a.Width * a.Height; }))) continue;
                                    got.AddRange(q); r.Add(new SearchHit { Page = i, CharIndex = x == t ? m.Key : 0, Length = m.Value, Rects = q, Context = "Page text: " + Context(x, m.Key, m.Value) });
                                }
                                if (x != plain || there.Contains(w) || w.Length < 6) continue;
                                // Letters set far apart look like words of their own; accept a match from word start to word end.
                                var h = Normalize(x.Chars, null, false, out _); var tight = Tight(w); var sb = new StringBuilder(); var start = new List<bool>(); bool gap = true; foreach (var c in h) { if (c == ' ') { gap = true; continue; } sb.Append(c); start.Add(gap); gap = false; }
                                var flat = sb.ToString(); for (int k = 0; (k = flat.IndexOf(tight, k, StringComparison.Ordinal)) >= 0; k++) if (start[k] && (k + tight.Length == flat.Length || start[k + tight.Length])) { r.Add(new SearchHit { Page = i, Length = w.Length, Rects = new RectangleF[0], Context = "Page text (spaced letters): " + w }); break; }
                            }
                    foreach (var a in s.Texts) Found(i, "Replacement text", a);
                }

                // Everything else that a complete save would write.
                var seen = new HashSet<int>(); var queue = new Queue<Place>(); var live = new Dictionary<int, int>(); for (int i = 0; i < count; i++) live[AllPages()[i]] = i;
                queue.Enqueue(new Place { Value = Cos.Trailer["Root"], Name = "Document", Page = -1 }); queue.Enqueue(new Place { Value = Cos.Trailer["Info"], Name = "Document properties", Page = -1 });
                while (queue.Count > 0)
                {
                    var p = queue.Dequeue(); object o = p.Value; int num = 0;
                    if (o is CosRef cr) { if (!seen.Add(cr.Num)) continue; num = cr.Num; try { o = Cos.LoadObject(cr.Num); } catch (CosDamagedException) { continue; } if (o is CosRef) { queue.Enqueue(new Place { Value = o, Name = p.Name, Page = p.Page }); continue; } }
                    if (o is CosString str) { Found(p.Page, p.Name, str.Text); continue; }
                    if (o is CosArray arr) { foreach (var x in arr.Items) if (x is CosRef || x is CosContainer || x is CosString) queue.Enqueue(new Place { Value = x, Name = p.Name, Page = p.Page }); continue; }
                    var st = o as CosStream; var d = o as CosDict ?? st?.Dict; if (d == null) continue;
                    string type = Cos.Name(d, "Type"), sub = Cos.Name(d, "Subtype"), name = p.Name; int page = p.Page;
                    if (type == "Page") { if (!live.TryGetValue(num, out page)) continue; name = "Page"; }
                    else if (type == "Font" || type == "FontDescriptor" || type == "ObjStm" || type == "XRef") continue;
                    else if (sub == "Widget" || d.Has("FT") || name == "Fields") name = "Form field"; else if (d.Has("Rect") && sub != null) name = "Comment";
                    else if (type == "StructElem" || d.Has("S") && d.Has("P") && !d.Has("Rect")) name = "Text for screen readers"; else if (type == "OCG") name = "Layer name"; else if (type == "Filespec" || d.Has("EF")) name = "Attached file";
                    else if (d.Has("Title") && d.Has("Parent")) name = "Bookmark"; else if (type == "Metadata") name = "Document properties"; else if (type == "EmbeddedFile") name = "Attached file"; else if (d.Has("JS")) name = "Script";
                    if (type != "Page" && (d["Pg"] ?? d["P"]) is CosRef pr && live.TryGetValue(pr.Num, out int pi)) page = pi;
                    if (st != null)
                    {
                        try
                        {
                            if (sub == "Form" && !forms.Contains(num) || Cos.Int(d, "PatternType") == 1) { var s = new ShownText(this, null); s.RunStream(st, Mx.Identity); Found(page, name == "Comment" || name == "Form field" ? name + " (appearance)" : "Drawing", s.Shown.AllText); foreach (var a in s.Texts) Found(page, "Replacement text", a); }
                            else if ((type == "Metadata" || type == "EmbeddedFile" || name == "Script" || name == "Form field" && sub == null) && st.Length < 32 << 20)
                            {
                                var b = Cos.Decode(st, out var codec); if (codec == null) { if (type == "EmbeddedFile") { Found(page, name, CosText.Decode(b)); Found(page, name, Encoding.Unicode.GetString(b)); } Found(page, name, Encoding.UTF8.GetString(b)); }
                            }
                        }
                        catch (CosDamagedException) { }
                    }
                    foreach (var kv in d.Items)
                    {
                        if (type == "Page" && (kv.Key == "Contents" || kv.Key == "Parent") || kv.Key == "Contents" && d.Has("ByteRange") || kv.Key == "NM" || kv.Key == "ID" || kv.Key == "DA" || kv.Key == "Cert") continue;
                        if (kv.Value is CosString || kv.Value is CosRef || kv.Value is CosContainer) queue.Enqueue(new Place { Value = kv.Value, Name = kv.Key == "PageLabels" ? "Page label" : kv.Key == "Fields" ? "Fields" : name, Page = page });
                    }
                    if (seen.Count % 4096 == 0) Cos.TrimCache();
                }
                return (IReadOnlyList<SearchHit>)r.OrderBy(h => h.Page < 0 ? int.MaxValue : h.Page).ToList();
            });
        }
        private sealed class Place { public object Value; public string Name; public int Page; }
    }
}
