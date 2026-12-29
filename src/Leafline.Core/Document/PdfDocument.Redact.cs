using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using System.Threading;
using Leafline.Core.Cos;
using Leafline.Core.Fonts;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        private sealed class Mark { public Box Box; public RectangleF Rect; public Color Fill; public PdfAnnotation From; }

        private int[] _rasterized = new int[0];
        int[] IPdfAnnotations.LastRasterizedPages => (int[])_rasterized.Clone();

        void IPdfAnnotations.ApplyRedactions()
        {
            Require(PdfPermissions.Modify, "removing content");
            lock (_sync)
            {
                CheckOpen();
                if (_groupDepth > 0) throw new PdfException("Finish the current change before applying redactions.");
                _rasterized = new int[0]; var work = new SortedDictionary<int, List<Mark>>();
                Read(() =>
                {
                    for (int i = 0, n = AllPages().Count; i < n; i++)
                    {
                        if (!AnnotDicts(i).Any(a => Cos.Name(a.Value, "Subtype") == "Redact")) continue;
                        var g = Geometry(i); var l = new List<Mark>();
                        foreach (var a in LoadAnnotations(i).Where(a => a.Kind == AnnotationKind.Redaction))
                            foreach (var q in a.Quads != null && a.Quads.Length > 0 ? a.Quads : new[] { a.Bounds })
                                if (q.Width > 0 && q.Height > 0) l.Add(new Mark { Rect = q, Box = g.ToUserBox(q), Fill = a.FillColor ?? Color.Black, From = a });
                        if (l.Count > 0) work[i] = l;
                    }
                    return 0;
                });
                if (work.Count == 0) throw new PdfException("There are no areas marked for redaction.");
                int undo = _undo.Count; var redo = _redo.ToList(); bool full = _forceFull, was = _redacted;
                try
                {
                    using (BeginEdit("Apply redactions"))
                    {
                        var removed = new List<string>(); var pictures = new List<int>();
                        Edit("", Change(ChangeKind.Page, work.Keys.ToArray()), () => { foreach (var w in work) if (!RedactPage(w.Key, w.Value, removed)) pictures.Add(w.Key); Scrub(removed); }, Change(ChangeKind.Annotations, work.Keys.ToArray()));
                        // Trust nothing: read the result back through the renderer.
                        foreach (var w in work) if (!pictures.Contains(w.Key) && TextUnder(w.Key, w.Value)) pictures.Add(w.Key);
                        foreach (var i in pictures) Edit("", Change(ChangeKind.Page, i), () => MakePicture(i, work[i]));
                        _rasterized = pictures.Distinct().OrderBy(i => i).ToArray();
                        foreach (var i in pictures) if (TextUnder(i, work[i])) throw new PdfException("The content under the marked areas on page " + (i + 1) + " could not be removed completely. Nothing was changed.");
                        // Last, because the check above must find no text there at all.
                        var labelled = work.Where(w => w.Value.Any(m => !string.IsNullOrWhiteSpace(m.From.OverlayText))).ToList();
                        if (labelled.Count > 0) Edit("", Change(ChangeKind.Page, labelled.Select(w => w.Key).ToArray()), () =>
                        {
                            var fonts = new FontSet(Cos);
                            foreach (var w in labelled)
                            {
                                var g = Geometry(w.Key); var page = NeedPage(w.Key); var ops = new StringBuilder();
                                foreach (var m in w.Value) if (Overlay(fonts, m.From, m.Rect.Size, m.From.TextColor) is string t && t != "") ops.Append("q ").Append(M(g.UprightFrame(m.Rect))).Append(t).Append("Q\n");
                                AddFonts(page, fonts); AddPageContent(page, ops.ToString(), false); Cos.Touch(page);
                            }
                            fonts.Finish();
                        });
                    }
                }
                catch (Exception e)
                {
                    // Either everything is gone or nothing was touched.
                    _rasterized = new int[0];
                    if (_undo.Count > undo) { Undo(); _redo.Clear(); _redo.AddRange(redo); }
                    _forceFull = full; _redacted = was;
                    if (e is PdfException) throw;
                    throw new PdfException("The redactions could not be applied. Nothing was changed.", e);
                }
                // From now on every save is a complete rewrite, and saving drops the undo history that still holds the old content.
                _redacted = _forceFull = true;
            }
        }

        /// <summary>Returns false when the page has to become a picture.</summary>
        private bool RedactPage(int index, List<Mark> marks, List<string> removed)
        {
            var page = NeedPage(index); bool sure = true;
            var r = new Redactor(this, marks.Select(m => m.Box));
            try { r.RunPage(index); sure = !r.Unsure && !r.Incomplete; }
            catch (Exception e) when (e is CosDamagedException || e is InvalidOperationException || e is ArgumentException || e is OverflowException || e is NullReferenceException) { sure = false; }
            removed.AddRange(r.Removed.Split('\n'));

            // Comments, links and fields that touch an area go too, with everything that belongs to them.
            var hit = AnnotDicts(index).Where(a => Cos.Name(a.Value, "Subtype") == "Redact" || Touches(index, a.Value, marks)).ToList();
            var fields = hit.Where(a => Cos.Name(a.Value, "Subtype") == "Widget").Select(a => a.Value).ToList();
            var all = new HashSet<CosDict>(hit.Select(a => a.Value));
            foreach (var w in fields)
            {
                var f = FieldOf(w); if (ValueText(FieldAttr(w, "V")) is string v && FieldKind(w) == FormFieldKind.Text) removed.Add(v);
                all.Add(f); foreach (var k in WidgetsOf(f)) all.Add(k);
            }
            if (fields.Count > 0) { RemoveFields(fields, true); var form = AcroForm; if (form != null && form.Has("XFA")) { form["XFA"] = null; if (form.Owner > 0) Cos.Touch(form); else Cos.Touch(Cos.Catalog); } }
            if (hit.Count > 0)
            {
                var arr = OwnAnnots(page); var nums = new HashSet<int>(hit.Where(a => a.Key > 0).Select(a => a.Key));
                arr.Items.RemoveAll(x => Cos.Resolve(x) is CosDict d && all.Contains(d)); RemoveAnnotations(arr, nums);
                // Structure trees may refer to these objects, so empty them instead of only unlinking.
                foreach (var n in nums.Concat(all.Select(d => d.Owner)).Where(n => n > 0).Distinct().ToList()) if (nums.Contains(n) || Cos.LoadObject(n) is CosDict od && all.Contains(od)) Cos.Replace(n, new CosDict());
            }
            foreach (var k in new[] { "Thumb", "PieceInfo", "Metadata" }) page[k] = null;
            StripStructureText(new HashSet<int> { PageNum(index) });
            if (Cos.Catalog.Has("PieceInfo")) { Cos.Catalog["PieceInfo"] = null; Cos.Touch(Cos.Catalog); }
            var ops = new StringBuilder(); foreach (var m in marks) ops.Append(Rgb(m.Fill, false)).Append(Mx.N(Math.Round(m.Box.X0, 3))).Append(' ').Append(Mx.N(Math.Round(m.Box.Y0, 3))).Append(' ').Append(Mx.N(Math.Round(m.Box.W, 3))).Append(' ').Append(Mx.N(Math.Round(m.Box.H, 3))).Append(" re f\n");
            AddPageContent(page, ops.ToString(), false); Cos.Touch(page);
            return sure;
        }

        private bool Touches(int page, CosDict a, List<Mark> marks)
        {
            var rect = Box.From(Cos.Nums(a, "Rect")); if (rect.IsEmpty) return true;
            var parts = new List<Box>(); var q = Cos.Nums(a, "QuadPoints");
            if (q != null && q.Length >= 8) for (int i = 0; i + 7 < q.Length; i += 8) { var b = Box.Empty; for (int k = 0; k < 8; k += 2) b.Add(q[i + k], q[i + k + 1]); parts.Add(b); }
            else parts.Add(rect.Inflate(.01));
            // Neighbouring lines share an edge; half a point of overlap is not contact.
            return parts.Any(b => marks.Any(m => b.W < 1 || b.H < 1 ? m.Box.Hits(b) : m.Box.Hits(b.W > 2 && b.H > 2 ? b.Inflate(-.5) : b)));
        }

        /// <summary>Removes the text from the places that repeat page content: properties, bookmark titles, comments elsewhere.</summary>
        private void Scrub(List<string> removed)
        {
            string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();
            var words = removed.Select(Norm).Where(s => s.Length >= 4).Distinct().OrderByDescending(s => s.Length).ToList(); if (words.Count == 0) return;
            string Clean(string s)
            {
                if (string.IsNullOrEmpty(s)) return s; var n = Norm(s); var r = n;
                foreach (var w in words)
                {
                    if (n.Length >= 4 && w.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return "[redacted]";
                    for (int i; (i = r.IndexOf(w, StringComparison.OrdinalIgnoreCase)) >= 0;) r = r.Substring(0, i) + "[redacted]" + r.Substring(i + w.Length);
                }
                return r == n ? s : r;
            }
            var info = Cos.Dict(Cos.Trailer, "Info");
            if (info != null) foreach (var k in info.Items.Keys.ToList()) if (Cos.Get(info, k) is CosString v && Clean(v.Text) is string c && c != v.Text) { info.SetText(k, c); if (info.Owner > 0) Cos.Touch(info); else Cos.Touch(Cos.Trailer); }
            if (Cos.Stream(Cos.Catalog, "Metadata") is CosStream ms)
            {
                var t = Norm(Encoding.UTF8.GetString(Cos.Decode(ms))); if (words.Any(w => t.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf(System.Security.SecurityElement.Escape(w), StringComparison.OrdinalIgnoreCase) >= 0)) { Cos.Catalog["Metadata"] = null; Cos.Touch(Cos.Catalog); }
            }
            var seen = new HashSet<CosDict>(); var stack = new Stack<object>(); stack.Push(Cos.Get(Cos.Dict(Cos.Catalog, "Outlines"), "First"));
            while (stack.Count > 0)
            {
                if (!(stack.Pop() is CosDict d) || !seen.Add(d)) continue;
                var t = Cos.Text(d, "Title"); var c = Clean(t); if (c != t) { d.SetText("Title", c); Cos.Touch(d); }
                stack.Push(Cos.Get(d, "Next")); stack.Push(Cos.Get(d, "First"));
            }
            var fonts = new Fonts.FontSet(Cos);
            for (int i = 0, n = AllPages().Count; i < n; i++)
            {
                List<PdfAnnotation> loaded = null; int k = -1;
                foreach (var a in AnnotDicts(i).ToList())
                {
                    k++; var d = a.Value; var kind = KindOf(d); if (kind == AnnotationKind.Widget) continue; bool changed = false, drawn = false;
                    foreach (var key in new[] { "Contents", "Subj" }) { var t = Cos.Text(d, key); var c = Clean(t); if (c != t) { d.SetText(key, c); changed = true; } }
                    var ap = Cos.Dict(d, "AP"); if (ap != null) foreach (var f in Appearances(ap)) { var s = new ShownText(this, null); s.RunStream(f, Mx.Identity); if (s.Texts.Concat(new[] { s.Shown.AllText }).Any(t => Clean(t) != t)) drawn = true; }
                    if (!changed && !drawn) continue; if (changed || Cos.Text(d, "RC") is string rc && Clean(rc) != rc) d["RC"] = null;
                    if (ap != null && (kind == AnnotationKind.FreeText || kind == AnnotationKind.Callout))
                    {
                        var id = AnnotId(i, k, a.Key, d); loaded = loaded ?? LoadAnnotations(i).ToList(); var cur = loaded.FirstOrDefault(x => x.Id == id);
                        d["AP"] = null; if (cur != null) { cur = DeepClone(cur); cur.Contents = Cos.Text(d, "Contents") ?? ""; WriteBody(d, cur, fonts); }
                    }
                    else if (drawn)
                    {
                        // The picture of a stamp or another program's comment: its lettering goes, its shapes stay.
                        CosDict Bare(CosDict m) { var o = new CosDict(); foreach (var kv in m.Items) { var v = Cos.Resolve(kv.Value); o[kv.Key] = v is CosStream s ? new TextStripper(this).RunStream(s, Mx.Identity) ?? kv.Value : v is CosDict sub ? Bare(sub) : kv.Value; } return o; }
                        d["AP"] = Bare(ap);
                    }
                    if (d.Owner > 0) Cos.Touch(d); else Cos.Touch(NeedPage(i));
                }
            }
            fonts.Finish();
        }

        private IEnumerable<CosStream> Appearances(CosDict ap, int depth = 0)
        {
            foreach (var v in ap.Items.Values) { var o = Cos.Resolve(v); if (o is CosStream s) yield return s; else if (o is CosDict d && depth < 3) foreach (var x in Appearances(d, depth + 1)) yield return x; }
        }
        private sealed class TextStripper : ContentRewriter
        {
            public TextStripper(PdfDocument d) : base(d) { VisitMasks = true; }
            protected override List<ContentOp> OnText(TextOp t, Level l) { Dirty(l); var r = t.Prefix(); r.Add(t.Without(x => true)); return r; }
            protected override ContentOp OnMarkedEnd(ContentOp begin, Level l) => begin.Name == "BDC" ? new ContentOp("BMC", begin.Args[0]) : null;
        }

        /// <summary>Whether the renderer still finds characters under the marks.</summary>
        private bool TextUnder(int page, List<Mark> marks)
        {
            var t = LoadText(page);
            for (int i = 0; i < t.Chars.Length; i++)
            {
                var b = t.Boxes[i]; if (b.Width <= 0 || b.Height <= 0 || char.IsWhiteSpace(t.Chars[i])) continue;
                b.Inflate(-b.Width * .2f, -b.Height * .3f); if (marks.Any(m => m.Rect.IntersectsWith(b))) return true;
            }
            return false;
        }

        /// <summary>Replaces the page content by an image of it with the areas painted over.</summary>
        private void MakePicture(int index, List<Mark> marks)
        {
            var g = Geometry(index); float scale = (float)Math.Min(200 / 72.0, 6000 / Math.Max(g.Width, g.Height));
            int w = Math.Max(1, (int)Math.Round(g.Width * scale)), h = Math.Max(1, (int)Math.Round(g.Height * scale));
            using (var bmp = Render(index, scale, new Rectangle(0, 0, w, h), 0, RenderFlags.None, CancellationToken.None))
            {
                using (var gr = Graphics.FromImage(bmp))
                    foreach (var m in marks) using (var br = new SolidBrush(m.Fill)) { var r = m.Rect; gr.FillRectangle(br, Rectangle.FromLTRB((int)Math.Floor(r.Left * scale) - 1, (int)Math.Floor(r.Top * scale) - 1, (int)Math.Ceiling(r.Right * scale) + 1, (int)Math.Ceiling(r.Bottom * scale) + 1)); }
                var page = NeedPage(index);
                page["Resources"] = new CosDict().Set("XObject", new CosDict().Set("Im0", AddImageObject(bmp))); foreach (var k in new[] { "Group", "StructParents" }) page[k] = null;
                page["Contents"] = Cos.Add(CosStream.Flate(null, CosText.Latin1.GetBytes("q " + M(new Mx(g.Width, 0, 0, g.Height, 0, 0) * g.UprightFrame(new RectangleF(0, 0, g.Width, g.Height))) + "/Im0 Do Q\n"))); Cos.Touch(page);
            }
        }
    }
}
