using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    internal sealed class GState
    {
        public Mx Ctm; public PdfFont Font; public string FontRes; public double Size, Tc, Tw, Th = 1, TL, Ts, LineWidth = 1; public int Tr;
        public Color Fill = Color.Black; public object FillSpace; public string FillPattern, StrokePattern; public ContentRewriter.PatternUse FillTile, StrokeTile;
        public GState Clone() => (GState)MemberwiseClone();
    }

    /// <summary>An element of a shown string: a glyph, or an adjustment as in TJ.</summary>
    internal struct TextItem { public bool IsGlyph; public Glyph G; public double Adjust; /// <summary>Position along the line before this element, in text space.</summary>
        public double At, Advance; }

    internal sealed class TextOp
    {
        public int Seq; public ContentOp Op; public GState S; public Mx Tm, Line; public double FromLine, Advance; public List<TextItem> Items = new List<TextItem>();
        public Mx Matrix => Tm * S.Ctm;
        public bool Vertical => S.Font != null && S.Font.Vertical;
        /// <summary>Corners of a glyph cell in user space.</summary>
        public PointF[] Cell(TextItem i, double descent, double ascent, double inset = 0)
        {
            double z = S.Size / 1000, x0, x1, y0 = descent * z + S.Ts, y1 = ascent * z + S.Ts;
            if (Vertical) { x0 = -i.G.Vx * z * S.Th; x1 = x0 + i.G.Width * z * S.Th; double top = i.At + (ascent - i.G.Vy) * z; y1 = top; y0 = i.At + (descent - i.G.Vy) * z; }
            else { x0 = i.At; x1 = i.At + i.G.Width * z * S.Th; }
            double e = inset * Math.Abs(S.Size * S.Th); if (x1 - x0 > 2 * e) { x0 += e; x1 -= e; }
            var m = Matrix; var r = new PointF[4];
            m.Apply(x0, y0, out var x, out var y); r[0] = new PointF((float)x, (float)y); m.Apply(x1, y0, out x, out y); r[1] = new PointF((float)x, (float)y);
            m.Apply(x1, y1, out x, out y); r[2] = new PointF((float)x, (float)y); m.Apply(x0, y1, out x, out y); r[3] = new PointF((float)x, (float)y);
            return r;
        }
        /// <summary>TJ number that moves by a distance in text space.</summary>
        public double Number(double distance) { double k = S.Size * (Vertical ? 1 : S.Th); return Math.Abs(k) < 1e-9 ? 0 : -distance * 1000 / k; }

        /// <summary>Line change and spacing that ' and " imply, so that the rest can be written as TJ.</summary>
        public List<ContentOp> Prefix()
        {
            var r = new List<ContentOp>();
            if (Op.Name == "\"") { r.Add(new ContentOp("Tw", S.Tw)); r.Add(new ContentOp("Tc", S.Tc)); }
            if (Op.Name == "\"" || Op.Name == "'") r.Add(new ContentOp("T*"));
            return r;
        }
        public static byte[] Bytes(Glyph g) { var b = new byte[g.Bytes]; for (int i = 0; i < b.Length; i++) b[i] = (byte)(g.Code >> 8 * (b.Length - 1 - i)); return b; }

        /// <summary>Shows only some elements; the others leave a gap of the same size.</summary>
        public ContentOp Without(Func<TextItem, bool> gone) => Without(Items.Select(i => i.IsGlyph && !gone(i)).ToArray());
        public ContentOp Without(bool[] keep)
        {
            var a = new CosArray(); var run = new List<byte>(); double gap = 0;
            void Text() { if (run.Count > 0) a.Add(new CosString(run.ToArray())); run.Clear(); }
            void Gap() { if (Math.Abs(gap) > 1e-6) a.Add(Math.Round(gap, 3)); gap = 0; }
            for (int n = 0; n < Items.Count; n++)
            {
                var i = Items[n];
                if (keep[n]) { Gap(); run.AddRange(Bytes(i.G)); continue; }
                if (run.Count > 0) Text();
                gap += i.IsGlyph ? Number(i.Advance) : i.Adjust;
            }
            Text(); Gap();
            return new ContentOp("TJ", a);
        }
    }

    internal sealed class ImageOp { public int Seq; public ContentOp Op; public GState S; public CosStream Image; public int Num; public string Name; public bool Inline; }

    internal sealed class PathOp
    {
        public List<ContentOp> Build; public ContentOp Paint; public GState S; public string Clip;
        public bool Fills => Paint.Name == "f" || Paint.Name == "F" || Paint.Name == "f*" || Paint.Name[0] == 'B' || Paint.Name[0] == 'b';
        public bool Strokes => Paint.Name == "S" || Paint.Name == "s" || Paint.Name[0] == 'B' || Paint.Name[0] == 'b';
        public bool EvenOdd => Paint.Name.EndsWith("*", StringComparison.Ordinal);
        public bool Closes => Paint.Name == "s" || Paint.Name[0] == 'b';
    }

    /// <summary>
    /// Runs through the content of a page, including form XObjects, keeping track of the graphics state. Subclasses look at the
    /// elements and may replace them; changed forms are copied so that other uses keep the original.
    /// </summary>
    internal class ContentRewriter
    {
        protected sealed class Level
        {
            public CosDict Res; public Func<CosDict> Own; public bool Changed; public int Id;
            public readonly HashSet<string> Used = new HashSet<string>(); public Level Parent; public Mx Base = Mx.Identity;
            public readonly Dictionary<string, PatternUse> Patterns = new Dictionary<string, PatternUse>();
            public List<KeyValuePair<ContentOp, bool>> Marks = new List<KeyValuePair<ContentOp, bool>>();
        }
        /// <summary>A tiling pattern as one content stream uses it.</summary>
        internal sealed class PatternUse { public CosStream Pattern; public Mx Base; public bool Touched; public readonly List<ContentOp> Ops = new List<ContentOp>(); }
        /// <summary>Forms were nested so deeply that some were not looked at.</summary>
        public bool Incomplete { get; private set; }
        protected readonly PdfDocument Doc; protected readonly CosDocument Cos;
        private readonly Dictionary<CosDict, PdfFont> _fonts = new Dictionary<CosDict, PdfFont>();
        private readonly HashSet<CosStream> _open = new HashSet<CosStream>();
        private int _seq, _levels; protected bool VisitMasks;
        /// <summary>Tells whether an optional-content dictionary is hidden; content in hidden layers is then removed.</summary>
        protected Func<object, bool> HiddenLayer;

        public ContentRewriter(PdfDocument d) { Doc = d; Cos = d.Cos; }

        // Null keeps the element.
        protected virtual List<ContentOp> OnText(TextOp t, Level l) => null;
        protected virtual List<ContentOp> OnImage(ImageOp i, Level l) => null;
        protected virtual List<ContentOp> OnPath(PathOp p, Level l) => null;
        protected virtual List<ContentOp> OnShading(ContentOp op, GState s, Level l) => null;
        /// <summary>False skips a form. Its elements then get no numbers, so the answer must not depend on edits.</summary>
        protected virtual bool OnForm(CosStream form, Mx ctm) => true;
        /// <summary>May drop replacement texts from marked content in which something was removed.</summary>
        protected virtual ContentOp OnMarkedEnd(ContentOp begin, Level l) => null;

        /// <summary>Marked content begins or ends; props may be null.</summary>
        protected virtual void OnMarkedOpen(ContentOp op, CosDict props) { }
        protected virtual void OnMarkedClose() { }
        /// <summary>Asks OnMarkedEnd about all marked content, not only where something was removed.</summary>
        protected virtual bool EveryMark => false;
        /// <summary>A marked point; may return a replacement.</summary>
        protected virtual ContentOp OnPoint(ContentOp op, CosDict props) => null;
        /// <summary>Returns a changed copy of a pattern whose Touched flag was set.</summary>
        protected virtual CosRef OnPattern(PatternUse p) => null;

        /// <summary>Processes a page and stores the result. Returns whether anything changed.</summary>
        public bool RunPage(int index)
        {
            var page = Doc.NeedPage(index); _seq = 0; _levels = 0;
            var res = Cos.Resolve(Cos.Inherited(page, "Resources")) as CosDict ?? new CosDict();
            var l = new Level { Res = res, Id = _levels++ }; l.Own = () => { l.Res = Doc.OwnResources(page); Cos.Touch(page); return l.Res; };
            var o = Run(Doc.ContentBytes(page), l, new GState { Ctm = Mx.Identity }, 0);
            FinishPatterns(o, l);
            if (!l.Changed) return false;
            page["Contents"] = Cos.Add(CosStream.Flate(null, ContentParser.Write(o)));
            Scan(o, l.Used); page["Resources"] = Prune(l); Cos.Touch(page);
            return true;
        }

        /// <summary>Processes a stream on its own, such as a pattern cell. Returns a changed copy or null.</summary>
        public CosRef RunStream(CosStream s, Mx ctm) { _seq = 0; _levels = 0; return Form(s, new Level { Res = new CosDict() }, new GState { Ctm = ctm }, 0, false); }

        private void FinishPatterns(List<ContentOp> o, Level l)
        {
            foreach (var p in l.Patterns.Values)
            {
                if (!p.Touched || !(OnPattern(p) is CosRef r)) continue;
                var name = Put(l, "Pattern", r, "LFp"); l.Changed = true;
                for (int i = 0; i < o.Count; i++) if (p.Ops.Contains(o[i])) { var a = o[i].Args.ToArray(); a[a.Length - 1] = new CosName(name); o[i] = new ContentOp(o[i].Name, a); }
            }
        }
        private static PatternUse Pattern(Level l, CosDocument cos, string name, ContentOp op)
        {
            if (!(cos.Resolve(cos.Dict(l.Res, "Pattern")?[name]) is CosStream s)) return null;
            if (!l.Patterns.TryGetValue(name, out var p)) l.Patterns[name] = p = new PatternUse { Pattern = s, Base = l.Base };
            p.Ops.Add(op); return p;
        }

        /// <summary>Notes the resource names in finished operators. Names that were replaced must not count.</summary>
        private static void Scan(List<ContentOp> ops, HashSet<string> used)
        {
            void Add(string category, string name) { if (name != null) used.Add(category + "/" + name); }
            foreach (var o in ops)
                switch (o.Name)
                {
                    case "Do": Add("XObject", o.NameArg(0)); break; case "Tf": Add("Font", o.NameArg(0)); break; case "gs": Add("ExtGState", o.NameArg(0)); break; case "sh": Add("Shading", o.NameArg(0)); break;
                    case "cs": case "CS": Add("ColorSpace", o.NameArg(0)); break; case "scn": case "SCN": case "sc": case "SC": Add("Pattern", o.NameArg(o.Args.Count - 1)); break;
                    case "BDC": case "DP": Add("Properties", o.NameArg(1)); break;
                    case "BI": Add("ColorSpace", (o.ImageDict["CS"] as CosName)?.Value); Add("ColorSpace", (o.ImageDict["ColorSpace"] as CosName)?.Value); break;
                }
        }

        /// <summary>Resources that are still named, so that replaced images and forms do not stay behind.</summary>
        private CosDict Prune(Level l)
        {
            var r = new CosDict();
            foreach (var kv in l.Res.Items)
            {
                if (kv.Key == "ProcSet" || !(Cos.Resolve(kv.Value) is CosDict c)) { r[kv.Key] = kv.Value; continue; }
                var n = new CosDict(); foreach (var e in c.Items) if (l.Used.Contains(kv.Key + "/" + e.Key) || kv.Key == "ColorSpace" && e.Key.StartsWith("Default", StringComparison.Ordinal)) n[e.Key] = e.Value;
                if (n.Items.Count > 0) r[kv.Key] = n;
            }
            return r;
        }

        protected string Put(Level l, string category, object value, string prefix) => Doc.AddResource(l.Own(), category, value, prefix);

        private object Res(Level l, string category, string name) => name == null ? null : Cos.Dict(l.Res, category)?[name];

        private PdfFont Font(CosDict d)
        {
            if (d == null) return null;
            if (!_fonts.TryGetValue(d, out var f)) { try { f = PdfFont.Load(Cos, d); } catch (Exception e) when (e is CosDamagedException || e is PdfException) { f = new PdfFont { Exact = false }; } _fonts[d] = f; }
            return f;
        }

        private List<ContentOp> Run(byte[] content, Level l, GState s, int depth)
        {
            var o = new List<ContentOp>(); var stack = new Stack<GState>(); Mx tm = Mx.Identity, line = Mx.Identity; double along = 0;
            List<ContentOp> path = null; string clip = null; var marks = new Stack<KeyValuePair<int, bool>>(); int hidden = 0;
            void NewLine(double x, double y) { line = new Mx(1, 0, 0, 1, x, y) * line; tm = line; along = 0; }
            void CloseMark()
            {
                var top = marks.Pop(); if (top.Value) { hidden--; return; }
                OnMarkedClose(); if (l.Marks.Count == 0) return;
                var mk = l.Marks[l.Marks.Count - 1]; l.Marks.RemoveAt(l.Marks.Count - 1);
                if ((mk.Value || EveryMark) && OnMarkedEnd(mk.Key, l) is ContentOp nb) { o[top.Key] = nb; l.Changed = true; }
            }
            void Emit(ContentOp op, List<ContentOp> repl) { if (repl == null) { o.Add(op); return; } o.AddRange(repl); l.Changed = true; }
            foreach (var op in ContentParser.Parse(content))
            {
                switch (op.Name)
                {
                    case "q": stack.Push(s.Clone()); break;
                    case "Q": if (stack.Count > 0) s = stack.Pop(); break;
                    case "cm": s.Ctm = new Mx(op.Num(0), op.Num(1), op.Num(2), op.Num(3), op.Num(4), op.Num(5)) * s.Ctm; break;
                    case "w": s.LineWidth = op.Num(0); break;
                    case "gs":
                    {
                        var r = Res(l, "ExtGState", op.NameArg(0)); var g = Cos.Resolve(r) as CosDict; if (g == null) break;
                        if (g.Has("LW")) s.LineWidth = Cos.Num(g, "LW");
                        if (Cos.Array(g, "Font") is CosArray fa) { s.Font = Font(Cos.Resolve(fa[0]) as CosDict); s.Size = CosDocument.ToNum(Cos.Resolve(fa[1])); s.FontRes = null; }
                        if (!VisitMasks || !(Cos.Get(g, "SMask") is CosDict sm) || !(Cos.Get(sm, "G") is CosStream mg)) break;
                        var repl = Form(mg, l, new GState { Ctm = s.Ctm }, depth); if (repl == null) break;
                        var ng = new CosDict(); foreach (var kv in g.Items) ng[kv.Key] = kv.Value; var nm = new CosDict(); foreach (var kv in sm.Items) nm[kv.Key] = kv.Value; nm["G"] = repl; ng["SMask"] = nm;
                        Emit(op, new List<ContentOp> { new ContentOp("gs", new CosName(Put(l, "ExtGState", Cos.Add(ng), "LFg"))) }); continue;
                    }
                    case "BT": tm = line = Mx.Identity; along = 0; break;
                    case "Tc": s.Tc = op.Num(0); break; case "Tw": s.Tw = op.Num(0); break; case "Tz": s.Th = op.Num(0) / 100; break; case "TL": s.TL = op.Num(0); break;
                    case "Ts": s.Ts = op.Num(0); break; case "Tr": s.Tr = (int)op.Num(0); break;
                    case "Tf": s.FontRes = op.NameArg(0); s.Font = Font(Cos.Resolve(Res(l, "Font", s.FontRes)) as CosDict); s.Size = op.Num(1); break;
                    case "Td": NewLine(op.Num(0), op.Num(1)); break; case "TD": s.TL = -op.Num(1); NewLine(op.Num(0), op.Num(1)); break;
                    case "Tm": line = tm = new Mx(op.Num(0), op.Num(1), op.Num(2), op.Num(3), op.Num(4), op.Num(5)); along = 0; break; case "T*": NewLine(0, -s.TL); break;
                    case "Tj": case "TJ": case "'": case "\"":
                    {
                        if (op.Name == "\"") { s.Tw = op.Num(0); s.Tc = op.Num(1); }
                        if (op.Name == "'" || op.Name == "\"") NewLine(0, -s.TL);
                        var t = new TextOp { Seq = _seq++, Op = op, S = s.Clone(), Tm = tm, Line = line, FromLine = along };
                        var arg = op.Args.Count > 0 ? op.Args[op.Args.Count - 1] : null; double at = 0; bool v = t.Vertical;
                        foreach (var x in arg is CosArray ar ? ar.Items : new List<object> { arg })
                        {
                            if (x is long || x is double) { double n = CosDocument.ToNum(x), d = -n / 1000 * s.Size * (v ? 1 : s.Th); t.Items.Add(new TextItem { Adjust = n, At = at, Advance = d }); at += d; continue; }
                            if (!(x is CosString str)) continue;
                            foreach (var g in s.Font?.Decode(str.Bytes) ?? str.Bytes.Select(b => new Glyph { Code = b, Bytes = 1, Width = 500 }))
                            {
                                double d = (v ? g.Wy : g.Width) / 1000 * s.Size + s.Tc + (g.IsSpace ? s.Tw : 0); if (!v) d *= s.Th;
                                t.Items.Add(new TextItem { IsGlyph = true, G = g, At = at, Advance = d }); at += d;
                            }
                        }
                        t.Advance = at;
                        var repl = hidden > 0 ? t.Prefix().Concat(new[] { t.Without(i => true) }).ToList() : OnText(t, l);
                        Emit(op, repl);
                        tm = (v ? new Mx(1, 0, 0, 1, 0, at) : new Mx(1, 0, 0, 1, at, 0)) * tm; along += at;
                        continue;
                    }
                    case "g": s.Fill = Gray(op.Num(0)); s.FillSpace = null; s.FillPattern = null; s.FillTile = null; break;
                    case "rg": s.Fill = FromRgb(op.Num(0), op.Num(1), op.Num(2)); s.FillPattern = null; s.FillTile = null; break;
                    case "k": s.Fill = FromCmyk(op.Num(0), op.Num(1), op.Num(2), op.Num(3)); s.FillPattern = null; s.FillTile = null; break;
                    case "G": case "RG": case "K": s.StrokePattern = null; s.StrokeTile = null; break;
                    case "cs": s.FillSpace = Cos.Resolve(Res(l, "ColorSpace", op.NameArg(0))) ?? (op.Args.Count > 0 ? op.Args[0] : null); s.Fill = Color.Black; s.FillPattern = null; s.FillTile = null; break;
                    case "CS": Res(l, "ColorSpace", op.NameArg(0)); s.StrokePattern = null; s.StrokeTile = null; break;
                    case "sc": case "scn":
                        s.FillPattern = op.NameArg(op.Args.Count - 1); s.FillTile = null; if (s.FillPattern != null) { s.FillTile = Pattern(l, Cos, s.FillPattern, op); break; }
                        s.Fill = Convert(s.FillSpace, op); break;
                    case "SC": case "SCN": s.StrokePattern = op.NameArg(op.Args.Count - 1); s.StrokeTile = s.StrokePattern == null ? null : Pattern(l, Cos, s.StrokePattern, op); break;
                    case "m": case "l": case "c": case "v": case "y": case "h": case "re": (path = path ?? new List<ContentOp>()).Add(op); continue;
                    case "W": case "W*": clip = op.Name; continue;
                    case "S": case "s": case "f": case "F": case "f*": case "B": case "B*": case "b": case "b*": case "n":
                    {
                        var p = new PathOp { Build = path ?? new List<ContentOp>(), Paint = op, S = s, Clip = clip }; path = null; clip = null;
                        var repl = hidden > 0 && op.Name != "n" ? Plain(p, "n") : p.Build.Count == 0 ? null : OnPath(p, l);
                        if (repl == null) { if (p.Build.Count > 0) o.AddRange(Plain(p, null)); } else Emit(op, repl);
                        continue;
                    }
                    case "sh": Res(l, "Shading", op.NameArg(0)); Emit(op, hidden > 0 ? new List<ContentOp>() : OnShading(op, s, l)); continue;
                    case "BI":
                    {
                        var im = new ImageOp { Seq = _seq++, Op = op, S = s, Inline = true, Image = Doc.InlineImage(op, l.Res) };
                        Emit(op, hidden > 0 ? new List<ContentOp>() : OnImage(im, l)); continue;
                    }
                    case "Do":
                    {
                        var name = op.NameArg(0); var r = Res(l, "XObject", name); var x = Cos.Resolve(r) as CosStream;
                        if (x == null) break;
                        if (hidden > 0 || HiddenLayer != null && x.Dict.Has("OC") && HiddenLayer(x.Dict["OC"])) { Emit(op, new List<ContentOp>()); continue; }
                        if (Cos.Name(x.Dict, "Subtype") == "Image") { Emit(op, OnImage(new ImageOp { Seq = _seq++, Op = op, S = s, Image = x, Num = (r as CosRef)?.Num ?? 0, Name = name }, l)); continue; }
                        var nf = Form(x, l, s, depth); if (nf == null) break;
                        Emit(op, new List<ContentOp> { new ContentOp("Do", new CosName(Put(l, "XObject", nf, "LFf"))) }); continue;
                    }
                    case "DP": if (OnPoint(op, Props(l, op)) is ContentOp np) { o.Add(np); l.Changed = true; continue; } break;
                    case "BMC": case "BDC":
                    {
                        if (op.Name == "BDC" && op.NameArg(1) != null)
                        {
                            var props = Res(l, "Properties", op.NameArg(1));
                            if (HiddenLayer != null && op.NameArg(0) == "OC" && props != null && HiddenLayer(props)) { hidden++; marks.Push(new KeyValuePair<int, bool>(o.Count, true)); break; }
                        }
                        marks.Push(new KeyValuePair<int, bool>(o.Count, false)); l.Marks.Add(new KeyValuePair<ContentOp, bool>(op, false)); OnMarkedOpen(op, Props(l, op)); break;
                    }
                    case "EMC":
                        if (marks.Count > 0) CloseMark(); break;
                }
                o.Add(op);
            }
            while (marks.Count > 0) CloseMark();      // sequences may lack their end
            return o;
        }
        protected CosDict Props(Level l, ContentOp op) => op.Args.Count < 2 ? null : op.Args[1] as CosDict ?? Cos.Resolve(Res(l, "Properties", op.NameArg(1))) as CosDict;
        /// <summary>Notes that something inside the open marked-content sequences was removed, including those around the form.</summary>
        protected static void Dirty(Level l) { for (; l != null; l = l.Parent) for (int i = 0; i < l.Marks.Count; i++) l.Marks[i] = new KeyValuePair<ContentOp, bool>(l.Marks[i].Key, true); }

        protected static List<ContentOp> Plain(PathOp p, string paint) { var r = new List<ContentOp>(p.Build); if (p.Clip != null) r.Add(new ContentOp(p.Clip)); r.Add(paint == null ? p.Paint : new ContentOp(paint)); return r; }

        /// <summary>Returns a changed copy of a form, or null.</summary>
        private CosRef Form(CosStream f, Level parent, GState s, int depth, bool matrix = true)
        {
            if (depth > 14) { Incomplete = true; return null; }
            if (!_open.Add(f)) return null;
            try
            {
                var ctm = matrix ? Mx.From(Cos.Nums(f.Dict, "Matrix")) * s.Ctm : s.Ctm;
                var own = Cos.Dict(f.Dict, "Resources"); Level l;
                // A form without resources borrows those of the page, so its names must be seen even when it is not affected.
                if (own != null && !OnForm(f, ctm)) return null;
                if (own == null) { l = new Level { Res = parent.Res, Id = _levels++ }; }
                else l = new Level { Res = own, Id = _levels++ };
                l.Parent = parent; l.Base = ctm;
                bool copied = false; l.Own = () => { if (!copied) { var c = new CosDict(); foreach (var kv in l.Res.Items) c[kv.Key] = Cos.Resolve(kv.Value) is CosDict cd ? Copy(cd) : kv.Value; l.Res = c; copied = true; } return l.Res; };
                var st = s.Clone(); st.Ctm = ctm;
                var o = Run(Cos.Decode(f), l, st, depth + 1);
                FinishPatterns(o, l); Scan(o, l.Used);
                if (l.Changed)
                {
                    var d = Copy(f.Dict); foreach (var k in new[] { "Filter", "DecodeParms", "Length", "F", "FFilter", "FDecodeParms", "PieceInfo", "LastModified", "Metadata", "StructParents", "StructParent" }) d[k] = null;
                    d["Resources"] = Prune(l);
                    return Cos.Add(CosStream.Flate(d, ContentParser.Write(o)));
                }
                if (own == null) parent.Used.UnionWith(l.Used);
                return null;
            }
            finally { _open.Remove(f); }
        }
        protected static CosDict Copy(CosDict d) { var c = new CosDict(); foreach (var kv in d.Items) c[kv.Key] = kv.Value; return c; }

        // ------------------------------------------------------------ colours (for display only)

        private static int B(double v) => (int)Math.Round(255 * Math.Max(0, Math.Min(1, v)));
        private static Color Gray(double g) => Color.FromArgb(B(g), B(g), B(g));
        private static Color FromRgb(double r, double g, double b) => Color.FromArgb(B(r), B(g), B(b));
        private static Color FromCmyk(double c, double m, double y, double k) => FromRgb((1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k));
        private Color Convert(object space, ContentOp op)
        {
            var a = space as CosArray; var n = (space as CosName)?.Value ?? (Cos.Resolve(a?[0]) as CosName)?.Value; int c = op.Args.Count(x => x is long || x is double);
            if (n == "Separation" || n == "DeviceN") return Gray(1 - op.Num(0));
            if (n == "Lab") return Gray(op.Num(0) / 100);
            if (n == "Indexed") return Color.Black;
            return c >= 4 ? FromCmyk(op.Num(0), op.Num(1), op.Num(2), op.Num(3)) : c == 3 ? FromRgb(op.Num(0), op.Num(1), op.Num(2)) : c == 1 ? Gray(op.Num(0)) : Color.Black;
        }
    }
}
