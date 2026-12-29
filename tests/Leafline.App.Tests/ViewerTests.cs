using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;
using Xunit;

namespace Leafline.App.Tests
{
    public class ViewerTests
    {
        [Theory, InlineData(0), InlineData(90), InlineData(180), InlineData(270)]
        public void Coordinates_round_trip_in_every_rotation(int rotation) => Window.Run("mixed_geometry.pdf", w =>
        {
            foreach (PageArrangement a in Enum.GetValues(typeof(PageArrangement)))
            {
                w.View.Arrangement = a; w.View.ViewRotation = rotation; w.View.SetZoom(1.37f);
                for (int p = 0; p < w.View.PageCount; p++)
                {
                    w.View.GoTo(p); var at = new PointF(33, 57); var c = w.View.PageToClient(p, new RectangleF(at, SizeF.Empty)); var back = w.View.ClientToPage(p, new Point((int)Math.Round(c.X), (int)Math.Round(c.Y)));
                    Assert.InRange(back.X, at.X - 1, at.X + 1); Assert.InRange(back.Y, at.Y - 1, at.Y + 1);
                }
            }
        });
        [Fact]
        public void Two_page_layouts_pair_pages_with_and_without_cover() => Window.Run("thousand_pages.pdf", w =>
        {
            w.View.Arrangement = PageArrangement.TwoUp; w.View.SetZoom(ZoomMode.FitPage); w.View.GoTo(0); w.View.StepRow(1); Assert.Equal(2, w.View.CurrentPage);
            Assert.False(w.View.VisiblePart(3).IsEmpty); Assert.True(w.View.VisiblePart(1).IsEmpty);
            w.View.Cover = true; w.View.GoTo(0); w.View.StepRow(1); Assert.Equal(1, w.View.CurrentPage); Assert.False(w.View.VisiblePart(2).IsEmpty);
        });
        [Fact]
        public void Zoom_steps_limits_and_anchor() => Window.Run("simple_text.pdf", w =>
        {
            w.View.SetZoom(1.1f); w.View.ZoomStep(1); Assert.Equal(1.25f, w.View.Zoom, 3); w.View.SetZoom(1.1f); w.View.ZoomStep(-1); Assert.Equal(1f, w.View.Zoom, 3); w.View.SetZoom(.462f); w.View.ZoomStep(1); w.View.ZoomStep(1); Assert.Equal(.667f, w.View.Zoom, 3);
            w.View.SetZoom(90f); Assert.Equal(64f, w.View.Zoom); w.View.SetZoom(.001f); Assert.Equal(.01f, w.View.Zoom);
            w.View.SetZoom(1f); w.View.GoTo(2); var anchor = new Point(300, 250); var before = w.View.HitTest(anchor); w.View.SetZoom(2.3f, anchor); var after = w.View.PageToClient(before.Page, new RectangleF(before.Point, SizeF.Empty));
            Assert.InRange(after.X, anchor.X - 2, anchor.X + 2); Assert.InRange(after.Y, anchor.Y - 2, anchor.Y + 2);
        });
        [Fact]
        public void Fit_width_follows_the_window_and_fit_page_shows_everything() => Window.Run("simple_text.pdf", w =>
        {
            w.View.SetZoom(ZoomMode.FitWidth); float z = w.View.Zoom; w.Form.Width -= 200; Application.DoEvents(); Assert.True(w.View.Zoom < z); w.View.Arrangement = PageArrangement.Single; w.View.SetZoom(ZoomMode.FitPage); var s = w.View.PageSize(0); var part = w.View.VisiblePart(0); Assert.InRange(part.Height, s.Height - 1, s.Height + 1); Assert.InRange(part.Width, s.Width - 1, s.Width + 1);
            var fitWidth = w.View.Zoom; w.View.SetZoom(ZoomMode.FitVisible); Assert.True(w.View.Zoom > fitWidth);
        });
        [Fact]
        public void Keys_move_through_the_document() => Window.Run("simple_text.pdf", w =>
        {
            w.Key(Keys.End); Assert.Equal(4, w.View.CurrentPage); w.Key(Keys.Home); Assert.Equal(0, w.View.CurrentPage); w.Key(Keys.Right); Assert.Equal(1, w.View.CurrentPage); w.Key(Keys.Left); Assert.Equal(0, w.View.CurrentPage);
        });
        [Fact]
        public void History_restores_page_zoom_and_position() => Window.Run("simple_text.pdf", w =>
        {
            w.View.SetZoom(1.5f); w.View.ScrollBy(0, 200, false); var state = w.View.SaveState(); w.View.GoTo(4); w.View.SetZoom(.5f); w.View.History(-1); Assert.Equal(state, w.View.SaveState()); w.View.History(1); Assert.Equal(4, w.View.CurrentPage);
        });
        [Fact]
        public void Drag_selects_text_across_pages_in_order() => Window.Run("simple_text.pdf", w =>
        {
            var t = w.View.Document.Text; w.View.SetZoom(ZoomMode.FitWidth); w.View.SetZoom(.4f); w.Settle(); int n0 = t.GetText(0).IndexOf("Simple", StringComparison.Ordinal), n1 = t.GetText(1).IndexOf("page", StringComparison.Ordinal); var a = w.View.PageToClient(0, t.GetRects(0, n0, 1)[0]); var b = w.View.PageToClient(1, t.GetRects(1, n1 + 3, 1)[0]);
            w.Down(new PointF(a.X + 0.5f, a.Y + a.Height / 2)); w.Move(new PointF(b.X, b.Y)); w.Move(new PointF(b.Right - .5f, b.Y + b.Height / 2)); w.Up(new PointF(b.Right - .5f, b.Y + b.Height / 2));
            var text = w.View.TextSelection.GetText(); Assert.StartsWith("Simple page 1 of 5", text); Assert.Contains("Simple page", text.Substring(20)); Assert.Equal(2, w.View.TextSelection.Spans.Count);
        });
        [Fact]
        public void Double_and_triple_click_select_word_and_line() => Window.Run("simple_text.pdf", w =>
        {
            w.View.SetZoom(1f); w.Settle(); var t = w.View.Document.Text; int i = t.GetText(0).IndexOf("page", StringComparison.Ordinal); var p = w.At(0, t.GetRects(0, i, 4)[0]); w.Click(p); w.Click(p); Assert.Equal("page", w.View.TextSelection.GetText().Trim()); w.Click(p); Assert.Equal("Simple page 1 of 5", w.View.TextSelection.GetText().Trim());
        });
        [Fact]
        public void Select_all_covers_the_document_or_the_page() => Window.Run("simple_text.pdf", w =>
        {
            w.View.SelectAll(); Assert.Contains("Simple page 5 of 5", w.View.TextSelection.GetText()); w.View.Arrangement = PageArrangement.Single; w.View.SelectAll(); Assert.DoesNotContain("page 2 of", w.View.TextSelection.GetText());
        });
        [Fact]
        public void Internal_link_jumps_and_back_returns() => Window.Run("links.pdf", w =>
        {
            w.View.SetZoom(1f); w.Settle(); var l = w.View.Document.Text.GetLinks(0).First(x => x.TargetPage > 0); w.View.GoTo(0, l.Bounds); w.Settle(); var state = w.View.SaveState(); w.Click(w.At(0, l.Bounds)); Assert.Equal(l.TargetPage, w.View.CurrentPage); w.View.History(-1); Assert.Equal(state, w.View.SaveState());
        });
        [Fact]
        public void Hand_tool_and_space_pan() => Window.Run("simple_text.pdf", w =>
        {
            w.View.SetZoom(1f); w.View.GoTo(1); w.Form.Run("view.hand"); var y = w.View.ScrollPosition.Y; w.Down(new PointF(300, 300)); w.Move(new PointF(300, 200)); w.Up(new PointF(300, 200)); Assert.InRange(w.View.ScrollPosition.Y, y + 99, y + 101); w.Key(Keys.Escape); Assert.Null(w.View.Tool);
        });
        [Fact]
        public void Find_counts_steps_and_wraps() => Window.Run("simple_text.pdf", w =>
        {
            var f = w.Form.Tab.Find; f.Open("Simple page"); w.Until(() => f.Session != null && !f.Session.Running, "search"); Assert.Equal(5, f.Session.Hits.Count); Assert.Equal(0, f.Current.Page); for (int i = 0; i < 4; i++) f.Step(1); Assert.Equal(4, f.Current.Page); f.Step(1); Assert.Equal(0, f.Current.Page); f.Step(-1); Assert.Equal(4, w.View.CurrentPage);
        });
        [Fact]
        public void Find_in_a_thousand_pages() => Window.Run("thousand_pages.pdf", w =>
        {
            var f = w.Form.Tab.Find; f.Open("UNIQUENEEDLE777"); w.Until(() => f.Session != null && !f.Session.Running, "search", 60000); Assert.Single(f.Session.Hits); Assert.Equal(776, w.View.CurrentPage);
        });
        [Fact]
        public void Every_corpus_file_opens_or_fails_cleanly() => Window.Run(null, w =>
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(Window.Corpus("simple_text.pdf")), "*.pdf").Where(f => !f.Contains("encrypted_user"))) { int n = w.Form.Tabs.Count; w.Form.OpenFile(file); if (w.Form.Tabs.Count > n) { if (w.View.PageCount < 5000) w.Settle(); w.Form.Run("view.last"); w.View.SetZoom(64f); w.View.SetZoom(1f); Assert.True(BitmapCache.Shared.Bytes <= BitmapCache.Shared.Limit); } } Assert.True(w.Form.Tabs.Count >= 14); foreach (var t in w.Form.Tabs.ToArray()) Assert.True(w.Form.CloseTab(t)); Assert.Equal(0, BitmapCache.Shared.Bytes);
        });
        [Fact]
        public void Same_file_twice_is_one_tab_and_tabs_keep_their_state() => Window.Run("simple_text.pdf", w =>
        {
            w.View.GoTo(3); w.View.SetZoom(2f); var state = w.View.SaveState(); w.Form.OpenFile(Window.Corpus("links.pdf")); w.Form.OpenFile(Window.Corpus("simple_text.pdf")); Assert.Equal(2, w.Form.Tabs.Count); Assert.Equal(state, w.View.SaveState());
        });
        [Fact]
        public void Commands_without_a_document_are_disabled() => Window.Run(null, w =>
        {
            foreach (var id in new[] { "file.save", "file.print", "edit.find", "view.zoomin" }) Assert.False(w.Form.Run(id)); Assert.Contains("file.open", w.Form.CommandIds);
        });
        [Fact]
        public void Reopened_file_returns_to_its_last_view() => Window.Run("simple_text.pdf", w =>
        {
            w.View.GoTo(3); w.View.SetZoom(1.5f); var state = w.View.SaveState(); w.Form.CloseTab(w.Form.Tab); w.Form.OpenFile(Window.Corpus("simple_text.pdf")); Assert.Equal(state, w.View.SaveState());
        });
        [Fact]
        public void An_empty_print_range_is_an_error() => Window.Run("simple_text.pdf", w =>
        {
            using (var d = new PrintDialogEx(w.Form, w.Form.Tab))
            {
                System.Collections.Generic.IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(k => new[] { k }.Concat(All(k)));
                bool Says(string text) => All(d).Any(c => c is Label && c.Text.StartsWith(text)); var range = All(d).Single(c => c.Name == "Range"); var pages = All(d).OfType<ComboBox>().Single(c => c.Items.Contains("Range"));
                pages.SelectedIndex = 3; Assert.True(Says("Side 1 of")); range.Text = " "; Assert.True(Says("Nothing to print")); Assert.True(Says("Enter the pages to print")); range.Text = "2"; Assert.True(Says("Side 1 of 1"));
            }
        });
        [Fact]
        public void Status_messages_expire() => Window.Run("simple_text.pdf", w =>
        {
            var bar = w.Form.Controls.OfType<StatusStrip>().Single(); w.Form.SetStatus("Hello"); Assert.Equal("Hello", bar.Items["StatusText"].Text); w.Until(() => bar.Items["StatusText"].Text == "", "the message stays", 9000); Assert.Equal("Status bar", bar.AccessibleName); Assert.Equal("Page view", w.View.AccessibleName);
        });
        [Fact]
        public void View_rotation_is_not_remembered() => Window.Run("simple_text.pdf", w =>
        {
            w.View.GoTo(2); w.View.ViewRotation = 90; w.Form.CloseTab(w.Form.Tab); w.Form.OpenFile(Window.Corpus("simple_text.pdf")); Assert.Equal(0, w.View.ViewRotation); Assert.Equal(2, w.View.CurrentPage); w.Settle();
        });
        [Theory]
        [InlineData("/PageMode /UseOutlines /PageLayout /TwoColumnRight /OpenAction [3 /XYZ null null 1.5]", "bookmarks", PageArrangement.TwoUpContinuous, true, 3, ZoomMode.Custom, 1.5f)]
        [InlineData("/PageLayout /SinglePage /OpenAction << /S /GoTo /D [1 /Fit] >>", "", PageArrangement.Single, false, 1, ZoomMode.FitPage, 0f)]
        [InlineData("/PageMode /UseThumbs /OpenAction << /S /JavaScript /JS (app.alert\\(1\\)) >>", "pages", PageArrangement.Continuous, false, 0, ZoomMode.FitWidth, 0f)]
        [InlineData("/PageLayout 7 /PageMode (x) /OpenAction [99 /Fit]", "", PageArrangement.Continuous, false, 0, ZoomMode.FitWidth, 0f)]
        public void Files_open_the_way_they_ask(string catalog, string pane, PageArrangement arrangement, bool cover, int page, ZoomMode mode, float zoom) => Window.Run(null, w =>
        {
            // an incremental update that replaces the catalogue
            var enc = System.Text.Encoding.GetEncoding(28591); var pdf = enc.GetString(File.ReadAllBytes(Window.Corpus("simple_text.pdf"))); var root = System.Text.RegularExpressions.Regex.Match(pdf, @"/Root\s+(\d+)\s+0\s+R").Groups[1].Value; var body = System.Text.RegularExpressions.Regex.Match(pdf, @"(?s)(?<!\d)" + root + @"\s+0\s+obj\s*<<(.*?)>>\s*endobj").Groups[1].Value; Assert.NotEqual("", body);
            var size = System.Text.RegularExpressions.Regex.Match(pdf, @"/Size\s+(\d+)").Groups[1].Value; var prev = System.Text.RegularExpressions.Regex.Match(pdf, @"startxref\s+(\d+)", System.Text.RegularExpressions.RegexOptions.RightToLeft).Groups[1].Value; int at = pdf.Length + 1; var add = "\n" + root + " 0 obj\n<<" + body + catalog + ">>\nendobj\n"; int x = pdf.Length + add.Length;
            add += "xref\n" + root + " 1\n" + at.ToString("0000000000") + " 00000 n \ntrailer\n<< /Size " + size + " /Root " + root + " 0 R /Prev " + prev + " >>\nstartxref\n" + x + "\n%%EOF\n";
            var path = Path.Combine(Path.GetTempPath(), "leafline-" + Guid.NewGuid().ToString("N") + ".pdf"); File.WriteAllBytes(path, enc.GetBytes(pdf + add));
            try
            {
                w.Form.OpenFile(path); Assert.Equal(pane, w.Form.Tab.Nav.Open); Assert.Equal(arrangement, w.View.Arrangement); Assert.Equal(cover, w.View.Cover); Assert.Equal(page, w.View.CurrentPage); Assert.Equal(mode, w.View.ZoomMode); if (zoom > 0) Assert.Equal(zoom, w.View.Zoom);
                w.View.GoTo(4); w.View.SetZoom(1f); w.Form.CloseTab(w.Form.Tab); w.Form.OpenFile(path); Assert.Equal(4, w.View.CurrentPage); // what the user left behind wins
            }
            finally { w.Form.CloseTab(w.Form.Tab); File.Delete(path); }
        });
        [Fact]
        public void Full_state_survives_presentation() => Window.Run("simple_text.pdf", w =>
        {
            w.View.SetZoom(1.5f); var state = w.View.SaveState(); w.View.Presentation = true; Assert.Equal(PageArrangement.Single, w.View.Arrangement); w.View.Presentation = false; Assert.Equal(state, w.View.SaveState());
        });
        [Fact]
        public void Unknown_icons_have_a_fallback_and_commands_have_icons() => Window.Run(null, w => { Assert.NotNull(Icons.Get("no-such-icon", 20, Theme.Light)); Assert.True(Icons.Exists("print")); });
    }

    public class SettingsTests
    {
        [Fact]
        public void Values_survive_saving() => Window.Run(null, w =>
        {
            w.Settings.Set("x", "C:\\new\\table\\n = 1\nsecond"); w.Settings.Save(); Assert.Equal("C:\\new\\table\\n = 1\nsecond", new FileSettings().Get("x")); w.Settings.AddRecent("a"); w.Settings.AddRecent("b"); w.Settings.AddRecent("A"); Assert.Equal(new[] { "A", "b" }, w.Settings.Recent);
        });
        [Theory, InlineData("..\\..\\evil.txt", "evil.txt"), InlineData("C:/x/y.pdf", "y.pdf"), InlineData("NUL.txt", "attachment_NUL.txt"), InlineData("...", "attachment_"), InlineData("a:b?.txt", "a_b_.txt")]
        public void Attachment_names_are_safe(string raw, string safe) => Assert.Equal(safe, AttachmentsPane.SafeName(raw));
    }
}
