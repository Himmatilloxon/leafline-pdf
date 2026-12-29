using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Leafline.App
{
    internal static class Native
    {
        public const int WM_COPYDATA = 0x4A, WM_SETREDRAW = 0xB, WM_MOUSEHWHEEL = 0x20E, EM_SETCUEBANNER = 0x1501, SW_RESTORE = 9;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadCursor(IntPtr module, IntPtr id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
        [StructLayout(LayoutKind.Sequential)] public struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, ref COPYDATASTRUCT l, int flags, int timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, int p, ref bool v, int ini);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);
        [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

        [StructLayout(LayoutKind.Sequential)] struct MEMORYSTATUSEX { public int Length, Load; public ulong Total, Available, A, B, C, D, E; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        public static long PhysicalMemory() { var m = new MEMORYSTATUSEX { Length = Marshal.SizeOf(typeof(MEMORYSTATUSEX)) }; return GlobalMemoryStatusEx(ref m) ? (long)m.Total : 8L << 30; }

        public static bool AnimationsEnabled { get { bool on = true; return !SystemParametersInfo(0x1042, 0, ref on, 0) || on; } }
        public static void DarkApp(bool dark) { try { if (Environment.OSVersion.Version.Build >= 18362) SetPreferredAppMode(dark ? 2 : 3); } catch { } }
        public static void DarkTitle(IntPtr h, bool dark) { try { int v = dark ? 1 : 0; DwmSetWindowAttribute(h, 20, ref v, 4); } catch { } }
        public static void DarkControl(Control c, bool dark)
        {
            Action set = () => { try { SetWindowTheme(c.Handle, dark ? (c is ComboBox ? "DarkMode_CFD" : "DarkMode_Explorer") : "Explorer", null); } catch { } };
            if (c.IsHandleCreated) set(); else c.HandleCreated += (s, e) => set();
        }
        public static void Cue(TextBox t, string text)
        {
            if (t.IsHandleCreated) SendMessage(t.Handle, EM_SETCUEBANNER, (IntPtr)1, text);
            else t.HandleCreated += (s, e) => SendMessage(t.Handle, EM_SETCUEBANNER, (IntPtr)1, text);
        }
    }

    internal static class Ui
    {
        static Cursor copy;
        /// <summary>The system's arrow with a plus sign, as shown when files are copied by dragging.</summary>
        public static Cursor CopyCursor
        {
            get
            {
                if (copy == null) try { var h = Native.LoadCursor(Native.GetModuleHandle("ole32.dll"), (IntPtr)3); copy = h == IntPtr.Zero ? Cursors.Cross : new Cursor(h); } catch (Exception) { copy = Cursors.Cross; }
                return copy;
            }
        }
        public static int Px(this Control c, int v) => (int)Math.Round(v * c.DeviceDpi / 96.0);
        static readonly object gate = new object(); static readonly List<Action> early = new List<Action>(); static Control window;
        /// <summary>The main window carries messages for controls that have no window handle yet (a pane that was only just created).</summary>
        internal static void SetDispatcher(Control main)
        {
            lock (gate) { window = main; early.Clear(); }
            main.HandleCreated += (s, e) => { Action[] all; lock (gate) { if (window != main) return; all = early.ToArray(); early.Clear(); } foreach (var a in all) main.BeginInvoke(a); };
            main.Disposed += (s, e) => { lock (gate) if (window == main) { window = null; early.Clear(); } };
        }
        /// <summary>Runs on the UI thread, later. Dropped only when the control is gone; a control without a handle still gets the call.</summary>
        public static void Post(this Control c, Action a)
        {
            if (c == null || c.IsDisposed) return;
            try { if (c.IsHandleCreated) { c.BeginInvoke(a); return; } } catch (InvalidOperationException) { if (c.IsDisposed) return; }
            Action guarded = () => { if (!c.IsDisposed) a(); };
            lock (gate)
            {
                if (window == null || window.IsDisposed) return;
                if (!window.IsHandleCreated) { early.Add(guarded); return; }
                try { window.BeginInvoke(guarded); } catch (InvalidOperationException) { }
            }
        }
        public static string KeyText(Keys k)
        {
            if (k == Keys.None) return "";
            string s = "";
            if ((k & Keys.Control) != 0) s += "Ctrl+";
            if ((k & Keys.Alt) != 0) s += "Alt+";
            if ((k & Keys.Shift) != 0) s += "Shift+";
            var code = k & Keys.KeyCode;
            switch (code)
            {
                case Keys.Oemplus: case Keys.Add: return s + "Plus";
                case Keys.OemMinus: case Keys.Subtract: return s + "Minus";
                case Keys.Oemcomma: return s + ",";
                case Keys.OemPeriod: return s + ".";
                case Keys.Delete: return s + "Del";
                case Keys.PageUp: return s + "PgUp";
                case Keys.PageDown: return s + "PgDn";
                case Keys.Escape: return s + "Esc";
                case Keys.Return: return s + "Enter";
            }
            if (code >= Keys.D0 && code <= Keys.D9) return s + (char)('0' + (code - Keys.D0));
            return s + code;
        }
        public static string FileSize(long n) =>
            n < 1024 ? n + " bytes" : n < 1048576 ? (n / 1024.0).ToString("0.#") + " KB" : (n / 1048576.0).ToString("0.##") + " MB";
        public static string Plain(string text) => (text ?? "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").TrimEnd('.', '\u2026');
    }
}
