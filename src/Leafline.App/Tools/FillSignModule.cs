using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;
using Leafline.App.Dialogs;
using Leafline.Core;

namespace Leafline.App.Tools
{
    public sealed class FillSignModule : IFeatureModule
    {
        private const string M = "Sign", F = "Sign/Form"; private const PdfPermissions P = PdfPermissions.FillForms;
        public IEnumerable<AppCommand> GetCommands()
        {
            yield return CommentModule.Tool("sign.text", "Add &Text", M, 100, "addtext", h => new TextTool(TextTool.Mode.Typed), P, "sign");
            yield return CommentModule.Tool("sign.check", "&Check Mark", M, 101, "check", h => Mark(h, "Check mark", new SizeF(12, 11), new[] { new PointF(0.5f, 6), new PointF(4, 10), new PointF(11.5f, 1) }), P, "sign");
            yield return CommentModule.Tool("sign.cross", "C&ross", M, 102, "cross", h => Mark(h, "Cross", new SizeF(10, 10), new[] { new PointF(1, 1), new PointF(9, 9) }, new[] { new PointF(9, 1), new PointF(1, 9) }), P, "sign");
            yield return CommentModule.Tool("sign.dot", "&Dot", M, 103, "dot", h =>
            {
                var s = ToolStyle.Load(h.Settings, "style.mark"); return new PlaceTool("Dot", new PdfAnnotation { Kind = AnnotationKind.Ellipse, Color = s.Color, FillColor = s.Color, BorderWidth = 0, Bounds = new RectangleF(0, 0, 7, 7) }, new SizeF(7, 7));
            }, P, "sign");
            yield return CommentModule.Tool("sign.date", "D&ate", M, 104, "date", h => new TextTool(TextTool.Mode.Typed, DateTime.Now.ToString("d")), P, "sign");
            yield return CommentModule.Tool("sign.signature", "&Signature…", M, 200, "signature", h => SignatureStore.Pick(h, false), P, "sign");
            yield return CommentModule.Tool("sign.initials", "&Initials…", M, 201, "initials", h => SignatureStore.Pick(h, true), P, "sign");
            yield return Kit.Cmd("sign.flatten", "Make Marks Part of the Page…", M, 300, "flatten", h =>
            {
                if (Kit.Confirm(h, "Make marks permanent", "Everything you added – text, marks, signature pictures and all other comments – becomes part of the page and can no longer be moved or removed. Continue?")) h.Document.Annotations.FlattenAll();
            }, PdfPermissions.Annotate | PdfPermissions.Modify);
            bool Form(IAppHost h) => h.Document?.Forms.HasForm == true;
            yield return Kit.Cmd("form.reset", "&Reset Form…", F, 100, "reset", h => { if (Kit.Confirm(h, "Reset form", "All fields go back to their original values. Continue?")) h.Document.Forms.Reset(); }, P, enabled: Form);
            yield return Kit.Cmd("form.import", "&Import Form Data…", F, 200, "import", h => { var f = Kit.AskOpen(h, "Import form data", "Form data (*.fdf)|*.fdf"); if (f != null) h.Document.Forms.ImportData(f[0]); }, P, enabled: Form);
            yield return Kit.Cmd("form.export", "&Export Form Data…", F, 201, "export", h => { var f = Kit.AskSave(h, "Export form data", "Form data (*.fdf)|*.fdf|Table (*.csv)|*.csv", Kit.BaseName(h.Document) + ".fdf"); if (f != null) { h.Document.Forms.ExportData(f); h.SetStatus("Form data saved to " + Path.GetFileName(f)); } }, enabled: Form);
            yield return Kit.Cmd("form.flatten", "&Flatten Form…", F, 300, "flatten", h => { if (Kit.Confirm(h, "Flatten form", "The field values become normal page content and the form can no longer be filled in. Continue?")) h.Document.Forms.Flatten(); }, P | PdfPermissions.Modify, enabled: Form);
        }
        private static IViewerTool Mark(IAppHost h, string name, SizeF size, params PointF[][] strokes)
        {
            var s = ToolStyle.Load(h.Settings, "style.mark"); return new PlaceTool(name, new PdfAnnotation { Kind = AnnotationKind.Ink, Color = s.Color, BorderWidth = s.Width, Strokes = strokes.ToList(), Bounds = new RectangleF(PointF.Empty, size) }, size);
        }
    }

    /// <summary>A visual signature: either strokes (kept as vectors) or a picture with a transparent background.</summary>
    internal sealed class SignatureData
    {
        public Bitmap Image; public List<PointF[]> Strokes; public SizeF Size; public Color Color = Color.FromArgb(16, 32, 96); public float Width = 2f;

        public byte[] ToBytes()
        {
            using (var ms = new MemoryStream()) using (var w = new BinaryWriter(ms))
            {
                w.Write((byte)1); w.Write(Image != null); w.Write(Size.Width); w.Write(Size.Height); w.Write(Color.ToArgb()); w.Write(Width);
                if (Image != null) { using (var p = new MemoryStream()) { Image.Save(p, System.Drawing.Imaging.ImageFormat.Png); w.Write((int)p.Length); w.Write(p.ToArray()); } }
                else { w.Write(Strokes.Count); foreach (var s in Strokes) { w.Write(s.Length); foreach (var p in s) { w.Write(p.X); w.Write(p.Y); } } }
                w.Flush(); return ms.ToArray();
            }
        }
        public static SignatureData FromBytes(byte[] b)
        {
            using (var r = new BinaryReader(new MemoryStream(b)))
            {
                if (r.ReadByte() != 1) throw new InvalidDataException(); bool img = r.ReadBoolean(); var d = new SignatureData { Size = new SizeF(r.ReadSingle(), r.ReadSingle()), Color = Color.FromArgb(r.ReadInt32()), Width = r.ReadSingle() };
                if (img) { using (var i = System.Drawing.Image.FromStream(new MemoryStream(r.ReadBytes(r.ReadInt32())))) d.Image = new Bitmap(i); }
                else { int n = r.ReadInt32(); d.Strokes = new List<PointF[]>(); for (int i = 0; i < n; i++) { var s = new PointF[r.ReadInt32()]; for (int k = 0; k < s.Length; k++) s[k] = new PointF(r.ReadSingle(), r.ReadSingle()); d.Strokes.Add(s); } }
                return d;
            }
        }
        public void Draw(Graphics g, RectangleF box)
        {
            float k = Math.Min(box.Width / Size.Width, box.Height / Size.Height); var o = new PointF(box.X + (box.Width - Size.Width * k) / 2, box.Y + (box.Height - Size.Height * k) / 2);
            if (Image != null) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(Image, o.X, o.Y, Size.Width * k, Size.Height * k); return; }
            var a = new PdfAnnotation { Kind = AnnotationKind.Ink, Strokes = Strokes, Color = Color, BorderWidth = Width, Bounds = new RectangleF(PointF.Empty, Size) }; Ghost.Draw(g, a, r => new RectangleF(o.X + r.X * k, o.Y + r.Y * k, r.Width * k, r.Height * k));
        }
        public IViewerTool ToTool(bool initials)
        {
            float h = initials ? 24 : 40, k = Math.Min(h / Size.Height, 220 / Size.Width); var size = new SizeF(Size.Width * k, Size.Height * k); PdfAnnotation a; string name = initials ? "Initials" : "Signature";
            if (Image != null) a = new PdfAnnotation { Kind = AnnotationKind.Stamp, Image = Image, Bounds = new RectangleF(PointF.Empty, size) };
            else a = Geo.Remap(new PdfAnnotation { Kind = AnnotationKind.Ink, Strokes = Strokes, Color = Color, BorderWidth = Math.Max(0.6f, Width * k), Bounds = new RectangleF(PointF.Empty, Size) }, new RectangleF(PointF.Empty, Size), new RectangleF(PointF.Empty, size));
            return new PlaceTool(name, a, size);
        }
    }

    /// <summary>Saved signatures: one file each, encrypted for the current Windows user with DPAPI. Nothing leaves this PC.</summary>
    internal static class SignatureStore
    {
        private static readonly byte[] Entropy = System.Text.Encoding.ASCII.GetBytes("Leafline.Signature.v1");
        internal static string Folder = Path.Combine(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LEAFLINE_DATA")) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leafline PDF") : FileSettings.Folder, "signatures");
        public static List<KeyValuePair<string, SignatureData>> Load(bool initials)
        {
            var r = new List<KeyValuePair<string, SignatureData>>(); if (!Directory.Exists(Folder)) return r;
            foreach (var f in Directory.GetFiles(Folder, (initials ? "i-" : "s-") + "*.dat").OrderByDescending(File.GetLastWriteTimeUtc))
                try { r.Add(new KeyValuePair<string, SignatureData>(f, SignatureData.FromBytes(ProtectedData.Unprotect(File.ReadAllBytes(f), Entropy, DataProtectionScope.CurrentUser)))); }
                catch (Exception e) when (e is CryptographicException || e is IOException || e is ArgumentException || e is UnauthorizedAccessException) { /* made by another user or damaged: not listed */ }
            return r;
        }
        public static void Save(SignatureData d, bool initials)
        {
            Directory.CreateDirectory(Folder); File.WriteAllBytes(Path.Combine(Folder, (initials ? "i-" : "s-") + Guid.NewGuid().ToString("N") + ".dat"), ProtectedData.Protect(d.ToBytes(), Entropy, DataProtectionScope.CurrentUser));
        }
        public static void Remove(string file) => File.Delete(file);
        public static IViewerTool Pick(IAppHost h, bool initials) { using (var d = new SignatureDialog(h, initials)) { if (!d.Run()) return null; var s = d.Result(); if (d.SaveIt) Save(s, initials); return s.ToTool(initials); } }
    }
}
