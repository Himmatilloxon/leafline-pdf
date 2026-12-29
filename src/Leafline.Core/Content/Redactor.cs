using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    /// <summary>
    /// Takes everything under a set of user-space boxes out of the page content: glyphs, path geometry, image pixels, shadings.
    /// When it cannot tell what lies under a box it sets Unsure, and the page must be turned into a picture instead.
    /// </summary>
    internal sealed class Redactor : ContentRewriter
    {
        private readonly List<Box> _areas; private readonly StringBuilder _text = new StringBuilder(); private int _lastSeq = -9;
        public bool Unsure;
        /// <summary>
        /// Set to edit a scan: words in pictures are replaced by the paper around them, drawings stay. The boxes say where text (such as a
        /// hidden recognised layer) is removed; they are smaller than the picture areas, which would touch the lines above and below.
        /// </summary>
        public List<Box> Heal;
        /// <summary>Removed text, pieces separated by line feeds.</summary>
        public string Removed => _text.ToString();

        public Redactor(PdfDocument d, IEnumerable<Box> areas) : base(d) { _areas = areas.ToList(); VisitMasks = true; }

        protected override bool OnForm(CosStream form, Mx ctm)
        {
            var bb = Box.From(Cos.Nums(form.Dict, "BBox"));
            return bb.IsEmpty || Hits(ctm.Apply(bb));
        }
        private bool Hits(Box b) => _areas.Any(a => a.Hits(b.Inflate(.01)));

        // ------------------------------------------------------------ text

        /// <summary>Area shared by a convex quadrilateral and a box, as the clipped outline.</summary>
        private static List<Pt> Common(IEnumerable<Pt> quad, Box b)
        {
            var p = quad.ToList();
            p = Half(p, 0, b.X0, true); p = Half(p, 0, b.X1, false); p = Half(p, 1, b.Y0, true); p = Half(p, 1, b.Y1, false);
            return p;
        }
        private static double Area(List<Pt> p) { double a = 0; for (int i = 0; i < p.Count; i++) { var q = p[(i + 1) % p.Count]; a += p[i].X * q.Y - q.X * p[i].Y; } return Math.Abs(a) / 2; }

        private bool Under(TextOp t, TextItem i)
        {
            var g = i.G.Text; double top = 760, bottom = -220;
            // Accented capitals and unknown glyphs reach higher; the box is a little smaller than the line so that neighbours stay.
            if (g == null || t.S.Font == null || t.S.Font.Type3 || t.Vertical) { top = Math.Max(900, t.S.Font?.Ascent ?? 0); bottom = Math.Min(-220, t.S.Font?.Descent ?? 0); }
            else if (g.Length > 0 && char.IsUpper(g[0]) && g.Normalize(NormalizationForm.FormD).Length > g.Length || g.Length > 0 && g[0] > 0x2E7F) top = 930;
            var c = t.Cell(i, bottom, top, .04).Select(p => new Pt(p.X, p.Y)).ToList(); double size = Area(c);
            foreach (var a in Heal ?? _areas)
            {
                if (size <= 1e-9) { if (c.Any(p => p.X >= a.X0 && p.X <= a.X1 && p.Y >= a.Y0 && p.Y <= a.Y1)) return true; continue; }
                if (Area(Common(c, a)) > size * 1e-4) return true;
            }
            return false;
        }

        protected override List<ContentOp> OnText(TextOp t, Level l)
        {
            if (t.Items.Count == 0) return null;
            bool any;
            var hit = t.Items.Select(i => i.IsGlyph && Under(t, i)).ToArray(); any = hit.Any(h => h);
            if (!any && Heal == null && !(t.S.Font?.Exact ?? false))
            {
                // Widths are guesses: look at the whole line in both directions.
                var b = Box.Empty; foreach (var i in t.Items.Where(x => x.IsGlyph)) foreach (var c in t.Cell(i, -250, 950)) b.Add(c.X, c.Y);
                any = !b.IsEmpty && Hits(b.Inflate(Math.Abs(t.S.Size) * t.Matrix.MaxScale));
            }
            if (!any) return null;
            Touch(t.S.FillTile); Touch(t.S.StrokeTile);
            bool all = Heal == null && !(t.S.Font?.Exact ?? false);
            if (t.Seq != _lastSeq + 1 && _text.Length > 0) _text.Append('\n'); _lastSeq = t.Seq;
            var keep = new bool[hit.Length];
            for (int i = 0; i < hit.Length; i++)
            {
                if (!t.Items[i].IsGlyph) { if (t.Items[i].Adjust < -180) _text.Append(' '); continue; }
                keep[i] = !all && !hit[i];
                if (keep[i]) { if (_text.Length > 0 && _text[_text.Length - 1] != '\n') _text.Append('\n'); } else _text.Append(t.Items[i].G.Text);
            }
            Dirty(l);
            var r = t.Prefix(); r.Add(t.Without(keep));
            return r;
        }

        protected override ContentOp OnMarkedEnd(ContentOp begin, Level l)
        {
            if (begin.Name != "BDC" || begin.Args.Count < 2) return null;
            var d = begin.Args[1] as CosDict ?? (begin.NameArg(1) != null ? Cos.Resolve(Cos.Dict(l.Res, "Properties")?[begin.NameArg(1)]) as CosDict : null);
            if (d == null || !new[] { "ActualText", "Alt", "E" }.Any(d.Has)) return null;
            var c = Copy(d); foreach (var k in new[] { "ActualText", "Alt", "E" }) c[k] = null;
            foreach (var k in c.Items.Keys.ToList()) if (c[k] is CosRef) { var v = Cos.Resolve(c[k]); if (v is CosContainer) c[k] = null; else c[k] = v; }     // no references inside content
            return new ContentOp("BDC", begin.Args[0], c);
        }

        protected override ContentOp OnPoint(ContentOp op, CosDict d)
        {
            if (d == null || !new[] { "ActualText", "Alt", "E" }.Any(d.Has)) return null;
            return new ContentOp("DP", op.Args[0], new CosDict());
        }

        /// <summary>Set for a pattern cell: its shapes were cut where the pattern is used, only text and pictures matter.</summary>
        private bool _cell;
        private static void Touch(PatternUse p) { if (p != null) p.Touched = true; }

        /// <summary>
        /// A tiled pattern can hold text or pictures of its own. Whatever any tile shows under a box is removed from the cell, and
        /// so from every tile that this content stream paints.
        /// </summary>
        protected override CosRef OnPattern(PatternUse p)
        {
            if (Heal != null) return null;
            var d = p.Pattern.Dict; var bb = Box.From(Cos.Nums(d, "BBox")); double sx = Math.Abs(Cos.Num(d, "XStep")), sy = Math.Abs(Cos.Num(d, "YStep")); var m = Mx.From(Cos.Nums(d, "Matrix")) * p.Base;
            if (sx < 1e-3) sx = bb.W; if (sy < 1e-3) sy = bb.H;
            var cells = new List<Box>();
            if (bb.IsEmpty || !m.Invertible || sx < 1e-3 || sy < 1e-3) cells.Add(new Box(-1e6, -1e6, 1e6, 1e6));
            else
            {
                var inv = m.Inverse();
                foreach (var a in _areas)
                {
                    var u = inv.Apply(a); double i0 = Math.Floor((u.X0 - bb.X1) / sx), i1 = Math.Ceiling((u.X1 - bb.X0) / sx), j0 = Math.Floor((u.Y0 - bb.Y1) / sy), j1 = Math.Ceiling((u.Y1 - bb.Y0) / sy);
                    if ((i1 - i0 + 1) * (j1 - j0 + 1) > 400) { cells.Clear(); cells.Add(new Box(-1e6, -1e6, 1e6, 1e6)); break; }
                    for (double i = i0; i <= i1; i++) for (double j = j0; j <= j1; j++) { var c = new Box(u.X0 - i * sx, u.Y0 - j * sy, u.X1 - i * sx, u.Y1 - j * sy); if (c.Hits(bb)) cells.Add(c); }
                }
            }
            if (cells.Count == 0) return null;
            var r = new Redactor(Doc, cells) { _cell = true };
            try
            {
                var made = r.RunStream(p.Pattern, Mx.Identity); if (r.Unsure || r.Incomplete) Unsure = true;
                if (r.Removed.Length > 0) _text.Append('\n').Append(r.Removed).Append('\n'); return made;
            }
            catch (Exception e) when (e is CosDamagedException || e is InvalidOperationException) { Unsure = true; return null; }
        }

        // ------------------------------------------------------------ images

        protected override List<ContentOp> OnImage(ImageOp i, Level l)
        {
            var m = i.S.Ctm; var quad = Corners(m, new Box(0, 0, 1, 1)); var box = m.Apply(new Box(0, 0, 1, 1)); if (!Hits(box)) return null;
            if (Cos.Bool(i.Image.Dict, "ImageMask")) Touch(i.S.FillTile);
            var none = new List<ContentOp>(); Dirty(l);
            if (!m.Invertible) return none;
            var inv = m.Inverse(); var cuts = new List<Box>(); var full = new List<Box>();          // in image space: unit square, y up
            foreach (var a in _areas)
            {
                var c = Common(quad, a); if (Area(c) <= 0) continue;
                var b = Box.Empty; foreach (var p in c) { inv.Apply(p.X, p.Y, out var x, out var y); b.Add(x, y); }
                if (Heal == null && b.X0 <= .0005 && b.Y0 <= .0005 && b.X1 >= .9995 && b.Y1 >= .9995) return none;
                cuts.Add(b); var f = Box.Empty; foreach (var p in Corners(inv, a)) f.Add(p.X, p.Y); full.Add(f);
            }
            if (cuts.Count == 0) return null;
            var made = Blank(i.Image, cuts, full); if (made == null && Heal != null) throw new PdfException("The picture on this page has a format that cannot be changed.");
            return made == null ? none : new List<ContentOp> { new ContentOp("Do", new CosName(Put(l, "XObject", made, "LFi"))) };
        }

        /// <summary>New image object without the pixels in the given parts, or null when the picture cannot be decoded.</summary>
        private CosRef Blank(CosStream image, List<Box> cuts, List<Box> full)
        {
            SizeF Word(Bitmap b, int n) => new SizeF((float)((full[n].X1 - full[n].X0) * b.Width), (float)((full[n].Y1 - full[n].Y0) * b.Height));
            bool stencil = Cos.Bool(image.Dict, "ImageMask");
            using (var bmp = Doc.DecodeImage(image))
            {
                if (bmp == null) return null;
                if (Heal != null) { for (int n = 0; n < cuts.Count; n++) ImageHealer.Remove(bmp, Pixels(bmp, cuts[n]), Word(bmp, n)); } else Paint(bmp, cuts, stencil ? Color.White : Color.Black);
                CosRef r;
                if (stencil)
                {
                    int w = bmp.Width, h = bmp.Height, row = (w + 7) / 8; var bits = new byte[row * h]; var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    var line = new byte[w * 4];
                    for (int y = 0; y < h; y++) { System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, line, 0, line.Length); for (int x = 0; x < w; x++) if (line[x * 4] > 127) bits[y * row + x / 8] |= (byte)(0x80 >> x % 8); }
                    bmp.UnlockBits(data);
                    r = Cos.Add(CosStream.Flate(new CosDict().SetName("Type", "XObject").SetName("Subtype", "Image").Set("ImageMask", true).Set("Width", (long)w).Set("Height", (long)h).Set("BitsPerComponent", 1L), bits));
                }
                else r = Doc.AddImageObject(bmp, Heal != null ? 93 : 0);
                var made = (CosStream)Cos.Resolve(r);
                foreach (var k in new[] { "OC", "Interpolate", "Intent" }) if (image.Dict.Has(k)) made.Dict[k] = image.Dict[k];
                foreach (var k in new[] { "SMask", "Mask" })
                {
                    var ms = Cos.Stream(image.Dict, k); if (ms == null || made.Dict.Has("SMask")) continue;
                    using (var mb = Doc.DecodeImage(ms))
                    {
                        if (mb == null) return null;
                        bool st = k == "Mask"; if (Heal != null) for (int n = 0; n < cuts.Count; n++) ImageHealer.Remove(mb, Pixels(mb, cuts[n]), Word(mb, n)); else Paint(mb, cuts, Color.Black);
                        if (st) Invert(mb, Heal != null ? new List<Box>() : cuts);           // black paints in a stencil, white in a soft mask
                        var mr = Doc.AddImageObject(mb); var mo = (CosStream)Cos.Resolve(mr); mo.Dict.SetName("ColorSpace", "DeviceGray"); if (ms.Dict.Has("Matte")) mo.Dict["Matte"] = ms.Dict["Matte"];
                        made.Dict["SMask"] = mr;
                    }
                }
                return r;
            }
        }
        private static Rectangle Pixels(Bitmap b, Box q)
        {
            int x0 = (int)Math.Floor(q.X0 * b.Width + .001), x1 = (int)Math.Ceiling(q.X1 * b.Width - .001), y0 = (int)Math.Floor((1 - q.Y1) * b.Height + .001), y1 = (int)Math.Ceiling((1 - q.Y0) * b.Height - .001);
            return Rectangle.Intersect(Rectangle.FromLTRB(x0, y0, Math.Max(x0, x1), Math.Max(y0, y1)), new Rectangle(0, 0, b.Width, b.Height));
        }
        private static void Paint(Bitmap b, List<Box> cuts, Color c)
        {
            using (var g = Graphics.FromImage(b)) using (var br = new SolidBrush(c))
                foreach (var q in cuts)
                {
                    int x0 = (int)Math.Floor(q.X0 * b.Width + .001), x1 = (int)Math.Ceiling(q.X1 * b.Width - .001), y0 = (int)Math.Floor((1 - q.Y1) * b.Height + .001), y1 = (int)Math.Ceiling((1 - q.Y0) * b.Height - .001);
                    g.FillRectangle(br, x0, y0, x1 - x0, y1 - y0);
                }
        }
        private static void Invert(Bitmap b, List<Box> cuts)
        {
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb); var line = new byte[b.Width * 4];
            for (int y = 0; y < b.Height; y++) { var p = d.Scan0 + y * d.Stride; System.Runtime.InteropServices.Marshal.Copy(p, line, 0, line.Length); for (int x = 0; x < line.Length; x++) if (x % 4 != 3) line[x] = (byte)(255 - line[x]); System.Runtime.InteropServices.Marshal.Copy(line, 0, p, line.Length); }
            b.UnlockBits(d); Paint(b, cuts, Color.Black);
        }

        // ------------------------------------------------------------ shadings and paths

        protected override List<ContentOp> OnShading(ContentOp op, GState s, Level l)
        {
            if (Heal != null) return null;
            if (_cell) return null;
            // Paints the whole clip area; the coloured box covers it. Meshes can draw recognisable shapes and are dropped.
            var o = Cos.Resolve(Cos.Dict(l.Res, "Shading")?[op.NameArg(0) ?? ""]); if (!(o is CosStream)) return null;
            Dirty(l); return new List<ContentOp>();
        }

        internal struct Pt { public double X, Y; public Pt(double x, double y) { X = x; Y = y; } }
        private sealed class Sub { public List<Pt> P = new List<Pt>(); public bool Closed; public List<ContentOp> Ops = new List<ContentOp>(); public Box B = Box.Empty; }
        private static List<Pt> Corners(Mx m, Box b) => new[] { new Pt(b.X0, b.Y0), new Pt(b.X1, b.Y0), new Pt(b.X1, b.Y1), new Pt(b.X0, b.Y1) }.Select(p => { m.Apply(p.X, p.Y, out var x, out var y); return new Pt(x, y); }).ToList();

        /// <summary>Part of a polygon on one side of an axis-parallel line.</summary>
        private static List<Pt> Half(List<Pt> p, int axis, double at, bool above)
        {
            var r = new List<Pt>(p.Count + 4); double D(Pt a) => (axis == 0 ? a.X : a.Y) - at; bool In(double d) => above ? d >= 0 : d <= 0;
            for (int i = 0; i < p.Count; i++)
            {
                Pt a = p[i], b = p[(i + 1) % p.Count]; double da = D(a), db = D(b); bool ia = In(da), ib = In(db);
                if (ia) r.Add(a);
                if (ia != ib) { double t = da / (da - db); r.Add(new Pt(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t)); }
            }
            return r;
        }

        private static List<Sub> Flatten(List<ContentOp> ops, Mx m)
        {
            var r = new List<Sub>(); Sub cur = null; Pt pen = default, start = default;       // local coordinates
            Pt U(Pt p) { m.Apply(p.X, p.Y, out var x, out var y); return new Pt(x, y); }
            void To(Pt p) { var u = U(p); cur.P.Add(u); cur.B.Add(u.X, u.Y); }
            void Begin(Pt p) { cur = new Sub(); r.Add(cur); start = p; To(p); }
            foreach (var o in ops)
            {
                var a = new Pt(o.Num(0), o.Num(1)); var b = new Pt(o.Num(2), o.Num(3)); var c = new Pt(o.Num(4), o.Num(5));
                if (o.Name == "m") { Begin(a); cur.Ops.Add(o); pen = a; continue; }
                if (o.Name == "re")
                {
                    Begin(a); To(new Pt(a.X + b.X, a.Y)); To(new Pt(a.X + b.X, a.Y + b.Y)); To(new Pt(a.X, a.Y + b.Y)); cur.Closed = true; cur.Ops.Add(o); cur = null; pen = a; start = a; continue;
                }
                if (cur == null || cur.Closed) { Begin(o.Name == "h" ? start : pen); cur.Ops.Add(new ContentOp("m", pen.X, pen.Y)); }
                cur.Ops.Add(o);
                if (o.Name == "h") { cur.Closed = true; pen = start; continue; }
                if (o.Name == "l") { To(a); pen = a; continue; }
                Pt p1 = o.Name == "v" ? pen : a, p2 = o.Name == "v" ? a : b, p3 = o.Name == "c" ? c : b; Pt u0 = U(pen), u1 = U(p1), u2 = U(p2), u3 = U(p3);
                double len = Math.Abs(u1.X - u0.X) + Math.Abs(u1.Y - u0.Y) + Math.Abs(u2.X - u1.X) + Math.Abs(u2.Y - u1.Y) + Math.Abs(u3.X - u2.X) + Math.Abs(u3.Y - u2.Y);
                int n = (int)Math.Max(4, Math.Min(64, Math.Sqrt(len) * 3)); if (double.IsNaN(len)) n = 4;
                for (int i = 1; i <= n; i++) { double t = i / (double)n, s = 1 - t; double k0 = s * s * s, k1 = 3 * s * s * t, k2 = 3 * s * t * t, k3 = t * t * t; To(new Pt(k0 * pen.X + k1 * p1.X + k2 * p2.X + k3 * p3.X, k0 * pen.Y + k1 * p1.Y + k2 * p2.Y + k3 * p3.Y)); }
                pen = p3;
            }
            return r;
        }

        protected override List<ContentOp> OnPath(PathOp p, Level l)
        {
            if (Heal != null) return null;
            var m = p.S.Ctm; double pen = p.Strokes ? Math.Max(p.S.LineWidth, 0) * m.MaxScale / 2 + .05 : 0;
            var subs = Flatten(p.Build, m); if (p.Closes && subs.Count > 0) subs[subs.Count - 1].Closed = true;
            bool rectClip = p.Clip != null && p.Build.Count == 1 && p.Build[0].Name == "re";
            if (!subs.Any(s => Hits(s.B.Inflate(pen)))) return null;
            if (p.Paint.Name == "n" && (p.Clip == null || rectClip)) return null;
            if (!m.Invertible) { Dirty(l); return p.Clip == null ? new List<ContentOp>() : Plain(p, "n"); }
            var inv = m.Inverse(); var r = new List<ContentOp>(); bool changed = false;
            ContentOp At(string op, Pt u) { inv.Apply(u.X, u.Y, out var x, out var y); return new ContentOp(op, Math.Round(x, 4), Math.Round(y, 4)); }
            if (p.Fills) Touch(p.S.FillTile); if (p.Strokes) Touch(p.S.StrokeTile);
            if (_cell) return null;

            List<ContentOp> Filled()
            {
                var o = new List<ContentOp>();
                foreach (var s in subs)
                {
                    if (!Hits(s.B)) { o.AddRange(s.Ops); continue; }
                    // Splitting each outline into the four sides of the box keeps the winding, hence works for both fill rules.
                    var polys = new List<List<Pt>> { s.P };
                    foreach (var a in _areas)
                    {
                        var next = new List<List<Pt>>();
                        foreach (var q in polys)
                        {
                            var b = Box.Empty; foreach (var z in q) b.Add(z.X, z.Y);
                            if (!a.Hits(b.Inflate(1e-6))) { next.Add(q); continue; }
                            changed = true;
                            next.Add(Half(q, 0, a.X0, false)); next.Add(Half(q, 0, a.X1, true)); var mid = Half(Half(q, 0, a.X0, true), 0, a.X1, false);
                            next.Add(Half(mid, 1, a.Y0, false)); next.Add(Half(mid, 1, a.Y1, true));
                        }
                        polys = next.Where(q => q.Count >= 3 && Area(Hull(q)) > 1e-9).ToList();
                    }
                    foreach (var q in polys) { for (int i = 0; i < q.Count; i++) o.Add(At(i == 0 ? "m" : "l", q[i])); o.Add(new ContentOp("h")); }
                }
                return o;
            }
            List<ContentOp> Stroked()
            {
                var o = new List<ContentOp>(); var areas = _areas.Select(a => a.Inflate(pen)).ToList();
                foreach (var s in subs)
                {
                    if (!areas.Any(a => a.Hits(s.B.Inflate(1e-6)))) { o.AddRange(s.Ops); if (s.Closed && s.Ops[s.Ops.Count - 1].Name != "h" && s.Ops[0].Name != "re") o.Add(new ContentOp("h")); continue; }
                    var pts = new List<Pt>(s.P); if (s.Closed) pts.Add(pts[0]);
                    var parts = new List<List<KeyValuePair<double, double>>>();
                    for (int i = 0; i + 1 < pts.Count; i++)
                    {
                        var list = new List<KeyValuePair<double, double>> { new KeyValuePair<double, double>(0, 1) };
                        foreach (var a in areas)
                        {
                            if (!Inside(pts[i], pts[i + 1], a, out var t0, out var t1)) continue;
                            changed = true; var n = new List<KeyValuePair<double, double>>();
                            foreach (var q in list) { if (t0 > q.Key) n.Add(new KeyValuePair<double, double>(q.Key, Math.Min(q.Value, t0))); if (t1 < q.Value) n.Add(new KeyValuePair<double, double>(Math.Max(q.Key, t1), q.Value)); }
                            list = n.Where(q => q.Value > q.Key).ToList();
                        }
                        parts.Add(list);
                    }
                    // A closed outline starts at a cut, so that the corner at its first point stays joined.
                    int count = parts.Count, from = s.Closed ? parts.FindIndex(q => q.Count != 1 || q[0].Key > 0 || q[0].Value < 1) : -1; bool open = false;
                    void Segment(int i, Func<KeyValuePair<double, double>, bool> which)
                    {
                        Pt On(double t) => new Pt(pts[i].X + (pts[i + 1].X - pts[i].X) * t, pts[i].Y + (pts[i + 1].Y - pts[i].Y) * t);
                        foreach (var q in parts[i].Where(which)) { if (!open || q.Key > 0) o.Add(At("m", On(q.Key))); o.Add(At("l", On(q.Value))); open = q.Value >= 1; }
                        if (parts[i].Count == 0) open = false;
                    }
                    if (from < 0) for (int i = 0; i < count; i++) Segment(i, q => true);
                    else
                    {
                        Segment(from, q => q.Key > 0);
                        for (int k = 1; k < count; k++) Segment((from + k) % count, q => true);
                        Segment(from, q => q.Key <= 0);
                    }
                }
                return o;
            }

            var fill = p.Fills ? Filled() : null; var stroke = p.Strokes ? Stroked() : null; var clip = p.Clip != null && !rectClip ? Filled() : null;
            if (!changed) return null;
            Dirty(l);
            if (fill != null && fill.Count > 0) { r.AddRange(fill); r.Add(new ContentOp(p.EvenOdd ? "f*" : "f")); }
            if (stroke != null && stroke.Count > 0) { r.AddRange(stroke); r.Add(new ContentOp("S")); }
            if (p.Clip != null)
            {
                if (rectClip) r.AddRange(p.Build); else if (clip.Count > 0) r.AddRange(clip); else r.Add(new ContentOp("re", 0L, 0L, 0L, 0L));
                r.Add(new ContentOp(p.Clip)); r.Add(new ContentOp("n"));
            }
            return r;
        }
        // A folded outline has no signed area although it covers something, so measure its extent instead.
        private static List<Pt> Hull(List<Pt> q) { var b = Box.Empty; foreach (var z in q) b.Add(z.X, z.Y); return new List<Pt> { new Pt(b.X0, b.Y0), new Pt(b.X1, b.Y0), new Pt(b.X1, b.Y1), new Pt(b.X0, b.Y1) }; }

        /// <summary>Part of a segment inside a box.</summary>
        private static bool Inside(Pt a, Pt b, Box q, out double t0, out double t1)
        {
            t0 = 0; t1 = 1; double dx = b.X - a.X, dy = b.Y - a.Y;
            foreach (var e in new[] { new[] { -dx, a.X - q.X0 }, new[] { dx, q.X1 - a.X }, new[] { -dy, a.Y - q.Y0 }, new[] { dy, q.Y1 - a.Y } })
            {
                if (Math.Abs(e[0]) < 1e-12) { if (e[1] < 0) return false; continue; }
                double t = e[1] / e[0]; if (e[0] < 0) t0 = Math.Max(t0, t); else t1 = Math.Min(t1, t);
            }
            return t0 <= t1;
        }
    }
}
