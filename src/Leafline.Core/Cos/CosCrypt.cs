using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Leafline.Core.Cos
{
    /// <summary>PDF standard security handler: RC4 40-128, AES-128 and AES-256 (revisions 2 to 6).</summary>
    internal sealed class CosCrypt
    {
        public enum Method { None, Rc4, Aes128, Aes256 }
        public CosDict Dict;                // the /Encrypt dictionary (strings in it are never encrypted)
        public byte[] Key; public int R; public Method Streams, Strings; public bool EncryptMetadata = true, OwnerAuthenticated; public int P;

        private static readonly byte[] Pad =
        {
            0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
            0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
        };

        /// <summary>Returns null when the password is wrong.</summary>
        public static CosCrypt Open(CosDict d, byte[] id0, string password, Func<object, object> resolve)
        {
            object G(string k) => resolve(d[k]);
            int I(string k, int def) => G(k) is long l ? unchecked((int)l) : G(k) is double x ? unchecked((int)(long)x) : def;
            if (!((G("Filter") as CosName)?.Value == "Standard")) throw Unsupported();
            var c = new CosCrypt { Dict = d, R = I("R", 2), P = I("P", -1) };
            int v = I("V", 0), bits = I("Length", 40);
            if (bits < 40) bits *= 8;
            c.EncryptMetadata = !(G("EncryptMetadata") is bool em) || em;
            if (v >= 1 && v <= 3) { c.Streams = c.Strings = Method.Rc4; if (v == 1) bits = 40; }
            else if (v == 4 || v == 5)
            {
                var cf = G("CF") as CosDict;
                Method M(string which)
                {
                    var n = (G(which) as CosName)?.Value ?? "Identity";
                    if (n == "Identity") return Method.None;
                    var cfm = (resolve((resolve(cf?[n]) as CosDict)?["CFM"]) as CosName)?.Value;
                    return cfm == "V2" ? Method.Rc4 : cfm == "AESV2" ? Method.Aes128 : cfm == "AESV3" ? Method.Aes256 : Method.None;
                }
                c.Streams = M("StmF"); c.Strings = M("StrF");
                if (v == 4) bits = 128;
            }
            else throw Unsupported();
            bits = Math.Max(40, Math.Min(bits, 128));
            var o = (G("O") as CosString)?.Bytes ?? new byte[0]; var u = (G("U") as CosString)?.Bytes ?? new byte[0];
            foreach (var pw in Candidates(password ?? "", c.R))
                if (c.R >= 5 ? c.TryV5(pw, o, u, (G("OE") as CosString)?.Bytes, (G("UE") as CosString)?.Bytes) : c.TryLegacy(pw, o, u, id0, bits / 8)) return c;
            return null;
        }
        private static Exception Unsupported() => new PdfOpenException(PdfOpenError.Unsupported, "This document uses a protection method that is not supported.");

        private static IEnumerable<byte[]> Candidates(string pw, int r)
        {
            byte[] Cut(byte[] b) { if (b.Length > 127) Array.Resize(ref b, 127); return b; }
            if (r >= 5)
            {
                yield return Cut(Encoding.UTF8.GetBytes(pw.Normalize(NormalizationForm.FormKC)));
                yield return Cut(Encoding.UTF8.GetBytes(pw));
                yield return Cut(CosText.Latin1.GetBytes(pw));
            }
            else { yield return CosText.Latin1.GetBytes(pw); yield return Encoding.UTF8.GetBytes(pw); }
        }

        // ---- revisions 2 to 4 ----
        private bool TryLegacy(byte[] pw, byte[] o, byte[] u, byte[] id0, int n)
        {
            if (o.Length < 32 || u.Length < 16) return false;
            if (R == 2) n = 5;
            // owner password first, so that full rights are recognised
            var okey = OwnerKey(pw, n);
            var userPw = Sub(o, 0, 32);
            if (R == 2) userPw = Rc4(okey, userPw);
            else for (int i = 19; i >= 0; i--) userPw = Rc4(Xor(okey, i), userPw);
            if (CheckUser(userPw, o, u, id0, n)) { OwnerAuthenticated = true; return true; }
            return CheckUser(pw, o, u, id0, n);
        }
        private byte[] OwnerKey(byte[] pw, int n)
        {
            using (var md5 = MD5.Create())
            {
                var h = md5.ComputeHash(Padded(pw));
                if (R >= 3) for (int i = 0; i < 50; i++) h = md5.ComputeHash(h);
                return Sub(h, 0, n);
            }
        }
        private byte[] LegacyKey(byte[] pw, byte[] o, byte[] id0, int n)
        {
            using (var md5 = MD5.Create())
            {
                var h = md5.ComputeHash(Cat(Padded(pw), Sub(o, 0, 32), BitConverter.GetBytes(P), id0,
                    R >= 4 && !EncryptMetadata ? new byte[] { 255, 255, 255, 255 } : new byte[0]));
                if (R >= 3) for (int i = 0; i < 50; i++) h = md5.ComputeHash(h, 0, n);
                return Sub(h, 0, n);
            }
        }
        private byte[] UserEntry(byte[] key, byte[] id0)
        {
            if (R == 2) return Rc4(key, Pad);
            using (var md5 = MD5.Create())
            {
                var x = md5.ComputeHash(Cat(Pad, id0));
                for (int i = 0; i < 20; i++) x = Rc4(Xor(key, i), x);
                return x;
            }
        }
        private bool CheckUser(byte[] pw, byte[] o, byte[] u, byte[] id0, int n)
        {
            var key = LegacyKey(pw, o, id0, n);
            var want = UserEntry(key, id0);
            for (int i = 0; i < want.Length && i < u.Length; i++) if (want[i] != u[i]) return false;
            Key = key;
            return true;
        }
        private static byte[] Padded(byte[] pw)
        {
            var b = new byte[32]; int n = Math.Min(32, pw.Length);
            Buffer.BlockCopy(pw, 0, b, 0, n); Buffer.BlockCopy(Pad, 0, b, n, 32 - n);
            return b;
        }
        private static byte[] Xor(byte[] k, int v) { var r = new byte[k.Length]; for (int i = 0; i < k.Length; i++) r[i] = (byte)(k[i] ^ v); return r; }
        private static byte[] Sub(byte[] b, int at, int n) { var r = new byte[n]; Buffer.BlockCopy(b, at, r, 0, Math.Min(n, b.Length - at)); return r; }
        private static byte[] Cat(params byte[][] parts) { var ms = new MemoryStream(); foreach (var p in parts) ms.Write(p, 0, p.Length); return ms.ToArray(); }

        // ---- revisions 5 and 6 ----
        private bool TryV5(byte[] pw, byte[] o, byte[] u, byte[] oe, byte[] ue)
        {
            if (o.Length < 48 || u.Length < 48 || oe == null || ue == null || oe.Length < 32 || ue.Length < 32) return false;
            var u48 = Sub(u, 0, 48); var none = new byte[0];
            if (Same(Hash5(pw, Sub(o, 32, 8), u48), o))
            {
                Key = Aes_(Hash5(pw, Sub(o, 40, 8), u48), new byte[16], Sub(oe, 0, 32), false); OwnerAuthenticated = true; return true;
            }
            if (Same(Hash5(pw, Sub(u, 32, 8), none), u)) { Key = Aes_(Hash5(pw, Sub(u, 40, 8), none), new byte[16], Sub(ue, 0, 32), false); return true; }
            return false;
        }
        private static bool Same(byte[] a, byte[] b) { for (int i = 0; i < 32; i++) if (a[i] != b[i]) return false; return true; }

        private byte[] Hash5(byte[] pw, byte[] salt, byte[] udata)
        {
            using (var s256 = SHA256.Create()) using (var s384 = SHA384.Create()) using (var s512 = SHA512.Create())
            {
                var k = s256.ComputeHash(Cat(pw, salt, udata));
                if (R < 6) return k;
                for (int round = 0; ; round++)
                {
                    var one = Cat(pw, k, udata);
                    var k1 = new byte[one.Length * 64];
                    for (int i = 0; i < 64; i++) Buffer.BlockCopy(one, 0, k1, i * one.Length, one.Length);
                    var e = Aes_(Sub(k, 0, 16), Sub(k, 16, 16), k1, true);
                    int mod = 0;
                    for (int i = 0; i < 16; i++) mod += e[i];
                    mod %= 3;
                    k = mod == 0 ? s256.ComputeHash(e) : mod == 1 ? s384.ComputeHash(e) : s512.ComputeHash(e);
                    if (round >= 63 && e[e.Length - 1] <= round - 31) break;
                }
                return Sub(k, 0, 32);
            }
        }

        private static byte[] Aes_(byte[] key, byte[] iv, byte[] data, bool encrypt, bool padding = false)
        {
            using (var aes = Aes.Create())
            {
                aes.Mode = iv == null ? CipherMode.ECB : CipherMode.CBC; aes.Padding = padding ? PaddingMode.PKCS7 : PaddingMode.None;
                aes.KeySize = key.Length * 8; aes.Key = key; if (iv != null) aes.IV = iv;
                using (var t = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor()) return t.TransformFinalBlock(data, 0, data.Length);
            }
        }

        // ---- data ----
        private byte[] ObjectKey(int num, int gen, bool aes)
        {
            using (var md5 = MD5.Create())
            {
                var x = new byte[] { (byte)num, (byte)(num >> 8), (byte)(num >> 16), (byte)gen, (byte)(gen >> 8) };
                return Sub(md5.ComputeHash(aes ? Cat(Key, x, new byte[] { 0x73, 0x41, 0x6C, 0x54 }) : Cat(Key, x)), 0, Math.Min(16, Key.Length + 5));
            }
        }

        public byte[] Decrypt(byte[] d, int num, int gen, Method m)
        {
            if (m == Method.None || d.Length == 0) return d;
            if (m == Method.Rc4) return Rc4(ObjectKey(num, gen, false), d);
            if (d.Length < 32) return new byte[0];
            var o = Aes_(m == Method.Aes256 ? Key : ObjectKey(num, gen, true), Sub(d, 0, 16), Sub(d, 16, (d.Length - 16) & ~15), false);
            int pad = o[o.Length - 1];
            if (pad >= 1 && pad <= 16) Array.Resize(ref o, o.Length - pad);
            return o;
        }

        public byte[] Encrypt(byte[] d, int num, int gen, Method m)
        {
            if (m == Method.None) return d;
            if (m == Method.Rc4) return Rc4(ObjectKey(num, gen, false), d);
            var iv = Random(16);
            return Cat(iv, Aes_(m == Method.Aes256 ? Key : ObjectKey(num, gen, true), iv, d, true, true));
        }

        private static byte[] Rc4(byte[] key, byte[] data)
        {
            var s = new byte[256];
            for (int i = 0; i < 256; i++) s[i] = (byte)i;
            for (int i = 0, j = 0; i < 256; i++) { j = (j + s[i] + key[i % key.Length]) & 255; var t = s[i]; s[i] = s[j]; s[j] = t; }
            var o = new byte[data.Length];
            for (int k = 0, i = 0, j = 0; k < o.Length; k++)
            {
                i = (i + 1) & 255; j = (j + s[i]) & 255; var t = s[i]; s[i] = s[j]; s[j] = t;
                o[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 255]);
            }
            return o;
        }

        public static byte[] Random(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }

        public static PdfPermissions ToPermissions(int p, int r)
        {
            var f = PdfPermissions.None;
            if ((p & 4) != 0) f |= PdfPermissions.Print | (r < 3 || (p & 2048) != 0 ? PdfPermissions.PrintHighQuality : 0);
            if ((p & 8) != 0) f |= PdfPermissions.Modify;
            if ((p & 16) != 0) f |= PdfPermissions.Copy;
            if ((p & 32) != 0) f |= PdfPermissions.Annotate;
            if (r < 3 ? (p & 32) != 0 : (p & 256) != 0) f |= PdfPermissions.FillForms;
            if (r < 3 ? (p & 16) != 0 : (p & 512) != 0) f |= PdfPermissions.Accessibility;
            if (r < 3 ? (p & 8) != 0 : (p & 1024) != 0) f |= PdfPermissions.Assemble;
            return f;
        }

        public static CosCrypt Create(PdfSecurity s, byte[] id0)
        {
            var user = s.UserPassword ?? ""; var owner = s.OwnerPassword ?? "";
            if (user.Length == 0 && owner.Length == 0) throw new PdfException("Enter at least one password.");
            if (owner.Length == 0 && s.Permissions != PdfPermissions.All) throw new PdfException("Restricting permissions needs a permissions password.");
            if (user.Length > 0 && user == owner && s.Permissions != PdfPermissions.All) throw new PdfException("The two passwords must be different.");
            if (owner.Length == 0) owner = user;
            int p = unchecked((int)0xFFFFF0C0);
            void Bit(PdfPermissions f, int bit) { if ((s.Permissions & f) != 0) p |= bit; }
            Bit(PdfPermissions.Print | PdfPermissions.PrintHighQuality, 4); Bit(PdfPermissions.Modify, 8); Bit(PdfPermissions.Copy, 16);
            Bit(PdfPermissions.Annotate, 32); Bit(PdfPermissions.FillForms, 256); Bit(PdfPermissions.Accessibility, 512);
            Bit(PdfPermissions.Assemble, 1024); Bit(PdfPermissions.PrintHighQuality, 2048);
            var c = new CosCrypt { P = p, OwnerAuthenticated = true };
            var std = new CosDict().SetName("AuthEvent", "DocOpen").SetName("CFM", s.Aes256 ? "AESV3" : "AESV2").Set("Length", s.Aes256 ? 32L : 16L);
            var d = c.Dict = new CosDict().SetName("Filter", "Standard").Set("P", (long)p).SetName("StmF", "StdCF").SetName("StrF", "StdCF")
                .Set("CF", new CosDict().Set("StdCF", std));
            var none = new byte[0];
            if (s.Aes256)
            {
                c.R = 6; c.Streams = c.Strings = Method.Aes256; c.Key = Random(32);
                byte[] B(string pw) { var b = Encoding.UTF8.GetBytes(pw.Normalize(NormalizationForm.FormKC)); if (b.Length > 127) Array.Resize(ref b, 127); return b; }
                byte[] up = B(user), op = B(owner), us = Random(16), os = Random(16);
                var u = Cat(c.Hash5(up, Sub(us, 0, 8), none), us);
                var ue = Aes_(c.Hash5(up, Sub(us, 8, 8), none), new byte[16], c.Key, true);
                var o = Cat(c.Hash5(op, Sub(os, 0, 8), u), os);
                var oe = Aes_(c.Hash5(op, Sub(os, 8, 8), u), new byte[16], c.Key, true);
                var perms = Random(16);
                Buffer.BlockCopy(BitConverter.GetBytes(p), 0, perms, 0, 4);
                for (int i = 4; i < 8; i++) perms[i] = 255;
                perms[8] = (byte)'T'; perms[9] = (byte)'a'; perms[10] = (byte)'d'; perms[11] = (byte)'b';
                d.Set("V", 5L).Set("R", 6L).Set("Length", 256L).Set("U", new CosString(u)).Set("UE", new CosString(ue)).Set("O", new CosString(o))
                    .Set("OE", new CosString(oe)).Set("Perms", new CosString(Aes_(c.Key, null, perms, true)));
            }
            else
            {
                c.R = 4; c.Streams = c.Strings = Method.Aes128;
                foreach (var ch in user + owner) if (ch > 255) throw new PdfException("AES-128 passwords can only use Latin characters. Choose AES-256 for other scripts.");
                byte[] up = CosText.Latin1.GetBytes(user), op = CosText.Latin1.GetBytes(owner);
                var ok = c.OwnerKey(op, 16);
                var o = Padded(up);
                for (int i = 0; i < 20; i++) o = Rc4(Xor(ok, i), o);
                c.Key = c.LegacyKey(up, o, id0, 16);
                d.Set("V", 4L).Set("R", 4L).Set("Length", 128L).Set("O", new CosString(o)).Set("U", new CosString(Sub(c.UserEntry(c.Key, id0), 0, 32)));
            }
            return c;
        }
    }
}
