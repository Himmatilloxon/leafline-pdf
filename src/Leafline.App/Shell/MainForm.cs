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
    /// <summary>Main window. Other parts: Files (open, save, session), Commands (menus, toolbars, shortcuts).</summary>
    internal sealed partial class MainForm : Form, IAppHost
    {
        internal readonly FileSettings Preferences; readonly TabStrip tabs = new TabStrip(); readonly Panel body = new Panel(), right = new Panel(); readonly Splitter rightSplitter = new Splitter(); HomeView home;
        readonly StatusStrip status = new StatusStrip(); readonly ToolStripStatusLabel statusText = new ToolStripStatusLabel(), statusInfo = new ToolStripStatusLabel();
        readonly Dictionary<string, Control> sidePanes = new Dictionary<string, Control>(); readonly ToolStrip sideBar = new ToolStrip(); string openSide = "";
        readonly bool offscreen; bool readMode, fullScreen; FormBorderStyle oldBorder; FormWindowState oldState; Rectangle oldBounds;
        internal bool IsLowMemory { get; private set; }

        public Form Window => this;
        public IPdfDocument Document => Tab?.Document;
        public IDocumentView View => Tab?.View;
        public AppSettings Settings => Preferences;
        public event EventHandler ActiveDocumentChanged;
        internal DocumentTab Tab { get; private set; }
        internal IReadOnlyList<DocumentTab> Tabs => tabs.Tabs;

        /// <param name="opening">a file is about to be shown, so the home page can wait</param>
        public MainForm(FileSettings settings, bool hidden, bool opening = false)
        {
            Ui.SetDispatcher(this); Preferences = settings; offscreen = hidden; Text = "Leafline PDF"; Name = "LeaflineMain"; Icon = Icons.App; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.None; KeyPreview = true; AllowDrop = true;
            StartPosition = FormStartPosition.Manual; SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            SuspendLayout(); SetCacheLimit(); BuildCommands();
            body.Dock = DockStyle.Fill; body.Name = "Body"; body.AccessibleName = "Document area"; right.Dock = DockStyle.Right; right.Visible = false; right.Name = "ToolsPane"; right.AccessibleName = "Tools pane"; rightSplitter.Dock = DockStyle.Right; rightSplitter.Visible = false; rightSplitter.TabStop = false; rightSplitter.AccessibleName = "Tools pane splitter";
            sideBar.Dock = DockStyle.Top; sideBar.GripStyle = ToolStripGripStyle.Hidden; sideBar.Name = "ToolsPaneTabs"; right.Controls.Add(sideBar);
            rightSplitter.SplitterMoved += (s, e) => Preferences.SetInt("side.width", right.Width * 96 / DeviceDpi);
            tabs.Dock = DockStyle.Top; tabs.Selected += Activate; tabs.CloseClicked += i => CloseTab(tabs.Tabs[i]); tabs.MenuRequested += TabMenu; tabs.PagesHeld += i => { Activate(i); tabs.Tabs[i].Nav.Show("pages"); };
            status.SizingGrip = false; status.Name = "StatusBar"; status.AccessibleName = "Status bar"; statusTimer.Tick += (s, e) => { statusTimer.Stop(); statusText.Text = ""; }; statusText.Spring = true; statusText.TextAlign = ContentAlignment.MiddleLeft; statusText.Name = "StatusText"; statusInfo.Name = "PageSize"; status.Items.Add(statusText); status.Items.Add(statusInfo); status.Visible = Preferences.Flag("statusbar", true);
            Controls.Add(body); Controls.Add(rightSplitter); Controls.Add(right); Controls.Add(groupBar); Controls.Add(toolbar); Controls.Add(tabs); Controls.Add(menu); Controls.Add(status); MainMenuStrip = menu;
            Place(); ApplyMetrics(false); if (!opening) ShowHome(true); ApplyTheme(); ResumeLayout(true); Theme.Changed += ApplyTheme; RefreshNow();
        }
        protected override bool ShowWithoutActivation => offscreen;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; if (offscreen) p.ExStyle |= 0x08000080; return p; } } // no activate, tool window

        void SetCacheLimit()
        {
            long ram = Native.PhysicalMemory();
            IsLowMemory = ram <= 4600L << 20; int mb = Preferences.Int("cacheMb", 0); BitmapCache.Shared.Limit = (long)(mb > 0 ? Math.Max(32, Math.Min(1024, mb)) : IsLowMemory ? 48 : ram <= 9L << 30 ? 64 : 80) << 20;
        }

        // ---------- window ----------
        void Place()
        {
            MinimumSize = new Size(this.Px(480), this.Px(320));
            var v = (Preferences.Get("window") ?? "").Split(',').Select(s => int.TryParse(s, out var n) ? n : int.MinValue).ToArray();
            if (offscreen) { Bounds = new Rectangle(-32000, -32000, this.Px(1100), this.Px(720)); return; }
            var area = Screen.PrimaryScreen.WorkingArea; var r = new Rectangle(area.X + area.Width / 10, area.Y + area.Height / 16, area.Width * 8 / 10, area.Height * 7 / 8);
            if (v.Length == 5 && v.All(n => n != int.MinValue)) { var saved = new Rectangle(v[0], v[1], v[2], v[3]); if (Screen.AllScreens.Any(s => { var i = Rectangle.Intersect(s.WorkingArea, saved); return i.Width > 200 && i.Height > 150; })) r = saved; if (v[4] == 1) WindowState = FormWindowState.Maximized; }
            Bounds = r;
        }
        void SavePlacement() { if (offscreen) return; var r = fullScreen ? oldBounds : WindowState == FormWindowState.Normal ? Bounds : RestoreBounds; bool max = (fullScreen ? oldState : WindowState) == FormWindowState.Maximized; Preferences.Set("window", r.X + "," + r.Y + "," + r.Width + "," + r.Height + "," + (max ? 1 : 0)); }
        void ApplyMetrics(bool bars = true) { tabs.Height = this.Px(34); rightSplitter.Width = this.Px(4); right.Width = this.Px(Math.Max(180, Preferences.Int("side.width", 280))); if (bars) BuildToolbars(); }
        protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); ApplyMetrics(false); ApplyTheme(); }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e); if (Tab != null) Tab.View.RenderingEnabled = WindowState != FormWindowState.Minimized;
        }
        void ApplyTheme()
        {
            if (IsDisposed) return; Theme.Apply(this); var t = Theme.Current; body.BackColor = t.Canvas; rightSplitter.BackColor = t.Border; right.BackColor = t.Window; home?.ApplyTheme(); BuildToolbars();
            foreach (var d in tabs.Tabs) { d.Nav.ApplyTheme(); d.Find.ApplyTheme(); d.BackColor = t.Window; }
            foreach (ToolStripItem i in sideBar.Items) if (i.Tag is string n) i.Image = Icons.Get(n, this.Px(18), t);
        }

        // ---------- tabs ----------
        internal void ShowHome(bool on)
        {
            if (on && home == null) { home = new HomeView(this) { Dock = DockStyle.Fill }; body.Controls.Add(home); home.ApplyTheme(); }
            if (home != null) home.Visible = on;
        }
        internal void Activate(int index)
        {
            var next = index >= 0 && index < tabs.Tabs.Count ? tabs.Tabs[index] : null; tabs.Active = next == null ? -1 : index;
            if (next == Tab && next != null) { next.View.Canvas.Focus(); return; }
            var old = Tab; if (old != null && !old.IsDisposed) { old.View.CommitEditor(); old.View.RenderingEnabled = false; }
            body.SuspendLayout(); Tab = next; if (next != null) { next.Visible = true; next.BringToFront(); }
            ShowHome(next == null); if (old != null && !old.IsDisposed) old.Visible = false; body.ResumeLayout(true);
            if (next != null) { next.View.RenderingEnabled = WindowState != FormWindowState.Minimized; next.View.Canvas.Focus(); if (readMode) next.Nav.SetVisible(false); }
            SetStatus(""); UpdateTitle(); ActiveDocumentChanged?.Invoke(this, EventArgs.Empty); RefreshNow(); ViewMoved();
        }
        void UpdateTitle() { Text = Tab == null ? "Leafline PDF" : Tab.Caption + " - Leafline PDF"; tabs.Invalidate(); }
        internal void DocumentStateChanged(DocumentTab t) { if (t.IsDisposed) return; UpdateTitle(); RefreshCommands(); ScheduleRecovery(); if (t == Tab) ViewMoved(); }
        void TabMenu(int i, Point at)
        {
            var t = tabs.Tabs[i]; var m = new ContextMenuStrip { Renderer = Theme.Renderer };
            m.Items.Add("Close", null, (s, e) => CloseTab(t)); m.Items.Add("Close others", null, (s, e) => { foreach (var o in tabs.Tabs.Where(x => x != t).ToArray()) if (!CloseTab(o)) return; });
            m.Items.Add("Reopen closed tab", null, (s, e) => ReopenClosed()).Enabled = closed.Count > 0; m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Open containing folder", null, (s, e) => ShowInFolder(t.Document.FilePath)).Enabled = t.Document.FilePath != null; m.Items.Add("Copy path", null, (s, e) => Copy(t.Document.FilePath)).Enabled = t.Document.FilePath != null;
            m.Closed += (s, e) => this.Post(m.Dispose); m.Show(tabs, at);
        }

        void FixOrder() { int i = 0; foreach (var c in new Control[] { body, rightSplitter, right, groupBar, toolbar, tabs, menu, status }) Controls.SetChildIndex(c, i++); }

        // ---------- right-hand pane ----------
        public void ShowSidePane(string title)
        {
            var p = Features.SidePanes.FirstOrDefault(x => string.Equals(x.Title, title, StringComparison.OrdinalIgnoreCase)); if (p == null) return;
            if (sideBar.Items.Count == 0)
            {
                foreach (var d in Features.SidePanes) { var b = new ToolStripButton(d.Title, Icons.Get(d.Icon, this.Px(18), Theme.Current)) { Tag = d.Icon, Name = "Side_" + d.Title, ImageScaling = ToolStripItemImageScaling.None }; string n = d.Title; b.Click += (s, e) => ShowSidePane(n); sideBar.Items.Add(b); }
                var close = new ToolStripButton { Image = Icons.Get("close", this.Px(16), Theme.Current), Tag = "close", Alignment = ToolStripItemAlignment.Right, DisplayStyle = ToolStripItemDisplayStyle.Image, ImageScaling = ToolStripItemImageScaling.None, ToolTipText = "Close pane (Shift+F4)", AccessibleName = "Close pane" }; close.Click += (s, e) => ToggleSidePane(false); sideBar.Items.Add(close);
            }
            if (!sidePanes.TryGetValue(p.Title, out var c)) { c = p.CreateControl(this); c.Dock = DockStyle.Fill; sidePanes[p.Title] = c; right.Controls.Add(c); c.BringToFront(); Theme.Apply(c); }
            foreach (var o in sidePanes.Values) o.Visible = o == c; openSide = p.Title; foreach (var b in sideBar.Items.OfType<ToolStripButton>()) b.Checked = b.Name == "Side_" + p.Title;
            if (!readMode && !fullScreen) right.Visible = rightSplitter.Visible = true; FixOrder(); c.Focus(); RefreshCommands();
        }
        internal bool SidePaneOpen => right.Visible;
        internal void ToggleSidePane(bool? on = null)
        {
            bool show = on ?? !right.Visible; if (show) { if (openSide == "") openSide = Features.SidePanes.FirstOrDefault()?.Title ?? ""; if (openSide != "") ShowSidePane(openSide); else SetStatus("There are no tool panes."); }
            else { right.Visible = rightSplitter.Visible = false; Tab?.View.Canvas.Focus(); RefreshCommands(); }
        }

        // ---------- read mode, full screen ----------
        bool savedRight;
        void Chrome()
        {
            bool clean = readMode || fullScreen; SuspendLayout(); menu.Visible = !fullScreen && Preferences.Flag("menubar", true); tabs.Visible = !fullScreen; toolbar.Visible = !clean && Preferences.Flag("toolbar", true); groupBar.Visible = toolbar.Visible && groupBar.Items.Count > 0; status.Visible = !clean && Preferences.Flag("statusbar", true);
            if (clean) { if (right.Visible) savedRight = true; right.Visible = rightSplitter.Visible = false; } else if (savedRight) { savedRight = false; right.Visible = rightSplitter.Visible = true; }
            foreach (var t in tabs.Tabs) t.Nav.SetVisible(!clean); FixOrder(); ResumeLayout(true); RefreshCommands();
        }
        internal bool ReadMode => readMode;
        internal bool IsFullScreen => fullScreen;
        internal void ToggleReadMode() { if (fullScreen) ToggleFullScreen(); readMode = !readMode; Chrome(); Tab?.View.Canvas.Focus(); }
        internal void ToggleFullScreen()
        {
            if (Tab == null) return; var v = Tab.View; fullScreen = !fullScreen; SuspendLayout();
            if (fullScreen)
            {
                if (Tab.Find.Visible) Tab.Find.CloseBar(); oldBorder = FormBorderStyle; oldState = WindowState; oldBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds; var screen = Screen.FromControl(this).Bounds;
                Chrome(); if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal; FormBorderStyle = FormBorderStyle.None; Bounds = screen; ResumeLayout(true); v.Presentation = true;
            }
            else { FormBorderStyle = oldBorder; Bounds = oldBounds; WindowState = oldState; Chrome(); ResumeLayout(true); v.Presentation = false; }
            v.Canvas.Focus();
        }
        /// <summary>Esc in the page view.</summary>
        internal bool LeaveModes() { if (fullScreen) { ToggleFullScreen(); return true; } if (readMode) { ToggleReadMode(); return true; } if (Tab?.Find.Visible == true) { Tab.Find.CloseBar(); return true; } return false; }

        // ---------- host services ----------
        public void SetStatus(string text) { if (InvokeRequired) { this.Post(() => SetStatus(text)); return; } text = (text ?? "").Replace("&", "&&"); if (statusText.Text != text) statusText.Text = text; statusTimer.Stop(); if (text != "") statusTimer.Start(); }
        /// <summary>Messages disappear by themselves; the timer runs only while one is shown.</summary>
        readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer { Interval = 6000 };
        public void ShowError(string message)
        {
            if (InvokeRequired) { this.Post(() => ShowError(message)); return; }
            if (offscreen) { Console.Error.WriteLine(message); Program.Log(message); return; }
            MessageBox.Show(ActiveForm ?? this, message, "Leafline PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        public bool RunWithProgress(string title, Action<IProgress<double>, CancellationToken> work) => RunWork(title, work, true);
        /// <summary>For a short change that has to finish, because stopping it would lose what the user typed.</summary>
        internal void RunToEnd(string title, Action work) => RunWork(title, (p, ct) => work(), false);
        private bool RunWork(string title, Action<IProgress<double>, CancellationToken> work, bool canCancel)
        {
            using (var cts = new CancellationTokenSource())
            {
                double value = -1; var progress = new DirectProgress(v => value = v); var task = Task.Run(() => work(progress, cts.Token));
                try { task.Wait(120); } catch (AggregateException) { }
                if (!task.IsCompleted) using (var d = new ProgressDialog(title, task, () => value, canCancel ? cts : null)) d.ShowDialog(ActiveForm ?? this);
                try { task.GetAwaiter().GetResult(); return true; } catch (OperationCanceledException) { return false; }
            }
        }
        sealed class DirectProgress : IProgress<double> { readonly Action<double> a; public DirectProgress(Action<double> set) { a = set; } public void Report(double v) => a(v); }

        internal void Copy(string text) { if (string.IsNullOrEmpty(text)) return; try { Clipboard.SetDataObject(text, true, 5, 60); } catch (System.Runtime.InteropServices.ExternalException) { ShowError("Another program is using the clipboard. Try again."); } }
        internal void Copy(Bitmap image) { try { Clipboard.SetDataObject(new DataObject(DataFormats.Bitmap, new Bitmap(image)), true, 5, 60); } catch (System.Runtime.InteropServices.ExternalException) { ShowError("Another program is using the clipboard. Try again."); } }
        internal void ShowInFolder(string file)
        {
            if (file == null) return; if (!File.Exists(file)) { ShowError("The file no longer exists:\n" + file); return; }
            System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"")?.Dispose();
        }
        /// <summary>Asks before opening a web or mail address. Other schemes (file, javascript, launch actions) are never opened.</summary>
        internal void OpenLink(string address)
        {
            if (address.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) address = "http://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || !(u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "mailto")) { ShowError("This link was blocked because it does not lead to a web page or e-mail address:\n\n" + (address.Length > 300 ? address.Substring(0, 300) + "…" : address)); return; }
            string site = u.Scheme == "mailto" ? "mailto" : u.IdnHost.ToLowerInvariant(); var allowed = Preferences.List("sites.allow");
            if (!allowed.Contains(site)) using (var d = new LinkDialog(u.AbsoluteUri, site)) { if (d.ShowDialog(this) != DialogResult.OK) return; if (d.Remember) Preferences.SetList("sites.allow", allowed.Concat(new[] { site })); }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); } catch (Exception e) { ShowError("The link could not be opened: " + e.Message); }
        }
        /// <summary>Tests answer questions here: title, text, result.</summary>
        internal Func<string, string, bool> Answer;
        /// <summary>OK or Cancel; Cancel is the default button. Off screen the answer is yes, because nobody can press a button.</summary>
        internal bool Ask(string title, string text, IWin32Window owner = null)
        {
            if (Answer != null) return Answer(title, text); if (offscreen) { Program.Log(title + ": " + text); return true; }
            return MessageBox.Show(owner ?? this, text, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }
        internal void Tell(string title, string text, IWin32Window owner = null)
        {
            if (Answer != null) { Answer(title, text); return; } if (offscreen) { Program.Log(title + ": " + text); return; }
            MessageBox.Show(owner ?? this, text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        /// <summary>Says once per document what changing a signed document means. Ordinary saves add the changes behind the signed content.</summary>
        internal bool ConfirmSignatureChange() => ConfirmSignatureChange(Tab);
        bool ConfirmSignatureChange(DocumentTab t)
        {
            if (t == null || t.SignatureAccepted || !t.Document.HasSignatures) return true;
            return t.SignatureAccepted = Ask("Signed document", "This document is digitally signed. Your changes are saved after the signed content, so the version that was signed can still be verified. Readers will show that the document was changed after signing, and may not accept changes that the signer did not allow.\n\nContinue?");
        }

        // ---------- drag and drop, handoff ----------
        protected override void OnDragEnter(DragEventArgs e) { e.Effect = Dropped(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; base.OnDragEnter(e); }
        protected override void OnDragDrop(DragEventArgs e) { base.OnDragDrop(e); OpenDropped(e); }
        internal void OpenDropped(DragEventArgs e) { var f = Dropped(e); this.Post(() => { base.Activate(); foreach (var p in f) OpenFile(p); }); }
        internal static string[] Dropped(DragEventArgs e) => (e.Data.GetData(DataFormats.FileDrop) as string[] ?? new string[0]).Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToArray();
        internal void Receive(string[] files)
        {
            if (WindowState == FormWindowState.Minimized) Native.ShowWindow(Handle, Native.SW_RESTORE); base.Activate(); foreach (var f in files) OpenFile(f);
        }
    }

    internal sealed class ProgressDialog : Form
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 60 }; readonly Task task;
        public ProgressDialog(string title, Task work, Func<double> value, CancellationTokenSource cts)
        {
            task = work; Text = title; Name = "Progress"; AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = SystemFonts.MessageBoxFont; FormBorderStyle = FormBorderStyle.FixedDialog; ControlBox = false; MinimizeBox = MaximizeBox = false; ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(380, 104); Opacity = 0;
            var label = new Label { Text = title + "…", AutoEllipsis = true, Bounds = new Rectangle(16, 14, 348, 20) }; var bar = new ProgressBar { Bounds = new Rectangle(16, 38, 348, 14), Style = ProgressBarStyle.Marquee, AccessibleName = "Progress" }; var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(276, 64, 88, 28), Name = "Cancel" };
            cancel.Click += (s, e) => { cts.Cancel(); cancel.Enabled = false; label.Text = "Stopping…"; }; CancelButton = cancel; cancel.DialogResult = DialogResult.None; cancel.Visible = cancel.Enabled = cts != null; Controls.AddRange(new Control[] { label, bar, cancel });
            int start = Environment.TickCount; timer.Tick += (s, e) =>
            {
                if (task.IsCompleted) { timer.Stop(); DialogResult = DialogResult.OK; return; } if (Opacity == 0 && unchecked(Environment.TickCount - start) > 250) Opacity = 1;
                double v = value(); if (v >= 0) { if (bar.Style != ProgressBarStyle.Continuous) bar.Style = ProgressBarStyle.Continuous; bar.Value = Math.Max(0, Math.Min(100, (int)(v * 100))); }
            };
            Theme.Apply(this); timer.Start();
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { if (!task.IsCompleted) e.Cancel = true; base.OnFormClosing(e); }
        protected override void Dispose(bool d) { if (d) timer.Dispose(); base.Dispose(d); }
    }
}
