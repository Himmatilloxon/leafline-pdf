using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace Leafline.Core.Native
{
    /// <summary>
    /// The one engine lock. Long renders pause and hand it over when somebody else is waiting, so a heavy page never blocks
    /// the caller for its whole duration.
    /// </summary>
    internal struct EngineLock : IDisposable
    {
        private static int _waiting;
        public static bool Contended => Volatile.Read(ref _waiting) > 0;
        public static EngineLock Enter()
        {
            if (!Monitor.TryEnter(Pdfium.Lock))
            {
                Interlocked.Increment(ref _waiting);
                try { Monitor.Enter(Pdfium.Lock); } finally { Interlocked.Decrement(ref _waiting); }
            }
            return new EngineLock();
        }
        public void Dispose() { Monitor.Exit(Pdfium.Lock); }
    }

    /// <summary>A loaded document with a small LRU of page handles. All members require the engine lock.</summary>
    internal sealed class PageHost : IDisposable
    {
        private const int MaxOpenPages = 8;
        private sealed class Entry { public int Index; public IntPtr Page, Text; public bool Rendering, FormReady; public long Used; }
        public readonly NativeDoc Doc;
        private readonly List<Entry> _pages = new List<Entry>();
        private long _clock; private bool _closing; private int _rendering;

        public PageHost(NativeDoc doc) { Doc = doc; }

        private Entry Acquire(int index)
        {
            foreach (var e in _pages) if (e.Index == index) { e.Used = ++_clock; return e; }
            while (_pages.Count >= MaxOpenPages)
            {
                Entry old = null;
                foreach (var e in _pages) if (!e.Rendering && (old == null || e.Used < old.Used)) old = e;
                if (old == null) break;
                Close(old); _pages.Remove(old);
            }
            var h = Pdfium.FPDF_LoadPage(Doc.Handle, index);
            if (h == IntPtr.Zero) return null;
            var n = new Entry { Index = index, Page = h, Used = ++_clock };
            _pages.Add(n);
            return n;
        }
        private void Close(Entry e)
        {
            if (e.Text != IntPtr.Zero) Pdfium.FPDFText_ClosePage(e.Text);
            if (e.FormReady && Doc.FormIfLoaded != IntPtr.Zero) Pdfium.FORM_OnBeforeClosePage(e.Page, Doc.FormIfLoaded);
            Pdfium.FPDF_ClosePage(e.Page);
        }

        /// <summary>Text page handle, or zero when the page cannot be loaded.</summary>
        public IntPtr Text(int index)
        {
            var e = Acquire(index);
            if (e == null) return IntPtr.Zero;
            if (e.Text == IntPtr.Zero) e.Text = Pdfium.FPDFText_LoadPage(e.Page);
            return e.Text;
        }

        /// <summary>Runs f on a short-lived text page without disturbing the cache. Used by whole-document scans.</summary>
        public T WithText<T>(int index, Func<IntPtr, T> f)
        {
            foreach (var e in _pages) if (e.Index == index) return f(Text(index));
            var p = Pdfium.FPDF_LoadPage(Doc.Handle, index);
            if (p == IntPtr.Zero) return f(IntPtr.Zero);
            var t = Pdfium.FPDFText_LoadPage(p);
            try { return f(t); }
            finally { if (t != IntPtr.Zero) Pdfium.FPDFText_ClosePage(t); Pdfium.FPDF_ClosePage(p); }
        }

        /// <summary>
        /// Draws into locked 32-bit pixels. Returns false when the document was closed or replaced meanwhile. Must be entered with
        /// the lock held exactly once if it is to be able to hand it over.
        /// </summary>
        public bool Render(int index, IntPtr scan0, int stride, int w, int h, int x, int y, int fullW, int fullH, int rotate, RenderFlags flags, CancellationToken ct, bool transparent = false)
        {
            if (_closing) return false;
            var e = Acquire(index);
            var bmp = Pdfium.FPDFBitmap_CreateEx(w, h, transparent ? Pdfium.Bgra : Pdfium.BgrX, scan0, stride);
            if (bmp == IntPtr.Zero) throw new PdfException("Not enough memory to draw this page.");
            try
            {
                Pdfium.FPDFBitmap_FillRect(bmp, 0, 0, w, h, transparent ? 0u : 0xFFFFFFFF);
                if (e == null) return true;      // unreadable page: stays blank
                while (e.Rendering)
                {
                    if (_closing) return false;
                    Monitor.Wait(Pdfium.Lock, 50);
                    ct.ThrowIfCancellationRequested();
                }
                if (_closing) return false;
                int f = 0;
                if ((flags & RenderFlags.Annotations) != 0) f |= Pdfium.RenderAnnots;
                if ((flags & RenderFlags.Grayscale) != 0) f |= Pdfium.RenderGray;
                if ((flags & RenderFlags.Printing) != 0) f |= Pdfium.RenderPrinting;
                if ((flags & RenderFlags.NoSmoothing) != 0) f |= Pdfium.NoSmoothText | Pdfium.NoSmoothImage | Pdfium.NoSmoothPath;

                var clock = Stopwatch.StartNew(); long slice = 0;
                Pdfium.NeedToPauseDelegate need = _ => ct.IsCancellationRequested || _closing || EngineLock.Contended && clock.ElapsedMilliseconds - slice > 8 ? 1 : 0;
                var pause = new Pdfium.Pause { Version = 1, NeedToPause = Marshal.GetFunctionPointerForDelegate(need) };
                e.Rendering = true; _rendering++;
                try
                {
                    int s = Pdfium.FPDF_RenderPageBitmap_Start(bmp, e.Page, -x, -y, fullW, fullH, rotate, f, ref pause);
                    while (s == 1)     // FPDF_RENDER_TOBECONTINUED
                    {
                        if (ct.IsCancellationRequested || _closing) break;
                        Monitor.Exit(Pdfium.Lock);
                        try { Thread.Sleep(0); } finally { Monitor.Enter(Pdfium.Lock); }
                        if (ct.IsCancellationRequested || _closing) break;
                        slice = clock.ElapsedMilliseconds;
                        s = Pdfium.FPDF_RenderPage_Continue(e.Page, ref pause);
                    }
                }
                finally
                {
                    Pdfium.FPDF_RenderPage_Close(e.Page);
                    e.Rendering = false; _rendering--; e.Used = ++_clock;
                    Monitor.PulseAll(Pdfium.Lock);
                    GC.KeepAlive(need);
                }
                ct.ThrowIfCancellationRequested();
                if (_closing) return false;
                if ((flags & RenderFlags.Forms) != 0 && Doc.Form != IntPtr.Zero)
                {
                    if (!e.FormReady) { Pdfium.FORM_OnAfterLoadPage(e.Page, Doc.Form); e.FormReady = true; }
                    Pdfium.FPDF_FFLDraw(Doc.Form, bmp, e.Page, -x, -y, fullW, fullH, rotate, f);
                }
                return true;
            }
            finally { Pdfium.FPDFBitmap_Destroy(bmp); }
        }

        public void Dispose()
        {
            _closing = true;
            while (_rendering > 0) Monitor.Wait(Pdfium.Lock, 50);
            foreach (var e in _pages) Close(e);
            _pages.Clear();
            Doc.Dispose();
        }

        /// <summary>Fixes alpha and optionally removes colour after PDFium has drawn.</summary>
        public static unsafe void Finish(BitmapData d, bool gray)
        {
            for (int y = 0; y < d.Height; y++)
            {
                var p = (uint*)((byte*)d.Scan0 + (long)y * d.Stride);
                if (!gray) { for (int x = 0; x < d.Width; x++) p[x] |= 0xFF000000; continue; }
                for (int x = 0; x < d.Width; x++)
                {
                    uint v = p[x], b = v & 255, g = v >> 8 & 255, r = v >> 16 & 255;
                    if (b != g || g != r) { b = (r * 77 + g * 151 + b * 28) >> 8; v = b | b << 8 | b << 16; }
                    p[x] = v | 0xFF000000;
                }
            }
        }
    }
}
