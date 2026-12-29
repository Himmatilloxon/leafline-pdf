using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.App.Printing;
using Leafline.Core;

namespace Leafline.App
{
    internal sealed class PrintDialogEx : DialogBase
    {
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] static extern int DocumentProperties(IntPtr hwnd, IntPtr printer, string name, IntPtr output, IntPtr input, int mode);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool OpenPrinter(string name, out IntPtr h, IntPtr defaults);
        [DllImport("winspool.drv")] static extern bool ClosePrinter(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);

        readonly MainForm shell; readonly DocumentTab tab; readonly IPdfDocument doc; readonly ComboBox printer, pages, subset, size, perSheet, order, sides, duplex, orientation, comments, quality; readonly NumericUpDown copies, custom; readonly CheckBox collate, gray, reverse, borders, bindRight, fromPage; readonly TextBox range; readonly Label note = new Label(), sheetText = new Label(); readonly Preview preview = new Preview(); readonly ThinScrollBar slider = new ThinScrollBar(false);
        readonly TableLayoutPanel g; readonly Dictionary<Control, Label> labels = new Dictionary<Control, Label>(); PrinterSettings settings = new PrinterSettings(); PageSettings pageSettings; SizeF paper = new SizeF(595, 842); RectangleF printable = new RectangleF(12, 12, 571, 818); bool canDuplex, loading = true; List<Sheet> sheets = new List<Sheet>(); int shown, generation;

        public PrintDialogEx(MainForm owner, DocumentTab t) : base("Print", 860, 590, "Print")
        {
            shell = owner; tab = t; doc = t.Document; var s = shell.Preferences; g = Grid(118); g.Dock = DockStyle.Left; g.Width = 420; g.Padding = new Padding(0, 0, 14, 0);
            printer = Pick("Printer:", 0, "(no printer)"); var props = Row(g, "", new Button { Text = "Printer properties…", AutoSize = true, MinimumSize = new Size(120, 26) }); props.Click += (x, e) => ShowProperties();
            copies = Row(g, "Copies:", new NumericUpDown { Minimum = 1, Maximum = 999, Width = 70 }); collate = Check("Collate copies", true); gray = Check("Print in greyscale", false);
            pages = Pick("Pages:", 0, "All pages", "Current page", "Selected pages", "Range"); range = Row(g, "Range:", new TextBox { Name = "Range", Text = "1-" + doc.PageCount }); subset = Pick("Subset:", 0, "Odd and even pages", "Odd pages only", "Even pages only"); reverse = Check("Reverse order", false);
            size = Pick("Page sizing:", s.Int("print.size", 1), "Fit to paper", "Shrink oversized pages", "Actual size", "Custom scale", "Several pages per sheet", "Booklet"); custom = Row(g, "Scale (%):", new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 100, Width = 70 });
            perSheet = Pick("Pages per sheet:", 0, "2", "4", "6", "9", "16"); order = Pick("Order:", 0, "Across, then down", "Across from the right", "Down, then across", "Down from the right"); borders = Check("Print page borders", false); sides = Pick("Booklet:", 0, "Both sides", "Front sides only", "Back sides only"); bindRight = Check("Binding on the right", false);
            fromPage = Check("Choose the paper by PDF page size", false); duplex = Pick("Two-sided:", 0, "Off", "Flip on long edge", "Flip on short edge"); orientation = Pick("Orientation:", 0, "Automatic", "Portrait", "Landscape"); comments = Pick("Comments:", s.Int("print.comments", 0), "Document and comments", "Document only"); quality = Pick("Quality:", s.Int("print.quality", 1), "Draft (150 dpi)", "Standard (300 dpi)", "High (600 dpi)"); End();
            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0) }; preview.Dock = DockStyle.Fill; slider.Dock = DockStyle.Bottom; slider.Height = 16; slider.Name = slider.AccessibleName = "Preview sheet"; sheetText.Dock = DockStyle.Bottom; sheetText.Height = 24; sheetText.TextAlign = ContentAlignment.MiddleCenter; sheetText.Name = "SheetInfo"; note.Dock = DockStyle.Bottom; note.Height = 34; note.Name = "PrintNote"; note.TextAlign = ContentAlignment.MiddleLeft;
            right.Controls.Add(preview); right.Controls.Add(slider); right.Controls.Add(sheetText); right.Controls.Add(note); Content.Controls.Add(right); Content.Controls.Add(g); slider.Scrolled += v => { shown = (int)Math.Round(v); ShowSheet(); }; preview.Wheel += d => { shown = Math.Max(0, Math.Min(sheets.Count - 1, shown + d)); ShowSheet(); };
            Ok.DialogResult = DialogResult.None; Ok.Click += (x, e) => Print(); if ((doc.Permissions & PdfPermissions.PrintHighQuality) == 0) { quality.SelectedIndex = 0; quality.Enabled = false; note.Text = "The author of this document allows low-resolution printing only."; }
            var chosen = tab.View.SelectedPages; if (chosen.Length > 1) pages.SelectedIndex = 2;
            foreach (var c in new[] { pages, subset, size, perSheet, order, sides, orientation, comments }) c.SelectedIndexChanged += (x, e) => Plan(); foreach (var c in new[] { reverse, borders, bindRight, fromPage, gray }) c.CheckedChanged += (x, e) => Plan(); custom.ValueChanged += (x, e) => Plan(); range.TextChanged += (x, e) => { if (pages.SelectedIndex != 3) pages.SelectedIndex = 3; else Plan(); };
            string[] names; try { names = PrinterSettings.InstalledPrinters.Cast<string>().OrderBy(n => n).ToArray(); } catch { names = new string[0]; } if (names.Length > 0) { printer.Items.Clear(); printer.Items.AddRange(names); var want = s.Get("print.printer"); if (want == null || !names.Contains(want)) want = settings.PrinterName; printer.SelectedIndex = Math.Max(0, Array.IndexOf(names, want)); } else { Ok.Enabled = props.Enabled = false; note.Text = "No printer is installed."; }
            printer.SelectedIndexChanged += (x, e) => LoadPrinter(); loading = false; Done();
        }
        ComboBox Pick(string label, int index, params string[] items) { var c = Choice(g, label, index, items); c.Width = 250; return c; }
        CheckBox Check(string text, bool on) => Row(g, "", new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(3, 2, 0, 2), Name = text.Replace(" ", ""), AccessibleName = text });
        void End() { g.RowCount++; g.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); foreach (Control c in g.Controls) if (g.GetColumn(c) == 1 && g.GetControlFromPosition(0, g.GetRow(c)) is Label l) { labels[c] = l; l.Margin = new Padding(0, 4, 6, 4); if (!(c is CheckBox)) c.Margin = new Padding(3, 2, 0, 2); } }
        void Show(Control c, bool on) { c.Visible = on; if (labels.TryGetValue(c, out var l)) l.Visible = on; }
        protected override void OnShown(EventArgs e) { base.OnShown(e); Plan(); LoadPrinter(); }

        /// <summary>Printer drivers can take seconds to answer, so ask them off the UI thread.</summary>
        void LoadPrinter()
        {
            if (printer.Items.Count == 0 || printer.Text == "(no printer)") return; string name = printer.Text; int gen = ++generation; Ok.Enabled = false; sheetText.Text = "Asking the printer…";
            Task.Run(() =>
            {
                var p = new PrinterSettings { PrinterName = name }; PageSettings ps = null; bool dup = false; SizeF z = paper; RectangleF a = printable; string error = null;
                try { if (!p.IsValid) throw new InvalidPrinterException(p); ps = p.DefaultPageSettings; ps.Landscape = false; Read(ps, ref z, ref a); dup = p.CanDuplex; } catch (Exception x) { error = x.Message; }
                this.Post(() => { if (gen != generation) return; settings = p; pageSettings = ps; paper = z; printable = a; canDuplex = dup; Ok.Enabled = error == null; if (error != null) note.Text = "This printer cannot be used: " + error; Plan(); });
            });
        }
        static void Read(PageSettings ps, ref SizeF paper, ref RectangleF area)
        {
            paper = new SizeF(ps.PaperSize.Width * 0.72f, ps.PaperSize.Height * 0.72f); var r = ps.PrintableArea; area = new RectangleF(r.X * 0.72f, r.Y * 0.72f, r.Width * 0.72f, r.Height * 0.72f);
            if (area.Width < 10 || area.Height < 10 || area.Right > paper.Width + 1 || area.Bottom > paper.Height + 1) area = new RectangleF(PointF.Empty, paper);
        }
        void ShowProperties()
        {
            if (pageSettings == null) return; IntPtr h = IntPtr.Zero, mode = IntPtr.Zero;
            try
            {
                if (!OpenPrinter(settings.PrinterName, out h, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception(); mode = settings.GetHdevmode(pageSettings); var p = GlobalLock(mode); int r = DocumentProperties(Handle, h, settings.PrinterName, p, p, 14); GlobalUnlock(mode);
                if (r == 1) { settings.SetHdevmode(mode); pageSettings.SetHdevmode(mode); if (settings.Copies > 1) copies.Value = Math.Min(copies.Maximum, settings.Copies); if (pageSettings.Landscape) { orientation.SelectedIndex = 2; pageSettings.Landscape = false; } gray.Checked |= !pageSettings.Color && settings.SupportsColor; Read(pageSettings, ref paper, ref printable); if (canDuplex) duplex.SelectedIndex = settings.Duplex == Duplex.Vertical ? 1 : settings.Duplex == Duplex.Horizontal ? 2 : 0; Plan(); }
            }
            catch (Exception e) { shell.ShowError(e.Message); } finally { if (mode != IntPtr.Zero) GlobalFree(mode); if (h != IntPtr.Zero) ClosePrinter(h); }
        }
        RenderFlags Flags => RenderFlags.Forms | (comments.SelectedIndex == 0 ? RenderFlags.Annotations : 0) | (gray.Checked ? RenderFlags.Grayscale : 0);
        void Plan()
        {
            if (loading) return; int m = size.SelectedIndex; g.SuspendLayout(); Show(range, pages.SelectedIndex == 3); Show(custom, m == 3); Show(perSheet, m == 4); Show(order, m == 4); Show(borders, m == 4); Show(sides, m == 5); Show(bindRight, m == 5); Show(fromPage, m < 4); Show(orientation, m != 5 && !(fromPage.Checked && m < 4)); Show(duplex, canDuplex && !(m == 5 && sides.SelectedIndex > 0)); g.ResumeLayout(true);
            if (m == 5 && sides.SelectedIndex == 0 && canDuplex && duplex.SelectedIndex == 0) duplex.SelectedIndex = 2;
            try
            {
                if (pages.SelectedIndex == 3 && range.Text.Trim() == "") throw new FormatException("Enter the pages to print, for example 1-3, 5.");
                int[] which = pages.SelectedIndex == 0 ? Enumerable.Range(0, doc.PageCount).ToArray() : pages.SelectedIndex == 1 ? new[] { tab.View.CurrentPage } : pages.SelectedIndex == 2 ? tab.View.SelectedPages : PageRange.Parse(range.Text, doc.PageCount);
                var o = new PlanOptions { Pages = PrintPlanner.Select(which, subset.SelectedIndex, reverse.Checked), Mode = m == 4 ? SheetMode.Multiple : m == 5 ? SheetMode.Booklet : SheetMode.Normal, Scaling = m < 4 ? new[] { PageScaling.Fit, PageScaling.Shrink, PageScaling.Actual, PageScaling.Custom }[m] : PageScaling.Fit, CustomScale = (float)custom.Value / 100, Orientation = (SheetOrientation)orientation.SelectedIndex, PerSheet = int.Parse(perSheet.Text), ColumnsFirst = order.SelectedIndex >= 2, ReverseOrder = order.SelectedIndex % 2 == 1, Sides = (BookletSides)sides.SelectedIndex, BindRight = bindRight.Checked, PaperFromPage = fromPage.Checked && m < 4 };
                sheets = PrintPlanner.Plan(p => tab.View.PageSize(p), paper, printable, o); if (doc.Permissions.HasFlag(PdfPermissions.PrintHighQuality)) note.Text = sheets.Count == 0 ? "No pages match this choice." : "";
            }
            catch (FormatException e) { sheets = new List<Sheet>(); note.Text = e.Message; }
            Ok.Enabled = sheets.Count > 0 && pageSettings != null; shown = Math.Max(0, Math.Min(shown, sheets.Count - 1)); ShowSheet();
        }
        void ShowSheet()
        {
            slider.Set(sheets.Count, 1, shown); var s = sheets.Count == 0 ? null : sheets[shown]; float scale = s == null || s.Items.Count == 0 ? 0 : s.Items[0].Bounds.Width / (s.Items[0].Rotation % 180 == 0 ? tab.View.PageSize(s.Items[0].Page).Width : tab.View.PageSize(s.Items[0].Page).Height);
            sheetText.Text = s == null ? "Nothing to print" : "Side " + (shown + 1) + " of " + sheets.Count + "   " + (s.Size.Width * 25.4 / 72).ToString("0") + " × " + (s.Size.Height * 25.4 / 72).ToString("0") + " mm" + (scale > 0 ? "   " + (scale * 100).ToString("0") + " %" : ""); preview.Show(doc, s, Flags | RenderFlags.Printing, borders.Checked && size.SelectedIndex == 4);
        }
        void Print()
        {
            var s = shell.Preferences; s.Set("print.printer", settings.PrinterName); s.SetInt("print.size", size.SelectedIndex); s.SetInt("print.quality", quality.SelectedIndex); s.SetInt("print.comments", comments.SelectedIndex);
            settings.Copies = (short)copies.Value; settings.Collate = collate.Checked; if (canDuplex) settings.Duplex = duplex.Visible ? new[] { Duplex.Simplex, Duplex.Vertical, Duplex.Horizontal }[duplex.SelectedIndex] : Duplex.Simplex; if (gray.Checked) pageSettings.Color = false;
            int dpi = new[] { 150, 300, 600 }[quality.SelectedIndex]; var plan = sheets; var flags = Flags; bool frame = borders.Checked && size.SelectedIndex == 4, own = fromPage.Checked && size.SelectedIndex < 4;
            try { if (shell.RunWithProgress("Printing", (p, ct) => PrintRunner.Print(doc, plan, settings, pageSettings, flags, dpi, frame, own, p, ct))) { shell.SetStatus("Sent " + plan.Count + (plan.Count == 1 ? " page" : " pages") + " to " + settings.PrinterName + "."); DialogResult = DialogResult.OK; } } catch (Exception e) { shell.ShowError(e.Message); }
        }
        protected override void Dispose(bool d) { if (d) preview.Dispose(); base.Dispose(d); }

        sealed class Preview : Control
        {
            Sheet sheet; Bitmap image; Sheet imageOf; public event Action<int> Wheel; IPdfDocument doc; RenderFlags flags; bool borders;
            public Preview() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Name = "PrintPreview"; AccessibleName = "Print preview"; AccessibleRole = AccessibleRole.Graphic; }
            float Scale1 => sheet == null ? 1 : Math.Min((Width - 16) / sheet.Size.Width, (Height - 16) / sheet.Size.Height);
            public void Show(IPdfDocument d, Sheet s, RenderFlags f, bool frame) { doc = d; sheet = s; flags = f; borders = frame; Request(); Invalidate(); }
            protected override void OnResize(EventArgs e) { base.OnResize(e); if (doc != null) Request(); }
            void Request()
            {
                if (sheet == null || !IsHandleCreated || Width < 30 || Height < 30) { RenderWorker.Submit(this, null); return; } var s = sheet; float k = Scale1; var f = flags; bool b = borders; int w = Math.Max(1, (int)(s.Size.Width * k)), h = Math.Max(1, (int)(s.Size.Height * k));
                RenderWorker.Submit(this, new List<RenderJob> { new RenderJob { Key = (s, w, f, b), Priority = 1, Run = ct => { var m = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb); try { using (var g = Graphics.FromImage(m)) { g.Clear(Color.White); g.ScaleTransform(k, k); PrintRunner.Draw(g, doc, s, f, 72 * k, b, ct); } } catch { m.Dispose(); throw; } this.Post(() => { if (IsDisposed || s != sheet) { m.Dispose(); return; } image?.Dispose(); image = m; imageOf = s; Invalidate(); }); } } });
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var t = Theme.Current; e.Graphics.Clear(t.Canvas); if (sheet == null) return; float k = Scale1; int w = (int)(sheet.Size.Width * k), h = (int)(sheet.Size.Height * k); var r = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
                e.Graphics.FillRectangle(Brushes.White, r); if (image != null && imageOf == sheet) e.Graphics.DrawImage(image, r); using (var p = new Pen(t.Shadow)) e.Graphics.DrawRectangle(p, r);
            }
            protected override void OnMouseWheel(MouseEventArgs e) => Wheel?.Invoke(-Math.Sign(e.Delta));
            protected override void Dispose(bool d) { if (d) { RenderWorker.Stop(this); image?.Dispose(); image = null; } base.Dispose(d); }
        }
    }
}
