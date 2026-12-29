using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Leafline.App
{
    internal sealed class HomeView : Panel
    {
        readonly MainForm shell; readonly ListBox list = new RecentList(); readonly Label title, hint, recent; readonly Button open; readonly Dictionary<string, string> details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        sealed class RecentList : ListBox { public RecentList() { SetStyle(ControlStyles.OptimizedDoubleBuffer, true); } }
        public HomeView(MainForm owner)
        {
            shell = owner; Name = "Home"; AccessibleName = "Home";
            title = new Label { Text = "Leafline PDF", AutoSize = true, Font = new Font("Segoe UI Semibold", 20f) };
            hint = new Label { Text = "Open a PDF, or drop files anywhere in this window.", AutoSize = true };
            open = new Button { Text = "&Open a file…", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(this.Px(10), this.Px(4), this.Px(10), this.Px(4)), Name = "HomeOpen", AccessibleName = "Open a file" };
            open.Click += (s, e) => shell.OpenWithDialog();
            recent = new Label { Text = "Recent files", AutoSize = true, Font = new Font("Segoe UI Semibold", 11f) };
            list.Name = "RecentFiles"; list.AccessibleName = "Recent files"; list.BorderStyle = BorderStyle.None; list.DrawMode = DrawMode.OwnerDrawFixed; list.IntegralHeight = false;
            list.DrawItem += DrawRow; list.MouseClick += (s, e) => { int i = list.IndexFromPoint(e.Location); if (e.Button == MouseButtons.Left && i >= 0) shell.OpenFile((string)list.Items[i]); };
            list.KeyDown += (s, e) => { if (list.SelectedItem is string f) { if (e.KeyCode == Keys.Return) shell.OpenFile(f); else if (e.KeyCode == Keys.Delete) { shell.Preferences.RemoveRecent(f); RefreshList(); } } };
            var menu = new ContextMenuStrip(); list.ContextMenuStrip = menu;
            menu.Opening += (s, e) => { int i = list.IndexFromPoint(list.PointToClient(MousePosition)); if (i >= 0) list.SelectedIndex = i; e.Cancel = list.SelectedItem == null; };
            menu.Items.Add("Open", null, (s, e) => shell.OpenFile((string)list.SelectedItem));
            menu.Items.Add("Open containing folder", null, (s, e) => shell.ShowInFolder((string)list.SelectedItem));
            menu.Items.Add("Remove from list", null, (s, e) => { shell.Preferences.RemoveRecent((string)list.SelectedItem); RefreshList(); });
            menu.Items.Add("Clear list", null, (s, e) => { shell.Preferences.Set("recent", null); RefreshList(); });
            Controls.AddRange(new Control[] { title, hint, open, recent, list });
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) RefreshList(); }
        public void RefreshList()
        {
            var files = shell.Preferences.Recent; list.BeginUpdate(); list.Items.Clear(); list.Items.AddRange(files); list.EndUpdate(); recent.Text = files.Length > 0 ? "Recent files" : "Recent files appear here";
            Task.Run(() =>
            {
                var found = new Dictionary<string, string>();
                foreach (var f in files) try { var i = new FileInfo(f); found[f] = i.Exists ? i.LastWriteTime.ToString("g") + "   " + Ui.FileSize(i.Length) : "not found"; } catch { }
                this.Post(() => { foreach (var p in found) details[p.Key] = p.Value; list.Invalidate(); });
            });
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e); if (list == null) return;
            int w = Math.Min(Width - this.Px(48), this.Px(760)), x = Math.Max(this.Px(24), (Width - w) / 2), y = this.Px(36);
            title.Location = new Point(x - this.Px(4), y); y += title.Height + this.Px(4); hint.Location = new Point(x, y); y += hint.Height + this.Px(16);
            open.Location = new Point(x, y); y += open.Height + this.Px(26); recent.Location = new Point(x - 2, y); y += recent.Height + this.Px(6);
            list.ItemHeight = Math.Min(255, this.Px(46)); list.SetBounds(x, y, Math.Max(50, w), Math.Max(20, Height - y - this.Px(16)));
        }
        protected override void OnPaint(PaintEventArgs e) { }
        void DrawRow(object s, DrawItemEventArgs e)
        {
            if (e.Index < 0) return; var t = Theme.Current; var g = e.Graphics; var r = e.Bounds; string f = (string)list.Items[e.Index];
            using (var b = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? t.Hover : t.Window)) g.FillRectangle(b, r);
            int i = this.Px(24); g.DrawImage(Icons.Get("pdf", i, t), r.X + this.Px(8), r.Y + (r.Height - i) / 2);
            int x = r.X + this.Px(42), dw = this.Px(190); details.TryGetValue(f, out var d);
            var one = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine; string dir = ""; try { dir = Path.GetDirectoryName(f); } catch { }
            TextRenderer.DrawText(g, Path.GetFileName(f), Font, new Rectangle(x, r.Y + this.Px(5), r.Right - x - dw, this.Px(20)), t.Text, one);
            TextRenderer.DrawText(g, dir, Font, new Rectangle(x, r.Y + this.Px(23), r.Right - x - dw, this.Px(20)), t.SubtleText, one | TextFormatFlags.PathEllipsis);
            TextRenderer.DrawText(g, d ?? "", Font, new Rectangle(r.Right - dw, r.Y, dw - this.Px(8), r.Height), t.SubtleText, one | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
        public void ApplyTheme() { Theme.Apply(this); BackColor = Theme.Current.Window; list.BackColor = Theme.Current.Window; hint.ForeColor = Theme.Current.SubtleText; }
    }
}
