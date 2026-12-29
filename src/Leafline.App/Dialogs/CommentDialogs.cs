using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.App.Tools;
using Leafline.Core;

namespace Leafline.App.Dialogs
{
    internal static class CommentDialogs
    {
        public static bool Link(IAppHost host, IDocumentView view, PdfAnnotation a)
        {
            using (var d = new FormDialog(host, a.Id == null ? "New link" : "Edit link", "Save"))
            {
                var kind = d.Choice("Link to", new[] { "Web address", "Page in this document" }, a.LinkPage >= 0 ? 1 : 0);
                var url = d.Field("Web address", a.LinkUri ?? "https://"); var page = d.Number("Page", Math.Max(0, a.LinkPage >= 0 ? a.LinkPage : view.CurrentPage) + 1, 1, view.Document.PageCount);
                var border = d.Tick("Show a border around the link", a.BorderWidth > 0);
                d.Edited += () => { url.Enabled = kind.SelectedIndex == 0; page.Enabled = kind.SelectedIndex == 1; };
                d.Check(() => kind.SelectedIndex != 0 ? null : ParseUri(url.Text) == null ? "Enter a full web address (https://…) or an e-mail address (mailto:…)." : null);
                if (!d.Run()) return false;
                if (kind.SelectedIndex == 0) { a.LinkUri = ParseUri(url.Text); a.LinkPage = -1; } else { a.LinkUri = null; a.LinkPage = (int)page.Value - 1; }
                a.BorderWidth = border.Checked ? 1 : 0; return true;
            }
        }
        internal static string ParseUri(string s)
        {
            s = (s ?? "").Trim(); if (s.Length == 0) return null;
            if (!s.Contains(":")) s = s.Contains("@") ? "mailto:" + s : "https://" + s;
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return null;
            if (u.Scheme == "mailto") return u.AbsoluteUri.Length > 8 ? u.AbsoluteUri : null;
            return (u.Scheme == "http" || u.Scheme == "https") && u.Host.Length > 0 ? u.AbsoluteUri : null; // AbsoluteUri is percent-encoded
        }

        private sealed class StyleFields
        {
            public ColorBox Color, Fill, TextColor; public NumericUpDown Width, Opacity, Size; public ComboBox Font, Line, Icon; private readonly string[] icons = { "Comment", "Note", "Help", "Insert", "Key", "NewParagraph", "Paragraph" }; public TextBox Overlay; public CheckBox Repeat;
            // Lengths follow the thickness, so that a pattern keeps its look.
            internal static float[] Dashes(int style, float width) { float w = Math.Max(1, width); return style == 1 ? new[] { 3 * w, 2 * w } : style == 2 ? new[] { w, 1.5f * w } : null; }
            private static int LineStyle(float[] d, float width) { if (d == null) return 0; for (int i = 1; i < 3; i++) { var x = Dashes(i, width); if (d.Length == 2 && Math.Abs(d[0] - x[0]) < .02f && Math.Abs(d[1] - x[1]) < .02f) return i; } return 3; }
            public StyleFields(FormDialog d, ToolStyle s, IEnumerable<AnnotationKind> kinds)
            {
                bool Any(params AnnotationKind[] k) => kinds.Any(k.Contains); bool text = Any(AnnotationKind.FreeText, AnnotationKind.Callout), stampOnly = kinds.All(k => k == AnnotationKind.Stamp), redact = kinds.All(k => k == AnnotationKind.Redaction);
                if (!stampOnly) Color = d.Colour(text || redact ? "Border colour" : "Colour", s.Color);
                if (kinds.All(k => k == AnnotationKind.Note)) { int at = Array.IndexOf(icons, s.Icon ?? "Comment"); Icon = d.Choice("Icon", new[] { "Speech bubble", "Page", "Question mark", "Insert mark", "Key", "New paragraph", "Paragraph" }.Concat(at < 0 ? new[] { "Keep the icon of the file" } : new string[0]), at < 0 ? icons.Length : at); }
                if (redact)
                {
                    Fill = d.Colour("Fill", s.Fill ?? System.Drawing.Color.Black); Overlay = d.Field("Text on the area", s.Overlay ?? "", 2); TextColor = d.Colour("Text colour", s.TextColor); Size = d.Number("Text size", s.FontSize, 2, 300, 1, 1); Repeat = d.Tick("Repeat the text to fill the area", s.OverlayRepeat);
                    d.Note("The text is printed when the redactions are applied. It is made smaller where it does not fit."); return;
                }
                if (text || Any(AnnotationKind.Rectangle, AnnotationKind.Ellipse, AnnotationKind.Polygon)) Fill = d.Colour("Fill", s.Fill, true);
                if (text || Any(AnnotationKind.Ink, AnnotationKind.Rectangle, AnnotationKind.Ellipse, AnnotationKind.Line, AnnotationKind.Arrow, AnnotationKind.Polygon, AnnotationKind.PolyLine)) {
                    Width = d.Number("Line thickness (pt)", s.Width, 0, 50, 1, 0.5); int ls = LineStyle(s.Dash, s.Width);
                    Line = d.Choice("Line style", new[] { "Solid", "Dashed", "Dotted" }.Concat(ls == 3 ? new[] { "Keep the pattern of the file" } : new string[0]), ls);
                }
                if (text) { TextColor = d.Colour("Text colour", s.TextColor); Font = d.Choice("Font", InPlaceEditor.Families, Array.IndexOf(InPlaceEditor.Families, InPlaceEditor.FamilyFor(s.FontName))); Size = d.Number("Font size", s.FontSize, 2, 300, 1, 1); }
                if (!kinds.All(k => k == AnnotationKind.Redaction)) Opacity = d.Number("Opacity (%)", Math.Round(s.Opacity * 100), 5, 100, 0, 5);
            }
            public void Apply(PdfAnnotation a)
            {
                if (Color != null) a.Color = Color.Color; if (Fill != null) a.FillColor = Fill.Value; if (Width != null) a.BorderWidth = (float)Width.Value; if (Opacity != null) a.Opacity = (float)Opacity.Value / 100;
                if (Icon != null && Icon.SelectedIndex < icons.Length) a.IconName = icons[Icon.SelectedIndex];
                if (Line != null && Line.SelectedIndex < 3) a.Dash = Dashes(Line.SelectedIndex, a.BorderWidth);
                if (Overlay != null) { a.OverlayText = Overlay.Text.Trim().Length == 0 ? null : Overlay.Text.Replace("\r\n", "\n").Trim(); a.OverlayRepeat = Repeat.Checked; a.TextColor = TextColor.Color; a.FontSize = (float)Size.Value; return; }
                if (TextColor != null) { a.TextColor = TextColor.Color; a.FontName = (string)Font.SelectedItem; a.FontSize = (float)Size.Value; }
            }
            public void Apply(ToolStyle s) { var a = new PdfAnnotation { Kind = Overlay != null ? AnnotationKind.Redaction : AnnotationKind.Unknown }; s.ApplyTo(a); Apply(a); var n = ToolStyle.From(a); s.Color = n.Color; s.Fill = n.Fill; s.Width = n.Width; s.Opacity = n.Opacity; s.TextColor = n.TextColor; s.FontName = n.FontName; s.FontSize = n.FontSize; s.Dash = n.Dash; s.Icon = n.Icon; s.Overlay = n.Overlay; s.OverlayRepeat = n.OverlayRepeat; }
        }

        public static void Properties(IAppHost host, IPdfDocument doc, List<PdfAnnotation> items)
        {
            var first = items[0]; bool one = items.Count == 1;
            using (var d = new FormDialog(host, one ? Kit.Describe(first.Kind) + " properties" : items.Count + " comments", "Save"))
            {
                var f = new StyleFields(d, ToolStyle.From(first), items.Select(i => i.Kind).ToList());
                TextBox author = null, text = null, subject = null; CheckBox def = null;
                if (first.Kind != AnnotationKind.Redaction) author = d.Field("Author", first.Author);
                // Asked until a name was chosen, but only for comments made here.
                CheckBox mine = author != null && host.Settings.Get("author") == null && first.Author == host.Settings.UserName ? d.Tick("Use this author name for all my new comments", true) : null;
                if (one && first.Kind != AnnotationKind.Redaction) { subject = d.Field("Subject", first.Subject); text = d.Field("Text", first.Contents, 4); }
                if (one && first.Modified.HasValue) d.Note("Last changed " + first.Modified.Value.ToString("g"));
                if (first.Kind != AnnotationKind.Stamp) def = d.Tick("Use this look for new comments of this type", false);
                if (!d.Run()) return; if (mine != null && mine.Checked && author.Text.Trim().Length > 0 && author.Text.Trim() != host.Settings.UserName) host.Settings.UserName = author.Text.Trim();
                using (doc.BeginEdit("Change properties"))
                    foreach (var i in items)
                    {
                        var c = Geo.Copy(i); f.Apply(c); if (author != null && (one || author.Modified)) c.Author = author.Text.Trim(); if (subject != null) c.Subject = subject.Text.Trim(); if (text != null) c.Contents = text.Text.Replace("\r\n", "\n"); c.Modified = DateTime.Now; doc.Annotations.Update(c);
                        if (def != null && def.Checked) { var s = ToolStyle.Load(host.Settings, ToolStyle.KeyFor(i.Kind)); f.Apply(s); s.Save(host.Settings, ToolStyle.KeyFor(i.Kind)); }
                    }
            }
        }

        /// <summary>Look of the next object made with the active tool, or with a tool chosen from a list.</summary>
        public static void RedactionLook(IAppHost host)
        {
            using (var d = new FormDialog(host, "Look of new redaction marks", "Save"))
            {
                var key = ToolStyle.KeyFor(AnnotationKind.Redaction); var s = ToolStyle.Load(host.Settings, key); var f = new StyleFields(d, s, new[] { AnnotationKind.Redaction }); d.Note("Marks that exist already are changed with Properties in their context menu.");
                if (!d.Run()) return; f.Apply(s); s.Save(host.Settings, key);
            }
        }
        public static void ToolDefaults(IAppHost host)
        {
            var kinds = new[] { AnnotationKind.Highlight, AnnotationKind.Underline, AnnotationKind.StrikeOut, AnnotationKind.Squiggly, AnnotationKind.Note, AnnotationKind.FreeText, AnnotationKind.Callout, AnnotationKind.Ink, AnnotationKind.Rectangle, AnnotationKind.Ellipse, AnnotationKind.Line, AnnotationKind.Arrow, AnnotationKind.Polygon, AnnotationKind.PolyLine };
            var name = host.View.Tool?.Name; int i = Array.FindIndex(kinds, k => Kit.Describe(k) == name);
            if (i < 0)
                using (var p = new FormDialog(host, "Tool properties", "Next")) { var c = p.Choice("Tool", kinds.Select(Kit.Describe)); p.Note("Nothing is selected. Choose the tool whose default look you want to change."); if (!p.Run()) return; i = c.SelectedIndex; }
            using (var d = new FormDialog(host, Kit.Describe(kinds[i]) + " – look for new comments", "Save"))
            {
                var key = ToolStyle.KeyFor(kinds[i]); var s = ToolStyle.Load(host.Settings, key); var f = new StyleFields(d, s, new[] { kinds[i] }); if (!d.Run()) return; f.Apply(s); s.Save(host.Settings, key);
            }
        }

        public static IViewerTool Stamp(IAppHost host)
        {
            using (var d = new FormDialog(host, "Stamp", "Place stamp"))
            {
                var image = host.Settings.Get("stamp.image"); var names = StampLibrary.Names.Concat(new[] { "Own text…", "Picture from file…" }).ToArray();
                var kind = d.Choice("Stamp", names, Math.Max(0, Array.IndexOf(names, host.Settings.Get("stamp.last") ?? "Approved"))); var own = d.Field("Own text", host.Settings.Get("stamp.text") ?? "");
                var file = d.Custom("Picture", new PathBox(Kit.ImageFilter, image, PathKind.Open)); var who = d.Tick("Add name and date", host.Settings.Get("stamp.date", "0") == "1");
                var prev = d.Custom(null, new PictureBox { Height = 90, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White, AccessibleName = "Stamp preview" });
                bool IsOwn() => kind.SelectedIndex == names.Length - 2; bool IsPic() => kind.SelectedIndex == names.Length - 1;
                string Word() => IsOwn() ? own.Text.Trim() : (string)kind.SelectedItem;
                string Second() => who.Checked ? (string.IsNullOrEmpty(host.Settings.UserName) ? "" : host.Settings.UserName + "   ") + DateTime.Now.ToString("g") : null;
                Bitmap Make(int h) { if (!IsPic()) return StampLibrary.Draw(Word(), Second(), StampLibrary.ColorFor(Word()), h); return ImageUtil.Load(file.Path, 1600); }
                d.Check(() => IsOwn() && own.Text.Trim().Length == 0 ? "Type the text for the stamp." : IsPic() && !File.Exists(file.Path) ? "Choose a picture file." : null);
                d.Edited += () =>
                {
                    own.Enabled = IsOwn(); file.Enabled = IsPic(); who.Enabled = !IsPic(); var old = prev.Image; prev.Image = null; old?.Dispose();
                    try { if ((!IsOwn() || own.Text.Trim().Length > 0) && (!IsPic() || File.Exists(file.Path))) prev.Image = Make(180); } catch (Exception) { /* not a readable picture; reported on OK */ }
                };
                if (!d.Run()) return null;
                host.Settings.Set("stamp.last", (string)kind.SelectedItem); host.Settings.Set("stamp.text", own.Text); host.Settings.Set("stamp.date", who.Checked ? "1" : "0"); if (IsPic()) host.Settings.Set("stamp.image", file.Path);
                var bmp = Make(320); float ht = IsPic() ? Math.Min(150f, bmp.Height * 0.5f) : 42; var size = new SizeF(ht * bmp.Width / bmp.Height, ht);
                return new PlaceTool("Stamp", new PdfAnnotation { Kind = AnnotationKind.Stamp, Image = bmp, StampName = IsPic() ? null : Word(), Contents = IsPic() ? null : Word() + (Second() == null ? "" : " – " + Second()), Bounds = new RectangleF(PointF.Empty, size) }, size);
            }
        }
    }

    internal static class ImageUtil
    {
        /// <summary>Loads without keeping the file open, applies the camera orientation and limits the size.</summary>
        public static Bitmap Load(string path, int max = 4000)
        {
            Image src;
            try { src = Image.FromStream(new MemoryStream(File.ReadAllBytes(path))); } catch (ArgumentException) { throw new PdfException("\"" + Path.GetFileName(path) + "\" is not a picture this app can read."); }
            using (src)
            {
                if (src.PropertyIdList.Contains(0x112)) switch (src.GetPropertyItem(0x112).Value[0]) { case 3: src.RotateFlip(RotateFlipType.Rotate180FlipNone); break; case 6: src.RotateFlip(RotateFlipType.Rotate90FlipNone); break; case 8: src.RotateFlip(RotateFlipType.Rotate270FlipNone); break; }
                float k = Math.Min(1f, max / (float)Math.Max(src.Width, src.Height)); var b = new Bitmap(Math.Max(1, (int)(src.Width * k)), Math.Max(1, (int)(src.Height * k)), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(b)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height)); }
                return b;
            }
        }
        /// <summary>Turns light paper transparent and trims the empty border. Used for photographed signatures.</summary>
        public static unsafe Bitmap RemoveBackground(Bitmap src, int threshold)
        {
            var b = src.Clone(new Rectangle(0, 0, src.Width, src.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb); int l = b.Width, t = b.Height, r = -1, m = -1;
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadWrite, b.PixelFormat);
            for (int y = 0; y < b.Height; y++)
            {
                byte* p = (byte*)d.Scan0 + y * d.Stride;
                for (int x = 0; x < b.Width; x++, p += 4)
                {
                    int lum = (p[0] * 29 + p[1] * 150 + p[2] * 77) >> 8, soft = 40, a = lum >= threshold ? 0 : lum <= threshold - soft ? 255 : (threshold - lum) * 255 / soft;
                    p[3] = (byte)(p[3] * a / 255); if (p[3] > 40) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); m = Math.Max(m, y); }
                }
            }
            b.UnlockBits(d); if (r < 0) { b.Dispose(); return null; }
            var box = Rectangle.Intersect(Rectangle.FromLTRB(l - 4, t - 4, r + 5, m + 5), new Rectangle(0, 0, b.Width, b.Height)); using (b) return b.Clone(box, b.PixelFormat);
        }
    }
}
