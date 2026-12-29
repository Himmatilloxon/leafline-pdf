using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.App.Tools;
using Leafline.Core;

namespace Leafline.App.Dialogs
{
    internal sealed class CombineDialog : FormDialog
    {
        private sealed class Entry { public PageOps.OpenedFile File; public string Range = "All pages"; public bool Image; }
        private readonly ListView _list = new ListView(); private readonly TextBox _range; private readonly CheckBox _marks, _open; private bool _sync;
        public static void Show(IAppHost h) { using (var d = new CombineDialog(h)) d.Go(); }

        internal CombineDialog(IAppHost h) : base(h, "Combine files", "Combine…")
        {
            _list.View = View.Details; _list.FullRowSelect = true; _list.HideSelection = false; _list.Size = new Size(560, 230); _list.MinimumSize = new Size(560, 230); _list.Name = "FileList"; _list.AccessibleName = "Files to combine, in order";
            _list.AllowDrop = true; _list.ShowItemToolTips = true; _list.HeaderStyle = ColumnHeaderStyle.Nonclickable; int U(int v) => LogicalToDeviceUnits(v);
            _list.Columns.Add("File", U(300)); _list.Columns.Add("Pages used", U(130)); _list.Columns.Add("Pages in file", U(100));
            Custom(null, _list); var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            void B(string t, Action a) { var b = new Button { Text = t, AutoSize = true, Name = "Combine" + t.Replace(" ", "").TrimEnd('…') }; b.Click += (s, e) => Kit.Try(Host, () => { a(); Revalidate(); }); bar.Controls.Add(b); }
            B("Add files…", () => { var f = Kit.AskOpen(h, "Add files", "PDF and images|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff", true, this); if (f != null) Add(f); });
            B("Move up", () => Shift(-1)); B("Move down", () => Shift(1)); B("Remove", RemoveSelected); Custom(null, bar);
            _range = Field("Pages of selected file", ""); _range.Enabled = false; _marks = Tick("Add a bookmark for each file", true); _open = Tick("Open the combined file", true);
            Note("Drop files into the list to add them. Form fields and signatures inside the files may not survive combining.");
            _list.SelectedIndexChanged += (s, e) => { _sync = true; var x = Sel; _range.Enabled = x != null && !x.Image; _range.Text = x == null || x.Image ? "" : x.Range; _sync = false; };
            _range.TextChanged += (s, e) => { if (_sync || Sel == null) return; Sel.Range = _range.Text; _list.SelectedItems[0].SubItems[1].Text = _range.Text; };
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); else if (e.Alt && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)) { Shift(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = true; } Revalidate(); };
            _list.ItemDrag += (s, e) => _list.DoDragDrop(e.Item, DragDropEffects.Move); _list.DragEnter += Over; _list.DragOver += Over; _list.DragDrop += Drop;
            Check(() => _list.Items.Count == 0 ? "Add the files you want to join." : null);
            Check(() =>
            {
                foreach (ListViewItem i in _list.Items) try { Parse((Entry)i.Tag); } catch (FormatException ex) { return i.Text + ": " + ex.Message; }
                return _list.Items.Count == 1 ? "Add at least one more file." : null;
            });
            if (h.Document?.FilePath != null && !h.Document.IsModified) Shown += (s, e) => { Kit.Try(h, () => Add(new[] { h.Document.FilePath })); Revalidate(); };
        }
        private Entry Sel => _list.SelectedItems.Count == 1 ? (Entry)_list.SelectedItems[0].Tag : null;
        private static int[] Parse(Entry e) => e.Image || e.Range.Trim().Equals("All pages", StringComparison.OrdinalIgnoreCase) ? null : PageRange.Parse(e.Range, e.File.Pages);

        internal void Add(IEnumerable<string> files, int at = -1)
        {
            var bad = new List<string>(); bool signed = false;
            foreach (var f in files)
                try
                {
                    bool img = PageOps.IsImage(f); var x = img ? new PageOps.OpenedFile { Path = f, Pages = 1 } : PageOps.Probe(Host, f, this);
                    if (x == null) { bad.Add(Path.GetFileName(f) + ": skipped"); continue; }
                    signed |= x.Signed; var item = new ListViewItem(new[] { Path.GetFileName(f), img ? "Picture" : "All pages", img ? "–" : x.Pages.ToString() }) { Tag = new Entry { File = x, Image = img }, ToolTipText = f };
                    if (at >= 0) _list.Items.Insert(at++, item); else _list.Items.Add(item);
                }
                catch (PdfException ex) { bad.Add(Path.GetFileName(f) + ": " + ex.Message); }
            if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true;
            Revalidate();
            if (bad.Count > 0) Kit.Info(Host, "Files not added", string.Join("\n", bad), this);
            if (signed) Kit.Info(Host, "Signed file", "At least one file has a digital signature. The combined file will not keep it.", this);
        }
        private void RemoveSelected() { foreach (var i in _list.SelectedItems.Cast<ListViewItem>().ToList()) _list.Items.Remove(i); }
        private void Shift(int d)
        {
            var s = _list.SelectedItems.Cast<ListViewItem>().OrderBy(i => i.Index * -d).ToList(); if (s.Count == 0 || s.Any(i => i.Index + d < 0 || i.Index + d >= _list.Items.Count)) return;
            foreach (var i in s) { int n = i.Index + d; _list.Items.Remove(i); _list.Items.Insert(n, i); i.Selected = true; }
            s[0].EnsureVisible(); _list.Focus();
        }
        private static void Over(object s, DragEventArgs e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : e.Data.GetDataPresent(typeof(ListViewItem)) ? DragDropEffects.Move : DragDropEffects.None;
        private void Drop(object sender, DragEventArgs e)
        {
            var p = _list.PointToClient(new Point(e.X, e.Y)); var t = _list.GetItemAt(p.X, p.Y); int at = t?.Index ?? _list.Items.Count;
            if (e.Data.GetData(typeof(ListViewItem)) is ListViewItem i && i.ListView == _list) { if (t == i) return; _list.Items.Remove(i); _list.Items.Insert(Math.Min(_list.Items.Count, at), i); i.Selected = true; Revalidate(); }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] f)
                BeginInvoke((Action)(() => { Kit.Try(Host, () => Add(f.Where(x => PageOps.IsImage(x) || x.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)), at)); Revalidate(); }));
        }
        private void Go()
        {
            if (!Run()) return;
            var items = _list.Items.Cast<ListViewItem>().Select(i => (Entry)i.Tag).Select(e => new CombineItem { Path = e.File.Path, Password = e.File.Password, Pages = Parse(e) }).ToList();
            var path = Kit.AskSave(Host, "Save combined file", Kit.PdfFilter, "Combined.pdf"); if (path == null) return;
            if (items.Any(i => string.Equals(Path.GetFullPath(i.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))) throw new PdfException("Choose a file name that is not one of the files being combined.");
            bool marks = _marks.Checked;
            if (Host.RunWithProgress("Combining files", (p, ct) => PdfEngine.Combine(items, path, marks, p, ct))) { if (_open.Checked) Host.OpenFile(path); else Host.SetStatus("Saved " + path); }
        }
    }
}
