// Shared contract between the engine (Leafline.Core) and the UI (Leafline.App).
//
// COORDINATES: every PointF/RectangleF is in "page space": PDF points (1/72"), origin at the
// TOP-LEFT of the page AS DISPLAYED (after CropBox and /Rotate), y growing DOWN. The engine does all
// conversion to and from PDF user space. Page indices are zero based.
// THREADING: every member may be called from any thread; the engine serialises PDFium internally.
// Changed is raised on the calling thread. Slow calls take a CancellationToken and/or IProgress.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace Leafline.Core
{
    public enum PdfOpenError { FileNotFound, NotAPdf, Corrupt, PasswordRequired, WrongPassword, Unsupported, AccessDenied, ProgramFileMissing }

    public class PdfException : Exception
    {
        public PdfException(string message, Exception inner = null) : base(message, inner) { }
    }
    public sealed class PdfOpenException : PdfException
    {
        public PdfOpenError Error { get; }
        public PdfOpenException(PdfOpenError error, string message, Exception inner = null) : base(message, inner) { Error = error; }
    }

    [Flags]
    public enum PdfPermissions
    {
        None = 0, Print = 1, Modify = 2, Copy = 4, Annotate = 8, FillForms = 16, Accessibility = 32, Assemble = 64, PrintHighQuality = 128,
        All = 255
    }

    public enum ChangeKind { Page, Annotations, FormFields, Structure, Outline, Metadata, Attachments, Saved, Reloaded }
    public sealed class DocumentChangedEventArgs : EventArgs
    {
        public ChangeKind Kind { get; }
        /// <summary>Affected pages, or null for the whole document.</summary>
        public int[] Pages { get; }
        public DocumentChangedEventArgs(ChangeKind kind, int[] pages = null) { Kind = kind; Pages = pages; }
    }

    [Flags]
    public enum RenderFlags { None = 0, Annotations = 1, Forms = 2, Grayscale = 4, Printing = 8, NoSmoothing = 16, Default = Annotations | Forms }

    public interface IPdfDocument : IDisposable
    {
        string FilePath { get; }                 // null when never saved
        bool IsModified { get; }
        int PageCount { get; }
        bool IsEncrypted { get; }
        bool IsOwnerUnlocked { get; }            // true when unencrypted or opened with owner password
        PdfPermissions Permissions { get; }      // effective permissions
        bool HasSignatures { get; }
        /// <summary>The file was damaged and has been repaired in memory; saving writes the repaired version.</summary>
        bool WasRepaired { get; }
        event EventHandler<DocumentChangedEventArgs> Changed;

        SizeF GetPageSize(int page);             // displayed size in points; cheap, must not load the page
        int GetPageRotation(int page);           // 0, 90, 180, 270
        string GetPageLabel(int page);
        /// <summary>Renders the part of the page covered by <paramref name="pixelClip"/> (pixels at the given scale;
        /// scale 1 = 72 dpi) and with extra view rotation (0/90/180/270). 32bpp bitmap owned by the caller.</summary>
        Bitmap Render(int page, float scale, Rectangle pixelClip, int viewRotation, RenderFlags flags, CancellationToken ct);

        IPdfText Text { get; }
        IPdfAnnotations Annotations { get; }
        IPdfForms Forms { get; }
        IPdfPages Pages { get; }
        IPdfContent Content { get; }
        IPdfOutline Outline { get; }
        IPdfAttachments Attachments { get; }

        /// <summary>How the author wants the file to open. Scripts and other actions are never reported.</summary>
        PdfInitialView GetInitialView();
        PdfMetadata GetMetadata();
        void SetMetadata(PdfMetadata metadata);
        IReadOnlyList<PdfLayer> GetLayers();
        void SetLayerVisible(string id, bool visible);
        IReadOnlyList<PdfSignatureInfo> GetSignatures();

        bool CanUndo { get; }
        bool CanRedo { get; }
        string UndoLabel { get; }
        string RedoLabel { get; }
        void Undo();
        void Redo();
        /// <summary>Groups several edits into a single undo step. Dispose to close the group.</summary>
        IDisposable BeginEdit(string label);

        /// <summary>Atomic (temp file + replace). path may equal FilePath. Clears IsModified, sets FilePath.</summary>
        void Save(string path, PdfSaveOptions options = null);
        /// <summary>Writes a copy; FilePath and IsModified are untouched.</summary>
        void SaveCopy(string path, PdfSaveOptions options = null, IProgress<double> progress = null, CancellationToken ct = default);
    }

    public sealed class PdfSaveOptions
    {
        /// <summary>null = keep the current protection.</summary>
        public PdfSecurity Security { get; set; }
        public bool RemoveSecurity { get; set; }
        /// <summary>Downsample images / recompress to shrink the file.</summary>
        public bool ReduceSize { get; set; }
        public int ImageDpi { get; set; } = 150;
        public int JpegQuality { get; set; } = 75;
        public bool FlattenAnnotations { get; set; }
        public bool FlattenForms { get; set; }
        /// <summary>Strip metadata, attachments, scripts, comments, hidden layers and everything else a reader does not show.</summary>
        public bool Sanitize { get; set; }
        /// <summary>Sanitize: keep invisible text. The text layer of a scanned document is of this kind.</summary>
        public bool KeepHiddenText { get; set; }
        /// <summary>Sanitize: keep the bookmarks (without scripts).</summary>
        public bool KeepBookmarks { get; set; }
        /// <summary>Sanitize: keep replacement and alternative texts for screen readers, and tooltips.</summary>
        public bool KeepAltText { get; set; }
    }
    public sealed class PdfSecurity
    {
        public string UserPassword { get; set; }
        public string OwnerPassword { get; set; }
        public PdfPermissions Permissions { get; set; } = PdfPermissions.All;
        /// <summary>AES-256 when true, AES-128 otherwise.</summary>
        public bool Aes256 { get; set; } = true;
    }
    public enum PdfFit { None, Page, Width, Height, Visible }
    public sealed class PdfInitialView
    {
        /// <summary>UseNone, UseOutlines, UseThumbs, UseOC, UseAttachments or FullScreen; null when the file does not say.</summary>
        public string PageMode;
        /// <summary>SinglePage, OneColumn, TwoColumnLeft, TwoColumnRight, TwoPageLeft or TwoPageRight; null when the file does not say.</summary>
        public string PageLayout;
        /// <summary>-1 when the file does not say.</summary>
        public int Page = -1; public PointF? Point;
        /// <summary>Zoom is 1 for 100 %, 0 when the file does not say.</summary>
        public PdfFit Fit; public float Zoom;
    }
    public sealed class PdfMetadata
    {
        public string Title { get; set; }
        public string Author { get; set; }
        public string Subject { get; set; }
        public string Keywords { get; set; }
        public string Creator { get; set; }      // read only
        public string Producer { get; set; }     // read only
        public DateTime? Created { get; set; }   // read only
        public DateTime? Modified { get; set; }  // read only
        public string PdfVersion { get; set; }   // read only
        public IReadOnlyList<string> Fonts { get; set; } // read only, may be null
    }
    public sealed class PdfLayer { public string Id; public string Name; public bool Visible; }
    public sealed class PdfSignatureInfo
    {
        public string SignerName; public string Reason; public string Location; public DateTime? Time; public string SubFilter;
        public bool CoversWholeDocument; public bool? DigestValid; public bool? CertificateTrusted; public string Status;
    }

    // ---- Text ----
    public sealed class SearchOptions { public bool MatchCase; public bool WholeWord; }
    public sealed class SearchHit
    {
        public int Page; public int CharIndex; public int Length; public RectangleF[] Rects; public string Context;
    }
    public interface IPdfText
    {
        int GetCharCount(int page);
        string GetText(int page);
        string GetText(int page, int start, int length);
        /// <summary>Character under/near a point, or -1.</summary>
        int GetCharIndexAt(int page, PointF point, float tolerance);
        /// <summary>One rectangle per line fragment.</summary>
        RectangleF[] GetRects(int page, int start, int length);
        void GetWordAt(int page, int charIndex, out int start, out int length);
        void GetLineAt(int page, int charIndex, out int start, out int length);
        IEnumerable<SearchHit> Search(string query, SearchOptions options, int startPage, CancellationToken ct); // lazily, wraps round
        IReadOnlyList<PdfLink> GetLinks(int page);   // link annotations + detected web URLs
    }
    /// <summary>How a destination wants to be shown. Zoom is 1 for 100 %, 0 = keep; Area is a part of the page that should fill the window.</summary>
    public sealed class PdfTargetView { public PdfFit Fit; public float Zoom; public RectangleF? Area; }
    public sealed class PdfLink
    {
        public RectangleF Bounds; public int TargetPage = -1; public PointF? TargetPoint; public string Uri;
        public PdfTargetView TargetView;                    // null = keep the zoom
    }

    // ---- Annotations ----
    public enum AnnotationKind
    {
        Unknown, Highlight, Underline, StrikeOut, Squiggly, Note, FreeText, Callout, Ink, Rectangle, Ellipse, Line, Arrow, Polygon, PolyLine,
        Stamp, FileAttachment, Link, Redaction, Popup, Widget
    }
    public sealed class PdfAnnotation
    {
        /// <summary>/NM value; assigned by the engine, stable across edits, undo and save.</summary>
        public string Id;
        public int Page;
        public AnnotationKind Kind;
        public RectangleF Bounds;
        public Color Color = Color.FromArgb(255, 209, 0);   // stroke or markup colour
        public Color? FillColor;
        public float Opacity = 1f;
        public float BorderWidth = 1.5f;
        public string Author;
        public string Contents;
        public DateTime? Modified;
        public RectangleF[] Quads;                          // text markup
        public List<PointF[]> Strokes;                      // Ink: strokes; Line/Arrow/Polygon/PolyLine/Callout: one array of vertices
        public string FontName = "Helvetica"; public float FontSize = 12f; public Color TextColor = Color.Black;
        public Bitmap Image;                                // Stamp image (input only)
        public string StampName;                            // text shown for text stamps
        public string AttachmentPath;                       // FileAttachment (input only)
        public string LinkUri; public int LinkPage = -1;    // Link
        public string ReplyToId;                            // /IRT
        public string ReviewStatus;                         // Accepted, Rejected, Completed, Cancelled or null
        public string StatusAuthor;                         // input only: who sets ReviewStatus; null = Author
        public bool Locked;
        /// <summary>Lengths of dashes and gaps in points; null = solid line.</summary>
        public float[] Dash;
        public string Subject;
        /// <summary>Note: Comment, Note, Help, Insert, Key, NewParagraph, Paragraph, or a name from the file; null = Comment.</summary>
        public string IconName;
        /// <summary>Redaction: text printed on the filled area when the mark is applied, in TextColor and FontSize; made smaller when it does not fit.</summary>
        public string OverlayText;
        /// <summary>Redaction: repeats OverlayText until the area is full.</summary>
        public bool OverlayRepeat;
        public PdfAnnotation Clone() { return (PdfAnnotation)MemberwiseClone(); }
    }
    public interface IPdfAnnotations
    {
        IReadOnlyList<PdfAnnotation> GetPage(int page);     // excludes Popup and Widget
        PdfAnnotation HitTest(int page, PointF point, float tolerance);
        PdfAnnotation Add(PdfAnnotation annotation);        // returns the stored version incl. Id; always writes an appearance stream
        void Update(PdfAnnotation annotation);              // matched by Id: move, resize, recolour, text...
        void Delete(string id);                             // also deletes replies
        byte[] GetAttachment(string id);
        void ApplyRedactions();                             // removes the underlying content for every Redaction annotation
        void FlattenAll();
        /// <summary>Zero-based pages that the last ApplyRedactions had to turn into pictures; empty when there were none.</summary>
        int[] LastRasterizedPages { get; }
        /// <summary>Looks for words in everything the document stores: visible and invisible page text, replacement and alternative texts,
        /// comments, fields, bookmarks, properties and other strings. Ignores case. Page is -1 for places without a page, Context tells where.</summary>
        IReadOnlyList<SearchHit> FindRemaining(IEnumerable<string> words);
    }

    // ---- Forms ----
    public enum FormFieldKind { Text, CheckBox, Radio, ComboBox, ListBox, PushButton, Signature, Unknown }
    public sealed class PdfFormField
    {
        public string Name; public string Tooltip; public FormFieldKind Kind; public int Page; public int WidgetIndex;
        public RectangleF Bounds; public string Value; public string ExportValue; public bool Checked; public bool ReadOnly; public bool Required;
        public bool Multiline; public bool Password; public bool Editable; public bool MultiSelect; public int MaxLength; public float FontSize;
        public string[] Options; public int[] SelectedIndices;
    }
    public interface IPdfForms
    {
        bool HasForm { get; }
        bool HasXfa { get; }
        IReadOnlyList<PdfFormField> GetPage(int page);      // one entry per widget, tab order
        PdfFormField HitTest(int page, PointF point);
        void SetText(PdfFormField field, string value);     // text and editable combo
        void SetChecked(PdfFormField field, bool value);    // checkbox / radio
        void SetSelected(PdfFormField field, int[] indices);// combo / list
        void Reset();
        void Flatten();
        void ExportData(string path);                       // .fdf or .csv by extension
        void ImportData(string path);                       // .fdf
    }

    // ---- Pages ----
    public interface IPdfPages
    {
        void Rotate(int[] pages, int deltaDegrees);
        void Delete(int[] pages);                           // refuses to delete every page
        void Move(int[] pages, int insertBefore);
        /// <summary>Puts independent copies of the pages, in their document order, before a page.</summary>
        void Copy(int[] pages, int insertBefore);
        /// <summary>Copies pages of another open document, with its unsaved changes. Returns the number of pages inserted.</summary>
        int InsertFrom(IPdfDocument source, int[] sourcePages, int insertBefore);
        void Duplicate(int[] pages);
        void InsertBlank(int insertBefore, SizeF size, int count = 1);
        /// <summary>sourcePages null = all. Returns the number of pages inserted.</summary>
        int InsertFromFile(string path, string password, int[] sourcePages, int insertBefore);
        void ReplaceFromFile(int[] pages, string path, string password, int[] sourcePages);
        void Crop(int[] pages, RectangleF box);             // page space of each page
        void Extract(int[] pages, string outputPath);
        /// <summary>Returns the created files.</summary>
        string[] Split(SplitOptions options, string outputDirectory, string baseName, IProgress<double> progress, CancellationToken ct);
        void SetLabels(int fromPage, PageLabelStyle style, string prefix, int startNumber);
    }
    public enum PageLabelStyle { None, Decimal, UpperRoman, LowerRoman, UpperLetters, LowerLetters }
    public enum SplitMode { PageCount, FileSize, TopLevelBookmarks, Ranges }
    public sealed class SplitOptions { public SplitMode Mode; public int PagesPerFile = 1; public long MaxBytes; public List<int[]> Ranges; }

    // ---- Page content ----
    public enum HAlign { Left, Center, Right }
    public enum VAlign { Top, Middle, Bottom }
    public sealed class WatermarkOptions
    {
        public string Text; public string ImagePath; public float FontSize = 60; public Color Color = Color.Gray; public float Opacity = 0.3f;
        public float Rotation = 45; public float Scale = 1f; public HAlign HAlign = HAlign.Center; public VAlign VAlign = VAlign.Middle; public bool Behind;
    }
    public sealed class HeaderFooterOptions
    {
        /// <summary>Tokens: {page} {pages} {date} {title} {file} {bates}.</summary>
        public string HeaderLeft, HeaderCenter, HeaderRight, FooterLeft, FooterCenter, FooterRight;
        public float FontSize = 10; public Color Color = Color.Black; public float Margin = 36; public int StartNumber = 1;
        public string BatesPrefix = "", BatesSuffix = ""; public int BatesDigits = 6; public int BatesStart = 1;
        /// <summary>Optional: what {page} prints, one number per entry of pages, instead of StartNumber and up.</summary>
        public int[] PageNumbers;
        /// <summary>Optional: what {pages} prints when greater than 0.</summary>
        public int PageTotal;
    }
    public sealed class PageObjectInfo
    {
        public int Page; public int ObjectIndex; public bool IsImage; public RectangleF Bounds; public string Text;
        public string FontName; public float FontSize; public Color Color;
    }
    public sealed class HiddenWord { public string Text; public RectangleF Box; }
    /// <summary>One line of a scanned page that becomes real text. All positions are in page space.</summary>
    public sealed class ScannedLine
    {
        public RectangleF[] Words;                          // places of the old words, whose pixels are removed
        public string Text;                                 // empty = only remove
        public PointF Baseline;                             // where the text starts
        public float Angle;                                 // degrees, clockwise on the screen
        public float Stretch = 1;                           // width of the letters; 1 = as the font has them
        public string FontName = "Arial"; public float FontSize = 12; public Color Color = Color.Black;
    }
    public interface IPdfContent
    {
        void AddText(int page, RectangleF box, string text, string fontName, float fontSize, Color color); // embeds a font when non-Latin
        void AddImage(int page, RectangleF box, Bitmap image);
        PageObjectInfo HitTestObject(int page, PointF point, float tolerance);
        void SetObjectText(PageObjectInfo obj, string text);// edits one existing text run in place
        void MoveObject(PageObjectInfo obj, RectangleF newBounds);
        void DeleteObject(PageObjectInfo obj);
        void AddWatermark(int[] pages, WatermarkOptions options);
        void AddHeaderFooter(int[] pages, HeaderFooterOptions options);
        void SetBackground(int[] pages, Color color);
        IReadOnlyList<Bitmap> ExtractImages(int page);
        /// <summary>Adds invisible, searchable text over a scanned page. Any script works.</summary>
        void AddHiddenText(int page, IReadOnlyList<HiddenWord> words);
        /// <summary>True when the page shows text; the invisible text that scanners lay over a picture does not count.</summary>
        bool HasVisibleText(int page);
        /// <summary>Takes invisible text off a page, whichever program put it there.</summary>
        void RemoveHiddenText(int page);
        /// <summary>Takes the words out of the picture itself, fills the place with the paper around it, and writes normal text there.</summary>
        void ReplaceScannedText(int page, IReadOnlyList<ScannedLine> lines);
    }

    // ---- Outline, attachments ----
    public sealed class PdfBookmark
    {
        public string Title; public int Page = -1; public PointF? Point; public string Uri; public bool Open;
        public PdfTargetView View;                          // null = keep the zoom, or when editing, what is stored
        public bool Bold, Italic; public Color? Color;      // Color null = the reader's default
        /// <summary>Set by the engine; identifies the stored bookmark. Keep it when editing, so that actions and styles survive. Null for new ones.</summary>
        public string Source;
        public List<PdfBookmark> Children = new List<PdfBookmark>();
    }
    public interface IPdfOutline { IReadOnlyList<PdfBookmark> Get(); void Set(IReadOnlyList<PdfBookmark> roots); }
    public sealed class PdfAttachmentInfo { public int Index; public string Name; public long Size; public DateTime? Modified; }
    public interface IPdfAttachments
    {
        IReadOnlyList<PdfAttachmentInfo> Get(); byte[] GetData(int index); void Add(string filePath); void Delete(int index);
    }

    // ---- Entry points. Implemented by the engine in PdfEngine (static class) with exactly these signatures:
    //   IPdfDocument Open(string path, string password = null)          throws PdfOpenException
    //   IPdfDocument CreateBlank(SizeF size, int pages = 1)
    //   IPdfDocument CreateFromImages(IEnumerable<string> imagePaths)
    //   void Combine(IReadOnlyList<CombineItem> items, string outputPath, bool addBookmarks, IProgress<double> progress, CancellationToken ct)
    //   IReadOnlyList<PageDifference> Compare(IPdfDocument a, IPdfDocument b, IProgress<double> progress, CancellationToken ct)
    //   void ExportImages(IPdfDocument doc, int[] pages, string directory, string baseName, ImageExportFormat format, int dpi, IProgress<double> progress, CancellationToken ct)
    //   void ExportText(IPdfDocument doc, int[] pages, string path)
    //   void ExportDocx(IPdfDocument doc, int[] pages, string path, IProgress<double> progress, CancellationToken ct)  // text paragraphs + images, best effort
    public sealed class CombineItem { public string Path; public string Password; public int[] Pages; } // PDFs and images
    public enum ImageExportFormat { Png, Jpeg, Tiff }
    public sealed class PageDifference { public int PageA = -1; public int PageB = -1; public string Summary; public RectangleF[] RectsA; public RectangleF[] RectsB; }

    public static class PageRange
    {
        /// <summary>Parses "1-3, 5, 8-" (1 based, "all", "odd", "even") to zero-based indices in the order typed. Throws FormatException with a user-readable message.</summary>
        public static int[] Parse(string text, int pageCount)
        {
            text = (text ?? "").Trim().ToLowerInvariant();
            var result = new List<int>();
            if (text.Length == 0 || text == "all" || text == "odd" || text == "even")
            {
                for (int i = 0; i < pageCount; i++)
                    if (text == "odd" ? i % 2 == 0 : text != "even" || i % 2 == 1) result.Add(i);
                return result.ToArray();
            }
            foreach (var raw in text.Split(',', ';'))
            {
                var part = raw.Trim();
                if (part.Length == 0) continue;
                int dash = part.IndexOf('-');
                int from, to;
                if (dash < 0) { from = to = Number(part, part); }
                else
                {
                    var a = part.Substring(0, dash).Trim(); var b = part.Substring(dash + 1).Trim();
                    if (a.Length == 0 && b.Length == 0) throw new FormatException("\"" + part + "\" is not a page range.");
                    from = a.Length == 0 ? 1 : Number(a, part); to = b.Length == 0 ? pageCount : Number(b, part);
                }
                if (from < 1 || to < 1 || from > pageCount || to > pageCount)
                    throw new FormatException("\"" + part + "\" is outside this document (1-" + pageCount + ").");
                for (int p = from; ; p += from <= to ? 1 : -1) { result.Add(p - 1); if (p == to) break; }
            }
            if (result.Count == 0) throw new FormatException("Enter at least one page.");
            return result.ToArray();
        }
        private static int Number(string s, string part)
        {
            if (!int.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n))
                throw new FormatException("\"" + part + "\" is not a page range.");
            return n;
        }
    }
}
