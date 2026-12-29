using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Leafline.App.Dialogs;
using Leafline.Core;

namespace Leafline.App.Tools
{
    internal static class SecurityOps
    {
        public static void Protect(IAppHost h)
        {
            var doc = h.Document;
            if (!doc.IsOwnerUnlocked) { Kit.Info(h, "Password and permissions", "This document is protected. Open it with its owner (permissions) password to change the protection."); return; }
            if (!RedactOps.ConfirmMarks(h, doc, "Saving") || !Kit.ConfirmRewrite(h, "Setting a password")) return;
            using (var d = new FormDialog(h, "Password and permissions", "Save as…"))
            {
                var u = d.Field("Password to open", "", 1, true); var u2 = d.Field("Repeat password to open", "", 1, true);
                var o = d.Field("Permissions password", "", 1, true); var o2 = d.Field("Repeat permissions password", "", 1, true);
                var hint = d.Note(" "); hint.Name = "PasswordStrength"; d.Edited += () => hint.Text = Strength(u.Text.Length > 0 ? u.Text : o.Text);
                d.Note("The permissions password lets you change these settings later. Everyone else gets the rights below.");
                var print = d.Choice("Printing", new[] { "Allowed", "Low resolution only", "Not allowed" });
                var change = d.Choice("Changes", new[] { "Anything", "Comments, form filling and signing", "Form filling and signing", "Only page order, insert and rotate", "Nothing" });
                var copy = d.Tick("Allow copying text and pictures", true); var acc = d.Tick("Allow text access for screen readers", true);
                var enc = d.Choice("Encryption", new[] { "AES 256-bit (recommended)", "AES 128-bit (for old readers)" });
                PdfPermissions Perm()
                {
                    var p = PdfPermissions.None;
                    if (print.SelectedIndex < 2) p |= PdfPermissions.Print; if (print.SelectedIndex == 0) p |= PdfPermissions.PrintHighQuality;
                    if (copy.Checked) p |= PdfPermissions.Copy; if (acc.Checked) p |= PdfPermissions.Accessibility;
                    switch (change.SelectedIndex)
                    {
                        case 0: p |= PdfPermissions.Modify | PdfPermissions.Annotate | PdfPermissions.FillForms | PdfPermissions.Assemble; break;
                        case 1: p |= PdfPermissions.Annotate | PdfPermissions.FillForms; break;
                        case 2: p |= PdfPermissions.FillForms; break;
                        case 3: p |= PdfPermissions.Assemble; break;
                    }
                    return p;
                }
                d.Check(() => u.Text.Length == 0 && o.Text.Length == 0 ? "Enter a password to open, a permissions password, or both."
                    : u.Text != u2.Text ? "The two passwords to open are not the same." : o.Text != o2.Text ? "The two permissions passwords are not the same."
                    : Perm() != PdfPermissions.All && o.Text.Length == 0 ? "Restrictions need a permissions password." : u.Text.Length > 0 && u.Text == o.Text ? "Use two different passwords." : null);
                d.Note("A forgotten password cannot be recovered. Restrictions rely on the reading app to respect them; only the password to open really locks the file.");
                if (!d.Run()) return;
                var path = Kit.AskSave(h, "Save protected document", Kit.PdfFilter, Path.GetFileName(doc.FilePath) ?? "Untitled.pdf"); if (path == null) return;
                var sec = new PdfSecurity { UserPassword = u.Text.Length == 0 ? null : u.Text, OwnerPassword = o.Text.Length == 0 ? null : o.Text, Permissions = Perm(), Aes256 = enc.SelectedIndex == 0 };
                if (h.RunWithProgress("Saving protected document", (p, ct) => doc.Save(path, new PdfSaveOptions { Security = sec }))) { h.RefreshCommands(); h.SetStatus("Protected document saved."); }
            }
        }

        /// <summary>Rough guidance from length and variety; never a promise.</summary>
        internal static string Strength(string p)
        {
            if (p.Length == 0) return "Use at least 12 characters, or several unrelated words.";
            int set = (p.Any(char.IsLower) ? 26 : 0) + (p.Any(char.IsUpper) ? 26 : 0) + (p.Any(char.IsDigit) ? 10 : 0) + (p.Any(c => !char.IsLetterOrDigit(c)) ? 30 : 0); double bits = Math.Min(p.Length, p.Distinct().Count() * 2) * Math.Log(Math.Max(2, set), 2);
            return "Password strength: " + (p.Length < 8 || bits < 45 ? "weak. Make it longer." : bits < 70 ? "medium. More characters make it stronger." : "good.");
        }
        public static void Remove(IAppHost h)
        {
            var doc = h.Document; IPdfDocument owner = null; if (!RedactOps.ConfirmMarks(h, doc, "Saving") || !Kit.ConfirmRewrite(h, "Removing the protection")) return;
            try
            {
                if (!doc.IsOwnerUnlocked)
                {
                    string msg = "Removing the protection needs the owner (permissions) password.";
                    while (owner == null)
                        using (var d = new FormDialog(h, "Remove security", "Continue"))
                        {
                            d.Note(msg); var p = d.Field("Owner password", "", 1, true); d.Check(() => p.Text.Length == 0 ? "Enter the password." : null); if (!d.Run()) return;
                            try { owner = PdfEngine.Open(doc.FilePath, p.Text); if (!owner.IsOwnerUnlocked) { owner.Dispose(); owner = null; } } catch (PdfOpenException e) when (e.Error == PdfOpenError.WrongPassword) { }
                            msg = "That is not the owner password.";
                        }
                    if (doc.IsModified && !Kit.Confirm(h, "Remove security", "Unsaved changes are not included in the unprotected copy. Continue?")) return;
                }
                else if (!Kit.Confirm(h, "Remove security", "The new file can be opened, copied and changed by anyone, without a password. Continue?")) return;
                var path = Kit.AskSave(h, "Save without protection", Kit.PdfFilter, Kit.BaseName(doc) + "_unprotected.pdf"); if (path == null) return;
                if (owner != null) Kit.RequireOtherFile(path, doc);
                var src = owner ?? doc; var o = new PdfSaveOptions { RemoveSecurity = true };
                bool same = doc.FilePath != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(doc.FilePath), StringComparison.OrdinalIgnoreCase);
                if (!h.RunWithProgress("Removing security", (p, ct) => { if (same) src.Save(path, o); else src.SaveCopy(path, o, p, ct); })) return;
                if (same) { h.RefreshCommands(); h.SetStatus("Security removed."); } else h.OpenFile(path);
            }
            finally { owner?.Dispose(); }
        }

        public static void Sanitize(IAppHost h)
        {
            var doc = h.Document; if (!RedactOps.ConfirmMarks(h, doc, "Saving a clean copy") || !Kit.ConfirmRewrite(h, "Removing hidden information")) return; int att = doc.Attachments.Get().Count, layers = doc.GetLayers().Count(l => !l.Visible), com = 0; var m = doc.GetMetadata();
            if (!h.RunWithProgress("Looking for hidden information", (p, ct) =>
            {
                for (int i = 0; i < doc.PageCount; i++) { ct.ThrowIfCancellationRequested(); com += doc.Annotations.GetPage(i).Count(a => a.Kind != AnnotationKind.Link); p.Report(i / (double)doc.PageCount); }
            })) return;
            int Count(IEnumerable<PdfBookmark> l) => l.Sum(b => 1 + Count(b.Children)); int marks = Count(doc.Outline.Get()); string N(int n) => n == 0 ? " – none found" : " – " + n + " found";
            bool props = m != null && new[] { m.Title, m.Author, m.Subject, m.Keywords, m.Creator }.Any(x => !string.IsNullOrEmpty(x)); var o = new PdfSaveOptions { Sanitize = true };
            using (var d = new FormDialog(h, "Remove hidden information", "Save clean copy…"))
            {
                d.Note("Always removed from the clean copy:\n" + string.Join("\n", new[]
                {
                    "Document properties: title, author, dates, program names" + (props ? " – found" : ""), "Attachments" + N(att), "Comments, drawings, stamps and marks" + N(com), "Hidden layers with their content" + N(layers),
                    "Scripts and automatic actions", "Contents of form fields that no page shows", "Page thumbnails and private data of other programs"
                }.Select(x => "   •  " + x)));
                d.Note("Choose what else to remove:"); var bm = d.Tick("Bookmarks" + N(marks), true); var ht = d.Tick("Hidden text", true); var alt = d.Tick("Alternative text and tooltips for screen readers", true);
                d.Note("Hidden text includes the text layer of scanned pages (text recognition). Without it, scans can no longer be searched or copied. Clear this box to keep it.");
                d.Note("Links and visible form fields stay. Text behind pictures or outside a cropped area is not removed; use redaction for that. The open document does not change.");
                if (!d.Run()) return; o.KeepBookmarks = !bm.Checked; o.KeepHiddenText = !ht.Checked; o.KeepAltText = !alt.Checked;
            }
            var path = Kit.AskSave(h, "Save clean copy", Kit.PdfFilter, Kit.BaseName(doc) + "_clean.pdf"); if (path == null) return;
            Kit.RequireOtherFile(path, doc);
            if (h.RunWithProgress("Removing hidden information", (p, ct) => doc.SaveCopy(path, o, p, ct))) h.OpenFile(path);
        }
    }

    internal static class RedactOps
    {
        private static List<PdfAnnotation> Marks(IPdfDocument doc, CancellationToken ct = default)
        {
            var r = new List<PdfAnnotation>();
            for (int i = 0; i < doc.PageCount; i++) { ct.ThrowIfCancellationRequested(); r.AddRange(AnnotationCache.Get(doc, i).Where(a => a.Kind == AnnotationKind.Redaction)); }
            return r;
        }
        /// <summary>Marked is not removed: says so before the content leaves the program. Asks again only when the number of marks changed.</summary>
        public static bool ConfirmMarks(IAppHost h, IPdfDocument doc, string action, ref int accepted)
        {
            if (doc == null) return true;
            List<PdfAnnotation> m = null; if (!h.RunWithProgress("Looking for redaction marks", (p, ct) => m = Marks(doc, ct))) return false;
            if (m.Count == 0 || m.Count == accepted) return true; int pages = m.Select(a => a.Page).Distinct().Count();
            if (!Kit.Confirm(h, "Redactions not applied", m.Count + (m.Count == 1 ? " redaction mark on " : " redaction marks on ") + pages + (pages == 1 ? " page has" : " pages have") + " not been applied. The marked text and pictures are still in the document and can be read by anyone who gets it.\n\nTo remove them, cancel and choose Tools > Redact > Apply Redactions.\n\n" + action + " anyway?")) return false;
            accepted = m.Count; return true;
        }
        public static bool ConfirmMarks(IAppHost h, IPdfDocument doc, string action) { int n = 0; return ConfirmMarks(h, doc, action, ref n); }
        private static PdfAnnotation Mark(IAppHost h, int page, RectangleF[] q) => MarkupActions.Build(h, AnnotationKind.Redaction, page, q, "");
        public static void Pages(IAppHost h)
        {
            var doc = h.Document;
            using (var d = new FormDialog(h, "Mark whole pages", "Mark"))
            {
                var p = d.Pages(doc, h.View, "Selected pages"); if (!d.Run()) return;
                using (doc.BeginEdit("Mark pages for redaction")) foreach (var i in p.GetSet()) doc.Annotations.Add(Mark(h, i, new[] { new RectangleF(PointF.Empty, doc.GetPageSize(i)) }));
            }
        }
        /// <summary>Puts the selected mark (or the marks of the current page) at the same place on other pages.</summary>
        public static void Repeat(IAppHost h)
        {
            var doc = h.Document; var marks = AnnotationSelection.For(h.View).Items.Where(a => a.Kind == AnnotationKind.Redaction).ToList();
            if (marks.Count == 0) marks = AnnotationCache.Get(doc, h.View.CurrentPage).Where(a => a.Kind == AnnotationKind.Redaction).ToList();
            if (marks.Count == 0) { Kit.Info(h, "Repeat mark", "Select a redaction mark, or go to the page that has it."); return; }
            using (var d = new FormDialog(h, "Repeat mark on pages", "Repeat"))
            {
                d.Note((marks.Count == 1 ? "The mark" : "The " + marks.Count + " marks") + " on page " + (marks[0].Page + 1) + " will be placed at the same position on these pages. Existing marks stay."); var p = d.Pages(doc, h.View); if (!d.Run()) return;
                var set = p.GetSet(); List<int> done = null; if (!h.RunWithProgress("Repeating marks", (pr, ct) => done = Repeat(doc, marks, set, ct))) return;
                if (done.Count == 0) { h.SetStatus("These pages already have the mark, or are too small for it."); return; } Marked(h, done.Count, done);
            }
        }
        /// <summary>Returns the page of every mark that was added.</summary>
        internal static List<int> Repeat(IPdfDocument doc, List<PdfAnnotation> marks, int[] pages, CancellationToken ct = default)
        {
            var done = new List<int>(); bool Same(RectangleF a, RectangleF b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Width - b.Width) + Math.Abs(a.Height - b.Height) < 0.5f;
            using (doc.BeginEdit("Repeat redaction mark"))
                foreach (var p in pages)
                {
                    ct.ThrowIfCancellationRequested(); var there = doc.Annotations.GetPage(p).Where(a => a.Kind == AnnotationKind.Redaction).ToList(); var page = new RectangleF(PointF.Empty, doc.GetPageSize(p));
                    foreach (var m in marks)
                    {
                        if (p == m.Page) continue; var q = (m.Quads ?? new[] { m.Bounds }).Select(r => RectangleF.Intersect(r, page)).Where(r => r.Width > 1 && r.Height > 1).ToArray(); if (q.Length == 0) continue;
                        var box = q.Aggregate(RectangleF.Union); if (there.Any(a => Same((a.Quads ?? new[] { a.Bounds }).Aggregate(RectangleF.Union), box))) continue;
                        var c = Geo.Copy(m); c.Id = null; c.Page = p; c.Quads = q; c.Bounds = box; c.Locked = false; doc.Annotations.Add(c); done.Add(p);
                    }
                }
            return done;
        }
        public static void Clear(IAppHost h)
        {
            var doc = h.Document; List<PdfAnnotation> m = null; if (!h.RunWithProgress("Looking for marks", (p, ct) => m = Marks(doc, ct))) return;
            if (m.Count == 0) { h.SetStatus("There are no redaction marks."); return; }
            using (doc.BeginEdit("Clear redaction marks")) foreach (var a in m) doc.Annotations.Delete(a.Id);
        }

        internal static readonly KeyValuePair<string, string>[] Patterns =
        {
            new KeyValuePair<string, string>("Words or phrases (one per line)", null),
            new KeyValuePair<string, string>("E-mail addresses", @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}"),
            new KeyValuePair<string, string>("Phone numbers", @"(?<![\w.])(?:(?:\+?\d{1,3}[\s.\-]?)?\(\d{1,5}\)[\s.\-]?\d{2,7}(?:[\s.\-]\d{2,4}){0,4}|\+\d{1,3}[\s.\-]?\d{2,4}(?:[\s.\-]?\d{2,4}){1,4}|\d{2,4}(?:[\s.\-]\d{2,4}){2,4})(?!\w)"),
            new KeyValuePair<string, string>("Payment card numbers", @"(?<!\d)(?:\d[ \-]?){12,18}\d(?!\d)"),
            new KeyValuePair<string, string>("Dates", @"(?<!\d)(?:\d{1,2}[./\-]\d{1,2}[./\-](?:\d{4}|\d{2})|\d{4}-\d{2}-\d{2})(?!\d)")
        };
        internal static bool Luhn(string s)
        {
            int sum = 0, n = 0;
            for (int i = s.Length - 1; i >= 0; i--) { if (!char.IsDigit(s[i])) continue; int v = s[i] - '0'; if (n++ % 2 == 1) { v *= 2; if (v > 9) v -= 9; } sum += v; }
            return n >= 13 && sum % 10 == 0;
        }
        internal static List<SearchHit> Find(IPdfDocument doc, int kind, string words, bool whole, bool matchCase, IProgress<double> p, CancellationToken ct)
        {
            var hits = new List<SearchHit>();
            if (kind == 0)
            {
                var list = words.Split('\n').Select(w => w.Trim()).Where(w => w.Length > 0).Distinct().ToList();
                for (int i = 0; i < list.Count; i++) { hits.AddRange(doc.Text.Search(list[i], new SearchOptions { WholeWord = whole, MatchCase = matchCase }, 0, ct)); p?.Report((i + 1.0) / list.Count); }
                return hits.OrderBy(x => x.Page).ThenBy(x => x.CharIndex).ToList();
            }
            var rx = new Regex(Patterns[kind].Value, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(20));
            for (int i = 0; i < doc.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested(); var t = doc.Text.GetText(i) ?? "";
                foreach (Match m in rx.Matches(t))
                {
                    if (kind == 3 && !Luhn(m.Value)) continue;
                    int a = Math.Max(0, m.Index - 20), b = Math.Min(t.Length, m.Index + m.Length + 20);
                    hits.Add(new SearchHit { Page = i, CharIndex = m.Index, Length = m.Length, Rects = doc.Text.GetRects(i, m.Index, m.Length), Context = t.Substring(a, b - a) });
                }
                p?.Report((i + 1.0) / doc.PageCount);
            }
            return hits;
        }
        /// <summary>What was searched for in a document; looked up again after the redactions were applied.</summary>
        private static readonly ConditionalWeakTable<IPdfDocument, HashSet<string>> Searched = new ConditionalWeakTable<IPdfDocument, HashSet<string>>();
        internal static void Remember(IPdfDocument doc, IEnumerable<string> words) => Searched.GetOrCreateValue(doc).UnionWith(words.Select(w => CommentsPane.OneLine(w, 1000)).Where(w => w.Length > 0));
        internal static string PagesText(IEnumerable<int> pages) { var p = pages.Distinct().OrderBy(x => x).ToArray(); return (p.Length == 1 ? "page " : "pages ") + Kit.FormatPages(p); }

        public static void Search(IAppHost h)
        {
            var doc = h.Document; int kind; string words; bool whole, mc;
            using (var d = new FormDialog(h, "Search and mark for redaction", "Search"))
            {
                var k = d.Choice("Look for", Patterns.Select(p => p.Key)); var w = d.Field("Words", "", 5); var wh = d.Tick("Whole words only", true); var c = d.Tick("Match upper and lower case", false);
                d.Edited += () => w.Enabled = wh.Enabled = c.Enabled = k.SelectedIndex == 0; d.Check(() => k.SelectedIndex == 0 && w.Text.Trim().Length == 0 ? "Type at least one word." : null);
                if (!d.Run()) return; kind = k.SelectedIndex; words = w.Text; whole = wh.Checked; mc = c.Checked;
            }
            List<SearchHit> hits = null; if (!h.RunWithProgress("Searching", (p, ct) => hits = Find(doc, kind, words, whole, mc, p, ct))) return;
            if (hits.Count == 0) { Kit.Info(h, "Search and mark", "Nothing was found. Scanned pages can only be searched after text recognition."); return; }
            using (var d = new FormDialog(h, hits.Count + (hits.Count == 1 ? " result" : " results"), "Mark checked"))
            {
                var l = d.Custom(null, new CheckedListBox { Height = 260, MinimumSize = new Size(480, 260), CheckOnClick = true, IntegralHeight = false, AccessibleName = "Results" });
                foreach (var x in hits) l.Items.Add("Page " + (x.Page + 1) + ":  " + CommentsPane.OneLine(x.Context, 90), true);
                d.Note("Marking does not remove anything yet. You check the marks first, then choose Apply Redactions."); if (!d.Run() || l.CheckedIndices.Count == 0) return;
                using (doc.BeginEdit("Mark search results")) foreach (int i in l.CheckedIndices) if (hits[i].Rects != null && hits[i].Rects.Length > 0) doc.Annotations.Add(Mark(h, hits[i].Page, hits[i].Rects));
                var chosen = l.CheckedIndices.Cast<int>().Select(i => hits[i]).Where(x => x.Rects != null && x.Rects.Length > 0).ToList(); if (chosen.Count == 0) { Kit.Info(h, "Search and mark", "The position of these results on the page is not known, so nothing was marked. Mark the area by hand."); return; }
                Remember(doc, kind == 0 ? words.Split('\n') : chosen.Select(x => doc.Text.GetText(x.Page).Substring(x.CharIndex, x.Length))); h.View.GoTo(chosen[0].Page); Marked(h, chosen.Count, chosen.Select(x => x.Page));
            }
        }
        private static void Marked(IAppHost h, int count, IEnumerable<int> pages)
        {
            var text = count + (count == 1 ? " place" : " places") + " marked on " + PagesText(pages) + "."; h.SetStatus(text);
            Kit.Info(h, "Check the marks", text + " Nothing has been removed yet.\n\nGo through these pages and check that every mark covers what should disappear, and nothing else. Then choose Tools > Redact > Apply Redactions.");
        }
        public static void Apply(IAppHost h)
        {
            var doc = h.Document; List<PdfAnnotation> m = null; if (!h.RunWithProgress("Looking for marks", (p, ct) => m = Marks(doc, ct))) return;
            if (m.Count == 0) { Kit.Info(h, "Apply redactions", "Nothing is marked. Use Mark Text, Mark Area or Search and Mark first."); return; }
            if (!Kit.ConfirmRewrite(h, "Applying redactions")) return; int pc = m.Select(a => a.Page).Distinct().Count();
            using (var d = new FormDialog(h, "Apply redactions", "Apply and save as…"))
            {
                d.Note("This permanently removes everything under " + m.Count + (m.Count == 1 ? " mark" : " marks") + " on " + pc + (pc == 1 ? " page" : " pages") + " (" + Kit.FormatPages(m.Select(a => a.Page).Distinct().OrderBy(x => x).ToArray()) + "). It cannot be undone. Check the marks before you continue.");
                d.Note("The result is saved as a new file, so your original stays as it is on disk. Bookmark titles, document properties and comments that repeat the removed text (four letters or more) are cleaned too. Attachments, and the same words on other places of the pages, are not changed: look through the new file before you share it.");
                if (!d.Run()) return;
            }
            var path = Kit.AskSave(h, "Save redacted document", Kit.PdfFilter, Kit.BaseName(doc) + "_redacted.pdf"); if (path == null) return;
            Kit.RequireOtherFile(path, doc);
            Searched.TryGetValue(doc, out var words); IReadOnlyList<SearchHit> left = null; int[] pictures = null;
            bool done = h.RunWithProgress("Applying redactions", (p, ct) => { doc.Annotations.ApplyRedactions(); pictures = doc.Annotations.LastRasterizedPages; doc.Save(path); if (words != null) left = doc.Annotations.FindRemaining(words); });
            h.RefreshCommands(); if (!done) return; Searched.Remove(doc);
            var pic = pictures == null || pictures.Length == 0 ? "" : "\n\nTo remove the content safely, " + PagesText(pictures) + (pictures.Length == 1 ? " was turned into a picture. Its text" : " were turned into pictures. Their text") + " can no longer be selected or searched.";
            if (left == null || left.Count == 0)
            {
                h.SetStatus("Redactions applied. Saved as " + Path.GetFileName(path));
                if (words != null || pic != "") Kit.Info(h, "Redactions applied", "Saved as " + Path.GetFileName(path) + "." + (words == null ? "" : "\n\nThe words you searched for were not found in the new file again. Text inside pictures and attachments cannot be checked, so look through the file before you share it.") + pic);
                return;
            }
            var onPages = left.Where(x => x.Rects != null && x.Rects.Length > 0).ToList(); int other = left.Count - onPages.Count; Remember(doc, words);
            var msg = "The marked content was removed and the file was saved as " + Path.GetFileName(path) + ", but words you searched for are STILL IN IT. Do not share it yet.\n\n" +
                (onPages.Count == 0 ? "" : onPages.Count + (onPages.Count == 1 ? " place on " : " places on ") + PagesText(onPages.Select(x => x.Page)) + ".\n") + (other == 0 ? "" : other + (other == 1 ? " place" : " places") + " that cannot be marked on a page:\n" + string.Join("\n", left.Where(x => !onPages.Contains(x)).Select(x => "   • " + (x.Page >= 0 ? "page " + (x.Page + 1) + ", " : "") + CommentsPane.OneLine(x.Context, 70)).Distinct().Take(6)) + (other > 6 ? "\n   • …" : "") + "\n") + pic;
            h.SetStatus("Searched words are still in the file.");
            if (onPages.Count == 0) { Kit.Info(h, "Words still in the file", msg + "\nUse Tools > Protect > Remove Hidden Information on this file."); return; }
            if (!Kit.Confirm(h, "Words still in the file", msg + "\nMark these places now?")) return;
            using (doc.BeginEdit("Mark remaining words")) foreach (var x in onPages) doc.Annotations.Add(Mark(h, x.Page, x.Rects));
            h.View.GoTo(onPages[0].Page); Marked(h, onPages.Count, onPages.Select(x => x.Page));
        }
    }
}
