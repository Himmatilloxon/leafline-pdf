using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class ContentTests
    {
        private static void Shot(IPdfDocument d, int page, string name) { var s = Environment.GetEnvironmentVariable("LEAFLINE_SHOTS"); if (s != null) using (var p = d.Page(page, 1.5f)) p.Save(Path.Combine(s, name + ".png")); }
        private static int Changed(Bitmap a, Bitmap b, RectangleF outside)
        {
            Color[] x = Util.Pixels(a), y = Util.Pixels(b); int n = 0;
            for (int i = 0; i < x.Length; i++) if (!outside.Contains(i % a.Width, i / a.Width) && !x[i].IsNear(y[i], 25)) n++;
            return n;
        }

        [Theory, InlineData(0), InlineData(1), InlineData(2), InlineData(3), InlineData(8), InlineData(9), InlineData(10)]
        public void Added_text_and_image_are_upright_in_place_and_movable(int page)
        {
            using (var w = new Work())
            using (var img = new Bitmap(40, 20))
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                using (var g = Graphics.FromImage(img)) { g.Clear(Color.Blue); g.FillRectangle(Brushes.Lime, 0, 0, 20, 10); }
                using (var before = d.Page(page))
                {
                    var tb = new RectangleF(60, 150, 140, 40); var ib = new RectangleF(80, 220, 80, 40);
                    d.Content.AddText(page, tb, "Привет world", "Segoe UI", 14, Color.Red); d.Content.AddImage(page, ib, img);
                    using (var p = d.Page(page))
                    {
                        Assert.True(p.GetPixel(90, 225).IsNear(Color.Lime)); Assert.True(p.GetPixel(150, 250).IsNear(Color.Blue)); Assert.True(Util.Count(p, Rectangle.Round(tb), c => c.R > 200 && c.G < 120) > 60);
                        Assert.Equal(0, Changed(before, p, RectangleF.Union(tb, ib)));
                    }
                    var t = d.Content.HitTestObject(page, new PointF(75, 158), 2); Assert.False(t.IsImage); Assert.Equal("Привет world", t.Text); Assert.Equal(14, t.FontSize, 1); Assert.True(t.Color.IsNear(Color.Red)); Assert.Equal(60, t.Bounds.Left, 0);
                    var i = d.Content.HitTestObject(page, new PointF(120, 240), 0); Assert.True(i.IsImage); Util.Near(ib, i.Bounds);
                    d.Content.MoveObject(i, new RectangleF(100, 280, 40, 60)); d.Content.MoveObject(t, new RectangleF(t.Bounds.X + 50, t.Bounds.Y + 30, t.Bounds.Width, t.Bounds.Height));
                    using (var p = d.Page(page)) { Assert.True(p.GetPixel(105, 290).IsNear(Color.Lime)); Assert.True(p.GetPixel(135, 330).IsNear(Color.Blue)); Assert.True(p.GetPixel(90, 225).IsNear(Color.White)); }
                    var t2 = d.Content.HitTestObject(page, new PointF(125, 188), 2); Assert.Equal("Привет world", t2.Text); Util.Near(new RectangleF(t.Bounds.X + 50, t.Bounds.Y + 30, t.Bounds.Width, t.Bounds.Height), t2.Bounds);
                    d.Content.DeleteObject(t2); d.Content.DeleteObject(d.Content.HitTestObject(page, new PointF(120, 310), 0));
                    using (var p = d.Page(page)) Assert.Equal(0, Util.Diff(before, p));
                    d.Save(w["o.pdf"]); Assert.Equal("ok", Util.Py("d=pymupdf.open(f)\n[p.get_text() for p in d]\nprint('ok')", w["o.pdf"]));
                }
            }
        }

        private static string Sample(Work w)
        {
            // Text in one object: Td, TJ, a bold word in the middle, ' and " operators; then a form drawn twice.
            var c = "BT /F1 20 Tf 50 300 Td (Hello ) Tj [(brave )-20(new)] TJ /F2 20 Tf ( World) Tj /F1 20 Tf 0 -30 Td 24 TL (Second line) Tj (Third) ' 3 1 (Fourth one) \" ET q 1 0 0 1 0 -100 cm /X0 Do Q q .5 0 0 .5 200 0 cm /X0 Do Q 1 0 0 rg 300 300 50 50 re f";
            Raw.Write(w["s.pdf"], "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 400 400]/Contents 4 0 R/Resources<</Font<</F1 5 0 R/F2 6 0 R>>/XObject<</X0 7 0 R>>>>>>",
                Raw.Stream("", c), "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica-Bold/Encoding/WinAnsiEncoding>>",
                Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 400 400]/Resources<</Font<</F1 5 0 R>>>>", "BT /F1 16 Tf 50 150 Td (Inside form) Tj ET"));
            return w["s.pdf"];
        }

        [Fact]
        public void Header_numbers_can_be_given()
        {
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                var o = new HeaderFooterOptions { FooterCenter = "Nr {page} von {pages}", PageNumbers = new[] { 7, 42 }, PageTotal = 99 };
                Assert.Throws<PdfException>(() => d.Content.AddHeaderFooter(new[] { 0, 1, 2 }, o)); Assert.False(d.IsModified);
                d.Content.AddHeaderFooter(new[] { 3, 1 }, o); Assert.Contains("Nr 7 von 99", d.Text.GetText(3)); Assert.Contains("Nr 42 von 99", d.Text.GetText(1)); Assert.DoesNotContain("von", d.Text.GetText(0));
            }
        }

        [Fact]
        public void Editing_one_run_leaves_the_rest_in_place()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Sample(w)))
            using (var before = d.Page(0))
            {
                var o = d.Content.HitTestObject(0, new PointF(60, 95), 1); Assert.Equal("Hello brave new", o.Text); Assert.Equal("Helvetica", o.FontName); Assert.Equal(20, o.FontSize);
                d.Content.SetObjectText(o, "Jello");
                using (var p = d.Page(0)) { Assert.Equal(0, Changed(before, p, RectangleF.Inflate(o.Bounds, 1, 3))); Assert.True(Changed(before, p, RectangleF.Empty) > 100); }
                Assert.Contains("Jello", d.Text.GetText(0)); Assert.DoesNotContain("brave", d.Text.GetText(0));
                var third = d.Content.HitTestObject(0, new PointF(60, 149), 1); Assert.Equal("Third", third.Text); d.Content.SetObjectText(third, "Третья");
                var fourth = d.Content.HitTestObject(0, new PointF(60, 173), 1); Assert.Equal("Fourth one", fourth.Text); d.Content.MoveObject(fourth, new RectangleF(fourth.Bounds.X + 100, fourth.Bounds.Y, fourth.Bounds.Width, fourth.Bounds.Height));
                var t = d.Text.GetText(0); Assert.Contains("Третья", t); Assert.Contains("Second line", t); Assert.Contains("Fourth one", t); Assert.Contains("World", t);
                using (var p = d.Page(0)) Assert.Equal(0, Changed(before, p, new RectangleF(40, 80, 330, 105)));
                // Inside a form that is used twice: only one use changes.
                var f = d.Content.HitTestObject(0, new PointF(60, 345), 1); Assert.Equal("Inside form", f.Text); d.Content.SetObjectText(f, "Only here");
                t = d.Text.GetText(0); Assert.Contains("Only here", t); Assert.Contains("Inside form", t);
                Shot(d, 0, "edit"); d.Save(w["o.pdf"]);
                var py = Util.Py("print(pymupdf.open(f)[0].get_text())", w["o.pdf"]); Assert.Contains("Третья", py); Assert.Contains("Only here", py);
                Assert.Throws<PdfException>(() => d.Content.SetObjectText(new PageObjectInfo { Page = 0, ObjectIndex = 999 }, "x"));
                while (d.CanUndo) { d.Undo(); Shot(d, 0, "undo" + d.UndoLabel); } using (var p = d.Page(0)) Assert.Equal(0, Util.Diff(before, p));
            }
        }

        [Fact]
        public void Real_fonts_can_be_edited()
        {
            using (var d = PdfEngine.Open(Corpus.File("unicode_text.pdf")))
            {
                var hit = d.Text.Search("Кириллица", new SearchOptions(), 0, default(System.Threading.CancellationToken)).First();
                var r = hit.Rects[0]; var o = d.Content.HitTestObject(0, new PointF(r.X + 5, r.Y + r.Height / 2), 1); Assert.Contains("Кириллица", o.Text);
                d.Content.SetObjectText(o, "Щука и Žlutý 测试"); Assert.Contains("Щука и Žlutý 测试", d.Text.GetText(0)); Shot(d, 0, "edit2");
            }
        }

        [Fact]
        public void Watermark_header_background()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                d.Content.AddWatermark(null, new WatermarkOptions { Text = "ЧЕРНОВИК", Color = Color.Red, Opacity = .5f }); d.Content.AddWatermark(new[] { 0 }, new WatermarkOptions { Text = "behind", Behind = true, Rotation = 0, VAlign = VAlign.Bottom });
                d.Content.AddHeaderFooter(null, new HeaderFooterOptions { HeaderLeft = "{file}", HeaderRight = "Стр. {page}/{pages}", FooterCenter = "{bates}", BatesPrefix = "AB", BatesStart = 41, StartNumber = 5 });
                d.Content.SetBackground(null, Color.Blue); d.Content.SetBackground(null, Color.FromArgb(255, 255, 200));
                Assert.Equal("Set background", d.UndoLabel);
                foreach (var p in new[] { 0, 1, 3, 9 })
                {
                    var t = d.Text.GetText(p); Assert.Contains("ЧЕРНОВИК", t); Assert.Contains("mixed_geometry.pdf", t); Assert.Contains("Стр. " + (p + 5) + "/15", t); Assert.Contains("AB" + (41 + p).ToString("D6"), t);
                    using (var b = d.Page(p)) { Assert.True(b.GetPixel(b.Width - 8, b.Height / 2).IsNear(Color.FromArgb(255, 255, 200), 5)); Assert.True(Util.Count(b, new Rectangle(b.Width / 3, b.Height / 3, b.Width / 3, b.Height / 3), c => c.R > 240 && c.G > 90 && c.G < 170) > 200); }
                    var h = d.Text.Search("Стр. " + (p + 5) + "/15", new SearchOptions(), p, default(System.Threading.CancellationToken)).First().Rects[0]; Assert.Equal(d.GetPageSize(p).Width - 36, h.Right, 0); Assert.InRange(h.Top, 34, 40);
                }
                Shot(d, 1, "marks"); d.Save(w["w.pdf"]);
                Util.Py("d=pymupdf.open(f)\nd[1].get_pixmap().save(sys.argv[2])", w["w.pdf"], "\"" + w["m.png"] + "\""); using (var m = new Bitmap(w["m.png"])) using (var b = d.Page(1)) Assert.True(Util.Diff(m, b) < .03);
            }
        }

        [Fact]
        public void Pictures()
        {
            using (var d = PdfEngine.Open(Corpus.File("scan_images.pdf")))
            {
                var l = d.Content.ExtractImages(0); Assert.Single(l); Assert.True(l[0].Width > 1000);
                using (var p = d.Page(0)) using (var s = new Bitmap(l[0], p.Size)) Assert.True(Util.Diff(p, s) < .1); l[0].Dispose();
            }
            using (var w = new Work()) using (var b = new Bitmap(4, 4)) using (var d = PdfEngine.CreateBlank(new SizeF(100, 100)))
            {
                b.SetPixel(1, 1, Color.FromArgb(128, 255, 0, 0)); d.Content.AddImage(0, new RectangleF(0, 0, 40, 40), b);
                using (var x = d.Content.ExtractImages(0).Single()) { Assert.Equal(128, (int)x.GetPixel(1, 1).A); Assert.Equal(255, x.GetPixel(1, 1).R); Assert.Equal(0, x.GetPixel(0, 0).A); }
                Assert.Empty(PdfEngine.Open(Corpus.File("simple_text.pdf")).Content.ExtractImages(0));
            }
            using (var d = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf"))) { Assert.Throws<PdfException>(() => d.Content.ExtractImages(0)); Assert.Throws<PdfException>(() => d.Content.SetBackground(null, Color.Red)); }
        }

        /// <summary>An identity rewrite must not change how any page looks: checks the interpreter against PDFium.</summary>
        [Fact]
        public void Content_survives_parsing_and_writing()
        {
            foreach (var n in new[] { "unicode_text.pdf", "mixed_geometry.pdf", "annotations.pdf", "vector_heavy.pdf", "object_streams.pdf" })
                using (var d = (PdfDocument)PdfEngine.Open(Corpus.File(n)))
                    for (int p = 0; p < Math.Min(3, d.PageCount); p++)
                        using (var a = d.Page(p))
                        {
                            d.Edit("x", new DocumentChangedEventArgs(ChangeKind.Page), () => { var pg = d.NeedPage(p); pg["Contents"] = d.Cos.Add(Leafline.Core.Cos.CosStream.Flate(null, ContentParser.Write(ContentParser.Parse(d.ContentBytes(pg))))); d.Cos.Touch(pg); });
                            using (var b = d.Page(p)) Assert.Equal(0, Util.Diff(a, b));
                        }
        }
    }
}
