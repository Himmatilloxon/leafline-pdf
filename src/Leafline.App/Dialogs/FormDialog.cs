using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Dialogs
{
    /// <summary>Label/field dialog that sizes itself, validates while typing and disables OK until everything is valid.</summary>
    internal class FormDialog : Form
    {
        protected readonly IAppHost Host;
        private readonly TableLayoutPanel _outer = new TableLayoutPanel(), _grid = new TableLayoutPanel();
        private readonly Label _error = new Label(); private readonly Button _ok = new Button(), _cancel = new Button(); private readonly FlowLayoutPanel _buttons = new FlowLayoutPanel();
        private readonly List<Func<string>> _checks = new List<Func<string>>(); private int _row; private bool _ready;
        public event Action Edited;

        public FormDialog(IAppHost host, string title, string ok = "OK")
        {
            Host = host; SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = SystemFonts.MessageBoxFont;
            Text = title; Name = "Dialog_" + new string(title.Where(char.IsLetterOrDigit).ToArray()); AccessibleName = title;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false; StartPosition = FormStartPosition.CenterParent;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Padding = new Padding(12);
            _outer.AutoSize = true; _outer.AutoSizeMode = AutoSizeMode.GrowAndShrink; _outer.ColumnCount = 2; _outer.Dock = DockStyle.Fill;
            _grid.AutoSize = true; _grid.AutoSizeMode = AutoSizeMode.GrowAndShrink; _grid.ColumnCount = 2; _grid.Dock = DockStyle.Top; _grid.Margin = new Padding(0);
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _error.AutoSize = true; _error.MaximumSize = new Size(420, 0); _error.MinimumSize = new Size(300, 20); _error.ForeColor = Color.FromArgb(190, 30, 30); _error.Margin = new Padding(3, 8, 3, 0); _error.Name = "ErrorMessage"; _error.UseMnemonic = false;
            _ok.Text = ok; _ok.Name = "OkButton"; _ok.DialogResult = DialogResult.OK; _ok.AutoSize = true; _ok.MinimumSize = new Size(86, 27); _ok.UseMnemonic = false;
            _cancel.Text = "Cancel"; _cancel.Name = "CancelButton"; _cancel.DialogResult = DialogResult.Cancel; _cancel.AutoSize = true; _cancel.MinimumSize = new Size(86, 27);
            _buttons.FlowDirection = FlowDirection.RightToLeft; _buttons.AutoSize = true; _buttons.Dock = DockStyle.Fill; _buttons.Margin = new Padding(0, 8, 0, 0); _buttons.WrapContents = false;
            _buttons.Controls.Add(_cancel); _buttons.Controls.Add(_ok);
            _outer.Controls.Add(_grid, 0, 0); _outer.Controls.Add(_error, 0, 1); _outer.Controls.Add(_buttons, 0, 2); _outer.SetColumnSpan(_buttons, 2);
            Controls.Add(_outer); AcceptButton = _ok; CancelButton = _cancel;
        }

        private T Add<T>(string label, T c, bool stretch = true) where T : Control
        {
            if (string.IsNullOrEmpty(c.Name)) c.Name = "Field_" + new string((label ?? c.Text ?? "").Where(char.IsLetterOrDigit).ToArray()); if (string.IsNullOrEmpty(c.AccessibleName)) c.AccessibleName = label ?? c.Text;
            c.Margin = new Padding(3, 4, 3, 4); if (stretch) c.Dock = DockStyle.Top; else c.Anchor = AnchorStyles.Left;
            if (label != null)
            {
                _grid.Controls.Add(new Label { Text = label + ":", AutoSize = true, Margin = new Padding(3, 8, 10, 3), Anchor = AnchorStyles.Top | AnchorStyles.Left, UseMnemonic = false }, 0, _row);
                _grid.Controls.Add(c, 1, _row);
            }
            else { _grid.Controls.Add(c, 0, _row); _grid.SetColumnSpan(c, 2); }
            _row++; return c;
        }
        private void Hook(Control c)
        {
            void Ch(object s, EventArgs e) => Revalidate();
            switch (c) { case TextBox t: t.TextChanged += Ch; break; case ComboBox b: b.SelectedIndexChanged += Ch; b.TextChanged += Ch; break; case CheckBox k: k.CheckedChanged += Ch; break; case NumericUpDown n: n.ValueChanged += Ch; break; case ColorBox x: x.ValueChanged += Ch; break; }
            foreach (Control k in c.Controls) if (!(c is NumericUpDown)) Hook(k);
        }

        public TextBox Field(string label, string value, int lines = 1, bool password = false)
        {
            var t = new TextBox { Text = (value ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"), MinimumSize = new Size(260, 0), UseSystemPasswordChar = password };
            if (lines > 1) { t.Multiline = true; t.AcceptsReturn = true; t.ScrollBars = ScrollBars.Vertical; t.Height = lines * 18 + 6; }
            return Add(label, t);
        }
        public NumericUpDown Number(string label, double value, double min, double max, int decimals = 0, double step = 1)
        {
            var n = new NumericUpDown { DecimalPlaces = decimals, Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)step, Width = 90, TextAlign = HorizontalAlignment.Right };
            n.Value = (decimal)Math.Max(min, Math.Min(max, value)); return Add(label, n, false);
        }
        public ComboBox Choice(string label, IEnumerable<string> items, int index = 0)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, MinimumSize = new Size(180, 0) }; c.Items.AddRange(items.Cast<object>().ToArray()); if (c.Items.Count > 0) c.SelectedIndex = Math.Max(0, Math.Min(index, c.Items.Count - 1)); return Add(label, c);
        }
        public CheckBox Tick(string text, bool value) => Add(null, new CheckBox { Text = text, Checked = value, AutoSize = true, UseMnemonic = false });
        public ColorBox Colour(string label, Color? value, bool allowNone = false) => Add(label, new ColorBox(value, allowNone), false);
        public PagesBox Pages(IPdfDocument doc, IDocumentView view, string initial = "All pages", string label = "Pages")
        {
            var p = Add(label, new PagesBox(doc, view, initial)); Check(() => p.Error); return p;
        }
        public PathBox FileField(string label, string filter, string value, PathKind kind)
        {
            var p = Add(label, new PathBox(filter, value, kind));
            Check(() => p.Path.Length == 0 ? (kind == PathKind.Folder ? "Choose a folder." : "Choose a file.") : kind == PathKind.Open && !File.Exists(p.Path) ? "That file does not exist." : kind == PathKind.Folder && !Directory.Exists(p.Path) ? "That folder does not exist." : null);
            return p;
        }
        public Label Note(string text) { var l = Add(null, new Label { Text = text, AutoSize = true, MaximumSize = new Size(420, 0), UseMnemonic = false }); l.Margin = new Padding(3, 6, 3, 6); return l; }
        public T Custom<T>(string label, T c) where T : Control => Add(label, c);
        /// <summary>Puts a control (usually a preview) to the right of the fields.</summary>
        public T Side<T>(T c) where T : Control { c.Margin = new Padding(16, 4, 3, 3); _outer.Controls.Add(c, 1, 0); return c; }
        public Button Extra(string text, Action act)
        {
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(86, 27), Name = "Extra_" + text.Replace(" ", ""), UseMnemonic = false }; b.Click += (s, e) => Tools.Kit.Try(Host, () => { act(); Revalidate(); }); _buttons.Controls.Add(b); return b;
        }
        /// <summary>Adds a rule; the function returns a message, or null when valid.</summary>
        public void Check(Func<string> rule) { _checks.Add(rule); }
        public void Revalidate()
        {
            if (!_ready) return;
            string msg = null; foreach (var c in _checks) { try { msg = c(); } catch (FormatException ex) { msg = ex.Message; } if (msg != null) break; }
            _error.Text = msg ?? ""; _ok.Enabled = msg == null; Edited?.Invoke();
        }
        protected override void OnLoad(EventArgs e) { Prepare(); base.OnLoad(e); }
        private void Prepare() { if (_ready) return; foreach (Control c in _grid.Controls) Hook(c); Theme.Apply(this); if (Theme.Current.Dark) _error.ForeColor = Color.FromArgb(255, 140, 130); _ready = true; Revalidate(); }
        public bool Run(IWin32Window owner = null) { ResumeLayout(true); return ShowDialog(owner ?? Host.Window) == DialogResult.OK; }
    }

    internal enum PathKind { Open, Save, Folder }

    internal sealed class PathBox : TableLayoutPanel
    {
        private readonly TextBox _text = new TextBox(); private readonly Button _browse = new Button();
        public string Path { get => _text.Text.Trim(); set => _text.Text = value; }
        public PathBox(string filter, string value, PathKind kind)
        {
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; ColumnCount = 2; ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); MinimumSize = new Size(340, 0);
            _text.Dock = DockStyle.Fill; _text.Margin = new Padding(0, 1, 4, 0); _text.Text = value ?? ""; _text.Name = "PathText"; _text.AccessibleName = "Path";
            _browse.Text = "Browse…"; _browse.AutoSize = true; _browse.Margin = new Padding(0); _browse.Name = "BrowseButton";
            _browse.Click += (s, e) =>
            {
                if (kind == PathKind.Folder) { using (var d = new FolderBrowserDialog { SelectedPath = Path }) if (d.ShowDialog(FindForm()) == DialogResult.OK) Path = d.SelectedPath; return; }
                FileDialog f = kind == PathKind.Open ? (FileDialog)new OpenFileDialog() : new SaveFileDialog();
                using (f) { f.Filter = filter; try { f.FileName = kind == PathKind.Save ? System.IO.Path.GetFileName(Path) : ""; f.InitialDirectory = System.IO.Path.GetDirectoryName(Path); } catch (ArgumentException) { } if (f.ShowDialog(FindForm()) == DialogResult.OK) Path = f.FileName; }
            };
            Controls.Add(_text, 0, 0); Controls.Add(_browse, 1, 0);
        }
    }

    /// <summary>Page range field: common choices in the list, any range can be typed.</summary>
    internal sealed class PagesBox : TableLayoutPanel
    {
        private readonly ComboBox _box = new ComboBox(); private readonly int _count; private readonly int _current; private readonly int[] _selected; private readonly Label _hint = new Label();
        public PagesBox(IPdfDocument doc, IDocumentView view, string initial) : this(doc.PageCount, view?.CurrentPage ?? 0, view?.SelectedPages, initial) { }
        public PagesBox(int count, int current, int[] selected, string initial)
        {
            _count = count; _current = current; _selected = selected ?? new int[0]; MinimumSize = new Size(0, 27);
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; ColumnCount = 2; ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _box.Items.Add("All pages"); _box.Items.Add("Current page"); if (_selected.Length > 1) _box.Items.Add("Selected pages"); _box.Items.Add("Odd pages"); _box.Items.Add("Even pages");
            _box.Dock = DockStyle.Fill; _box.Margin = new Padding(0, 0, 4, 0); _box.Name = "PageRange"; _box.AccessibleName = "Pages. Choose, or type a range such as 1-3, 5, 8-"; _box.MinimumSize = new Size(180, 0);
            _box.Text = initial == "Selected pages" && _selected.Length < 2 ? "Current page" : initial;
            _hint.AutoSize = true; _hint.Text = "of " + count + "   e.g. 1-3, 5, 8-"; _hint.Margin = new Padding(0, 5, 0, 0); _hint.HandleCreated += (s, e) => _hint.ForeColor = Theme.Current.SubtleText;
            Controls.Add(_box, 0, 0); Controls.Add(_hint, 1, 0);
        }
        /// <summary>Zero-based pages in the order typed. Throws FormatException.</summary>
        public int[] Get()
        {
            switch (_box.Text.Trim().ToLowerInvariant())
            {
                case "": throw new FormatException("Enter the pages, for example 1-3, 5.");
                case "all pages": return PageRange.Parse("all", _count); case "odd pages": return PageRange.Parse("odd", _count); case "even pages": return PageRange.Parse("even", _count);
                case "current page": return new[] { _current }; case "selected pages": return _selected;
                default: return PageRange.Parse(_box.Text, _count);
            }
        }
        /// <summary>Distinct pages in ascending order, for edits in place.</summary>
        public int[] GetSet() => Get().Distinct().OrderBy(p => p).ToArray();
        public string Error { get { try { return Get().Length == 0 ? "No page matches." : null; } catch (FormatException ex) { return ex.Message; } } }
    }

    internal sealed class ColorBox : FlowLayoutPanel
    {
        private readonly Button _b = new Button(); private readonly CheckBox _none; private Color _c;
        public event EventHandler ValueChanged;
        public ColorBox(Color? value, bool allowNone)
        {
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; WrapContents = false; _c = value ?? Color.White;
            _b.Size = new Size(56, 25); _b.FlatStyle = FlatStyle.Flat; _b.Margin = new Padding(0, 0, 8, 0); _b.Name = "ColourButton"; _b.Tag = "notheme"; _b.BackColor = _c; _b.AccessibleName = "Choose colour";
            _b.Click += (s, e) => { using (var d = new ColorDialog { Color = _c, FullOpen = true }) if (d.ShowDialog(FindForm()) == DialogResult.OK) { _c = d.Color; _b.BackColor = _c; if (_none != null) _none.Checked = false; ValueChanged?.Invoke(this, EventArgs.Empty); } };
            Controls.Add(_b);
            if (allowNone) { _none = new CheckBox { Text = "None", AutoSize = true, Checked = !value.HasValue, Name = "NoColour", Margin = new Padding(0, 4, 0, 0) }; _none.CheckedChanged += (s, e) => ValueChanged?.Invoke(this, EventArgs.Empty); Controls.Add(_none); }
        }
        public Color? Value { get => _none != null && _none.Checked ? (Color?)null : _c; }
        public Color Color => _c;
    }

    /// <summary>Preview of one page with a drawing on top. The page is rendered once, off the UI thread.</summary>
    internal sealed class PagePreview : Control
    {
        private Bitmap _page; private readonly SizeF _size; private readonly Action<Graphics, SizeF> _behind, _front;
        public PagePreview(IPdfDocument doc, int page, Action<Graphics, SizeF> front, Action<Graphics, SizeF> behind = null, int box = 300)
        {
            DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true); _front = front; _behind = behind; _size = doc.GetPageSize(page); AccessibleName = "Preview of page " + (page + 1); Name = "Preview"; TabStop = false;
            float k = Math.Min(box / _size.Width, box * 1.25f / _size.Height); Size = new Size((int)(_size.Width * k), (int)(_size.Height * k));
            float scale = k * 1.5f; var px = new Rectangle(0, 0, Math.Max(1, (int)(_size.Width * scale)), Math.Max(1, (int)(_size.Height * scale)));
            System.Threading.Tasks.Task.Run(() =>
            {
                try { var b = doc.Render(page, scale, px, 0, RenderFlags.Default, default); BeginSet(b); } catch (Exception) { /* the preview stays blank */ }
            });
        }
        private void BeginSet(Bitmap b)
        {
            for (int i = 0; i < 100 && !IsHandleCreated && !IsDisposed; i++) System.Threading.Thread.Sleep(20);
            try { BeginInvoke((Action)(() => { _page = b; Invalidate(); })); } catch (InvalidOperationException) { b.Dispose(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Color.White); float k = Width / _size.Width; var st = g.Save();
            if (_page != null) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(_page, new Rectangle(0, 0, Width, Height)); }
            g.ScaleTransform(k, k); g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            (_behind ?? _front)?.Invoke(g, _size); if (_behind != null) _front?.Invoke(g, _size);
            g.Restore(st); g.DrawRectangle(SystemPens.ControlDark, 0, 0, Width - 1, Height - 1);
        }
        protected override void Dispose(bool disposing) { if (disposing) _page?.Dispose(); base.Dispose(disposing); }
    }
}
