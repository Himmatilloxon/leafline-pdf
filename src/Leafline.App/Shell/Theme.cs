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
                case ComboBox cb: cb.BackColor = t.Field; cb.ForeColor = t.Text; cb.FlatStyle = t.Dark ? FlatStyle.Flat : FlatStyle.Standard; break;
                case TreeView tv: tv.BackColor = t.Surface; tv.ForeColor = t.Text; tv.LineColor = t.Border; Native.DarkControl(tv, t.Dark); break;
                case ListView lv: lv.BackColor = t.Surface; lv.ForeColor = t.Text; Native.DarkControl(lv, t.Dark); break;
                case ListBox lb: lb.BackColor = t.Surface; lb.ForeColor = t.Text; Native.DarkControl(lb, t.Dark); break;
                case NumericUpDown nu: nu.BackColor = t.Field; nu.ForeColor = t.Text; return;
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
