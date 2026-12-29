using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>Common look: laid out at 96 dpi and scaled by WinForms, buttons at the bottom right, themed.</summary>
    internal class DialogBase : Form
    {
        protected readonly Panel Content = new Panel(); readonly FlowLayoutPanel buttons = new FlowLayoutPanel();
        protected Button Ok, Cancel;
        public DialogBase(string title, int width, int height, string ok = "OK", bool cancel = true, bool resizable = false)
        {
            SuspendLayout(); AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = SystemFonts.MessageBoxFont; Text = title; Name = GetType().Name; ShowInTaskbar = false; MinimizeBox = false; MaximizeBox = resizable; ShowIcon = false;
            FormBorderStyle = resizable ? FormBorderStyle.Sizable : FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(width, height);
            Content.Dock = DockStyle.Fill; Content.Padding = new Padding(14, 14, 14, 4); buttons.Dock = DockStyle.Bottom; buttons.FlowDirection = FlowDirection.RightToLeft; buttons.Height = 46; buttons.Padding = new Padding(8, 6, 8, 6); buttons.WrapContents = false;
            if (cancel) { Cancel = Button("Cancel"); Cancel.DialogResult = DialogResult.Cancel; CancelButton = Cancel; }
            Ok = Button(ok); Ok.DialogResult = DialogResult.OK; AcceptButton = Ok; if (!cancel) CancelButton = Ok; if (cancel) buttons.Controls.SetChildIndex(Ok, 1);
            Controls.Add(Content); Controls.Add(buttons);
        }
        protected Button Button(string text, EventHandler click = null) { var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(88, 28), Margin = new Padding(4, 2, 4, 2), Name = Ui.Plain(text).Replace(" ", "") }; if (click != null) b.Click += click; buttons.Controls.Add(b); return b; }
        protected override void OnLoad(EventArgs e) { Theme.Apply(this); base.OnLoad(e); }
        /// <summary>Call at the end of derived constructors.</summary>
        protected void Done() { ResumeLayout(false); PerformLayout(); }
        protected static TableLayoutPanel Grid(int labelWidth = 0)
        {
            var g = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true }; g.ColumnStyles.Add(labelWidth > 0 ? new ColumnStyle(SizeType.Absolute, labelWidth) : new ColumnStyle(SizeType.AutoSize)); g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); return g;
        }
        protected static T Row<T>(TableLayoutPanel g, string label, T c) where T : Control
        {
            int r = g.RowCount++; g.RowStyles.Add(new RowStyle(SizeType.AutoSize)); if (label != null) g.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 10, 6) }, 0, r);
            if (string.IsNullOrEmpty(c.AccessibleName) && label != null) c.AccessibleName = Ui.Plain(label).TrimEnd(':'); if (string.IsNullOrEmpty(c.Name)) c.Name = (c.AccessibleName ?? c.Text).Replace(" ", ""); if (c is TextBox || c is ComboBox) c.Anchor = AnchorStyles.Left | AnchorStyles.Right; else c.Anchor = AnchorStyles.Left; if (c is ComboBox) { c.MaximumSize = new Size(c.Width, 0); c.MinimumSize = new Size(Math.Min(c.Width, 120), 0); } if (c is NumericUpDown) { c.MinimumSize = new Size(c.Width, 0); c.MaximumSize = new Size(c.Width, 0); c.Anchor = AnchorStyles.Left | AnchorStyles.Top; } /* a layout pass before scaling must neither shrink nor stretch it for good; centring it would use the wrong height */ g.Controls.Add(c, label == null ? 0 : 1, r); if (label == null) g.SetColumnSpan(c, 2); return c;
        }
        protected static CheckBox Check(TableLayoutPanel g, string text, bool on) => Row(g, null, new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 4, 0, 4) });
        protected static ComboBox Choice(TableLayoutPanel g, string label, int index, params string[] items) { var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 }; c.Items.AddRange(items); c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, index)); return Row(g, label, c); }
        protected static Label Heading(TableLayoutPanel g, string text) => Row(g, null, new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(0, 8, 0, 4) });
    }

    internal sealed class LinkDialog : DialogBase
    {
        readonly CheckBox remember; public bool Remember => remember.Checked;
        public LinkDialog(string url, string site) : base("Open link", 480, 190, "Open")
        {
            var text = new TextBox { Text = url, ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, AccessibleName = "Address", Name = "Address", ScrollBars = ScrollBars.Vertical }; remember = new CheckBox { Text = site == "mailto" ? "Always open e-mail links" : "Always allow links to " + site, Dock = DockStyle.Bottom, Height = 28, Name = "Remember" };
            Content.Controls.Add(text); Content.Controls.Add(new Label { Text = "This document wants to open an address outside Leafline PDF:", Dock = DockStyle.Top, Height = 24 }); Content.Controls.Add(remember); Done();
        }
    }
    internal sealed class PasswordDialog : DialogBase
    {
        readonly TextBox box = new TextBox { UseSystemPasswordChar = true, Name = "Password", AccessibleName = "Password" }; public string Password => box.Text;
        public PasswordDialog(string file, bool wrong) : base("Password", 420, 150)
        {
            var g = Grid(); Row(g, null, new Label { Text = "“" + file + "” is protected. Enter the password to open it.", AutoSize = true, MaximumSize = new Size(380, 0), Name = "Prompt" }); Row(g, "Password:", box); if (wrong) Row(g, null, new Label { Text = "That password is not correct. Check Caps Lock and the keyboard language.", AutoSize = true, ForeColor = Color.Firebrick, Tag = "notheme", Name = "Wrong" }); Content.Controls.Add(g); ActiveControl = box; Done();
        }
    }
    internal sealed class ConfirmDialog : DialogBase
    {
        ConfirmDialog(string text, string ok, string check, out CheckBox box) : base("Leafline PDF", 380, 130, ok) { box = new CheckBox { Text = check, Dock = DockStyle.Bottom, Height = 28 }; Content.Controls.Add(new Label { Text = text, Dock = DockStyle.Fill }); Content.Controls.Add(box); Done(); }
        public static bool Ask(IWin32Window owner, string text, string ok, string check, Action never) { using (var d = new ConfirmDialog(text, ok, check, out var box)) { if (d.ShowDialog(owner) != DialogResult.OK) return false; if (box.Checked) never(); return true; } }
    }
    internal sealed class InputDialog : DialogBase
    {
        InputDialog(string title, string label, string value, Func<string, string> accept) : base(title, 340, 138)
        {
            var g = Grid(); var box = Row(g, label, new TextBox { Text = value, Name = "Value" }); var error = Row(g, null, new Label { AutoSize = true, MaximumSize = new Size(310, 0), ForeColor = Color.Firebrick, Tag = "notheme", Name = "Error" }); Content.Controls.Add(g); ActiveControl = box; box.SelectAll();
            Ok.DialogResult = DialogResult.None; Ok.Click += (s, e) => { var err = accept(box.Text); if (err == null) DialogResult = DialogResult.OK; else { error.Text = err; box.Focus(); box.SelectAll(); } }; Done();
        }
        /// <param name="accept">applies the value; returns an error text or null</param>
        public static void Ask(IWin32Window owner, string title, string label, string value, Func<string, string> accept) { using (var d = new InputDialog(title, label, value, accept)) d.ShowDialog(owner); }
    }

    /// <summary>List of categories on the left, one page of settings on the right.</summary>
    internal class PagedDialog : DialogBase
    {
        readonly ListBox list = new ListBox { Dock = DockStyle.Left, Width = 140, IntegralHeight = false, Name = "Categories", AccessibleName = "Categories", BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 30 }; readonly Panel host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 4, 4, 4) }; readonly List<Control> pages = new List<Control>();
        public PagedDialog(string title, int w, int h, string ok = "OK", bool cancel = true) : base(title, w, h, ok, cancel, true)
        {
            Content.Controls.Add(host); Content.Controls.Add(list); list.SelectedIndexChanged += (s, e) => { for (int i = 0; i < pages.Count; i++) pages[i].Visible = i == list.SelectedIndex; };
            list.DrawItem += (s, e) => { if (e.Index < 0) return; var t = Theme.Current; bool on = (e.State & DrawItemState.Selected) != 0; using (var b = new SolidBrush(on ? t.Pressed : t.Surface)) e.Graphics.FillRectangle(b, e.Bounds); TextRenderer.DrawText(e.Graphics, (string)list.Items[e.Index], Font, Rectangle.Inflate(e.Bounds, -8, 0), t.Text, TextFormatFlags.VerticalCenter); };
        }
        protected override void ScaleControl(SizeF f, BoundsSpecified s) { base.ScaleControl(f, s); list.ItemHeight = Math.Min(255, (int)(list.ItemHeight * f.Height)); }
        protected TableLayoutPanel Page(string name, Control custom = null) { var g = custom ?? Grid(); g.Dock = DockStyle.Fill; g.Visible = pages.Count == 0; g.Name = "Page_" + name; pages.Add(g); host.Controls.Add(g); list.Items.Add(name); if (list.Items.Count == 1) list.SelectedIndex = 0; return g as TableLayoutPanel; }
        /// <summary>Keeps rows together at the top.</summary>
        protected static void End(TableLayoutPanel g) { g.RowCount++; g.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); g.Controls.Add(new Label { AutoSize = false, Height = 1, Width = 1 }, 0, g.RowCount - 1); }
    }

    internal sealed class PropertiesDialog : PagedDialog
    {
        public PropertiesDialog(MainForm shell, IPdfDocument doc) : base("Document properties", 640, 500)
        {
            PdfMetadata m; string problem = null; try { m = doc.GetMetadata() ?? new PdfMetadata(); } catch (Exception e) { m = new PdfMetadata(); problem = e.Message; } bool edit = problem == null && (doc.Permissions & PdfPermissions.Modify) != 0;
            var g = Page("Description"); TextBox Field(string label, string v, bool can, bool multi = false) => Row(g, label, new TextBox { Text = v ?? "", ReadOnly = !can, Multiline = multi, Height = multi ? 46 : 23, BorderStyle = can ? BorderStyle.Fixed3D : BorderStyle.None, TabStop = can });
            var title = Field("Title:", m.Title, edit); var author = Field("Author:", m.Author, edit); var subject = Field("Subject:", m.Subject, edit); var keywords = Field("Keywords:", m.Keywords, edit, true);
            string Date(DateTime? d) => d.HasValue ? d.Value.ToString("F") : "–"; Field("Created:", Date(m.Created), false); Field("Modified:", Date(m.Modified), false); Field("Application:", m.Creator, false); Field("PDF producer:", m.Producer, false); Field("PDF version:", m.PdfVersion, false);
            long size = 0; try { if (doc.FilePath != null) size = new FileInfo(doc.FilePath).Length; } catch { } Field("Location:", doc.FilePath ?? "Not saved yet", false); Field("File size:", size > 0 ? Ui.FileSize(size) + " (" + size.ToString("N0") + " bytes)" : "–", false);
            if (doc.PageCount > 0) { var s = doc.GetPageSize(Math.Max(0, shell.View?.CurrentPage ?? 0)); Field("Page size:", (s.Width * 25.4 / 72).ToString("0.#") + " × " + (s.Height * 25.4 / 72).ToString("0.#") + " mm  (" + (s.Width / 72).ToString("0.##") + " × " + (s.Height / 72).ToString("0.##") + " in)", false); } Field("Pages:", doc.PageCount.ToString("N0"), false); if (problem != null) Field("Note:", problem, false); End(g);
            var sec = Page("Security"); var p = doc.Permissions; string Yes(PdfPermissions x) => (p & x) != 0 ? "Allowed" : "Not allowed"; void Info(string l, string v) => Row(sec, l, new Label { Text = v, AutoSize = true, Margin = new Padding(0, 6, 0, 6) });
            Info("Protection:", !doc.IsEncrypted ? "None" : doc.IsOwnerUnlocked ? "Encrypted, opened with full rights" : "Encrypted, opened with restrictions"); Info("Digital signatures:", doc.HasSignatures ? "Present" : "None"); Info("Printing:", (p & PdfPermissions.Print) == 0 ? "Not allowed" : (p & PdfPermissions.PrintHighQuality) == 0 ? "Low resolution only" : "Allowed"); Info("Changing the document:", Yes(PdfPermissions.Modify)); Info("Arranging pages:", Yes(PdfPermissions.Assemble)); Info("Commenting:", Yes(PdfPermissions.Annotate)); Info("Filling in forms:", Yes(PdfPermissions.FillForms)); Info("Copying content:", Yes(PdfPermissions.Copy)); Info("Screen readers:", Yes(PdfPermissions.Accessibility)); End(sec);
            var fonts = new ListBox { IntegralHeight = false, Name = "Fonts", AccessibleName = "Fonts", BorderStyle = BorderStyle.None }; if (m.Fonts == null || m.Fonts.Count == 0) fonts.Items.Add("No fonts found."); else fonts.Items.AddRange(m.Fonts.Cast<object>().ToArray()); Page("Fonts", fonts);
            Ok.Click += (s, e) =>
            {
                if (!edit || (title.Text == (m.Title ?? "") && author.Text == (m.Author ?? "") && subject.Text == (m.Subject ?? "") && keywords.Text == (m.Keywords ?? ""))) return; if (!shell.ConfirmSignatureChange()) { DialogResult = DialogResult.None; return; }
                m.Title = title.Text; m.Author = author.Text; m.Subject = subject.Text; m.Keywords = keywords.Text; try { doc.SetMetadata(m); } catch (Exception x) { shell.ShowError(x.Message); DialogResult = DialogResult.None; }
            }; Done();
        }
    }

    internal sealed class PreferencesDialog : PagedDialog
    {
        public PreferencesDialog(MainForm shell) : base("Preferences", 620, 430)
        {
            var s = shell.Preferences; var save = new List<Action>(); void Bool(TableLayoutPanel p, string text, string key, bool on) { var c = Check(p, text, s.Flag(key, on)); c.Name = "Pref_" + key; save.Add(() => { if (s.Get(key) != null || c.Checked != on) s.SetFlag(key, c.Checked); }); }
            void Number(TableLayoutPanel p, string text, string key, int def, int min, int max) { var n = Row(p, text, new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, s.Int(key, def))), Width = 80 }); save.Add(() => { if (s.Get(key) != null || n.Value != def) s.SetInt(key, (int)n.Value); }); }
            var g = Page("General"); var author = Row(g, "Your name for comments:", new TextBox { Text = s.UserName }); save.Add(() => { if (author.Text.Trim().Length > 0 && author.Text != s.UserName) s.UserName = author.Text.Trim(); });
            Bool(g, "Reopen files at the last page and zoom", "restoreView", true); Bool(g, "Reopen the last session when starting", "restoreSession", false); Bool(g, "Open files in the window that is already running", "singleInstance", true); Bool(g, "Ask before closing several tabs", "confirmCloseTabs", true); Bool(g, "Keep recovery copies of unsaved changes", "autosave", true); Number(g, "Minutes between recovery copies:", "autosaveMinutes", 3, 1, 60); Number(g, "Recent files to remember:", "recentCount", 20, 1, 50); Number(g, "Recent files in the File menu:", "recentMenu", 5, 1, 9); End(g);
            var d = Page("Page display"); var arr = Choice(d, "Page arrangement for new files:", s.Int("arrangement", 1), "Single page", "Continuous", "Two pages", "Two pages continuous"); save.Add(() => s.SetInt("arrangement", arr.SelectedIndex));
            var modes = new[] { ZoomMode.FitWidth, ZoomMode.FitPage, ZoomMode.FitHeight, ZoomMode.Custom }; var zm = Choice(d, "Zoom for new files:", Array.IndexOf(modes, (ZoomMode)s.Int("zoomMode", 2)), "Fit width", "Fit page", "Fit height", "Fixed value"); save.Add(() => s.SetInt("zoomMode", (int)modes[zm.SelectedIndex])); Number(d, "Fixed zoom (%):", "zoom", 100, 10, 6400);
            var col = Choice(d, "Page colours:", s.Int("pageColors", 0), "Normal", "Night", "Sepia"); save.Add(() => { s.SetInt("pageColors", col.SelectedIndex); foreach (var t in shell.Tabs) t.View.ColorMode = (PageColorMode)col.SelectedIndex; }); Bool(d, "Smooth text and images", "smoothText", true); Bool(d, "Thin outline around pages", "pageShadow", true); Bool(d, "Open the navigation pane with each file", "openPane", false); Bool(d, "Show attachments when a file has them", "openAttachments", true); Number(d, "Page memory limit in MB (0 = automatic):", "cacheMb", 0, 0, 1024); End(d);
            var u = Page("Appearance"); var names = new[] { "system", "light", "dark" }; var th = Choice(u, "Theme:", Array.IndexOf(names, s.Get("theme", "system")), "Same as Windows", "Light", "Dark"); save.Add(() => { s.Set("theme", names[th.SelectedIndex]); }); Bool(u, "Show the menu bar (F9)", "menubar", true); Bool(u, "Show the toolbars (F8)", "toolbar", true); Bool(u, "Show the status bar", "statusbar", true); End(u);
            var f = Page("Forms, keys"); Bool(f, "Highlight form fields", "highlightFields", true); Bool(f, "Single-key shortcuts: H hand, V select, Z zoom", "singleKeys", false); End(f);
            var w = Page("Web links"); Row(w, null, new Label { Text = "Links to these sites open without asking. Remove a line to be asked again.", AutoSize = true, MaximumSize = new Size(420, 0) }); var sites = Row(w, null, new TextBox { Multiline = true, Height = 200, Width = 420, ScrollBars = ScrollBars.Vertical, Lines = s.List("sites.allow"), AccessibleName = "Allowed sites", AcceptsReturn = true }); save.Add(() => { var l = sites.Lines.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToArray(); if (l.Length > 0 || s.Get("sites.allow") != null) s.SetList("sites.allow", l); }); End(w);
            Ok.Click += (x, e) => { bool smooth = s.Flag("smoothText", true); foreach (var a in save) a(); s.Save(); shell.PreferencesChanged(smooth != s.Flag("smoothText", true)); }; Done();
        }
    }

    internal sealed class ShortcutsDialog : DialogBase
    {
        public ShortcutsDialog(IEnumerable<AppCommand> commands) : base("Keyboard shortcuts", 520, 520, "Close", false, true)
        {
            var l = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, Name = "Shortcuts", AccessibleName = "Shortcuts", HeaderStyle = ColumnHeaderStyle.None, BorderStyle = BorderStyle.None }; l.Columns.Add("Command", 290); l.Columns.Add("Keys", 170);
            var fixedKeys = new[] { ("First / last page", "Home / End"), ("Previous / next page", "Left / Right, Ctrl+PgUp / PgDn"), ("Scroll by a screen", "PgUp / PgDn"), ("Zoom at the pointer", "Ctrl+mouse wheel"), ("Move the page", "hold Space and drag, or middle button"), ("Extend the selection", "Shift+arrows, Ctrl+Shift+Left / Right"), ("Next / previous form field", "Tab / Shift+Tab"), ("Context menu", "Shift+F10"), ("Move between window parts", "F6 / Shift+F6"), ("Leave a tool, read mode or full screen", "Esc") };
            foreach (var g in commands.Where(c => c.Shortcut != Keys.None).GroupBy(c => (c.Menu ?? "Other").Split('/')[0])) { l.Items.Add(new ListViewItem(g.Key) { Font = new Font(Font, FontStyle.Bold) }); foreach (var c in g) l.Items.Add(new ListViewItem(new[] { "   " + Ui.Plain(c.Text), Ui.KeyText(c.Shortcut) })); }
            l.Items.Add(new ListViewItem("Reading") { Font = new Font(Font, FontStyle.Bold) }); foreach (var k in fixedKeys) l.Items.Add(new ListViewItem(new[] { "   " + k.Item1, k.Item2 })); l.Layout += (s, e) => { if (l.Columns.Count == 2 && l.ClientSize.Width > 100) { l.Columns[0].Width = l.ClientSize.Width * 58 / 100; l.Columns[1].Width = l.ClientSize.Width * 40 / 100; } }; Content.Controls.Add(l); Done();
        }
    }

    internal sealed class AboutDialog : DialogBase
    {
        public AboutDialog() : base("About Leafline PDF", 560, 430, "Close", false)
        {
            var text = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Name = "Licences", AccessibleName = "Licences", Text = Licences.Text.Replace("\r\n", "\n").Replace("\n", "\r\n") }; var top = new Panel { Dock = DockStyle.Top, Height = 84 };
            var pic = new PictureBox { Bounds = new Rectangle(0, 2, 64, 64), SizeMode = PictureBoxSizeMode.Zoom, Image = Icons.DrawAppMark(128), AccessibleName = "Leafline PDF" }; top.Controls.Add(pic); top.Controls.Add(new Label { Bounds = new Rectangle(78, 2, 440, 30), Text = "Leafline PDF", Font = new Font("Segoe UI Semibold", 14f) });
            var v = typeof(AboutDialog).Assembly.GetName().Version; top.Controls.Add(new Label { Bounds = new Rectangle(80, 34, 440, 40), Text = "Version " + v.ToString(3) + (Environment.Is64BitProcess ? ", 64-bit" : ", 32-bit") + "\nA small, private PDF reader and editor. It does not use the network." }); Content.Controls.Add(text); Content.Controls.Add(top); text.Select(0, 0); Disposed += (s, e) => pic.Image.Dispose(); Done();
        }
    }

    /// <summary>Search in the open file or in all PDFs of a folder.</summary>
    internal sealed class SearchWindow : DialogBase
    {
        readonly MainForm shell; readonly TextBox query, folder; readonly RadioButton here, inFolder; readonly CheckBox sub, matchCase, word; readonly TreeView tree = new TreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Name = "FolderResults", AccessibleName = "Results", ShowLines = false }; readonly Label state = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Name = "SearchState", AccessibleName = "Search status" }; CancellationTokenSource cts; int found, files;
        public SearchWindow(MainForm owner) : base("Advanced search", 560, 560, "Search", false, true)
        {
            shell = owner; Ok.DialogResult = DialogResult.None; CancelButton = null; Button("Close", (s, e) => Close()); var g = Grid(); g.Dock = DockStyle.Top; g.Height = 176; g.AutoScroll = false; query = Row(g, "Find:", new TextBox());
            here = Row(g, "Where:", new RadioButton { Text = "The open document", AutoSize = true, Name = "ScopeDocument", AccessibleName = "The open document" }); inFolder = Row(g, "", new RadioButton { Text = "All PDF files in a folder:", AutoSize = true, Name = "ScopeFolder", AccessibleName = "All PDF files in a folder" });
            var line = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0) }; line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); folder = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Name = "Folder", AccessibleName = "Folder", Text = shell.Preferences.Get("search.folder", "") }; var browse = new Button { Text = "Browse…", AutoSize = true, Name = "Browse" }; line.Controls.Add(folder, 0, 0); line.Controls.Add(browse, 1, 0); Row(g, "", line); line.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            browse.Click += (s, e) => { using (var d = new FolderBrowserDialog { SelectedPath = folder.Text }) if (d.ShowDialog(this) == DialogResult.OK) { folder.Text = d.SelectedPath; inFolder.Checked = true; } }; folder.TextChanged += (s, e) => inFolder.Checked = true;
            var opts = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) }; matchCase = new CheckBox { Text = "Match case", AutoSize = true, Name = "MatchCase" }; word = new CheckBox { Text = "Whole words", AutoSize = true, Name = "WholeWords" }; sub = new CheckBox { Text = "Include subfolders", AutoSize = true, Checked = true, Name = "Subfolders" }; opts.Controls.AddRange(new Control[] { matchCase, word, sub }); Row(g, "", opts); here.Checked = shell.Document != null; inFolder.Checked = !here.Checked;
            Content.Controls.Add(tree); Content.Controls.Add(g); Content.Controls.Add(state); ActiveControl = query; Ok.Click += (s, e) => { if (cts != null) Stop(); else Start(); }; tree.NodeMouseClick += (s, e) => { tree.SelectedNode = e.Node; Go(e.Node); }; tree.KeyDown += (s, e) => { if (e.KeyCode == Keys.Return) { Go(tree.SelectedNode); e.Handled = e.SuppressKeyPress = true; } }; Done();
        }
        void Go(TreeNode n)
        {
            if (!(n?.Tag is SearchHit h) || n.Parent == null) return; if (n.Parent.Tag is string path) shell.OpenFile(path); if (shell.Tab == null) return; shell.Tab.Find.Preset(query.Text, matchCase.Checked, word.Checked); shell.Tab.Find.Show(h);
        }
        /// <summary>Takes effect at once; what the worker still sends is ignored.</summary>
        void Stop() { cts.Cancel(); state.Text = "Stopped. " + Summary(); Finish(); }
        string Summary() => found + (found == 1 ? " result" : " results") + (inFolder.Checked && files > 0 ? " in " + files + " files searched" : "") + ".";
        const int ShownPerFile = 100, ShownInAll = 2000; int shown;
        void Start()
        {
            string q = query.Text; if (q.Trim().Length == 0) { query.Focus(); return; } tree.Nodes.Clear(); found = files = shown = 0; var o = new SearchOptions { MatchCase = matchCase.Checked, WholeWord = word.Checked }; var ct = (cts = new CancellationTokenSource()).Token; Ok.Text = "Stop"; string dir = folder.Text; bool deep = sub.Checked; var doc = here.Checked ? shell.Document : null; string docName = shell.Tab?.FileName;
            if (here.Checked && doc == null) { state.Text = "No document is open."; Finish(); return; } if (doc == null) shell.Preferences.Set("search.folder", dir); state.Text = "Searching…";
            Task.Run(() =>
            {
                string error = null;
                try { if (doc != null) One(doc, null, docName, q, o, ct); else foreach (var f in Pdfs(dir, deep)) { ct.ThrowIfCancellationRequested(); try { using (var d = PdfEngine.Open(f)) One(d, f, Path.GetFileName(f), q, o, ct); } catch (PdfException) { } } }
                catch (OperationCanceledException) { return; } catch (Exception e) { error = e.Message + " "; }
                this.Post(() => { if (ct.IsCancellationRequested) return; state.Text = (error ?? "") + Summary(); Finish(); });
            });
        }
        void Finish() { cts = null; Ok.Text = "Search"; }
        static IEnumerable<string> Pdfs(string dir, bool deep)
        {
            var todo = new Stack<string>(); todo.Push(dir); if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("The folder does not exist.");
            while (todo.Count > 0) { var d = todo.Pop(); string[] f = new string[0], s = f; try { f = Directory.GetFiles(d, "*.pdf"); if (deep) s = Directory.GetDirectories(d); } catch (UnauthorizedAccessException) { } catch (IOException) { } foreach (var x in f) yield return x; foreach (var x in s.Reverse()) if ((File.GetAttributes(x) & FileAttributes.ReparsePoint) == 0) todo.Push(x); }
        }
        void One(IPdfDocument d, string path, string name, string q, SearchOptions o, CancellationToken ct)
        {
            // The window is updated a few times a second, however many hits there are.
            var batch = new List<SearchHit>(); TreeNode node = null; int sent = 0, total = 0, last = Environment.TickCount;
            void Flush(bool done)
            {
                var b = batch; batch = new List<SearchHit>(); int n = total, add = total - sent; sent = total; last = Environment.TickCount; if (add == 0 && !done) return;
                this.Post(() =>
                {
                    if (ct.IsCancellationRequested) return; found += add; if (n == 0) return;
                    tree.BeginUpdate();
                    if (node == null) { node = tree.Nodes.Add(name); node.Tag = path; }
                    var fresh = b.Take(ShownInAll - shown).Select(h => new TreeNode("p. " + (h.Page + 1) + "   " + (h.Context ?? "").Replace("\r", " ").Replace("\n", " ")) { Tag = h }).ToArray(); bool first = node.Nodes.Count == 0; shown += fresh.Length; node.Nodes.AddRange(fresh); node.Text = name + "  (" + n + ")";
                    if (done && n > node.Nodes.Count) node.Nodes.Add("… " + (n - node.Nodes.Count) + " more. Open the file and use Find to see them all.");
                    if (first && tree.Nodes.Count <= 5) node.Expand(); tree.EndUpdate();
                });
            }
            this.Post(() => { if (ct.IsCancellationRequested) return; files++; state.Text = "Searching " + name + "…"; });
            foreach (var h in d.Text.Search(q, o, 0, ct)) { ct.ThrowIfCancellationRequested(); total++; if (total <= ShownPerFile) batch.Add(h); if (unchecked(Environment.TickCount - last) > 200) Flush(false); if (total >= 50000) break; }
            Flush(true);
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { cts?.Cancel(); base.OnFormClosing(e); }
    }
    partial class MainForm
    {
        internal void PreferencesChanged(bool redraw) { SetCacheLimit(); Theme.Select(Preferences.Get("theme", "system")); Chrome(); foreach (var t in Tabs) if (redraw) t.View.InvalidateContent(null, true); else t.View.Canvas.Invalidate(); }
    }
}
