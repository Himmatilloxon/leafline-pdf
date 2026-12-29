using System;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Tools
{
    /// <summary>Text editor placed over the page, with a small font bar. Commits when focus leaves it or on Ctrl+Enter; Esc cancels.</summary>
    internal sealed class InPlaceEditor : UserControl, IMessageFilter
    {
        private static InPlaceEditor _active;
        private readonly IDocumentView _view; private readonly int _page; private RectangleF _box; private readonly bool _grow;
        private readonly TextBox _text = new TextBox(); private readonly FlowLayoutPanel _bar = new FlowLayoutPanel();
        private readonly ComboBox _font = new ComboBox(); private readonly NumericUpDown _size = new NumericUpDown(); private readonly Button _color = new Button();
        private readonly Timer _timer = new Timer { Interval = 60 };
        private readonly ToolStyle _style; private readonly Action<string, RectangleF, ToolStyle> _commit; private readonly Action _closed;
        private bool _done, _laying; private float _scale;
        private static string[] _families;

        public static bool IsOpen => _active != null && !_active.IsDisposed;
        public static void CommitActive() { _active?.Finish(true); }
        public static void CommitIn(IDocumentView view) { if (_active != null && ReferenceEquals(_active._view, view)) _active.Finish(true); }

        public static string[] Families
        {
            get
            {
                if (_families == null) using (var f = new InstalledFontCollection()) _families = f.Families.Where(x => x.IsStyleAvailable(FontStyle.Regular)).Select(x => x.Name).Where(n => !n.StartsWith("@")).ToArray();
                return _families;
            }
        }

        /// <summary>Installed family for a font name from a PDF, for example Helvetica-Bold or ABCDEF+TimesNewRomanPSMT.</summary>
        public static string FamilyFor(string name)
        {
            string N(string s) => (s ?? "").Replace(" ", "").Replace("-", "").ToLowerInvariant(); var n = N(name); int plus = n.IndexOf('+'); if (plus == 6) n = n.Substring(7);
            var hit = Families.FirstOrDefault(f => N(f) == n) ?? Families.Where(f => n.StartsWith(N(f), StringComparison.Ordinal)).OrderByDescending(f => f.Length).FirstOrDefault();
            if (hit != null) return hit; return n.StartsWith("times", StringComparison.Ordinal) ? "Times New Roman" : n.StartsWith("courier", StringComparison.Ordinal) ? "Courier New" : "Arial";
        }

        public static void Open(IDocumentView view, int page, RectangleF box, string text, ToolStyle style, bool grow, bool fontBar, Action<string, RectangleF, ToolStyle> commit, Action closed = null)
        {
            CommitActive();
            _active = new InPlaceEditor(view, page, box, text, style, grow, fontBar, commit, closed); Application.AddMessageFilter(_active);
            view.Canvas.Controls.Add(_active);
            _active.BringToFront(); _active.LayoutBox(); _active._text.Focus(); _active._text.SelectionStart = _active._text.TextLength;
        }

        private InPlaceEditor(IDocumentView view, int page, RectangleF box, string text, ToolStyle style, bool grow, bool fontBar, Action<string, RectangleF, ToolStyle> commit, Action closed)
        {
            _view = view; _page = page; _box = box; _style = style; _grow = grow; _commit = commit; _closed = closed;
            AccessibleName = "Text editor"; Name = "InPlaceEditor"; BackColor = Color.FromArgb(0, 110, 200); AutoScaleMode = AutoScaleMode.None; Padding = new Padding(1);
            _text.Name = "InPlaceText"; _text.AccessibleName = "Text"; _text.Multiline = true; _text.AcceptsReturn = true; _text.BorderStyle = BorderStyle.None; _text.WordWrap = !grow;
            _text.Text = (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            _text.BackColor = style.Fill ?? Color.White; _text.ForeColor = Contrast(style.TextColor, _text.BackColor);
            Controls.Add(_text);
            _bar.Visible = fontBar; _bar.WrapContents = false; _bar.AutoSize = true; _bar.AutoSizeMode = AutoSizeMode.GrowAndShrink; _bar.BackColor = SystemColors.Control; _bar.ForeColor = SystemColors.ControlText;
            _font.DropDownStyle = ComboBoxStyle.DropDownList; _font.Name = "EditorFont"; _font.AccessibleName = "Font"; _font.Width = LogicalToDeviceUnits(150); _font.Items.AddRange(Families);
            _font.SelectedItem = FamilyFor(style.FontName);
            _size.Name = "EditorSize"; _size.AccessibleName = "Font size"; _size.DecimalPlaces = 1; _size.Minimum = 2; _size.Maximum = 300; _size.Width = LogicalToDeviceUnits(58);
            _size.Value = (decimal)Math.Max(2, Math.Min(300, style.FontSize));
            _color.Name = "EditorColour"; _color.AccessibleName = "Text colour"; _color.Width = LogicalToDeviceUnits(28); _color.Height = _size.Height + 2; _color.FlatStyle = FlatStyle.Flat; _color.BackColor = style.TextColor;
            _font.SelectedIndexChanged += (s, e) => { _style.FontName = (string)_font.SelectedItem; _scale = 0; LayoutBox(); };
            _size.ValueChanged += (s, e) => { _style.FontSize = (float)_size.Value; _scale = 0; LayoutBox(); };
            _color.Click += (s, e) =>
            {
                using (var d = new ColorDialog { Color = _style.TextColor, FullOpen = true })
                    if (d.ShowDialog(FindForm()) == DialogResult.OK) { _style.TextColor = d.Color; _color.BackColor = d.Color; _text.ForeColor = Contrast(d.Color, _text.BackColor); }
                _text.Focus();
            };
            if (fontBar) { _bar.Controls.AddRange(new Control[] { _font, _size, _color }); Controls.Add(_bar); }
            _text.TextChanged += (s, e) => LayoutBox();
            _timer.Tick += (s, e) => LayoutBox(); _timer.Start();
            Leave += (s, e) => { if (!_done) BeginInvoke((Action)(() => { if (!_done && !ContainsFocus) Finish(true); })); };
        }

        private static Color Contrast(Color c, Color back) => Math.Abs(c.GetBrightness() - back.GetBrightness()) < 0.15f ? (back.GetBrightness() > 0.5f ? Color.Black : Color.White) : c;

        private void LayoutBox()
        {
            if (_done || _laying || IsDisposed) return;
            _laying = true;
            try
            {
                var r = _view.PageToClient(_page, _box); var unit = _view.PageToClient(_page, new RectangleF(0, 0, 100, 100));
                float scale = Math.Max(0.05f, unit.Width / 100f);
                if (Math.Abs(scale - _scale) > 0.001f)
                {
                    _scale = scale; var old = _text.Font;
                    _text.Font = new Font(_style.FontName ?? "Arial", Math.Max(4, _style.FontSize * scale), GraphicsUnit.Pixel);
                    if (old != null && !ReferenceEquals(old, Font)) old.Dispose();
                }
                int w = (int)Math.Ceiling(r.Width), h = (int)Math.Ceiling(r.Height);
                var flags = TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | (_grow ? 0 : TextFormatFlags.WordBreak);
                var need = TextRenderer.MeasureText(_text.Text + (_text.Text.EndsWith("\n") || _text.TextLength == 0 ? "X" : ""), _text.Font, new Size(_grow ? 100000 : Math.Max(20, w), 100000), flags);
                if (_grow) w = Math.Max(w, need.Width + _text.Font.Height);
                h = Math.Max(h, need.Height + 4); w = Math.Max(24, w);
                int bar = _bar.Visible ? _bar.PreferredSize.Height : 0;
                int total = Math.Max(w, _bar.Visible ? _bar.PreferredSize.Width : 0) + 2;
                bool below = r.Top - bar < 0;
                var bounds = new Rectangle((int)r.Left - 1, (int)r.Top - 1 - (below ? 0 : bar), total, h + bar + 2);
                if (Bounds != bounds) Bounds = bounds;
                _text.Bounds = new Rectangle(1, below ? 1 : bar + 1, total - 2, h);
                if (_bar.Visible) _bar.Location = new Point(1, below ? h + 1 : 1);
                _measured = new SizeF((_grow ? need.Width + 2 : w) / scale, h / scale);
            }
            finally { _laying = false; }
        }
        private SizeF _measured;

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { Finish(false); return true; }
            if (key == (Keys.Control | Keys.Enter)) { Finish(true); return true; }
            if (key == (Keys.Control | Keys.A)) { _text.SelectAll(); return true; }
            if (key == (Keys.Control | Keys.S) || key == (Keys.Control | Keys.Shift | Keys.S)) { var form = FindForm() as MainForm; Finish(true); form?.Run(key == (Keys.Control | Keys.S) ? "file.save" : "file.saveas"); return true; }
            else if (_text.Focused && IsEditKey(key)) return false; // keep page shortcuts away from the text
            return base.ProcessCmdKey(ref msg, key);
        }
        private static bool IsEditKey(Keys key)
        {
            var code = key & Keys.KeyCode; bool ctrl = (key & Keys.Control) != 0, alt = (key & Keys.Alt) != 0;
            if (alt) return false;
            if (ctrl) return code == Keys.C || code == Keys.V || code == Keys.X || code == Keys.Z || code == Keys.Left || code == Keys.Right || code == Keys.Home || code == Keys.End || code == Keys.Back || code == Keys.Delete;
            return code < Keys.F1 || code > Keys.F24;
        }

        /// <summary>A click on a toolbar, tab or menu does not move the focus, so it would not finish the text. Clicks on the page are left to the tool.</summary>
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != 0x201 && m.Msg != 0xA1 || _done || IsDisposed) return false; // left button down, also on the window frame
            var c = FromChildHandle(m.HWnd); if (c != null && c.FindForm() == FindForm() && c != _view.Canvas && !Contains(c) && c != this)
            {
                Finish(true);
                // A progress window during the change can swallow the release of the button; the control under the mouse would wait for it for ever.
                if (!ButtonDown) { var at = new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))); if (m.Msg == 0xA1) at = c.PointToClient(at); PostMessage(m.HWnd, 0x202, IntPtr.Zero, (IntPtr)((at.Y << 16) | (at.X & 0xFFFF))); }
            }
            return false;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetKeyState(int key);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
        private static bool ButtonDown => GetKeyState(1) < 0;

        private void Finish(bool commit)
        {
            if (_done) return;
            _done = true; _timer.Stop(); _timer.Dispose(); Application.RemoveMessageFilter(this);
            if (_active == this) _active = null;
            string text = _text.Text.Replace("\r\n", "\n"); var box = _box;
            // Text boxes keep the drawn width and grow downwards; typed text gets the measured size.
            box.Width = _grow ? _measured.Width : _box.Width; box.Height = Math.Max(_grow ? 0 : _box.Height, _measured.Height);
            var parent = Parent; bool focus = ContainsFocus;
            parent?.Controls.Remove(this);
            if (focus && parent != null && !parent.IsDisposed) parent.Focus();
            try { if (commit) _commit(text, box, _style); } finally { _closed?.Invoke(); if (parent != null && !parent.IsDisposed && parent.Capture && !ButtonDown) parent.Capture = false; Dispose(); }
        }
        protected override void Dispose(bool disposing) { if (disposing) { _timer.Dispose(); Application.RemoveMessageFilter(this); if (_active == this) _active = null; } base.Dispose(disposing); }
    }

    /// <summary>Small modeless window for the text of one comment.</summary>
    internal sealed class NotePopup : Form
    {
        private static NotePopup _open;
        public static void CommitIn(IPdfDocument doc) { if (_open != null && !_open.IsDisposed && ReferenceEquals(_open._doc, doc)) _open.Commit(); }
        private readonly IAppHost _host; private readonly IPdfDocument _doc; private readonly PdfAnnotation _a; private readonly TextBox _text = new TextBox(); private bool _cancel, _saved;

        public static void Open(IAppHost host, IDocumentView view, PdfAnnotation a)
        {
            _open?.Close();
            var f = new NotePopup(host, view.Document, a); _open = f;
            var r = view.PageToClient(a.Page, a.Bounds);
            var p = view.Canvas.PointToScreen(new Point((int)r.Right + 8, (int)r.Top)); var area = Screen.FromPoint(p).WorkingArea;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(Math.Max(area.Left, Math.Min(p.X, area.Right - f.Width)), Math.Max(area.Top, Math.Min(p.Y, area.Bottom - f.Height)));
            view.Canvas.Disposed += f.ViewGone; f.FormClosed += (s, e) => view.Canvas.Disposed -= f.ViewGone;
            f.Show(host.Window); f._text.Focus(); f._text.SelectionStart = f._text.TextLength;
        }

        private NotePopup(IAppHost host, IPdfDocument doc, PdfAnnotation a)
        {
            _host = host; _doc = doc; _a = Geo.Copy(a); _doc.Changed += DocChanged;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.SizableToolWindow; ShowInTaskbar = false; ClientSize = new Size(290, 170); MinimumSize = new Size(180, 120); KeyPreview = true;
            Name = "NotePopup"; Text = Kit.Describe(a.Kind); AccessibleName = "Comment text";
            var head = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 24, Padding = new Padding(6, 5, 6, 0), AutoEllipsis = true, UseMnemonic = false, Text = (string.IsNullOrEmpty(a.Author) ? "No author" : a.Author) + (a.Modified.HasValue ? "   " + a.Modified.Value.ToString("g") : "") };
            _text.Dock = DockStyle.Fill; _text.Multiline = true; _text.AcceptsReturn = true; _text.ScrollBars = ScrollBars.Vertical; _text.BorderStyle = BorderStyle.None; _text.Name = "NoteText"; _text.AccessibleName = "Comment text";
            _text.BackColor = Color.FromArgb(255, 252, 232); _text.ForeColor = Color.Black; _text.Tag = "notheme"; _text.Text = (a.Contents ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            _text.ReadOnly = a.Locked || (doc.Permissions & PdfPermissions.Annotate) == 0;
            Controls.Add(_text); Controls.Add(head); Theme.Apply(this);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape || keyData == (Keys.Control | Keys.Enter)) { Close(); return true; }
            if (keyData == (Keys.Control | Keys.S)) { Commit(); }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Commit(); }
        protected override void OnFormClosing(FormClosingEventArgs e) { Commit(); if (_open == this) _open = null; base.OnFormClosing(e); }
        protected override void OnFormClosed(FormClosedEventArgs e) { _doc.Changed -= DocChanged; base.OnFormClosed(e); }
        private void ViewGone(object s, EventArgs e) { _cancel = true; Close(); }
        /// <summary>The window goes when its comment is deleted or undone, and follows the comment to its new page number.</summary>
        private void DocChanged(object s, DocumentChangedEventArgs e)
        {
            if (e.Kind == ChangeKind.Saved || e.Kind == ChangeKind.Metadata) return; bool pages = e.Kind == ChangeKind.Structure;
            this.Post(() =>
            {
                if (_cancel || IsDisposed) return; bool On(int p) => p < _doc.PageCount && _doc.Annotations.GetPage(p).Any(x => x.Id == _a.Id);
                try { if (On(_a.Page)) return; if (pages) for (int p = 0; p < _doc.PageCount; p++) if (On(p)) { _a.Page = p; return; } } catch (ObjectDisposedException) { }
                _cancel = true; Close();
            });
        }
        private void Commit()
        {
            if (_cancel || _saved && !_text.Modified || !_text.Modified) return;
            _saved = true; _text.Modified = false;
            Kit.Try(_host, () =>
            {
                var cur = _doc.Annotations.GetPage(_a.Page).FirstOrDefault(x => x.Id == _a.Id);
                if (cur == null) { _cancel = true; return; }
                cur = Geo.Copy(cur); cur.Contents = _text.Text.Replace("\r\n", "\n"); cur.Modified = DateTime.Now; _doc.Annotations.Update(cur);
            });
        }
    }
}
