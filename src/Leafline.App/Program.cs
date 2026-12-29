using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>
    /// LeaflinePDF [files...]
    /// For testers: --screenshot in.pdf out.png [--page n] [--size WxH] [--theme dark] [--pane id] [--zoom percent] [--command id] [--menu Sign]
    ///              --print-file in.pdf out.pdf [--range 1-3] (Microsoft Print to PDF)   --make-icon app.ico   --new-window
    /// </summary>
    static class Program
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();

        [STAThread]
        static int Main(string[] args)
        {
            try { Directory.CreateDirectory(FileSettings.Folder); System.Runtime.ProfileOptimization.SetProfileRoot(FileSettings.Folder); System.Runtime.ProfileOptimization.StartProfile("startup.prof"); } catch { }
            string Option(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            if (Option("--make-icon") is string icon) { Icons.WriteAppIcon(icon); return 0; }
            if (Option("--print-file") != null) return PrintFile(args[Array.IndexOf(args, "--print-file") + 1], args[Array.IndexOf(args, "--print-file") + 2], Option("--range"));
            var settings = new FileSettings(); string shot = Option("--screenshot"); var files = shot != null ? new[] { Full(shot) } : args.Where(a => !a.StartsWith("--")).Select(Full).ToArray();
            if (shot == null && !args.Contains("--new-window") && settings.Flag("singleInstance", true) && Handoff.Send(files)) return 0;

            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); Application.ThreadException += (s, e) => Report(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("Fatal: " + e.ExceptionObject); TaskScheduler.UnobservedTaskException += (s, e) => { Log("Task: " + e.Exception); e.SetObserved(); };

            // Load the first file while the window is being built.
            Task<IPdfDocument> early = null; if (files.Length > 0) { var first = files[0]; early = Task.Run(() => PdfEngine.Open(first)); early.ContinueWith(t => WarmUp(t.Result), TaskContinuationOptions.OnlyOnRanToCompletion); early.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }
            Theme.Select(Option("--theme") ?? settings.Get("theme", "system"));
            using (var form = new MainForm(settings, shot != null, files.Length > 0))
            {
                Application.EnterThreadModal += (s, e) => form.Post(() => { foreach (Form f in Application.OpenForms) if (f != form && !(f is DialogBase) && f.Tag as string != "themed") { f.Tag = f.Tag ?? "themed"; Theme.Apply(f); } });
                if (files.Length > 0) { form.Early = early; form.EarlyPath = files[0]; }
                if (shot != null) { Capture(form, files[0], args[Array.IndexOf(args, "--screenshot") + 2], Option); return captured ? 0 : 1; }
                using (new Handoff(form))
                {
                    // When the file is ready in time, the window appears with its page instead of flashing the home screen.
                    if (early != null && !settings.Flag("restoreSession", false)) form.Load += (s, e) => { try { if (early.Wait(200)) form.OpenFile(files[0]); } catch (AggregateException) { /* reported after the window is shown */ } };
                    Trace(form); form.Shown += (s, e) => form.Post(() =>
                    {
                        if (settings.Flag("restoreSession", false)) form.ReopenSession(); foreach (var f in files) form.OpenFile(f); if (form.Tab == null) form.ShowHome(true);
                        form.Post(form.OfferRecovery);
                    });
                    Application.Run(form);
                }
            }
            return 0;
        }
        /// <summary>A small picture of the first page loads its fonts and images while the window is still being built. It gives way as soon as the real rendering starts.</summary>
        static void WarmUp(IPdfDocument d)
        {
            try { if (d.PageCount == 0) return; var s = d.GetPageSize(0); float k = 300 / Math.Max(1, Math.Max(s.Width, s.Height)); d.Render(0, k, new Rectangle(0, 0, Math.Max(1, (int)(s.Width * k)), Math.Max(1, (int)(s.Height * k))), 0, RenderFlags.Default, warm.Token)?.Dispose(); } catch (Exception) { /* the viewer reports problems */ }
        }
        internal static readonly CancellationTokenSource warm = new CancellationTokenSource();
        static string Full(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

        static void Report(Exception e)
        {
            Log(e.ToString()); if (captureMode) return;
            MessageBox.Show("Something went wrong, but Leafline PDF can continue.\n\n" + e.Message + "\n\nDetails were written to error.log in the settings folder.", "Leafline PDF", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        /// <summary>Appends to error.log (at most 1 MB). Contains no document content.</summary>
        internal static void Log(string text)
        {
            try { var f = Path.Combine(FileSettings.Folder, "error.log"); if (File.Exists(f) && new FileInfo(f).Length > 1 << 20) File.Delete(f); File.AppendAllText(f, DateTime.Now.ToString("s") + " " + text + Environment.NewLine); } catch { }
        }
        /// <summary>LEAFLINE_TRACE=file writes the time from process start to window and first sharp page.</summary>
        static void Trace(MainForm form)
        {
            var file = Environment.GetEnvironmentVariable("LEAFLINE_TRACE"); if (string.IsNullOrEmpty(file)) return; bool done = false; double Ms() => (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            form.Shown += (s, e) => File.AppendAllText(file, "window " + Ms().ToString("0") + "\n");
            form.ActiveDocumentChanged += (s, e) => { if (form.Tab != null && !done) form.Tab.View.SharpTile += () => { if (done) return; done = true; form.Tab.View.Canvas.Update(); File.AppendAllText(file, "page " + Ms().ToString("0") + "\n"); }; };
        }

        // ---------- screenshots ----------
        static bool captured, captureMode;
        static void Capture(MainForm form, string pdf, string output, Func<string, string> option)
        {
            captureMode = true; int start = Environment.TickCount, phase = 0, settled = 0; var timer = new System.Windows.Forms.Timer { Interval = 50 };
            if (option("--size")?.Split('x') is string[] z && z.Length == 2) form.Size = new Size(int.Parse(z[0]), int.Parse(z[1]));
            void Save(Form f) { using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); var c = f.RectangleToScreen(f.ClientRectangle); c.Offset(-f.Left, -f.Top); using (var o = b.Clone(c, b.PixelFormat)) o.Save(output, System.Drawing.Imaging.ImageFormat.Png); } captured = true; }
            timer.Tick += (s, e) =>
            {
                bool late = unchecked(Environment.TickCount - start) > 30000; if (phase == 1 && Environment.TickCount - start < 700) return; bool ready = late || ((form.Tab == null || form.Tab.View.IsSettled) && RenderWorker.IsIdle); settled = ready ? settled + 1 : 0; if (settled < 4 && !late) return;
                if (phase == 0 && option("--command") is string ids) { phase = 1; settled = 0; start = Environment.TickCount; form.Post(() => { foreach (var id in ids.Split(',')) if (!form.Run(id)) Log("Command not available: " + id); }); return; }
                if (option("--menu") is string name && form.MainMenuStrip.Items["Menu_" + name] is ToolStripMenuItem item)
                {
                    timer.Stop(); item.ShowDropDown(); var d = item.DropDown; using (var b = new Bitmap(d.Width, d.Height)) { d.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size)); b.Save(output, System.Drawing.Imaging.ImageFormat.Png); } captured = true; item.HideDropDown(); form.Post(form.Close); return;
                }
                timer.Stop(); var top = Application.OpenForms.Cast<Form>().Last(); Save(top); if (top != form) { top.Close(); } form.Post(form.Close);
            };
            form.Shown += (s, e) => form.Post(() =>
            {
                if (File.Exists(pdf)) form.OpenFile(pdf); if (form.Tab == null) form.ShowHome(true); if (option("--page") is string p && form.Tab != null) form.Tab.View.GoTo(int.Parse(p) - 1); if (option("--zoom") is string zoom) form.Tab?.View.SetZoom(float.Parse(zoom) / 100); if (option("--pane") is string pane) form.Tab?.Nav.Show(pane); if (option("--side") is string side) form.ShowSidePane(side); timer.Start();
            });
            Application.Run(form); timer.Dispose();
        }
        static int PrintFile(string pdf, string output, string range)
        {
            using (var doc = PdfEngine.Open(Full(pdf)))
            {
                var printer = new System.Drawing.Printing.PrinterSettings { PrinterName = "Microsoft Print to PDF", PrintToFile = true, PrintFileName = Full(output) }; var page = printer.DefaultPageSettings; var paper = new SizeF(page.PaperSize.Width * 0.72f, page.PaperSize.Height * 0.72f);
                var sheets = Printing.PrintPlanner.Plan(doc.GetPageSize, paper, new RectangleF(PointF.Empty, paper), new Printing.PlanOptions { Pages = PageRange.Parse(range ?? "all", doc.PageCount) }); Printing.PrintRunner.Print(doc, sheets, printer, page, RenderFlags.Default, 300, false, false, null, default); return 0;
            }
        }
    }

    /// <summary>
    /// Passes files to the instance that is already running, through WM_COPYDATA to a message-only window. No thread or pipe has to wait.
    /// </summary>
    internal sealed class Handoff : NativeWindow, IDisposable
    {
        static readonly IntPtr MessageOnly = (IntPtr)(-3), Magic = (IntPtr)0x4C46;
        static readonly string title = "Leafline.Handoff." + FileSettings.Folder.ToUpperInvariant().GetHashCode().ToString("X8");
        readonly MainForm form;
        public Handoff(MainForm f) { form = f; CreateHandle(new CreateParams { Caption = title, Parent = MessageOnly }); }
        public static bool Send(string[] files)
        {
            var h = Native.FindWindowEx(MessageOnly, IntPtr.Zero, null, title); if (h == IntPtr.Zero) return false; Native.GetWindowThreadProcessId(h, out int pid); Native.AllowSetForegroundWindow(pid);
            var bytes = Encoding.Unicode.GetBytes(string.Join("\n", files) + "\0"); var mem = Marshal.AllocHGlobal(bytes.Length);
            try { Marshal.Copy(bytes, 0, mem, bytes.Length); var d = new Native.COPYDATASTRUCT { dwData = Magic, cbData = bytes.Length, lpData = mem }; return Native.SendMessageTimeout(h, Native.WM_COPYDATA, IntPtr.Zero, ref d, 2, 3000, out var r) != IntPtr.Zero && r == (IntPtr)1; }
            finally { Marshal.FreeHGlobal(mem); }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_COPYDATA)
            {
                var d = (Native.COPYDATASTRUCT)Marshal.PtrToStructure(m.LParam, typeof(Native.COPYDATASTRUCT));
                if (d.dwData == Magic && d.cbData >= 2 && d.cbData < 1 << 20) { var files = Marshal.PtrToStringUni(d.lpData, d.cbData / 2 - 1).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries); form.Post(() => form.Receive(files)); m.Result = (IntPtr)1; return; }
            }
            base.WndProc(ref m);
        }
        public void Dispose() => DestroyHandle();
    }
}
