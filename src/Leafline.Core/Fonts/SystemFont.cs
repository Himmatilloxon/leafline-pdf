using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Leafline.Core.Fonts
{
    /// <summary>An installed TrueType font read table by table through GDI. Immutable once loaded; guarded by the static lock.</summary>
    internal sealed class SystemFont
    {
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clip, uint quality, uint pitch, string face);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] private static extern uint GetFontData(IntPtr dc, uint table, uint offset, byte[] buf, uint len);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int GetTextFaceW(IntPtr dc, int n, StringBuilder name);

        public string Family; public bool Bold, Italic;
        public int UnitsPerEm, GlyphCount, Ascent, Descent, CapHeight; public short[] BBox = new short[4]; public double ItalicAngle;
        private ushort[] _advance;                       // per glyph
        private Dictionary<int, ushort> _cmap;

        private static readonly object Sync = new object();
        private static readonly Dictionary<string, SystemFont> Cache = new Dictionary<string, SystemFont>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Null when the family is not installed, may not be embedded, or is not a TrueType font.</summary>
        public static SystemFont Get(string family, bool bold, bool italic)
        {
            if (string.IsNullOrEmpty(family) || family.Length > 31) return null;
            lock (Sync)
            {
                var key = family + (bold ? "|b" : "|") + (italic ? "i" : "");
                if (Cache.TryGetValue(key, out var f)) return f;
                if (Cache.Count > 40) Cache.Clear();
                try { f = Load(family, bold, italic); } catch (Exception e) when (e is IndexOutOfRangeException || e is ArgumentException || e is OverflowException) { f = null; }
                return Cache[key] = f;
            }
        }

        private static T WithDc<T>(string family, bool bold, bool italic, Func<IntPtr, T> f)
        {
            // OUT_TT_ONLY_PRECIS = 7, DEFAULT_CHARSET = 1
            var dc = CreateCompatibleDC(IntPtr.Zero);
            var font = CreateFontW(-1000, 0, 0, 0, bold ? 700 : 400, italic ? 1u : 0, 0, 0, 1, 7, 0, 0, 0, family);
            var old = SelectObject(dc, font);
            try { return f(dc); }
            finally { SelectObject(dc, old); DeleteObject(font); DeleteDC(dc); }
        }

        private static byte[] Table(IntPtr dc, string tag)
        {
            uint t = (uint)(tag[0] | tag[1] << 8 | tag[2] << 16 | tag[3] << 24);
            uint n = GetFontData(dc, t, 0, null, 0);
            if (n == 0xFFFFFFFF || n > 200000000) return null;
            var b = new byte[n];
            return GetFontData(dc, t, 0, b, n) == n ? b : null;
        }
        private static int U16(byte[] b, int i) => b[i] << 8 | b[i + 1];
        private static int S16(byte[] b, int i) => (short)(b[i] << 8 | b[i + 1]);
        private static long U32(byte[] b, int i) => (long)b[i] << 24 | (long)b[i + 1] << 16 | (long)b[i + 2] << 8 | b[i + 3];

        private static SystemFont Load(string family, bool bold, bool italic) => WithDc(family, bold, italic, dc =>
        {
            var name = new StringBuilder(64);
            GetTextFaceW(dc, 64, name);
            if (!string.Equals(name.ToString(), family, StringComparison.OrdinalIgnoreCase)) return null;
            var head = Table(dc, "head"); var hhea = Table(dc, "hhea"); var maxp = Table(dc, "maxp"); var hmtx = Table(dc, "hmtx"); var cmap = Table(dc, "cmap"); var os2 = Table(dc, "OS/2");
            if (head == null || hhea == null || maxp == null || hmtx == null || cmap == null || Table(dc, "loca") == null) return null;
            if (os2 != null && (U16(os2, 8) & 0x000E) == 2) return null;       // the licence forbids embedding
            var f = new SystemFont
            {
                Family = family, Bold = bold, Italic = italic, UnitsPerEm = Math.Max(1, U16(head, 18)), GlyphCount = U16(maxp, 4), Ascent = S16(hhea, 4), Descent = S16(hhea, 6)
            };
            for (int i = 0; i < 4; i++) f.BBox[i] = (short)S16(head, 36 + 2 * i);
            f.CapHeight = os2 != null && os2.Length >= 90 && U16(os2, 0) >= 2 ? S16(os2, 88) : f.Ascent * 7 / 10;
            var post = Table(dc, "post"); if (post != null && post.Length >= 8) f.ItalicAngle = (int)U32(post, 4) / 65536.0;
            int n = Math.Max(1, U16(hhea, 34));
            f._advance = new ushort[f.GlyphCount];
            for (int g = 0; g < f.GlyphCount; g++) { int k = Math.Min(g, n - 1) * 4; if (k + 1 < hmtx.Length) f._advance[g] = (ushort)U16(hmtx, k); }
            f._cmap = ReadCmap(cmap);
            return f._cmap.Count == 0 ? null : f;
        });

        private static Dictionary<int, ushort> ReadCmap(byte[] c)
        {
            var map = new Dictionary<int, ushort>(); int best = -1, score = -1;
            for (int i = 0; i < U16(c, 2); i++)
            {
                int p = U16(c, 4 + i * 8), e = U16(c, 6 + i * 8); int at = (int)U32(c, 8 + i * 8), fmt = U16(c, at);
                int s = fmt == 12 && (p == 3 && e == 10 || p == 0) ? 4 : fmt == 4 && p == 3 && e == 1 ? 3 : fmt == 4 && p == 0 ? 2 : fmt == 4 && p == 3 && e == 0 ? 1 : -1;
                if (s > score) { score = s; best = at; }
            }
            if (best < 0) return map;
            if (score == 4)
            {
                long groups = U32(c, best + 12);
                for (int i = 0; i < groups; i++)
                {
                    int a = best + 16 + i * 12; long s = U32(c, a), e = U32(c, a + 4), g = U32(c, a + 8);
                    for (long u = s; u <= e && u <= 0x10FFFF; u++) map[(int)u] = (ushort)(g + u - s);
                }
                return map;
            }
            int seg = U16(c, best + 6) / 2, ends = best + 14, starts = ends + seg * 2 + 2, deltas = starts + seg * 2, ranges = deltas + seg * 2;
            for (int i = 0; i < seg; i++)
            {
                int s = U16(c, starts + 2 * i), e = U16(c, ends + 2 * i), d = U16(c, deltas + 2 * i), r = U16(c, ranges + 2 * i);
                for (int u = s; u <= e && u < 0xFFFF; u++)
                {
                    int g;
                    if (r == 0) g = u + d & 0xFFFF;
                    else { int at = ranges + 2 * i + r + 2 * (u - s); if (at + 1 >= c.Length) continue; g = U16(c, at); if (g != 0) g = g + d & 0xFFFF; }
                    if (g == 0) continue;
                    map[u] = (ushort)g;
                    if (score == 1 && u >= 0xF000 && u < 0xF100) map[u - 0xF000] = (ushort)g;
                }
            }
            return map;
        }

        public int Glyph(int codePoint) => _cmap.TryGetValue(codePoint, out var g) && g < GlyphCount ? g : 0;
        /// <summary>Advance in 1/1000 em.</summary>
        public double Width(int glyph) => glyph < _advance.Length ? System.Math.Round(_advance[glyph] * 1000.0 / UnitsPerEm) : 0;    // whole numbers: some viewers ignore fractions

        /// <summary>Font program containing only the given glyphs, with glyph numbers unchanged.</summary>
        public byte[] Subset(ICollection<int> glyphs) => WithDc(Family, Bold, Italic, dc =>
        {
            byte[] glyf = Table(dc, "glyf") ?? new byte[0], loca = Table(dc, "loca"), head = (byte[])Table(dc, "head").Clone(), hmtx = (byte[])Table(dc, "hmtx").Clone(), hhea = Table(dc, "hhea");
            bool longLoca = U16(head, 50) == 1;
            long At(int g) { int i = longLoca ? g * 4 : g * 2; return i + (longLoca ? 3 : 1) >= loca.Length ? glyf.Length : longLoca ? U32(loca, i) : U16(loca, i) * 2L; }
            var keep = new SortedSet<int>(glyphs) { 0 }; var todo = new Queue<int>(keep);
            while (todo.Count > 0)
            {
                int g = todo.Dequeue(); long s = At(g), e = Math.Min(At(g + 1), glyf.Length);
                if (e - s < 12 || S16(glyf, (int)s) >= 0) continue;
                int p = (int)s + 10;
                while (p + 4 <= e)
                {
                    int flags = U16(glyf, p), part = U16(glyf, p + 2);
                    if (part < GlyphCount && keep.Add(part)) todo.Enqueue(part);
                    p += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
                    if ((flags & 0x20) == 0) break;
                }
            }
            var ng = new MemoryStream(); var nl = new byte[(GlyphCount + 1) * 4];
            void Put(byte[] b, int i, long v) { b[i] = (byte)(v >> 24); b[i + 1] = (byte)(v >> 16); b[i + 2] = (byte)(v >> 8); b[i + 3] = (byte)v; }
            for (int g = 0; g < GlyphCount; g++)
            {
                Put(nl, g * 4, ng.Length);
                if (!keep.Contains(g)) continue;
                long s = At(g), e = Math.Min(At(g + 1), glyf.Length);
                if (e > s) { ng.Write(glyf, (int)s, (int)(e - s)); while (ng.Length % 4 != 0) ng.WriteByte(0); }
            }
            Put(nl, GlyphCount * 4, ng.Length);
            head[50] = 0; head[51] = 1; Put(head, 8, 0);
            int nh = U16(hhea, 34);
            for (int g = 0; g < nh; g++) if (!keep.Contains(g) && g * 4 + 3 < hmtx.Length && g != nh - 1) hmtx[g * 4] = hmtx[g * 4 + 1] = hmtx[g * 4 + 2] = hmtx[g * 4 + 3] = 0;

            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            { ["glyf"] = ng.ToArray(), ["head"] = head, ["hhea"] = hhea, ["hmtx"] = hmtx, ["loca"] = nl, ["maxp"] = Table(dc, "maxp") };
            foreach (var t in new[] { "cvt ", "fpgm", "prep" }) { var b = Table(dc, t); if (b != null) tables[t] = b; }
            int count = tables.Count, sel = (int)Math.Floor(Math.Log(count, 2)), range = 16 << sel, off = 12 + 16 * count;
            var o = new MemoryStream();
            void W32(long v) { for (int s = 24; s >= 0; s -= 8) o.WriteByte((byte)(v >> s)); }
            void W16(int v) { o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v); }
            W32(0x00010000); W16(count); W16(range); W16(sel); W16(count * 16 - range);
            foreach (var t in tables)
            {
                uint sum = 0;
                for (int i = 0; i < t.Value.Length; i++) sum += (uint)t.Value[i] << (24 - 8 * (i & 3));
                foreach (var c in t.Key) o.WriteByte((byte)c);
                W32(sum); W32(off); W32(t.Value.Length);
                off += (t.Value.Length + 3) & ~3;
            }
            foreach (var t in tables) { o.Write(t.Value, 0, t.Value.Length); while (o.Length % 4 != 0) o.WriteByte(0); }
            var file = o.ToArray(); uint all = 0;
            for (int i = 0; i < file.Length; i++) all += (uint)file[i] << (24 - 8 * (i & 3));
            int h = 12 + 16 * tables.Keys.ToList().IndexOf("head");
            Put(file, (int)U32(file, h + 8) + 8, unchecked(0xB1B0AFBA - all));
            return file;
        });
    }
}
