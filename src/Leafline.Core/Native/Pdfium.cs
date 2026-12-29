using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Leafline.Core.Native
{
    /// <summary>
    /// P/Invoke surface of PDFium. Exports are __stdcall on Windows (FPDF_CALLCONV); the function pointers inside
    /// PDFium's structs are declared without it in the public headers and are therefore cdecl.
    /// Every call must be made while holding <see cref="Lock"/>.
    /// </summary>
    internal static unsafe class Pdfium
    {
        public static readonly object Lock = new object();
        private static bool _ready;
        private const string Dll = "pdfium.dll";
        private const CallingConvention Std = CallingConvention.StdCall;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

        /// <summary>Loads the library that matches the process and initialises it once. Call inside Lock.</summary>
        public static void Ensure()
        {
            if (_ready) return;
            string arch;
            switch (RuntimeInformation.ProcessArchitecture)
            {
                case Architecture.X86: arch = "x86"; break;
                case Architecture.Arm64: arch = "arm64"; break;
                default: arch = "x64"; break;
            }
            var dirs = new[]
            {
                AppDomain.CurrentDomain.BaseDirectory,
                Path.GetDirectoryName(typeof(Pdfium).Assembly.Location),
                Path.GetDirectoryName(new Uri(typeof(Pdfium).Assembly.CodeBase).LocalPath)
            };
            int error = 0; bool found = false;
            foreach (var d in dirs)
            {
                if (string.IsNullOrEmpty(d)) continue;
                var p = Path.GetFullPath(Path.Combine(d, arch, Dll));
                if (!File.Exists(p)) continue;
                found = true;
                // LOAD_WITH_ALTERED_SEARCH_PATH: dependencies resolve next to the DLL, never from the current directory.
                if (LoadLibraryExW(p, IntPtr.Zero, 8) != IntPtr.Zero) { found = true; error = 0; break; }
                error = Marshal.GetLastWin32Error();
            }
            if (!found) throw new PdfOpenException(PdfOpenError.ProgramFileMissing, "A program file is missing: " + arch + "\\pdfium.dll. Please install Leafline PDF again.");
            if (error != 0) throw new PdfOpenException(PdfOpenError.ProgramFileMissing, "The program file " + arch + "\\pdfium.dll " + (error == 193 ? "is damaged or made for another type of Windows" : "could not be loaded (error " + error + ")") + ". Please install Leafline PDF again.");
            FPDF_InitLibrary();
            _ready = true;
        }

        [DllImport(Dll, CallingConvention = Std)] private static extern void FPDF_InitLibrary();
        [DllImport(Dll, CallingConvention = Std)] public static extern uint FPDF_GetLastError();

        // ---- document ----
        [StructLayout(LayoutKind.Sequential)]
        public struct FileAccess { public uint FileLen; public IntPtr GetBlock; public IntPtr Param; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int GetBlockDelegate(IntPtr param, uint position, IntPtr buf, uint size);
        [StructLayout(LayoutKind.Sequential)]
        public struct FileWrite { public int Version; public IntPtr WriteBlock; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int WriteBlockDelegate(IntPtr self, IntPtr data, uint size);
        [StructLayout(LayoutKind.Sequential)]
        public struct Pause { public int Version; public IntPtr NeedToPause; public IntPtr User; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int NeedToPauseDelegate(IntPtr self);

        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDF_LoadCustomDocument(ref FileAccess access, byte[] password);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDF_SaveAsCopy(IntPtr doc, ref FileWrite write, uint flags);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, out SizeF2 size);
        [StructLayout(LayoutKind.Sequential)] public struct SizeF2 { public float W, H; }
        [StructLayout(LayoutKind.Sequential)] public struct RectF4 { public float Left, Top, Right, Bottom; }

        // ---- pages ----
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDFBitmap_CreateEx(int w, int h, int format, IntPtr scan0, int stride);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFBitmap_FillRect(IntPtr bmp, int x, int y, int w, int h, uint argb);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDFBitmap_Destroy(IntPtr bmp);
        [DllImport(Dll, CallingConvention = Std)]
        public static extern int FPDF_RenderPageBitmap_Start(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags, ref Pause pause);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDF_RenderPage_Continue(IntPtr page, ref Pause pause);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDF_RenderPage_Close(IntPtr page);

        // ---- page objects (image decoding) ----
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDFImageObj_GetBitmap(IntPtr obj);
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bmp);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFBitmap_GetWidth(IntPtr bmp);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFBitmap_GetHeight(IntPtr bmp);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFBitmap_GetStride(IntPtr bmp);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFBitmap_GetFormat(IntPtr bmp);

        // ---- forms (drawing only) ----
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr doc, IntPtr info);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr form);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDF_SetFormFieldHighlightAlpha(IntPtr form, byte alpha);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FORM_OnAfterLoadPage(IntPtr page, IntPtr form);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr form);
        [DllImport(Dll, CallingConvention = Std)]
        public static extern void FPDF_FFLDraw(IntPtr form, IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);

        // ---- text ----
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDFText_ClosePage(IntPtr text);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFText_CountChars(IntPtr text);
        [DllImport(Dll, CallingConvention = Std)] public static extern uint FPDFText_GetUnicode(IntPtr text, int index);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFText_IsGenerated(IntPtr text, int index);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFText_IsHyphen(IntPtr text, int index);
        [DllImport(Dll, CallingConvention = Std)] public static extern double FPDFText_GetFontSize(IntPtr text, int index);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFText_GetFontWeight(IntPtr text, int index);
        [DllImport(Dll, CallingConvention = Std)] public static extern uint FPDFText_GetFontInfo(IntPtr text, int index, byte[] buffer, uint len, out int flags);
        [DllImport(Dll, CallingConvention = Std)]
        public static extern int FPDFText_GetCharBox(IntPtr text, int index, out double left, out double right, out double bottom, out double top);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFText_GetLooseCharBox(IntPtr text, int index, out RectF4 rect);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFText_GetCharIndexAtPos(IntPtr text, double x, double y, double tx, double ty);
        [DllImport(Dll, CallingConvention = Std)] public static extern IntPtr FPDFLink_LoadWebLinks(IntPtr text);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFLink_CountWebLinks(IntPtr links);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFLink_GetURL(IntPtr links, int index, char[] buffer, int len);
        [DllImport(Dll, CallingConvention = Std)] public static extern int FPDFLink_CountRects(IntPtr links, int index);
        [DllImport(Dll, CallingConvention = Std)]
        public static extern int FPDFLink_GetRect(IntPtr links, int index, int rect, out double left, out double top, out double right, out double bottom);
        [DllImport(Dll, CallingConvention = Std)] public static extern void FPDFLink_CloseWebLinks(IntPtr links);

        public const int RenderAnnots = 1, RenderGray = 8, RenderPrinting = 0x800, NoSmoothText = 0x1000, NoSmoothImage = 0x2000, NoSmoothPath = 0x4000;
        public const int BgrX = 3, Bgra = 4;
    }

    /// <summary>One loaded PDFium document over a random-access byte source. Members require Pdfium.Lock.</summary>
    internal sealed class NativeDoc : IDisposable
    {
        public IntPtr Handle { get; private set; }
        private readonly Cos.ByteStore _source;
        private readonly Pdfium.GetBlockDelegate _getBlock;     // kept alive for the document's lifetime
        private FormHost _form;

        private NativeDoc(Cos.ByteStore source)
        {
            _source = source;
            _getBlock = GetBlock;
        }

        /// <summary>Returns null on failure and sets the PDFium error code.</summary>
        /// <summary>The standard uses the first 127 bytes of a password; PDFium would use all.</summary>
        private static byte[] PasswordBytes(Encoding e, string s) { var b = e.GetBytes(s); Array.Resize(ref b, Math.Min(b.Length, 127) + 1); b[b.Length - 1] = 0; return b; }
        public static NativeDoc Load(Cos.ByteStore source, string password, out uint error)
        {
            Pdfium.Ensure();
            error = 0;
            // PDFium wants UTF-8 for AES-256 files; older handlers used 8-bit encodings.
            var tries = password == null ? new byte[][] { null } : new[] { PasswordBytes(Encoding.UTF8, password.Normalize(NormalizationForm.FormKC)), PasswordBytes(Encoding.UTF8, password), PasswordBytes(Cos.CosText.Latin1, password) };
            foreach (var pw in tries)
            {
                var d = new NativeDoc(source);
                var fa = new Pdfium.FileAccess { FileLen = checked((uint)source.Length), GetBlock = Marshal.GetFunctionPointerForDelegate(d._getBlock) };
                d.Handle = Pdfium.FPDF_LoadCustomDocument(ref fa, pw);
                if (d.Handle != IntPtr.Zero) return d;
                error = Pdfium.FPDF_GetLastError();
                if (error != 4) break;
            }
            return null;
        }

        private int GetBlock(IntPtr param, uint position, IntPtr buf, uint size)
        {
            try { return _source.ReadNative(position, buf, (int)size) ? 1 : 0; }
            catch { return 0; }
        }

        public IntPtr Form
        {
            get
            {
                if (_form == null) _form = new FormHost(Handle);
                return _form.Handle;
            }
        }
        public IntPtr FormIfLoaded => _form == null ? IntPtr.Zero : _form.Handle;

        /// <summary>Full rewrite by PDFium; repairs damaged cross references. Protection is kept.</summary>
        public bool SaveFull(Stream output)
        {
            Exception failure = null;
            var chunk = new byte[65536];
            Pdfium.WriteBlockDelegate write = (self, data, size) =>
            {
                try
                {
                    int done = 0;
                    while (done < size)
                    {
                        int n = Math.Min(chunk.Length, (int)size - done);
                        Marshal.Copy(data + done, chunk, 0, n);
                        output.Write(chunk, 0, n);
                        done += n;
                    }
                    return 1;
                }
                catch (Exception e) { failure = e; return 0; }
            };
            var fw = new Pdfium.FileWrite { Version = 1, WriteBlock = Marshal.GetFunctionPointerForDelegate(write) };
            int ok = Pdfium.FPDF_SaveAsCopy(Handle, ref fw, 2);
            GC.KeepAlive(write);
            if (failure != null) throw new PdfException("The document could not be written.", failure);
            return ok != 0;
        }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero) return;
            _form?.Dispose(); _form = null;
            Pdfium.FPDF_CloseDocument(Handle);
            Handle = IntPtr.Zero;
            GC.KeepAlive(_getBlock);
        }

        /// <summary>Minimal form-fill environment: needed only so that PDFium draws widgets.</summary>
        private sealed class FormHost : IDisposable
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Rect5(IntPtr t, IntPtr page, double a, double b, double c, double d);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Int1(IntPtr t, int a);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Timer(IntPtr t, int a, IntPtr f);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate SysTime Time(IntPtr t);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void This(IntPtr t);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetPage(IntPtr t, IntPtr doc, int i);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr CurPage(IntPtr t, IntPtr doc);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Rotation(IntPtr t, IntPtr page);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Ptr1(IntPtr t, IntPtr a);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Focus(IntPtr t, IntPtr v, uint n, int f);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GoTo(IntPtr t, int p, int z, IntPtr f, int n);
            [StructLayout(LayoutKind.Sequential)] private struct SysTime { public ushort Y, M, W, D, H, Mi, S, Ms; }

            private static readonly Delegate[] Callbacks =
            {
                (This)(t => { }), (Rect5)((t, p, a, b, c, d) => { }), (Rect5)((t, p, a, b, c, d) => { }), (Int1)((t, a) => { }),
                (Timer)((t, a, f) => 0), (Int1)((t, a) => { }), (Time)(t => new SysTime { Y = 2000, M = 1, D = 1 }), (This)(t => { }),
                (GetPage)((t, d, i) => IntPtr.Zero), (CurPage)((t, d) => IntPtr.Zero), (Rotation)((t, p) => 0), (Ptr1)((t, a) => { }),
                (Focus)((t, v, n, f) => { }), (Ptr1)((t, a) => { }), (GoTo)((t, p, z, f, n) => { })
            };
            private IntPtr _info;
            public IntPtr Handle;

            public FormHost(IntPtr doc)
            {
                int slots = 48;
                _info = Marshal.AllocHGlobal(slots * IntPtr.Size);
                for (int i = 0; i < slots; i++) Marshal.WriteIntPtr(_info, i * IntPtr.Size, IntPtr.Zero);
                Marshal.WriteInt32(_info, 1);
                for (int i = 0; i < Callbacks.Length; i++)
                    Marshal.WriteIntPtr(_info, (i + 1) * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(Callbacks[i]));
                Handle = Pdfium.FPDFDOC_InitFormFillEnvironment(doc, _info);
                if (Handle != IntPtr.Zero) Pdfium.FPDF_SetFormFieldHighlightAlpha(Handle, 0);
            }
            public void Dispose()
            {
                if (Handle != IntPtr.Zero) Pdfium.FPDFDOC_ExitFormFillEnvironment(Handle);
                Handle = IntPtr.Zero;
                if (_info != IntPtr.Zero) Marshal.FreeHGlobal(_info);
                _info = IntPtr.Zero;
            }
        }
    }
}
