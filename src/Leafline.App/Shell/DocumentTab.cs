using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>Everything that belongs to one open document: view, navigation panes, find bar.</summary>
    internal sealed class DocumentTab : Panel
    {
        public readonly IPdfDocument Document; public readonly PdfViewerControl View; public readonly NavigationHost Nav; public readonly FindBar Find;
        readonly MainForm shell; readonly string title; Panel banner;
        /// <summary>Copy kept in case of a crash. Deleted only after saving or when the user gives the changes up.</summary>
        public string RecoveryFile;
        /// <summary>Original path (or name) of a document opened from a recovery copy; null once it is saved.</summary>
        public string RecoveredFrom;
        /// <summary>Closing would lose something.</summary>
        public bool Unsaved => Document.IsModified || RecoveredFrom != null;
        public DateTime FileTime; public bool SignatureAccepted; public int MarksAccepted; public bool RepairSaved;

        public DocumentTab(MainForm owner, IPdfDocument doc, string name)
        {
            shell = owner; Document = doc; title = name; Name = "DocumentTab"; AccessibleName = "Document " + FileName; Dock = DockStyle.Fill;
            SuspendLayout();
            View = new PdfViewerControl(doc, owner) { Dock = DockStyle.Fill }; Find = new FindBar(owner, this); Nav = new NavigationHost(owner, this);
            Controls.Add(View); Controls.Add(Find); Controls.Add(Nav.Splitter); Controls.Add(Nav.Content); Controls.Add(Nav.Strip);
            ResumeLayout(false); doc.Changed += Changed; View.ThumbnailSelection = () => Nav.Thumbnails?.SelectionForCommands();
            TouchFile();
        }
        public void TouchFile() { try { FileTime = Document.FilePath == null || RecoveredFrom != null ? default : File.GetLastWriteTimeUtc(Document.FilePath); } catch { FileTime = default; } }
        public string FileName => RecoveredFrom != null ? Path.GetFileName(RecoveredFrom) : Document.FilePath != null ? Path.GetFileName(Document.FilePath) : title ?? "Untitled";
        public string Caption => (Unsaved ? "*" : "") + FileName;
        void Changed(object s, DocumentChangedEventArgs e)
        {
            this.Post(() =>
            {
                if (e.Kind == ChangeKind.Structure || e.Kind == ChangeKind.Page || e.Kind == ChangeKind.Reloaded) Find.DocumentEdited();
                Nav.DocumentChanged(e); shell.DocumentStateChanged(this);
            });
        }
        /// <summary>One line of information above the page, with an optional action.</summary>
        public void ShowBanner(string text, string action = null, Action run = null)
        {
            CloseBanner(); var t = Theme.Current;
            banner = new Panel { Dock = DockStyle.Top, Height = this.Px(34), Name = "Banner", AccessibleName = text, Tag = "notheme", BackColor = t.Hover };
            var close = new Button { Dock = DockStyle.Right, Width = this.Px(34), FlatStyle = FlatStyle.Flat, Image = Icons.Get("close", this.Px(14), t), AccessibleName = "Close message", BackColor = t.Hover };
            close.FlatAppearance.BorderSize = 0; close.Click += (s, e) => CloseBanner();
            banner.Controls.Add(new Label { Dock = DockStyle.Fill, Text = text, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(this.Px(10), 0, 0, 0), ForeColor = t.Text, AutoEllipsis = true });
            if (action != null) { var b = new Button { Dock = DockStyle.Right, Text = action, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = t.Hover, ForeColor = t.Text }; b.FlatAppearance.BorderColor = t.Border; b.Click += (s, e) => { CloseBanner(); run(); }; banner.Controls.Add(b); }
            banner.Controls.Add(close); Controls.Add(banner); FixOrder();
        }
        /// <summary>Docking follows the z-order, and Windows puts a control on top when its handle is created late.</summary>
        internal void FixOrder() { int i = 0; foreach (var c in new Control[] { View, Find, banner, Nav.Splitter, Nav.Content, Nav.Strip }) if (c != null && Controls.Contains(c)) Controls.SetChildIndex(c, i++); }
        void CloseBanner() { var b = banner; banner = null; if (b == null) return; Controls.Remove(b); this.Post(b.Dispose); }
        protected override void Dispose(bool d)
        {
            if (d) { Document.Changed -= Changed; Find.Dispose(); Nav.Dispose(); View.Dispose(); }
            base.Dispose(d);
            if (d) { var doc = Document; System.Threading.Tasks.Task.Run(() => { try { doc.Dispose(); } catch { } }); } // may have to wait for a search
        }
    }

    internal interface INavPane { void DocumentChanged(DocumentChangedEventArgs e); void ThemeChanged(); }

    /// <summary>Icon strip on the left and the pane next to it. Panes are created when first shown.</summary>
    internal sealed class NavigationHost : IDisposable
    {
        internal sealed class Def { public string Id, Icon, Title; }
        public static readonly Def[] All =
        {
            new Def { Id = "pages", Icon = "thumbnails", Title = "Pages" }, new Def { Id = "bookmarks", Icon = "bookmarks", Title = "Bookmarks" }, new Def { Id = "attachments", Icon = "attachments", Title = "Attachments" },
            new Def { Id = "layers", Icon = "layers", Title = "Layers" }, new Def { Id = "signatures", Icon = "signatures", Title = "Signatures" }, new Def { Id = "results", Icon = "results", Title = "Search results" }
        };
        public readonly ToolStrip Strip = new ToolStrip(); public readonly Panel Content = new Panel(); public readonly Splitter Splitter = new Splitter();
        readonly MainForm shell; readonly DocumentTab tab; readonly Dictionary<string, Control> panes = new Dictionary<string, Control>(); readonly Label header = new Label(); string last;
        public ThumbnailPane Thumbnails => panes.TryGetValue("pages", out var c) ? (ThumbnailPane)c : null;
        public string Open { get; private set; } = "";

        public NavigationHost(MainForm owner, DocumentTab t)
        {
            shell = owner; tab = t; int s = t.Px(20); last = shell.Preferences.Get("pane.last", "pages"); if (All.All(d => d.Id != last)) last = "pages";
            Strip.Dock = DockStyle.Left; Strip.GripStyle = ToolStripGripStyle.Hidden; Strip.LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow; Strip.ImageScalingSize = new Size(s, s);
            Strip.Name = "NavigationStrip"; Strip.AccessibleName = "Navigation panes"; Strip.TabStop = true; Strip.Padding = new Padding(t.Px(2), t.Px(4), t.Px(2), 0); Strip.Renderer = Theme.Renderer;
            foreach (var p in All)
            {
                var b = new ToolStripButton { Image = Icons.Get(p.Icon, s, Theme.Current), ImageScaling = ToolStripItemImageScaling.None, ToolTipText = p.Title, AccessibleName = p.Title, Name = "Nav_" + p.Id, Tag = p, DisplayStyle = ToolStripItemDisplayStyle.Image, Padding = new Padding(t.Px(4)), Margin = new Padding(0, 0, 0, t.Px(2)) };
                b.Click += (x, e) => Toggle(((Def)((ToolStripItem)x).Tag).Id); Strip.Items.Add(b);
            }
            Content.Dock = DockStyle.Left; Content.Visible = false; Content.Name = "NavigationPane";
            Splitter.Dock = DockStyle.Left; Splitter.Width = t.Px(4); Splitter.Visible = false; Splitter.MinSize = t.Px(120); Splitter.MinExtra = t.Px(200); Splitter.TabStop = false; Splitter.AccessibleName = "Pane splitter"; Splitter.BackColor = Theme.Current.Border;
            header.Dock = DockStyle.Top; header.Height = t.Px(30); header.TextAlign = ContentAlignment.MiddleLeft; header.Padding = new Padding(t.Px(8), 0, 0, 0); header.Font = new Font("Segoe UI Semibold", 9.75f); Content.Controls.Add(header);
            Splitter.SplitterMoved += (x, e) => shell.Preferences.SetInt("pane.width", Content.Width * 96 / t.DeviceDpi);
        }
        /// <summary>null = show or hide the pane used last.</summary>
        public void Toggle(string id = null) { if (id == null) Show(Open != "" ? "" : last); else Show(Open == id ? "" : id); }
        public void Show(string id, bool remember = true)
        {
            if (id == Open) { if (id != "") panes[id].Focus(); return; }
            tab.SuspendLayout(); if (Open != "") panes[Open].Visible = false;
            Open = id;
            if (id != "")
            {
                last = id; if (remember) shell.Preferences.Set("pane.last", id);
                if (!Content.Visible) Content.Width = Math.Max(tab.Px(140), Math.Min(tab.Px(500), tab.Px(shell.Preferences.Int("pane.width", 220))));
                if (!panes.TryGetValue(id, out var c)) { panes[id] = c = Create(id); c.Dock = DockStyle.Fill; Content.Controls.Add(c); c.BringToFront(); Theme.Apply(c); }
                c.Visible = true; header.Text = Content.AccessibleName = All.First(p => p.Id == id).Title;
            }
            Content.Visible = Splitter.Visible = id != ""; foreach (ToolStripButton b in Strip.Items) b.Checked = ((Def)b.Tag).Id == id;
            tab.FixOrder(); tab.ResumeLayout(true); shell.RefreshCommands();
        }
        Control Create(string id)
        {
            switch (id)
            {
                case "pages": return new ThumbnailPane(shell, tab);
                case "bookmarks": return new BookmarksPane(shell, tab);
                case "attachments": return new AttachmentsPane(shell, tab);
                case "layers": return new LayersPane(shell, tab);
                case "signatures": return new SignaturesPane(shell, tab);
                default: return new ResultsPane(shell, tab);
            }
        }
        public T Pane<T>() where T : Control => panes.Values.OfType<T>().FirstOrDefault();
        public void DocumentChanged(DocumentChangedEventArgs e) { foreach (var p in panes.Values.OfType<INavPane>()) p.DocumentChanged(e); }
        public void ApplyTheme()
        {
            int s = tab.Px(20); Strip.Renderer = Theme.Renderer; Strip.ImageScalingSize = new Size(s, s); Splitter.BackColor = Theme.Current.Border;
            foreach (ToolStripButton b in Strip.Items) b.Image = Icons.Get(((Def)b.Tag).Icon, s, Theme.Current);
            foreach (var p in panes.Values.OfType<INavPane>()) p.ThemeChanged();
        }
        public void SetVisible(bool on) { Strip.Visible = on; Content.Visible = Splitter.Visible = on && Open != ""; tab.FixOrder(); }
        public void Dispose() { foreach (var p in panes.Values) p.Dispose(); header.Font.Dispose(); }
    }
}
