using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Leafline.Core.Cos
{
    /// <summary>
    /// Complete rewrite containing only objects reachable from the trailer, so deleted and redacted data cannot survive.
    /// Objects are streamed one at a time.
    /// </summary>
    internal static class CosWriter
    {
        /// <param name="crypt">Protection of the output; null for none.</param>
        /// <param name="edit">Optional hook that may return a replacement for an object while it is written.</param>
        public static void WriteFull(CosDocument src, Stream dest, CosCrypt crypt, byte[] id0, bool compact, IProgress<double> progress = null,
            CancellationToken ct = default, Func<int, object, object> edit = null)
        {
            var version = src.HeaderVersion;
            compact |= src.UsesXrefStream;
            if (compact && string.CompareOrdinal(version, "1.5") < 0) version = "1.5";
            if (crypt != null && crypt.R >= 6) version = "2.0"; else if (crypt != null && crypt.R >= 4 && string.CompareOrdinal(version, "1.6") < 0) version = "1.6";
            var w = new CosOutput(dest);
            w.Raw("%PDF-" + version + "\n%\u00E2\u00E3\u00CF\u00D3\n");

            var numbers = new Dictionary<int, int>(); var queue = new Queue<int>(); int next = 1;
            var livePages = new HashSet<int>(src.WalkPages(out _));
            object Map(CosRef r)
            {
                if (numbers.TryGetValue(r.Num, out int n)) return n == 0 ? null : new CosRef(n);
                // Follow chains and drop references to missing objects.
                // A bookmark or link to a deleted page must not bring its content back.
                var target = src.LoadObject(r.Num);
                if (target == null || r.Num == src.EncryptNum || !livePages.Contains(r.Num) && target is CosDict td && src.Name(td, "Type") == "Page") { numbers[r.Num] = 0; return null; }
                numbers[r.Num] = n = next++;
                queue.Enqueue(r.Num);
                return new CosRef(n);
            }
            var trailer = new CosDict();
            foreach (var k in new[] { "Root", "Info" }) if (src.Trailer[k] is CosRef r) trailer[k] = Map(r); else if (src.Trailer[k] is CosDict direct && k == "Info") trailer[k] = Map(src.Add(direct));

            var entries = new SortedDictionary<int, long>(); var packed = new Dictionary<int, KeyValuePair<int, int>>();
            var group = new List<KeyValuePair<int, byte[]>>();
            var tmp = new MemoryStream();
            void FlushGroup()
            {
                if (group.Count == 0) return;
                int num = next++;
                var head = new System.Text.StringBuilder(); var body = new MemoryStream();
                for (int i = 0; i < group.Count; i++)
                {
                    head.Append(group[i].Key).Append(' ').Append(body.Length).Append(' ');
                    body.Write(group[i].Value, 0, group[i].Value.Length); body.WriteByte(10);
                    packed[group[i].Key] = new KeyValuePair<int, int>(num, i);
                }
                var h = CosText.Latin1.GetBytes(head.ToString());
                var all = new byte[h.Length + body.Length];
                Buffer.BlockCopy(h, 0, all, 0, h.Length); Buffer.BlockCopy(body.GetBuffer(), 0, all, h.Length, (int)body.Length);
                var s = CosStream.Flate(new CosDict().SetName("Type", "ObjStm").Set("N", (long)group.Count).Set("First", (long)h.Length), all);
                entries[num] = w.Position;
                CosDocument.WriteIndirect(w, num, 0, s, src, crypt, null, 0);
                group.Clear();
            }
            int done = 0, total = Math.Max(1, src.ObjectCount);
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                int old = queue.Dequeue(), num = numbers[old];
                var o = src.LoadObject(old);
                if (edit != null) o = edit(old, o);
                // Signature values must stay outside object streams.
                bool loose = !compact || o is CosStream || o is CosDict sd && sd.Has("ByteRange");
                if (loose) { entries[num] = w.Position; CosDocument.WriteIndirect(w, num, 0, o, src, crypt, Map, 0); }
                else
                {
                    tmp.SetLength(0);
                    var tw = new CosOutput(tmp); tw.Object(o, Map, null); tw.Flush();
                    group.Add(new KeyValuePair<int, byte[]>(num, tmp.ToArray()));
                    if (group.Count >= 100) FlushGroup();
                }
                if (++done % 64 == 0) { progress?.Report(Math.Min(1, done / (double)total)); src.TrimCache(); }
            }
            FlushGroup();
            if (crypt != null)
            {
                int n = next++;
                entries[n] = w.Position;
                CosDocument.WriteIndirect(w, n, 0, crypt.Dict, src, null, null, 0);
                trailer["Encrypt"] = new CosRef(n);
            }
            trailer["ID"] = new CosArray(new object[] { new CosString(id0), new CosString(CosCrypt.Random(16)) });
            CosDocument.WriteXref(w, entries, trailer, next, -1, compact, 0, packed);
            w.Flush();
            progress?.Report(1);
        }

        /// <summary>First part of the file identifier. It takes part in key derivation, so protected files must keep it.</summary>
        public static byte[] FileId(CosDocument src)
        {
            var id = (src.Resolve((src.Resolve(src.Trailer["ID"]) as CosArray)?[0]) as CosString)?.Bytes;
            return id ?? (src.Crypt != null ? new byte[0] : CosCrypt.Random(16));
        }
    }
}
