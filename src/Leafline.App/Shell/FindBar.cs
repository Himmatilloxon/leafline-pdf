using System;
using System.Drawing;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    internal sealed class FindBar : Panel
    {
        readonly MainForm shell; readonly DocumentTab tab; readonly TextBox box = new TextBox(); readonly Label info = new Label(); readonly ToolStrip strip = new ToolStrip(); readonly Timer typing = new Timer { Interval = 280 };
        readonly ToolStripMenuItem matchCase, wholeWord, comments, bookmarks, highlight; bool go;
        public SearchSession Session { get; private set; } public SearchHit Current { get; private set; }
        public event Action SessionChanged;

        public FindBar(MainForm owner, DocumentTab t)
        {
            shell = owner; tab = t; Name = "FindBar"; AccessibleName = "Find"; Dock = DockStyle.Top; Visible = false; Height = this.Px(38);
            box.Name = "FindText"; box.AccessibleName = "Find text"; box.BorderStyle = BorderStyle.FixedSingle; Native.Cue(box, "Find in document");
            box.TextChanged += (s, e) => { typing.Stop(); typing.Start(); };
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Return) { Step(e.Shift ? -1 : 1); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { CloseBar(); e.Handled = e.SuppressKeyPress = true; }
            };
            typing.Tick += (s, e) => { typing.Stop(); Start(true); };
            info.AutoSize = false; info.TextAlign = ContentAlignment.MiddleLeft; info.Name = "FindInfo"; info.AccessibleName = "Search status"; info.AutoEllipsis = true;
            strip.GripStyle = ToolStripGripStyle.Hidden; strip.Dock = DockStyle.None; strip.AutoSize = true; strip.CanOverflow = false; strip.Name = "FindTools"; strip.TabStop = true; strip.ImageScalingSize = new Size(this.Px(18), this.Px(18));
            Button("prev", "Previous match (Shift+F3)", () => Step(-1)); Button("next", "Next match (F3)", () => Step(1));
            var options = new ToolStripDropDownButton("Options") { DisplayStyle = ToolStripItemDisplayStyle.Text, Name = "FindOptions" };
            matchCase = Option(options, "Match &case", "find.case", false); wholeWord = Option(options, "&Whole words", "find.word", false); highlight = Option(options, "&Highlight all", "find.highlight", true); comments = Option(options, "Include c&omments", "find.comments", false); bookmarks = Option(options, "Include &bookmarks", "find.bookmarks", false);
            strip.Items.Add(options);
            Button("results", "List all results", () => tab.Nav.Show("results")); Button("close", "Close (Esc)", CloseBar);
            Controls.Add(info); Controls.Add(box); Controls.Add(strip);
        }
        void Button(string icon, string tip, Action a) { var b = new ToolStripButton { Image = Icons.Get(icon, this.Px(18), Theme.Current), ToolTipText = tip, AccessibleName = tip, Name = "Find_" + icon, Tag = icon, DisplayStyle = ToolStripItemDisplayStyle.Image, ImageScaling = ToolStripItemImageScaling.None }; b.Click += (s, e) => a(); strip.Items.Add(b); }
        ToolStripMenuItem Option(ToolStripDropDownButton d, string text, string key, bool on)
        {
            var m = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = shell.Preferences.Flag(key, on), Name = key }; m.CheckedChanged += (s, e) => { shell.Preferences.SetFlag(key, m.Checked); if (m == highlight) ApplyHits(); else Start(true); }; d.DropDownItems.Add(m); return m;
        }
        public void ApplyTheme() { foreach (ToolStripItem i in strip.Items) if (i.Tag is string n) i.Image = Icons.Get(n, this.Px(18), Theme.Current); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e); if (strip.Items.Count == 0) return; int h = Height, x = Width - strip.PreferredSize.Width - this.Px(6); strip.Location = new Point(x, (h - strip.Height) / 2);
            int bw = Math.Min(this.Px(280), Math.Max(this.Px(80), x - this.Px(170))); box.SetBounds(x - bw - this.Px(6), (h - box.Height) / 2, bw, box.Height); info.SetBounds(this.Px(10), 0, Math.Max(0, box.Left - this.Px(16)), h); info.TextAlign = ContentAlignment.MiddleRight;
        }
        protected override void OnPaint(PaintEventArgs e) { using (var p = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1); }
        public void Open(string text = null)
        {
            Visible = true; tab.FixOrder(); if (!string.IsNullOrWhiteSpace(text)) { box.Text = text.Trim(); } box.Focus(); box.SelectAll(); if (Session != null) ApplyHits();
        }
        public void CloseBar() { typing.Stop(); Visible = false; tab.View.searchHits = null; tab.View.activeHit = null; tab.View.Canvas.Invalidate(); tab.View.Canvas.Focus(); }
        void Start(bool jump)
        {
            Session?.Dispose(); Session = null; Current = null; string q = box.Text; go = jump;
            if (q.Trim().Length == 0) { info.Text = ""; ApplyHits(); SessionChanged?.Invoke(); return; }
            Session = new SearchSession(tab.View, q, new SearchOptions { MatchCase = matchCase.Checked, WholeWord = wholeWord.Checked }, comments.Checked, bookmarks.Checked); var mine = Session;
            Session.Updated += () => { if (mine != Session) return; if (go && Session.Hits.Count > 0) { go = false; Show(Session.FirstFrom(tab.View.CurrentPage)); } ApplyHits(); SessionChanged?.Invoke(); };
            ApplyHits(); SessionChanged?.Invoke();
        }
        void ApplyHits()
        {
            var v = tab.View; v.searchHits = Visible && highlight.Checked ? Session?.ByPage : null; v.activeHit = Visible || Current != null ? Current : null; v.Canvas.Invalidate(); if (Session == null) return;
            int n = Session.Hits.Count, i = Current == null ? -1 : Session.Hits.IndexOf(Current);
            info.Text = n == 0 ? (Session.Running ? "Searching…" : Session.NoText ? "This document has no searchable text." : "No matches for “" + Session.Query + "”.") : (i + 1) + " of " + n + (Session.Running || Session.Limited ? "+" : "");
        }
        public void Show(SearchHit h)
        {
            Current = h; tab.View.activeHit = h; if (h.Rects.Length > 0) tab.View.Reveal(h.Page, h.Rects[0]); else tab.View.GoTo(h.Page); ApplyHits(); SessionChanged?.Invoke();
        }
        public void Step(int d)
        {
            if (typing.Enabled || Session == null || Session.Query != box.Text) { typing.Stop(); if (box.Text.Trim().Length == 0) { Open(); return; } Start(true); return; }
            int n = Session.Hits.Count; if (n == 0) return; int i = Current == null ? -1 : Session.Hits.IndexOf(Current), next;
            if (Current == null) next = Session.Hits.IndexOf(Session.FirstFrom(tab.View.CurrentPage)); else { next = i + d; if (next >= n) { next = 0; shell.SetStatus("Continued from the beginning of the document."); } else if (next < 0) { next = n - 1; shell.SetStatus("Continued from the end of the document."); } }
            Show(Session.Hits[next]);
        }
        /// <summary>Used by the advanced search window.</summary>
        public void Preset(string text, bool useCase, bool word) { matchCase.Checked = useCase; wholeWord.Checked = word; Visible = true; tab.FixOrder(); box.Text = text; typing.Stop(); Start(false); }
        public void DocumentEdited() { if (Session != null && Visible) Start(false); else { Session?.Dispose(); Session = null; Current = null; } }
        protected override void Dispose(bool d) { if (d) { typing.Dispose(); Session?.Dispose(); } base.Dispose(d); }
    }
}
