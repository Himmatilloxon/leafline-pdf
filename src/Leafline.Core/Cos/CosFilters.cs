using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Leafline.Core.Cos
{
    internal static class CosFilters
    {
        private const int MaxOutput = 768 << 20;   // guards against decompression bombs

        public static byte[] Deflate(byte[] data)
        {
            var ms = new MemoryStream();
            ms.WriteByte(0x78); ms.WriteByte(0x9C);
            using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true)) d.Write(data, 0, data.Length);
            uint a = 1, b = 0;
            for (int i = 0; i < data.Length;)
            {
                int n = Math.Min(3800, data.Length - i);
                while (n-- > 0) { a += data[i++]; b += a; }
                a %= 65521; b %= 65521;
            }
            ms.WriteByte((byte)(b >> 8)); ms.WriteByte((byte)b); ms.WriteByte((byte)(a >> 8)); ms.WriteByte((byte)a);
            return ms.ToArray();
        }

        public static byte[] Inflate(byte[] data)
        {
            int skip = data.Length >= 2 && (data[0] & 15) == 8 && ((data[0] << 8) + data[1]) % 31 == 0 ? 2 : 0;
            var r = TryInflate(data, skip);
            if (r.Length == 0 && data.Length > 2) { var alt = TryInflate(data, 2 - skip); if (alt.Length > 0) return alt; }
            return r;
        }
        private static byte[] TryInflate(byte[] data, int skip)
        {
            var o = new MemoryStream((int)Math.Min(1 << 24, data.Length * 3L + 64));
            var buf = new byte[32768];
            try
            {
                using (var d = new DeflateStream(new MemoryStream(data, skip, Math.Max(0, data.Length - skip)), CompressionMode.Decompress))
                {
                    int n;
                    while ((n = d.Read(buf, 0, buf.Length)) > 0)
                    {
                        o.Write(buf, 0, n);
                        if (o.Length > MaxOutput) throw new PdfException("A stream in this document is too large.");
                    }
                }
            }
            catch (InvalidDataException) { }   // damaged tail: keep what was readable
            return o.ToArray();
        }

        /// <summary>Applies one filter. Returns null when the filter is an image codec or unknown.</summary>
        public static byte[] Decode(string filter, byte[] data, Func<string, int, int> parm)
        {
            switch (filter)
            {
                case "FlateDecode": case "Fl": return Predict(Inflate(data), parm);
                case "LZWDecode": case "LZW": return Predict(Lzw(data, parm("EarlyChange", 1)), parm);
                case "ASCIIHexDecode": case "AHx": return AsciiHex(data);
                case "ASCII85Decode": case "A85": return Ascii85(data);
                case "RunLengthDecode": case "RL": return RunLength(data);
                case "Crypt": return data;
                default: return null;
            }
        }

        private static byte[] Predict(byte[] d, Func<string, int, int> parm)
        {
            int p = parm("Predictor", 1);
            if (p <= 1) return d;
            int colors = Math.Max(1, Math.Min(64, parm("Colors", 1))), bpc = Math.Max(1, Math.Min(16, parm("BitsPerComponent", 8)));
            int cols = Math.Max(1, Math.Min(1 << 26, parm("Columns", 1)));
            int bpp = Math.Max(1, colors * bpc / 8);
            long rowL = ((long)colors * bpc * cols + 7) / 8;
            if (rowL > int.MaxValue / 2) return d;
            int row = (int)rowL;
            if (p == 2)
            {
                if (bpc == 8)
                    for (int y = 0; y < d.Length; y += row)
                        for (int x = bpp; x < row && y + x < d.Length; x++) d[y + x] += d[y + x - bpp];
                else if (bpc == 16)
                    for (int y = 0; y < d.Length; y += row)
                        for (int x = bpp; x + 1 < row && y + x + 1 < d.Length; x += 2)
                        {
                            int v = (d[y + x] << 8) + d[y + x + 1] + (d[y + x - bpp] << 8) + d[y + x + 1 - bpp];
                            d[y + x] = (byte)(v >> 8); d[y + x + 1] = (byte)v;
                        }
                return d;
            }
            int rows = (d.Length + row) / (row + 1);
            var o = new byte[(long)rows * row];
            int produced = 0;
            for (int y = 0; y < rows; y++)
            {
                int s = y * (row + 1), t = d[s], n = Math.Min(row, d.Length - s - 1), at = y * row, up = at - row;
                for (int x = 0; x < n; x++)
                {
                    int a = x >= bpp ? o[at + x - bpp] : 0, b = y > 0 ? o[up + x] : 0, c = x >= bpp && y > 0 ? o[up + x - bpp] : 0, v = d[s + 1 + x];
                    switch (t)
                    {
                        case 1: v += a; break;
                        case 2: v += b; break;
                        case 3: v += (a + b) / 2; break;
                        case 4: int e = a + b - c, pa = Math.Abs(e - a), pb = Math.Abs(e - b), pc = Math.Abs(e - c); v += pa <= pb && pa <= pc ? a : pb <= pc ? b : c; break;
                    }
                    o[at + x] = (byte)v;
                }
                produced += n;
            }
            if (produced < o.Length) Array.Resize(ref o, Math.Max(0, produced));
            return o;
        }

        private static byte[] AsciiHex(byte[] d)
        {
            var o = new List<byte>(d.Length / 2); int hi = -1;
            foreach (var c in d)
            {
                if (c == '>') break;
                int h = c >= '0' && c <= '9' ? c - '0' : (c | 32) >= 'a' && (c | 32) <= 'f' ? (c | 32) - 'a' + 10 : -1;
                if (h < 0) continue;
                if (hi < 0) hi = h; else { o.Add((byte)(hi * 16 + h)); hi = -1; }
            }
            if (hi >= 0) o.Add((byte)(hi * 16));
            return o.ToArray();
        }

        private static byte[] Ascii85(byte[] d)
        {
            var o = new List<byte>(d.Length); long v = 0; int n = 0; int i = 0;
            if (d.Length > 1 && d[0] == '<' && d[1] == '~') i = 2;
            for (; i < d.Length; i++)
            {
                int c = d[i];
                if (c == '~') break;
                if (c == 'z' && n == 0) { o.Add(0); o.Add(0); o.Add(0); o.Add(0); continue; }
                if (c < '!' || c > 'u') continue;
                v = v * 85 + (c - '!');
                if (++n == 5) { o.Add((byte)(v >> 24)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 8)); o.Add((byte)v); v = 0; n = 0; }
            }
            if (n > 1)
            {
                for (int k = n; k < 5; k++) v = v * 85 + 84;
                for (int k = 0; k < n - 1; k++) o.Add((byte)(v >> (24 - 8 * k)));
            }
            return o.ToArray();
        }

        private static byte[] RunLength(byte[] d)
        {
            var o = new MemoryStream(); int i = 0;
            while (i < d.Length)
            {
                int n = d[i++];
                if (n == 128) break;
                if (n < 128) { n = Math.Min(n + 1, d.Length - i); o.Write(d, i, n); i += n; }
                else if (i < d.Length) { for (int k = 0; k < 257 - n; k++) o.WriteByte(d[i]); i++; }
                if (o.Length > MaxOutput) throw new PdfException("A stream in this document is too large.");
            }
            return o.ToArray();
        }

        private static byte[] Lzw(byte[] d, int early)
        {
            var o = new MemoryStream();
            var prefix = new int[4097]; var suffix = new byte[4097]; var len = new int[4097];
            for (int i = 0; i < 256; i++) { suffix[i] = (byte)i; len[i] = 1; }
            int next = 258, bits = 9, prev = -1; long acc = 0; int have = 0; var tmp = new byte[4100];
            foreach (var b in d)
            {
                acc = (acc << 8 | b) & 0xFFFFFFFF; have += 8;
                if (have < bits) continue;
                int code = (int)(acc >> (have - bits)) & ((1 << bits) - 1); have -= bits;
                if (code == 256) { next = 258; bits = 9; prev = -1; continue; }
                if (code == 257) break;
                if (prev < 0) { if (code > 255) break; o.WriteByte((byte)code); prev = code; continue; }
                if (code > next) break;
                int cur = code < next ? code : prev;
                int n = len[cur], k = n; int w = cur;
                while (k > 0) { tmp[--k] = suffix[w]; w = prefix[w]; }
                o.Write(tmp, 0, n);
                if (code == next) o.WriteByte(tmp[0]);
                if (next < 4096) { prefix[next] = prev; suffix[next] = tmp[0]; len[next] = len[prev] + 1; next++; }
                if (next + early >= 1 << bits && bits < 12) bits++;
                prev = code;
                if (o.Length > MaxOutput) throw new PdfException("A stream in this document is too large.");
            }
            return o.ToArray();
        }
    }
}
