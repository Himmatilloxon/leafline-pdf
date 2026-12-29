using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Leafline.Core;
using Leafline.Core.Cos;
using Xunit;

namespace Leafline.Tests
{
    /// <summary>Generates the synthetic corpus once per version of the script and gives every test its own work folder.</summary>
    public static class Corpus
    {
        private static readonly Lazy<string> Lazy = new Lazy<string>(Generate);
        public static string Dir => Lazy.Value;
        public static string File(string name) => Path.Combine(Dir, name);
        public static string Python => Environment.GetEnvironmentVariable("PYTHON") ?? "python";

        private static string Generate()
        {
            var root = AppDomain.CurrentDomain.BaseDirectory;
            string script;
            while (!System.IO.File.Exists(script = Path.Combine(root, "tests", "corpus", "make_corpus.py"))) root = Path.GetDirectoryName(root) ?? throw new FileNotFoundException("make_corpus.py");
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(System.IO.File.ReadAllBytes(script)), 0, 6).Replace("-", "");
            var dir = Path.Combine(Path.GetTempPath(), "LeaflineTests", "corpus-" + hash);
            using (var m = new Mutex(false, "LeaflineCorpus" + hash))
            {
                try { if (!m.WaitOne(TimeoutMs * 2)) throw new TimeoutException("another test run is still making the corpus"); } catch (AbandonedMutexException) { }
                try { if (!System.IO.File.Exists(Path.Combine(dir, "manifest.json"))) Run(script, "\"" + dir + "\""); }
                finally { m.ReleaseMutex(); }
            }
            return dir;
        }

        private const int TimeoutMs = 120000;
        public static string Run(string script, string args)
        {
            var p = new ProcessStartInfo(Python, "-X utf8 \"" + script + "\" " + args)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var x = Process.Start(p))
            {
                // Own threads: with many tests at once the thread pool may have none free for a long time.
                string o = "", err = ""; var t1 = new Thread(() => o = x.StandardOutput.ReadToEnd()) { IsBackground = true }; var t2 = new Thread(() => err = x.StandardError.ReadToEnd()) { IsBackground = true }; t1.Start(); t2.Start();
                // A stuck helper must fail its test and not hold up the whole run.
                if (!x.WaitForExit(TimeoutMs)) { try { x.Kill(); } catch (InvalidOperationException) { } throw new TimeoutException("python did not finish within " + TimeoutMs / 1000 + " s: " + script); }
                if (!t1.Join(30000) || !t2.Join(30000)) throw new TimeoutException("python left its output open: " + script);
                if (x.ExitCode != 0) throw new Exception("python failed: " + err);
                return o;
            }
        }

        private static readonly Lazy<Dictionary<string, object>> ManifestLazy = new Lazy<Dictionary<string, object>>(() =>
            (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(System.IO.File.ReadAllText(File("manifest.json"), Encoding.UTF8))["files"]);
        public static Dictionary<string, object> Facts(string name) => (Dictionary<string, object>)ManifestLazy.Value[name];
    }

    /// <summary>Tests that measure time or memory run alone, after all others.</summary>
    [Xunit.CollectionDefinition("alone", DisableParallelization = true)] public class Alone { }

    public sealed class Work : IDisposable
    {
        public readonly string Dir = Path.Combine(Path.GetTempPath(), "LeaflineTests", "w-" + Guid.NewGuid().ToString("N").Substring(0, 10));
        public Work() { Directory.CreateDirectory(Dir); }
        public string this[string name] => Path.Combine(Dir, name);
        public string Copy(string corpusName) { var p = this[corpusName]; System.IO.File.Copy(Corpus.File(corpusName), p, true); return p; }
        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    internal static class Util
    {
        public static Bitmap Page(this IPdfDocument d, int page, float scale = 1, RenderFlags f = RenderFlags.Default, int rot = 0)
        {
            var s = d.GetPageSize(page);
            var r = rot % 180 == 0 ? s : new SizeF(s.Height, s.Width);
            return d.Render(page, scale, new Rectangle(0, 0, (int)Math.Round(r.Width * scale), (int)Math.Round(r.Height * scale)), rot, f, CancellationToken.None);
        }
        public static bool IsNear(this Color c, Color o, int tol = 30) => Math.Abs(c.R - o.R) <= tol && Math.Abs(c.G - o.G) <= tol && Math.Abs(c.B - o.B) <= tol;
        public static void Near(RectangleF want, RectangleF got, float tol = .5f)
        {
            Assert.True(Math.Abs(want.Left - got.Left) <= tol && Math.Abs(want.Top - got.Top) <= tol && Math.Abs(want.Right - got.Right) <= tol && Math.Abs(want.Bottom - got.Bottom) <= tol, want + " <> " + got);
        }
        /// <summary>Share of pixels that differ clearly.</summary>
        public static double Diff(Bitmap a, Bitmap b)
        {
            Assert.Equal(a.Size, b.Size);
            int n = 0; Color[] pa = Pixels(a), pb = Pixels(b);
            for (int i = 0; i < pa.Length; i++) if (!pa[i].IsNear(pb[i], 40)) n++;
            return n / (double)(a.Width * a.Height);
        }
        public static Color[] Pixels(Bitmap b)
        {
            var d = b.LockBits(new Rectangle(Point.Empty, b.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var v = new int[b.Width * b.Height];
            System.Runtime.InteropServices.Marshal.Copy(d.Scan0, v, 0, v.Length); b.UnlockBits(d);
            return Array.ConvertAll(v, Color.FromArgb);
        }
        public static int Count(Bitmap b, Rectangle r, Func<Color, bool> f)
        {
            int n = 0; r.Intersect(new Rectangle(Point.Empty, b.Size));
            var p = Pixels(b);
            for (int y = r.Top; y < r.Bottom; y++) for (int x = r.Left; x < r.Right; x++) if (f(p[y * b.Width + x])) n++;
            return n;
        }

        /// <summary>Independent of the engine's save code: every string and decoded stream reachable or not, as one searchable blob.</summary>
        public static string Dump(string file, string password = "")
        {
            var script = Path.Combine(Path.GetTempPath(), "LeaflineTests", "dump.py");
            lock (typeof(Util)) if (!System.IO.File.Exists(script)) System.IO.File.WriteAllText(script, @"
import sys, pymupdf
d = pymupdf.open(sys.argv[1])
if d.needs_pass: assert d.authenticate(sys.argv[2])
out = []
for x in range(1, d.xref_length()):
    try: out.append(d.xref_object(x, compressed=True))
    except Exception: continue
    if d.xref_is_stream(x):
        try: out.append((d.xref_stream(x) or b'').decode('latin-1'))
        except Exception as e: out.append('BADSTREAM %d' % x)
sys.stdout.write('\n'.join(out))
");
            return Corpus.Run(script, "\"" + file + "\" \"" + password + "\"");
        }
        /// <summary>Runs a Python snippet; f is the file, extra arguments follow in sys.argv[2:].</summary>
        public static string Py(string code, string file, string args = "")
        {
            var script = Path.Combine(Path.GetTempPath(), "LeaflineTests", "s-" + Guid.NewGuid().ToString("N") + ".py");
            System.IO.File.WriteAllText(script, "import sys, pymupdf\nf = sys.argv[1]\n" + code);
            try { return Corpus.Run(script, "\"" + file + "\" " + args).Replace("\r", "").Trim(); } finally { System.IO.File.Delete(script); }
        }
        public static CosDocument Cos(string file, string password = null) => CosDocument.Open(ByteStore.OpenFile(file), password);
    }
}
