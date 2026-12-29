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

        [Fact]
        public void ARepairedFileIsAnnouncedAndNotOverwritten() => Window.Run("damaged_truncated.pdf", w =>
        {
            var doc = w.Form.Tab.Document; Assert.True(doc.WasRepaired); Assert.False(w.Form.Tab.RepairSaved);
            Assert.EndsWith("damaged_truncated_repaired.pdf", MainForm.SuggestedPath(w.Form.Tab, doc.FilePath, true)); Assert.Equal(Path.GetDirectoryName(doc.FilePath), Path.GetDirectoryName(MainForm.SuggestedPath(w.Form.Tab, doc.FilePath, true)));
        });

        [Fact]
        public void BookmarksKeepValidReferencesAfterEveryEdit() => Window.Run("bookmarks_nested.pdf", w =>
        {
            var tab = w.Form.Tab; tab.Nav.Show("bookmarks"); var tree = Find<TreeView>(w.Form, "BookmarkTree"); w.Until(() => tree.Nodes.Count > 0, "bookmarks");
            var pane = tree.Parent; var store = pane.GetType().GetMethod("Store", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            for (int n = 0; n < 3; n++)
            {
                var b = (PdfBookmark)tree.Nodes[0].Tag; b.Title = "Renamed " + n; store.Invoke(pane, null); Application.DoEvents();
                var now = tab.Document.Outline.Get()[0]; Assert.Equal("Renamed " + n, now.Title); Assert.Equal(now.Source, ((PdfBookmark)tree.Nodes[0].Tag).Source);
            }
        });

        [Fact]
        public void RecognisingAgainReplacesTheTextLayer()
        {
            using (var d = PdfEngine.CreateBlank(new SizeF(595, 842)))
            {
                List<List<Ocr.Word>> Lines(string t) => new List<List<Ocr.Word>> { new List<Ocr.Word> { new Ocr.Word { Text = t, Box = new RectangleF(100, 100, 80, 14) } } };
                Ocr.WriteLayer(d, new Dictionary<int, List<List<Ocr.Word>>> { [0] = Lines("invoice") }); Ocr.WriteLayer(d, new Dictionary<int, List<List<Ocr.Word>>> { [0] = Lines("invoices") });
                Assert.Equal("invoices", d.Text.GetText(0).Trim()); d.Undo(); Assert.Equal("invoice", d.Text.GetText(0).Trim());
            }
        }

        [Fact]
        public void CommentsPaneFillsEveryTimeItOpens()
        {
            for (int n = 0; n < 8; n++)
                Window.Run("annotations.pdf", w =>
                {
                    w.Form.ShowSidePane("Comments"); var list = Find<ListBox>(w.Form, "CommentList"); w.Until(() => list.Items.Count > 0, "comments");
                });
        }

        [Fact]
        public void PostReachesAControlWithoutAHandle() => Window.Run(null, w =>
        {
            using (var c = new Panel())
            {
                bool a = false, b = false; System.Threading.Tasks.Task.Run(() => { c.Post(() => a = true); Kit.Post(c, () => b = true); }).Wait(); Assert.False(c.IsHandleCreated); w.Until(() => a && b, "posts");
            }
            var gone = new Panel(); bool late = false; gone.Post(() => late = true); gone.Dispose(); Application.DoEvents(); Assert.False(late);
        });

        static T Find<T>(Control r, string name) where T : Control => r.Controls.Find(name, true).OfType<T>().First();

        [Fact]
        public void HeaderNumbersFollowTheDocumentOrTheSelection()
        {
            using (var d = PdfEngine.CreateBlank(new SizeF(595, 842)))
            {
                for (int i = 1; i < 5; i++) d.Pages.InsertBlank(i, new SizeF(595, 842));
                string[] Run(int[] pages, bool byPlace, int first)
                {
                    PageMarkDialogs.AddNumbered(d, "x", pages, new HeaderFooterOptions { HeaderLeft = "Page {page} of {pages}", FontSize = 10, Margin = 28 }, byPlace, first); var r = pages.Select(p => d.Text.GetText(p).Trim()).ToArray(); d.Undo(); Assert.Equal("", d.Text.GetText(pages[0]).Trim()); return r;
                }
                Assert.Equal(new[] { "Page 2 of 5", "Page 3 of 5", "Page 5 of 5" }, Run(new[] { 1, 2, 4 }, true, 1));
                Assert.Equal(new[] { "Page 1 of 3", "Page 2 of 3", "Page 3 of 3" }, Run(new[] { 1, 2, 4 }, false, 1));
                Assert.Equal(new[] { "Page 12 of 15" }, Run(new[] { 1 }, true, 11));
            }
        }

        [Fact]
        public void SavingWithUnappliedMarksAsksAndCanBeCancelled() => Window.Run("simple_text.pdf", w =>
        {
            var file = Path.Combine(Path.GetTempPath(), "marks-" + Guid.NewGuid().ToString("N") + ".pdf"); File.Copy(Window.Corpus("simple_text.pdf"), file);
            try
            {
                w.Form.OpenFile(file); w.Settle(); var doc = w.Form.Tab.Document; long size = new FileInfo(file).Length; int asked = 0; bool answer = false; w.Form.Answer = (t, x) => { asked++; Assert.Contains("still in the document", x); return answer; };
                doc.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Redaction, Page = 0, Bounds = new RectangleF(50, 50, 200, 30), Quads = new[] { new RectangleF(50, 50, 200, 30) } });
                Assert.False(w.Form.SaveTab(w.Form.Tab, false)); Assert.Equal(size, new FileInfo(file).Length); Assert.Equal(1, asked);
                answer = true; Assert.True(w.Form.SaveTab(w.Form.Tab, false)); Assert.Equal(2, asked);
                doc.Content.AddText(0, new RectangleF(50, 700, 200, 30), "x", "Helvetica", 12, Color.Black); Assert.True(w.Form.SaveTab(w.Form.Tab, false)); Assert.Equal(2, asked); // same marks: not asked again
                w.Form.CloseTab(w.Form.Tab);
            }
            finally { File.Delete(file); }
        });

        [Fact] public void AuthorIsNeutralUntilTheUserChooses() { var s = new FileSettings(); s.Set("author", null); Assert.Equal("Reviewer", s.UserName); }
    }
}
