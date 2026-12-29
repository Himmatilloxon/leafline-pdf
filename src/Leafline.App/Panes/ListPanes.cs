using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>Base for tree and list panes: small tool row, content, empty message, loading off the UI thread.</summary>
    internal abstract class PaneBase : Panel, INavPane
    {
        protected readonly MainForm Shell; protected readonly DocumentTab Tab; protected readonly ToolStrip Bar = new ToolStrip(); readonly Label empty = new Label(); int generation;
        protected IPdfDocument Doc => Tab.Document;
        protected PaneBase(MainForm shell, DocumentTab tab, string name)
        {
            Shell = shell; Tab = tab; Name = name; Bar.Dock = DockStyle.Top; Bar.GripStyle = ToolStripGripStyle.Hidden; Bar.Name = name + "Tools"; Bar.AccessibleName = name + " tools"; Bar.ImageScalingSize = new Size(tab.Px(18), tab.Px(18)); Bar.TabStop = true;
            empty.Dock = DockStyle.Top; empty.AutoSize = false; empty.Height = tab.Px(60); empty.Padding = new Padding(tab.Px(8)); empty.Visible = false; empty.Name = name + "Empty";
        }
        protected void Finish(Control content, string emptyText) { empty.Text = emptyText; content.Dock = DockStyle.Fill; Controls.Add(content); Controls.Add(empty); if (Bar.Items.Count > 0) Controls.Add(Bar); }
        protected ToolStripButton Button(string icon, string tip, Action a, bool edits = false)
        {
            var b = new ToolStripButton { Image = Icons.Get(icon, Tab.Px(18), Theme.Current), ImageScaling = ToolStripItemImageScaling.None, DisplayStyle = ToolStripItemDisplayStyle.Image, ToolTipText = tip, AccessibleName = tip, Name = Name + "_" + icon, Tag = icon, Enabled = !edits || CanEdit };
            b.Click += (s, e) => { if (edits) Edit(a); else Guard(a); }; Bar.Items.Add(b); return b;
        }
        protected bool CanEdit => (Doc.Permissions & PdfPermissions.Modify) != 0;
        protected void Edit(Action a) { if (CanEdit && Shell.ConfirmSignatureChange()) Guard(a); }
        protected void Guard(Action a) { try { a(); } catch (OperationCanceledException) { } catch (Exception e) { Shell.ShowError(e.Message); } }
        protected void Load<T>(Func<T> read, Action<T> show, Func<T, bool> isEmpty)
        {
            int g = ++generation; empty.Visible = false;
            Task.Run(() =>
            {
                T v; try { v = read(); } catch (Exception e) { this.Post(() => { if (g == generation) { empty.Text = e.Message; empty.Visible = true; } }); return; }
                this.Post(() => { if (g != generation || IsDisposed) return; show(v); empty.Visible = isEmpty(v); });
            });
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Reload(); }
        protected abstract void Reload();
        protected abstract bool Concerns(ChangeKind k);
        public virtual void DocumentChanged(DocumentChangedEventArgs e) { if (e.Kind == ChangeKind.Reloaded || Concerns(e.Kind)) Reload(); }
        public virtual void ThemeChanged() { foreach (ToolStripItem i in Bar.Items) if (i.Tag is string n) i.Image = Icons.Get(n, Tab.Px(18), Theme.Current); }
    }

    internal sealed class BookmarksPane : PaneBase
    {
        readonly TreeView tree = new TreeView { HideSelection = false, LabelEdit = true, ShowNodeToolTips = true, AllowDrop = true, BorderStyle = BorderStyle.None, Name = "BookmarkTree", AccessibleName = "Bookmarks", FullRowSelect = true, ShowLines = false };
        List<PdfBookmark> roots = new List<PdfBookmark>(); bool own; TreeNode dropNode; int dropMode;
        public BookmarksPane(MainForm s, DocumentTab t) : base(s, t, "Bookmarks")
        {
            tree.ItemHeight = t.Px(24);
            Button("bookmarkadd", "New bookmark (Ctrl+B)", Add, true); Button("rename", "Rename (F2)", () => tree.SelectedNode?.BeginEdit(), true); Button("delete", "Delete", Delete, true); Bar.Items.Add(new ToolStripSeparator());
            Button("add", "Expand all", () => { tree.BeginUpdate(); tree.ExpandAll(); tree.EndUpdate(); }); Button("remove", "Collapse all", () => tree.CollapseAll());
            tree.BeforeExpand += (x, e) => Fill(e.Node); tree.BeforeLabelEdit += (x, e) => e.CancelEdit = !CanEdit;
            tree.AfterLabelEdit += (x, e) => { if (string.IsNullOrWhiteSpace(e.Label)) { e.CancelEdit = true; return; } Of(e.Node).Title = e.Label; this.Post(() => Guard(Store)); };
            tree.NodeMouseClick += (x, e) => { tree.SelectedNode = e.Node; if (e.Button == MouseButtons.Left && e.X >= e.Node.Bounds.X) Go(e.Node); };
            tree.AfterSelect += (x, e) => { if (e.Action == TreeViewAction.ByKeyboard) Go(e.Node); }; tree.KeyDown += KeyPressed;
            tree.ItemDrag += (x, e) => { if (CanEdit) tree.DoDragDrop(e.Item, DragDropEffects.Move); }; tree.DragOver += Over; tree.DragLeave += (x, e) => Mark(null, 0); tree.DragDrop += Drop;
            var m = new ContextMenuStrip(); m.Opening += (x, e) => { m.Renderer = Theme.Renderer; foreach (ToolStripItem i in m.Items) i.Enabled = (string)i.Tag == "add" ? CanEdit : tree.SelectedNode != null && (i.Tag == null || CanEdit); };
            void Item(string text, string tag, Action a) => m.Items.Add(new ToolStripMenuItem(text, null, (x, e) => { if (tag == null) Guard(a); else Edit(a); }) { Tag = tag });
            Item("Go to bookmark", null, () => Go(tree.SelectedNode)); m.Items.Add(new ToolStripSeparator()); Item("New bookmark", "add", Add);
            Item("Set destination to current view", "edit", () => { Here(Of(tree.SelectedNode)); Store(); }); Item("Rename", "edit", () => tree.SelectedNode?.BeginEdit()); m.Items.Add(new ToolStripSeparator());
            Item("Bold", "edit", () => Restyle(b => b.Bold = !b.Bold)); Item("Italic", "edit", () => Restyle(b => b.Italic = !b.Italic)); Item("Colour…", "edit", PickColour); Item("Default colour", "edit", () => Restyle(b => b.Color = null)); m.Items.Add(new ToolStripSeparator());
            m.Opening += (x, e) => { var b = tree.SelectedNode?.Tag as PdfBookmark; foreach (var i in m.Items.OfType<ToolStripMenuItem>()) if (i.Text == "Bold") i.Checked = b?.Bold == true; else if (i.Text == "Italic") i.Checked = b?.Italic == true; };
            Item("Delete", "edit", Delete); m.Items.Add(new ToolStripSeparator());
            Item("Nest under previous", "edit", Nest); Item("Move out one level", "edit", Outdent); tree.ContextMenuStrip = m;
            Finish(tree, "No bookmarks. Use New bookmark to add one for the current view.");
        }
        protected override bool Concerns(ChangeKind k) => k == ChangeKind.Outline || k == ChangeKind.Structure;
        public override void DocumentChanged(DocumentChangedEventArgs e) { if (own && e.Kind == ChangeKind.Outline) { own = false; return; } if (e.Kind == ChangeKind.Saved && roots.Count > 0) this.Post(() => Guard(Sync)); base.DocumentChanged(e); }
        protected override void Reload() => Load(() => Doc.Outline.Get().ToList(), l => { roots = l; Rebuild(null); }, l => l.Count == 0);
        static PdfBookmark Of(TreeNode n) => (PdfBookmark)n.Tag;
        void Rebuild(PdfBookmark select)
        {
            tree.BeginUpdate(); tree.Nodes.Clear(); foreach (var b in roots) Append(tree.Nodes, b);
            if (select != null) { var n = Find(tree.Nodes, select); if (n != null) { tree.SelectedNode = n; n.EnsureVisible(); } }
            tree.EndUpdate();
        }
        void Append(TreeNodeCollection to, PdfBookmark b)
        {
            var n = new TreeNode(b.Title ?? "") { Tag = b, ToolTipText = b.Page >= 0 ? "Page " + (b.Page + 1) : b.Uri ?? "" }; to.Add(n); Look(n);
            if (b.Children.Count == 0) return; n.Nodes.Add("…"); if (b.Open) n.Expand(); // children are created when shown
        }
        readonly Dictionary<FontStyle, Font> fonts = new Dictionary<FontStyle, Font>();
        void Look(TreeNode n)
        {
            var b = Of(n); var s = (b.Bold ? FontStyle.Bold : 0) | (b.Italic ? FontStyle.Italic : 0); if (s != 0 && !fonts.ContainsKey(s)) fonts[s] = new Font(tree.Font, s);
            n.NodeFont = s == 0 ? null : fonts[s]; var c = b.Color ?? Color.Empty;
            if (b.Color.HasValue && Theme.Current.Dark && c.GetBrightness() < 0.5f) c = ControlPaint.Light(c, 1.2f); // dark ink on a dark pane
            n.ForeColor = b.Color.HasValue && !(c.R + c.G + c.B == 0) ? c : Color.Empty; if (n.TreeView != null) n.Text = n.Text; // the width is measured again for bold text
        }
        void Restyle(Action<PdfBookmark> change) { var n = tree.SelectedNode; if (n?.Tag == null) return; change(Of(n)); Look(n); Store(); }
        void PickColour()
        {
            var n = tree.SelectedNode; if (n?.Tag == null) return; using (var d = new ColorDialog { FullOpen = true, Color = Of(n).Color ?? Color.Black }) if (d.ShowDialog(Shell) == DialogResult.OK) Restyle(b => b.Color = Color.FromArgb(255, d.Color));
        }
        public override void ThemeChanged() { base.ThemeChanged(); void All(TreeNodeCollection l) { foreach (TreeNode n in l) if (n.Tag != null) { Look(n); All(n.Nodes); } } All(tree.Nodes); }
        protected override void Dispose(bool d) { base.Dispose(d); if (d) foreach (var f in fonts.Values) f.Dispose(); }
        void Fill(TreeNode n) { if (n.Nodes.Count == 1 && n.Nodes[0].Tag == null) { n.Nodes.Clear(); foreach (var c in Of(n).Children) Append(n.Nodes, c); } }
        TreeNode Find(TreeNodeCollection l, PdfBookmark b) { foreach (TreeNode n in l) { if (n.Tag == b) return n; if (n.Tag != null && Contains(Of(n), b)) { n.Expand(); return Find(n.Nodes, b); } } return null; }
        static bool Contains(PdfBookmark a, PdfBookmark b) => a.Children.Any(c => c == b || Contains(c, b));
        List<PdfBookmark> Siblings(TreeNode n) => n.Parent == null ? roots : Of(n.Parent).Children;
        void Go(TreeNode n)
        {
            if (n?.Tag == null) return; var b = Of(n);
            if (b.Page >= 0) { if (b.Point.HasValue) Tab.View.GoToPoint(b.Page, b.Point.Value); else Tab.View.GoTo(b.Page); } else if (!string.IsNullOrEmpty(b.Uri)) Shell.OpenLink(b.Uri);
        }
        void Here(PdfBookmark b) { b.Page = Tab.View.CurrentPage; var v = Tab.View.VisiblePart(b.Page); b.Point = new PointF(Math.Max(0, v.X), Math.Max(0, v.Y)); b.Uri = null; }
        void Store() { SaveOpen(tree.Nodes); own = true; try { Doc.Outline.Set(roots); } catch { own = false; Reload(); throw; } Sync(); }
        /// <summary>The engine writes bookmarks anew; the shown ones take over the new references, so that the next edit still finds their actions and styles.</summary>
        void Sync()
        {
            bool Same(IReadOnlyList<PdfBookmark> a, IReadOnlyList<PdfBookmark> b)
            {
                if (a.Count != b.Count) return false; for (int i = 0; i < a.Count; i++) { a[i].Source = b[i].Source; if (!Same(a[i].Children, b[i].Children)) return false; } return true;
            }
            if (!Same(roots, Doc.Outline.Get())) Reload();
        }
        void SaveOpen(TreeNodeCollection l) { foreach (TreeNode n in l) if (n.Tag != null) { Of(n).Open = n.IsExpanded; SaveOpen(n.Nodes); } }
        void Add()
        {
            var b = new PdfBookmark(); Here(b); var sel = Tab.View.HasSelection ? Tab.View.TextSelection.GetText()?.Replace("\r\n", " ").Trim() : null;
            b.Title = string.IsNullOrEmpty(sel) ? "Page " + (b.Page + 1) : sel.Length > 120 ? sel.Substring(0, 120) : sel;
            var n = tree.SelectedNode; if (n == null) roots.Add(b); else { var l = Siblings(n); l.Insert(l.IndexOf(Of(n)) + 1, b); }
            SaveOpen(tree.Nodes); Rebuild(b); Store(); tree.Focus(); tree.SelectedNode?.BeginEdit();
        }
        /// <summary>For the menu command, also when the pane was just created and is still loading.</summary>
        public void AddWhenReady() { if (!CanEdit) return; Load(() => Doc.Outline.Get().ToList(), l => { roots = l; Rebuild(null); Edit(Add); }, l => false); }
        void Delete() { var n = tree.SelectedNode; if (n == null) return; Siblings(n).Remove(Of(n)); n.Remove(); Store(); }
        void Nest() { var n = tree.SelectedNode; var p = n?.PrevNode; if (p != null) Relocate(Of(n), Siblings(n), Of(p).Children, Of(p).Children.Count, Of(p)); }
        void Outdent() { var n = tree.SelectedNode; if (n?.Parent == null) return; var to = Siblings(n.Parent); Relocate(Of(n), Siblings(n), to, to.IndexOf(Of(n.Parent)) + 1, null); }
        void Relocate(PdfBookmark b, List<PdfBookmark> from, List<PdfBookmark> to, int at, PdfBookmark open)
        {
            SaveOpen(tree.Nodes); int i = from.IndexOf(b); from.RemoveAt(i); if (from == to && i < at) at--; to.Insert(Math.Min(at, to.Count), b); if (open != null) open.Open = true; Rebuild(b); Store();
        }
        void KeyPressed(object s, KeyEventArgs e)
        {
            var n = tree.SelectedNode; if (n == null) return;
            if (e.KeyCode == Keys.F2) Edit(() => n.BeginEdit()); else if (e.KeyCode == Keys.Delete) Edit(Delete); else if (e.KeyCode == Keys.Return) { Go(n); e.SuppressKeyPress = true; } else return;
            e.Handled = true;
        }
        void Over(object s, DragEventArgs e)
        {
            var from = e.Data.GetData(typeof(TreeNode)) as TreeNode; var p = tree.PointToClient(new Point(e.X, e.Y)); var at = tree.GetNodeAt(p);
            if (from == null || at == null || from == at || at.Tag == null || from.TreeView != tree || Contains(Of(from), Of(at))) { e.Effect = DragDropEffects.None; Mark(null, 0); return; }
            int y = p.Y - at.Bounds.Y, h = at.Bounds.Height; e.Effect = DragDropEffects.Move; Mark(at, y < h / 4 ? -1 : y > h * 3 / 4 ? 1 : 0); // before, into, after
        }
        void Mark(TreeNode n, int mode)
        {
            if (dropNode == n && dropMode == mode) return; if (dropNode != null) dropNode.BackColor = Color.Empty; dropNode = n; dropMode = mode; tree.Refresh(); if (n == null) return;
            if (mode == 0) { n.BackColor = Theme.Current.Pressed; return; }
            using (var g = tree.CreateGraphics()) using (var pen = new Pen(Theme.Current.Accent, Tab.Px(2))) { int y = mode < 0 ? n.Bounds.Top + 1 : n.Bounds.Bottom - 1; g.DrawLine(pen, n.Bounds.X, y, tree.Width, y); }
        }
        void Drop(object s, DragEventArgs e)
        {
            var from = e.Data.GetData(typeof(TreeNode)) as TreeNode; var at = dropNode; int mode = dropMode; Mark(null, 0); if (from == null || at == null) return;
            Edit(() => { if (mode == 0) Relocate(Of(from), Siblings(from), Of(at).Children, Of(at).Children.Count, Of(at)); else { var l = Siblings(at); Relocate(Of(from), Siblings(from), l, l.IndexOf(Of(at)) + (mode > 0 ? 1 : 0), null); } });
        }
    }

    internal sealed class AttachmentsPane : PaneBase
    {
        // Only these open directly; everything else has to be saved first. Programs and scripts are never run.
        static readonly HashSet<string> viewable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".txt", ".csv", ".log", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".rtf" };
        readonly ListView list = new ListView { View = System.Windows.Forms.View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None, MultiSelect = false, Name = "AttachmentList", AccessibleName = "Attachments", HideSelection = false, HeaderStyle = ColumnHeaderStyle.None, ShowItemToolTips = true };
        public AttachmentsPane(MainForm s, DocumentTab t) : base(s, t, "Attachments")
        {
            list.Columns.Add("Name", t.Px(140)); list.Columns.Add("Size", t.Px(70), HorizontalAlignment.Right);
            Button("open", "Open attachment", Open); Button("save", "Save as…", Save); Button("export", "Save all to a folder…", SaveAll); Bar.Items.Add(new ToolStripSeparator()); Button("add", "Attach a file…", Attach, true); Button("delete", "Delete attachment", Delete, true);
            list.DoubleClick += (x, e) => Guard(Open); list.KeyDown += (x, e) => { if (e.KeyCode == Keys.Delete) Edit(Delete); else if (e.KeyCode == Keys.Return) Guard(Open); };
            var m = new ContextMenuStrip(); m.Items.Add("Open", null, (x, e) => Guard(Open)); m.Items.Add("Save as…", null, (x, e) => Guard(Save)); m.Items.Add("Delete", null, (x, e) => Edit(Delete)); m.Opening += (x, e) => { m.Renderer = Theme.Renderer; e.Cancel = Selected == null; m.Items[2].Enabled = CanEdit; }; list.ContextMenuStrip = m;
            list.Resize += (x, e) => list.Columns[0].Width = Math.Max(60, list.ClientSize.Width - list.Columns[1].Width - 4); Finish(list, "No attachments.");
        }
        protected override bool Concerns(ChangeKind k) => k == ChangeKind.Attachments;
        protected override void Reload() => Load(() => Doc.Attachments.Get(), l =>
        {
            list.Items.Clear(); foreach (var a in l) list.Items.Add(new ListViewItem(new[] { a.Name, Ui.FileSize(a.Size) }) { Tag = a, ToolTipText = a.Name + (a.Modified.HasValue ? "\n" + a.Modified.Value.ToString("g") : "") + "\n" + Ui.FileSize(a.Size) });
        }, l => l.Count == 0);
        PdfAttachmentInfo Selected => list.SelectedItems.Count == 0 ? null : (PdfAttachmentInfo)list.SelectedItems[0].Tag;
        /// <summary>A plain file name: no folders, reserved characters, device names or trailing dots.</summary>
        internal static string SafeName(string name)
        {
            name = (name ?? "").Replace('/', '\\'); name = name.Substring(name.LastIndexOf('\\') + 1); foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Replace('\u202E', '_').Trim(' ', '.'); if (name.Length > 150) { var x = Path.GetExtension(name); name = name.Substring(0, 100) + (x.Length < 20 ? x : ""); }
            string stem = name.Split('.')[0].ToUpperInvariant();
            if (stem.Length == 0 || stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]))) name = "attachment_" + name;
            return name;
        }
        void Open()
        {
            var a = Selected; if (a == null) return; var name = SafeName(a.Name); var ext = Path.GetExtension(name); bool pdf = ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
            if (!pdf && !viewable.Contains(ext)) { MessageBox.Show(Shell, "“" + name + "” is not opened from here because this type of file could run commands on your computer.\n\nIf you trust the sender, save it and open it from the folder.", "Attachment", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (!pdf && MessageBox.Show(Shell, "Open “" + name + "” in its own program?\n\nOnly open attachments from people you trust.", "Attachment", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            var dir = Path.Combine(Path.GetTempPath(), "LeaflinePDF", Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(dir); var file = Path.Combine(dir, name); File.WriteAllBytes(file, Doc.Attachments.GetData(a.Index));
            if (pdf) Shell.OpenFile(file); else Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }
        void Save()
        {
            var a = Selected; if (a == null) return;
            using (var d = new SaveFileDialog { FileName = SafeName(a.Name), Filter = "All files (*.*)|*.*", OverwritePrompt = true }) if (d.ShowDialog(Shell) == DialogResult.OK) File.WriteAllBytes(d.FileName, Doc.Attachments.GetData(a.Index));
        }
        void SaveAll()
        {
            if (list.Items.Count == 0) return;
            using (var d = new FolderBrowserDialog { Description = "Save all attachments to this folder" }) { if (d.ShowDialog(Shell) != DialogResult.OK) return; var missed = ExtractAll(Doc, d.SelectedPath); if (missed.Count == 0) Shell.SetStatus("Attachments saved."); else MessageBox.Show(Shell, "These attachments could not be saved:\n\n" + string.Join("\n", missed.Take(15)) + (missed.Count > 15 ? "\n…" : ""), "Attachments", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        /// <summary>Saves what it can; returns the names and reasons of the rest.</summary>
        internal static List<string> ExtractAll(IPdfDocument doc, string folder)
        {
            var missed = new List<string>(); foreach (var a in doc.Attachments.Get())
            {
                var n = SafeName(a.Name); var f = Path.Combine(folder, n);
                for (int i = 2; File.Exists(f); i++) f = Path.Combine(folder, Path.GetFileNameWithoutExtension(n) + " (" + i + ")" + Path.GetExtension(n));
                try { File.WriteAllBytes(f, doc.Attachments.GetData(a.Index)); } catch (Exception e) when (e is PdfException || e is IOException || e is UnauthorizedAccessException) { missed.Add(n + ": " + e.Message); }
            }
            return missed;
        }
        void Attach() { using (var d = new OpenFileDialog { Title = "Attach a file", Multiselect = true }) if (d.ShowDialog(Shell) == DialogResult.OK) foreach (var f in d.FileNames) Doc.Attachments.Add(f); }
        void Delete() { var a = Selected; if (a != null && MessageBox.Show(Shell, "Delete the attachment “" + a.Name + "”?", "Attachment", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) Doc.Attachments.Delete(a.Index); }
    }

    internal sealed class LayersPane : PaneBase
    {
        readonly TreeView tree = new TreeView { CheckBoxes = true, BorderStyle = BorderStyle.None, Name = "LayerTree", AccessibleName = "Layers", ShowLines = false, ShowRootLines = false }; bool loading; Dictionary<string, bool> initial;
        public LayersPane(MainForm s, DocumentTab t) : base(s, t, "Layers")
        {
            tree.ItemHeight = t.Px(24); Button("reset", "Back to the initial state", () => { if (initial == null) return; foreach (var p in initial) Doc.SetLayerVisible(p.Key, p.Value); Refresh1(); Reload(); });
            tree.AfterCheck += (x, e) => { if (!loading) Guard(() => { Doc.SetLayerVisible((string)e.Node.Tag, e.Node.Checked); Refresh1(); }); }; Finish(tree, "No layers.");
        }
        void Refresh1() { Tab.View.InvalidateContent(null, false); Tab.Nav.Thumbnails?.DocumentChanged(new DocumentChangedEventArgs(ChangeKind.Page)); }
        protected override bool Concerns(ChangeKind k) => k == ChangeKind.Structure;
        protected override void Reload() => Load(() => Doc.GetLayers(), l =>
        {
            if (initial == null) initial = l.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First().Visible); loading = true; tree.Nodes.Clear();
            foreach (var a in l) tree.Nodes.Add(new TreeNode(a.Name) { Tag = a.Id, Checked = a.Visible }); loading = false;
        }, l => l.Count == 0);
    }

    internal sealed class SignaturesPane : PaneBase
    {
        readonly TreeView tree = new TreeView { BorderStyle = BorderStyle.None, Name = "SignatureTree", AccessibleName = "Signatures", ShowLines = false };
        public SignaturesPane(MainForm s, DocumentTab t) : base(s, t, "Signatures") { tree.ItemHeight = t.Px(24); Finish(tree, "This document has no digital signatures."); }
        protected override bool Concerns(ChangeKind k) => k == ChangeKind.Structure || k == ChangeKind.Saved;
        protected override void Reload() => Load(() => Doc.GetSignatures(), l =>
        {
            tree.Nodes.Clear();
            foreach (var g in l)
            {
                var n = tree.Nodes.Add(string.IsNullOrEmpty(g.SignerName) ? "Unknown signer" : g.SignerName); void Add(string text) { if (!string.IsNullOrEmpty(text)) n.Nodes.Add(text); }
                Add(g.DigestValid == true ? "Content unchanged since signing" : g.DigestValid == false ? "Content does NOT match the signature" : "Content was not checked");
                Add(g.CertificateTrusted == true ? "Certificate is trusted on this computer" : g.CertificateTrusted == false ? "Certificate is not trusted on this computer" : null);
                Add(g.CoversWholeDocument ? "Covers the whole document" : "The document was changed or extended after signing");
                if (g.Time.HasValue) Add("Signed " + g.Time.Value.ToString("g")); if (!string.IsNullOrEmpty(g.Reason)) Add("Reason: " + g.Reason); if (!string.IsNullOrEmpty(g.Location)) Add("Location: " + g.Location); Add(g.Status); n.Expand();
            }
        }, l => l.Count == 0);
    }

    internal sealed class ResultsPane : PaneBase
    {
        readonly ListView list = new ListView { View = System.Windows.Forms.View.Details, VirtualMode = true, FullRowSelect = true, MultiSelect = false, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.None, HideSelection = false, Name = "SearchResults", AccessibleName = "Search results" };
        public ResultsPane(MainForm s, DocumentTab t) : base(s, t, "Results")
        {
            list.Columns.Add("Page", t.Px(44), HorizontalAlignment.Right); list.Columns.Add("Text", t.Px(300));
            list.RetrieveVirtualItem += (x, e) => { var h = t.Find.Session?.Hits; var i = h != null && e.ItemIndex < h.Count ? h[e.ItemIndex] : null; e.Item = new ListViewItem(new[] { i == null ? "" : (i.Page + 1).ToString(), (i?.Context ?? "").Replace("\r", " ").Replace("\n", " ") }); };
            list.MouseClick += (x, e) => Go(); list.KeyDown += (x, e) => { if (e.KeyCode == Keys.Return) Go(); }; list.Resize += (x, e) => list.Columns[1].Width = Math.Max(80, list.ClientSize.Width - list.Columns[0].Width - 4);
            t.Find.SessionChanged += Sync; Finish(list, "Search with Ctrl+F to list the results here.");
        }
        void Go() { if (list.SelectedIndices.Count > 0) { var h = Tab.Find.Session?.Hits; int i = list.SelectedIndices[0]; if (h != null && i < h.Count) Tab.Find.Show(h[i]); } }
        void Sync() { if (IsDisposed) return; int n = Tab.Find.Session?.Hits.Count ?? 0; if (list.VirtualListSize != n) list.VirtualListSize = n; list.Invalidate(); }
        protected override bool Concerns(ChangeKind k) => false;
        protected override void Reload() => Load(() => 0, n => Sync(), n => Tab.Find.Session == null);
    }
}
