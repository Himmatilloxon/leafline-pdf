using System;
using System.Drawing;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Leafline.App.Tests
{
    /// <summary>Runs the real main window off screen, without taking the focus, and drives it with window messages.</summary>
    internal sealed class Window : IDisposable
    {
        static Window() { Environment.SetEnvironmentVariable("LEAFLINE_DATA", Path.Combine(Path.GetTempPath(), "LeaflineTests-" + System.Diagnostics.Process.GetCurrentProcess().Id)); }
        public readonly MainForm Form; public readonly FileSettings Settings;
        public PdfViewerControl View => Form.Tab.View;
        Window(string file)
        {
            Settings = new FileSettings(); Settings.Set("recent", null); Settings.Set("views", null); Settings.SetFlag("openAttachments", false); Theme.Select("light"); Form = new MainForm(Settings, true); Form.Show(); if (file != null) { Form.OpenFile(file); Assert.NotNull(Form.Tab); Settle(); }
        }
        public static string Corpus(string name)
        {
            var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); while (d != null && !Directory.Exists(Path.Combine(d.FullName, "tests", "corpus"))) d = d.Parent;
            var f = Path.Combine(d.FullName, "tests", "corpus", "out", name); Assert.True(File.Exists(f), "Run tests/corpus/make_corpus.py first: " + name); return f;
        }
        public static void Run(string corpusFile, Action<Window> test)
        {
            ExceptionDispatchInfo problem = null;
            var t = new Thread(() => { try { using (var w = new Window(corpusFile == null ? null : Corpus(corpusFile))) test(w); } catch (Exception e) { problem = ExceptionDispatchInfo.Capture(e); } });
            t.SetApartmentState(ApartmentState.STA); t.Start(); Assert.True(t.Join(120000), "The test hangs"); problem?.Throw();
        }
        public void Until(Func<bool> done, string what, int ms = 15000) { int start = Environment.TickCount; while (!done()) { Application.DoEvents(); Thread.Sleep(5); Assert.True(Environment.TickCount - start < ms, "Timed out: " + what); } Application.DoEvents(); }
        public void Settle() => Until(() => View.IsSettled && RenderWorker.IsIdle, "rendering");

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        public void ClickOn(Control c, Point p) { var l = (IntPtr)((p.Y << 16) | p.X); SendMessage(c.Handle, 0x201, (IntPtr)1, l); SendMessage(c.Handle, 0x202, IntPtr.Zero, l); Application.DoEvents(); }
        public void Mouse(int message, PointF p, int buttons = 1) { SendMessage(View.Canvas.Handle, message, (IntPtr)buttons, (IntPtr)(((int)Math.Round(p.Y) << 16) | ((int)Math.Round(p.X) & 0xFFFF))); Application.DoEvents(); }
        public void Down(PointF p) => Mouse(0x201, p); public void Move(PointF p) => Mouse(0x200, p); public void Up(PointF p) => Mouse(0x202, p, 0);
        public void Click(PointF p) { Down(p); Up(p); Application.DoEvents(); }
        public void Key(Keys k, Control c = null) { c = c ?? View.Canvas; SendMessage(c.Handle, 0x100, (IntPtr)(int)k, IntPtr.Zero); SendMessage(c.Handle, 0x101, (IntPtr)(int)k, IntPtr.Zero); Application.DoEvents(); }
        /// <summary>Centre of a page-space rectangle in canvas pixels.</summary>
        public PointF At(int page, RectangleF r) { var c = View.PageToClient(page, r); return new PointF(c.X + c.Width / 2, c.Y + c.Height / 2); }
        public void Dispose() { Form.Close(); Form.Dispose(); Application.DoEvents(); }
    }
}
