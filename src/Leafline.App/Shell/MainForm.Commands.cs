using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    partial class MainForm
    {
        readonly MenuStrip menu = new MenuStrip(); readonly ToolStrip toolbar = new ToolStrip(), groupBar = new ToolStrip();
        readonly List<AppCommand> commands = new List<AppCommand>(); readonly Dictionary<string, AppCommand> byId = new Dictionary<string, AppCommand>(); readonly Dictionary<Keys, AppCommand> shortcuts = new Dictionary<Keys, AppCommand>();
        ToolStripTextBox pageBox; ToolStripLabel pageCount; ToolStripComboBox zoomBox; bool updating, refreshQueued;
        static readonly string[] menuNames = { "&File", "&Edit", "&View", "&Tools", "&Sign", "&Window", "&Help" };
        // position of submenus inside their parent, on the same scale as AppCommand.Order
        static readonly Dictionary<string, int> submenuOrder = new Dictionary<string, int> { ["View/Rotate View"] = 100, ["View/Page Navigation"] = 101, ["View/Page Display"] = 102, ["View/Zoom"] = 103, ["View/Panes"] = 200, ["View/Show or Hide"] = 201, ["View/Page Colours"] = 300, ["View/Theme"] = 301 };

        // ---------- own commands ----------
        PdfViewerControl V => Tab.View;
        AppCommand Cmd(string id, string text, string where, int order, Action run, Keys key = Keys.None, string icon = null, bool doc = true, Func<bool> enabled = null, Func<bool> check = null, PdfPermissions needs = PdfPermissions.None, string bar = null)
        {
            var c = new AppCommand { Id = id, Text = text, Menu = where, Order = order, Shortcut = key, Icon = icon, NeedsDocument = doc, Requires = needs, ToolbarGroup = bar, ToolTip = Ui.Plain(text), Execute = h => run() };
            if (enabled != null) c.Enabled = h => enabled(); if (check != null) c.Checked = h => check(); return c;
        }
        IEnumerable<AppCommand> OwnCommands()
        {
            const Keys C = Keys.Control, S = Keys.Shift, A = Keys.Alt;
            yield return Cmd("file.open", "&Open…", "File", 100, OpenWithDialog, C | Keys.O, "open", false);
            yield return Cmd("file.reopensession", "Reopen Files from &Last Session", "File", 101, ReopenSession, doc: false, enabled: () => Preferences.List("session").Length > 0);
            yield return Cmd("file.reopenclosed", "Reopen Closed &Tab", "File", 102, ReopenClosed, A | S | Keys.T, doc: false, enabled: () => closed.Count > 0);
            yield return Cmd("file.save", "&Save", "File", 200, () => SaveTab(Tab, false), C | Keys.S, "save", enabled: () => Tab.Unsaved || Document.FilePath == null);
            yield return Cmd("file.saveas", "Save &As…", "File", 201, () => SaveTab(Tab, true), C | S | Keys.S, "saveas");
            yield return Cmd("file.savecopy", "Save a Cop&y…", "File", 202, SaveCopy, icon: "copy");
            yield return Cmd("file.revert", "&Revert", "File", 203, Revert, enabled: () => Document.IsModified && Document.FilePath != null && Tab.RecoveredFrom == null);
            yield return Cmd("file.close", "&Close", "File", 290, () => CloseTab(Tab), C | Keys.W, "close");
            yield return Cmd("file.closeall", "Close A&ll", "File", 291, () => { foreach (var t in tabs.Tabs.ToArray()) if (!CloseTab(t)) return; });
            yield return Cmd("file.folder", "Open Containing &Folder", "File", 292, () => ShowInFolder(Document.FilePath), icon: "folder", enabled: () => Document.FilePath != null);
            yield return Cmd("file.properties", "Propert&ies…", "File", 700, () => { V.CommitEditor(); using (var d = new PropertiesDialog(this, Document)) d.ShowDialog(this); }, C | Keys.D, "properties");
            yield return Cmd("file.print", "&Print…", "File", 701, () => { V.CommitEditor(); if (!Tools.RedactOps.ConfirmMarks(this, Document, "Printing")) return; using (var d = new PrintDialogEx(this, Tab)) d.ShowDialog(this); }, C | Keys.P, "print", needs: PdfPermissions.Print);
            yield return Cmd("file.exit", "E&xit", "File", 990, Close, C | Keys.Q, doc: false);

            yield return Cmd("edit.undo", "&Undo", "Edit", 100, () => { V.CommitEditor(); Document.Undo(); }, C | Keys.Z, "undo", enabled: () => Document.CanUndo);
            yield return Cmd("edit.redo", "&Redo", "Edit", 101, () => { V.CommitEditor(); Document.Redo(); }, C | S | Keys.Z, "redo", enabled: () => Document.CanRedo);
            yield return Cmd("edit.copy", "&Copy", "Edit", 200, () => Copy(V.SelectionTextWithProgress()), C | Keys.C, "copy", enabled: () => V.HasSelection, needs: PdfPermissions.Copy);
            yield return Cmd("edit.selectall", "Select &All", "Edit", 201, () => { if (Tab.Nav.Thumbnails?.Focused == true) Tab.Nav.Thumbnails.SelectAll(); else V.SelectAll(); }, C | Keys.A);
            yield return Cmd("edit.selectnone", "&Deselect All", "Edit", 202, () => V.TextSelection.Clear(), C | S | Keys.A, enabled: () => V.HasSelection);
            yield return Cmd("edit.snapshot", "Take a &Snapshot", "Edit", 203, () => Toggle<SnapshotTool>(), icon: "snapshot", check: () => V.Tool is SnapshotTool, needs: PdfPermissions.Copy);
            yield return Cmd("edit.find", "&Find…", "Edit", 290, () => { var s = V.HasSelection ? V.TextSelection.GetText() : null; Tab.Find.Open(s != null && s.Length < 100 && !s.Contains("\n") ? s : null); }, C | Keys.F, "find");
            yield return Cmd("edit.findselection", "Find This Text", null, 0, () => Tab.Find.Open(V.TextSelection.GetText()), icon: "find", enabled: () => V.HasSelection);
            yield return Cmd("edit.findnext", "Find &Next", "Edit", 291, () => Tab.Find.Step(1), Keys.F3);
            yield return Cmd("edit.findprevious", "Find Pre&vious", "Edit", 292, () => Tab.Find.Step(-1), S | Keys.F3);
            yield return Cmd("edit.search", "Advanced Sea&rch…", "Edit", 293, ShowSearch, C | S | Keys.F, "results", false);
            yield return Cmd("edit.preferences", "Pr&eferences…", "Edit", 990, () => { using (var d = new PreferencesDialog(this)) d.ShowDialog(this); }, C | Keys.K, "settings", false);

            yield return Cmd("view.rotateright", "Rotate View &Clockwise", "View/Rotate View", 100, () => V.ViewRotation += 90, C | S | Keys.Oemplus, "rotateright");
            yield return Cmd("view.rotateleft", "Rotate View Co&unterclockwise", "View/Rotate View", 101, () => V.ViewRotation -= 90, C | S | Keys.OemMinus, "rotateleft");
            const string N = "View/Page Navigation";
            yield return Cmd("view.first", "&First Page", N, 100, () => V.GoTo(0), icon: "first");
            yield return Cmd("view.previous", "&Previous Page", N, 101, () => V.StepRow(-1), icon: "prev", enabled: () => V.CurrentPage > 0);
            yield return Cmd("view.next", "&Next Page", N, 102, () => V.StepRow(1), icon: "next", enabled: () => V.CurrentPage < V.PageCount - 1);
            yield return Cmd("view.last", "&Last Page", N, 103, () => V.GoTo(V.PageCount - 1), icon: "last");
            yield return Cmd("view.goto", "&Go to Page…", N, 200, () => InputDialog.Ask(this, "Go to page", "Page (1 to " + V.PageCount + "):", (V.CurrentPage + 1).ToString(), GoToLabel), C | S | Keys.N);
            yield return Cmd("view.back", "Previous &View", N, 300, () => V.History(-1), A | Keys.Left, "back", enabled: () => V.CanGoBack);
            yield return Cmd("view.forward", "Next V&iew", N, 301, () => V.History(1), A | Keys.Right, "forward", enabled: () => V.CanGoForward);
            const string D = "View/Page Display";
            yield return Arrange("view.single", "&Single Page", 100, PageArrangement.Single, "singlepage"); yield return Arrange("view.continuous", "&Continuous", 101, PageArrangement.Continuous, "continuous");
            yield return Arrange("view.twoup", "&Two Pages", 102, PageArrangement.TwoUp, "twopage"); yield return Arrange("view.twocontinuous", "Two Pages C&ontinuous", 103, PageArrangement.TwoUpContinuous, "twocontinuous");
            yield return Cmd("view.cover", "Co&ver Page in Two-Page Views", D, 200, () => { V.Cover = !V.Cover; Preferences.SetFlag("cover", V.Cover); }, icon: "cover", check: () => V.Cover);
            yield return Cmd("view.autoscroll", "&Automatic Scrolling", D, 300, () => V.ToggleAutoScroll(), C | S | Keys.H, "autoscroll", check: () => V.AutoScrolling);
            const string Z = "View/Zoom";
            yield return Cmd("view.zoomin", "Zoom &In", Z, 100, () => V.ZoomStep(1), C | Keys.Oemplus, "zoomin"); yield return Cmd("view.zoomout", "Zoom &Out", Z, 101, () => V.ZoomStep(-1), C | Keys.OemMinus, "zoomout");
            yield return Cmd("view.zoomto", "Zoom &To…", Z, 102, () => InputDialog.Ask(this, "Zoom to", "Zoom (10 to 6400 %):", ZoomText(V.Zoom), t => { if (!ParseZoom(t, out var z)) return "Enter a number, such as 175."; V.SetZoom(z); return null; }), C | Keys.Y);
            yield return Cmd("view.marquee", "&Marquee Zoom", Z, 103, () => Toggle<MarqueeZoomTool>(), icon: "marquee", check: () => V.Tool is MarqueeZoomTool);
            yield return Fit("view.actual", "&Actual Size", 200, null, C | Keys.D1, "actualsize"); yield return Fit("view.fitpage", "Fit &Page", 201, ZoomMode.FitPage, C | Keys.D0, "fitpage"); yield return Fit("view.fitwidth", "Fit &Width", 202, ZoomMode.FitWidth, C | Keys.D2, "fitwidth");
            yield return Fit("view.fitheight", "Fit &Height", 203, ZoomMode.FitHeight, Keys.None, null); yield return Fit("view.fitvisible", "Fit &Visible Content", 204, ZoomMode.FitVisible, C | Keys.D3, "fitvisible");
            yield return Cmd("view.select", "S&elect Tool", "View", 150, () => V.Tool = null, icon: "select", check: () => V.Tool == null); yield return Cmd("view.hand", "&Hand Tool", "View", 151, () => { if (!(V.Tool is HandTool)) V.Tool = new HandTool(); }, icon: "hand", check: () => V.Tool is HandTool);
            int o = 100; foreach (var p in NavigationHost.All) { var d = p; yield return Cmd("pane." + d.Id, d.Title, "View/Panes", o++, () => Tab.Nav.Toggle(d.Id), icon: d.Icon, check: () => Tab.Nav.Open == d.Id); }
            yield return Cmd("pane.toggle", "Show or Hide &Navigation Pane", "View/Panes", 200, () => Tab.Nav.Toggle(), Keys.F4); yield return Cmd("pane.tools", "&Tools Pane", "View/Panes", 201, () => ToggleSidePane(), S | Keys.F4, doc: false, check: () => right.Visible);
            const string H = "View/Show or Hide"; yield return ShowHide("menubar", "&Menu Bar", 100, Keys.F9); yield return ShowHide("toolbar", "&Toolbars", 101, Keys.F8); yield return ShowHide("statusbar", "&Status Bar", 102, Keys.None);
            yield return Cmd("view.fields", "Highlight Form &Fields", H, 200, () => { Preferences.SetFlag("highlightFields", !Preferences.Flag("highlightFields", true)); V.Canvas.Invalidate(); }, check: () => V.HighlightFields);
            yield return Colour("&Normal", 100, PageColorMode.Normal); yield return Colour("Ni&ght", 101, PageColorMode.Night); yield return Colour("&Sepia", 102, PageColorMode.Sepia);
            yield return ThemeCommand("&Same as Windows", 100, "system"); yield return ThemeCommand("&Light", 101, "light"); yield return ThemeCommand("&Dark", 102, "dark");
            yield return Cmd("view.read", "&Read Mode", "View", 400, ToggleReadMode, C | Keys.H, "readmode", check: () => readMode); yield return Cmd("view.fullscreen", "F&ull Screen", "View", 401, ToggleFullScreen, C | Keys.L, "fullscreen", check: () => fullScreen);
            yield return Cmd("bookmarks.add", "Add &Bookmark", "Edit", 210, () => { Tab.Nav.Show("bookmarks"); Tab.Nav.Pane<BookmarksPane>()?.AddWhenReady(); }, C | Keys.B, "bookmarkadd", needs: PdfPermissions.Modify);

            yield return Cmd("window.next", "&Next Tab", "Window", 100, () => Cycle(1), C | Keys.Tab, enabled: () => tabs.Tabs.Count > 1); yield return Cmd("window.previous", "&Previous Tab", "Window", 101, () => Cycle(-1), C | S | Keys.Tab, enabled: () => tabs.Tabs.Count > 1);
            yield return Cmd("window.minimise", "&Minimise", "Window", 200, () => WindowState = FormWindowState.Minimized, doc: false); yield return Cmd("window.home", "&Home", "Window", 201, () => Activate(-1), icon: "home", doc: false);
            yield return Cmd("help.shortcuts", "&Keyboard Shortcuts", "Help", 100, () => { using (var d = new ShortcutsDialog(commands)) d.ShowDialog(this); }, Keys.F1, "help", false);
            yield return Cmd("help.about", "&About Leafline PDF", "Help", 900, () => { using (var d = new AboutDialog()) d.ShowDialog(this); }, icon: "info", doc: false);
        }
        AppCommand Arrange(string id, string text, int order, PageArrangement a, string icon) => Cmd(id, text, "View/Page Display", order, () => { V.Arrangement = a; Preferences.SetInt("arrangement", (int)a); }, icon: icon, check: () => V.Arrangement == a);
        AppCommand Fit(string id, string text, int order, ZoomMode? m, Keys key, string icon) => Cmd(id, text, "View/Zoom", order, () => { if (m.HasValue) V.SetZoom(m.Value); else V.SetZoom(1f); }, key, icon, check: () => m.HasValue ? V.ZoomMode == m : V.ZoomMode == ZoomMode.Custom && Math.Abs(V.Zoom - 1) < 0.001);
        AppCommand Colour(string text, int order, PageColorMode m) => Cmd("view.colours" + (int)m, text, "View/Page Colours", order, () => { Preferences.SetInt("pageColors", (int)m); foreach (var t in tabs.Tabs) t.View.ColorMode = m; }, doc: false, check: () => Preferences.Int("pageColors", 0) == (int)m);
        AppCommand ThemeCommand(string text, int order, string m) => Cmd("view.theme." + m, text, "View/Theme", order, () => { Preferences.Set("theme", m); Theme.Select(m); }, doc: false, check: () => Preferences.Get("theme", "system") == m);
        AppCommand ShowHide(string key, string text, int order, Keys k) => Cmd("view." + key, text, "View/Show or Hide", order, () => { Preferences.SetFlag(key, !Preferences.Flag(key, true)); Chrome(); }, k, doc: false, check: () => Preferences.Flag(key, true));
        void Toggle<T>() where T : IViewerTool, new() { V.Tool = V.Tool is T ? null : (IViewerTool)new T(); V.Canvas.Focus(); }
        void Cycle(int d) { int n = tabs.Tabs.Count; if (n > 0) Activate(((tabs.Active < 0 ? 0 : tabs.Active) + d + n) % n); }
        SearchWindow search;
        void ShowSearch() { if (search == null || search.IsDisposed) search = new SearchWindow(this); search.Show(this); search.Activate(); }

        /// <summary>Accepts a number or a page label. Returns an error text or null.</summary>
        string GoToLabel(string text)
        {
            text = text.Trim(); var labels = V.Labels; int p = labels == null ? -1 : Array.FindIndex(labels, l => string.Equals(l, text, StringComparison.OrdinalIgnoreCase));
            if (p < 0 && int.TryParse(text, out var n)) p = n - 1; if (p < 0 || p >= V.PageCount) return "There is no page “" + text + "” in this document (1 to " + V.PageCount + ").";
            V.GoTo(p); return null;
        }
        static string ZoomText(float z) => (z * 100).ToString("0.#", CultureInfo.CurrentCulture) + "%";
        static bool ParseZoom(string t, out float z) { z = 0; t = t.Replace("%", "").Trim(); if (!float.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && !float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return false; if (!(v > 0)) return false; z = Math.Max(PdfViewerControl.MinZoom, Math.Min(PdfViewerControl.MaxZoom, v / 100)); return true; }

        // ---------- registry ----------
        void BuildCommands()
        {
            foreach (var c in OwnCommands()) Register(c);
            foreach (var m in Features.Modules) try { foreach (var c in m.GetCommands()) Register(c); } catch (Exception e) { Program.Log(m.GetType() + ": " + e); }
            void Alias(Keys k, string id) { if (!shortcuts.ContainsKey(k) && byId.TryGetValue(id, out var c)) shortcuts[k] = c; }
            Alias(Keys.Control | Keys.F4, "file.close"); Alias(Keys.Control | Keys.G, "edit.findnext"); Alias(Keys.Control | Keys.Shift | Keys.G, "edit.findprevious"); Alias(Keys.Control | Keys.Add, "view.zoomin"); Alias(Keys.Control | Keys.Subtract, "view.zoomout"); Alias(Keys.Control | Keys.F6, "window.next");
            Alias(Keys.Control | Keys.NumPad0, "view.fitpage"); Alias(Keys.Control | Keys.NumPad1, "view.actual"); Alias(Keys.Control | Keys.NumPad2, "view.fitwidth"); Alias(Keys.Control | Keys.NumPad3, "view.fitvisible"); Alias(Keys.Control | Keys.Insert, "edit.copy"); Alias(Keys.Control | Keys.Shift | Keys.Add, "view.rotateright"); Alias(Keys.Control | Keys.Shift | Keys.Subtract, "view.rotateleft");
            menu.Name = "MainMenu"; menu.AccessibleName = "Main menu"; menu.Visible = Preferences.Flag("menubar", true);
            toolbar.Paint += (s, e) => { if (zoomBox != null && zoomBox.Visible) using (var p = new Pen(Theme.Current.Border)) e.Graphics.DrawRectangle(p, zoomBox.Bounds.X - 1, zoomBox.Bounds.Y - 1, zoomBox.Bounds.Width + 1, zoomBox.Bounds.Height + 1); };
            // A module may name a menu the shell does not know: it goes before Window.
            var names = menuNames.ToList(); foreach (var c in commands) { var n = c.Menu?.Split('/')[0]; if (!string.IsNullOrEmpty(n) && !names.Any(x => Ui.Plain(x) == n)) names.Insert(names.IndexOf("&Window"), n); }
            foreach (var n in names) { var top = new ToolStripMenuItem(n) { Name = "Menu_" + Ui.Plain(n) }; string key = Ui.Plain(n); top.DropDownItems.Add("-"); top.DropDownOpening += (s, e) => FillMenu(top, key); top.Available = commands.Any(c => c.Menu == key || c.Menu != null && c.Menu.StartsWith(key + "/", StringComparison.Ordinal)); menu.Items.Add(top); }
        }
        internal string ShortcutOwner(Keys k) => shortcuts.TryGetValue(k, out var c) ? c.Id : null;
        void Register(AppCommand c)
        {
            if (c?.Id == null || byId.ContainsKey(c.Id)) return; commands.Add(c); byId[c.Id] = c; if (c.Shortcut != Keys.None && !shortcuts.ContainsKey(c.Shortcut)) shortcuts[c.Shortcut] = c;
        }
        internal bool CanRun(AppCommand c)
        {
            if (c.NeedsDocument && Tab == null) return false; if (Tab != null && c.Requires != PdfPermissions.None && (Document.Permissions & c.Requires) != c.Requires) return false;
            try { return c.Enabled == null || c.Enabled(this); } catch { return false; }
        }
        bool IsChecked(AppCommand c) { try { return c.Checked != null && (!c.NeedsDocument || Tab != null) && c.Checked(this); } catch { return false; } }
        internal bool Run(string id) => byId.TryGetValue(id, out var c) && Run(c);
        bool Run(AppCommand c)
        {
            if (!CanRun(c)) return false;
            try { c.Execute(this); } catch (OperationCanceledException) { } catch (Exception e) { Program.Log(e.ToString()); ShowError(e.Message); }
            RefreshCommands(); return true;
        }
        internal IEnumerable<string> CommandIds => byId.Keys;

        // ---------- menus: filled when opened ----------
        void FillMenu(ToolStripMenuItem top, string path)
        {
            var old = top.DropDownItems.Cast<ToolStripItem>().ToArray(); top.DropDownItems.Clear(); foreach (var i in old) i.Dispose(); top.DropDown.Renderer = Theme.Renderer;
            var entries = new List<(int Order, int Index, ToolStripItem Item)>(); int n = 0; var subs = new HashSet<string>();
            foreach (var c in commands)
            {
                if (c.Menu == null) continue; if (c.Menu == path) { entries.Add((c.Order, n++, Item(c))); continue; }
                if (!c.Menu.StartsWith(path + "/", StringComparison.Ordinal)) continue; int cut = c.Menu.IndexOf('/', path.Length + 1); var sub = cut < 0 ? c.Menu : c.Menu.Substring(0, cut); if (!subs.Add(sub)) continue;
                var m = new ToolStripMenuItem(sub.Substring(path.Length + 1)) { Name = "Menu_" + sub }; m.DropDownItems.Add("-"); m.DropDownOpening += (s, e) => FillMenu(m, sub); entries.Add((submenuOrder.TryGetValue(sub, out var so) ? so : c.Menu == sub ? 100 + n : 100, n++, m));
            }
            if (path == "File")
            {
                int k = 0; foreach (var f in Preferences.Recent.Take(Math.Max(1, Math.Min(9, Preferences.Int("recentMenu", 5))))) { var file = f; k++; entries.Add((800, n++, new ToolStripMenuItem("&" + k + "  " + Shorten(f).Replace("&", "&&"), null, (s, e) => OpenFile(file)) { ToolTipText = f })); }
                if (k > 0) { entries.Add((801, n++, new ToolStripMenuItem("Show All Recent Files", null, (s, e) => Activate(-1)))); entries.Add((802, n++, new ToolStripMenuItem("Clear Recent Files", null, (s, e) => { Preferences.Set("recent", null); home?.RefreshList(); }))); }
            }
            if (path == "Window") for (int i = 0; i < tabs.Tabs.Count; i++) { int x = i; entries.Add((900, n++, new ToolStripMenuItem((i < 9 ? "&" + (i + 1) + "  " : "") + tabs.Tabs[i].Caption.Replace("&", "&&"), null, (s, e) => Activate(x)) { Checked = tabs.Tabs[i] == Tab })); }
            int last = -1; foreach (var e in entries.OrderBy(e => e.Order).ThenBy(e => e.Index)) { if (last >= 0 && e.Order / 100 != last) top.DropDownItems.Add(new ToolStripSeparator()); last = e.Order / 100; top.DropDownItems.Add(e.Item); }
            if (entries.Count == 0) top.DropDownItems.Add(new ToolStripMenuItem("(nothing here)") { Enabled = false });
        }
        static string Shorten(string path) { if (path.Length <= 60) return path; var f = Path.GetFileName(path); return f.Length > 55 ? f : Path.GetPathRoot(path) + "…\\" + f; }
        /// <summary>Also the plain keys that the page itself handles.</summary>
        static string KeyText(AppCommand c) { switch (c.Id) { case "view.first": return "Home"; case "view.last": return "End"; case "view.previous": return "Left"; case "view.next": return "Right"; default: return Ui.KeyText(c.Shortcut); } }
        ToolStripMenuItem Item(AppCommand c)
        {
            var i = new ToolStripMenuItem(c.Text) { Name = c.Id, ShortcutKeyDisplayString = KeyText(c), Enabled = CanRun(c), Checked = IsChecked(c), ToolTipText = c.ToolTip == Ui.Plain(c.Text) ? null : c.ToolTip };
            if (c.Id == "edit.undo" && i.Enabled && !string.IsNullOrEmpty(Document.UndoLabel)) i.Text += " " + Document.UndoLabel.Replace("&", "&&"); if (c.Id == "edit.redo" && i.Enabled && !string.IsNullOrEmpty(Document.RedoLabel)) i.Text += " " + Document.RedoLabel.Replace("&", "&&");
            if (c.Icon != null && !i.Checked) i.Image = Icons.Get(c.Icon, this.Px(16), Theme.Current); if (Tab != null && (Document.Permissions & c.Requires) != c.Requires) i.ToolTipText = "The author of this document does not allow this.";
            i.Click += (s, e) => Run(c); return i;
        }
        internal void AddCommands(ToolStripItemCollection to, params string[] ids) { foreach (var id in ids) if (id == "-") { if (to.Count > 0) to.Add(new ToolStripSeparator()); } else if (byId.TryGetValue(id, out var c)) { var i = Item(c); if (id == "edit.undo") i.Text = c.Text; to.Add(i); } }
        /// <summary>Page commands of the feature modules, for the thumbnail menu.</summary>
        internal void AddPageCommands(ToolStripItemCollection to)
        {
            var l = commands.Where(c => c.Id.StartsWith("page", StringComparison.Ordinal) && c.Menu != null && !c.Id.StartsWith("pane", StringComparison.Ordinal)).OrderBy(c => c.Menu).ThenBy(c => c.Order).ToArray(); int last = -1;
            foreach (var c in l) { if (last >= 0 && c.Order / 100 != last) to.Add(new ToolStripSeparator()); last = c.Order / 100; to.Add(Item(c)); } if (to.Count > 0) AddCommands(to, "-", "file.print");
        }

        // ---------- toolbars ----------
        static readonly (string Id, string Text, string Icon)[] groups = { ("comment", "Comment", "comments"), ("edit", "Edit", "edit"), ("pages", "Pages", "organize"), ("sign", "Sign", "sign") };
        void BuildToolbars()
        {
            updating = true; int s = this.Px(20); var t = Theme.Current;
            foreach (var b in new[] { toolbar, groupBar })
            {
                b.SuspendLayout(); foreach (var i in b.Items.Cast<ToolStripItem>().ToArray()) { b.Items.Remove(i); i.Dispose(); }
                b.Dock = DockStyle.Top; b.GripStyle = ToolStripGripStyle.Hidden; b.ImageScalingSize = new Size(s, s); b.Renderer = Theme.Renderer; b.BackColor = t.Window; b.ForeColor = t.Text; b.TabStop = true; b.Padding = new Padding(this.Px(6), this.Px(2), this.Px(6), this.Px(2)); b.CanOverflow = true; b.ShowItemToolTips = true;
            }
            toolbar.Name = "MainToolbar"; toolbar.AccessibleName = "Main toolbar"; groupBar.Name = "ToolGroupBar"; groupBar.AccessibleName = "Tool group";
            void Add(params string[] ids) { foreach (var id in ids) if (id == "-") toolbar.Items.Add(new ToolStripSeparator()); else toolbar.Items.Add(Button(byId[id])); }
            Add("file.open", "file.save", "file.print", "edit.find", "-", "edit.undo", "edit.redo", "-", "view.previous", "view.next");
            pageBox = new ToolStripTextBox { Name = "PageBox", AccessibleName = "Page number", AutoSize = false, Width = this.Px(46), TextBoxTextAlign = HorizontalAlignment.Center, BorderStyle = BorderStyle.FixedSingle, ToolTipText = "Page (Ctrl+Shift+N)", BackColor = t.Field, ForeColor = t.Text };
            pageBox.KeyDown += (x, e) => { if (e.KeyCode == Keys.Return) { e.SuppressKeyPress = true; if (Tab == null) return; var err = GoToLabel(pageBox.Text); if (err != null) { SetStatus(err); System.Media.SystemSounds.Beep.Play(); pageBox.SelectAll(); } else V.Canvas.Focus(); } else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Tab?.View.Canvas.Focus(); } }; pageBox.GotFocus += (x, e) => this.Post(() => pageBox.SelectAll()); pageBox.LostFocus += (x, e) => ViewMoved();
            pageCount = new ToolStripLabel("/ 0") { Name = "PageCount" }; toolbar.Items.Add(pageBox); toolbar.Items.Add(pageCount); Add("-", "view.select", "view.hand", "-", "view.zoomout");
            zoomBox = new ToolStripComboBox { Name = "ZoomBox", AccessibleName = "Zoom", AutoSize = false, Width = this.Px(92), DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat, ToolTipText = "Zoom (Ctrl+Y)", BackColor = t.Field, ForeColor = t.Text, MaxDropDownItems = 20 };
            zoomBox.Items.AddRange(PdfViewerControl.Presets.Select(z => (object)ZoomText(z)).ToArray()); foreach (var f in fits) zoomBox.Items.Add(f.Item1);
            zoomBox.SelectedIndexChanged += (x, e) => { if (!updating && Tab != null && zoomBox.SelectedItem != null) { ApplyZoom((string)zoomBox.SelectedItem); V.Canvas.Focus(); } }; zoomBox.KeyDown += (x, e) => { if (e.KeyCode == Keys.Return && Tab != null) { e.SuppressKeyPress = true; ApplyZoom(zoomBox.Text); V.Canvas.Focus(); } else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Tab?.View.Canvas.Focus(); } }; zoomBox.LostFocus += (x, e) => ViewMoved();
            toolbar.Items.Add(zoomBox); Add("view.zoomin", "view.fitwidth", "view.fitpage", "view.read");
            foreach (var c in commands.Where(c => c.ToolbarGroup == "main").OrderBy(c => c.Order)) toolbar.Items.Add(Button(c));
            string open = Preferences.Get("toolgroup", "comment"); bool any = false; ToolStripItem prev = null;
            foreach (var g in groups.Reverse())
            {
                if (!commands.Any(c => c.ToolbarGroup == g.Id)) continue; any = true;
                var b = new ToolStripButton(g.Text, Icons.Get(g.Icon, s, t)) { Name = "Group_" + g.Id, Checked = open == g.Id, Alignment = ToolStripItemAlignment.Right, ImageScaling = ToolStripItemImageScaling.None, ToolTipText = g.Text + " tools", Tag = "group", DisplayStyle = ToolStripItemDisplayStyle.ImageAndText, Overflow = ToolStripItemOverflow.AsNeeded }; string id = g.Id; b.Click += (x, e) => { Preferences.Set("toolgroup", open == id ? "none" : id); this.Post(() => { BuildToolbars(); RefreshNow(); ViewMoved(); }); }; toolbar.Items.Add(b); prev = b;
            }
            if (any)
            {
                int last = -1; foreach (var c in commands.Where(c => c.ToolbarGroup == open).OrderBy(c => c.Menu).ThenBy(c => c.Order)) { if (last >= 0 && c.Order / 100 != last) groupBar.Items.Add(new ToolStripSeparator()); last = c.Order / 100; groupBar.Items.Add(Button(c)); }
            }
            toolbar.ResumeLayout(true); groupBar.ResumeLayout(true); bool bars = !readMode && !fullScreen && Preferences.Flag("toolbar", true); toolbar.Visible = bars; groupBar.Visible = bars && groupBar.Items.Count > 0; // Control.Visible reads false until the window is shown if (IsHandleCreated) FixOrder();
            Native.DarkControl(zoomBox.ComboBox, t.Dark); ComboPainter.Attach(zoomBox.ComboBox); updating = false; UpdateItems(); ViewMoved();
        }
        static readonly (string, ZoomMode)[] fits = { ("Fit page", ZoomMode.FitPage), ("Fit width", ZoomMode.FitWidth), ("Fit height", ZoomMode.FitHeight), ("Fit visible", ZoomMode.FitVisible) };
        void ApplyZoom(string text)
        {
            foreach (var f in fits) if (string.Equals(f.Item1, text.Trim(), StringComparison.CurrentCultureIgnoreCase)) { V.SetZoom(f.Item2); return; }
            if (ParseZoom(text, out var z)) V.SetZoom(z); else { SetStatus("Enter a zoom value such as 137."); ViewMoved(); }
        }
        ToolStripButton Button(AppCommand c)
        {
            int s = this.Px(20); string key = KeyText(c), tip = Ui.Plain(string.IsNullOrEmpty(c.ToolTip) ? c.Text : c.ToolTip); var b = new ToolStripButton { Name = c.Id, Tag = c, DisplayStyle = ToolStripItemDisplayStyle.Image, Image = Icons.Get(c.Icon ?? c.Id, s, Theme.Current), ImageScaling = ToolStripItemImageScaling.None, Padding = new Padding(this.Px(3)), AccessibleName = Ui.Plain(c.Text), ToolTipText = tip + (key == "" ? "" : " (" + key + ")") };
            b.Click += (x, e) => Run(c); return b;
        }

        // ---------- state ----------
        public void RefreshCommands()
        {
            if (InvokeRequired) { this.Post(RefreshCommands); return; } if (refreshQueued) return; if (!IsHandleCreated) return; refreshQueued = true; this.Post(RefreshNow);
        }
        void RefreshNow() { refreshQueued = false; if (IsDisposed) return; UpdateItems(); UpdateTitle(); }
        void UpdateItems()
        {
            foreach (var bar in new[] { toolbar, groupBar }) foreach (ToolStripItem i in bar.Items) if (i.Tag is AppCommand c) { bool on = CanRun(c); if (i.Enabled != on) i.Enabled = on; var b = (ToolStripButton)i; bool ch = IsChecked(c); if (b.Checked != ch) b.Checked = ch; }
            bool doc = Tab != null; if (pageBox != null) { pageBox.Enabled = zoomBox.Enabled = pageCount.Enabled = doc; }
        }
        int shownPage = -2; ZoomMode shownMode;
        void ViewMoved()
        {
            if (pageBox == null) return; updating = true;
            if (Tab == null) { if (pageBox.Text != "") pageBox.Text = ""; if (zoomBox.Text != "") zoomBox.Text = ""; pageCount.Text = "/ 0"; statusInfo.Text = ""; shownPage = -2; }
            else
            {
                var v = Tab.View; int p = v.CurrentPage; string label = v.Labels != null && p < v.Labels.Length ? v.Labels[p] : null; string text = string.IsNullOrEmpty(label) ? (p + 1).ToString() : label, count = label != null && label != (p + 1).ToString() ? "(" + (p + 1) + " of " + v.PageCount + ")" : "/ " + v.PageCount;
                if (!pageBox.Focused && pageBox.Text != text) pageBox.Text = text; if (pageCount.Text != count) pageCount.Text = count; string z = ZoomText(v.Zoom); if (!zoomBox.Focused && zoomBox.Text != z) { zoomBox.SelectedIndex = -1; zoomBox.Text = z; }
                if (v.PageCount > 0) { var s = v.PageSize(p); string size = RegionInfo.CurrentRegion.IsMetric ? (s.Width * 25.4 / 72).ToString("0") + " × " + (s.Height * 25.4 / 72).ToString("0") + " mm" : (s.Width / 72).ToString("0.##") + " × " + (s.Height / 72).ToString("0.##") + " in"; if (statusInfo.Text != size) statusInfo.Text = size; }
                if (p != shownPage || v.ZoomMode != shownMode) { shownPage = p; shownMode = v.ZoomMode; RefreshCommands(); }
            }
            updating = false;
        }

        // ---------- keyboard ----------
        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            var focus = FocusedChild(this); bool typing = focus is TextBoxBase || focus is ComboBox || focus is DataGridView || (focus is TreeView tv && tv.SelectedNode?.IsEditing == true) || focus is UpDownBase; var code = key & Keys.KeyCode; bool plain = (key & (Keys.Control | Keys.Alt)) == 0;
            if (typing && ((plain && !(code >= Keys.F1 && code <= Keys.F24)) || TextKey(key))) return base.ProcessCmdKey(ref msg, key);
            if (shortcuts.TryGetValue(key, out var c)) { if (c.Id == "edit.selectall" && Tab == null) return base.ProcessCmdKey(ref msg, key); Run(c); return true; }
            if (plain && Preferences.Flag("singleKeys", false) && Tab?.View.Canvas.Focused == true) { string id = key == Keys.H ? "view.hand" : key == Keys.V ? "view.select" : key == Keys.Z ? "view.marquee" : null; if (id != null) { Run(id); return true; } }
            if (key == Keys.F6) { CycleFocus(1); return true; } if (key == (Keys.Shift | Keys.F6)) { CycleFocus(-1); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }
        static bool TextKey(Keys k) { if ((k & Keys.Alt) != 0) return false; switch (k & Keys.KeyCode) { case Keys.A: case Keys.C: case Keys.V: case Keys.X: case Keys.Z: case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: case Keys.Back: case Keys.Delete: case Keys.Insert: return true; } return false; }
        static Control FocusedChild(Control c) { while (c is ContainerControl k && k.ActiveControl != null && k.ActiveControl != c) c = k.ActiveControl; if (c != null && c.Focused) return c; foreach (Control i in c.Controls) if (i.ContainsFocus) return FocusedChild(i); return c; }
        /// <summary>F6 moves between the toolbar, navigation pane, page and tools pane.</summary>
        void CycleFocus(int d)
        {
            var stops = new List<Control> { toolbar }; if (Tab == null) stops.Add(home); else { stops.Add(Tab.Nav.Strip); if (Tab.Nav.Open != "") stops.Add(Tab.Nav.Content); stops.Add(Tab.View.Canvas); if (right.Visible) stops.Add(right); } stops.RemoveAll(s => s == null || !s.Visible); if (stops.Count == 0) return;
            int i = stops.FindIndex(s => s.ContainsFocus); var next = stops[((i < 0 ? 0 : i + d) + stops.Count) % stops.Count]; if (!next.Focus() || !next.ContainsFocus) next.SelectNextControl(next, true, true, true, false); if (next is ToolStrip ts) ts.Focus();
        }
    }
}
