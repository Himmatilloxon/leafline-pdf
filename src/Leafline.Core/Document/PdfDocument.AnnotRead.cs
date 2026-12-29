using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        private readonly Dictionary<int, List<PdfAnnotation>> _annotCache = new Dictionary<int, List<PdfAnnotation>>();
        /// <summary>First object seen with an id. Later objects with the same /NM get a suffix.</summary>
        private readonly Dictionary<string, int> _idOwner = new Dictionary<string, int>();

        /// <summary>Annotations of a page in drawing order: object number (0 when stored inline) and dictionary.</summary>
        internal List<KeyValuePair<int, CosDict>> AnnotDicts(int page)
        {
            var r = new List<KeyValuePair<int, CosDict>>();
            var a = Cos.Array(PageDict(page), "Annots");
            if (a == null) return r;
            foreach (var o in a.Items)
                if (Cos.Resolve(o) is CosDict d) r.Add(new KeyValuePair<int, CosDict>((o as CosRef)?.Num ?? 0, d));
            return r;
        }

        internal string AnnotId(int page, int index, int num, CosDict d)
        {
            var nm = Cos.Text(d, "NM");
            if (num == 0) return string.IsNullOrEmpty(nm) ? "lf-inline-" + PageNum(page) + "-" + index : nm;
            if (string.IsNullOrEmpty(nm)) nm = "lf-obj-" + num;
            if (!_idOwner.TryGetValue(nm, out int owner)) { _idOwner[nm] = num; return nm; }
            return owner == num ? nm : nm + "#" + num;
        }

        private static readonly Dictionary<string, AnnotationKind> Kinds = new Dictionary<string, AnnotationKind>
        {
            ["Highlight"] = AnnotationKind.Highlight, ["Underline"] = AnnotationKind.Underline, ["StrikeOut"] = AnnotationKind.StrikeOut,
            ["Squiggly"] = AnnotationKind.Squiggly, ["Text"] = AnnotationKind.Note, ["FreeText"] = AnnotationKind.FreeText, ["Ink"] = AnnotationKind.Ink,
            ["Square"] = AnnotationKind.Rectangle, ["Circle"] = AnnotationKind.Ellipse, ["Line"] = AnnotationKind.Line, ["Polygon"] = AnnotationKind.Polygon,
            ["PolyLine"] = AnnotationKind.PolyLine, ["Stamp"] = AnnotationKind.Stamp, ["FileAttachment"] = AnnotationKind.FileAttachment,
            ["Link"] = AnnotationKind.Link, ["Redact"] = AnnotationKind.Redaction, ["Popup"] = AnnotationKind.Popup, ["Widget"] = AnnotationKind.Widget
        };

        internal AnnotationKind KindOf(CosDict d)
        {
            if (!Kinds.TryGetValue(Cos.Name(d, "Subtype") ?? "", out var k)) return AnnotationKind.Unknown;
            if (k == AnnotationKind.Line)
            {
                var le = Cos.Array(d, "LE");
                if (le != null) foreach (var e in le.Items) if (Cos.Resolve(e) is CosName n && n.Value != "None") return AnnotationKind.Arrow;
            }
            if (k == AnnotationKind.FreeText && (Cos.Name(d, "IT") == "FreeTextCallout" || Cos.Array(d, "CL") != null)) return AnnotationKind.Callout;
            return k;
        }

        private bool IsStateReply(CosDict d) => d["IRT"] != null && Cos.Get(d, "State") != null;

        internal Color? ReadColor(CosDict d, string key)
        {
            var c = Cos.Nums(d, key);
            if (c == null) return null;
            int B(double v) => (int)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
            if (c.Length == 1) return Color.FromArgb(B(c[0]), B(c[0]), B(c[0]));
            if (c.Length == 3) return Color.FromArgb(B(c[0]), B(c[1]), B(c[2]));
            if (c.Length == 4) return Color.FromArgb(B((1 - c[0]) * (1 - c[3])), B((1 - c[1]) * (1 - c[3])), B((1 - c[2]) * (1 - c[3])));
            return null;
        }

        /// <summary>Font, size and colours of a /DA string.</summary>
        internal static void ParseDa(string da, out string font, out double size, out Color? fill, out Color? stroke)
        {
            font = null; size = 0; fill = stroke = null;
            if (string.IsNullOrEmpty(da)) return;
            var b = CosText.Latin1.GetBytes(da); var lx = new CosLexer(b, 0, b.Length, false); var st = new List<object>();
            for (int guard = 0; guard < 500; guard++)
            {
                var o = lx.Read();
                if (o == CosLexer.Eof) break;
                if (!(o is CosKeyword k)) { st.Add(o); continue; }
                Color? C()
                {
                    var v = st.Select(x => CosDocument.ToNum(x)).ToArray();
                    int V(double x) => (int)Math.Round(Math.Max(0, Math.Min(1, x)) * 255);
                    if (v.Length == 1) return Color.FromArgb(V(v[0]), V(v[0]), V(v[0]));
                    if (v.Length == 3) return Color.FromArgb(V(v[0]), V(v[1]), V(v[2]));
                    if (v.Length == 4) return Color.FromArgb(V((1 - v[0]) * (1 - v[3])), V((1 - v[1]) * (1 - v[3])), V((1 - v[2]) * (1 - v[3])));
                    return null;
                }
                switch (k.Value)
                {
                    case "Tf": if (st.Count >= 2) { font = (st[st.Count - 2] as CosName)?.Value; size = CosDocument.ToNum(st[st.Count - 1]); } break;
                    case "g": case "rg": case "k": fill = C(); break;
                    case "G": case "RG": case "K": stroke = C(); break;
                }
                st.Clear();
            }
        }

        private List<PointF[]> ReadStrokes(PageGeometry g, params double[][] arrays)
        {
            var r = new List<PointF[]>();
            foreach (var a in arrays)
            {
                if (a == null || a.Length < 2) continue;
                var p = new PointF[a.Length / 2];
                for (int i = 0; i < p.Length; i++) p[i] = g.ToPagePoint(a[2 * i], a[2 * i + 1]);
                r.Add(p);
            }
            return r;
        }

        private PdfAnnotation ReadAnnotation(int page, int index, int num, CosDict d)
        {
            var g = Geometry(page);
            var rect = Box.From(Cos.Nums(d, "Rect"));
            var a = new PdfAnnotation
            {
                Id = AnnotId(page, index, num, d), Page = page, Kind = KindOf(d), Bounds = rect.IsEmpty ? RectangleF.Empty : g.ToPageRect(rect),
                Author = Cos.Text(d, "T"), Contents = Cos.Text(d, "Contents"), Modified = CosText.ParseDate(Cos.Text(d, "M") ?? Cos.Text(d, "CreationDate")),
                Opacity = (float)Math.Max(0, Math.Min(1, Cos.Num(d, "CA", 1))), Locked = (Cos.Int(d, "F") & 128) != 0
            };
            var bs = Cos.Dict(d, "BS"); var border = Cos.Nums(d, "Border");
            a.BorderWidth = (float)Math.Max(0, bs != null ? Cos.Num(bs, "W", 1) : border != null && border.Length >= 3 ? border[2] : 1);
            a.Subject = Cos.Text(d, "Subj");
            var dash = bs != null ? Cos.Name(bs, "S") == "D" ? Cos.Nums(bs, "D") ?? new[] { 3.0 } : null : Cos.Array(d, "Border") is CosArray ba && ba.Count > 3 ? Cos.Nums(Cos.Resolve(ba[3]) as CosArray) : null;
            if (dash != null && dash.Length > 0 && dash.All(x => x >= 0) && dash.Sum() > 0) a.Dash = dash.Select(x => (float)x).ToArray();
            a.Color = ReadColor(d, "C") ?? Color.Black;
            a.FillColor = ReadColor(d, "IC");
            switch (a.Kind)
            {
                case AnnotationKind.Highlight: case AnnotationKind.Underline: case AnnotationKind.StrikeOut: case AnnotationKind.Squiggly: case AnnotationKind.Redaction:
                    var q = Cos.Nums(d, "QuadPoints");
                    if (q != null && q.Length >= 8)
                    {
                        a.Quads = new RectangleF[q.Length / 8];
                        for (int i = 0; i < a.Quads.Length; i++)
                        {
                            var b = Box.Empty;
                            for (int k = 0; k < 4; k++) b.Add(q[i * 8 + 2 * k], q[i * 8 + 2 * k + 1]);
                            a.Quads[i] = g.ToPageRect(b);
                        }
                    }
                    else a.Quads = new[] { a.Bounds };
                    if (a.Kind == AnnotationKind.Redaction)
                    {
                        a.OverlayText = Cos.Text(d, "OverlayText"); if (a.OverlayText == "") a.OverlayText = null; a.OverlayRepeat = Cos.Get(d, "Repeat") is bool rep && rep;
                        ParseDa(Cos.Text(d, "DA"), out _, out var os, out var oc, out _); a.TextColor = oc ?? Color.White; a.FontSize = os > 0 ? (float)os : 10;
                    }
                    break;
                case AnnotationKind.Ink:
                    var ink = Cos.Array(d, "InkList");
                    a.Strokes = ReadStrokes(g, ink?.Items.Select(x => Cos.Nums(Cos.Resolve(x) as CosArray)).ToArray() ?? new double[0][]);
                    break;
                case AnnotationKind.Line: case AnnotationKind.Arrow: a.Strokes = ReadStrokes(g, Cos.Nums(d, "L")); break;
                case AnnotationKind.Polygon: case AnnotationKind.PolyLine: a.Strokes = ReadStrokes(g, Cos.Nums(d, "Vertices")); break;
                case AnnotationKind.FreeText: case AnnotationKind.Callout:
                    a.FillColor = ReadColor(d, "C");
                    ParseDa(Cos.Text(d, "DA") ?? Cos.Text(Cos.Dict(Cos.Catalog, "AcroForm"), "DA"), out var fn, out var fs, out var fc, out var sc);
                    a.TextColor = fc ?? Color.Black; a.Color = sc ?? a.TextColor;
                    if (fs > 0) a.FontSize = (float)fs;
                    a.FontName = Cos.Text(d, "LFFont") ?? DsFamily(Cos.Text(d, "DS")) ?? Fonts.FontNames.FromResource(fn);
                    var rd = Cos.Nums(d, "RD");
                    if (rd != null && rd.Length >= 4 && !rect.IsEmpty && rd[0] + rd[2] < rect.W && rd[1] + rd[3] < rect.H && a.Kind == AnnotationKind.Callout)
                        a.Bounds = g.ToPageRect(new Box(rect.X0 + rd[0], rect.Y0 + rd[3], rect.X1 - rd[2], rect.Y1 - rd[1]));
                    if (a.Kind == AnnotationKind.Callout) a.Strokes = ReadStrokes(g, Cos.Nums(d, "CL"));
                    if (bs == null && border == null) a.BorderWidth = 1;
                    break;
                case AnnotationKind.Note: a.IconName = Cos.Name(d, "Name"); break;
                case AnnotationKind.Stamp: a.StampName = Cos.Text(d, "LFStamp") ?? Cos.Name(d, "Name"); break;
                case AnnotationKind.Link: ReadTarget(d, out a.LinkPage, out _, out a.LinkUri); break;
            }
            return a;
        }

        private static string DsFamily(string ds)
        {
            if (string.IsNullOrEmpty(ds)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(ds, @"font(?:-family)?\s*:[^;]*?(?:'([^']+)'|([A-Za-z][A-Za-z ,\-]*?))\s*(?:,|;|$|\d)");
            var f = m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Split(',')[0].Trim() : null;
            return string.IsNullOrEmpty(f) || f == "bold" || f == "italic" || f == "normal" ? null : f;
        }

        /// <summary>Cached list; callers must clone what they hand out.</summary>
        internal List<PdfAnnotation> LoadAnnotations(int page)
        {
            if (_annotCache.TryGetValue(page, out var list)) return list;
            list = new List<PdfAnnotation>();
            var dicts = AnnotDicts(page); var ids = new Dictionary<int, string>();
            for (int i = 0; i < dicts.Count; i++) if (dicts[i].Key > 0) ids[dicts[i].Key] = AnnotId(page, i, dicts[i].Key, dicts[i].Value);
            var states = new Dictionary<int, KeyValuePair<DateTime, string>>();
            for (int i = 0; i < dicts.Count; i++)
            {
                var d = dicts[i].Value; var kind = KindOf(d);
                if (kind == AnnotationKind.Popup || kind == AnnotationKind.Widget) continue;
                if (IsStateReply(d))
                {
                    if (d["IRT"] is CosRef tr && Cos.Text(d, "StateModel") != "Marked")
                    {
                        var when = CosText.ParseDate(Cos.Text(d, "M")) ?? DateTime.MinValue;
                        if (!states.TryGetValue(tr.Num, out var s) || when >= s.Key) states[tr.Num] = new KeyValuePair<DateTime, string>(when, Cos.Text(d, "State"));
                    }
                    continue;
                }
                if ((Cos.Int(d, "F") & 2) != 0 && d["IRT"] == null) continue;
                var a = ReadAnnotation(page, i, dicts[i].Key, d);
                if (d["IRT"] is CosRef r && ids.TryGetValue(r.Num, out var parent)) a.ReplyToId = parent;
                list.Add(a);
            }
            for (int i = 0; i < dicts.Count; i++)
                if (states.TryGetValue(dicts[i].Key, out var st) && dicts[i].Key > 0)
                {
                    var target = list.FirstOrDefault(x => x.Id == ids[dicts[i].Key]);
                    if (target != null && st.Value != null && st.Value != "None") target.ReviewStatus = st.Value;
                }
            return _annotCache[page] = list;
        }

        internal static PdfAnnotation DeepClone(PdfAnnotation a)
        {
            var c = a.Clone();
            c.Quads = (RectangleF[])a.Quads?.Clone(); c.Dash = (float[])a.Dash?.Clone();
            c.Strokes = a.Strokes?.Select(s => (PointF[])s.Clone()).ToList();
            return c;
        }

        IReadOnlyList<PdfAnnotation> IPdfAnnotations.GetPage(int page)
        {
            CheckPage(page);
            return Read(() => (IReadOnlyList<PdfAnnotation>)LoadAnnotations(page).Select(DeepClone).ToList());
        }

        PdfAnnotation IPdfAnnotations.HitTest(int page, PointF p, float tol)
        {
            CheckPage(page);
            return Read(() =>
            {
                var l = LoadAnnotations(page);
                for (int pass = 0; pass < 2; pass++)
                    for (int i = l.Count - 1; i >= 0; i--)
                        if ((l[i].Kind == AnnotationKind.Link) == (pass == 1) && l[i].ReplyToId == null && Hits(l[i], p, tol)) return DeepClone(l[i]);
                return null;
            });
        }

        private static bool Hits(PdfAnnotation a, PointF p, float tol)
        {
            var b = a.Bounds; b.Inflate(tol, tol);
            float w = tol + a.BorderWidth / 2;
            switch (a.Kind)
            {
                case AnnotationKind.Highlight: case AnnotationKind.Underline: case AnnotationKind.StrikeOut: case AnnotationKind.Squiggly: case AnnotationKind.Redaction:
                    if (a.Quads == null) return b.Contains(p);
                    foreach (var q in a.Quads) { var r = q; r.Inflate(tol, tol); if (r.Contains(p)) return true; }
                    return false;
                case AnnotationKind.Ink: case AnnotationKind.Line: case AnnotationKind.Arrow: case AnnotationKind.PolyLine:
                    return NearLines(a.Strokes, p, w, false);
                case AnnotationKind.Polygon:
                    return NearLines(a.Strokes, p, w, true) || a.FillColor != null && a.Strokes != null && a.Strokes.Count > 0 && InPolygon(a.Strokes[0], p);
                case AnnotationKind.Callout: return b.Contains(p) || NearLines(a.Strokes, p, w, false);
                case AnnotationKind.Rectangle:
                    if (!b.Contains(p)) return false;
                    var inner = a.Bounds; inner.Inflate(-w - a.BorderWidth, -w - a.BorderWidth);
                    return a.FillColor != null || inner.Width <= 0 || inner.Height <= 0 || !inner.Contains(p);
                case AnnotationKind.Ellipse:
                    if (!b.Contains(p)) return false;
                    double rx = a.Bounds.Width / 2, ry = a.Bounds.Height / 2, cx = a.Bounds.X + rx - p.X, cy = a.Bounds.Y + ry - p.Y;
                    double E(double x, double y) => x <= 0 || y <= 0 ? 2 : cx * cx / (x * x) + cy * cy / (y * y);
                    double outer = w, inn = w + a.BorderWidth;
                    return E(rx + outer, ry + outer) <= 1 && (a.FillColor != null || E(rx - inn, ry - inn) >= 1);
                default: return b.Contains(p);
            }
        }
        private static bool NearLines(List<PointF[]> strokes, PointF p, float d, bool close)
        {
            if (strokes == null) return false;
            foreach (var s in strokes)
                for (int i = 0; i < s.Length; i++)
                {
                    if (i == s.Length - 1 && s.Length > 1 && !close) break;
                    var a = s[i]; var b = s[(i + 1) % s.Length];
                    double dx = b.X - a.X, dy = b.Y - a.Y, l = dx * dx + dy * dy, t = l == 0 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l));
                    double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y;
                    if (ex * ex + ey * ey <= d * d) return true;
                }
            return false;
        }
        private static bool InPolygon(PointF[] v, PointF p)
        {
            bool r = false;
            for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
                if (v[i].Y > p.Y != v[j].Y > p.Y && p.X < (v[j].X - v[i].X) * (p.Y - v[i].Y) / (v[j].Y - v[i].Y) + v[i].X) r = !r;
            return r;
        }
    }
}
