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
        // ------------------------------------------------------------ what is on the page

        /// <summary>An image, or shown strings that read as one piece of a line.</summary>
        private sealed class PageItem
        {
            public int First; public readonly List<int> Members = new List<int>(); public bool IsImage; public Box Bounds = Box.Empty; public StringBuilder Text = new StringBuilder(); public bool Unknown;
            public TextOp Op; public int Level; public CosStream Image; public int ImageNum; public Mx End, Placed;
        }

        private sealed class Collector : ContentRewriter
        {
            public readonly List<PageItem> Items = new List<PageItem>(); public bool TextWanted = true;
            public Collector(PdfDocument d) : base(d) { }
            protected override List<ContentOp> OnImage(ImageOp i, Level l)
            {
                var p = new PageItem { First = i.Seq, IsImage = true, Bounds = i.S.Ctm.Apply(new Box(0, 0, 1, 1)), Image = i.Image, ImageNum = i.Num, Placed = i.S.Ctm, Level = l.Id }; p.Members.Add(i.Seq); Items.Add(p);
                return null;
            }
            protected override List<ContentOp> OnText(TextOp t, Level l)
            {
                if (!TextWanted) return null;
                var f = t.S.Font; var sb = new StringBuilder(); bool unknown = false; var b = Box.Empty;
                foreach (var i in t.Items)
                {
                    if (!i.IsGlyph) { if (i.Adjust < -180 && sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' '); continue; }
                    if (f != null && !string.IsNullOrEmpty(i.G.Text) && !f.Seen.ContainsKey(i.G.Text)) f.Seen[i.G.Text] = i.G;
                    if (i.G.Text == null) unknown = true; else sb.Append(i.G.Text);
                    foreach (var c in t.Cell(i, f?.Descent ?? -220, f?.Ascent ?? 900)) b.Add(c.X, c.Y);
                }
                if (b.IsEmpty || t.S.Tr == 3 || t.S.Tr == 7) return null;
                var m = t.Matrix; var last = Items.Count > 0 ? Items[Items.Count - 1] : null; bool join = false;
                if (last?.Op != null && last.Level == l.Id && !t.Vertical && last.Op.S.Font == f && f != null && Math.Abs(last.Op.S.Size - t.S.Size) < 1e-3 && last.Op.S.Fill == t.S.Fill)
                {
                    // Same direction, same baseline, small gap.
                    var e = last.End; double sx = Math.Sqrt(m.A * m.A + m.B * m.B), sy = Math.Sqrt(m.C * m.C + m.D * m.D), em = Math.Abs(t.S.Size) * sx;
                    if (em > 0 && sy > 0 && Math.Abs(e.A - m.A) + Math.Abs(e.B - m.B) + Math.Abs(e.C - m.C) + Math.Abs(e.D - m.D) < .01 * (sx + sy))
                    {
                        double dx = m.E - e.E, dy = m.F - e.F, along = (dx * m.A + dy * m.B) / sx, off = Math.Abs(-dx * m.B + dy * m.A) / sx;
                        join = off < .05 * em && along > -.3 * em && along < .4 * em;
                        if (join && along > .15 * em && last.Text.Length > 0 && last.Text[last.Text.Length - 1] != ' ' && (sb.Length == 0 || sb[0] != ' ')) last.Text.Append(' ');
                    }
                }
                var p = join ? last : new PageItem { First = t.Seq, Op = t, Level = l.Id }; if (!join) Items.Add(p);
                p.Members.Add(t.Seq); p.Bounds.Add(b); p.Text.Append(sb); p.Unknown |= unknown;
                p.End = new Mx(1, 0, 0, 1, t.Advance, 0) * m;
                return null;
            }
        }

        private sealed class Editor : ContentRewriter
        {
            public HashSet<int> Targets; public int First; public Func<TextOp, Func<string, object, string>, bool, List<ContentOp>> Text; public Func<ImageOp, List<ContentOp>> Image; public Action Done;
            public Editor(PdfDocument d) : base(d) { }
            protected override List<ContentOp> OnText(TextOp t, Level l)
            {
                if (Text == null || !Targets.Contains(t.Seq)) return null;
                return Text(t, (n, r) => { Doc.OwnCategory(l.Own(), "Font")[n] = r; return n; }, t.Seq == First);
            }
            protected override List<ContentOp> OnImage(ImageOp i, Level l) => Image != null && Targets.Contains(i.Seq) ? Image(i) : null;
        }

        private List<PageItem> PageItems(int page, bool text = true) { var c = new Collector(this) { TextWanted = text }; c.RunPage(page); return c.Items; }

        private PageObjectInfo Describe(int page, PageItem p)
        {
            var r = new PageObjectInfo { Page = page, ObjectIndex = p.First, IsImage = p.IsImage, Bounds = Geometry(page).ToPageRect(p.Bounds) };
            if (p.IsImage) return r;
            r.Text = p.Text.ToString(); r.FontName = p.Op.S.Font?.Name ?? ""; r.Color = p.Op.S.Fill;
            var m = p.Op.Matrix; r.FontSize = (float)Math.Round(Math.Abs(p.Op.S.Size) * Math.Sqrt(m.C * m.C + m.D * m.D), 2);
            if (p.Unknown)
            {
                // Fonts without a usable encoding: PDFium knows more about the font program.
                var t = LoadText(page); var sb = new StringBuilder(); var b = r.Bounds;
                for (int i = 0; i < t.Chars.Length; i++) { var c = t.Boxes[i]; if (c.Width > 0 && b.Contains(c.X + c.Width / 2, c.Y + c.Height / 2)) sb.Append(t.Chars[i]); }
                if (sb.Length > 0) r.Text = sb.ToString();
            }
            return r;
        }

        PageObjectInfo IPdfContent.HitTestObject(int page, PointF point, float tolerance)
        {
            CheckPage(page); tolerance = Math.Max(0, tolerance);
            return Read(() =>
            {
                var g = Geometry(page); PageItem best = null;
                foreach (var p in PageItems(page)) { var b = g.ToPageRect(p.Bounds); b.Inflate(tolerance, tolerance); if (b.Contains(point)) best = p; }
                return best == null ? null : Describe(page, best);
            });
        }

        private void EditObject(PageObjectInfo o, string label, Action<PageItem, Editor> setup)
        {
            if (o == null) throw new ArgumentNullException(nameof(o));
            Require(PdfPermissions.Modify, "changing the page content"); CheckPage(o.Page);
            Edit(label, Change(ChangeKind.Page, o.Page), () =>
            {
                var p = PageItems(o.Page).FirstOrDefault(x => x.First == o.ObjectIndex && x.IsImage == o.IsImage);
                if (p == null) throw new PdfException("This object has changed. Select it again.");
                var e = new Editor(this) { Targets = new HashSet<int>(p.Members), First = p.First };
                setup(p, e);
                e.RunPage(o.Page); e.Done?.Invoke();
            });
        }

        void IPdfContent.DeleteObject(PageObjectInfo o) => EditObject(o, o != null && o.IsImage ? "Delete image" : "Delete text", (p, e) =>
        {
            e.Image = i => new List<ContentOp>();
            e.Text = (t, font, first) => { var r = t.Prefix(); r.Add(t.Without(x => true)); return r; };
        });

        void IPdfContent.MoveObject(PageObjectInfo o, RectangleF to)
        {
            if (o != null && !(to.Width > 0 && to.Height > 0)) throw new PdfException("The new position is not valid.");
            EditObject(o, o != null && o.IsImage ? "Move image" : "Move text", (p, e) =>
            {
                var from = p.Bounds; var target = Geometry(o.Page).ToUserBox(to);
                double sx = from.W > 1e-6 ? target.W / from.W : 1, sy = from.H > 1e-6 ? target.H / from.H : 1;
                var move = new Mx(sx, 0, 0, sy, target.X0 - from.X0 * sx, target.Y0 - from.Y0 * sy);
                ContentOp Matrix(string op, Mx m) => new ContentOp(op, Math.Round(m.A, 6), Math.Round(m.B, 6), Math.Round(m.C, 6), Math.Round(m.D, 6), Math.Round(m.E, 4), Math.Round(m.F, 4));
                e.Image = i => i.S.Ctm.Invertible ? new List<ContentOp> { new ContentOp("q"), Matrix("cm", i.S.Ctm * move * i.S.Ctm.Inverse()), i.Op, new ContentOp("Q") } : null;
                e.Text = (t, font, first) =>
                {
                    if (!t.S.Ctm.Invertible) return null;
                    var r = t.Prefix(); r.Add(Matrix("Tm", t.Tm * t.S.Ctm * move * t.S.Ctm.Inverse())); r.Add(t.Without(x => false));
                    // Continue where the original would have: line start, then the distance already covered.
                    r.Add(Matrix("Tm", t.Line)); double n = t.Number(t.FromLine + t.Advance);
                    if (Math.Abs(n) > 1e-6) r.Add(new ContentOp("TJ", new CosArray(new object[] { Math.Round(n, 3) })));
                    return r;
                };
            });
        }

        void IPdfContent.SetObjectText(PageObjectInfo o, string text)
        {
            if (o != null && o.IsImage) throw new PdfException("This object is a picture.");
            text = (text ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            EditObject(o, "Edit text", (p, e) =>
            {
                var fonts = new FontSet(Cos) { OneFont = true };
                e.Text = (t, addFont, first) =>
                {
                    var r = t.Prefix();
                    if (!first) { r.Add(t.Without(x => true)); return r; }
                    var f = t.S.Font; var codes = f == null || t.Vertical ? null : f.Encode(text); var a = new CosArray(); double width = 0, k = t.S.Size / 1000;
                    if (codes != null)
                    {
                        var run = new List<byte>(); void Flush() { if (run.Count > 0) a.Add(new CosString(run.ToArray())); run.Clear(); }
                        foreach (var c in codes)
                        {
                            if (c == null) { Flush(); a.Add(-280.0); width += (280 * k) * t.S.Th; continue; }
                            run.AddRange(TextOp.Bytes(c.Value)); width += (c.Value.Width * k + t.S.Tc + (c.Value.IsSpace ? t.S.Tw : 0)) * t.S.Th;
                        }
                        Flush(); if (a.Count > 0) r.Add(new ContentOp("TJ", a));
                    }
                    else if (text.Length > 0)
                    {
                        // The font lacks a character: use the installed font of the same name, or a similar one.
                        r.Add(new ContentOp("Tc", 0L)); r.Add(new ContentOp("Tw", 0L));
                        foreach (var x in fonts.Layout(text, f?.Name, t.S.Size, 0)[0].Runs)
                        {
                            addFont(x.Font.Res, x.Font.Ref); r.Add(new ContentOp("Tf", new CosName(x.Font.Res), t.S.Size));
                            var b = new byte[x.Hex.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = System.Convert.ToByte(x.Hex.Substring(2 * i, 2), 16);
                            r.Add(new ContentOp("Tj", new CosString(b))); width += x.Width * k * t.S.Th;
                        }
                        r.Add(new ContentOp("Tc", t.S.Tc)); r.Add(new ContentOp("Tw", t.S.Tw)); if (t.S.FontRes != null) r.Add(new ContentOp("Tf", new CosName(t.S.FontRes), t.S.Size));
                    }
                    double back = t.Number(t.Advance - width); if (Math.Abs(back) > 1e-3) r.Add(new ContentOp("TJ", new CosArray(new object[] { Math.Round(back, 3) })));
                    return r;
                };
                e.Done = fonts.Finish;
            });
        }

        /// <summary>Font, size and colour of the text pieces of a page.</summary>
        internal List<PageObjectInfo> Styles(int page) => Read(() => PageItems(page).Where(p => !p.IsImage).Select(p => { p.Unknown = false; return Describe(page, p); }).ToList());

        IReadOnlyList<Bitmap> IPdfContent.ExtractImages(int page)
        {
            Require(PdfPermissions.Copy, "copying images"); CheckPage(page);
            return Read(() => (IReadOnlyList<Bitmap>)Pictures(page).Select(x => x.Value).ToList());
        }
        /// <summary>Each picture of a page once, with its place in page space.</summary>
        internal List<KeyValuePair<RectangleF, Bitmap>> Pictures(int page)
        {
            var r = new List<KeyValuePair<RectangleF, Bitmap>>(); var seen = new HashSet<int>();
            foreach (var p in PageItems(page, false))
            {
                if (p.ImageNum > 0 && !seen.Add(p.ImageNum)) continue;
                var b = DecodeImage(p.Image, true); if (b != null) r.Add(new KeyValuePair<RectangleF, Bitmap>(Geometry(page).ToPageRect(p.Bounds), b));
            }
            return r;
        }

        // ------------------------------------------------------------ adding content

        private static string M(Mx m) => string.Join(" ", new[] { m.A, m.B, m.C, m.D, m.E, m.F }.Select(v => Mx.N(Math.Round(v, 5)))) + " cm ";
        private void AddFonts(CosDict page, FontSet fonts) { var d = fonts.TakeResources(); if (d == null) return; var c = OwnCategory(OwnResources(page), "Font"); foreach (var kv in d.Items) c[kv.Key] = kv.Value; Cos.Touch(page); }

        void IPdfContent.AddText(int page, RectangleF box, string text, string fontName, float fontSize, Color color)
        {
            Require(PdfPermissions.Modify, "adding text"); CheckPage(page);
            if (string.IsNullOrWhiteSpace(text)) throw new PdfException("Enter the text to add.");
            if (!(fontSize > 0 && fontSize <= 2000)) throw new PdfException("The font size is not valid.");
            Edit("Add text", Change(ChangeKind.Page, page), () =>
            {
                var p = NeedPage(page); var fonts = new FontSet(Cos); var o = new StringBuilder(M(Geometry(page).UprightFrame(box)) + Rgb(color, false) + "\n");
                double y = box.Height - fontSize * FontSet.Ascent;
                foreach (var l in fonts.Layout(text, fontName, fontSize, box.Width)) { FontSet.Show(o, l, fontSize, 0, y); y -= fontSize * FontSet.LineHeight; }
                AddFonts(p, fonts); AddPageContent(p, o.ToString(), false); fonts.Finish();
            });
        }

        void IPdfContent.AddHiddenText(int page, IReadOnlyList<HiddenWord> words)
        {
            Require(PdfPermissions.Modify, "adding text"); CheckPage(page);
            var list = (words ?? new HiddenWord[0]).Where(w => !string.IsNullOrEmpty(w.Text) && w.Box.Width > 0 && w.Box.Height > 0).ToList(); if (list.Count == 0) return;
            Edit("Recognise text", Change(ChangeKind.Page, page), () =>
            {
                var p = NeedPage(page); var font = OcrFont(); var g = Geometry(page); RemoveOcrLayer(p, font);
                string name = null; var fonts = OwnCategory(OwnResources(p), "Font");
                foreach (var kv in fonts.Items) if (kv.Value is CosRef r && r.Num == font.Num) name = kv.Key;
                if (name == null) { name = AddResource(OwnResources(p), "Font", font, "LFo"); Cos.Touch(p); }
                var o = new StringBuilder();
                foreach (var w in list)
                {
                    double size = w.Box.Height, scale = w.Box.Width / (w.Text.Length * 0.5 * size) * 100; // every code is 500/1000 wide
                    o.Append("q ").Append(M(g.UprightFrame(w.Box))).Append("BT 3 Tr /").Append(name).Append(' ').Append(Mx.N(Math.Round(size, 3))).Append(" Tf ").Append(Mx.N(Math.Round(scale, 3))).Append(" Tz 0 ").Append(Mx.N(Math.Round(size * 0.2, 3))).Append(" Td <");
                    foreach (var c in w.Text + " ") o.Append(((int)c).ToString("X4"));
                    o.Append("> Tj ET Q\n");
                }
                AddPageContent(p, o.ToString(), false);
            });
        }
        bool IPdfContent.HasVisibleText(int page) { CheckPage(page); return Read(() => PageItems(page).Any(p => !p.IsImage && p.Text.ToString().Trim().Length > 0)); }
        private sealed class HiddenTextStripper : ContentRewriter
        {
            public HiddenTextStripper(PdfDocument d) : base(d) { }
            protected override List<ContentOp> OnText(TextOp t, Level l) { if (t.S.Tr != 3) return null; var r = t.Prefix(); r.Add(t.Without(x => true)); return r; }
            protected override ContentOp OnMarkedEnd(ContentOp begin, Level l) => begin.Name == "BDC" ? new ContentOp("BMC", begin.Args[0]) : null;
        }
        void IPdfContent.RemoveHiddenText(int page)
        {
            Require(PdfPermissions.Modify, "changing the page content"); CheckPage(page);
            Edit("Remove hidden text", Change(ChangeKind.Page, page), () => new HiddenTextStripper(this).RunPage(page));
        }
        void IPdfContent.ReplaceScannedText(int page, IReadOnlyList<ScannedLine> lines)
        {
            Require(PdfPermissions.Modify, "changing the page content"); CheckPage(page);
            var list = (lines ?? new ScannedLine[0]).Where(l => l?.Words != null && l.Words.Any(w => w.Width > 0 && w.Height > 0)).ToList(); if (list.Count == 0) return;
            if (list.Any(l => !(l.FontSize > 0 && l.FontSize <= 2000) || !(l.Stretch > .05f && l.Stretch < 20) || float.IsNaN(l.Baseline.X + l.Baseline.Y + l.Angle))) throw new PdfException("The font size is not valid.");
            Edit("Edit scanned text", Change(ChangeKind.Page, page), () =>
            {
                var g = Geometry(page); var words = list.SelectMany(l => l.Words).Where(w => w.Width > 0 && w.Height > 0).ToList();
                // Hidden text of the neighbouring lines often reaches into this one, so only what crosses the middle of a word goes.
                new Redactor(this, words.Select(w => g.ToUserBox(w))) { Heal = words.Select(w => g.ToUserBox(new RectangleF(w.X, w.Y + w.Height * .35f, w.Width, w.Height * .3f))).ToList() }.RunPage(page);
                var p = NeedPage(page); var fonts = new FontSet(Cos) { OneFont = true }; var o = new StringBuilder();
                foreach (var l in list)
                {
                    var text = (l.Text ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').TrimEnd(); if (text.Trim().Length == 0) continue;
                    double a = -l.Angle * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
                    o.Append("q ").Append(M(new Mx(cos, sin, -sin, cos, 0, 0) * g.UprightFrame(new RectangleF(l.Baseline.X, l.Baseline.Y - 1, 1, 1)))).Append(Rgb(l.Color, false)).Append(' ').Append(Mx.N(Math.Round(l.Stretch * 100, 2))).Append(" Tz\n");
                    FontSet.Show(o, fonts.Layout(text, l.FontName, l.FontSize, 0)[0], l.FontSize, 0, 0); o.Append("Q\n");
                }
                if (o.Length > 0) { AddFonts(p, fonts); AddPageContent(p, o.ToString(), false); }
                fonts.Finish();
            });
        }
        /// <summary>Takes out our own earlier layer, so that recognising again does not double the text.</summary>
        private void RemoveOcrLayer(CosDict page, CosRef font)
        {
            var names = new HashSet<string>(); if (Cos.Dict(Cos.Resolve(Cos.Inherited(page, "Resources")) as CosDict, "Font") is CosDict all) foreach (var kv in all.Items) if (kv.Value is CosRef r && r.Num == font.Num) names.Add(kv.Key);
            if (names.Count == 0 || !(Cos.Get(page, "Contents") is CosArray arr)) return;
            var keep = new CosArray();
            foreach (var x in arr.Items)
            {
                // The layer is a stream of its own that shows text in this font only.
                bool layer = false; if (Cos.Resolve(x) is CosStream s) { var ops = ContentParser.Parse(Cos.Decode(s)).ToList(); var tf = ops.Where(o => o.Name == "Tf").ToList(); layer = tf.Count > 0 && tf.All(o => names.Contains(o.NameArg(0))) && ops.All(o => new[] { "q", "Q", "cm", "BT", "ET", "Tr", "Tf", "Tz", "Td", "Tj" }.Contains(o.Name)); }
                if (!layer) keep.Add(x);
            }
            if (keep.Count < arr.Count) { page["Contents"] = keep; Cos.Touch(page); }
        }
        private const string OcrFontName = "LeaflineInvisible";
        /// <summary>A font whose codes are UTF-16 units and whose only glyph is a box; shared by all pages.</summary>
        private CosRef OcrFont()
        {
            for (int i = 0; i < PageCount; i++)
                if (Cos.Resolve(NeedPage(i)["Resources"]) is CosDict res && Cos.Resolve(res["Font"]) is CosDict all)
                    foreach (var kv in all.Items) if (kv.Value is CosRef r && Cos.Resolve(r) is CosDict f && Cos.Resolve(f["BaseFont"]) is CosName n && n.ToString().TrimStart('/') == OcrFontName) return r;
            var map = "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo <</Registry (Adobe) /Ordering (UCS) /Supplement 0>> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
                "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n1 beginbfrange\n<0000> <FFFF> <0000>\nendbfrange\nendcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n";
            var program = BoxFont.Program();
            var desc = new CosDict().SetName("Type", "FontDescriptor").SetName("FontName", OcrFontName).Set("Flags", 4L).Set("FontBBox", CosArray.Of(0, -200, 500, 800)).Set("ItalicAngle", 0L).Set("Ascent", 800L).Set("Descent", -200L).Set("CapHeight", 700L).Set("StemV", 80L).Set("FontFile2", Cos.Add(CosStream.Flate(new CosDict().Set("Length1", (long)program.Length), program)));
            var cid = new CosDict().SetName("Type", "Font").SetName("Subtype", "CIDFontType2").SetName("BaseFont", OcrFontName).Set("CIDToGIDMap", Cos.Add(CosStream.Flate(null, BoxFont.AllToBox())))
                .Set("CIDSystemInfo", new CosDict().SetText("Registry", "Adobe").SetText("Ordering", "Identity").Set("Supplement", 0L)).Set("FontDescriptor", Cos.Add(desc)).Set("DW", 500L);
            return Cos.Add(new CosDict().SetName("Type", "Font").SetName("Subtype", "Type0").SetName("BaseFont", OcrFontName).SetName("Encoding", "Identity-H")
                .Set("DescendantFonts", new CosArray(new object[] { Cos.Add(cid) })).Set("ToUnicode", Cos.Add(CosStream.Flate(null, CosText.Latin1.GetBytes(map)))));
        }

        void IPdfContent.AddImage(int page, RectangleF box, Bitmap image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            Require(PdfPermissions.Modify, "adding images"); CheckPage(page);
            if (!(box.Width > 0 && box.Height > 0)) throw new PdfException("The image area is empty.");
            Edit("Add image", Change(ChangeKind.Page, page), () =>
            {
                var p = NeedPage(page); var n = AddResource(OwnResources(p), "XObject", AddImageObject(image), "LFi");
                AddPageContent(p, M(new Mx(box.Width, 0, 0, box.Height, 0, 0) * Geometry(page).UprightFrame(box)) + "/" + n + " Do\n", false);
            });
        }

        void IPdfContent.AddWatermark(int[] pages, WatermarkOptions w)
        {
            if (w == null) throw new ArgumentNullException(nameof(w));
            Require(PdfPermissions.Modify, "adding a watermark"); pages = CheckPages(pages);
            bool picture = !string.IsNullOrEmpty(w.ImagePath);
            if (!picture && string.IsNullOrWhiteSpace(w.Text)) throw new PdfException("Enter a text or choose a picture for the watermark.");
            Bitmap bmp = null;
            if (picture) { try { bmp = new Bitmap(new MemoryStream(ReadUserFile(w.ImagePath))); } catch (ArgumentException e) { throw new PdfException("\"" + Path.GetFileName(w.ImagePath) + "\" is not a supported picture.", e); } }
            using (bmp)
                Edit("Add watermark", Change(ChangeKind.Page, pages), () =>
                {
                    double scale = w.Scale > 0 ? w.Scale : 1, W, H; CosRef form; var gs = Cos.Add(new CosDict().SetName("Type", "ExtGState").Set("ca", Math.Round(Math.Max(0, Math.Min(1, w.Opacity)), 3)).Set("CA", Math.Round(Math.Max(0, Math.Min(1, w.Opacity)), 3)));
                    if (picture) { W = bmp.Width * 72.0 / 96 * scale; H = bmp.Height * 72.0 / 96 * scale; form = AddForm(Mx.N(W) + " 0 0 " + Mx.N(H) + " 0 0 cm /Im Do\n", new Box(0, 0, W, H), Mx.Identity, new CosDict().Set("XObject", new CosDict().Set("Im", AddImageObject(bmp)))); }
                    else
                    {
                        var fonts = new FontSet(Cos); double size = Math.Max(1, w.FontSize * scale); var lines = fonts.Layout(w.Text, "Helvetica-Bold", size, 0); W = Math.Max(1, lines.Max(l => l.Width)); H = lines.Count * size * FontSet.LineHeight;
                        var o = new StringBuilder(Rgb(w.Color, false) + "\n"); double y = H - size * FontSet.Ascent;
                        foreach (var l in lines) { FontSet.Show(o, l, size, (W - l.Width) / 2, y); y -= size * FontSet.LineHeight; }
                        var res = new CosDict(); if (fonts.TakeResources() is CosDict fd) res["Font"] = fd; form = AddForm(o.ToString(), new Box(0, 0, W, H), Mx.Identity, res); fonts.Finish();
                    }
                    ((CosStream)Cos.Resolve(form)).Dict["Group"] = new CosDict().SetName("S", "Transparency");
                    double a = w.Rotation * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), bw = Math.Abs(W * cos) + Math.Abs(H * sin), bh = Math.Abs(W * sin) + Math.Abs(H * cos); const double Margin = 24;
                    foreach (var i in pages)
                    {
                        var g = Geometry(i); var p = NeedPage(i); double cx = w.HAlign == HAlign.Left ? Margin + bw / 2 : w.HAlign == HAlign.Right ? g.Width - Margin - bw / 2 : g.Width / 2.0, cy = w.VAlign == VAlign.Bottom ? Margin + bh / 2 : w.VAlign == VAlign.Top ? g.Height - Margin - bh / 2 : g.Height / 2.0;
                        var m = new Mx(1, 0, 0, 1, -W / 2, -H / 2) * new Mx(cos, sin, -sin, cos, cx, cy) * g.UprightFrame(new RectangleF(0, 0, g.Width, g.Height));
                        var res = OwnResources(p); var n = AddResource(res, "XObject", form, "LFw"); var e = AddResource(res, "ExtGState", gs, "LFg");
                        AddPageContent(p, "/Artifact <</Type/Pagination/Subtype/Watermark>> BDC q /" + e + " gs " + M(m) + "/" + n + " Do Q EMC\n", w.Behind);
                    }
                });
        }

        void IPdfContent.AddHeaderFooter(int[] pages, HeaderFooterOptions o)
        {
            if (o == null) throw new ArgumentNullException(nameof(o));
            Require(PdfPermissions.Modify, "adding headers and footers"); pages = CheckPages(pages, o.PageNumbers == null);
            var parts = new[] { o.HeaderLeft, o.HeaderCenter, o.HeaderRight, o.FooterLeft, o.FooterCenter, o.FooterRight };
            if (parts.All(string.IsNullOrWhiteSpace)) throw new PdfException("Enter the text of the header or footer.");
            if (o.PageNumbers != null && o.PageNumbers.Length != pages.Length) throw new PdfException("There must be one page number for each page (" + pages.Length + ").");
            float size = o.FontSize > 0 ? Math.Min(o.FontSize, 500) : 10;
            var title = parts.Any(x => x != null && x.Contains("{title}")) ? GetMetadata().Title ?? "" : "";
            Edit("Add header and footer", Change(ChangeKind.Page, pages), () =>
            {
                var fonts = new FontSet(Cos); var date = DateTime.Now.ToString("d");
                for (int k = 0; k < pages.Length; k++)
                {
                    var g = Geometry(pages[k]); var p = NeedPage(pages[k]); var c = new StringBuilder("/Artifact <</Type/Pagination>> BDC q " + M(g.UprightFrame(new RectangleF(0, 0, g.Width, g.Height))) + Rgb(o.Color, false) + "\n");
                    for (int i = 0; i < 6; i++)
                    {
                        if (string.IsNullOrWhiteSpace(parts[i])) continue;
                        var t = System.Text.RegularExpressions.Regex.Replace(parts[i], @"\{(page|pages|date|title|file|bates)\}", x =>
                        {
                            switch (x.Groups[1].Value)
                            {
                                case "page": return (o.PageNumbers?[k] ?? o.StartNumber + k).ToString(); case "pages": return (o.PageTotal > 0 ? o.PageTotal : o.StartNumber + pages.Length - 1).ToString(); case "date": return date; case "title": return title;
                                case "file": return FilePath == null ? "" : Path.GetFileName(FilePath);
                                default: return o.BatesPrefix + (o.BatesStart + k).ToString("D" + Math.Max(1, Math.Min(20, o.BatesDigits))) + o.BatesSuffix;
                            }
                        });
                        var lines = fonts.Layout(t, "Helvetica", size, 0); double y = i < 3 ? g.Height - o.Margin - size * FontSet.Ascent : o.Margin + size * .22 + (lines.Count - 1) * size * FontSet.LineHeight;
                        foreach (var l in lines) { FontSet.Show(c, l, size, i % 3 == 0 ? o.Margin : i % 3 == 1 ? (g.Width - l.Width) / 2 : g.Width - o.Margin - l.Width, y); y -= size * FontSet.LineHeight; }
                    }
                    AddFonts(p, fonts); AddPageContent(p, c + "Q EMC\n", false);
                }
                fonts.Finish();
            });
        }

        void IPdfContent.SetBackground(int[] pages, Color color)
        {
            Require(PdfPermissions.Modify, "changing the background"); pages = CheckPages(pages);
            Edit("Set background", Change(ChangeKind.Page, pages), () =>
            {
                foreach (var i in pages) { var b = Geometry(i).Media; AddPageContent(NeedPage(i), "/Artifact <</Type/Background>> BDC " + Rgb(color, false) + Mx.N(b.X0) + " " + Mx.N(b.Y0) + " " + Mx.N(b.W) + " " + Mx.N(b.H) + " re f EMC\n", true, true); }
            });
        }
    }
}
