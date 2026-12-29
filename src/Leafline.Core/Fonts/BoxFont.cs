using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Leafline.Core
{
    /// <summary>A minimal TrueType font for invisible text: glyph 1 is a plain box, half an em wide, and stands for every character.
    /// Without a glyph that has an outline, readers see text without an area and may skip it or fail to highlight it.</summary>
    internal static class BoxFont
    {
        public const int Width = 500, Ascent = 800, Descent = -200;

        public static byte[] Program()
        {
            var glyph = Be(w => { w(2, 1); w(2, 0); w(2, Descent); w(2, Width); w(2, Ascent); w(2, 3); w(2, 0); // one contour, bounds, last point, no instructions
                foreach (var f in new[] { 1, 1, 1, 1 }) w(1, f);
                foreach (var x in new[] { 0, 0, Width, 0 }) w(2, x);
                foreach (var y in new[] { Descent, Ascent - Descent, 0, Descent - Ascent }) w(2, y); });
            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["cmap"] = Be(w => { w(2, 0); w(2, 1); w(2, 3); w(2, 1); w(4, 12); w(2, 4); w(2, 24); w(2, 0); w(2, 2); w(2, 2); w(2, 0); w(2, 0); w(2, 0xFFFF); w(2, 0); w(2, 0xFFFF); w(2, 1); w(2, 0); }),
                ["glyf"] = glyph,
                ["head"] = Be(w => { w(4, 0x10000); w(4, 0x10000); w(4, 0); w(4, 0x5F0F3CF5); w(2, 0); w(2, 1000); w(4, 0); w(4, 0); w(4, 0); w(4, 0); w(2, 0); w(2, Descent); w(2, Width); w(2, Ascent); w(2, 0); w(2, 8); w(2, 2); w(2, 1); w(2, 0); }),
                ["hhea"] = Be(w => { w(4, 0x10000); w(2, Ascent); w(2, Descent); w(2, 0); w(2, Width); w(2, 0); w(2, 0); w(2, Width); w(2, 1); for (int i = 0; i < 7; i++) w(2, 0); w(2, 1); }),
                ["hmtx"] = Be(w => { w(2, Width); w(2, 0); w(2, 0); }),
                ["loca"] = Be(w => { w(4, 0); w(4, 0); w(4, glyph.Length); }),
                ["maxp"] = Be(w => { w(4, 0x10000); w(2, 2); w(2, 4); w(2, 1); w(2, 0); w(2, 0); w(2, 2); for (int i = 0; i < 8; i++) w(2, 0); }),
                ["post"] = Be(w => { w(4, 0x30000); for (int i = 0; i < 7; i++) w(4, 0); }),
            };
            int offset = 12 + 16 * tables.Count, head = 0; var dir = new MemoryStream(); var body = new MemoryStream();
            var top = Be(w => { w(4, 0x10000); w(2, tables.Count); w(2, 128); w(2, 3); w(2, tables.Count * 16 - 128); }); dir.Write(top, 0, top.Length);
            foreach (var t in tables)
            {
                if (t.Key == "head") head = offset; var data = t.Value.Concat(new byte[(4 - t.Value.Length % 4) % 4]).ToArray();
                var entry = Be(w => { foreach (var c in t.Key) w(1, c); w(4, Sum(data)); w(4, offset); w(4, t.Value.Length); }); dir.Write(entry, 0, 16);
                body.Write(data, 0, data.Length); offset += data.Length;
            }
            var file = dir.ToArray().Concat(body.ToArray()).ToArray(); var adjust = Be(w => w(4, unchecked(0xB1B0AFBA - Sum(file)))); Array.Copy(adjust, 0, file, head + 8, 4);
            return file;
        }

        /// <summary>CIDToGIDMap that sends every code to the box.</summary>
        public static byte[] AllToBox() { var m = new byte[131072]; for (int i = 1; i < m.Length; i += 2) m[i] = 1; return m; }

        private static uint Sum(byte[] b) { uint s = 0; for (int i = 0; i < b.Length; i += 4) s = unchecked(s + ((uint)b[i] << 24 | (uint)b[i + 1] << 16 | (uint)b[i + 2] << 8 | b[i + 3])); return s; }
        private static byte[] Be(Action<Action<int, long>> write)
        {
            var m = new MemoryStream(); write((n, v) => { for (int i = n - 1; i >= 0; i--) m.WriteByte((byte)(v >> (8 * i))); }); return m.ToArray();
        }
    }
}
