using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.App.Tools;
using Leafline.Core;

namespace Leafline.App.Dialogs
{
    internal sealed class SignatureDialog : FormDialog
    {
        private readonly TabControl _tabs = new TabControl(); private readonly TextBox _name = new TextBox(); private readonly ComboBox _font = new ComboBox(); private readonly Preview _typed = new Preview(), _pic = new Preview();
        private readonly InkPad _pad = new InkPad(); private readonly PathBox _file; private readonly TrackBar _level = new TrackBar(); private readonly ListBox _saved = new ListBox(); private readonly CheckBox _save; private readonly ColorBox _color;
        private List<KeyValuePair<string, SignatureData>> _store; private readonly bool _initials; private Bitmap _source; private string _sourcePath; private SignatureData _picture;
        private readonly TabPage _pSaved, _pType, _pDraw, _pPic;
        public bool SaveIt => _save.Checked && _tabs.SelectedTab != _pSaved;

        public SignatureDialog(IAppHost host, bool initials) : base(host, initials ? "Your initials" : "Your signature", "Place on page")
        {
            _initials = initials; _store = SignatureStore.Load(initials);
            Note("This adds a picture of your " + (initials ? "initials" : "signature") + ". It is not a certificate-based digital signature and does not prove who signed or protect the document from changes.");
            _tabs.Size = new Size(430, 240); _tabs.MinimumSize = new Size(430, 240); _tabs.Name = "SignatureTabs"; _tabs.AccessibleName = "How to create it";
            _pSaved = Page("Saved"); _pType = Page("Type"); _pDraw = Page("Draw"); _pPic = Page("Picture"); if (_store.Count > 0) _tabs.TabPages.Add(_pSaved); _tabs.TabPages.AddRange(new[] { _pType, _pDraw, _pPic });

            var remove = new Button { Text = "Remove from this PC", AutoSize = true, Dock = DockStyle.Bottom, Name = "RemoveSaved" }; _saved.Dock = DockStyle.Fill; _saved.DrawMode = DrawMode.OwnerDrawFixed; _saved.ItemHeight = 56; _saved.Name = "SavedList"; _saved.AccessibleName = "Saved"; _saved.IntegralHeight = false;
            _saved.DrawItem += (s, e) => { if (e.Index < 0 || e.Index >= _store.Count) return; e.Graphics.FillRectangle(Brushes.White, e.Bounds); var r = e.Bounds; r.Inflate(-8, -6); _store[e.Index].Value.Draw(e.Graphics, r); if ((e.State & DrawItemState.Selected) != 0) using (var p = new Pen(SystemColors.Highlight, 2)) e.Graphics.DrawRectangle(p, e.Bounds.X + 1, e.Bounds.Y + 1, e.Bounds.Width - 3, e.Bounds.Height - 3); };
            for (int i = 0; i < _store.Count; i++) _saved.Items.Add((initials ? "Initials " : "Signature ") + (i + 1)); if (_store.Count > 0) _saved.SelectedIndex = 0;
            remove.Click += (s, e) => { int i = _saved.SelectedIndex; if (i < 0) return; Kit.Try(host, () => { SignatureStore.Remove(_store[i].Key); _store.RemoveAt(i); _saved.Items.RemoveAt(i); if (_store.Count == 0) { _tabs.SelectedTab = _pType; _tabs.TabPages.Remove(_pSaved); } else _saved.SelectedIndex = 0; }); Revalidate(); };
            _pSaved.Controls.Add(_saved); _pSaved.Controls.Add(remove);

            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 }; t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            _name.Dock = DockStyle.Fill; _name.Name = "TypedName"; _name.AccessibleName = initials ? "Initials" : "Name"; _name.Text = initials ? "" : host.Settings.Get("author") ?? ""; CommentsPaneControl.Cue(_name, initials ? "Your initials" : "Your name");
            _font.Dock = DockStyle.Fill; _font.DropDownStyle = ComboBoxStyle.DropDownList; _font.Name = "TypedStyle"; _font.AccessibleName = "Style"; var have = new HashSet<string>(InPlaceEditor.Families);
            _font.Items.AddRange(new[] { "Segoe Script", "Ink Free", "Lucida Handwriting", "Brush Script MT", "Mistral", "Gabriola", "Segoe Print", "Times New Roman" }.Where(have.Contains).ToArray()); if (_font.Items.Count == 0) _font.Items.Add("Arial"); _font.SelectedIndex = 0;
            t.Controls.Add(_name, 0, 0); t.Controls.Add(_font, 1, 0); _typed.Dock = DockStyle.Fill; _pType.Controls.Add(_typed); _pType.Controls.Add(t);

            var clear = new Button { Text = "Clear", AutoSize = true, Dock = DockStyle.Bottom, Name = "ClearDrawing" }; clear.Click += (s, e) => { _pad.Strokes.Clear(); _pad.Invalidate(); Revalidate(); }; _pad.Dock = DockStyle.Fill; _pad.Drawn += Revalidate; _pDraw.Controls.Add(_pad); _pDraw.Controls.Add(clear);

            _file = new PathBox(Kit.ImageFilter, "", PathKind.Open) { Dock = DockStyle.Top }; _level.Dock = DockStyle.Bottom; _level.Minimum = 60; _level.Maximum = 250; _level.Value = 170; _level.TickFrequency = 20; _level.Name = "PaperLevel"; _level.AccessibleName = "Paper removal strength"; _level.ValueChanged += (s, e) => { LoadPicture(); Revalidate(); };
            _pic.Dock = DockStyle.Fill; _pPic.Controls.Add(_pic); _pPic.Controls.Add(new Label { Text = "Move the slider until only the ink is left:", Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 4, 0, 0) }); _pPic.Controls.Add(_level); _pPic.Controls.Add(_file);

            Custom(null, _tabs); _color = Colour("Ink colour", Color.FromArgb(16, 32, 96)); _save = Tick("Keep on this PC for next time (encrypted for your Windows account)", false);
            _tabs.SelectedIndexChanged += (s, e) => Revalidate(); _saved.SelectedIndexChanged += (s, e) => Revalidate();
            Edited += () => { _save.Enabled = _tabs.SelectedTab != _pSaved; _color.Enabled = _tabs.SelectedTab == _pType || _tabs.SelectedTab == _pDraw; _pad.Ink = _color.Color; _pad.Invalidate(); if (_tabs.SelectedTab == _pType) _typed.Set(_name.Text.Trim().Length > 0 ? Typed() : null); if (_tabs.SelectedTab == _pPic) { LoadPicture(); _pic.Set(_picture); } };
            Check(() =>
            {
                var p = _tabs.SelectedTab; if (p == _pSaved) return _saved.SelectedIndex < 0 ? "Choose one." : null; if (p == _pType) return _name.Text.Trim().Length == 0 ? (_initials ? "Type your initials." : "Type your name.") : null; if (p == _pDraw) return _pad.Strokes.Count == 0 ? "Draw in the white area with the mouse, pen or finger." : null;
                if (!File.Exists(_file.Path)) return "Choose a photo or scan of your signature on white paper."; LoadPicture(); return _picture == null ? "No ink found in this picture. Move the slider to the right." : null;
            });
        }
        private static TabPage Page(string t) => new TabPage(t) { Padding = new Padding(8), UseVisualStyleBackColor = true, Name = "Tab" + t };

        private int _loadedLevel = -1;
        private void LoadPicture()
        {
            var path = _file.Path; if (path == _sourcePath && _loadedLevel == _level.Value) return; if (!File.Exists(path)) { _picture = null; _sourcePath = null; return; }
            try { if (path != _sourcePath) { _source?.Dispose(); _source = null; _source = ImageUtil.Load(path, 1400); } var b = ImageUtil.RemoveBackground(_source, _level.Value); _picture = b == null ? null : new SignatureData { Image = b, Size = b.Size }; }
            catch (PdfException) { _picture = null; }
            _sourcePath = path; _loadedLevel = _level.Value;
        }
        private SignatureData Typed()
        {
            var text = _name.Text.Trim(); using (var f = new Font((string)_font.SelectedItem, 170, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                SizeF m; using (var b1 = new Bitmap(1, 1)) using (var g1 = Graphics.FromImage(b1)) m = g1.MeasureString(text, f, 100000, StringFormat.GenericTypographic);
                var b = new Bitmap(Math.Min(6000, (int)m.Width + 160), (int)m.Height + 120); using (var g = Graphics.FromImage(b)) using (var br = new SolidBrush(_color.Color)) { g.TextRenderingHint = TextRenderingHint.AntiAlias; g.DrawString(text, f, br, 80, 60, StringFormat.GenericTypographic); }
                using (b) { var t = Trim(b); return new SignatureData { Image = t, Size = t.Size, Color = _color.Color }; }
            }
        }
        private static unsafe Bitmap Trim(Bitmap b)
        {
            int l = b.Width, t = b.Height, r = 0, m = 0; var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            for (int y = 0; y < b.Height; y++) { byte* p = (byte*)d.Scan0 + y * d.Stride; for (int x = 0; x < b.Width; x++) if (p[x * 4 + 3] != 0) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); m = Math.Max(m, y); } }
            b.UnlockBits(d); return r <= l || m <= t ? new Bitmap(b) : b.Clone(Rectangle.FromLTRB(l, t, r + 1, m + 1), b.PixelFormat);
        }
        public SignatureData Result()
        {
            var p = _tabs.SelectedTab; if (p == _pSaved) return _store[_saved.SelectedIndex].Value; if (p == _pType) return Typed(); if (p == _pPic) return _picture;
            float w = 2.2f; var b = Geo.BoundsOf(_pad.Strokes.SelectMany(s => s), w); return new SignatureData { Color = _color.Color, Width = w, Size = b.Size, Strokes = _pad.Strokes.Select(s => InkTool.Smooth(s).Select(q => new PointF(q.X - b.X, q.Y - b.Y)).ToArray()).ToList() };
        }

        private sealed class Preview : Control
        {
            private SignatureData _d; public Preview() { DoubleBuffered = true; ResizeRedraw = true; AccessibleName = "Preview"; TabStop = false; } public void Set(SignatureData d) { _d = d; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Color.White); if (_d != null) { var r = ClientRectangle; r.Inflate(-14, -10); if (r.Width > 5 && r.Height > 5) _d.Draw(e.Graphics, r); } ControlPaint.DrawBorder(e.Graphics, ClientRectangle, SystemColors.ControlDark, ButtonBorderStyle.Solid); }
        }
        private sealed class InkPad : Control
        {
            public readonly List<List<PointF>> Strokes = new List<List<PointF>>(); public Color Ink = Color.Black; public event Action Drawn; private bool _down;
            public InkPad() { DoubleBuffered = true; ResizeRedraw = true; Name = "DrawingArea"; AccessibleName = "Drawing area"; Cursor = Cursors.Cross; }
            protected override void OnMouseDown(MouseEventArgs e) { if (e.Button != MouseButtons.Left) return; _down = true; Strokes.Add(new List<PointF> { e.Location }); Invalidate(); }
            protected override void OnMouseMove(MouseEventArgs e) { if (!_down) return; var s = Strokes[Strokes.Count - 1]; if (Geo.Dist(s[s.Count - 1], e.Location) >= 1.5f) { s.Add(e.Location); Invalidate(); } }
            protected override void OnMouseUp(MouseEventArgs e) { if (!_down) return; _down = false; Drawn?.Invoke(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; g.Clear(Color.White); g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; using (var p = new Pen(Color.Gainsboro)) g.DrawLine(p, 20, Height * 0.75f, Width - 20, Height * 0.75f);
                foreach (var s in Strokes) Ghost.Draw(g, new PdfAnnotation { Kind = AnnotationKind.Ink, Color = Ink, BorderWidth = 2.2f, Strokes = new List<PointF[]> { InkTool.Smooth(s) } }, r => r); ControlPaint.DrawBorder(g, ClientRectangle, SystemColors.ControlDark, ButtonBorderStyle.Solid);
            }
        }
    }
}
