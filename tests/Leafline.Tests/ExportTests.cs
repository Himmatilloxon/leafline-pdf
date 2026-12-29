using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class ExportTests
    {
        [Fact]
        public void Reduce_size_keeps_the_look()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("scan_images.pdf")))
            {
                long was = new FileInfo(Corpus.File("scan_images.pdf")).Length;
                d.SaveCopy(w["small.pdf"], new PdfSaveOptions { ReduceSize = true, ImageDpi = 100, JpegQuality = 60 });
                Assert.True(new FileInfo(w["small.pdf"]).Length < was / 2, new FileInfo(w["small.pdf"]).Length + " of " + was); Assert.False(d.IsModified); Assert.False(d.CanUndo);
                using (var e = PdfEngine.Open(w["small.pdf"])) foreach (var p in new[] { 0, 4 }) using (var a = d.Page(p, .5f)) using (var b = e.Page(p, .5f)) Assert.True(Util.Diff(a, b) < .05, "page " + p + " " + Util.Diff(a, b));
            }
        }

        private static void Hidden(string path) => Raw.Write(path,
            "<</Type/Catalog/Pages 2 0 R/OpenAction<</S/JavaScript/JS(app.alert\\('EVILJS'\\))>>/Names<</JavaScript<</Names[(a)8 0 R]>>>>/OCProperties<</OCGs[6 0 R 7 0 R]/D<</OFF[6 0 R]>>>>/Metadata 9 0 R/PieceInfo<</X(PRIVATEDATA)>>>>",
            "<</Type/Pages/Count 1/Kids[3 0 R]>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Contents 4 0 R/AA<</O<</S/JavaScript/JS(EVILJS)>>>>/Annots[10 0 R 11 0 R 12 0 R]/Resources<</Font<</F1 5 0 R>>/Properties<</L0 6 0 R/L1 7 0 R>>>>>>",
            Raw.Stream("", "/OC /L0 BDC BT /F1 14 Tf 20 200 Td (LAYERSECRET) Tj ET EMC /OC /L1 BDC BT /F1 14 Tf 20 100 Td (Layer shown) Tj ET EMC"),
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>", "<</Type/OCG/Name(Off)>>", "<</Type/OCG/Name(On)>>", "<</S/JavaScript/JS(EVILJS)>>", Raw.Stream("/Type/Metadata/Subtype/XML", "<x>METASECRET</x>"),
            "<</Type/Annot/Subtype/Text/Rect[10 10 30 30]/Contents(COMMENTSECRET)>>", "<</Type/Annot/Subtype/Link/Rect[50 10 90 30]/A<</S/URI/URI(https://example.com/keep)>>>>", "<</Type/Annot/Subtype/Link/Rect[100 10 140 30]/A<</S/Launch/F(EVILLAUNCH.exe)>>>>");

        [Fact]
        public void Sanitize_strips_hidden_information()
        {
            using (var w = new Work())
            {
                Hidden(w["h.pdf"]);
                using (var d = PdfEngine.Open(w["h.pdf"]))
                using (var before = d.Page(0, 1, RenderFlags.None))
                {
                    d.SaveCopy(w["c.pdf"], new PdfSaveOptions { Sanitize = true }); Assert.Single(d.Annotations.GetPage(0), a => a.Contents == "COMMENTSECRET");      // the open document is untouched
                    d.Save(w["s.pdf"], new PdfSaveOptions { Sanitize = true }); var x = Util.Dump(w["s.pdf"]) + Util.Dump(w["c.pdf"]);
                    foreach (var s in new[] { "LAYERSECRET", "EVILJS", "METASECRET", "PRIVATEDATA", "COMMENTSECRET", "EVILLAUNCH" }) Assert.DoesNotContain(s, x);
                    using (var e = PdfEngine.Open(w["s.pdf"])) { Assert.Contains("Layer shown", e.Text.GetText(0)); Assert.Equal("https://example.com/keep", e.Text.GetLinks(0).Single().Uri); using (var a = e.Page(0)) Assert.Equal(0, Util.Diff(before, a)); }
                }
                using (var d = PdfEngine.Open(Corpus.File("attachments.pdf"))) { d.SaveCopy(w["a.pdf"], new PdfSaveOptions { Sanitize = true }); using (var e = PdfEngine.Open(w["a.pdf"])) { Assert.Empty(e.Attachments.Get()); Assert.Empty(e.Annotations.GetPage(0)); } }
            }
        }

        [Fact]
        public void Flatten_and_security_options()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            {
                d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Rectangle, Bounds = new RectangleF(300, 500, 60, 60), Color = Color.Red });
                using (var a = d.Page(0))
                {
                    d.SaveCopy(w["f.pdf"], new PdfSaveOptions { FlattenAnnotations = true, FlattenForms = true, Security = new PdfSecurity { UserPassword = "öffnen", OwnerPassword = "own", Permissions = PdfPermissions.Print } });
                    Assert.True(d.Forms.HasForm); Assert.Equal(PdfOpenError.PasswordRequired, Assert.Throws<PdfOpenException>(() => PdfEngine.Open(w["f.pdf"])).Error);
                    using (var e = PdfEngine.Open(w["f.pdf"], "öffnen")) { Assert.False(e.Forms.HasForm); Assert.Empty(e.Annotations.GetPage(0)); Assert.Equal(PdfPermissions.Print, e.Permissions & (PdfPermissions.Print | PdfPermissions.Modify | PdfPermissions.Copy | PdfPermissions.Annotate)); using (var b = e.Page(0)) Assert.True(Util.Diff(a, b) < .003); }
                    using (var e = PdfEngine.Open(w["f.pdf"], "own")) { Assert.True(e.IsOwnerUnlocked); e.Save(w["g.pdf"], new PdfSaveOptions { RemoveSecurity = true }); Assert.False(e.IsEncrypted); }
                    using (var e = PdfEngine.Open(w["g.pdf"])) Assert.False(e.IsEncrypted);
                }
            }
        }

        [Fact]
        public void Compare_finds_words_pages_and_pictures()
        {
            using (var a = PdfEngine.Open(Corpus.File("simple_text.pdf"))) using (var b = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                Assert.Empty(PdfEngine.Compare(a, b, null, CancellationToken.None));
                b.Content.AddText(1, new RectangleF(100, 400, 200, 20), "дополнение", "Arial", 12, Color.Black); b.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Ellipse, Page = 2, Bounds = new RectangleF(200, 500, 80, 80) }); b.Pages.InsertBlank(4, new SizeF(595, 842)); b.Pages.Rotate(new[] { 0 }, 90);
                var r = PdfEngine.Compare(a, b, null, CancellationToken.None); Assert.Equal(4, r.Count);
                Assert.Contains("size", r[0].Summary); Assert.Equal(1, r[1].PageA); Assert.Contains("1 word added", r[1].Summary); Assert.Empty(r[1].RectsA); Assert.True(r[1].RectsB.Single().Contains(120, 408));
                Assert.True(r[2].RectsB.Aggregate(RectangleF.Union).Contains(240, 540)); Assert.InRange(r[2].RectsB.Aggregate(RectangleF.Union).Width, 78, 105); Assert.Equal(-1, r[3].PageA); Assert.Equal(4, r[3].PageB); Assert.Equal("Page added", r[3].Summary);
                using (var c = new CancellationTokenSource()) { c.Cancel(); Assert.ThrowsAny<OperationCanceledException>(() => PdfEngine.Compare(a, b, null, c.Token)); }
            }
        }

        [Fact]
        public void Pictures_text_and_word()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("unicode_text.pdf")))
            {
                foreach (ImageExportFormat f in Enum.GetValues(typeof(ImageExportFormat))) PdfEngine.ExportImages(d, new[] { 0, 2 }, w.Dir, "p", f, 144, null, CancellationToken.None);
                Assert.Equal(new[] { "p.tif", "p_01.jpg", "p_01.png", "p_03.jpg", "p_03.png" }, Directory.GetFiles(w.Dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal));
                using (var i = new Bitmap(w["p_01.png"])) using (var p = d.Page(0, 2)) { Assert.Equal(144, i.HorizontalResolution, 0); Assert.Equal(0, Util.Diff(i, p)); }
                using (var t = Image.FromFile(w["p.tif"])) Assert.Equal(2, t.GetFrameCount(System.Drawing.Imaging.FrameDimension.Page));
                PdfEngine.ExportText(d, null, w["t.txt"]); var s = File.ReadAllText(w["t.txt"]); Assert.Contains("Съешь ещё", s); Assert.Contains("简体中文", s); Assert.Equal(2, s.Count(c => c == '\f'));
                using (var img = new Bitmap(30, 30)) d.Content.AddImage(0, new RectangleF(100, 500, 60, 60), img);
                PdfEngine.ExportDocx(d, null, w["d.docx"], null, CancellationToken.None);
                var x = Util.Py("import docx\nd=docx.Document(f)\nprint(len(d.inline_shapes))\nprint('\\n'.join(p.text for p in d.paragraphs))", w["d.docx"]); Assert.StartsWith("1\n", x); Assert.Contains("Съешь ещё этих мягких булок", x); Assert.Contains("日本語", x);
                using (var c = new CancellationTokenSource()) { c.Cancel(); Assert.ThrowsAny<OperationCanceledException>(() => PdfEngine.ExportImages(d, null, w.Dir, "z", ImageExportFormat.Png, 72, null, c.Token)); Assert.Empty(Directory.GetFiles(w.Dir, "z*")); }
            }
            using (var w = new Work()) using (var d = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf")))
            {
                Assert.Throws<PdfException>(() => PdfEngine.ExportText(d, null, w["t.txt"])); Assert.Throws<PdfException>(() => PdfEngine.ExportDocx(d, null, w["t.docx"], null, CancellationToken.None));
                Assert.Throws<PdfException>(() => PdfEngine.ExportImages(d, null, w.Dir, "p", ImageExportFormat.Png, 72, null, CancellationToken.None)); Assert.Empty(Directory.GetFiles(w.Dir));
            }
        }
    }
}
