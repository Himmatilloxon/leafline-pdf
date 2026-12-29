using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Leafline.App.Tools;
using Leafline.Core;
using Xunit;

namespace Leafline.App.Tests
{
    public class ToolsTests
    {
        [Fact]
        public void OcrMakesAScanSearchable()
        {
            var lang = Ocr.Languages().Select(x => x.Key).FirstOrDefault(x => x.StartsWith("en", StringComparison.OrdinalIgnoreCase)); if (lang == null) return; // no English recognition on this PC
            using (var scan = new Bitmap(1240, 1754)) // A4 at 150 dpi
            {
                scan.SetResolution(150, 150);
                using (var g = Graphics.FromImage(scan)) using (var f = new Font("Arial", 28, GraphicsUnit.Point)) { g.Clear(Color.White); g.DrawString("Quarterly invoice total", f, Brushes.Black, 150, 400); }
                using (var d = PdfEngine.CreateBlank(new SizeF(595, 842)))
                {
                    d.Content.AddImage(0, new RectangleF(0, 0, 595, 842), scan); Assert.Equal("", (d.Text.GetText(0) ?? "").Trim());
                    var lines = System.Threading.Tasks.Task.Run(() => Ocr.ReadPage(d, 0, lang, System.Threading.CancellationToken.None)).Result;
                    Ocr.WriteLayer(d, new Dictionary<int, List<List<Ocr.Word>>> { [0] = lines });
                    var hit = d.Text.Search("invoice", new SearchOptions(), 0, System.Threading.CancellationToken.None).Single().Rects.Aggregate(RectangleF.Union);
                    Assert.InRange(hit.Top, 180, 225); Assert.InRange(hit.Left, 130, 260); d.Undo(); Assert.Equal("", (d.Text.GetText(0) ?? "").Trim());
                }
            }
        }

        [Fact]
        public void SavedSignatureIsEncryptedAndComesBack()
        {
            var old = SignatureStore.Folder; SignatureStore.Folder = Path.Combine(Path.GetTempPath(), "LeaflineSig-" + Guid.NewGuid().ToString("N"));
            try
            {
                var d = new SignatureData { Size = new SizeF(50, 20), Strokes = new List<PointF[]> { new[] { new PointF(1, 2), new PointF(30, 15) } }, Color = Color.FromArgb(1, 2, 3) };
                SignatureStore.Save(d, false); var file = Directory.GetFiles(SignatureStore.Folder).Single(); var plain = d.ToBytes(); var stored = File.ReadAllBytes(file);
                Assert.DoesNotContain(BitConverter.ToString(plain, 0, 16), BitConverter.ToString(stored));
                var back = SignatureStore.Load(false).Single().Value; Assert.Equal(d.Strokes[0], back.Strokes[0]); Assert.Equal(d.Color.ToArgb(), back.Color.ToArgb()); Assert.Empty(SignatureStore.Load(true));
                File.WriteAllBytes(file, new byte[] { 1, 2, 3 }); Assert.Empty(SignatureStore.Load(false));
            }
            finally { Directory.Delete(SignatureStore.Folder, true); SignatureStore.Folder = old; }
        }

        [Theory]
        [InlineData(1, "write to a.b+c@example.org now", "a.b+c@example.org")]
        [InlineData(2, "call +1 (555) 010-2030 today", "+1 (555) 010-2030")]
        [InlineData(2, "tel. 020 7946 0958.", "020 7946 0958")]
        [InlineData(2, "mobile +441632960961", "+441632960961")]
        [InlineData(2, "8 (800) 555-35-35", "8 (800) 555-35-35")]
        [InlineData(4, "due 31.12.2026 or later", "31.12.2026")]
        public void RedactionPatternsFindTheWholeItem(int kind, string text, string expected) => Assert.Equal(expected, Regex.Match(text, RedactOps.Patterns[kind].Value).Value);

        [Fact] public void CardNumbersNeedAValidCheckDigit() { Assert.True(RedactOps.Luhn("4111 1111 1111 1111")); Assert.False(RedactOps.Luhn("4111 1111 1111 1112")); }

        [Fact]
        public void PagesAreListedAsRanges() { Assert.Equal("1-3, 5", Kit.FormatPages(new[] { 0, 1, 2, 4 })); }

        [Fact]
        public void RectangleIsDrawnMovedAndUndone() => Window.Run("simple_text.pdf", w =>
        {
            w.Settle(); var doc = w.Form.Tab.Document; PointF C(float x, float y) { var r = w.View.PageToClient(0, new RectangleF(x, y, 0, 0)); return new PointF(r.X, r.Y); }
            void Drag(PointF a, PointF b) { w.Down(a); w.Move(new PointF((a.X + b.X) / 2, (a.Y + b.Y) / 2)); w.Move(b); w.Up(b); Application.DoEvents(); }
            Assert.True(w.Form.Run("comment.rectangle")); Drag(C(100, 100), C(200, 160)); var one = doc.Annotations.GetPage(0).Single(); Assert.Equal(AnnotationKind.Rectangle, one.Kind); Assert.InRange(one.Bounds.Width, 98, 103);
            Drag(C(100, 112), C(140, 132)); var moved = doc.Annotations.GetPage(0).Single(); Assert.InRange(moved.Bounds.X - one.Bounds.X, 38, 42); Assert.InRange(moved.Bounds.Width - one.Bounds.Width, -0.5, 0.5);
            Assert.True(w.Form.Run("edit.undo")); Assert.True(w.Form.Run("edit.undo")); Assert.Empty(doc.Annotations.GetPage(0));
        });
    }
}
