using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class RobustnessTests
    {
        [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int flags);

        /// <summary>A deadlock between the document lock, the engine lock and finalizers would freeze the app.</summary>
        [Fact]
        public void Everything_at_once_does_not_deadlock()
        {
            using (var w = new Work())
            {
                var a = PdfEngine.Open(Corpus.File("simple_text.pdf")); var b = PdfEngine.Open(Corpus.File("acroform.pdf")); var errors = new ConcurrentQueue<Exception>(); var stop = false; var done = new int[8];
                var jobs = new List<Action<int>>
                {
                    i => { using (a.Page(i % 2, .5f)) { } using (b.Page(0, .5f)) { } },
                    i => { using (var c = new CancellationTokenSource(i % 5)) try { using (a.Render(i % 2, 2, new Rectangle(0, 0, 800, 800), 0, RenderFlags.Default, c.Token)) { } } catch (OperationCanceledException) { } },
                    i => { a.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Rectangle, Bounds = new RectangleF(50, 50, 60, 60) }); a.Undo(); },
                    i => { b.Forms.SetText(b.Forms.GetPage(0).First(f => f.Name == "full_name"), "x" + i); if (i % 2 == 1) b.Undo(); },
                    i => PdfEngine.Compare(a, b, null, CancellationToken.None),
                    i => PdfEngine.Compare(b, a, null, CancellationToken.None),
                    i => { a.SaveCopy(w["a.pdf"]); b.SaveCopy(w["b.pdf"], new PdfSaveOptions { FlattenForms = true }); },
                    i => { using (var c = PdfEngine.Open(Corpus.File("links.pdf"))) { c.Text.GetLinks(0); PdfEngine.Open(Corpus.File("simple_text.pdf")).Page(0, .2f).Dispose(); } GC.Collect(); GC.WaitForPendingFinalizers(); }     // one document is left to the finalizer
                };
                var threads = jobs.Select((job, n) => new Thread(() => { try { for (int i = 0; !Volatile.Read(ref stop); i++) { job(i); done[n]++; } } catch (Exception e) { errors.Enqueue(e); } }) { IsBackground = true }).ToList();
                threads.ForEach(t => t.Start()); Thread.Sleep(6000); Volatile.Write(ref stop, true);
                var clock = Stopwatch.StartNew(); foreach (var t in threads) Assert.True(t.Join(Math.Max(1, 40000 - (int)clock.ElapsedMilliseconds)), "deadlock; rounds: " + string.Join(",", done));
                Assert.True(errors.IsEmpty, string.Join("\n", errors)); Assert.All(done, n => Assert.True(n > 0)); a.Dispose(); b.Dispose();
            }
        }

        private static long Private() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); using (var p = Process.GetCurrentProcess()) return p.PrivateMemorySize64; }

        [Fact]
        public void Opening_and_closing_does_not_leak()
        {
            void Round() { using (var d = PdfEngine.Open(Corpus.File("scan_images.pdf"))) for (int i = 0; i < Math.Min(3, d.PageCount); i++) d.Page(i, .5f).Dispose(); }
            for (int i = 0; i < 5; i++) Round();
            using (var p = Process.GetCurrentProcess())
            {
                long was = Private(); int gdi = GetGuiResources(p.Handle, 0); for (int i = 0; i < 20; i++) Round(); long grown = Private() - was;
                // Other test classes run in the same process, so the limit is wider than the 5 MB of the plan; a leak would be hundreds of MB.
                Assert.True(grown < 60L << 20, grown / 1048576 + " MB"); Assert.InRange(GetGuiResources(p.Handle, 0) - gdi, -1000, 30);
            }
        }

        [Fact]
        public void Many_edits_keep_undo_bounded_and_leave_no_temp_files()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(w.Copy("simple_text.pdf")))
            {
                for (int i = 0; i < 400; i++) d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Rectangle, Bounds = new RectangleF(i, 50, 60, 60) });
                Assert.Equal(400, d.Annotations.GetPage(0).Count); d.Save(d.FilePath); Assert.Single(Directory.GetFiles(w.Dir)); int n = 0; while (d.CanUndo) { d.Undo(); n++; } Assert.InRange(n, 20, 400); Assert.Equal(400 - n, d.Annotations.GetPage(0).Count);
            }
        }

        [Fact]
        public void Source_deleted_or_replaced_while_open()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(w.Copy("simple_text.pdf")))
            {
                var text = d.Text.GetText(1); try { File.Delete(d.FilePath); File.WriteAllText(d.FilePath, "something else"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                using (d.Page(2)) { } Assert.Equal(text, d.Text.GetText(1)); d.SaveCopy(w["c.pdf"]); using (var e = PdfEngine.Open(w["c.pdf"])) Assert.Equal(5, e.PageCount);
            }
        }

        [Fact]
        public void Sanitized_content_does_not_come_back_with_the_next_save()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(w.Copy("annotations.pdf")))
            {
                var a = d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Bounds = new RectangleF(5, 5, 20, 20), Contents = "HIDEME77" }); Assert.NotNull(a.Id); d.Save(d.FilePath); Assert.Contains("HIDEME77", Util.Dump(d.FilePath));
                d.Save(d.FilePath, new PdfSaveOptions { Sanitize = true }); Assert.DoesNotContain("HIDEME77", Util.Dump(d.FilePath));
                d.Pages.Rotate(new[] { 0 }, 90); d.Save(d.FilePath); Assert.DoesNotContain("HIDEME77", Util.Dump(d.FilePath));
            }
        }
    }
}
