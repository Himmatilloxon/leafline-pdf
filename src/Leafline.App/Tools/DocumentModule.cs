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
    public sealed class DocumentModule : IFeatureModule
    {
        private const string Create = "File/Create", Export = "File/Export", Protect = "Tools/Protect", Redact = "Tools/Redact", Doc = "Tools/Document";
        private const PdfPermissions Copy = PdfPermissions.Copy, Mod = PdfPermissions.Modify;
        public IEnumerable<AppCommand> GetCommands()
        {
            yield return Kit.Cmd("create.blank", "&Blank Document…", Create, 200, "new", DocOps.NewBlank, needsDocument: false);
            yield return Kit.Cmd("create.images", "From &Images…", Create, 201, "addimage", DocOps.FromImages, needsDocument: false);
            yield return Kit.Cmd("create.clipboard", "From &Clipboard", Create, 202, "paste", DocOps.FromClipboard, needsDocument: false);
            yield return Kit.Cmd("create.text", "From &Text File…", Create, 203, "text", DocOps.FromTextFile, needsDocument: false);
            yield return Kit.Cmd("doc.combine", "Co&mbine Files…", Create, 300, "combine", h => CombineDialog.Show(h), needsDocument: false, tip: "Join PDF files and images into one PDF", toolbar: "pages");

            yield return Kit.Cmd("export.images", "&Images…", Export, 600, "image", DocOps.ExportImages, Copy);
            yield return Kit.Cmd("export.text", "&Text…", Export, 601, "text", DocOps.ExportText, Copy);
            yield return Kit.Cmd("export.word", "&Word Document…", Export, 602, "file", DocOps.ExportWord, Copy);
            yield return Kit.Cmd("export.extractimages", "&Pictures Inside the Document…", Export, 603, "image", DocOps.ExtractImages, Copy);

            yield return Kit.Cmd("doc.reduce", "&Reduce File Size…", Doc, 100, "compress", DocOps.Reduce);
            yield return Kit.Cmd("doc.compare", "&Compare Documents…", Doc, 101, "compare", CompareWindow.Start, Copy);
            yield return Kit.Cmd("doc.ocr", "Recognise &Text (OCR)…", Doc, 200, "selecttext", Ocr.Run, Copy, tip: "Make scanned pages searchable");

            yield return Kit.Cmd("protect.set", "&Password and Permissions…", Protect, 100, "lock", SecurityOps.Protect);
            yield return Kit.Cmd("protect.remove", "&Remove Security…", Protect, 101, "unlock", SecurityOps.Remove, enabled: h => h.Document?.IsEncrypted == true);
            yield return Kit.Cmd("protect.sanitize", "Remove &Hidden Information…", Protect, 200, "sanitize", SecurityOps.Sanitize, Mod, rewrites: true);

            yield return Kit.Cmd("redact.text", "Mark &Text", Redact, 100, "redact", h => MarkupActions.Run(h, AnnotationKind.Redaction), Mod, "Mark text for removal",
                isChecked: h => h.View?.Tool is MarkupTool t && t.Name == Kit.Describe(AnnotationKind.Redaction));
            yield return CommentModule.Tool("redact.area", "Mark &Area", Redact, 101, "marquee", h => new ShapeTool(AnnotationKind.Redaction), Mod);
            yield return Kit.Cmd("redact.pages", "Mark Whole &Pages…", Redact, 102, "marquee", RedactOps.Pages, Mod);
            yield return Kit.Cmd("redact.search", "&Search and Mark…", Redact, 103, "search", RedactOps.Search, Mod);
            yield return Kit.Cmd("redact.repeat", "&Repeat Mark on Pages…", Redact, 104, "copy", RedactOps.Repeat, Mod);
            yield return Kit.Cmd("redact.look", "Redaction Colour and &Overlay Text…", Redact, 150, null, Dialogs.CommentDialogs.RedactionLook, Mod);
            yield return Kit.Cmd("redact.clear", "&Clear All Marks", Redact, 200, null, RedactOps.Clear, Mod);
            yield return Kit.Cmd("redact.apply", "App&ly Redactions…", Redact, 300, "check", RedactOps.Apply, Mod, rewrites: true);
        }
    }

    internal static class DocOps
    {
        public static void NewBlank(IAppHost h)
        {
            using (var d = new FormDialog(h, "New blank document", "Create"))
            {
                var s = PageOps.SizeField(d, false); var n = d.Number("Number of pages", 1, 1, 1000);
                if (d.Run()) h.OpenDocument(PdfEngine.CreateBlank(PageOps.SizeOf(s, new SizeF(595.28f, 841.89f)), (int)n.Value), "Untitled");
            }
        }
        public static void FromImages(IAppHost h)
        {
            var f = Kit.AskOpen(h, "Create PDF from images", Kit.ImageFilter, true); if (f == null) return;
            IPdfDocument doc = null;
            if (h.RunWithProgress("Creating PDF", (p, ct) => doc = PdfEngine.CreateFromImages(f))) h.OpenDocument(doc, f.Length == 1 ? Path.GetFileNameWithoutExtension(f[0]) : "Images");
            else doc?.Dispose();
        }
        public static void FromClipboard(IAppHost h)
        {
            if (Clipboard.ContainsFileDropList())
            {
                var f = Clipboard.GetFileDropList().Cast<string>().Where(PageOps.IsImage).ToList();
                if (f.Count > 0) { h.OpenDocument(PdfEngine.CreateFromImages(f), "Clipboard"); return; }
            }
            if (Clipboard.ContainsImage())
            {
                var temp = Path.Combine(Path.GetTempPath(), "leafline-" + Guid.NewGuid().ToString("N") + ".png");
                try { using (var i = Clipboard.GetImage()) i.Save(temp, System.Drawing.Imaging.ImageFormat.Png); h.OpenDocument(PdfEngine.CreateFromImages(new[] { temp }), "Clipboard"); }
                finally { try { File.Delete(temp); } catch (IOException) { } }
                return;
            }
            var text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
            if (text.Trim().Length == 0) { Kit.Info(h, "Create PDF from clipboard", "The clipboard has no picture or text. Copy something first."); return; }
            h.OpenDocument(FromText(text, "Arial", 11), "Clipboard");
        }
        public static void FromTextFile(IAppHost h)
        {
            var f = Kit.AskOpen(h, "Create PDF from text file", "Text files (*.txt;*.log;*.md;*.csv)|*.txt;*.log;*.md;*.csv|All files (*.*)|*.*"); if (f == null) return;
            if (new FileInfo(f[0]).Length > 20 * 1024 * 1024) throw new PdfException("This text file is too large (limit 20 MB).");
            string text;
            using (var r = new StreamReader(f[0], new System.Text.UTF8Encoding(false, true), true))
                try { text = r.ReadToEnd(); } catch (System.Text.DecoderFallbackException) { text = File.ReadAllText(f[0], System.Text.Encoding.Default); }
            using (var d = new FormDialog(h, "Create PDF from text", "Create"))
            {
                var font = d.Choice("Font", InPlaceEditor.Families, Math.Max(0, Array.IndexOf(InPlaceEditor.Families, "Arial"))); var size = d.Number("Font size", 11, 4, 72, 1);
                if (!d.Run()) return;
                IPdfDocument doc = null; var fn = (string)font.SelectedItem; float fs = (float)size.Value;
                if (h.RunWithProgress("Creating PDF", (p, ct) => doc = FromText(text, fn, fs))) h.OpenDocument(doc, Path.GetFileNameWithoutExtension(f[0])); else doc?.Dispose();
            }
        }
        internal static IPdfDocument FromText(string text, string font, float size)
        {
            var page = new SizeF(595.28f, 841.89f); const float margin = 56; var lines = new List<string>(); float width = page.Width - 2 * margin, lh = size * 1.2f;
            using (var b = new Bitmap(1, 1)) using (var g = Graphics.FromImage(b)) using (var f = new Font(font, size, GraphicsUnit.Pixel))
            using (var fmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap })
            {
                float W(string s) => g.MeasureString(s, f, 1000000, fmt).Width * 1.01f;
                foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\f", "\n").Replace("\t", "    ").Split('\n'))
                {
                    var rest = raw.TrimEnd(); if (rest.Length == 0) { lines.Add(""); continue; }
                    while (rest.Length > 0)
                    {
                        if (rest.Length < 5000 && W(rest) <= width) { lines.Add(rest); break; }
                        int lo = 1, hi = Math.Min(rest.Length, 2000);
                        while (lo < hi) { int mid = (lo + hi + 1) / 2; if (W(rest.Substring(0, mid)) <= width) lo = mid; else hi = mid - 1; }
                        int cut = rest.LastIndexOf(' ', Math.Min(lo, rest.Length - 1)); if (cut <= 0) cut = lo;
                        lines.Add(rest.Substring(0, cut).TrimEnd()); rest = rest.Substring(cut).TrimStart();
                    }
                }
            }
            int per = Math.Max(1, (int)((page.Height - 2 * margin) / lh)), pages = Math.Max(1, (lines.Count + per - 1) / per);
            var doc = PdfEngine.CreateBlank(page, pages);
            for (int p = 0; p < pages; p++) // one call per page, so that each page needs only one embedded font
            {
                var part = string.Join("\n", lines.Skip(p * per).Take(per)); if (part.Trim().Length > 0) doc.Content.AddText(p, new RectangleF(margin, margin, width + size, page.Height - 2 * margin), part, font, size, Color.Black);
            }
            return doc;
        }

        private static string Folder(IPdfDocument d) => d.FilePath == null ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : Path.GetDirectoryName(d.FilePath);

        public static void ExportImages(IAppHost h)
        {
            var doc = h.Document; if (!RedactOps.ConfirmMarks(h, doc, "Exporting")) return;
            using (var d = new FormDialog(h, "Export pages as images", "Export"))
            {
                var pages = d.Pages(doc, h.View); var fmt = d.Choice("Format", new[] { "PNG (sharp text)", "JPEG (small photos)", "TIFF" }); var dpi = d.Number("Resolution (dpi)", 150, 20, 1200, 0, 50);
                var dir = d.FileField("Folder", null, Folder(doc), PathKind.Folder); var name = d.Field("File name starts with", Kit.BaseName(doc)); var info = d.Note(" ");
                d.Check(() => name.Text.Trim().Length == 0 || name.Text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "Enter a valid file name." : null);
                d.Edited += () =>
                {
                    try { var pg = pages.Get(); var s = doc.GetPageSize(pg[0]); info.Text = pg.Length + (pg.Length == 1 ? " page" : " pages") + ". First image: " + Math.Round(s.Width * (double)dpi.Value / 72) + " × " + Math.Round(s.Height * (double)dpi.Value / 72) + " pixels"; }
                    catch (FormatException) { info.Text = " "; }
                };
                if (!d.Run()) return;
                var p = pages.GetSet(); var f = (ImageExportFormat)fmt.SelectedIndex; int r = (int)dpi.Value; var folder = dir.Path; var bn = name.Text.Trim();
                if (h.RunWithProgress("Exporting images", (pr, ct) => PdfEngine.ExportImages(doc, p, folder, bn, f, r, pr, ct))) h.SetStatus(p.Length + (p.Length == 1 ? " image" : " images") + " saved in " + folder);
            }
        }
        public static void ExportText(IAppHost h) => ToFile(h, "Export text", "Text file (*.txt)|*.txt", ".txt", (doc, p, path, pr, ct) => PdfEngine.ExportText(doc, p, path), null);
        public static void ExportWord(IAppHost h) => ToFile(h, "Export to Word", "Word document (*.docx)|*.docx", ".docx", (doc, p, path, pr, ct) => PdfEngine.ExportDocx(doc, p, path, pr, ct),
            "Paragraphs and pictures are kept. Complex layouts, tables and columns will look different in Word.");
        private static void ToFile(IAppHost h, string title, string filter, string ext, Action<IPdfDocument, int[], string, IProgress<double>, System.Threading.CancellationToken> act, string note)
        {
            var doc = h.Document; if (!RedactOps.ConfirmMarks(h, doc, "Exporting")) return;
            using (var d = new FormDialog(h, title, "Export"))
            {
                var pages = d.Pages(doc, h.View); if (note != null) d.Note(note); if (!d.Run()) return;
                var p = pages.GetSet();
                if (!p.Any(i => doc.Text.GetCharCount(i) > 0))
                {
                    Kit.Info(h, title, "These pages have no text; they are probably scans. Use Tools > Document > Recognise Text first."); if (ext == ".txt") return;
                }
                var path = Kit.AskSave(h, title, filter, Kit.BaseName(doc) + ext);
                if (path != null && h.RunWithProgress(title, (pr, ct) => act(doc, p, path, pr, ct))) h.SetStatus("Saved " + path);
            }
        }
        public static void ExtractImages(IAppHost h)
        {
            var doc = h.Document; if (!RedactOps.ConfirmMarks(h, doc, "Saving pictures")) return;
            using (var d = new FormDialog(h, "Save pictures inside the document", "Save"))
            {
                var pages = d.Pages(doc, h.View); var min = d.Number("Skip pictures smaller than (pixels)", 16, 1, 5000); var dir = d.FileField("Folder", null, Folder(doc), PathKind.Folder);
                d.Note("Each picture is saved as PNG in its original resolution."); if (!d.Run()) return;
                var p = pages.GetSet(); int n = 0, m = (int)min.Value; var folder = dir.Path; var name = Kit.BaseName(doc);
                if (h.RunWithProgress("Saving pictures", (pr, ct) =>
                {
                    for (int i = 0; i < p.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested(); int k = 0;
                        foreach (var b in doc.Content.ExtractImages(p[i])) using (b)
                                if (b.Width >= m && b.Height >= m) { b.Save(Free(Path.Combine(folder, name + "_p" + (p[i] + 1) + "_" + ++k), ".png"), System.Drawing.Imaging.ImageFormat.Png); n++; }
                        pr.Report((i + 1.0) / p.Length);
                    }
                })) Kit.Info(h, "Save pictures", n == 0 ? "No pictures were found on these pages." : n + (n == 1 ? " picture" : " pictures") + " saved in\n" + folder);
            }
        }
        internal static string Free(string stem, string ext) { var s = stem + ext; for (int i = 2; File.Exists(s); i++) s = stem + " (" + i + ")" + ext; return s; }

        public static void Reduce(IAppHost h)
        {
            var doc = h.Document; if (!RedactOps.ConfirmMarks(h, doc, "Saving a smaller copy") || !Kit.ConfirmRewrite(h, "Reducing the size")) return;
            using (var d = new FormDialog(h, "Reduce file size", "Save as…"))
            {
                var preset = d.Choice("Quality", new[] { "Good for printing (220 dpi)", "Good for screen (150 dpi)", "Smallest (96 dpi)", "Custom" }, 1);
                var dpi = d.Number("Picture resolution (dpi)", 150, 36, 600); var q = d.Number("JPEG quality (%)", 75, 20, 95, 0, 5);
                if (doc.FilePath != null && File.Exists(doc.FilePath)) d.Note("Current size: " + Kit.FormatSize(new FileInfo(doc.FilePath).Length));
                d.Note("Pictures above this resolution are made smaller. Text stays sharp. The open document does not change.");
                preset.SelectedIndexChanged += (s, e) => { int i = preset.SelectedIndex; if (i < 3) { dpi.Value = new[] { 220, 150, 96 }[i]; q.Value = new[] { 85, 75, 55 }[i]; } };
                d.Edited += () => dpi.Enabled = q.Enabled = preset.SelectedIndex == 3; if (!d.Run()) return;
                var path = Kit.AskSave(h, "Save smaller copy", Kit.PdfFilter, Kit.BaseName(doc) + "_small.pdf"); if (path == null) return;
                Kit.RequireOtherFile(path, doc); var o = new PdfSaveOptions { ReduceSize = true, ImageDpi = (int)dpi.Value, JpegQuality = (int)q.Value };
                var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    if (!h.RunWithProgress("Reducing file size", (p, ct) => doc.SaveCopy(temp, o, p, ct))) return;
                    long now = new FileInfo(temp).Length, before = doc.FilePath != null && File.Exists(doc.FilePath) && !doc.IsModified ? new FileInfo(doc.FilePath).Length : 0;
                    if (before > 0 && now >= before) { Kit.Info(h, "Reduce file size", "This document is already compact (" + Kit.FormatSize(before) + "). No smaller copy could be made, so nothing was saved."); return; }
                    if (File.Exists(path)) File.Delete(path); File.Move(temp, path);
                    Kit.Info(h, "Reduce file size", (before > 0 ? "Before: " + Kit.FormatSize(before) + "\nAfter: " : "New size: ") + Kit.FormatSize(now) + "\n\nSaved as " + Path.GetFileName(path));
                }
                finally { try { File.Delete(temp); } catch (IOException) { } }
            }
        }
    }
}
