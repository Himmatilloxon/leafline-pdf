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
    public sealed class PagesModule : IFeatureModule
    {
        private const string M = "Tools/Organize Pages"; private const PdfPermissions P = PdfPermissions.Assemble; private const Keys CS = Keys.Control | Keys.Shift;
        private static AppCommand C(string id, string text, int order, string icon, Action<IAppHost, int[], IWin32Window> act, bool bar = false, Keys key = Keys.None, PdfPermissions p = P) =>
            Kit.Cmd(id, text, M, order, icon, h => act(h, h.View.SelectedPages, h.Window), p, toolbar: bar ? "pages" : null, shortcut: key);
        public IEnumerable<AppCommand> GetCommands()
        {
            yield return Kit.Cmd("pages.organize", "&Organize Pages…", M, 100, "organize", h => { using (var f = new OrganizeDialog(h)) f.ShowDialog(h.Window); }, P, "See all pages; move, rotate, delete, insert and extract", "pages");
            yield return C("pages.rotateleft", "Rotate &Left", 200, "rotateleft", (h, s, w) => h.Document.Pages.Rotate(s, 270), true);
            yield return C("pages.rotateright", "Rotate &Right", 201, "rotateright", (h, s, w) => h.Document.Pages.Rotate(s, 90), true);
            yield return C("pages.rotate", "Ro&tate Pages…", 202, "rotateright", PageOps.Rotate, false, CS | Keys.R);
            yield return C("pages.insertblank", "Insert &Blank Page…", 300, "insertpage", PageOps.InsertBlank, true);
            yield return C("pages.insertfile", "&Insert from File…", 301, "insert", PageOps.InsertFile, true, CS | Keys.I);
            yield return C("pages.replace", "Re&place Pages…", 302, "replace", PageOps.Replace);
            yield return C("pages.duplicate", "D&uplicate", 303, "duplicate", (h, s, w) => h.Document.Pages.Duplicate(s));
            yield return C("pages.move", "&Move Pages…", 304, "pages", PageOps.Move);
            yield return C("pages.delete", "&Delete Pages…", 400, "deletepage", PageOps.Delete, true, CS | Keys.D);
            yield return C("pages.extract", "&Extract Pages…", 500, "extract", PageOps.Extract, true, Keys.None, PdfPermissions.Copy);
            yield return C("pages.split", "&Split Document…", 501, "split", PageOps.Split, false, Keys.None, PdfPermissions.Copy);
            yield return C("pages.labels", "Page &Numbers in Viewer…", 600, "labels", PageOps.Labels);
        }
    }

    /// <summary>Page operations shared by the menu commands and the Organize Pages window. <c>sel</c> is the current selection.</summary>
    internal static class PageOps
    {
        private static string Range(IPdfDocument doc, int[] sel) => sel.Length == doc.PageCount ? "All pages" : Kit.FormatPages(sel);

        public static void Rotate(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; using (var d = new FormDialog(h, "Rotate pages", "Rotate"))
            {
                var dir = d.Choice("Direction", new[] { "Right 90°", "Left 90°", "180°" }); var pages = d.Pages(doc, h.View, Range(doc, sel)); var which = d.Choice("Only", new[] { "Every page in the range", "Odd pages", "Even pages", "Portrait pages", "Landscape pages" });
                int[] Get() => pages.GetSet().Where(p => { var s = doc.GetPageSize(p); switch (which.SelectedIndex) { case 1: return p % 2 == 0; case 2: return p % 2 == 1; case 3: return s.Height >= s.Width; case 4: return s.Width > s.Height; default: return true; } }).ToArray();
                d.Check(() => Get().Length == 0 ? "No page in this range matches." : null); if (d.Run(owner)) doc.Pages.Rotate(Get(), dir.SelectedIndex == 0 ? 90 : dir.SelectedIndex == 1 ? 270 : 180);
            }
        }
        private sealed class Where { public ComboBox Side; public NumericUpDown Page; public int Index => (int)Page.Value - (Side.SelectedIndex == 0 ? 1 : 0); }
        private static Where Place(FormDialog d, IPdfDocument doc, int[] sel)
        {
            int at = sel.Length > 0 ? sel.Max() + 1 : 1; return new Where { Side = d.Choice("Where", new[] { "Before page", "After page" }, 1), Page = d.Number("Page", at, 1, doc.PageCount) };
        }
        private static readonly string[] SizeNames = { "Same as this page", "A4", "A4 landscape", "Letter", "Letter landscape", "A3", "A5", "Legal" };
        private static readonly SizeF[] Sizes = { SizeF.Empty, new SizeF(595.28f, 841.89f), new SizeF(841.89f, 595.28f), new SizeF(612, 792), new SizeF(792, 612), new SizeF(841.89f, 1190.55f), new SizeF(419.53f, 595.28f), new SizeF(612, 1008) };
        public static ComboBox SizeField(FormDialog d, bool same) => d.Choice("Page size", same ? SizeNames : SizeNames.Skip(1), 0);
        public static SizeF SizeOf(ComboBox c, SizeF same) { int i = Array.IndexOf(SizeNames, (string)c.SelectedItem); return i <= 0 ? same : Sizes[i]; }

        public static void InsertBlank(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; using (var d = new FormDialog(h, "Insert blank page", "Insert")) { var w = Place(d, doc, sel); var size = SizeField(d, true); var n = d.Number("Number of pages", 1, 1, 500); if (d.Run(owner)) doc.Pages.InsertBlank(w.Index, SizeOf(size, doc.GetPageSize((int)w.Page.Value - 1)), (int)n.Value); }
        }

        /// <summary>Opens a second file to learn its page count; asks for the password when needed. Null when cancelled.</summary>
        internal static OpenedFile Probe(IAppHost h, string path, IWin32Window owner, string password = null)
        {
            while (true)
                try
                {
                    using (var x = PdfEngine.Open(path, password))
                    {
                        if (!x.IsOwnerUnlocked && (x.Permissions & (PdfPermissions.Copy | PdfPermissions.Assemble)) == 0) throw new PdfException("\"" + Path.GetFileName(path) + "\" does not allow its pages to be copied. Open it with its owner (permissions) password.");
                        return new OpenedFile { Path = path, Password = password, Pages = x.PageCount, Signed = x.HasSignatures };
                    }
                }
                catch (PdfOpenException e) when (e.Error == PdfOpenError.PasswordRequired || e.Error == PdfOpenError.WrongPassword)
                {
                    using (var d = new FormDialog(h, "Password needed", "Open")) { d.Note((password == null ? "" : "That password is not correct. ") + "\"" + Path.GetFileName(path) + "\" is protected."); var p = d.Field("Password", "", 1, true); if (!d.Run(owner)) return null; password = p.Text; }
                }
        }
        internal sealed class OpenedFile { public string Path, Password; public int Pages; public bool Signed; }
        internal static bool IsImage(string path) => new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" }.Contains(Path.GetExtension(path).ToLowerInvariant());

        public static void InsertFile(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; var f = Kit.AskOpen(h, "Insert pages from file", "PDF and images|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|" + Kit.PdfFilter, false, owner); if (f == null) return; string temp = null;
            try
            {
                if (IsImage(f[0])) { temp = Path.Combine(Path.GetTempPath(), "leafline-" + Guid.NewGuid().ToString("N") + ".pdf"); using (var img = PdfEngine.CreateFromImages(f)) img.SaveCopy(temp); }
                var src = Probe(h, temp ?? f[0], owner); if (src == null) return;
                using (var d = new FormDialog(h, "Insert from " + CommentsPane.OneLine(Path.GetFileName(f[0]), 40), "Insert"))
                {
                    var pages = d.Custom("Pages to insert", new PagesBox(src.Pages, 0, null, "All pages")); d.Check(() => pages.Error); var w = Place(d, doc, sel); if (!d.Run(owner)) return; var list = pages.Get(); int at = w.Index;
                    h.RunWithProgress("Inserting pages", (p, ct) => doc.Pages.InsertFromFile(src.Path, src.Password, list, at));
                }
            }
            finally { if (temp != null) try { File.Delete(temp); } catch (IOException) { } }
        }
        public static void Replace(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; var f = Kit.AskOpen(h, "Replace pages with pages from", Kit.PdfFilter, false, owner); if (f == null) return; var src = Probe(h, f[0], owner); if (src == null) return;
            using (var d = new FormDialog(h, "Replace pages", "Replace"))
            {
                var pages = d.Pages(doc, h.View, Range(doc, sel), "Replace these pages"); var from = d.Custom("With pages", new PagesBox(src.Pages, 0, null, sel.Length <= src.Pages ? (sel.Length == 1 ? "1" : "1-" + sel.Length) : "All pages")); d.Note("New pages come from " + Path.GetFileName(f[0]) + ".");
                d.Check(() => from.Error); d.Check(() => { int a = pages.GetSet().Length, b = from.Get().Length; return a == b ? null : "Choose the same number of pages on both sides (now " + a + " and " + b + ")."; }); if (!d.Run(owner)) return;
                var x = pages.GetSet(); var y = from.Get(); h.RunWithProgress("Replacing pages", (p, ct) => doc.Pages.ReplaceFromFile(x, src.Path, src.Password, y));
            }
        }
        public static void Move(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; using (var d = new FormDialog(h, "Move pages", "Move")) { var pages = d.Pages(doc, h.View, Range(doc, sel)); var w = Place(d, doc, new[] { doc.PageCount - 1 }); if (d.Run(owner)) doc.Pages.Move(pages.GetSet(), w.Index); }
        }
        public static void Delete(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; using (var d = new FormDialog(h, "Delete pages", "Delete"))
            {
                var pages = d.Pages(doc, h.View, Range(doc, sel)); var n = d.Note(" "); d.Edited += () => { try { int c = pages.GetSet().Length; n.Text = c + (c == 1 ? " page" : " pages") + " of " + doc.PageCount + " will be deleted."; } catch (FormatException) { n.Text = " "; } };
                d.Check(() => pages.GetSet().Length >= doc.PageCount ? "At least one page must stay in the document." : null); if (d.Run(owner)) doc.Pages.Delete(pages.GetSet());
            }
        }
        public static void Extract(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; if (!RedactOps.ConfirmMarks(h, doc, "Extracting pages")) return; bool canDelete = (doc.Permissions & PdfPermissions.Assemble) != 0; using (var d = new FormDialog(h, "Extract pages", "Extract"))
            {
                var pages = d.Pages(doc, h.View, Range(doc, sel)); var each = d.Tick("Save each page as its own file", false); var del = d.Tick("Delete the pages from this document afterwards", false); del.Enabled = canDelete; var open = d.Tick("Open the new file", true); d.Edited += () => open.Enabled = !each.Checked;
                d.Check(() => del.Checked && pages.GetSet().Length >= doc.PageCount ? "At least one page must stay in the document. Do not delete all pages." : null); if (!d.Run(owner)) return; var p = pages.Get(); var name = Kit.BaseName(doc);
                if (each.Checked)
                {
                    string dir; using (var f = new FolderBrowserDialog { Description = "Folder for the new files", SelectedPath = doc.FilePath == null ? "" : Path.GetDirectoryName(doc.FilePath) }) { if (f.ShowDialog(owner) != DialogResult.OK) return; dir = f.SelectedPath; }
                    var files = p.Distinct().ToDictionary(i => i, i => Path.Combine(dir, name + "_page " + (i + 1) + ".pdf")); int exist = files.Values.Count(File.Exists); if (exist > 0 && !Kit.Confirm(h, "Extract pages", exist + (exist == 1 ? " file already exists" : " files already exist") + " in that folder. Replace?", owner)) return;
                    if (!h.RunWithProgress("Extracting pages", (pr, ct) => { int n = 0; foreach (var kv in files) { ct.ThrowIfCancellationRequested(); doc.Pages.Extract(new[] { kv.Key }, kv.Value); pr.Report(++n / (double)files.Count); } })) return; h.SetStatus(files.Count + " files saved.");
                }
                else
                {
                    var path = Kit.AskSave(h, "Extract pages", Kit.PdfFilter, name + "_pages " + Kit.FormatPages(p).Replace(", ", "+") + ".pdf", owner); if (path == null) return; Kit.RequireOtherFile(path, doc); if (!h.RunWithProgress("Extracting pages", (pr, ct) => doc.Pages.Extract(p, path))) return; if (open.Checked && !del.Checked) h.OpenFile(path);
                }
                if (del.Checked && del.Enabled) doc.Pages.Delete(pages.GetSet());
            }
        }
        public static void Split(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; if (!RedactOps.ConfirmMarks(h, doc, "Splitting")) return; using (var d = new FormDialog(h, "Split document", "Split"))
            {
                var mode = d.Choice("Split by", new[] { "Number of pages", "File size", "Top-level bookmarks", "Page ranges" }); var n = d.Number("Pages per file", 1, 1, Math.Max(1, doc.PageCount)); var mb = d.Number("Largest file (MB)", 5, 0.05, 2000, 2); var ranges = d.Field("Ranges (one file each)", "1-" + Math.Max(1, doc.PageCount / 2) + "; " + Math.Min(doc.PageCount, doc.PageCount / 2 + 1) + "-");
                var dir = d.FileField("Folder", null, doc.FilePath == null ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : Path.GetDirectoryName(doc.FilePath), PathKind.Folder); var name = d.Field("File name starts with", Kit.BaseName(doc)); d.Edited += () => { n.Enabled = mode.SelectedIndex == 0; mb.Enabled = mode.SelectedIndex == 1; ranges.Enabled = mode.SelectedIndex == 3; };
                List<int[]> Ranges() => ranges.Text.Split(';').Where(x => x.Trim().Length > 0).Select(x => PageRange.Parse(x, doc.PageCount)).ToList(); d.Check(() => mode.SelectedIndex == 3 && Ranges().Count == 0 ? "Enter ranges separated by semicolons, for example 1-3; 4-8." : mode.SelectedIndex == 2 && doc.Outline.Get().Count == 0 ? "This document has no bookmarks." : null); d.Check(() => name.Text.Trim().Length == 0 || name.Text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "Enter a valid file name." : null);
                if (!d.Run(owner)) return; var o = new SplitOptions { Mode = (SplitMode)mode.SelectedIndex, PagesPerFile = (int)n.Value, MaxBytes = (long)(mb.Value * 1024 * 1024) }; if (o.Mode == SplitMode.Ranges) o.Ranges = Ranges(); string[] files = null; var folder = dir.Path; var bn = name.Text.Trim();
                if (h.RunWithProgress("Splitting document", (p, ct) => files = doc.Pages.Split(o, folder, bn, p, ct))) Kit.Info(h, "Split document", files.Length + (files.Length == 1 ? " file was" : " files were") + " saved in\n" + folder + Oversize(files, o), owner);
            }
        }
        private static string Oversize(string[] files, SplitOptions o) { if (o.Mode != SplitMode.FileSize) return ""; int n = files.Count(f => new FileInfo(f).Length > o.MaxBytes); return n == 0 ? "" : "\n\n" + n + (n == 1 ? " file is" : " files are") + " larger than the limit because a single page is already too big."; }
        public static void Labels(IAppHost h, int[] sel, IWin32Window owner)
        {
            var doc = h.Document; using (var d = new FormDialog(h, "Page numbers in viewer", "Apply"))
            {
                d.Note("Changes the numbers shown in the page box and thumbnails. Nothing is printed on the page; use Header and Footer for that."); var from = d.Number("Starting at page", sel.Length > 0 ? sel.Min() + 1 : 1, 1, doc.PageCount); var st = d.Choice("Style", new[] { "No number", "1, 2, 3", "I, II, III", "i, ii, iii", "A, B, C", "a, b, c" }, 1); var pre = d.Field("Text before number", ""); var start = d.Number("First number", 1, 1, 100000);
                if (d.Run(owner)) doc.Pages.SetLabels((int)from.Value - 1, (PageLabelStyle)st.SelectedIndex, pre.Text, (int)start.Value);
            }
        }
    }
}
