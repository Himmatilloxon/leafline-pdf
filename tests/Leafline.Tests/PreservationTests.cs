using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    /// <summary>What other programs stored must survive an edit; what is meant to go must really go.</summary>
    public class PreservationTests
    {
        private const string Text = "BT /F1 14 Tf 72 700 Td (Visible words) Tj ET";

        [Fact]
        public void Bookmarks_keep_unknown_actions_and_styles()
        {
            using (var w = new Work())
            {
                HiddenContentTests.Page(w["a.pdf"], Text, "", "/Outlines 6 0 R", "<</First 7 0 R/Last 8 0 R/Count 2>>",
                    "<</Title(Remote)/Parent 6 0 R/Next 8 0 R/C[1 0 0]/F 2/MyKey(keepme)/A<</S/GoToR/F(other.pdf)/D[4/Fit]>>>>", "<</Title(Local)/Parent 6 0 R/Prev 7 0 R/F 1/Dest[3 0 R/FitR 10 20 300 400]>>");
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    var l = d.Outline.Get().ToList(); Assert.All(l, b => Assert.NotNull(b.Source)); var remote = l[0]; var local = l[1];
                    remote.Title = "Переименовано"; local.Title = "Remote"; local.Children.Add(remote);           // renamed, nested, and the old title given to another one
                    d.Outline.Set(new[] { new PdfBookmark { Title = "New", Page = 0 }, local }); d.Save(w["b.pdf"]);
                    var x = Util.Dump(w["b.pdf"]); foreach (var s in new[] { "GoToR", "other.pdf", "keepme", "FitR" }) Assert.Contains(s, x);
                    var again = d.Outline.Get(); Assert.Equal("Переименовано", again[1].Children.Single().Title); again[1].Children.Clear(); again[1].Page = 0; again[1].Point = new PointF(5, 6); d.Outline.Set(again); d.Save(w["c.pdf"]);
                    x = Util.Dump(w["c.pdf"]); Assert.DoesNotContain("GoToR", x); Assert.DoesNotContain("FitR", x);
                    Assert.Throws<ArgumentOutOfRangeException>(() => d.GetPageLabel(9));
                }
                var py = Util.Py("d=pymupdf.open(f)\nfor t in d.get_toc(False): print(t[1], t[3].get('color'), t[3].get('bold'), t[3].get('italic'), t[3].get('file'))", w["b.pdf"]).Split('\n');
                Assert.Equal(3, py.Length); Assert.StartsWith("New", py[0]); Assert.StartsWith("Remote", py[1]); Assert.Contains("Переименовано (1.0, 0.0, 0.0) True", py[2]); Assert.Contains("other.pdf", py[2]);
            }
        }

        private static void Dirty(string path) => HiddenContentTests.Page(path,
            Text + " q 1 0 0 1 72 600 cm /Fm Do Q BT 3 Tr /F1 9 Tf 72 500 Td (MARK_INVISIBLE) Tj ET /Span<</ActualText(MARK_ACTUAL)>>BDC BT 0 Tr /F1 9 Tf 72 450 Td (Shown) Tj ET EMC", "/XObject<</Fm 6 0 R>>",
            "/StructTreeRoot 9 0 R/Outlines 11 0 R/AcroForm<</Fields[13 0 R 14 0 R]/DA(/F1 12 Tf 0 g)/DR<</Font<</F1 5 0 R>>>>>>",
            Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 -5 100 20]/AF[8 0 R]/Resources<</Font<</F1 5 0 R>>>>", "BT /F1 10 Tf (visible form) Tj ET"), Raw.Stream("/Type/EmbeddedFile", "MARK_AFDATA"), "<</Type/Filespec/F(MARK_AFNAME)/EF<</F 7 0 R>>>>",
            "<</Type/StructTreeRoot/K[10 0 R]>>", "<</Type/StructElem/S/Figure/P 9 0 R/Pg 3 0 R/Alt(MARK_ALT)/AF[8 0 R]/K 0>>", "<</First 12 0 R/Last 12 0 R/Count 1>>", "<</Title(MARK_BOOKMARK)/Parent 11 0 R/Dest[3 0 R/Fit]>>",
            "<</Type/Annot/Subtype/Widget/FT/Tx/T(hidden)/TU(MARK_TIP)/V(MARK_FIELD)/DV(MARK_FIELD)/P 3 0 R/F 2/Rect[72 400 200 420]>>", "<</Type/Annot/Subtype/Widget/FT/Tx/T(shown)/V(SHOWNVALUE)/P 3 0 R/F 4/Rect[72 360 200 380]>>",
            "<</Type/Annot/Subtype/Link/Rect[72 600 200 620]/Contents(MARK_LINK)/A<</S/URI/URI(https://example.org/)>>>>");

        [Fact]
        public void Sanitize_removes_all_hidden_information_or_keeps_what_is_asked()
        {
            using (var w = new Work())
            {
                Dirty(w["a.pdf"]); var s = System.IO.File.ReadAllText(w["a.pdf"], System.Text.Encoding.GetEncoding(28591));      // the helper has no annotations: put them in without moving anything
                Assert.Contains("/StructParents 0", s); s = s.Replace("/StructParents 0", "/Annots[13 0 R 14 0 R 15 0 R]"); System.IO.File.WriteAllText(w["a.pdf"], s, System.Text.Encoding.GetEncoding(28591));
                using (var d = PdfEngine.Open(w["a.pdf"]))
                using (var before = d.Page(0, 1, RenderFlags.None))
                {
                    d.SaveCopy(w["all.pdf"], new PdfSaveOptions { Sanitize = true }); var x = Util.Dump(w["all.pdf"]); foreach (Match m in Regex.Matches(x, "MARK_\\w+")) Assert.Fail(m.Value);
                    using (var e = PdfEngine.Open(w["all.pdf"]))
                    {
                        Assert.Empty(e.Annotations.FindRemaining(new[] { "MARK_" })); Assert.Empty(e.Outline.Get()); Assert.Single(e.Text.GetLinks(0)); Assert.Contains("Visible words", e.Text.GetText(0)); Assert.Contains("Shown", e.Text.GetText(0));
                        Assert.Contains(e.Forms.GetPage(0), f => f.Name == "shown" && f.Value == "SHOWNVALUE"); using (var a = e.Page(0, 1, RenderFlags.None)) Assert.Equal(0, Util.Diff(before, a));
                    }
                    d.SaveCopy(w["keep.pdf"], new PdfSaveOptions { Sanitize = true, KeepAltText = true, KeepBookmarks = true, KeepHiddenText = true }); x = Util.Dump(w["keep.pdf"]);
                    foreach (var k in new[] { "MARK_INVISIBLE", "MARK_ACTUAL", "MARK_ALT", "MARK_BOOKMARK", "MARK_TIP" }) Assert.Contains(k, x); foreach (var k in new[] { "MARK_AF", "MARK_FIELD", "MARK_LINK" }) Assert.DoesNotContain(k, x);
                }
            }
        }

        [Fact]
        public void Comments_elsewhere_are_redrawn_without_the_redacted_word()
        {
            using (var w = new Work())
            {
                Raw.Write(w["a.pdf"], "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Count 2/Kids[3 0 R 4 0 R]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Contents 6 0 R/Resources<</Font<</F1 5 0 R>>>>>>",
                    "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Annots[7 0 R 9 0 R]>>", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>", Raw.Stream("", "BT /F1 12 Tf 72 700 Td (SECRETTHETA) Tj ET"),
                    "<</Type/Annot/Subtype/FreeText/Rect[72 600 272 620]/Contents(See SECRETTHETA here)/DA(/F1 12 Tf 0 g)/F 4/AP<</N 8 0 R>>>>", Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 200 20]/Resources<</Font<</F1 5 0 R>>>>", "BT /F1 12 Tf 2 5 Td (See SECRETTHETA here) Tj ET"),
                    "<</Type/Annot/Subtype/Stamp/Rect[72 500 272 520]/Contents(fine)/F 4/AP<</N 10 0 R>>>>", Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 200 20]/Resources<</Font<</F1 5 0 R>>>>", "1 0 0 rg 150 0 20 20 re f BT /F1 12 Tf 2 5 Td (SECRETTHETA) Tj ET"));
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    HiddenContentTests.Redact(d, "SECRETTHETA"); Assert.Empty(d.Annotations.FindRemaining(new[] { "SECRETTHETA" })); d.Save(w["b.pdf"]);
                    using (var p = d.Page(1)) { Shots.Save(p, "scrubbed"); Assert.True(Util.Count(p, new Rectangle(72, 170, 200, 24), c => c.GetBrightness() < .6) > 20); Assert.True(p.GetPixel(232, 282).IsNear(Color.Red)); }
                }
                var x = Util.Dump(w["b.pdf"]); Assert.DoesNotContain("SECRETTHETA", x);
            }
        }

        [Fact]
        public void Mixed_script_text_stays_one_object()
        {
            using (var w = new Work())
            {
                HiddenContentTests.Page(w["a.pdf"], Text);
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    var at = new PointF(100, 88); d.Content.SetObjectText(d.Content.HitTestObject(0, at, 2), "Hello мир and Welt"); var o = d.Content.HitTestObject(0, at, 2); Assert.Equal("Hello мир and Welt", o.Text);
                    d.Content.MoveObject(o, new RectangleF(o.Bounds.X + 50, o.Bounds.Y + 200, o.Bounds.Width, o.Bounds.Height)); Assert.Null(d.Content.HitTestObject(0, at, 2)); Assert.Equal("Hello мир and Welt", d.Content.HitTestObject(0, new PointF(150, 288), 2).Text);
                    using (var p = d.Page(0)) Assert.Equal(0, Util.Count(p, new Rectangle(60, 70, 300, 40), c => c.GetBrightness() < .8)); Assert.Contains("Hello мир and Welt", d.Text.GetText(0));
                }
            }
        }

        [Fact]
        public void Moving_a_foreign_comment_only_shifts_it()
        {
            using (var w = new Work())
            {
                HiddenContentTests.Page(w["a.pdf"], Text, "", "", "<</Subtype/Polygon/IT/PolygonCloud/BE<</S/C/I 2>>/Vertices[300 300 350 350 400 300]/Rect[290 290 410 360]/RD[9 9 9 9]/C[0 1 0]/AP<</N 7 0 R>>/NM(poly)/MyKey(keepA)/P 3 0 R>>",
                    Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 50 50]", "1 0 0 rg 0 0 50 50 re f % CLOUDSHAPE"));
                var s = System.IO.File.ReadAllText(w["a.pdf"], System.Text.Encoding.GetEncoding(28591)); System.IO.File.WriteAllText(w["a.pdf"], s.Replace("/StructParents 0", "/Annots[6 0 R]  "), System.Text.Encoding.GetEncoding(28591));
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    var a = d.Annotations.GetPage(0).Single(); var was = a.Bounds; a.Bounds = new RectangleF(was.X + 30, was.Y - 40, was.Width, was.Height); d.Annotations.Update(a);
                    var b = d.Annotations.GetPage(0).Single(); Assert.Equal(was.X + 30, b.Bounds.X, 1); Assert.Equal(was.Width, b.Bounds.Width, 1); Assert.Equal(330, b.Strokes[0][0].X, 1); Assert.Equal(792 - 340, b.Strokes[0][0].Y, 1);
                    // The same when the points were moved along.
                    b.Bounds.Offset(5, 5); b.Strokes = b.Strokes.Select(l => l.Select(p => new PointF(p.X + 5, p.Y + 5)).ToArray()).ToList(); d.Annotations.Update(b); Assert.Equal(335, d.Annotations.GetPage(0).Single().Strokes[0][0].X, 1);
                    using (var p = d.Page(0)) Assert.True(p.GetPixel(380, 430).IsNear(Color.Red)); d.Save(w["b.pdf"]);
                }
                var x = Util.Dump(w["b.pdf"]); foreach (var k in new[] { "CLOUDSHAPE", "keepA", "PolygonCloud", "BE" }) Assert.Contains(k, x);
            }
        }

        [Theory, InlineData(true), InlineData(false)]
        public void Long_passwords_work(bool aes256)
        {
            using (var w = new Work())
            {
                var pw = aes256 ? string.Concat(Enumerable.Repeat("пароль", 20)) : new string('a', 90) + new string('é', 60);
                using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf"))) { d.SaveCopy(w["a.pdf"], new PdfSaveOptions { Security = new PdfSecurity { UserPassword = pw, Aes256 = aes256 } }); d.Save(w["b.pdf"], new PdfSaveOptions { Security = new PdfSecurity { UserPassword = pw, Aes256 = aes256 } }); d.Pages.Rotate(new[] { 0 }, 90); d.Save(w["b.pdf"]); }
                foreach (var f in new[] { "a", "b" }) using (var e = PdfEngine.Open(w[f + ".pdf"], pw)) Assert.NotEmpty(e.Text.GetText(0));
                Assert.Equal(PdfOpenError.WrongPassword, Assert.Throws<PdfOpenException>(() => PdfEngine.Open(w["a.pdf"], "x" + pw)).Error);
            }
        }

        [Fact]
        public void Recognising_again_replaces_our_text_layer()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                HiddenWord[] W(string t) => new[] { new HiddenWord { Text = t, Box = new RectangleF(100, 500, 80, 12) } }; var opt = new SearchOptions(); int N(string s) => d.Text.Search(s, opt, 0, CancellationToken.None).Count();
                d.Content.AddText(0, new RectangleF(100, 600, 200, 20), "keepvisible", "Arial", 12, Color.Black); d.Content.AddHiddenText(0, W("firstlayer")); d.Content.AddHiddenText(1, W("firstlayer")); d.Content.AddHiddenText(0, W("secondlayer"));
                Assert.Equal(1, N("firstlayer")); Assert.Equal(1, N("secondlayer")); Assert.Equal(1, N("keepvisible")); d.Undo(); Assert.Equal(2, N("firstlayer")); Assert.Equal(0, N("secondlayer")); d.Redo();
                d.Save(w["a.pdf"]); using (var e = PdfEngine.Open(w["a.pdf"])) { e.Content.AddHiddenText(0, W("thirdlayer")); var t = e.Text.GetText(0); Assert.Contains("thirdlayer", t); Assert.DoesNotContain("secondlayer", t); Assert.Contains("keepvisible", t); }
            }
        }
    }
}
