using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using Leafline.Core.Cos;
using Leafline.Core.Fonts;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        private sealed class Found { public int Page, Index, Num; public CosDict Dict; public PdfAnnotation Current; }

        private Found FindAnnotation(string id, int hint)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Found On(int page)
            {
                var cur = LoadAnnotations(page).FirstOrDefault(a => a.Id == id);
                if (cur == null) return null;
                var l = AnnotDicts(page);
                for (int i = 0; i < l.Count; i++) if (AnnotId(page, i, l[i].Key, l[i].Value) == id) return new Found { Page = page, Index = i, Num = l[i].Key, Dict = l[i].Value, Current = cur };
                return null;
            }
            int n = AllPages().Count;
            var f = hint >= 0 && hint < n ? On(hint) : null;
            if (f != null) return f;
            if (_idOwner.TryGetValue(id, out int num) && Cos.Resolve(new CosRef(num)) is CosDict d && d["P"] is CosRef pr && PageIndex(pr.Num) is int p && p >= 0 && (f = On(p)) != null) return f;
            for (int i = 0; i < n; i++) if (i != hint && (f = On(i)) != null) return f;
            return null;
        }
        private Found NeedAnnotation(string id, int hint) => FindAnnotation(id, hint) ?? throw new PdfException("This comment no longer exists.");

        /// <summary>The page's /Annots array, created when missing. The caller touches it.</summary>
        internal CosArray OwnAnnots(CosDict page)
        {
            var a = Cos.Array(page, "Annots");
            if (a == null) { a = new CosArray(); page["Annots"] = a; Cos.Touch(page); }
            if (a.Owner > 0) Cos.Touch(a); else Cos.Touch(page);
            return a;
        }

        /// <summary>Turns an inline annotation into an object of its own and fixes its id in /NM.</summary>
        private CosRef MakeIndirect(Found f, string id)
        {
            if (f.Num == 0)
            {
                var arr = OwnAnnots(NeedPage(f.Page));
                int at = -1, k = -1;
                for (int i = 0; i < arr.Count; i++) if (Cos.Resolve(arr[i]) is CosDict && ++k == f.Index) { at = i; break; }
                var r = Cos.Add(f.Dict); arr[at] = r; f.Num = r.Num;
            }
            Cos.Touch(f.Dict);
            f.Dict.SetText("NM", id); _idOwner[id] = f.Num;
            return new CosRef(f.Num);
        }

        // ------------------------------------------------------------ add, update, delete

        PdfAnnotation IPdfAnnotations.Add(PdfAnnotation input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            Require(PdfPermissions.Annotate, "adding comments");
            CheckPage(input.Page);
            if (input.Kind == AnnotationKind.Unknown || input.Kind == AnnotationKind.Popup || input.Kind == AnnotationKind.Widget) throw new PdfException("This kind of comment cannot be created.");
            var a = DeepClone(input);
            Edit("Add " + LabelFor(a.Kind), Change(ChangeKind.Annotations, a.Page), () =>
            {
                a.Id = Guid.NewGuid().ToString("N");
                var page = NeedPage(a.Page); var fonts = new FontSet(Cos);
                var d = new CosDict().SetName("Type", "Annot").Set("P", new CosRef(PageNum(a.Page))).SetText("NM", a.Id).SetText("CreationDate", CosText.Date(DateTime.Now));
                var r = Cos.Add(d); _idOwner[a.Id] = r.Num;
                Found parent = null;
                if (a.ReplyToId != null)
                {
                    parent = NeedAnnotation(a.ReplyToId, a.Page);
                    if (parent.Page != a.Page) throw new PdfException("A reply must be on the same page as its comment.");
                    a.Kind = AnnotationKind.Note; a.Bounds = new RectangleF(parent.Current.Bounds.Location, new SizeF(20, 20));
                    d["IRT"] = MakeIndirect(parent, parent.Current.Id); d.SetName("RT", "R");
                }
                NormaliseGeometry(a, null);
                WriteCommon(d, a);
                WriteBody(d, a, fonts);
                OwnAnnots(page).Add(r);
                if (!string.IsNullOrEmpty(a.ReviewStatus)) AddState(page, a.Page, r, a);
                fonts.Finish();
            });
            return Read(() => DeepClone(LoadAnnotations(a.Page).First(x => x.Id == a.Id)));
        }

        void IPdfAnnotations.Update(PdfAnnotation input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            Require(PdfPermissions.Annotate, "changing comments");
            CheckPage(input.Page);
            var a = DeepClone(input); int from = a.Page;
            var ev = Change(ChangeKind.Annotations, a.Page);
            lock (_sync) { var f0 = NeedAnnotation(a.Id, a.Page); if (f0.Page != a.Page) { from = f0.Page; ev = Change(ChangeKind.Annotations, from, a.Page); } }
            Edit("Change " + LabelFor(a.Kind), ev, () =>
            {
                var f = NeedAnnotation(a.Id, from); var old = f.Current; var d = f.Dict;
                if (old.Locked && a.Locked) throw new PdfException("This comment is locked.");
                if (a.Kind != old.Kind) throw new PdfException("The kind of a comment cannot be changed.");
                var r = MakeIndirect(f, a.Id);
                bool moved = f.Page != a.Page;
                if (moved)
                {
                    var src = OwnAnnots(NeedPage(f.Page)); src.Items.RemoveAll(x => x is CosRef xr && xr.Num == r.Num);
                    OwnAnnots(NeedPage(a.Page)).Add(r); d["P"] = new CosRef(PageNum(a.Page)); d["Popup"] = null;
                }
                // Only moved: everything another program stored, such as a cloudy border, keeps its shape.
                var step = new SizeF(a.Bounds.X - old.Bounds.X, a.Bounds.Y - old.Bounds.Y);
                bool pure = !moved && a.Kind != AnnotationKind.Link && Math.Abs(a.Bounds.Width - old.Bounds.Width) < .01f && Math.Abs(a.Bounds.Height - old.Bounds.Height) < .01f && !float.IsNaN(step.Width + step.Height) && !float.IsInfinity(step.Width + step.Height)
                    && (SamePoints(a.Strokes, old.Strokes, SizeF.Empty) || SamePoints(a.Strokes, old.Strokes, step)) && (SameQuads(a.Quads, old.Quads, SizeF.Empty) || SameQuads(a.Quads, old.Quads, step));
                NormaliseGeometry(a, old);
                bool style = moved || a.Color.ToArgb() != old.Color.ToArgb() || a.FillColor?.ToArgb() != old.FillColor?.ToArgb() || a.Opacity != old.Opacity || a.BorderWidth != old.BorderWidth
                    || a.FontName != old.FontName || a.FontSize != old.FontSize || a.TextColor.ToArgb() != old.TextColor.ToArgb() || a.Image != null || a.AttachmentPath != null
                    || a.Kind == AnnotationKind.Stamp && a.StampName != old.StampName || a.Kind == AnnotationKind.Note && (a.IconName ?? old.IconName) != old.IconName || DashOps(a) != DashOps(old) || a.Kind == AnnotationKind.Redaction && (a.OverlayText ?? "") != (old.OverlayText ?? "") || a.OverlayRepeat != old.OverlayRepeat
                    || (a.Kind == AnnotationKind.FreeText || a.Kind == AnnotationKind.Callout) && a.Contents != old.Contents;
                var shift = new SizeF(a.Bounds.X - old.Bounds.X, a.Bounds.Y - old.Bounds.Y);
                if (pure) shift = step;
                bool geometry = !pure && !SameShape(a, old, shift), translated = !geometry && (Math.Abs(shift.Width) > 1e-4 || Math.Abs(shift.Height) > 1e-4);
                WriteCommon(d, a);
                if (a.Kind == AnnotationKind.Link) WriteBody(d, a, null);
                else if (style || geometry)
                {
                    bool keepAp = !style && (a.Kind == AnnotationKind.Stamp || a.Kind == AnnotationKind.Unknown || a.Kind == AnnotationKind.FileAttachment || a.Kind == AnnotationKind.Note)
                        || a.Kind == AnnotationKind.Unknown || a.Kind == AnnotationKind.Stamp && a.Image == null && a.StampName == old.StampName && Cos.Get(d, "AP") != null;
                    if (keepAp)
                    {
                        // The appearance scales with the rectangle.
                        d["Rect"] = Geometry(a.Page).ToUserBox(a.Bounds).ToCos();
                        if (a.Opacity != old.Opacity) SetApOpacity(d, a.Opacity);
                    }
                    else { var fonts = new FontSet(Cos); WriteBody(d, a, fonts); fonts.Finish(); }
                }
                else if (translated) Translate(d, Geometry(a.Page), shift);
                if ((a.ReviewStatus ?? "") != (old.ReviewStatus ?? "")) AddState(NeedPage(a.Page), a.Page, r, a);
            });
        }

        void IPdfAnnotations.Delete(string id)
        {
            Require(PdfPermissions.Annotate, "deleting comments");
            Found f;
            lock (_sync) { CheckOpen(); f = NeedAnnotation(id, -1); }
            Edit("Delete " + LabelFor(f.Current.Kind), Change(ChangeKind.Annotations, f.Page), () =>
            {
                f = NeedAnnotation(id, f.Page);
                if (f.Current.Locked) throw new PdfException("This comment is locked.");
                var arr = OwnAnnots(NeedPage(f.Page));
                if (f.Num == 0) { arr.Items.Remove(arr.Items.First(x => ReferenceEquals(Cos.Resolve(x), f.Dict))); return; }
                RemoveAnnotations(arr, new HashSet<int> { f.Num });
            });
        }

        /// <summary>Removes annotations with their popups, replies and state records.</summary>
        internal void RemoveAnnotations(CosArray arr, HashSet<int> gone)
        {
            for (bool more = true; more;)
            {
                more = false;
                foreach (var x in arr.Items)
                    if (x is CosRef r && !gone.Contains(r.Num) && Cos.Resolve(x) is CosDict d
                        && (d["IRT"] is CosRef ir && gone.Contains(ir.Num) || d["Parent"] is CosRef pr && gone.Contains(pr.Num) && Cos.Name(d, "Subtype") == "Popup")) { gone.Add(r.Num); more = true; }
            }
            arr.Items.RemoveAll(x => x is CosRef r && gone.Contains(r.Num));
        }

        private static string LabelFor(AnnotationKind k)
        {
            switch (k)
            {
                case AnnotationKind.StrikeOut: return "strikethrough"; case AnnotationKind.FreeText: return "text box"; case AnnotationKind.Ink: return "drawing";
                case AnnotationKind.PolyLine: return "connected lines"; case AnnotationKind.FileAttachment: return "attachment"; case AnnotationKind.Redaction: return "redaction mark";
                case AnnotationKind.Unknown: return "comment"; default: return k.ToString().ToLowerInvariant();
            }
        }

        // ------------------------------------------------------------ geometry

        private static bool IsMarkup(AnnotationKind k) => k == AnnotationKind.Highlight || k == AnnotationKind.Underline || k == AnnotationKind.StrikeOut || k == AnnotationKind.Squiggly || k == AnnotationKind.Redaction;
        private static bool HasPoints(AnnotationKind k) => k == AnnotationKind.Ink || k == AnnotationKind.Line || k == AnnotationKind.Arrow || k == AnnotationKind.Polygon || k == AnnotationKind.PolyLine;

        private static bool Close(PointF a, PointF b, SizeF s) => Math.Abs(a.X - b.X - s.Width) < .01f && Math.Abs(a.Y - b.Y - s.Height) < .01f;
        private static bool SamePoints(List<PointF[]> a, List<PointF[]> b, SizeF s) =>
            (a?.Count ?? 0) == (b?.Count ?? 0) && (a == null || !a.Where((x, i) => x.Length != b[i].Length || x.Where((p, k) => !Close(p, b[i][k], s)).Any()).Any());
        private static bool SameQuads(RectangleF[] a, RectangleF[] b, SizeF s) =>
            (a?.Length ?? 0) == (b?.Length ?? 0) && (a == null || !a.Where((q, i) => !Close(q.Location, b[i].Location, s) || Math.Abs(q.Width - b[i].Width) > .01f || Math.Abs(q.Height - b[i].Height) > .01f).Any());
        private static bool SameShape(PdfAnnotation a, PdfAnnotation b, SizeF s) =>
            Math.Abs(a.Bounds.Width - b.Bounds.Width) < .01f && Math.Abs(a.Bounds.Height - b.Bounds.Height) < .01f && SamePoints(a.Strokes, b.Strokes, s) && SameQuads(a.Quads, b.Quads, s);

        private static PointF Map(PointF p, RectangleF from, RectangleF to) => new PointF(
            from.Width > 0 ? to.X + (p.X - from.X) * to.Width / from.Width : to.X + p.X - from.X, from.Height > 0 ? to.Y + (p.Y - from.Y) * to.Height / from.Height : to.Y + p.Y - from.Y);

        /// <summary>Makes bounds, quads and points agree. When only the bounds were changed, the rest follows them.</summary>
        private void NormaliseGeometry(PdfAnnotation a, PdfAnnotation old)
        {
            foreach (var v in new[] { a.Bounds.X, a.Bounds.Y, a.Bounds.Width, a.Bounds.Height, a.BorderWidth, a.Opacity, a.FontSize })
                if (float.IsNaN(v) || float.IsInfinity(v)) throw new PdfException("The position of the comment is not valid.");
            if (a.Bounds.Width < 0) a.Bounds = new RectangleF(a.Bounds.Right, a.Bounds.Y, -a.Bounds.Width, a.Bounds.Height);
            if (a.Bounds.Height < 0) a.Bounds = new RectangleF(a.Bounds.X, a.Bounds.Bottom, a.Bounds.Width, -a.Bounds.Height);
            a.Opacity = Math.Max(0, Math.Min(1, a.Opacity)); a.BorderWidth = Math.Max(0, Math.Min(200, a.BorderWidth)); a.FontSize = a.FontSize <= 0 ? 12 : Math.Min(1000, a.FontSize);
            if (old != null && a.Bounds != old.Bounds)
            {
                if (HasPoints(a.Kind) && old.Strokes != null && SamePoints(a.Strokes, old.Strokes, SizeF.Empty)) a.Strokes = a.Strokes.Select(s => s.Select(p => Map(p, old.Bounds, a.Bounds)).ToArray()).ToList();
                if (IsMarkup(a.Kind) && old.Quads != null && SameQuads(a.Quads, old.Quads, SizeF.Empty))
                    a.Quads = a.Quads.Select(q => { var p = Map(q.Location, old.Bounds, a.Bounds); var e = Map(new PointF(q.Right, q.Bottom), old.Bounds, a.Bounds); return RectangleF.FromLTRB(p.X, p.Y, e.X, e.Y); }).ToArray();
            }
            if (IsMarkup(a.Kind))
            {
                if (a.Quads == null || a.Quads.Length == 0) a.Quads = new[] { a.Bounds };
                a.Quads = a.Quads.Where(q => q.Width > 0 && q.Height > 0).ToArray();
                if (a.Quads.Length == 0) throw new PdfException("Nothing is selected.");
                a.Bounds = a.Quads.Aggregate(RectangleF.Union);
            }
            if (HasPoints(a.Kind))
            {
                a.Strokes = a.Strokes?.Where(s => s != null && s.Length > 0).ToList();
                if (a.Strokes == null || a.Strokes.Count == 0)
                {
                    if ((a.Kind == AnnotationKind.Line || a.Kind == AnnotationKind.Arrow) && a.Bounds.Width + a.Bounds.Height > 0)
                        a.Strokes = new List<PointF[]> { new[] { new PointF(a.Bounds.Left, a.Bounds.Bottom), new PointF(a.Bounds.Right, a.Bounds.Top) } };
                    else throw new PdfException("The drawing has no points.");
                }
                if (a.Kind != AnnotationKind.Ink) a.Strokes = new List<PointF[]> { a.Strokes[0] };
                int min = a.Kind == AnnotationKind.Ink ? 1 : a.Kind == AnnotationKind.Polygon ? 3 : 2;
                if (a.Strokes[0].Length < min) throw new PdfException("The drawing has too few points.");
                float x0 = a.Strokes.Min(s => s.Min(p => p.X)), x1 = a.Strokes.Max(s => s.Max(p => p.X)), y0 = a.Strokes.Min(s => s.Min(p => p.Y)), y1 = a.Strokes.Max(s => s.Max(p => p.Y));
                if (a.Kind == AnnotationKind.Ink)
                    foreach (var s in a.Strokes)        // the smoothed curve can swing past the points
                        for (int i = 0; s.Length > 2 && i < s.Length - 1; i++)
                        {
                            PointF p0 = s[Math.Max(0, i - 1)], p1 = s[i], p2 = s[i + 1], p3 = s[Math.Min(s.Length - 1, i + 2)];
                            foreach (var q in new[] { new PointF(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6), new PointF(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6) })
                            { x0 = Math.Min(x0, q.X); x1 = Math.Max(x1, q.X); y0 = Math.Min(y0, q.Y); y1 = Math.Max(y1, q.Y); }
                        }
                float pad = a.BorderWidth / 2 + 1 + (a.Kind == AnnotationKind.Arrow ? HeadLength(a.BorderWidth) * .6f : 0) + (a.Kind == AnnotationKind.Polygon || a.Kind == AnnotationKind.PolyLine ? a.BorderWidth : 0);
                a.Bounds = RectangleF.FromLTRB(x0 - pad, y0 - pad, x1 + pad, y1 + pad);
            }
            if (a.Kind == AnnotationKind.Note || a.Kind == AnnotationKind.FileAttachment) { if (a.Bounds.Width < 4 || a.Bounds.Height < 4) a.Bounds = new RectangleF(a.Bounds.Location, new SizeF(20, 20)); }
            else if (a.Kind == AnnotationKind.Stamp && a.Bounds.Width <= 0)
            {
                var s = a.Image != null ? new SizeF(a.Image.Width * .75f, a.Image.Height * .75f) : new SizeF(150, 50);
                float k = Math.Min(1, 200 / Math.Max(s.Width, 1)); a.Bounds = new RectangleF(a.Bounds.Location, new SizeF(s.Width * k, s.Height * k));
            }
            if (a.Bounds.Width < 1) a.Bounds = new RectangleF(a.Bounds.X, a.Bounds.Y, 1, a.Bounds.Height);
            if (a.Bounds.Height < 1) a.Bounds = new RectangleF(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, 1);
        }

        private void Translate(CosDict d, PageGeometry g, SizeF s)
        {
            g.ToUser.Apply(0, 0, out var ox, out var oy); g.ToUser.Apply(s.Width, s.Height, out var x, out var y);
            double dx = x - ox, dy = y - oy;
            CosArray Moved(CosArray a) { var n = Cos.Nums(a); for (int i = 0; i < n.Length; i++) n[i] = Math.Round(n[i] + (i % 2 == 0 ? dx : dy), 4); return CosArray.Of(n); }
            foreach (var k in new[] { "Rect", "QuadPoints", "L", "Vertices", "CL" }) if (Cos.Array(d, k) is CosArray a) d[k] = Moved(a);
            if (Cos.Array(d, "InkList") is CosArray ink) d["InkList"] = new CosArray(ink.Items.Select(i => (object)Moved(Cos.Resolve(i) as CosArray ?? new CosArray())));
        }

        // ------------------------------------------------------------ dictionaries

        private void WriteCommon(CosDict d, PdfAnnotation a)
        {
            d.SetText("M", CosText.Date(DateTime.Now));
            if (a.Kind == AnnotationKind.Link) return;
            if ((a.Subject ?? "") != (Cos.Text(d, "Subj") ?? "")) d.SetText("Subj", string.IsNullOrEmpty(a.Subject) ? null : a.Subject);
            var was = Cos.Text(d, "Contents");
            d.SetText("T", string.IsNullOrEmpty(a.Author) ? null : a.Author).SetText("Contents", a.Contents ?? "");
            if (was != a.Contents) d["RC"] = null;      // rich text would override the new plain text
            if (a.Opacity < 1 || d.Has("CA")) d["CA"] = Math.Round(a.Opacity, 4);
            int f = Cos.Int(d, "F");
            if (!d.Has("Subtype")) f = a.ReplyToId != null ? 30 : a.Kind == AnnotationKind.Note && Geometry(a.Page).Rotation == 0 ? 28 : 4;
            d["F"] = (long)(a.Locked ? f | 128 : f & ~128);
        }

        private void AddState(CosDict page, int pageIndex, CosRef target, PdfAnnotation a)
        {
            var t = (CosDict)Cos.Resolve(target);
            var by = string.IsNullOrEmpty(a.StatusAuthor) ? Cos.Text(t, "T") : a.StatusAuthor; var id = Guid.NewGuid().ToString("N"); var status = string.IsNullOrEmpty(a.ReviewStatus) ? "None" : a.ReviewStatus;
            if (!new[] { "Accepted", "Rejected", "Completed", "Cancelled", "None" }.Contains(status)) throw new PdfException("\"" + status + "\" is not a review status.");
            var arr = OwnAnnots(page);
            // One record is enough for us: drop our author's earlier ones.
            var gone = new HashSet<int>();
            foreach (var x in arr.Items) if (x is CosRef r && Cos.Resolve(x) is CosDict sd && IsStateReply(sd) && sd["IRT"] is CosRef ir && ir.Num == target.Num && Cos.Text(sd, "StateModel") != "Marked" && Cos.Text(sd, "T") == by) gone.Add(r.Num);
            arr.Items.RemoveAll(x => x is CosRef r && gone.Contains(r.Num));
            var d = new CosDict().SetName("Type", "Annot").SetName("Subtype", "Text").Set("Rect", Cos.Resolve(t["Rect"])).Set("P", new CosRef(PageNum(pageIndex))).SetText("NM", id)
                .Set("F", 30L).Set("IRT", target).SetText("StateModel", "Review").SetText("State", status).SetText("T", by).SetText("Contents", status + " set by " + (by ?? "reviewer"))
                .SetText("M", CosText.Date(DateTime.Now)).SetText("CreationDate", CosText.Date(DateTime.Now));
            arr.Add(Cos.Add(d));
        }

        // ------------------------------------------------------------ appearances

        private static float HeadLength(float w) => 6 + 3 * w;

        private sealed class Canvas
        {
            public readonly StringBuilder Ops = new StringBuilder(); public readonly CosDict Res = new CosDict();
            public RectangleF Outer;
            public double X(double px) => px - Outer.Left;
            public double Y(double py) => Outer.Bottom - py;
            public Canvas Add(string s) { Ops.Append(s); return this; }
            public string Pt(PointF p) => Mx.N(Math.Round(X(p.X), 3)) + " " + Mx.N(Math.Round(Y(p.Y), 3)) + " ";
            public string Rect(RectangleF r) => Mx.N(Math.Round(X(r.Left), 3)) + " " + Mx.N(Math.Round(Y(r.Bottom), 3)) + " " + Mx.N(Math.Round(r.Width, 3)) + " " + Mx.N(Math.Round(r.Height, 3)) + " re ";
        }

        private static string Ellipse(double cx, double cy, double rx, double ry)
        {
            const double K = .5522847498; string N(double v) => Mx.N(Math.Round(v, 3)) + " ";
            return N(cx + rx) + N(cy) + "m " + N(cx + rx) + N(cy + K * ry) + N(cx + K * rx) + N(cy + ry) + N(cx) + N(cy + ry) + "c "
                + N(cx - K * rx) + N(cy + ry) + N(cx - rx) + N(cy + K * ry) + N(cx - rx) + N(cy) + "c " + N(cx - rx) + N(cy - K * ry) + N(cx - K * rx) + N(cy - ry) + N(cx) + N(cy - ry) + "c "
                + N(cx + K * rx) + N(cy - ry) + N(cx + rx) + N(cy - K * ry) + N(cx + rx) + N(cy) + "c h ";
        }

        private CosArray UserPoints(PageGeometry g, IEnumerable<PointF> pts)
        {
            var a = new CosArray();
            foreach (var p in pts) { g.ToUser.Apply(p.X, p.Y, out var x, out var y); a.Add(Math.Round(x, 4)); a.Add(Math.Round(y, 4)); }
            return a;
        }

        private static string DashOps(PdfAnnotation a) => a.Dash == null || a.Dash.Length == 0 || !(a.Dash.Sum() > 0) || a.Dash.Any(x => !(x >= 0)) ? "" : "[" + string.Join(" ", a.Dash.Select(x => Mx.N(x))) + "] 0 d ";
        private static CosDict BorderStyle(PdfAnnotation a)
        {
            var b = new CosDict().SetName("Type", "Border").Set("W", Math.Round(a.BorderWidth, 4)); return DashOps(a) == "" ? b.SetName("S", "S") : b.SetName("S", "D").Set("D", CosArray.Of(a.Dash.Select(x => (double)x).ToArray()));
        }
        /// <summary>Text for a redacted area, drawn from its lower left corner.</summary>
        private static string Overlay(FontSet fonts, PdfAnnotation a, SizeF box, Color color)
        {
            if (string.IsNullOrWhiteSpace(a.OverlayText) || box.Width < 2 || box.Height < 2) return "";
            double pad = Math.Min(2, box.Width * .05), room = box.Width - 2 * pad, size = Math.Min(a.FontSize > 0 ? a.FontSize : 10, box.Height / FontSet.LineHeight); var text = a.OverlayText.Trim();
            List<TextLine> lines;
            for (; ; size *= .9)
            {
                lines = fonts.Layout(text, "Helvetica", size, room);
                if (size < 2 || lines.Count * size * FontSet.LineHeight <= box.Height + .01 && lines.Count <= text.Split('\n').Length + (int)(box.Height / size / 2)) break;
            }
            if (a.OverlayRepeat)
            {
                double one = fonts.Layout(text.Replace('\n', ' ') + "   ", "Helvetica", size, 0).Max(l => l.Width); int across = Math.Max(1, Math.Min(500, (int)(room / Math.Max(.5, one)))), down = Math.Max(1, Math.Min(500, (int)(box.Height / (size * FontSet.LineHeight))));
                if (one <= room) { var row = string.Join("   ", Enumerable.Repeat(text.Replace('\n', ' '), across)); lines = Enumerable.Repeat(fonts.Layout(row, "Helvetica", size, 0)[0], down).ToList(); }
            }
            var o = new StringBuilder("q 0 0 " + Mx.N(box.Width) + " " + Mx.N(box.Height) + " re W n " + Rgb(color, false)); double y = (box.Height + lines.Count * size * FontSet.LineHeight) / 2 - size * FontSet.Ascent;
            foreach (var l in lines) { FontSet.Show(o, l, size, Math.Max(pad, (box.Width - l.Width) / 2), y); y -= size * FontSet.LineHeight; }
            return o.Append("Q\n").ToString();
        }

        /// <summary>Writes the kind-specific keys, /Rect and the appearance stream.</summary>
        private void WriteBody(CosDict d, PdfAnnotation a, FontSet fonts)
        {
            var g = Geometry(a.Page); var c = new Canvas { Outer = a.Bounds }; bool multiply = false;
            float w = a.BorderWidth; bool stroke = w > 0;
            string pen = Rgb(a.Color, true) + Mx.N(w) + " w " + DashOps(a);
            void Style(bool fill) { d["C"] = RgbArray(a.Color); d["IC"] = fill && a.FillColor != null ? RgbArray(a.FillColor.Value) : null; d["BS"] = BorderStyle(a); d["Border"] = null; }
            string Paint(bool close) => a.FillColor != null ? (stroke ? "B\n" : "f\n") : stroke ? "S\n" : "n\n";
            string paintSetup = (a.FillColor != null ? Rgb(a.FillColor.Value, false) : "") + (stroke ? pen : "");
            switch (a.Kind)
            {
                case AnnotationKind.Highlight: case AnnotationKind.Underline: case AnnotationKind.StrikeOut: case AnnotationKind.Squiggly: case AnnotationKind.Redaction:
                {
                    d.SetName("Subtype", a.Kind == AnnotationKind.Redaction ? "Redact" : a.Kind.ToString());
                    d["C"] = RgbArray(a.Color);
                    d["QuadPoints"] = new CosArray(a.Quads.SelectMany(q => UserPoints(g, new[] { new PointF(q.Left, q.Top), new PointF(q.Right, q.Top), new PointF(q.Left, q.Bottom), new PointF(q.Right, q.Bottom) }).Items));
                    if (a.Kind == AnnotationKind.Redaction)
                    {
                        bool over = !string.IsNullOrWhiteSpace(a.OverlayText); d.SetText("OverlayText", over ? a.OverlayText : null).SetText("DA", over ? Rgb(a.TextColor, false) + "/Helv " + Mx.N(a.FontSize) + " Tf" : null); d["Q"] = over ? (object)1L : null; d["Repeat"] = over && a.OverlayRepeat ? (object)true : null;
                        d["IC"] = RgbArray(a.FillColor ?? Color.Black); c.Outer = RectangleF.Inflate(a.Bounds, 1, 1); }
                    if (a.Kind == AnnotationKind.Squiggly || a.Kind == AnnotationKind.Underline) c.Outer = RectangleF.FromLTRB(a.Bounds.Left, a.Bounds.Top, a.Bounds.Right, a.Bounds.Bottom + 1);
                    multiply = a.Kind == AnnotationKind.Highlight;
                    if (multiply) { c.Add(Rgb(a.Color, false)); foreach (var q in a.Quads) c.Add(c.Rect(q)); c.Add("f\n"); break; }
                    foreach (var q in a.Quads)
                    {
                        float t = Math.Max(.5f, q.Height * .06f);
                        if (a.Kind == AnnotationKind.Redaction) c.Add("/GH gs " + Rgb(a.FillColor ?? Color.Black, false) + c.Rect(q) + "f /GO gs " + Rgb(a.Color, true) + "1 w " + c.Rect(q) + "S\n" + (Overlay(fonts, a, q.Size, a.Color) is string ov && ov != "" ? "q 1 0 0 1 " + c.Pt(new PointF(q.Left, q.Bottom)) + "cm " + ov + "Q\n" : ""));
                        else if (a.Kind == AnnotationKind.Squiggly)
                        {
                            float y = q.Bottom - t, step = Math.Max(1.5f, q.Height * .12f); bool up = false;
                            c.Add(Rgb(a.Color, true) + Mx.N(t * .8) + " w " + c.Pt(new PointF(q.Left, y)) + "m ");
                            for (float x = q.Left + step; x <= q.Right; x += step, up = !up) c.Add(c.Pt(new PointF(x, up ? y : y - step)) + "l ");
                            c.Add("S\n");
                        }
                        else
                        {
                            float y = a.Kind == AnnotationKind.Underline ? q.Bottom - q.Height * .08f : q.Bottom - q.Height * .4f;
                            c.Add(Rgb(a.Color, true) + Mx.N(t) + " w " + c.Pt(new PointF(q.Left, y)) + "m " + c.Pt(new PointF(q.Right, y)) + "l S\n");
                        }
                    }
                    if (a.Kind == AnnotationKind.Redaction) c.Res["ExtGState"] = new CosDict().Set("GH", new CosDict().Set("ca", .25)).Set("GO", new CosDict().Set("ca", 1L));
                    break;
                }
                case AnnotationKind.Rectangle:
                    d.SetName("Subtype", "Square"); Style(true);
                    c.Add(paintSetup + c.Rect(RectangleF.Inflate(a.Bounds, -Math.Min(w, a.Bounds.Width) / 2, -Math.Min(w, a.Bounds.Height) / 2)) + Paint(true)); break;
                case AnnotationKind.Ellipse:
                    d.SetName("Subtype", "Circle"); Style(true);
                    c.Add(paintSetup + Ellipse(a.Bounds.Width / 2, a.Bounds.Height / 2, Math.Max(.1, (a.Bounds.Width - w) / 2), Math.Max(.1, (a.Bounds.Height - w) / 2)) + Paint(true)); break;
                case AnnotationKind.Ink:
                    d.SetName("Subtype", "Ink"); Style(false);
                    d["InkList"] = new CosArray(a.Strokes.Select(s => (object)UserPoints(g, s)));
                    c.Add("1 J 1 j " + pen); foreach (var s in a.Strokes) c.Add(Smooth(c, s)); c.Add("S\n"); break;
                case AnnotationKind.Line: case AnnotationKind.Arrow:
                {
                    var p = a.Strokes[0]; PointF s = p[0], e = p[p.Length - 1];
                    d.SetName("Subtype", "Line"); Style(false);
                    var oldLe = Cos.Array(d, "LE");
                    string e0 = "None", e1 = "None";
                    if (a.Kind == AnnotationKind.Arrow)
                    {
                        e0 = (Cos.Resolve(oldLe?[0]) as CosName)?.Value ?? "None"; e1 = (Cos.Resolve(oldLe?[1]) as CosName)?.Value ?? "OpenArrow";
                        if (oldLe == null) d.SetName("IT", "LineArrow");
                    }
                    d["L"] = UserPoints(g, new[] { s, e }); d["LE"] = new CosArray(new object[] { new CosName(e0), new CosName(e1) });
                    d["LL"] = null; d["LLE"] = null; d["Cap"] = null;
                    c.Add("1 J 1 j " + pen + c.Pt(s) + "m " + c.Pt(e) + "l S\n");
                    c.Add(DashOps(a) == "" ? "" : "[] 0 d "); c.Add(Head(c, a, e0, e, s)); c.Add(Head(c, a, e1, s, e)); break;
                }
                case AnnotationKind.Polygon: case AnnotationKind.PolyLine:
                {
                    d.SetName("Subtype", a.Kind.ToString()); Style(a.Kind == AnnotationKind.Polygon); d["BE"] = null; if (Cos.Name(d, "IT") == "PolygonCloud") d["IT"] = null;
                    d["Vertices"] = UserPoints(g, a.Strokes[0]);
                    c.Add("1 J 1 j " + (a.Kind == AnnotationKind.Polygon ? paintSetup : pen));
                    for (int i = 0; i < a.Strokes[0].Length; i++) c.Add(c.Pt(a.Strokes[0][i]) + (i == 0 ? "m " : "l "));
                    c.Add(a.Kind == AnnotationKind.Polygon ? "h " + Paint(true) : "S\n"); break;
                }
                case AnnotationKind.Note:
                    d.SetName("Subtype", "Text"); d["C"] = RgbArray(a.Color); if (!string.IsNullOrEmpty(a.IconName)) d.SetName("Name", a.IconName); else if (!d.Has("Name")) d.SetName("Name", "Comment"); if (!d.Has("Open")) d["Open"] = false;
                    DrawNote(c, a); break;
                case AnnotationKind.FreeText: case AnnotationKind.Callout: DrawFreeText(d, a, c, g, fonts); break;
                case AnnotationKind.Stamp: DrawStamp(d, a, c, fonts); break;
                case AnnotationKind.FileAttachment: WriteAttachment(d, a); DrawPin(c, a); break;
                case AnnotationKind.Link:
                    d.SetName("Subtype", "Link"); d["Border"] = CosArray.Of(0, 0, 0); d["Rect"] = g.ToUserBox(a.Bounds).ToCos(); if (!d.Has("F")) d["F"] = 4L;
                    if (a.LinkPage >= 0 || !string.IsNullOrEmpty(a.LinkUri))
                    {
                        d["Dest"] = null; d["A"] = null;
                        if (a.LinkPage >= 0) { if (a.LinkPage >= AllPages().Count) throw new PdfException("Page " + (a.LinkPage + 1) + " does not exist."); d["Dest"] = MakeDestination(a.LinkPage, PointF.Empty); }
                        else d["A"] = UriAction(a.LinkUri);
                    }
                    else if (!d.Has("Dest") && !d.Has("A")) throw new PdfException("Enter a page or web address for the link.");
                    return;
                default: throw new PdfException("This comment cannot be changed.");
            }
            var res = c.Res;
            if (fonts?.TakeResources() is CosDict fd) res["Font"] = fd;
            var ops = c.Ops.ToString();
            if (a.Opacity < 1 || multiply)
            {
                var gs = res["ExtGState"] as CosDict ?? new CosDict(); res["ExtGState"] = gs;
                var e = new CosDict().SetName("Type", "ExtGState"); if (multiply) e.SetName("BM", "Multiply");
                if (a.Opacity < 1) e.Set("ca", Math.Round(a.Opacity, 4)).Set("CA", Math.Round(a.Opacity, 4));
                gs["G0"] = e; ops = "/G0 gs " + ops;
            }
            d["Rect"] = g.ToUserBox(c.Outer).ToCos();
            d["AP"] = new CosDict().Set("N", AddForm(ops, new Box(0, 0, c.Outer.Width, c.Outer.Height), g.UprightRotation, res));
            d["AS"] = null;
        }

        /// <summary>Applies opacity to an appearance we did not draw by wrapping it.</summary>
        private void SetApOpacity(CosDict d, float opacity)
        {
            var ap = Cos.Dict(d, "AP"); var n = Cos.Stream(ap, "N"); if (n == null) return;
            var inner = ap["N"] as CosRef;
            var old = Cos.Get(n.Dict, "LFInner") != null ? n.Dict["LFInner"] as CosRef : inner; if (old == null) return;
            var src = Cos.Resolve(old) as CosStream; if (src == null) return;
            var box = Mx.From(Cos.Nums(src.Dict, "Matrix")).Apply(Box.From(Cos.Nums(src.Dict, "BBox")));
            var res = new CosDict().Set("XObject", new CosDict().Set("Fm", old)).Set("ExtGState", new CosDict().Set("G0", new CosDict().Set("ca", Math.Round(opacity, 4)).Set("CA", Math.Round(opacity, 4))));
            var f = AddForm("/G0 gs /Fm Do\n", box, Mx.Identity, res);
            var fs = (CosStream)Cos.Resolve(f); fs.Dict["LFInner"] = old; fs.Dict["Group"] = new CosDict().SetName("S", "Transparency");
            d["AP"] = new CosDict().Set("N", f);
        }

        /// <summary>Catmull-Rom spline through the points; dots for single clicks.</summary>
        private static string Smooth(Canvas c, PointF[] p)
        {
            if (p.Length == 1) return c.Pt(p[0]) + "m " + c.Pt(new PointF(p[0].X + .01f, p[0].Y)) + "l ";
            var o = new StringBuilder(c.Pt(p[0]) + "m ");
            if (p.Length == 2) return o + c.Pt(p[1]) + "l ";
            for (int i = 0; i < p.Length - 1; i++)
            {
                PointF a = p[Math.Max(0, i - 1)], b = p[i], d = p[i + 1], e = p[Math.Min(p.Length - 1, i + 2)];
                o.Append(c.Pt(new PointF(b.X + (d.X - a.X) / 6, b.Y + (d.Y - a.Y) / 6))).Append(c.Pt(new PointF(d.X - (e.X - b.X) / 6, d.Y - (e.Y - b.Y) / 6))).Append(c.Pt(d)).Append("c ");
            }
            return o.ToString();
        }

        /// <summary>Line ending at "at", for a line that comes from "from".</summary>
        private static string Head(Canvas c, PdfAnnotation a, string style, PointF from, PointF at)
        {
            if (style == "None") return "";
            double dx = at.X - from.X, dy = at.Y - from.Y, l = Math.Sqrt(dx * dx + dy * dy); if (l < 1e-3) return "";
            dx /= l; dy /= l; double h = HeadLength(a.BorderWidth), s = h * .5;
            PointF P(double along, double side) => new PointF((float)(at.X + dx * along - dy * side), (float)(at.Y + dy * along + dx * side));
            bool closed = style == "ClosedArrow", rev = style.StartsWith("R", StringComparison.Ordinal);
            switch (style)
            {
                case "Butt": return c.Pt(P(0, s)) + "m " + c.Pt(P(0, -s)) + "l S\n";
                case "Slash": return c.Pt(P(s * .5, s)) + "m " + c.Pt(P(-s * .5, -s)) + "l S\n";
                case "Circle": case "Square": case "Diamond":
                    double r = h * .3;
                    var shape = style == "Circle" ? Ellipse(c.X(at.X), c.Y(at.Y), r, r) : style == "Square" ? c.Pt(P(r, r)) + "m " + c.Pt(P(r, -r)) + "l " + c.Pt(P(-r, -r)) + "l " + c.Pt(P(-r, r)) + "l h "
                        : c.Pt(P(r, 0)) + "m " + c.Pt(P(0, r)) + "l " + c.Pt(P(-r, 0)) + "l " + c.Pt(P(0, -r)) + "l h ";
                    return Rgb(a.Color, false) + shape + "B\n";
                default:
                    double back = rev ? h : -h;
                    return Rgb(a.Color, false) + c.Pt(P(back, s)) + "m " + c.Pt(at) + "l " + c.Pt(P(back, -s)) + "l " + (closed || style == "RClosedArrow" ? "h B\n" : "S\n");
            }
        }

        private static void DrawNote(Canvas c, PdfAnnotation a)
        {
            double w = a.Bounds.Width, h = a.Bounds.Height; string N(double x, double y) => Mx.N(Math.Round(x * w, 3)) + " " + Mx.N(Math.Round(y * h, 3)) + " ";
            var line = Color.FromArgb(a.Color.R * 2 / 5, a.Color.G * 2 / 5, a.Color.B * 2 / 5);
            c.Add(Rgb(a.Color, false) + Rgb(line, true) + Mx.N(Math.Max(.5, w * .045)) + " w 1 j ");
            string Poly(string end, params double[] p) { var s = ""; for (int i = 0; i < p.Length; i += 2) s += N(p[i], p[i + 1]) + (i == 0 ? "m " : "l "); return s + end + "\n"; }
            string Ring(double x, double y, double r, string end) { double k = r * .5523; return N(x + r, y) + "m " + N(x + r, y + k) + N(x + k, y + r) + N(x, y + r) + "c " + N(x - k, y + r) + N(x - r, y + k) + N(x - r, y) + "c " + N(x - r, y - k) + N(x - k, y - r) + N(x, y - r) + "c " + N(x + k, y - r) + N(x + r, y - k) + N(x + r, y) + "c h " + end + "\n"; }
            string thick = Mx.N(Math.Max(1, w * .09)) + " w ";
            switch (a.IconName)
            {
                case "Note": c.Add(Poly("h B", .14, .94, .86, .94, .86, .28, .64, .06, .14, .06) + Poly("S", .86, .28, .64, .28, .64, .06) + Poly("S", .28, .76, .72, .76) + Poly("S", .28, .58, .72, .58) + Poly("S", .28, .4, .56, .4)); return;
                case "Help": c.Add(Ring(.5, .5, .44, "B") + thick + "1 J " + N(.35, .64) + "m " + N(.35, .84) + N(.66, .84) + N(.66, .63) + "c " + N(.66, .5) + N(.5, .52) + N(.5, .38) + "c S\n" + Poly("S", .5, .235, .5, .23)); return;
                case "Insert": c.Add(Poly("h B", .06, .1, .5, .9, .94, .1)); return;
                case "Key": c.Add(Ring(.28, .5, .22, "B") + Ring(.28, .5, .07, "S") + thick + Poly("S", .5, .5, .94, .5, .94, .32) + Poly("S", .76, .5, .76, .34)); return;
                case "NewParagraph": c.Add(Poly("h B", .16, .5, .5, .94, .84, .5) + thick + Poly("S", .3, .1, .3, .38, .7, .1, .7, .38)); return;
                case "Paragraph": c.Add(N(.52, .92) + "m " + N(.04, .92) + N(.04, .46) + N(.52, .46) + "c h B\n" + thick + Poly("S", .86, .9, .52, .9, .52, .08) + Poly("S", .74, .9, .74, .08)); return;
            }
            c.Add(N(.06, .94) + "m " + N(.94, .94) + "l " + N(.94, .3) + "l " + N(.48, .3) + "l " + N(.24, .06) + "l " + N(.24, .3) + "l " + N(.06, .3) + "l h B\n");
            foreach (var y in new[] { .78, .62, .46 }) c.Add(N(.2, y) + "m " + N(y < .5 ? .6 : .8, y) + "l S\n");
        }

        private static void DrawPin(Canvas c, PdfAnnotation a)
        {
            double w = a.Bounds.Width, h = a.Bounds.Height; string N(double x, double y) => Mx.N(Math.Round(x * w, 3)) + " " + Mx.N(Math.Round(y * h, 3)) + " ";
            // A paper clip as one rounded polyline.
            c.Add(Rgb(a.Color, true) + Mx.N(Math.Max(1, w * .08)) + " w 1 J 1 j " + N(.68, .72) + "m " + N(.68, .3) + "l " + N(.68, .02) + N(.3, .02) + N(.3, .3) + "c " + N(.3, .76) + "l "
                + N(.3, .98) + N(.56, .98) + N(.56, .76) + "c " + N(.56, .36) + "l " + N(.56, .24) + N(.43, .24) + N(.43, .36) + "c " + N(.43, .66) + "l S\n");
        }

        private void DrawFreeText(CosDict d, PdfAnnotation a, Canvas c, PageGeometry g, FontSet fonts)
        {
            float w = a.BorderWidth; double pad = w + 2;
            var lines = fonts.Layout(a.Contents, a.FontName, a.FontSize, Math.Max(1, a.Bounds.Width - 2 * pad));
            // Never clip text the user typed: the box grows downwards.
            double need = lines.Count * a.FontSize * FontSet.LineHeight + 2 * pad;
            if (!string.IsNullOrEmpty(a.Contents) && need > a.Bounds.Height) a.Bounds = new RectangleF(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, (float)need);
            c.Outer = a.Bounds;
            bool callout = a.Kind == AnnotationKind.Callout && a.Strokes != null && a.Strokes.Count > 0 && a.Strokes[0].Length >= 2;
            if (callout)
            {
                var p = a.Strokes[0]; float m = w / 2 + HeadLength(w) * .6f;
                foreach (var q in p) c.Outer = RectangleF.Union(c.Outer, new RectangleF(q.X - m, q.Y - m, 2 * m, 2 * m));
            }
            d.SetName("Subtype", "FreeText"); d["C"] = a.FillColor != null ? RgbArray(a.FillColor.Value) : null; d["IC"] = null;
            d["BS"] = BorderStyle(a); d["Border"] = null; d["RC"] = null;
            d.SetName("IT", callout ? "FreeTextCallout" : w <= 0 && a.FillColor == null ? "FreeTextTypeWriter" : null);
            var res = FontFace.LooksMono(a.FontName) ? "Cour" : FontFace.LooksSerif(a.FontName) ? "TiRo" : "Helv";
            d.SetText("DA", Rgb(a.TextColor, false) + Rgb(a.Color, true) + "/" + res + " " + Mx.N(a.FontSize) + " Tf");
            var st = FontFace.Parse(a.FontName);
            d.SetText("LFFont", a.FontName);
            d.SetText("DS", "font: " + (st.Bold ? "bold " : "") + (st.Italic ? "italic " : "") + Mx.N(a.FontSize) + "pt '" + st.Family.Replace("'", "") + "'; color:#" + (a.TextColor.ToArgb() & 0xFFFFFF).ToString("X6"));
            d["Q"] = d["Q"] ?? 0L;
            int q0 = Cos.Int(d, "Q");

            if (a.FillColor != null) c.Add(Rgb(a.FillColor.Value, false) + c.Rect(a.Bounds) + "f\n");
            if (w > 0) c.Add("q " + Rgb(a.Color, true) + Mx.N(w) + " w " + DashOps(a) + c.Rect(RectangleF.Inflate(a.Bounds, -w / 2, -w / 2)) + "S Q\n");
            if (callout)
            {
                var p = a.Strokes[0];
                d["CL"] = UserPoints(g, p.Length > 3 ? new[] { p[0], p[1], p[p.Length - 1] } : p); d["LE"] = new CosName("OpenArrow");
                c.Add("1 J 1 j " + Rgb(a.Color, true) + Mx.N(Math.Max(.5, w)) + " w ");
                for (int i = 0; i < p.Length; i++) c.Add(c.Pt(p[i]) + (i == 0 ? "m " : "l "));
                c.Add("S\n" + Head(c, a, "OpenArrow", p[1], p[0]));
                var ub = g.ToUserBox(a.Bounds); var ob = g.ToUserBox(c.Outer);
                d["RD"] = CosArray.Of(Math.Round(ub.X0 - ob.X0, 4), Math.Round(ob.Y1 - ub.Y1, 4), Math.Round(ob.X1 - ub.X1, 4), Math.Round(ub.Y0 - ob.Y0, 4));   // left, top, right, bottom
            }
            else { d["CL"] = null; d["RD"] = null; d["LE"] = null; }
            c.Add("q " + c.Rect(a.Bounds) + "W n " + Rgb(a.TextColor, false) + "\n");
            double y = c.Y(a.Bounds.Top) - pad - a.FontSize * FontSet.Ascent;
            foreach (var l in lines)
            {
                double x = c.X(a.Bounds.Left) + pad, free = a.Bounds.Width - 2 * pad - l.Width;
                if (q0 == 1) x += Math.Max(0, free / 2); else if (q0 == 2) x += Math.Max(0, free);
                FontSet.Show(c.Ops, l, a.FontSize, x, y);
                y -= a.FontSize * FontSet.LineHeight;
            }
            c.Add("Q\n");
        }

        private void DrawStamp(CosDict d, PdfAnnotation a, Canvas c, FontSet fonts)
        {
            double w = a.Bounds.Width, h = a.Bounds.Height;
            d.SetName("Subtype", "Stamp"); d["C"] = RgbArray(a.Color);
            if (a.Image != null)
            {
                c.Res["XObject"] = new CosDict().Set("Im", AddImageObject(a.Image));
                c.Add("q " + Mx.N(w) + " 0 0 " + Mx.N(h) + " 0 0 cm /Im Do Q\n");
                d.SetName("Name", "LeaflineImage"); d["LFStamp"] = null;
                return;
            }
            var lines = (string.IsNullOrEmpty(a.StampName) ? "STAMP" : a.StampName).Replace("\r", "").Split('\n');
            d.SetText("LFStamp", a.StampName); d.SetName("Name", new string(lines[0].Where(ch => ch < 128 && char.IsLetterOrDigit(ch)).ToArray()) is string nm && nm.Length > 0 ? nm : "Stamp");
            double bw = Math.Max(1, Math.Min(w, h) * .05), r = Math.Min(w, h) * .15, i = bw / 2; const double K = .4477;
            string N(double x, double y) => Mx.N(Math.Round(x, 3)) + " " + Mx.N(Math.Round(y, 3)) + " ";
            c.Add(Rgb(Color.FromArgb(255 - (255 - a.Color.R) / 8, 255 - (255 - a.Color.G) / 8, 255 - (255 - a.Color.B) / 8), false) + Rgb(a.Color, true) + Mx.N(bw) + " w "
                + N(i + r, i) + "m " + N(w - i - r, i) + "l " + N(w - i - r * K, i) + N(w - i, i + r * K) + N(w - i, i + r) + "c " + N(w - i, h - i - r) + "l " + N(w - i, h - i - r * K) + N(w - i - r * K, h - i) + N(w - i - r, h - i) + "c "
                + N(i + r, h - i) + "l " + N(i + r * K, h - i) + N(i, h - i - r * K) + N(i, h - i - r) + "c " + N(i, i + r) + "l " + N(i, i + r * K) + N(i + r * K, i) + N(i + r, i) + "c h B\n" + Rgb(a.Color, false));
            // First line large, the rest (author, date) small.
            double innerH = h - 2 * bw, small = lines.Length > 1 ? innerH * .42 / (lines.Length - 1) : 0, big = lines.Length > 1 ? innerH * .55 : innerH * .8, y = h - bw - (lines.Length > 1 ? 0 : innerH * .08), first = 0;
            for (int k = 0; k < lines.Length; k++)
            {
                double box = k == 0 ? big : small, size = box / 1.05; var font = k == 0 ? "Helvetica-Bold" : "Helvetica";
                double tw = fonts.Measure(lines[k], font, size), max = w - 2 * bw - r; if (tw > max) size *= max / tw;
                if (k == 0) first = size; else size = Math.Min(size, first * .75);
                var l = fonts.Layout(lines[k], font, size, 0)[0];
                FontSet.Show(c.Ops, l, size, (w - l.Width) / 2, y - box / 2 - size * .36);
                y -= box;
            }
        }

        // ------------------------------------------------------------ file attachments

        internal CosRef AddFileSpec(string name, byte[] data, DateTime? modified, string description)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                var p = new CosDict().Set("Size", (long)data.Length).Set("CheckSum", new CosString(md5.ComputeHash(data)));
                if (modified != null) p.SetText("ModDate", CosText.Date(modified.Value));
                var s = Cos.Add(CosStream.Flate(new CosDict().SetName("Type", "EmbeddedFile").Set("Params", p), data));
                var ascii = new string(name.Select(ch => ch < 32 || ch > 126 ? '_' : ch).ToArray());
                return Cos.Add(new CosDict().SetName("Type", "Filespec").SetText("F", ascii).SetText("UF", name).Set("EF", new CosDict().Set("F", s).Set("UF", s)).SetText("Desc", description));
            }
        }
        internal static byte[] ReadUserFile(string path)
        {
            try
            {
                if (new FileInfo(path).Length > 512L << 20) throw new PdfException("Files larger than 512 MB cannot be attached.");
                return File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { throw new PdfException("The file \"" + Path.GetFileName(path) + "\" cannot be read.", e); }
        }
        private void WriteAttachment(CosDict d, PdfAnnotation a)
        {
            d.SetName("Subtype", "FileAttachment"); d["C"] = RgbArray(a.Color); if (!d.Has("Name")) d.SetName("Name", "Paperclip");
            if (string.IsNullOrEmpty(a.AttachmentPath)) { if (Cos.Get(d, "FS") == null) throw new PdfException("Choose a file to attach."); return; }
            var data = ReadUserFile(a.AttachmentPath);
            d["FS"] = AddFileSpec(Path.GetFileName(a.AttachmentPath), data, File.GetLastWriteTime(a.AttachmentPath), null);
            if (string.IsNullOrEmpty(a.Contents)) d.SetText("Contents", Path.GetFileName(a.AttachmentPath));
        }
        /// <summary>Data stream of a file specification, or null.</summary>
        internal CosStream FileOf(CosDict spec) { var ef = Cos.Dict(spec, "EF"); return Cos.Stream(ef, "UF") ?? Cos.Stream(ef, "F") ?? Cos.Stream(ef, "Unix") ?? Cos.Stream(ef, "DOS") ?? Cos.Stream(ef, "Mac"); }

        byte[] IPdfAnnotations.GetAttachment(string id) => Read(() =>
        {
            var s = FileOf(Cos.Dict(NeedAnnotation(id, -1).Dict, "FS"));
            if (s == null) throw new PdfException("This comment has no attached file.");
            return Cos.Decode(s);
        });

        // ------------------------------------------------------------ flattening

        /// <summary>The appearance stream in use, and the matrix that places it on the page. False when there is nothing to draw.</summary>
        internal bool Appearance(CosDict d, out CosRef form, out Mx place)
        {
            form = null; place = Mx.Identity;
            var ap = Cos.Dict(d, "AP"); object n = ap?["N"];
            if (Cos.Resolve(n) is CosDict states)
            {
                var s = Cos.Name(d, "AS") ?? Cos.Name(d, "V");
                n = s != null ? states[s] : null;
            }
            if (!(Cos.Resolve(n) is CosStream st)) return false;
            form = n as CosRef ?? Cos.Add(st);
            var rect = Box.From(Cos.Nums(d, "Rect")); var bbox = Box.From(Cos.Nums(st.Dict, "BBox"));
            if (rect.IsEmpty || bbox.IsEmpty) return false;
            var t = Mx.From(Cos.Nums(st.Dict, "Matrix")).Apply(bbox);
            if (t.W <= 0 || t.H <= 0) return false;
            double sx = rect.W / t.W, sy = rect.H / t.H;
            place = new Mx(sx, 0, 0, sy, rect.X0 - t.X0 * sx, rect.Y0 - t.Y0 * sy);
            return true;
        }

        /// <summary>Paints appearances into the page and removes the annotations that match.</summary>
        internal bool FlattenPage(int index, Func<CosDict, bool> which, bool drawHidden = false)
        {
            var list = AnnotDicts(index).Where(x => which(x.Value)).ToList();
            if (list.Count == 0) return false;
            var page = NeedPage(index); var ops = new StringBuilder();
            foreach (var x in list)
            {
                var d = x.Value; int f = Cos.Int(d, "F");
                if ((f & (2 | 32)) != 0 || Cos.Name(d, "Subtype") == "Popup" || Cos.Name(d, "Subtype") == "Redact") continue;
                if (!Appearance(d, out var form, out var m)) continue;
                var fs = (CosStream)Cos.Resolve(form);
                if (Cos.Name(fs.Dict, "Subtype") != "Form") { fs.Dict.SetName("Subtype", "Form"); Cos.Touch(fs); }
                var name = AddResource(OwnResources(page), "XObject", form, "LFx");
                ops.Append("q ").Append(m.Ops).Append(" cm /").Append(name).Append(" Do Q\n");
            }
            if (ops.Length > 0) AddPageContent(page, ops.ToString(), false);
            var set = new HashSet<CosDict>(list.Select(x => x.Value));
            var arr = OwnAnnots(page);
            arr.Items.RemoveAll(x => Cos.Resolve(x) is CosDict d && (set.Contains(d) || Cos.Name(d, "Subtype") == "Popup" && Cos.Dict(d, "Parent") is CosDict pd && set.Contains(pd)));
            Cos.Touch(page);
            return true;
        }
        private bool IsComment(CosDict d) { var k = KindOf(d); return k != AnnotationKind.Widget && k != AnnotationKind.Link && k != AnnotationKind.Popup && k != AnnotationKind.Redaction; }

        void IPdfAnnotations.FlattenAll()
        {
            Require(PdfPermissions.Modify, "flattening comments");
            Edit("Flatten comments", Change(ChangeKind.Annotations), () => { for (int i = 0, n = AllPages().Count; i < n; i++) FlattenPage(i, IsComment); }, Change(ChangeKind.Page));
        }
    }
}
