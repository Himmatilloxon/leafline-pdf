using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Leafline.App
{
    /// <summary>Colours of the user interface. Page colours are separate (see PageColors).</summary>
    public sealed class Theme
    {
        public bool Dark;
        public Color Window, Surface, Field, Text, SubtleText, Border, Accent, AccentText, Hover, Pressed, Canvas, Shadow;

        public static readonly Theme Light = new Theme
        {
            Window = Color.FromArgb(246, 247, 248), Surface = Color.White, Field = Color.White, Text = Color.FromArgb(32, 36, 40),
            SubtleText = Color.FromArgb(94, 101, 108), Border = Color.FromArgb(212, 216, 220), Accent = Color.FromArgb(15, 118, 88), AccentText = Color.White,
            Hover = Color.FromArgb(226, 236, 232), Pressed = Color.FromArgb(200, 222, 213), Canvas = Color.FromArgb(222, 225, 228), Shadow = Color.FromArgb(178, 183, 188)
        };
        public static readonly Theme DarkTheme = new Theme
        {
            Dark = true, Window = Color.FromArgb(37, 40, 43), Surface = Color.FromArgb(46, 50, 54), Field = Color.FromArgb(28, 31, 33), Text = Color.FromArgb(232, 235, 237),
            SubtleText = Color.FromArgb(166, 174, 180), Border = Color.FromArgb(72, 78, 83), Accent = Color.FromArgb(82, 196, 154), AccentText = Color.FromArgb(16, 28, 23),
            Hover = Color.FromArgb(60, 70, 68), Pressed = Color.FromArgb(56, 92, 79), Canvas = Color.FromArgb(24, 26, 28), Shadow = Color.FromArgb(10, 11, 12)
        };

        public static Theme Current { get; private set; } = Light;
        public static event Action Changed;

        /// <param name="mode">light, dark or system</param>
        public static void Select(string mode)
        {
            bool dark = mode == "dark" || (mode == "system" && SystemIsDark());
            if (SystemInformation.HighContrast) dark = SystemColors.Window.GetBrightness() < 0.5f;
            var next = dark ? DarkTheme : Light;
            Native.DarkApp(dark);
            if (next == Current) return;
            Current = next; renderer = null;
            foreach (Form f in Application.OpenForms) Apply(f);
            Changed?.Invoke();
        }
        static bool SystemIsDark()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) return k?.GetValue("AppsUseLightTheme") is int v && v == 0; }
            catch { return false; }
        }

        static ToolStripRenderer renderer;
        public static ToolStripRenderer Renderer => renderer ?? (renderer = new FlatRenderer(Current));

        /// <summary>Recolours a control tree. Controls whose Tag is "notheme" keep their own colours (colour swatches and so on).</summary>
        public static void Apply(Control root)
        {
            var t = Current;
            if (root is Form f)
            {
                f.BackColor = t.Window; f.ForeColor = t.Text;
                if (f.IsHandleCreated) Native.DarkTitle(f.Handle, t.Dark); else f.HandleCreated += (s, e) => Native.DarkTitle(f.Handle, Current.Dark);
            }
            ApplyTo(root, t);
        }
        /// <summary>Windows draws disabled text almost black on dark backgrounds; draw it again in a readable colour.</summary>
        static void DisabledText(object sender, PaintEventArgs e)
        {
            var c = (Control)sender; if (c.Enabled || c.Text.Length == 0 || !Current.Dark) return;
            var r = c.ClientRectangle; var flags = TextFormatFlags.WordBreak | TextFormatFlags.HidePrefix; ContentAlignment a;
            if (c is Label l) { if (l.Image != null) return; a = l.TextAlign; r = new Rectangle(l.Padding.Left, l.Padding.Top, r.Width - l.Padding.Horizontal, r.Height - l.Padding.Vertical); if (!l.UseMnemonic) flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix; }
            else if (c is Button b) { if (b.Image != null) return; a = b.TextAlign; r.Inflate(-2, -2); }
            else { a = ContentAlignment.MiddleLeft; int glyph = 16 * c.DeviceDpi / 96; r.X += glyph; r.Width -= glyph; }
            using (var back = new SolidBrush(c.BackColor)) e.Graphics.FillRectangle(back, r);
            if ((a & (ContentAlignment.TopCenter | ContentAlignment.MiddleCenter | ContentAlignment.BottomCenter)) != 0) flags |= TextFormatFlags.HorizontalCenter;
            else if ((a & (ContentAlignment.TopRight | ContentAlignment.MiddleRight | ContentAlignment.BottomRight)) != 0) flags |= TextFormatFlags.Right;
            if ((a & (ContentAlignment.MiddleLeft | ContentAlignment.MiddleCenter | ContentAlignment.MiddleRight)) != 0) flags |= TextFormatFlags.VerticalCenter | (c is Button || !(c is Label) ? TextFormatFlags.SingleLine : 0);
            TextRenderer.DrawText(e.Graphics, c.Text, c.Font, r, Current.SubtleText, flags);
        }
        /// <summary>Windows has no dark up-down buttons.</summary>
        static void Spinner(object sender, PaintEventArgs e)
        {
            var c = (Control)sender; var t = Current; int h = c.Height / 2; e.Graphics.Clear(t.Surface); using (var p = new Pen(t.Border)) { e.Graphics.DrawLine(p, 0, 0, 0, c.Height); e.Graphics.DrawLine(p, 0, h, c.Width, h); }
            Arrow(e.Graphics, new Rectangle(0, 0, c.Width, h), true, c.Enabled); Arrow(e.Graphics, new Rectangle(0, h, c.Width, c.Height - h), false, c.Enabled);
        }
        internal static void Arrow(Graphics g, Rectangle r, bool up, bool enabled)
        {
            int s = Math.Max(3, Math.Min(r.Width, r.Height) / 4), x = r.X + r.Width / 2, y = r.Y + r.Height / 2, d = up ? -1 : 1; using (var b = new SolidBrush(enabled ? Current.Text : Current.SubtleText)) g.FillPolygon(b, new[] { new Point(x - s, y - d * s / 2), new Point(x + s, y - d * s / 2), new Point(x, y + d * s / 2 + d) });
        }
        static void Header(ListView l, bool dark)
        {
            if (l.View != View.Details || l.HeaderStyle == ColumnHeaderStyle.None) return;
            l.DrawColumnHeader -= DrawHeader; l.DrawItem -= DrawDefault; l.DrawSubItem -= DrawSub; l.Resize -= Fill; l.OwnerDraw = dark; if (!dark) return;
            l.DrawColumnHeader += DrawHeader; l.DrawItem += DrawDefault; l.DrawSubItem += DrawSub; l.Resize += Fill; Fill(l, EventArgs.Empty);
        }
        /// <summary>The header right of the last column stays white, so the last column fills the list.</summary>
        static void Fill(object s, EventArgs e) { var l = (ListView)s; int used = 0; foreach (ColumnHeader h in l.Columns) used += h.Width; if (l.Columns.Count > 0 && used < l.ClientSize.Width) l.Columns[l.Columns.Count - 1].Width += l.ClientSize.Width - used; }
        static void DrawDefault(object s, DrawListViewItemEventArgs e) => e.DrawDefault = !e.Item.Selected;
        static void DrawSub(object s, DrawListViewSubItemEventArgs e)
        {
            if (!e.Item.Selected) { e.DrawDefault = true; return; }
            using (var b = new SolidBrush(Current.Pressed)) e.Graphics.FillRectangle(b, e.Bounds); TextRenderer.DrawText(e.Graphics, e.SubItem.Text, e.Item.Font, Rectangle.Inflate(e.Bounds, -4, 0), Current.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : 0));
        }
        static void DrawHeader(object s, DrawListViewColumnHeaderEventArgs e)
        {
            var r = e.Bounds; if (e.ColumnIndex == ((ListView)s).Columns.Count - 1) { r.Width = Math.Max(r.Width, ((ListView)s).ClientSize.Width - r.X); e.Graphics.SetClip(r); }
            using (var b = new SolidBrush(Current.Window)) e.Graphics.FillRectangle(b, r); using (var p = new Pen(Current.Border)) { e.Graphics.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1); e.Graphics.DrawLine(p, e.Bounds.Right - 1, r.Top + 3, e.Bounds.Right - 1, r.Bottom - 4); }
            TextRenderer.DrawText(e.Graphics, e.Header.Text, e.Font, Rectangle.Inflate(e.Bounds, -4, 0), Current.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : 0));
        }
        static void ApplyTo(Control c, Theme t)
        {
            if (Equals(c.Tag, "notheme")) return;
            switch (c)
            {
                case ToolStrip ts: ts.Renderer = Renderer; ts.BackColor = t.Window; ts.ForeColor = t.Text; return;
                case Button b:
                    if (!b.UseVisualStyleBackColor && b.Text.Length == 0 && b.Image == null) break; // swatch
                    if (t.Dark) { b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderColor = t.Border; b.BackColor = t.Surface; b.ForeColor = t.Text; }
                    else if (b.FlatStyle == FlatStyle.Flat && b.FlatAppearance.BorderSize > 0) { b.FlatStyle = FlatStyle.Standard; b.ForeColor = t.Text; b.UseVisualStyleBackColor = true; }
                    else b.ForeColor = t.Text;
                    break;
                case TextBoxBase tb:
                    tb.BackColor = tb.ReadOnly ? t.Window : t.Field; tb.ForeColor = t.Text;
                    if (tb.BorderStyle == BorderStyle.Fixed3D) tb.BorderStyle = BorderStyle.FixedSingle;
                    if (tb.Multiline) Native.DarkControl(tb, t.Dark);
                    break;
                case ComboBox cb: cb.BackColor = t.Field; cb.ForeColor = t.Text; cb.FlatStyle = t.Dark ? FlatStyle.Flat : FlatStyle.Standard; ComboPainter.Attach(cb); break;
                case TreeView tv: tv.BackColor = t.Surface; tv.ForeColor = t.Text; tv.LineColor = t.Border; Native.DarkControl(tv, t.Dark); break;
                case ListView lv: lv.BackColor = t.Surface; lv.ForeColor = t.Text; Native.DarkControl(lv, t.Dark); Header(lv, t.Dark); break;
                case ListBox lb: lb.BackColor = t.Surface; lb.ForeColor = t.Text; Native.DarkControl(lb, t.Dark); break;
                case NumericUpDown nu: nu.BackColor = t.Field; nu.ForeColor = t.Text; foreach (Control k in nu.Controls) if (!(k is TextBox)) { k.Paint -= Spinner; if (t.Dark) k.Paint += Spinner; k.Invalidate(); } return;
                case DataGridView dg:
                    dg.BackgroundColor = t.Surface; dg.GridColor = t.Border; dg.EnableHeadersVisualStyles = !t.Dark;
                    dg.DefaultCellStyle.BackColor = t.Surface; dg.DefaultCellStyle.ForeColor = t.Text;
                    dg.ColumnHeadersDefaultCellStyle.BackColor = t.Window; dg.ColumnHeadersDefaultCellStyle.ForeColor = t.Text;
                    return;
                case LinkLabel ll: ll.LinkColor = ll.ActiveLinkColor = ll.VisitedLinkColor = t.Accent; ll.ForeColor = t.Text; break;
                case GroupBox gb: gb.ForeColor = t.Text; break;
                case TabPage tp: tp.UseVisualStyleBackColor = !t.Dark; if (t.Dark) tp.BackColor = t.Window; tp.ForeColor = t.Text; break;
            }
            if (c is Label || c is ButtonBase) { c.Paint -= DisabledText; if (t.Dark) c.Paint += DisabledText; }
            if (c.ContextMenuStrip != null) c.ContextMenuStrip.Renderer = Renderer;
            foreach (Control k in c.Controls) ApplyTo(k, t);
            c.Invalidate();
        }
    }

    /// <summary>Paints the button, the frame and the disabled state of combo boxes in the dark theme, where Windows leaves them white.</summary>
    internal sealed class ComboPainter : NativeWindow
    {
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(int color);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern int SetBkColor(IntPtr dc, int color);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int color);
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, ComboPainter> known = new System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, ComboPainter>();
        readonly ComboBox box; IntPtr brush; int brushColor = -1;
        ComboPainter(ComboBox c) { box = c; if (c.IsHandleCreated) AssignHandle(c.Handle); c.HandleCreated += (s, e) => AssignHandle(c.Handle); c.EnabledChanged += (s, e) => c.Invalidate(true); c.Disposed += (s, e) => { if (brush != IntPtr.Zero) DeleteObject(brush); brush = IntPtr.Zero; }; }
        public static void Attach(ComboBox c) { if (!known.TryGetValue(c, out _)) known.Add(c, new ComboPainter(c)); c.Invalidate(true); }
        protected override void WndProc(ref Message m)
        {
            var t = Theme.Current;
            if (m.Msg == 0x138 && t.Dark) // WM_CTLCOLORSTATIC: the edit part while disabled
            {
                int c = ColorTranslator.ToWin32(t.Field); if (c != brushColor) { if (brush != IntPtr.Zero) DeleteObject(brush); brush = CreateSolidBrush(c); brushColor = c; }
                SetBkColor(m.WParam, c); SetTextColor(m.WParam, ColorTranslator.ToWin32(t.SubtleText)); m.Result = brush; return;
            }
            base.WndProc(ref m); if (m.Msg != 0xF || !t.Dark || box.IsDisposed) return;
            using (var g = Graphics.FromHwnd(Handle))
            {
                int w = box.Width, h = box.Height, b = SystemInformation.GetVerticalScrollBarWidthForDpi(box.DeviceDpi); var button = new Rectangle(w - b - 1, 1, b, h - 2);
                if (!box.Enabled)
                    using (var f = new SolidBrush(t.Field)) { if (box.DropDownStyle == ComboBoxStyle.DropDownList) { g.FillRectangle(f, 0, 0, w, h); TextRenderer.DrawText(g, box.Text, box.Font, new Rectangle(2, 0, w - b - 4, h), t.SubtleText, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix); } else using (var p = new Pen(t.Field, 6)) g.DrawRectangle(p, 1, 1, w - 3, h - 3); }
                using (var f = new SolidBrush(t.Surface)) g.FillRectangle(f, button); Theme.Arrow(g, button, false, box.Enabled); using (var p = new Pen(t.Border)) g.DrawRectangle(p, 0, 0, w - 1, h - 1);
            }
        }
    }

    internal sealed class FlatRenderer : ToolStripProfessionalRenderer
    {
        readonly Theme t;
        public FlatRenderer(Theme theme) : base(new Colors(theme)) { t = theme; RoundedEdges = false; }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) { using (var p = new Pen(t.Border)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!(e.Item is ToolStripTextBox)) e.TextColor = e.Item.Enabled ? t.Text : Color.FromArgb(t.Dark ? 110 : 160, t.Dark ? 116 : 166, t.Dark ? 120 : 170);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = e.Item.Enabled ? t.Text : t.SubtleText; base.OnRenderArrow(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle; int s = Math.Max(12, r.Height * 3 / 4);
            using (var b = new SolidBrush(t.Pressed)) e.Graphics.FillRectangle(b, r);
            if (e.Item.Image == null) e.Graphics.DrawImage(Icons.Get("check", s, t), r.X + (r.Width - s) / 2, r.Y + (r.Height - s) / 2);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var p = new Pen(t.Border))
                if (e.Vertical) e.Graphics.DrawLine(p, e.Item.Width / 2, 5, e.Item.Width / 2, e.Item.Height - 6);
                else e.Graphics.DrawLine(p, 8, e.Item.Height / 2, e.Item.Width - 8, e.Item.Height / 2);
        }
        sealed class Colors : ProfessionalColorTable
        {
            readonly Theme t; public Colors(Theme theme) { t = theme; UseSystemColors = false; }
            public override Color ToolStripGradientBegin => t.Window; public override Color ToolStripGradientMiddle => t.Window; public override Color ToolStripGradientEnd => t.Window;
            public override Color MenuStripGradientBegin => t.Window; public override Color MenuStripGradientEnd => t.Window;
            public override Color StatusStripGradientBegin => t.Window; public override Color StatusStripGradientEnd => t.Window;
            public override Color ToolStripDropDownBackground => t.Surface; public override Color ToolStripBorder => t.Border; public override Color MenuBorder => t.Border;
            public override Color ImageMarginGradientBegin => t.Surface; public override Color ImageMarginGradientMiddle => t.Surface; public override Color ImageMarginGradientEnd => t.Surface;
            public override Color MenuItemSelected => t.Hover; public override Color MenuItemBorder => t.Hover;
            public override Color MenuItemSelectedGradientBegin => t.Hover; public override Color MenuItemSelectedGradientEnd => t.Hover;
            public override Color MenuItemPressedGradientBegin => t.Pressed; public override Color MenuItemPressedGradientMiddle => t.Pressed; public override Color MenuItemPressedGradientEnd => t.Pressed;
            public override Color ButtonSelectedBorder => t.Hover; public override Color ButtonSelectedHighlight => t.Hover;
            public override Color ButtonSelectedGradientBegin => t.Hover; public override Color ButtonSelectedGradientMiddle => t.Hover; public override Color ButtonSelectedGradientEnd => t.Hover;
            public override Color ButtonPressedGradientBegin => t.Pressed; public override Color ButtonPressedGradientMiddle => t.Pressed; public override Color ButtonPressedGradientEnd => t.Pressed;
            public override Color ButtonPressedBorder => t.Pressed; public override Color ButtonCheckedGradientBegin => t.Pressed; public override Color ButtonCheckedGradientMiddle => t.Pressed;
            public override Color ButtonCheckedGradientEnd => t.Pressed; public override Color ButtonCheckedHighlight => t.Pressed; public override Color CheckBackground => t.Pressed;
            public override Color CheckSelectedBackground => t.Pressed; public override Color CheckPressedBackground => t.Pressed;
            public override Color OverflowButtonGradientBegin => t.Window; public override Color OverflowButtonGradientMiddle => t.Window; public override Color OverflowButtonGradientEnd => t.Window;
            public override Color SeparatorDark => t.Border; public override Color SeparatorLight => t.Border; public override Color GripDark => t.Border; public override Color GripLight => t.Window;
        }
    }
}
