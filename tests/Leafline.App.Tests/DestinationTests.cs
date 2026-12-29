using System;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;
using Xunit;

namespace Leafline.App.Tests
{
    public class DestinationTests
    {
        static T Find<T>(Control c, string name) where T : Control => c.Controls.Cast<Control>().Select(x => x is T t && x.Name == name ? t : Find<T>(x, name)).FirstOrDefault(x => x != null);

        [Fact]
        public void Bookmarks_apply_the_zoom_they_ask_for_and_history_returns() => Window.Run("bookmarks_nested.pdf", w =>
        {
            var tab = w.Form.Tab; var v = tab.View; tab.Nav.Show("bookmarks"); var tree = Find<TreeView>(w.Form, "BookmarkTree"); w.Until(() => tree.Nodes.Count > 0 && tree.Nodes[0].Tag != null, "bookmarks"); var pane = tree.Parent; while (!(pane is BookmarksPane)) pane = pane.Parent;
            var go = typeof(BookmarksPane).GetMethod("Go", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); var b = (PdfBookmark)tree.Nodes[0].Tag; int page = v.PageCount - 1;
            void Jump(PdfTargetView t) { v.GoTo(0); v.SetZoom(1f); b.Page = page; b.Point = null; b.View = t; go.Invoke(pane, new object[] { tree.Nodes[0] }); w.Settle(); Assert.Equal(page, v.CurrentPage); }
            Jump(new PdfTargetView { Fit = PdfFit.Width }); Assert.Equal(ZoomMode.FitWidth, v.ZoomMode); v.History(-1); w.Settle(); Assert.Equal(0, v.CurrentPage); Assert.Equal(1f, v.Zoom, 3);
            Jump(new PdfTargetView { Fit = PdfFit.Page }); Assert.Equal(ZoomMode.FitPage, v.ZoomMode); Jump(new PdfTargetView { Zoom = 2 }); Assert.Equal(2f, v.Zoom, 3); Jump(null); Assert.Equal(1f, v.Zoom, 3);
            Jump(new PdfTargetView { Area = new System.Drawing.RectangleF(100, 100, 120, 60) }); var r = v.VisiblePart(page); Assert.True(v.Zoom > 1.5f && r.Width >= 119 && r.Height >= 59, v.Zoom + " " + r);
            v.SetZoom(1.25f); Assert.Equal(1.25f, v.TargetView().Zoom, 3); v.SetZoom(ZoomMode.FitWidth); Assert.Equal(PdfFit.Width, v.TargetView().Fit);
        });
    }
}
