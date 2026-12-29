using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class RedactionTests
    {
        private static void Shot(IPdfDocument d, int page, string name) { var s = Environment.GetEnvironmentVariable("LEAFLINE_SHOTS"); if (s != null) using (var p = d.Page(page, 1.5f)) p.Save(Path.Combine(s, name + ".png")); }
        private static void Mark(IPdfDocument d, int page, params RectangleF[] r) => d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Redaction, Page = page, Quads = r });
        private static RectangleF Find(IPdfDocument d, string t, int page = 0) { var h = d.Text.Search(t, new SearchOptions { MatchCase = true }, page, CancellationToken.None).First(); Assert.Equal(page, h.Page); return h.Rects.Aggregate(RectangleF.Union); }
        /// <summary>Nothing of the words is in any object, stream or the raw bytes of a file.</summary>
        private static void Gone(string file, params string[] words)
        {
            var dump = Util.Dump(file); var raw = System.Text.Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(file));
            foreach (var w in words)
            {
                var hex = string.Concat(w.Select(c => ((int)c).ToString("X2"))); var utf = string.Concat(w.Select(c => "\0" + c)); var esc = string.Concat(w.Select(c => ((int)c).ToString("X4")));
                foreach (var x in new[] { w, hex, hex.ToLowerInvariant(), utf, esc, esc.ToLowerInvariant() }) { Assert.True(dump.IndexOf(x, StringComparison.Ordinal) < 0, w + " is still in a stream"); Assert.True(raw.IndexOf(x, StringComparison.Ordinal) < 0, w + " is still in the file"); }
            }
        }
        private static Bitmap Noise(int w, int h, PixelFormat f = PixelFormat.Format24bppRgb) { var b = new Bitmap(w, h, f); using (var g = Graphics.FromImage(b)) { g.Clear(Color.White); for (int i = 0; i < w; i += 10) g.FillRectangle(i / 10 % 2 == 0 ? Brushes.Red : Brushes.Green, i, 0, 5, h); } return b; }

        /// <summary>Everything a secret can hide in: text operators, forms, marked content, structure, thumbnails, fields, comments, bookmarks, properties.</summary>
        private static string Trap(Work w)
        {
            var c = "/Span <</ActualText(SECRETONE and more)>> BDC BT /F1 14 Tf 50 340 Td (Public SECRETONE tail) Tj ET EMC\nBT /F1 14 Tf 50 300 Td [(Kerned SEC)-15(RET)20(TWO end)] TJ 16 TL (Next line stays) ' ET\n" +
                "q 1 0 0 1 0 -60 cm /X0 Do Q\nq 1 0 0 1 0 -150 cm /X0 Do Q\nBT /F1 14 Tf 3 Tr 50 200 Td (HIDDENOCR text) Tj 0 Tr ET /P1 /MC0 BDC EMC\nBT /F1 14 Tf 200 100 Td (Mark me SECRETFOUR) Tj ET";
            Raw.Write(w["trap.pdf"],
                "<</Type/Catalog/Pages 2 0 R/Outlines 12 0 R/StructTreeRoot 14 0 R/Metadata 16 0 R/AcroForm<</Fields[9 0 R]/DA(/Helv 12 Tf 0 g)>>>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>",
                "<</Type/Page/Parent 2 0 R/MediaBox[0 0 400 400]/Contents 4 0 R/Thumb 17 0 R/PieceInfo<</X<</Private(SECRETONE piece)>>>>/Annots[8 0 R 9 0 R 10 0 R 11 0 R]/Resources<</Font<</F1 5 0 R>>/XObject<</X0 6 0 R>>/Properties<</MC0<</ActualText(plain)>>>>>>>>",
                Raw.Stream("", c), "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>",
                Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 400 400]/Resources<</Font<</F1 5 0 R>>>>", "BT /F1 14 Tf 50 300 Td (Form SECRETTHREE inside) Tj ET"),
                "<</Title(SECRETONE report)/Author(Nobody)>>",
                "<</Type/Annot/Subtype/Highlight/Rect[90 335 200 355]/QuadPoints[90 355 200 355 90 335 200 335]/Contents(quoted note SECRETNOTE)/C[1 1 0]>>",
                "<</Type/Annot/Subtype/Widget/FT/Tx/T(f)/V(FIELDSECRET)/Rect[300 330 390 350]/F 4>>",
                "<</Type/Annot/Subtype/Text/Rect[10 10 30 30]/Contents(He said SECRETONE and left)>>",
                "<</Type/Annot/Subtype/Link/Rect[320 280 390 300]/A<</S/URI/URI(https://example.com/keep)>>>>",
                "<</Type/Outlines/First 13 0 R/Last 13 0 R/Count 1>>", "<</Title(About SECRETONE)/Parent 12 0 R/Dest[3 0 R/Fit]>>",
                "<</Type/StructTreeRoot/K 15 0 R>>", "<</Type/StructElem/S/P/P 14 0 R/Pg 3 0 R/ActualText(SECRETONE actual)/K[0<</Type/OBJR/Obj 8 0 R>>]>>",
                Raw.Stream("/Type/Metadata/Subtype/XML", "<x>SECRETONE report</x>"), Raw.Stream("/Width 1/Height 9/ColorSpace/DeviceGray/BitsPerComponent 8", "SECRETONE"));
            var t = File.ReadAllText(w["trap.pdf"], System.Text.Encoding.GetEncoding(28591)); File.WriteAllText(w["trap.pdf"], t.Replace("/Root 1 0 R", "/Root 1 0 R/Info 7 0 R"), System.Text.Encoding.GetEncoding(28591));
            return w["trap.pdf"];
        }

        [Fact]
        public void Overlay_text_is_kept_and_printed_on_every_page_geometry()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                for (int p = 0; p < d.PageCount; p++)
                    d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Redaction, Page = p, Quads = new[] { new RectangleF(60, 60, 130, 40) }, FillColor = Color.Black, OverlayText = p % 2 == 0 ? "Удалено" : "Exempt b6", OverlayRepeat = p % 2 == 1, TextColor = Color.Yellow, FontSize = 9 });
                d.SaveCopy(w["m.pdf"]); Shot(d, 0, "overlay-marked");
                using (var e = PdfEngine.Open(w["m.pdf"])) { var a = e.Annotations.GetPage(1).Single(x => x.Kind == AnnotationKind.Redaction); Assert.Equal("Exempt b6", a.OverlayText); Assert.True(a.OverlayRepeat); Assert.Equal(9, a.FontSize); Assert.Equal(Color.Yellow.ToArgb(), a.TextColor.ToArgb()); }
                Assert.Contains("/Repeat true", Util.Dump(w["m.pdf"]));
                d.Annotations.ApplyRedactions();
                for (int p = 0; p < d.PageCount; p++)
                {
                    var hits = d.Text.Search(p % 2 == 0 ? "Удалено" : "Exempt b6", null, p, CancellationToken.None).Where(h => h.Page == p).ToList(); Assert.True(p % 2 == 0 ? hits.Count == 1 : hits.Count > 3, p + ": " + hits.Count);
                    foreach (var h in hits) Assert.True(RectangleF.Inflate(new RectangleF(60, 60, 130, 40), 1, 1).Contains(h.Rects.Aggregate(RectangleF.Union)), p + " " + h.Rects[0]);
                    using (var b = d.Page(p, 2)) { Assert.True(Util.Count(b, new Rectangle(120, 120, 260, 80), c => c.R > 180 && c.G > 180 && c.B < 90) > 60); Assert.Equal(0, Util.Count(b, new Rectangle(100, 100, 300, 18), c => c.R > 200 && c.G > 200 && c.B < 90)); } Shot(d, p, "overlay" + p);
                }
                d.Save(w["o.pdf"]); Assert.Equal("ok", Util.Py("d=pymupdf.open(f)\nassert 'Удалено' in d[0].get_text() and d[1].get_text().count('Exempt b6')>3\nprint('ok')", w["o.pdf"]));
            }
        }

        [Fact]
        public void Text_is_gone_from_every_place()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Trap(w)))
            {
                Mark(d, 0, new RectangleF(92.3f, 48, 86.5f, 14), Find(d, "SECRETTWO"), new RectangleF(295, 45, 100, 30)); Mark(d, 0, new RectangleF(48, 188, 160, 16)); var form = Find(d, "SECRETTHREE"); Mark(d, 0, form); Mark(d, 0, Find(d, "SECRETFOUR"));
                using (var before = d.Page(0, 1, RenderFlags.None))
                {
                    d.Annotations.ApplyRedactions(); Shot(d, 0, "redact");
                    var t = d.Text.GetText(0);
                    foreach (var keep in new[] { "Public", "tail", "Kerned", "end", "Next line stays", "Mark me" }) Assert.Contains(keep, t);
                    foreach (var gone in new[] { "SECRETONE", "SECRETTWO", "SECRETFOUR", "HIDDENOCR" }) Assert.DoesNotContain(gone, t);
                    Assert.Single(System.Text.RegularExpressions.Regex.Matches(t, "SECRETTHREE").Cast<object>());      // the second use of the form is not marked
                    // Text that stays has not moved.
                    using (var after = d.Page(0, 1, RenderFlags.None)) for (int y = 0; y < 400; y++) for (int x = 0; x < 400; x++) if (after.GetPixel(x, y).GetBrightness() > .05f) Assert.True(after.GetPixel(x, y).IsNear(before.GetPixel(x, y), 40), x + "," + y);
                }
                d.Save(w["o.pdf"]); Assert.False(d.CanUndo);
                Gone(w["o.pdf"], "SECRETONE", "SECRETTWO", "SECRETFOUR", "HIDDENOCR", "SECRETNOTE", "FIELDSECRET");
                using (var e = PdfEngine.Open(w["o.pdf"]))
                {
                    Assert.Equal("[redacted] report".Replace("report", ""), e.GetMetadata().Title.Replace("report", "")); Assert.Equal("Nobody", e.GetMetadata().Author); Assert.Contains("[redacted]", e.Outline.Get().Single().Title);
                    var a = e.Annotations.GetPage(0); Assert.Equal(2, a.Count); Assert.Equal("https://example.com/keep", a.Single(x => x.Kind == AnnotationKind.Link).LinkUri); Assert.DoesNotContain(a, x => x.Kind == AnnotationKind.Redaction); Assert.Empty(e.Forms.GetPage(0));
                }
                // The working copy continues on the clean file.
                d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Bounds = new RectangleF(5, 5, 20, 20) }); d.Save(w["o2.pdf"]); Gone(w["o2.pdf"], "SECRETONE", "FIELDSECRET");
            }
        }

        [Fact]
        public void Copies_are_clean_and_undo_works_before_saving()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("encrypted_user_aes256.pdf"), "owner-secret"))
            {
                Mark(d, 0, Find(d, "locked")); d.Annotations.ApplyRedactions(); Assert.Equal("Apply redactions", d.UndoLabel);
                d.SaveCopy(w["c.pdf"]); using (var e = PdfEngine.Open(w["c.pdf"], "owner-secret")) { Assert.True(e.IsEncrypted); Assert.DoesNotContain("locked", e.Text.GetText(0)); Assert.Contains("User", e.Text.GetText(0)); }
                Assert.DoesNotContain("User locked page 1", Util.Dump(w["c.pdf"], "owner-secret"));
                d.Undo(); Assert.Contains("locked", d.Text.GetText(0)); Assert.Single(d.Annotations.GetPage(0)); d.Redo(); Assert.DoesNotContain("locked", d.Text.GetText(0));
                Assert.Throws<PdfException>(() => d.Annotations.ApplyRedactions());
            }
            using (var d = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf"))) Assert.Throws<PdfException>(() => d.Annotations.ApplyRedactions());
        }

        [Theory, InlineData(0), InlineData(1), InlineData(2), InlineData(3), InlineData(8), InlineData(9), InlineData(10)]
        public void Text_vector_and_picture_on_rotated_and_cropped_pages(int page)
        {
            using (var w = new Work())
            using (var img = Noise(200, 100))
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                d.Content.AddImage(page, new RectangleF(60, 150, 200, 100), img); d.Content.AddText(page, new RectangleF(60, 270, 230, 20), "Открыто СЕКРЕТНО дальше", "Arial", 14, Color.Black);
                var word = Find(d, "СЕКРЕТНО", page); var hole = new RectangleF(100, 170, 60, 50); var corner = new RectangleF(5, 60, 40, 30);
                using (var before = d.Page(page))
                {
                    Mark(d, page, word, hole, corner); d.Annotations.ApplyRedactions(); Shot(d, page, "redact" + page);
                    using (var after = d.Page(page))
                        for (int y = 0; y < after.Height; y++) for (int x = 0; x < after.Width; x++)
                            {
                                var p = new RectangleF(x, y, 1, 1);
                                if (new[] { word, hole, corner }.Any(r => RectangleF.Inflate(r, -1, -1).Contains(p))) Assert.True(after.GetPixel(x, y).IsNear(Color.Black), "not covered " + x + "," + y);
                                else if (!new[] { word, hole, corner }.Any(r => RectangleF.Inflate(r, 2, 2).IntersectsWith(p))) Assert.True(after.GetPixel(x, y).IsNear(before.GetPixel(x, y), 60), "changed " + x + "," + y);
                            }
                }
                var t = d.Text.GetText(page); Assert.Contains("Открыто", t); Assert.Contains("дальше", t); Assert.DoesNotContain("СЕКРЕТ", t);
                d.Save(w["o.pdf"]);
                using (var b = PdfEngine.Open(w["o.pdf"]))
                using (var x = b.Content.ExtractImages(page).Single()) { Assert.True(x.GetPixel(70, 45).IsNear(Color.Black)); Assert.True(x.GetPixel(2, 10).IsNear(Color.Red)); Assert.Equal(0, Util.Count(x, new Rectangle(41, 21, 58, 48), c => c.R > 20 || c.G > 20)); }
                Assert.Equal("clean", Util.Py("d=pymupdf.open(f)\nt=''.join(p.get_text() for p in d)\nprint('clean' if 'СЕКРЕТ' not in t and 'Открыто' in t else t)", w["o.pdf"]));
            }
        }

        [Fact]
        public void Scans_with_several_encodings()
        {
            using (var w = new Work())
            {
                // JPEG page scan from the corpus; stencil mask and soft mask built by hand; inline image.
                using (var d = PdfEngine.Open(Corpus.File("scan_images.pdf")))
                {
                    Mark(d, 0, new RectangleF(100, 100, 200, 80)); d.Annotations.ApplyRedactions(); d.Save(w["s.pdf"]);
                    using (var x = d.Content.ExtractImages(0).Single()) { float k = x.Width / 595f; Assert.Equal(0, Util.Count(x, new Rectangle((int)(104 * k), (int)(104 * k), (int)(190 * k), (int)(70 * k)), c => c.R > 25)); }
                    Assert.True(new FileInfo(w["s.pdf"]).Length < 1.3 * new FileInfo(Corpus.File("scan_images.pdf")).Length);
                }
                var c1 = "q 100 0 0 100 0 100 cm /M Do Q q 100 0 0 100 100 100 cm /A Do Q q 0 100 -100 0 100 0 cm BI /W 8 /H 2 /CS /G /BPC 8 ID ABCDEFGHIJKLMNOP EI Q";
                Raw.Write(w["m.pdf"], "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Contents 4 0 R/Resources<</XObject<</M 5 0 R/A 6 0 R>>>>>>", Raw.Stream("", c1),
                    Raw.Stream("/Type/XObject/Subtype/Image/ImageMask true/Width 8/Height 8/BitsPerComponent 1", "\x55\x55\x55\x55\x55\x55\x55\x55"),
                    Raw.Stream("/Type/XObject/Subtype/Image/Width 4/Height 2/ColorSpace[/Indexed/DeviceRGB 1<FF000000FF00>]/BitsPerComponent 8/SMask 7 0 R", "\0\u0001\0\u0001\0\u0001\0\u0001"),
                    Raw.Stream("/Type/XObject/Subtype/Image/Width 2/Height 2/ColorSpace/DeviceGray/BitsPerComponent 8", "\u00FF\u0080\u00FF\u0080"));
                using (var d = PdfEngine.Open(w["m.pdf"]))
                using (var before = d.Page(0))
                {
                    var marks = new[] { new RectangleF(0, 0, 50, 50), new RectangleF(100, 0, 50, 50), new RectangleF(0, 150, 100, 50) }; Mark(d, 0, marks); d.Annotations.ApplyRedactions(); Shot(d, 0, "redactimg");
                    using (var a = d.Page(0)) for (int y = 0; y < 200; y++) for (int x = 0; x < 200; x++) if (!marks.Any(m => RectangleF.Inflate(m, 14, 14).Contains(x, y))) Assert.True(before.GetPixel(x, y).IsNear(a.GetPixel(x, y), 40), x + "," + y);
                    d.Save(w["n.pdf"]); Gone(w["n.pdf"], "ABCDEFGH", "ABCD"); var dump = Util.Dump(w["n.pdf"]); Assert.DoesNotContain("\x55\x55\x55\x55\x55\x55\x55\x55", dump);
                }
            }
        }

        [Fact]
        public void Paths_are_cut_not_covered()
        {
            using (var w = new Work())
            {
                // A curve, a dashed frame, an even-odd ring, a polyline that spells a shape under the box, and an outline used as clip.
                var c = "0 0 1 rg 20 20 m 60 180 140 180 180 20 c h f\n4 w 1 0 0 RG 10 100 m 190 100 l S\n0 .5 0 rg 60 60 80 80 re 80 80 40 40 re f*\n1 w 95.5 95.25 m 97.125 104.75 l 103.375 96.625 l S\nq 90 90 m 110 90 l 100.0625 111.5 l h W n 0 0 200 200 re f Q";
                Raw.Write(w["p.pdf"], "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Contents 4 0 R/Resources<<>>>>", Raw.Stream("", c));
                using (var d = PdfEngine.Open(w["p.pdf"]))
                using (var before = d.Page(0, 2))
                {
                    Mark(d, 0, new RectangleF(85, 85, 30, 30)); d.Annotations.ApplyRedactions(); Shot(d, 0, "redactpath");
                    using (var a = d.Page(0, 2)) for (int y = 0; y < 400; y++) for (int x = 0; x < 400; x++) if (x < 166 || x > 234 || y < 166 || y > 234) Assert.True(before.GetPixel(x, y).IsNear(a.GetPixel(x, y), 70), x + "," + y);
                    d.Save(w["q.pdf"]); Gone(w["q.pdf"], "97.125", "103.375", "100.0625", "111.5");
                    // Without the box on top there is nothing underneath.
                    using (var e = (PdfDocument)PdfEngine.Open(w["q.pdf"]))
                    {
                        e.Edit("", new DocumentChangedEventArgs(ChangeKind.Page), () => { var p = e.NeedPage(0); var a = (Leafline.Core.Cos.CosArray)p["Contents"]; a.Items.RemoveAt(a.Count - 1); e.Cos.Touch(p); });
                        using (var b = e.Page(0, 2)) Assert.Equal(0, Util.Count(b, new Rectangle(172, 172, 56, 56), x => !x.IsNear(Color.White, 8)));
                    }
                }
            }
        }

        [Fact]
        public void Uncertain_pages_become_pictures()
        {
            using (var w = new Work())
            {
                // Forms nested deeper than anyone draws them are not followed.
                var o = new List<string> { "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Contents 4 0 R/Resources<</XObject<</X 6 0 R>>/Font<</F1 5 0 R>>>>>>",
                    Raw.Stream("", "/X Do BT 0 g /F1 12 Tf 20 20 Td (Visible) Tj ET"), "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>" };
                for (int i = 0; i < 18; i++) o.Add(Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 200 200]/Resources<</Font<</F1 5 0 R>>/XObject<</X " + (7 + i) + " 0 R>>>>", i < 17 ? "/X Do" : "BT /F1 12 Tf 10 150 Td (DEEPSECRET) Tj ET"));
                Raw.Write(w["t.pdf"], o.ToArray());
                using (var d = PdfEngine.Open(w["t.pdf"]))
                {
                    Assert.Empty(d.Annotations.LastRasterizedPages); Mark(d, 0, new RectangleF(0, 30, 100, 30)); d.Annotations.ApplyRedactions(); Assert.Equal(new[] { 0 }, d.Annotations.LastRasterizedPages); d.Save(w["o.pdf"]); Gone(w["o.pdf"], "DEEPSECRET");
                    using (var p = d.Page(0)) { Assert.True(p.GetPixel(50, 45).IsNear(Color.Black)); Assert.True(Util.Count(p, new Rectangle(15, 165, 60, 25), c => c.GetBrightness() < .6) > 20); }
                }
            }
        }

        [Fact]
        public void Signed_documents_do_not_keep_the_old_revision()
        {
            using (var w = new Work())
            {
                InfoTests.Sign(w["s.pdf"]);
                using (var d = PdfEngine.Open(w["s.pdf"]))
                {
                    d.Content.AddText(0, new RectangleF(20, 20, 200, 20), "SIGNEDSECRET", "Helvetica", 12, Color.Black); d.Save(w["a.pdf"]);
                    using (var e = PdfEngine.Open(w["a.pdf"])) { Mark(e, 0, Find(e, "SIGNEDSECRET")); e.Annotations.ApplyRedactions(); e.Save(w["b.pdf"]); }
                    Gone(w["b.pdf"], "SIGNEDSECRET");
                }
            }
        }

        /// <summary>Random areas on real pages: no character may remain whose centre was marked, and the rest must stay readable.</summary>
        [Fact]
        public void Random_areas()
        {
            var rnd = new Random(11);
            foreach (var n in new[] { "unicode_text.pdf", "annotations.pdf", "bookmarks_nested.pdf", "object_streams.pdf", "links.pdf" })
                for (int k = 0; k < 4; k++)
                    using (var d = PdfEngine.Open(Corpus.File(n)))
                    {
                        int p = rnd.Next(Math.Min(3, d.PageCount)); var len = d.Text.GetCharCount(p); if (len == 0) continue; var c = d.Text.GetRects(p, rnd.Next(len), 1).FirstOrDefault(); if (c.IsEmpty) continue;
                        var r = new RectangleF(c.X - rnd.Next(20), c.Y - rnd.Next(5), rnd.Next(10, 200), rnd.Next(5, 60)); Mark(d, p, r); int images = d.Content.ExtractImages(p).Count; d.Annotations.ApplyRedactions();
                        Assert.Equal(images, d.Content.ExtractImages(p).Count);        // did not fall back to a picture
                        for (int i = 0, m = d.Text.GetCharCount(p); i < m; i++) foreach (var q in d.Text.GetRects(p, i, 1)) Assert.False(!char.IsWhiteSpace(d.Text.GetText(p, i, 1)[0]) && r.Contains(q.X + q.Width / 2, q.Y + q.Height / 2), n + " " + d.Text.GetText(p, i, 1));
                    }
        }
    }
}
