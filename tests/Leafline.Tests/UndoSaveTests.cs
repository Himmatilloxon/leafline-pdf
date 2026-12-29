using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    /// <summary>Every kind of edit: edit, undo, save, reopen; and edit, undo, redo, save, reopen. The content is compared each time.</summary>
    public class UndoSaveTests
    {
        private static readonly RectangleF Box = new RectangleF(100, 300, 120, 40);
        private static PdfFormField Field(IPdfDocument d, string n) => d.Forms.GetPage(0).First(f => f.Name == n);
        private static PageObjectInfo Obj(IPdfDocument d)
        {
            for (int y = 0; y < 842; y += 6) for (int x = 40; x < 400; x += 40) { var o = d.Content.HitTestObject(0, new PointF(x, y), 1); if (o != null && !o.IsImage) return o; }
            throw new Exception("no text");
        }
        private static Bitmap Pic() { var b = new Bitmap(20, 20); using (var g = Graphics.FromImage(b)) g.Clear(Color.Red); return b; }
        private static void Ann(IPdfDocument d, AnnotationKind k) => d.Annotations.Add(new PdfAnnotation
        {
            Kind = k, Page = 0, Bounds = Box, Contents = "Привет", StampName = "ТЕСТ", LinkPage = k == AnnotationKind.Link ? 0 : -1, AttachmentPath = k == AnnotationKind.FileAttachment ? Corpus.File("simple_text.pdf") : null,
            Strokes = k == AnnotationKind.Highlight ? null : new List<PointF[]> { new[] { new PointF(110, 310), new PointF(150, 330), new PointF(200, 305) } }
        });

        private static readonly Dictionary<string, KeyValuePair<string, Action<IPdfDocument>>> Edits = new Dictionary<string, KeyValuePair<string, Action<IPdfDocument>>>();
        private static void E(string name, string file, Action<IPdfDocument> a) => Edits[name] = new KeyValuePair<string, Action<IPdfDocument>>(file, a);
        static UndoSaveTests()
        {
            const string S = "simple_text.pdf", F = "acroform.pdf", A = "annotations.pdf", B = "bookmarks_nested.pdf", O = "object_streams.pdf";
            foreach (var file in new[] { S, O, "encrypted_user_rc4.pdf", "encrypted_user_aes256.pdf", "damaged_startxref.pdf" }) E("AddText " + file, file, d => d.Content.AddText(0, Box, "Привет", "Arial", 12, Color.Black));
            E("AddImage", S, d => { using (var b = Pic()) d.Content.AddImage(0, Box, b); });
            E("SetObjectText", S, d => d.Content.SetObjectText(Obj(d), "Другой текст")); E("MoveObject", S, d => { var o = Obj(d); o.Bounds.Offset(0, 0); d.Content.MoveObject(o, new RectangleF(o.Bounds.X + 40, o.Bounds.Y + 60, o.Bounds.Width, o.Bounds.Height)); });
            E("DeleteObject", S, d => d.Content.DeleteObject(Obj(d))); E("Watermark", S, d => d.Content.AddWatermark(null, new WatermarkOptions { Text = "ЧЕРНОВИК" }));
            E("HeaderFooter", O, d => d.Content.AddHeaderFooter(null, new HeaderFooterOptions { HeaderLeft = "Стр. {page}" })); E("Background", S, d => d.Content.SetBackground(null, Color.Yellow));
            foreach (AnnotationKind k in Enum.GetValues(typeof(AnnotationKind))) if (k != AnnotationKind.Unknown && k != AnnotationKind.Popup && k != AnnotationKind.Widget) E("Add " + k, S, d => Ann(d, k));
            E("Update annotation", A, d => { var a = d.Annotations.GetPage(0).First(x => x.Kind == AnnotationKind.Rectangle); a.Color = Color.Lime; a.Contents = "иначе"; d.Annotations.Update(a); });
            E("Delete annotation", A, d => d.Annotations.Delete(d.Annotations.GetPage(0)[0].Id)); E("Flatten annotations", A, d => d.Annotations.FlattenAll()); E("Redact", A, d => d.Annotations.ApplyRedactions());
            E("Form text", F, d => d.Forms.SetText(Field(d, "full_name"), "Иван")); E("Form check", F, d => d.Forms.SetChecked(Field(d, "terms"), true)); E("Form choice", F, d => d.Forms.SetSelected(Field(d, "colour"), new[] { 0 }));
            E("Form reset", F, d => d.Forms.Reset()); E("Form flatten", F, d => d.Forms.Flatten());
            E("Rotate", S, d => d.Pages.Rotate(new[] { 0 }, 90)); E("Delete page", S, d => d.Pages.Delete(new[] { 0 })); E("Move page", O, d => d.Pages.Move(new[] { 0 }, 3)); E("Duplicate", F, d => d.Pages.Duplicate(new[] { 0 }));
            E("Insert blank", S, d => d.Pages.InsertBlank(0, new SizeF(200, 300))); E("Insert file", S, d => d.Pages.InsertFromFile(Corpus.File(F), null, null, 1)); E("Replace", S, d => d.Pages.ReplaceFromFile(new[] { 0 }, Corpus.File("mixed_geometry.pdf"), null, new[] { 1 }));
            E("Crop", S, d => d.Pages.Crop(new[] { 0 }, new RectangleF(20, 20, 300, 300))); E("Labels", S, d => d.Pages.SetLabels(0, PageLabelStyle.UpperRoman, "x", 3));
            E("Outline", B, d => d.Outline.Set(new[] { new PdfBookmark { Title = "Один", Page = 2 } })); E("Metadata", S, d => { var m = d.GetMetadata(); m.Title = "Новое имя"; d.SetMetadata(m); });
            E("Attach", S, d => d.Attachments.Add(Corpus.File("links.pdf"))); E("Detach", "attachments.pdf", d => d.Attachments.Delete(0));
            E("Group", S, d => { using (d.BeginEdit("g")) { d.Content.AddText(0, Box, "Привет", "Arial", 12, Color.Black); Ann(d, AnnotationKind.Stamp); d.Pages.InsertBlank(0, new SizeF(100, 100)); } });
        }
        public static IEnumerable<object[]> Names => Edits.Keys.Select(k => new object[] { k });

        /// <summary>Everything a reader would notice, without generated dates.</summary>
        private static string State(IPdfDocument d, out Bitmap picture)
        {
            var s = new StringBuilder(); var m = d.GetMetadata(); s.Append(m.Title).Append('|').Append(m.Author).Append('|').Append(d.PageCount);
            for (int p = 0; p < Math.Min(4, d.PageCount); p++)
            {
                s.Append("\n#").Append(d.GetPageSize(p)).Append(d.GetPageRotation(p)).Append(d.GetPageLabel(p)).Append(d.Text.GetText(p));
                foreach (var a in d.Annotations.GetPage(p)) s.Append("\n@").Append(a.Kind).Append(Rectangle.Round(a.Bounds)).Append(a.Color.ToArgb()).Append(a.Contents).Append(a.Author);
                foreach (var f in d.Forms.GetPage(p)) s.Append("\n=").Append(f.Name).Append(f.Value).Append(f.Checked);
                foreach (var l in d.Text.GetLinks(p)) s.Append("\n>").Append(l.TargetPage).Append(l.Uri);
            }
            void Mark(IEnumerable<PdfBookmark> l) { foreach (var b in l) { s.Append("\n*").Append(b.Title).Append(b.Page); Mark(b.Children); } }
            Mark(d.Outline.Get()); foreach (var a in d.Attachments.Get()) s.Append("\n+").Append(a.Name).Append(a.Size);
            picture = d.Page(0); return s.ToString();
        }

        [Theory, MemberData(nameof(Names))]
        public void Edit_undo_redo_save_reopen(string name)
        {
            var file = Edits[name].Key; var pw = file.StartsWith("encrypted") ? "owner-secret" : null;
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File(file), pw))
            {
                var original = State(d, out var p0); Edits[name].Value(d); var edited = State(d, out var p1);
                Assert.True(original != edited || Util.Diff(p0, p1) > 0, "the edit did nothing");
                void Check(string state, Bitmap picture, string path)
                {
                    using (var e = PdfEngine.Open(path, pw)) { Assert.Equal(state, State(e, out var p)); using (p) Assert.Equal(0, Util.Diff(picture, p)); Assert.Equal(pw != null, e.IsEncrypted); }
                    Util.Py("d=pymupdf.open(f)\nif d.needs_pass: assert d.authenticate('owner-secret')\n[p.get_text() for p in d]", path);
                }
                d.Undo(); Assert.False(d.IsModified); d.SaveCopy(w["undone.pdf"]); Check(original, p0, w["undone.pdf"]);
                d.Redo(); Assert.True(d.IsModified); d.SaveCopy(w["redone.pdf"]); Check(edited, p1, w["redone.pdf"]);
                // Two rounds more, then a real save over a file, and another edit on top.
                d.Undo(); d.Redo(); d.Undo(); Assert.Equal(original, State(d, out var p2)); Assert.Equal(0, Util.Diff(p0, p2)); p2.Dispose();
                d.Save(w["saved.pdf"]); Check(original, p0, w["saved.pdf"]);
                d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Bounds = new RectangleF(5, 5, 20, 20), Contents = "после" }); d.Save(w["saved.pdf"]);
                using (var e = PdfEngine.Open(w["saved.pdf"], pw)) Assert.Contains(e.Annotations.GetPage(0), a => a.Contents == "после");
                p0.Dispose(); p1.Dispose();
            }
        }
    }
}
