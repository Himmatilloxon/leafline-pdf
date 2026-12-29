using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        private void RequireAssemble(string action) => Require(PdfPermissions.Assemble | PdfPermissions.Modify, action);

        // ------------------------------------------------------------ page tree

        /// <summary>Stores a new page order. A nested tree is flattened the first time.</summary>
        private void SetPages(List<int> order)
        {
            var cat = Cos.Catalog; var root = Cos.Dict(cat, "Pages"); var kids = Cos.Array(root, "Kids");
            bool flat = kids != null && kids.Items.All(k => k is CosRef r && !((Cos.Resolve(r) as CosDict)?.Has("Kids") ?? true));
            if (!flat) { FlattenTree(order); return; }
            var rr = (CosRef)cat["Pages"];
            foreach (var n in order)
            {
                var p = (CosDict)Cos.Resolve(new CosRef(n));
                if (p["Parent"] is CosRef pr && pr.Num == rr.Num) continue;
                p["Parent"] = rr; Cos.Touch(p);
            }
            root["Kids"] = new CosArray(order.Select(n => (object)new CosRef(n))); root["Count"] = (long)order.Count;
            Cos.Touch(root);
        }

        private List<int> SoundPages()
        {
            var l = Cos.WalkPages(out _);
            if (l.Count == 0) throw new PdfException("The document has no readable pages.");
            return l;
        }

        /// <summary>Labels stay with their sections when pages come and go.</summary>
        private void ShiftLabels(Func<int, int> newStart, int count)
        {
            var l = LabelRanges();
            if (l.Count == 0) return;
            var n = new SortedDictionary<int, LabelRange>();
            foreach (var x in l) { int s = newStart(x.Start); if (s < count) n[s] = new LabelRange { Start = s, Style = x.Style, Prefix = x.Prefix, First = x.First }; }
            WriteLabels(n.Values.ToList());
        }
        private void LabelsAfterInsert(int at, int n, int total) => ShiftLabels(s => s > at || s == at && at > 0 ? s + n : s, total);
        private void LabelsAfterDelete(HashSet<int> gone, int total) => ShiftLabels(s => s - gone.Count(g => g < s), total);

        void IPdfPages.Rotate(int[] pages, int delta)
        {
            RequireAssemble("rotating pages");
            pages = CheckPages(pages);
            if (delta % 90 != 0) throw new ArgumentException("Pages can only be turned in steps of 90 degrees.", nameof(delta));
            Edit("Rotate pages", Change(ChangeKind.Page, pages), () =>
            {
                foreach (var i in pages) { var p = NeedPage(i); p["Rotate"] = (long)(((Geometry(i).Rotation + delta) % 360 + 360) % 360); Cos.Touch(p); }
            });
        }

        void IPdfPages.Delete(int[] pages)
        {
            RequireAssemble("deleting pages");
            pages = CheckPages(pages);
            if (pages.Length >= PageCount) throw new PdfException("A document must keep at least one page.");
            Edit(pages.Length == 1 ? "Delete page" : "Delete pages", Change(ChangeKind.Structure), () =>
            {
                var all = SoundPages(); var gone = new HashSet<int>(pages); var nums = new HashSet<int>(pages.Select(p => all[p]));
                foreach (var p in pages) RemoveFields(AnnotDicts(p).Where(a => Cos.Name(a.Value, "Subtype") == "Widget").Select(a => a.Value).ToList(), false);
                StripStructureText(nums);
                var left = all.Where((n, i) => !gone.Contains(i)).ToList();
                LabelsAfterDelete(gone, left.Count);
                SetPages(left);
            });
        }

        /// <summary>Takes widgets out of the form. whole also removes the fields' other widgets and values.</summary>
        internal void RemoveFields(List<CosDict> widgets, bool whole)
        {
            if (widgets.Count == 0 || AcroForm == null) return;
            var gone = new HashSet<CosDict>(widgets);
            if (whole) foreach (var w in widgets) foreach (var k in WidgetsOf(FieldOf(w))) gone.Add(k);
            bool Prune(CosArray a, int depth)      // true when something was removed
            {
                if (a == null || depth > 40) return false;
                int n = a.Items.RemoveAll(x =>
                {
                    if (!(Cos.Resolve(x) is CosDict d)) return true;
                    if (gone.Contains(d)) return true;
                    var kids = Cos.Array(d, "Kids");
                    if (kids == null || !Prune(kids, depth + 1)) return false;
                    if (kids.Owner > 0) Cos.Touch(kids); Cos.Touch(d);
                    return kids.Count == 0;
                });
                return n > 0;
            }
            var form = AcroForm; var fields = Cos.Array(form, "Fields");
            if (Prune(fields, 0)) { if (fields.Owner > 0) Cos.Touch(fields); if (form.Owner > 0) Cos.Touch(form); else Cos.Touch(Cos.Catalog); }
            if (whole)
                for (int i = 0, n = AllPages().Count; i < n; i++)
                    if (AnnotDicts(i).Any(a => gone.Contains(a.Value))) OwnAnnots(NeedPage(i)).Items.RemoveAll(x => Cos.Resolve(x) is CosDict d && gone.Contains(d));
        }

        /// <summary>Removes replacement texts from structure elements that belong to the pages.</summary>
        internal void StripStructureText(HashSet<int> pageNums)
        {
            var root = Cos.Catalog["StructTreeRoot"] as CosRef;
            if (root == null) return;
            var seen = new HashSet<int>(); var stack = new Stack<StructNode>(); stack.Push(new StructNode { Value = root });
            void Strip(CosDict d) { foreach (var k in new[] { "ActualText", "Alt", "E", "T" }) if (d.Has(k)) { d[k] = null; Cos.Touch(d); } }
            while (stack.Count > 0 && seen.Count < 1000000)
            {
                var top = stack.Pop(); if (top.Value is CosRef r && !seen.Add(r.Num)) continue;
                var o = Cos.Resolve(top.Value);
                if (o is CosArray a) { foreach (var x in a.Items) if (x is CosRef || x is CosContainer) stack.Push(new StructNode { Value = x, Page = top.Page, Parent = top.Parent }); continue; }
                if (!(o is CosDict d)) continue;
                int page = d["Pg"] is CosRef pg ? pg.Num : top.Page; var me = new StructNode { Dict = d, Parent = top.Parent };
                if (pageNums.Contains(page)) for (var n = me; n != null; n = n.Parent) { if (n.Done) break; n.Done = true; Strip(n.Dict); }     // texts of the parents repeat those of the parts
                else if (page == 0) Strip(d);
                if (d["K"] != null) stack.Push(new StructNode { Value = d["K"], Page = page, Parent = me });
            }
        }
        private sealed class StructNode { public object Value; public int Page; public StructNode Parent; public CosDict Dict; public bool Done; }

        void IPdfPages.Move(int[] pages, int insertBefore)
        {
            RequireAssemble("moving pages");
            pages = CheckPages(pages);
            if (insertBefore < 0 || insertBefore > PageCount) throw new ArgumentOutOfRangeException(nameof(insertBefore));
            Edit(pages.Length == 1 ? "Move page" : "Move pages", Change(ChangeKind.Structure), () =>
            {
                var all = SoundPages(); var set = new HashSet<int>(pages);
                int at = insertBefore - pages.Count(p => p < insertBefore);
                var rest = all.Where((n, i) => !set.Contains(i)).ToList();
                var order = rest.Take(at).Concat(pages.Select(p => all[p])).Concat(rest.Skip(at)).ToList();
                if (order.SequenceEqual(all)) return;
                SetPages(order);
            });
        }

        void IPdfPages.Copy(int[] pages, int insertBefore)
        {
            RequireAssemble("copying pages");
            pages = CheckPages(pages).OrderBy(p => p).ToArray();
            if (insertBefore < 0 || insertBefore > PageCount) throw new ArgumentOutOfRangeException(nameof(insertBefore));
            Edit(pages.Length == 1 ? "Copy page" : "Copy pages", Change(ChangeKind.Structure), () =>
            {
                var order = SoundPages(); var all = order.ToList(); int at = insertBefore;
                foreach (var p in pages)
                {
                    var im = new CosImporter(Cos, Cos); var r = im.ReservePage(all[p]); AdoptFields(im.FillPage(all[p]), Cos, im);
                    order.Insert(at++, r.Num);
                }
                LabelsAfterInsert(insertBefore, pages.Length, order.Count); SetPages(order);
            });
        }
        int IPdfPages.InsertFrom(IPdfDocument source, int[] sourcePages, int insertBefore)
        {
            if (!(source is PdfDocument src)) throw new ArgumentException("This document cannot be read.", nameof(source));
            if (src == this) { ((IPdfPages)this).Copy(sourcePages, insertBefore); return sourcePages.Length; }
            RequireAssemble("inserting pages"); src.Require(PdfPermissions.Copy, "copying its pages");
            if (insertBefore < 0 || insertBefore > PageCount) throw new ArgumentOutOfRangeException(nameof(insertBefore));
            // The part is a document of its own, so the two documents are never locked together.
            sourcePages = src.CheckPages(sourcePages);
            using (var part = src.Part(sourcePages))
                Edit(sourcePages.Length == 1 ? "Insert page" : "Insert pages", Change(ChangeKind.Structure), () =>
                {
                    var order = SoundPages(); order.InsertRange(insertBefore, ImportPages(part, Enumerable.Range(0, sourcePages.Length).ToArray(), out _));
                    LabelsAfterInsert(insertBefore, sourcePages.Length, order.Count); SetPages(order);
                });
            return sourcePages.Length;
        }
        void IPdfPages.Duplicate(int[] pages)
        {
            RequireAssemble("duplicating pages");
            pages = CheckPages(pages).OrderBy(p => p).ToArray();
            Edit(pages.Length == 1 ? "Duplicate page" : "Duplicate pages", Change(ChangeKind.Structure), () =>
            {
                var order = SoundPages();
                foreach (var p in pages.Reverse())
                {
                    var im = new CosImporter(Cos, Cos); var r = im.ReservePage(order[p]);
                    var d = im.FillPage(order[p]);
                    AdoptFields(d, Cos, im);
                    order.Insert(p + 1, r.Num);
                    LabelsAfterInsert(p + 1, 1, order.Count); _labels = null;
                }
                SetPages(order);
            });
        }

        void IPdfPages.InsertBlank(int insertBefore, SizeF size, int count)
        {
            RequireAssemble("inserting pages");
            if (insertBefore < 0 || insertBefore > PageCount) throw new ArgumentOutOfRangeException(nameof(insertBefore));
            if (count < 1 || count > 10000) throw new ArgumentOutOfRangeException(nameof(count));
            if (!(size.Width >= 1 && size.Height >= 1 && size.Width <= 14400 && size.Height <= 14400)) throw new PdfException("Pages must be between 1 and 14400 points wide and high.");
            Edit(count == 1 ? "Insert page" : "Insert pages", Change(ChangeKind.Structure), () =>
            {
                var order = SoundPages();
                for (int i = 0; i < count; i++) order.Insert(insertBefore + i, NewPage(size).Num);
                LabelsAfterInsert(insertBefore, count, order.Count);
                SetPages(order);
            });
        }
        internal CosRef NewPage(SizeF size) => Cos.Add(new CosDict().SetName("Type", "Page").Set("MediaBox", CosArray.Of(0, 0, Math.Round(size.Width, 3), Math.Round(size.Height, 3))).Set("Resources", new CosDict())
            .Set("Rotate", 0L).Set("CropBox", CosArray.Of(0, 0, Math.Round(size.Width, 3), Math.Round(size.Height, 3))));

        void IPdfPages.Crop(int[] pages, RectangleF box)
        {
            Require(PdfPermissions.Modify, "cropping pages");
            pages = CheckPages(pages);
            Edit("Crop pages", Change(ChangeKind.Page, pages), () =>
            {
                foreach (var i in pages)
                {
                    var g = Geometry(i); var p = NeedPage(i);
                    // An empty box resets the page to its full size.
                    var b = box.IsEmpty ? g.Media : g.ToUserBox(box).Intersect(g.Media);
                    if (b.IsEmpty || b.W < 3 || b.H < 3) throw new PdfException("The crop area is outside page " + (i + 1) + " or too small.");
                    p["CropBox"] = b.ToCos(); Cos.Touch(p);
                }
            });
        }

        void IPdfPages.SetLabels(int fromPage, PageLabelStyle style, string prefix, int startNumber)
        {
            RequireAssemble("changing page numbers");
            CheckPage(fromPage);
            if (startNumber < 1) throw new PdfException("Page numbers start at 1 or higher.");
            Edit("Change page labels", Change(ChangeKind.Structure), () =>
            {
                var l = LabelRanges().Where(x => x.Start != fromPage).ToList();
                var names = new Dictionary<PageLabelStyle, string> { [PageLabelStyle.Decimal] = "D", [PageLabelStyle.UpperRoman] = "R", [PageLabelStyle.LowerRoman] = "r", [PageLabelStyle.UpperLetters] = "A", [PageLabelStyle.LowerLetters] = "a" };
                l.Add(new LabelRange { Start = fromPage, Style = names.TryGetValue(style, out var s) ? s : null, Prefix = prefix ?? "", First = startNumber });
                WriteLabels(l.OrderBy(x => x.Start).ToList());
            });
        }

        // ------------------------------------------------------------ importing

        /// <summary>Copies pages of another document. Returns their object numbers in order; must run inside an edit.</summary>
        internal List<int> ImportPages(PdfDocument src, IList<int> pages, out CosImporter first)
        {
            var result = new int[pages.Count]; first = null;
            var left = Enumerable.Range(0, pages.Count).ToList();
            while (left.Count > 0)
            {
                // A page listed twice needs a second, independent copy.
                var im = new CosImporter(src.Cos, Cos) { NamedDestination = src.NamedDestination }; var used = new HashSet<int>(); var now = new List<int>(); var later = new List<int>();
                foreach (var i in left) if (used.Add(pages[i])) now.Add(i); else later.Add(i);
                foreach (var i in now) { src.NeedPage(pages[i]); result[i] = im.ReservePage(src.PageNum(pages[i])).Num; }
                foreach (var i in now) AdoptFields(im.FillPage(src.PageNum(pages[i])), src.Cos, im);
                AdoptLayers(src, im);
                first = first ?? im; left = later;
            }
            return result.ToList();
        }

        /// <summary>Registers copied form fields, gives clashing names a suffix and annotations fresh ids.</summary>
        private void AdoptFields(CosDict page, CosDocument src, CosImporter im)
        {
            var annots = Cos.Array(page, "Annots");
            if (annots == null) return;
            for (int i = 0; i < annots.Items.Count; i++) if (annots.Items[i] is CosDict inline) annots.Items[i] = Cos.Add(inline);   // /Fields can only refer to objects of their own
            var onPage = new HashSet<CosDict>(annots.Items.Select(a => Cos.Resolve(a) as CosDict).Where(d => d != null));
            foreach (var d in onPage) { var id = Cos.Text(d, "NM"); if (id != null && (_idOwner.ContainsKey(id) || src == Cos)) d["NM"] = null; }
            var srcForm = src.Dict(src.Catalog, "AcroForm");
            foreach (var w in onPage.Where(d => Cos.Name(d, "Subtype") == "Widget"))
            {
                var top = w; int guard = 0;
                while (Cos.Dict(top, "Parent") is CosDict p && guard++ < 40) top = p;
                var form = AcroForm;
                if (form == null)
                {
                    var cat = Cos.Catalog; form = new CosDict().Set("Fields", new CosArray());
                    if (srcForm != null) { form["DA"] = src.Resolve(srcForm["DA"]); form["DR"] = im.Import(srcForm["DR"]); if (src.Bool(srcForm, "NeedAppearances")) form["NeedAppearances"] = true; }
                    cat["AcroForm"] = Cos.Add(form); Cos.Touch(cat);
                }
                else if (srcForm != null && src != Cos) MergeResources(form, srcForm, src, im);
                var fields = Cos.Array(form, "Fields");
                if (fields == null) form["Fields"] = fields = new CosArray();
                if (fields.Items.Any(x => ReferenceEquals(Cos.Resolve(x), top))) continue;
                PruneKids(top, im, src, 0);
                var name = Cos.Text(top, "T") ?? "Field"; var taken = new HashSet<string>(fields.Items.Select(x => Cos.Text(Cos.Resolve(x) as CosDict, "T")).Where(t => t != null));
                var unique = name; for (int i = 2; taken.Contains(unique); i++) unique = name + "_" + i;
                if (unique != name || !top.Has("T")) top.SetText("T", unique);
                if (srcForm != null && FieldAttr(top, "DA") == null) top["DA"] = src.Resolve(srcForm["DA"]);
                Cos.Touch(top);
                fields.Add(new CosRef(top.Owner));
                if (fields.Owner > 0) Cos.Touch(fields); if (form.Owner > 0) Cos.Touch(form); else Cos.Touch(Cos.Catalog);
            }
        }
        /// <summary>Drops widgets whose page was not copied.</summary>
        private void PruneKids(CosDict f, CosImporter im, CosDocument src, int depth)
        {
            var kids = Cos.Array(f, "Kids"); if (kids == null || depth > 40) return;
            kids.Items.RemoveAll(k => !(Cos.Resolve(k) is CosDict d) || Cos.Name(d, "Subtype") == "Widget" && !(d["P"] is CosRef));
            foreach (var k in kids.Items) PruneKids((CosDict)Cos.Resolve(k), im, src, depth + 1);
            Cos.Touch(f); if (kids.Owner > 0) Cos.Touch(kids);
        }
        private void MergeResources(CosDict form, CosDict srcForm, CosDocument src, CosImporter im)
        {
            var fonts = src.Dict(src.Dict(srcForm, "DR"), "Font"); if (fonts == null) return;
            var dr = Cos.Dict(form, "DR"); if (dr == null) { dr = new CosDict(); form["DR"] = dr; }
            var df = Cos.Dict(dr, "Font"); if (df == null) { df = new CosDict(); dr["Font"] = df; }
            foreach (var kv in fonts.Items) if (!df.Has(kv.Key)) { df[kv.Key] = im.Import(kv.Value); foreach (var c in new[] { df, dr, form }) if (c.Owner > 0) Cos.Touch(c); Cos.Touch(Cos.Catalog); }
        }
        /// <summary>Keeps hidden layers hidden.</summary>
        private void AdoptLayers(PdfDocument src, CosImporter im)
        {
            if (im.Layers.Count == 0) return;
            var state = src.ReadLayers().ToDictionary(l => int.Parse(l.Id), l => l.Visible);
            var cat = Cos.Catalog; var oc = Cos.Dict(cat, "OCProperties");
            if (oc == null) { oc = new CosDict().Set("OCGs", new CosArray()).Set("D", new CosDict()); cat["OCProperties"] = oc; }
            var all = Cos.Array(oc, "OCGs"); var cfg = Cos.Dict(oc, "D"); if (all == null || cfg == null) return;
            foreach (var l in im.Layers)
            {
                all.Add(l.Value);
                bool on = !state.TryGetValue(l.Key, out bool v) || v;
                var key = on ? "ON" : "OFF"; var a = Cos.Array(cfg, key); if (a == null) cfg[key] = a = new CosArray();
                a.Add(l.Value); if (a.Owner > 0) Cos.Touch(a);
            }
            im.Layers.Clear();
            foreach (var c in new CosContainer[] { all, cfg, oc }) if (c.Owner > 0) Cos.Touch(c);
            Cos.Touch(cat);
        }

        internal static PdfDocument OpenSource(string path, string password)
        {
            try
            {
                var d = Open(path, password);
                if ((d.Permissions & PdfPermissions.Copy) == 0) { d.Dispose(); throw new PdfException("\"" + Path.GetFileName(path) + "\" does not allow its pages to be copied without the permissions password."); }
                return d;
            }
            catch (PdfOpenException e) { throw new PdfOpenException(e.Error, Path.GetFileName(path) + ": " + e.Message, e); }
        }

        int IPdfPages.InsertFromFile(string path, string password, int[] sourcePages, int insertBefore)
        {
            RequireAssemble("inserting pages");
            if (insertBefore < 0 || insertBefore > PageCount) throw new ArgumentOutOfRangeException(nameof(insertBefore));
            using (var src = OpenSource(path, password))
            {
                sourcePages = src.CheckPages(sourcePages, false);
                Edit("Insert pages from file", Change(ChangeKind.Structure), () =>
                {
                    var order = SoundPages();
                    order.InsertRange(insertBefore, ImportPages(src, sourcePages, out _));
                    LabelsAfterInsert(insertBefore, sourcePages.Length, order.Count);
                    SetPages(order);
                });
                return sourcePages.Length;
            }
        }

        void IPdfPages.ReplaceFromFile(int[] pages, string path, string password, int[] sourcePages)
        {
            Require(PdfPermissions.Modify, "replacing pages");
            pages = CheckPages(pages);
            using (var src = OpenSource(path, password))
            {
                sourcePages = sourcePages == null || sourcePages.Length == 0 ? Enumerable.Range(0, Math.Min(pages.Length, src.PageCount)).ToArray() : src.CheckPages(sourcePages, false);
                if (sourcePages.Length != pages.Length) throw new PdfException("Choose as many source pages as pages to replace (" + pages.Length + ").");
                Edit("Replace pages", Change(ChangeKind.Page, pages), () =>
                {
                    var im = ImportPages(src, sourcePages, out _);
                    for (int i = 0; i < pages.Length; i++)
                    {
                        var d = NeedPage(pages[i]); var s = (CosDict)Cos.Resolve(new CosRef(im[i]));
                        // Comments, links and fields of the old page stay; only the content is exchanged.
                        foreach (var k in new[] { "Contents", "Resources", "MediaBox", "CropBox", "BleedBox", "TrimBox", "ArtBox", "Rotate", "Group", "UserUnit" }) d[k] = s[k];
                        if (d["CropBox"] == null) d["CropBox"] = d["MediaBox"];
                        if (d["Rotate"] == null) d["Rotate"] = 0L;
                        foreach (var k in new[] { "Thumb", "PieceInfo", "StructParents", "LastModified" }) d[k] = null;
                        Cos.Touch(d);
                    }
                }, Change(ChangeKind.Structure));
            }
        }

        // ------------------------------------------------------------ extracting

        /// <summary>New document with copies of some pages, the bookmarks that point to them and their labels.</summary>
        internal PdfDocument Part(IList<int> pages)
        {
            var d = PdfEngine.NewDocument(new SizeF(612, 792), 1);
            try
            {
                lock (_sync)
                {
                    CheckOpen();
                    d.Edit("", Change(ChangeKind.Structure), () => { d.SetPages(d.ImportPages(this, pages, out _)); d.CopyInfo(this); });
                    var to = new Dictionary<int, int>(); for (int i = pages.Count - 1; i >= 0; i--) to[pages[i]] = i;
                    var marks = Remap(((IPdfOutline)this).Get(), to, false);
                    if (marks.Count > 0) ((IPdfOutline)d).Set(marks);
                }
                d._protection = _protection; d._fileId = _fileId; d._forceFull = true;
                d._password = null; d._savePassword = _securityChanged ? _savePassword : _password; d._securityChanged = true;
                return d;
            }
            catch { d.Dispose(); throw; }
        }
        internal void CopyInfo(PdfDocument src)
        {
            var i = src.Cos.Dict(src.Cos.Trailer, "Info"); if (i == null) return;
            var n = new CosDict(); foreach (var k in new[] { "Title", "Author", "Subject", "Keywords", "Creator" }) if (src.Cos.Get(i, k) is CosString s) n[k] = s;
            Cos.Touch(Cos.Trailer); Cos.Trailer["Info"] = Cos.Add(n);
        }
        /// <summary>Bookmarks for a subset of pages. Entries without a surviving target are dropped unless they lead to one.</summary>
        internal static List<PdfBookmark> Remap(IReadOnlyList<PdfBookmark> l, IDictionary<int, int> to, bool keepWeb)
        {
            var r = new List<PdfBookmark>();
            foreach (var b in l)
            {
                var kids = Remap(b.Children, to, keepWeb); bool hit = to.TryGetValue(b.Page, out int p);
                if (!hit && kids.Count == 0 && !(keepWeb && b.Uri != null)) continue;
                r.Add(new PdfBookmark { Title = b.Title, Page = hit ? p : -1, Point = hit ? b.Point : null, View = hit ? b.View : null, Uri = b.Uri, Open = b.Open, Bold = b.Bold, Italic = b.Italic, Color = b.Color, Children = kids });
            }
            return r;
        }

        void IPdfPages.Extract(int[] pages, string outputPath)
        {
            Require(PdfPermissions.Copy, "extracting pages");
            pages = CheckPages(pages, false);
            using (var d = Part(pages)) d.SaveCopy(outputPath);
        }

        string[] IPdfPages.Split(SplitOptions o, string directory, string baseName, IProgress<double> progress, CancellationToken ct)
        {
            if (o == null) throw new ArgumentNullException(nameof(o));
            Require(PdfPermissions.Copy, "splitting the document");
            if (!Directory.Exists(directory)) throw new PdfException("The folder \"" + directory + "\" does not exist.");
            baseName = SafeName(string.IsNullOrWhiteSpace(baseName) ? "Part" : baseName);
            int count = PageCount; var parts = new List<int[]>(); var names = new List<string>();
            switch (o.Mode)
            {
                case SplitMode.PageCount:
                    if (o.PagesPerFile < 1) throw new PdfException("Enter how many pages each file should have.");
                    for (int i = 0; i < count; i += o.PagesPerFile) parts.Add(Enumerable.Range(i, Math.Min(o.PagesPerFile, count - i)).ToArray());
                    break;
                case SplitMode.Ranges:
                    if (o.Ranges == null || o.Ranges.Count == 0) throw new PdfException("Enter at least one page range.");
                    foreach (var r in o.Ranges) parts.Add(CheckPages(r, false));
                    break;
                case SplitMode.TopLevelBookmarks:
                    var marks = ((IPdfOutline)this).Get().Where(b => b.Page >= 0).GroupBy(b => b.Page).OrderBy(g => g.Key).Select(g => g.First()).ToList();
                    if (marks.Count == 0) throw new PdfException("The document has no bookmarks to split at.");
                    if (marks[0].Page > 0) { parts.Add(Enumerable.Range(0, marks[0].Page).ToArray()); names.Add(null); }
                    for (int i = 0; i < marks.Count; i++) { int e = i + 1 < marks.Count ? marks[i + 1].Page : count; parts.Add(Enumerable.Range(marks[i].Page, e - marks[i].Page).ToArray()); names.Add(marks[i].Title); }
                    break;
                case SplitMode.FileSize:
                    if (o.MaxBytes < 1) throw new PdfException("Enter the maximum file size.");
                    for (int at = 0; at < count;)
                    {
                        ct.ThrowIfCancellationRequested();
                        // Shared resources make sizes unpredictable, so each candidate is measured. A single page may exceed the limit.
                        int good = 1, bad = count - at + 1, step = 1;
                        while (good + step < bad) { if (Measure(at, good + step, ct) <= o.MaxBytes) { good += step; step *= 2; } else { bad = good + step; break; } }
                        while (bad - good > 1) { int mid = (good + bad) / 2; if (Measure(at, mid, ct) <= o.MaxBytes) good = mid; else bad = mid; }
                        parts.Add(Enumerable.Range(at, good).ToArray()); at += good;
                        progress?.Report(at * .5 / count);
                    }
                    break;
            }
            var files = new List<string>();
            try
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var stem = baseName + (i < names.Count && names[i] != null ? " - " + SafeName(names[i]) : "_" + (i + 1).ToString(new string('0', Math.Max(2, parts.Count.ToString().Length))));
                    var path = Path.Combine(directory, stem + ".pdf");
                    for (int k = 2; File.Exists(path); k++) path = Path.Combine(directory, stem + " (" + k + ").pdf");
                    using (var d = Part(parts[i])) d.SaveCopy(path, null, null, ct);
                    files.Add(path);
                    progress?.Report(o.Mode == SplitMode.FileSize ? .5 + (i + 1) * .5 / parts.Count : (i + 1.0) / parts.Count);
                }
                return files.ToArray();
            }
            catch { foreach (var f in files) try { File.Delete(f); } catch (Exception) { } throw; }
        }
        private long Measure(int from, int n, CancellationToken ct)
        {
            using (var d = Part(Enumerable.Range(from, n).ToArray())) using (var c = new CountingStream()) { CosWriter.WriteFull(d.Cos, c, d._protection, d._fileId, false, null, ct); return c.Length; }
        }
        private sealed class CountingStream : Stream
        {
            private long _n;
            public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
            public override long Length => _n; public override long Position { get => _n; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
            public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
            public override void SetLength(long v) => throw new NotSupportedException();
            public override void Write(byte[] b, int o, int c) { _n += c; }
        }
    }
}
