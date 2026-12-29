using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.App.Dialogs;
using Leafline.Core;

namespace Leafline.App.Tools
{
    public sealed class CommentModule : IFeatureModule, IContextMenuProvider
    {
        private const string M = "Tools/Comment", D = "Tools/Comment/Drawing";
        private const PdfPermissions A = PdfPermissions.Annotate;

        private static AppCommand Mark(AnnotationKind k, string text, int order) => Kit.Cmd("comment." + k.ToString().ToLowerInvariant(), text, M, order, k.ToString().ToLowerInvariant(),
            h => MarkupActions.Run(h, k), A, text.Replace("&", "").Replace(" Text", "") + " the selected text, or drag over text", k == AnnotationKind.Squiggly ? null : "comment", isChecked: h => h.View?.Tool is MarkupTool t && t.Name == Kit.Describe(k));
        internal static AppCommand Tool(string id, string text, string menu, int order, string icon, Func<IAppHost, IViewerTool> make, PdfPermissions p, string toolbar = null, Keys key = Keys.None)
        {
            IViewerTool last = null;
            return Kit.Cmd(id, text, menu, order, icon, h =>
            {
                InPlaceEditor.CommitActive();
                if (last != null && ReferenceEquals(h.View.Tool, last)) { h.View.Tool = null; last = null; return; } // second click switches it off
                var t = make(h); if (t == null) return; last = t; h.View.Tool = t;
            }, p, toolbar: toolbar, shortcut: key, isChecked: h => last != null && ReferenceEquals(h.View?.Tool, last));
        }

        public IEnumerable<AppCommand> GetCommands()
        {
            yield return Mark(AnnotationKind.Highlight, "&Highlight Text", 100);
            yield return Mark(AnnotationKind.Underline, "&Underline Text", 101);
            yield return Mark(AnnotationKind.StrikeOut, "Stri&kethrough Text", 102);
            yield return Mark(AnnotationKind.Squiggly, "S&quiggly Underline", 103);
            yield return Tool("comment.note", "Sticky &Note", M, 200, "note", h => new NoteTool(), A, "comment", Keys.Control | Keys.D6);
            yield return Tool("comment.textbox", "&Text Box", M, 201, "textbox", h => new TextTool(TextTool.Mode.Box), A, "comment");
            yield return Tool("comment.callout", "&Callout", M, 202, "callout", h => new TextTool(TextTool.Mode.Callout), A);
            yield return Tool("comment.ink", "&Freehand", D, 300, "ink", h => new InkTool(), A, "comment");
            yield return Tool("comment.eraser", "&Eraser", D, 301, "eraser", h => new EraserTool(), A, "comment");
            yield return Tool("comment.rectangle", "&Rectangle", D, 400, "rectangle", h => new ShapeTool(AnnotationKind.Rectangle), A, "comment");
            yield return Tool("comment.ellipse", "E&llipse", D, 401, "ellipse", h => new ShapeTool(AnnotationKind.Ellipse), A, "comment");
            yield return Tool("comment.line", "&Line", D, 402, "line", h => new ShapeTool(AnnotationKind.Line), A, "comment");
            yield return Tool("comment.arrow", "&Arrow", D, 403, "arrow", h => new ShapeTool(AnnotationKind.Arrow), A, "comment");
            yield return Tool("comment.polygon", "&Polygon", D, 404, "polygon", h => new PolyTool(AnnotationKind.Polygon), A);
            yield return Tool("comment.polyline", "&Connected Lines", D, 405, "polyline", h => new PolyTool(AnnotationKind.PolyLine), A);
            yield return Tool("comment.stamp", "&Stamp…", M, 500, "stamp", StampLibrary.Pick, A, "comment");
            yield return Tool("comment.attach", "&Attach File as Comment…", M, 501, "attach", h =>
            {
                var f = Kit.AskOpen(h, "Attach a file as a comment", "All files (*.*)|*.*"); if (f == null) return null;
                var a = new PdfAnnotation { Kind = AnnotationKind.FileAttachment, AttachmentPath = f[0], Contents = Path.GetFileName(f[0]), Bounds = new RectangleF(0, 0, 18, 20) };
                ToolStyle.Load(h.Settings, ToolStyle.KeyFor(a.Kind)).ApplyTo(a); return new PlaceTool("Attach file", a, new SizeF(18, 20));
            }, A);
            yield return Tool("comment.link", "Lin&k", "Tools/Edit", 300, "link", h => new LinkTool(), PdfPermissions.Modify, "edit");
            yield return Kit.Cmd("comment.pane", "Show Co&mments List", M, 600, "comments", h => h.ShowSidePane("Comments"), toolbar: "comment");
            yield return Kit.Cmd("comment.properties", "&Properties…", M, 700, "properties", h => CommentActions.Properties(h), A, "Colour, thickness, opacity and text of the selected comment or the active tool", "comment", Keys.Control | Keys.E);
            yield return Kit.Cmd("comment.delete", "&Delete Selected Comment", M, 701, "delete", h => CommentActions.DeleteSelected(h, h.View), A, enabled: h => h.View != null && !AnnotationSelection.For(h.View).IsEmpty);
            yield return Kit.Cmd("comment.keep", "Keep Tool Selected", M, 702, null, h => { h.Settings.Set("tool.keep", ToolBase.Keep(h) ? "0" : "1"); h.RefreshCommands(); }, needsDocument: false, isChecked: h => ToolBase.Keep(h));
            yield return Kit.Cmd("comment.author", "Your Name for Comments…", M, 703, null, h =>
            {
                using (var d = new FormDialog(h, "Your name for comments", "Save"))
                {
                    var t = d.Field("Name", h.Settings.UserName); d.Note("This name is written into every comment you add. It can be left empty."); if (d.Run()) h.Settings.UserName = t.Text.Trim();
                }
            }, needsDocument: false);
            yield return Kit.Cmd("comment.flatten", "Flatten Comments…", M, 800, "flatten", h =>
            {
                if (Kit.Confirm(h, "Flatten comments", "All comments become part of the page and can no longer be edited, moved or listed. Continue?")) h.Document.Annotations.FlattenAll();
            }, PdfPermissions.Annotate | PdfPermissions.Modify);
        }

        private static void CreateLink(IAppHost host, IDocumentView view)
        {
            var a = new PdfAnnotation { Kind = AnnotationKind.Link, BorderWidth = 0, Color = Color.FromArgb(0, 90, 200) }; var spans = view.TextSelection.Spans.Where(x => x.Rects != null && x.Rects.Length > 0).ToArray();
            if (spans.Length == 0 || !Kit.ConfirmSigned(host) || !Dialogs.CommentDialogs.Link(host, view, a)) return;
            using (view.Document.BeginEdit("Create link"))
                foreach (var x in spans) foreach (var r in x.Rects) { var l = a.Clone(); l.Page = x.Page; l.Bounds = r; view.Document.Annotations.Add(l); }
        }

        public IEnumerable<ToolStripItem> GetItems(IAppHost host, PageHit hit)
        {
            var view = host.View; if (view == null) yield break;
            bool can = (view.Document.Permissions & A) != 0;
            ToolStripMenuItem I(string text, Action act, bool on = true) => new ToolStripMenuItem(text, null, (s, e) => Kit.Try(host, act)) { Enabled = on };
            float tol = hit.IsValid ? 4 / Math.Max(0.01f, view.PageToClient(hit.Page, new RectangleF(0, 0, 100, 100)).Width / 100f) : 0;
            var a = hit.IsValid ? AnnotationSelectTool.HitTest(view.Document, hit.Page, hit.Point, tol, true) : null;
            if (a != null)
            {
                bool edit = can && !a.Locked;
                if (a.Kind == AnnotationKind.Link)
                {
                    edit = (view.Document.Permissions & PdfPermissions.Modify) != 0;
                    yield return I("Edit Link…", () => CommentActions.EditLink(host, view, a), edit); yield return I("Delete Link", () => view.Document.Annotations.Delete(a.Id), edit); yield break;
                }
                yield return I(a.Kind == AnnotationKind.FreeText || a.Kind == AnnotationKind.Callout ? "Edit Text" : a.Kind == AnnotationKind.FileAttachment ? "Save Attached File…" : "Open Comment", () => CommentActions.Open(host, view, a));
                if (a.Kind != AnnotationKind.Redaction)
                {
                    yield return I("Reply…", () => CommentActions.Reply(host, view.Document, a), can);
                    var status = new ToolStripMenuItem("Set Status") { Enabled = can };
                    foreach (var s in new[] { null, "Accepted", "Rejected", "Completed", "Cancelled" })
                        status.DropDownItems.Add(new ToolStripMenuItem(s ?? "None", null, (o, e) => Kit.Try(host, () => CommentActions.SetStatus(view.Document, a, s, host.Settings.UserName))) { Checked = a.ReviewStatus == s });
                    yield return status;
                }
                else yield return I("Repeat on Pages…", () => { AnnotationSelection.For(view).Set(a); RedactOps.Repeat(host); }, can);
                yield return I("Properties…", () => { AnnotationSelection.For(view).Set(a); CommentActions.Properties(host); }, can);
                yield return new ToolStripMenuItem("Locked", null, (s, e) => Kit.Try(host, () => { var c = Geo.Copy(a); c.Locked = !a.Locked; view.Document.Annotations.Update(c); })) { Checked = a.Locked, Enabled = can };
                yield return I("Delete", () => { AnnotationSelection.For(view).Set(a); CommentActions.DeleteSelected(host, view); }, edit);
                yield break;
            }
            if (view.TextSelection != null && !view.TextSelection.IsEmpty)
            {
                yield return I("Highlight", () => MarkupActions.Run(host, AnnotationKind.Highlight), can);
                yield return I("Underline", () => MarkupActions.Run(host, AnnotationKind.Underline), can);
                yield return I("Strikethrough", () => MarkupActions.Run(host, AnnotationKind.StrikeOut), can);
                yield return I("Mark for Redaction", () => MarkupActions.Run(host, AnnotationKind.Redaction), (view.Document.Permissions & PdfPermissions.Modify) != 0);
                yield return I("Create Link…", () => CreateLink(host, view), (view.Document.Permissions & PdfPermissions.Modify) != 0);
            }
            else if (hit.IsValid)
            {
                yield return I("Add Note Here", () =>
                {
                    if (!Kit.ConfirmSigned(host)) return;
                    var n = new PdfAnnotation { Kind = AnnotationKind.Note, Page = hit.Page, Contents = "", Author = host.Settings.UserName, Modified = DateTime.Now }; ToolStyle.Load(host.Settings, ToolStyle.KeyFor(n.Kind)).ApplyTo(n);
                    n.Bounds = Geo.Clamp(new RectangleF(hit.Point.X, hit.Point.Y, 20, 20), view.Document.GetPageSize(hit.Page)); n = view.Document.Annotations.Add(n); AnnotationSelection.For(view).Set(n); NotePopup.Open(host, view, n);
                }, can);
                var sign = new ToolStripMenuItem("Fill and Sign") { Enabled = (view.Document.Permissions & PdfPermissions.FillForms) != 0 };
                foreach (var c in new FillSignModule().GetCommands().Where(c => c.ToolbarGroup == "sign")) { var run = c.Execute; sign.DropDownItems.Add(new ToolStripMenuItem(c.Text, null, (s, e) => Kit.Try(host, () => run(host)))); }
                yield return sign;
            }
        }
    }

    internal static class CommentActions
    {
        public static void Open(IAppHost host, IDocumentView view, PdfAnnotation a)
        {
            bool can = !a.Locked && (view.Document.Permissions & PdfPermissions.Annotate) != 0;
            if (a.Kind == AnnotationKind.FileAttachment) { SaveAttachment(host, view.Document, a); return; }
            if (a.Kind == AnnotationKind.Link) { EditLink(host, view, a); return; }
            if (can && (a.Kind == AnnotationKind.FreeText || a.Kind == AnnotationKind.Callout)) { EditText(host, view, a); return; }
            NotePopup.Open(host, view, a);
        }
        private static void EditText(IAppHost host, IDocumentView view, PdfAnnotation a)
        {
            if (!Kit.ConfirmSigned(host)) return;
            bool typed = a.Kind == AnnotationKind.FreeText && a.BorderWidth <= 0 && !a.FillColor.HasValue; var style = ToolStyle.From(a);
            InPlaceEditor.Open(view, a.Page, CommentGeometry.TextBoxOf(a), a.Contents, style, typed, true, (text, box, st) => Kit.Try(host, () =>
            {
                if (text.Trim().Length == 0) { view.Document.Annotations.Delete(a.Id); return; }
                var c = Geo.Copy(a); c.Contents = text; c.FontName = st.FontName; c.FontSize = st.FontSize; c.TextColor = st.TextColor; c.Modified = DateTime.Now; c.Bounds = box;
                if (a.Kind == AnnotationKind.Callout) c.Bounds = CommentGeometry.CalloutBounds(c, box);
                view.Document.Annotations.Update(c);
            }));
        }
        public static void SaveAttachment(IAppHost host, IPdfDocument doc, PdfAnnotation a)
        {
            var name = string.IsNullOrWhiteSpace(a.Contents) ? "attachment.bin" : a.Contents; foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            var path = Kit.AskSave(host, "Save attached file", "All files (*.*)|*.*", name.Length > 80 ? "attachment.bin" : name); if (path == null) return;
            File.WriteAllBytes(path, doc.Annotations.GetAttachment(a.Id) ?? throw new PdfException("The attached file could not be read."));
            host.SetStatus("Saved " + Path.GetFileName(path) + ". Check files from others before opening them.");
        }
        public static void EditLink(IAppHost host, IDocumentView view, PdfAnnotation a) { var c = Geo.Copy(a); if (CommentDialogs.Link(host, view, c)) view.Document.Annotations.Update(c); }
        public static void DeleteSelected(IAppHost host, IDocumentView view)
        {
            var sel = AnnotationSelection.For(view); var items = sel.Items; var free = items.Where(a => !a.Locked).ToList();
            if (free.Count == 0) { if (items.Count > 0) host.SetStatus("This comment is locked."); return; }
            if ((view.Document.Permissions & PdfPermissions.Annotate) == 0 || !Kit.ConfirmSigned(host)) return;
            Kit.Try(host, () => { using (view.Document.BeginEdit("Delete comment")) foreach (var a in free) view.Document.Annotations.Delete(a.Id); }); sel.Clear();
        }
        public static void Reply(IAppHost host, IPdfDocument doc, PdfAnnotation parent)
        {
            using (var d = new FormDialog(host, "Reply", "Reply"))
            {
                d.Note((string.IsNullOrEmpty(parent.Author) ? "Comment" : parent.Author) + ": " + CommentsPane.OneLine(parent.Contents, 200)); var t = d.Field("Reply", "", 5); d.Check(() => t.Text.Trim().Length == 0 ? "Type a reply." : null);
                if (d.Run()) doc.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Page = parent.Page, Bounds = new RectangleF(parent.Bounds.Location, new SizeF(20, 20)), ReplyToId = parent.Id, Contents = t.Text.Replace("\r\n", "\n"), Author = host.Settings.UserName, Modified = DateTime.Now });
            }
        }
        public static void SetStatus(IPdfDocument doc, PdfAnnotation a, string status, string by) { var c = Geo.Copy(a); c.ReviewStatus = status; c.StatusAuthor = by; doc.Annotations.Update(c); }

        public static void Properties(IAppHost host)
        {
            var sel = AnnotationSelection.For(host.View); var items = sel.Items.Where(a => !a.Locked).ToList();
            if (items.Count > 0) { CommentDialogs.Properties(host, host.View.Document, items); return; }
            if (!sel.IsEmpty) { host.SetStatus("This comment is locked."); return; }
            CommentDialogs.ToolDefaults(host);
        }
    }

    /// <summary>Stamp designs drawn by the app. Each becomes a picture with a transparent background.</summary>
    internal static class StampLibrary
    {
        public static readonly string[] Names = { "Approved", "Not Approved", "Draft", "Final", "Confidential", "For Review", "Reviewed", "Received", "Paid", "Urgent", "Copy", "Void", "Sign Here" };
        public static Color ColorFor(string n)
        {
            switch (n) { case "Approved": case "Final": case "Paid": case "Reviewed": return Color.FromArgb(24, 128, 72); case "Not Approved": case "Void": case "Urgent": case "Confidential": return Color.FromArgb(190, 40, 40); default: return Color.FromArgb(32, 84, 160); }
        }
        public static IViewerTool Pick(IAppHost h) => CommentDialogs.Stamp(h);

        public static Bitmap Draw(string text, string second, Color color, int height = 256)
        {
            text = text.ToUpperInvariant(); bool two = !string.IsNullOrEmpty(second); float k = height / 100f;
            using (var probe = new Bitmap(1, 1)) using (var pg = Graphics.FromImage(probe))
            using (var big = new Font("Segoe UI Semibold", (two ? 42 : 52) * k, FontStyle.Bold, GraphicsUnit.Pixel)) using (var small = new Font("Segoe UI", 17 * k, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var fmt = StringFormat.GenericTypographic; float w1 = pg.MeasureString(text, big, 100000, fmt).Width, w2 = two ? pg.MeasureString(second, small, 100000, fmt).Width : 0;
                int width = (int)Math.Ceiling(Math.Max(w1, w2) + 56 * k); var bmp = new Bitmap(width, height);
                using (var g = Graphics.FromImage(bmp)) using (var pen = new Pen(color, 5 * k)) using (var thin = new Pen(color, 1.6f * k)) using (var fill = new SolidBrush(Color.FromArgb(26, color))) using (var br = new SolidBrush(color))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    using (var p = Round(new RectangleF(4 * k, 4 * k, width - 8 * k, height - 8 * k), 14 * k)) { g.FillPath(fill, p); g.DrawPath(pen, p); }
                    using (var p = Round(new RectangleF(10 * k, 10 * k, width - 20 * k, height - 20 * k), 9 * k)) g.DrawPath(thin, p);
                    var h1 = pg.MeasureString(text, big, 100000, fmt).Height; g.DrawString(text, big, br, (width - w1) / 2, two ? 10 * k : (height - h1) / 2, fmt);
                    if (two) g.DrawString(second, small, br, (width - w2) / 2, 64 * k, fmt);
                }
                return bmp;
            }
        }
        private static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float d)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath(); d *= 2; p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
        }
    }
}
