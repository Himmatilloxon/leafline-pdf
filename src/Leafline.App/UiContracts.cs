// Contract between the shell/viewer (Shell/, Viewer/, Panes/) and feature modules (Tools/, Dialogs/).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>A menu/toolbar action. The shell builds menus, toolbars, shortcuts and context menus from these.</summary>
    public sealed class AppCommand
    {
        public string Id;                     // "edit.undo"
        public string Text;                   // "&Undo"
        public string Menu;                   // "Edit" or "Tools/Comment"; null = not in the menus
        public int Order;                     // position in the menu; separator between different hundreds
        public Keys Shortcut = Keys.None;
        public string ToolbarGroup;           // null = not on the toolbar; "main", "comment", "sign", "edit", "pages"
        public string Icon;                   // name understood by Icons.Get (vector drawn, no image files)
        public string ToolTip;
        public bool NeedsDocument = true;
        public PdfPermissions Requires = PdfPermissions.None; // disabled by the shell when the document forbids it
        public Func<IAppHost, bool> Enabled;  // optional extra condition
        public Func<IAppHost, bool> Checked;  // optional check state
        public Action<IAppHost> Execute;      // the shell catches exceptions and shows them
    }

    /// <summary>Feature module. The shell finds every public IFeatureModule with a parameterless constructor in this assembly.</summary>
    public interface IFeatureModule { IEnumerable<AppCommand> GetCommands(); }

    /// <summary>Optional: adds entries to the viewer's right-click menu.</summary>
    public interface IContextMenuProvider { IEnumerable<ToolStripItem> GetItems(IAppHost host, PageHit hit); }

    /// <summary>Optional: a tab in the right-hand side pane (e.g. Comments).</summary>
    public interface ISidePane { string Title { get; } string Icon { get; } Control CreateControl(IAppHost host); }

    public struct PageHit { public int Page; public PointF Point; public bool IsValid => Page >= 0; }

    public interface IAppHost
    {
        Form Window { get; }
        IPdfDocument Document { get; }        // active tab's document or null
        IDocumentView View { get; }           // active tab's view or null
        AppSettings Settings { get; }
        event EventHandler ActiveDocumentChanged;
        void OpenFile(string path);           // new tab, or focuses the existing one; handles passwords and errors
        void OpenDocument(IPdfDocument doc, string title); // unsaved document
        void ShowSidePane(string title);
        void SetStatus(string text);
        void RefreshCommands();
        /// <summary>Runs work off the UI thread behind a cancellable progress dialog; rethrows errors. Returns false when cancelled.</summary>
        bool RunWithProgress(string title, Action<IProgress<double>, System.Threading.CancellationToken> work);
        void ShowError(string message);
    }

    public interface IDocumentView
    {
        IPdfDocument Document { get; }
        int CurrentPage { get; }
        int[] SelectedPages { get; }          // thumbnail selection, or the current page
        float Zoom { get; }                   // 1 = 100 % (96 dpi px per 72 pt, scaled for monitor DPI)
        int ViewRotation { get; }
        void GoTo(int page, RectangleF? area = null); // recorded in the view history
        ITextSelection TextSelection { get; }
        IViewerTool Tool { get; set; }        // null = default Select tool
        event EventHandler ToolChanged;
        PageHit HitTest(Point client);
        RectangleF PageToClient(int page, RectangleF r);
        PointF ClientToPage(int page, Point client);
        void InvalidatePage(int page);        // repaint tool overlay only
        Control Canvas { get; }               // parent for in-place editors
    }

    public interface ITextSelection
    {
        bool IsEmpty { get; }
        IReadOnlyList<TextSpan> Spans { get; } // one per page
        string GetText();
        void Clear();
    }
    public sealed class TextSpan { public int Page; public int Start; public int Length; public RectangleF[] Rects; }

    /// <summary>Mouse tool. Points are page space. Return true from handlers when handled; otherwise the viewer applies its default.</summary>
    public interface IViewerTool
    {
        string Name { get; }
        Cursor Cursor { get; }
        void Activate(IAppHost host, IDocumentView view);
        void Deactivate();
        bool MouseDown(PageHit hit, MouseEventArgs e);
        bool MouseMove(PageHit hit, MouseEventArgs e);  // while captured, hit keeps the page where the drag began
        bool MouseUp(PageHit hit, MouseEventArgs e);
        bool DoubleClick(PageHit hit, MouseEventArgs e);
        bool KeyDown(KeyEventArgs e);
        /// <summary>g is in client pixels; use toClient to map page-space rectangles.</summary>
        void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient);
    }

    /// <summary>The viewer's fallback tool. The shell finds the one public implementation with a parameterless constructor and creates
    /// one instance per view. While IDocumentView.Tool is null it gets every event before the viewer's own text selection (false = viewer
    /// default), its Cursor is used when non-null, and its PaintOverlay is called.</summary>
    public interface IDefaultTool : IViewerTool { }

    /// <summary>Persisted per user as a small key=value file; never throws on a bad file.</summary>
    public abstract class AppSettings
    {
        public abstract string Get(string key, string fallback = null);
        public abstract void Set(string key, string value);
        public string UserName { get => Get("author", Environment.UserName); set => Set("author", value); }
    }
}
