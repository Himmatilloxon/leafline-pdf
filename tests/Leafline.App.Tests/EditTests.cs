using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;
using Xunit;
using Xunit.Abstractions;

namespace Leafline.App.Tests
{
    public class EditTests
    {
        readonly ITestOutputHelper log; public EditTests(ITestOutputHelper l) { log = l; }
        static PdfFormField Field(Window w, string name) => w.View.Document.Forms.GetPage(0).First(f => f.Name == name);
        static PointF Reach(Window w, string name) { var b = Field(w, name).Bounds; w.View.GoTo(0, b); w.Settle(); return w.At(0, b); }
        /// <summary>Opens a scratch copy so the corpus stays as it is.</summary>
        static void OnCopy(string corpus, Action<Window, string> test)
        {
            var path = Path.Combine(Path.GetTempPath(), "leafline-" + Guid.NewGuid().ToString("N") + ".pdf"); File.Copy(Window.Corpus(corpus), path);
            try { Window.Run(null, w => { w.Form.OpenFile(path); w.Settle(); test(w, path); }); } finally { File.Delete(path); }
        }

        [Fact]
        public void Text_and_check_fields_fill_undo_and_save() => OnCopy("acroform.pdf", (w, path) =>
        {
            w.View.SetZoom(1f); w.Click(Reach(w, "full_name")); var editor = w.View.Canvas.Controls.OfType<TextBox>().Single(); editor.Text = "Ada Žluťoučký"; w.View.CommitEditor(); w.Settle();
            Assert.Equal("Ada Žluťoučký", Field(w, "full_name").Value); Assert.True(w.View.Document.IsModified); bool was = Field(w, "terms").Checked; w.Click(Reach(w, "terms")); Assert.Equal(!was, Field(w, "terms").Checked);
            Assert.True(w.Form.Run("edit.undo")); w.Settle(); Assert.Equal(was, Field(w, "terms").Checked); Assert.True(w.Form.Run("edit.redo")); w.Settle();
            Assert.True(w.Form.SaveTab(w.Form.Tab, false)); Assert.False(w.View.Document.IsModified); w.Form.CloseTab(w.Form.Tab); w.Form.OpenFile(path); Assert.Equal("Ada Žluťoučký", Field(w, "full_name").Value); Assert.Equal(!was, Field(w, "terms").Checked);
        });
        [Fact]
        public void Escape_leaves_a_field_unchanged_and_tab_moves_on() => OnCopy("acroform.pdf", (w, path) =>
        {
            w.View.SetZoom(1f); w.Click(Reach(w, "full_name")); var editor = w.View.Canvas.Controls.OfType<TextBox>().Single(); var old = Field(w, "full_name").Value; editor.Text = "x"; w.Key(Keys.Escape, editor); Assert.Equal(old, Field(w, "full_name").Value); Assert.Empty(w.View.Canvas.Controls.OfType<TextBox>());
            w.Click(Reach(w, "full_name")); editor = w.View.Canvas.Controls.OfType<TextBox>().Single(); editor.Text = "y"; w.Key(Keys.Tab, editor); Assert.Equal("y", Field(w, "full_name").Value); Assert.NotSame(editor, w.View.Canvas.Controls.OfType<TextBox>().SingleOrDefault()); w.View.CommitEditor(); w.Form.SaveTab(w.Form.Tab, false);
        });
        [Fact]
        public void Thumbnails_move_and_delete_pages() => OnCopy("simple_text.pdf", (w, path) =>
        {
            w.Form.Tab.Nav.Show("pages"); w.Settle(); ThumbnailPane Find(Control c) => c as ThumbnailPane ?? c.Controls.Cast<Control>().Select(Find).FirstOrDefault(x => x != null); var pane = Find(w.Form); Assert.NotNull(pane);
            string Heads() => string.Join("", Enumerable.Range(0, w.View.PageCount).Select(p => { var t = w.View.Document.Text.GetText(p); return t.Substring(t.IndexOf("page ", StringComparison.Ordinal) + 5, 1); }));
            w.ClickOn(pane, new Point(pane.Width / 2, 60)); Assert.Equal(new[] { 0 }, pane.SelectionForCommands()); pane.MovePages(3); w.Settle(); Assert.Equal("23145", Heads()); Assert.Equal(new[] { 2 }, pane.SelectionForCommands());
            w.Form.Run("edit.undo"); w.Settle(); Assert.Equal("12345", Heads()); w.View.Document.Pages.Delete(new[] { 4 }); w.Settle(); Assert.Equal(4, w.View.PageCount); w.View.GoTo(3); w.Settle(); w.Form.SaveTab(w.Form.Tab, false);
        });
        [Fact]
        public void Memory_and_responsiveness_over_a_long_session()
        {
            Window.Run("thousand_pages.pdf", w =>
            {
                var me = System.Diagnostics.Process.GetCurrentProcess(); long Mb() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); me.Refresh(); return me.PrivateMemorySize64 >> 20; }
                long start = Mb(); int worst = 0; var clock = new System.Diagnostics.Stopwatch();
                for (int p = 0; p < 1000; p += 3) { clock.Restart(); w.View.GoTo(p); w.View.Canvas.Update(); Application.DoEvents(); worst = Math.Max(worst, (int)clock.ElapsedMilliseconds); if (p % 30 == 0) w.Settle(); }
                w.Settle(); long scrolled = Mb(); w.Form.CloseTab(w.Form.Tab); long baseline = 0;
                for (int i = 0; i < 12; i++) { w.Form.OpenFile(Window.Corpus("simple_text.pdf")); w.Settle(); w.Form.CloseTab(w.Form.Tab); Application.DoEvents(); if (i == 1) baseline = Mb(); }
                long end = Mb(); w.Form.OpenFile(Window.Corpus("vector_heavy.pdf")); int heavy = 0; for (int i = 0; i < 60; i++) { clock.Restart(); w.View.ScrollBy(0, 150, false); w.View.Canvas.Update(); Application.DoEvents(); heavy = Math.Max(heavy, (int)clock.ElapsedMilliseconds); System.Threading.Thread.Sleep(10); }
                log.WriteLine($"MEASURE start {start} MB, after 1000 pages {scrolled} MB, slowest step {worst} ms, 10 open/close {baseline}->{end} MB, slowest step on heavy pages {heavy} ms, cache limit {BitmapCache.Shared.Limit >> 20} MB");
                Assert.True(scrolled - start < 95, "grew by " + (scrolled - start)); Assert.True(end - baseline <= 10, baseline + " -> " + end); Assert.True(heavy < 500, "blocked for " + heavy + " ms");
            });
        }
    }
}
