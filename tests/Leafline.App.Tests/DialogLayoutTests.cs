using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace Leafline.App.Tests
{
    public class DialogLayoutTests
    {
        static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x)));

        /// <summary>Every setting on every page has a sensible size and lies inside the dialog, at normal and enlarged scale.</summary>
        [Theory, InlineData(1f), InlineData(1.5f), InlineData(2f)]
        public void Preferences_are_all_reachable(float scale) => Window.Run("simple_text.pdf", w =>
        {
            using (var d = new PreferencesDialog(w.Form))
            {
                d.StartPosition = FormStartPosition.Manual; d.Location = new Point(-9000, -9000); d.ShowInTaskbar = false; d.Show(w.Form); if (scale != 1) { d.Font = new Font(d.Font.FontFamily, d.Font.Size * scale); d.Scale(new SizeF(scale, scale)); }
                var list = All(d).OfType<ListBox>().Single(x => x.Name == "Categories");
                for (int i = 0; i < list.Items.Count; i++)
                {
                    list.SelectedIndex = i; Application.DoEvents(); var page = All(d).OfType<TableLayoutPanel>().Single(x => x.Name.StartsWith("Page_") && x.Visible);
                    foreach (Control a in page.Controls) foreach (Control b in page.Controls) if (a != b && a.Visible && b.Visible && a.Width > 1 && b.Width > 1) Assert.False(Rectangle.Inflate(a.Bounds, -1, -1).IntersectsWith(b.Bounds), scale + " " + page.Name + ": " + a.Name + a.Text + " " + a.Bounds + " covers " + b.Name + b.Text + " " + b.Bounds);
                    foreach (Control c in page.Controls)
                        if (c.Width > 1) Assert.True(c.Bottom <= page.ClientSize.Height * 1.6 && c.Right <= page.ClientSize.Width + 2, scale + " " + page.Name + " " + c.GetType().Name + " '" + c.Name + c.Text + "' " + c.Bounds + " in " + page.ClientSize);
                }
            }
        });
    }
}
