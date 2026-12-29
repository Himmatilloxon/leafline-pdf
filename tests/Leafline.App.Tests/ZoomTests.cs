using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Xunit;
using Xunit.Abstractions;

namespace Leafline.App.Tests
{
    public class ZoomTests
    {
        readonly ITestOutputHelper log; public ZoomTests(ITestOutputHelper l) { log = l; }
        [Theory, InlineData("simple_text.pdf"), InlineData("scan_images.pdf"), InlineData("vector_heavy.pdf")]
        public void Zoom_steps_do_not_stall_the_window(string file) => Window.Run(file, w =>
        {
            w.Form.Size = new Size(1600, 1000); w.Settle(); var step = new List<double>(); var paint = new List<double>(); var events = new List<double>(); var c = new Stopwatch(); var target = new Bitmap(w.View.Canvas.Width, w.View.Canvas.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            for (int i = 0; i < 16; i++)
            {
                c.Restart(); w.View.SetZoom(w.View.Zoom * (i % 8 < 4 ? 1.15f : 1 / 1.15f), new Point(500, 300)); step.Add(c.Elapsed.TotalMilliseconds);
                c.Restart(); w.View.Canvas.DrawToBitmap(target, new Rectangle(Point.Empty, w.View.Canvas.Size)); paint.Add(c.Elapsed.TotalMilliseconds);
                for (int k = 0; k < 12; k++) { c.Restart(); Application.DoEvents(); events.Add(c.Elapsed.TotalMilliseconds); System.Threading.Thread.Sleep(20); }
            }
            string S(List<double> l) => "median " + l.OrderBy(x => x).ElementAt(l.Count / 2).ToString("0") + " max " + l.Max().ToString("0"); log.WriteLine($"MEASURE {file} step {S(step)}; paint {S(paint)}; events {S(events)} ms");
            Assert.True(paint.OrderBy(x => x).ElementAt(paint.Count / 2) < 100, S(paint));
        });
    }
}
