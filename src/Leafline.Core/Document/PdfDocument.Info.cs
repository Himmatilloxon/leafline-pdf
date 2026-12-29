using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        // ------------------------------------------------------------ metadata

        private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#", Dc = "http://purl.org/dc/elements/1.1/", PdfNs = "http://ns.adobe.com/pdf/1.3/",
            Xmp = "http://ns.adobe.com/xap/1.0/", MetaNs = "adobe:ns:meta/";

        public PdfMetadata GetMetadata() => Read(() =>
        {
            var i = Cos.Dict(Cos.Trailer, "Info"); var x = LoadXmp();
            string T(string key, params XName[] names)
            {
                var v = Cos.Text(i, key);
                if (!string.IsNullOrEmpty(v)) return v;
                foreach (var n in names) { var e = XmpValue(x, n); if (!string.IsNullOrEmpty(e)) return e; }
                return v;
            }
            var fonts = new SortedSet<string>(StringComparer.OrdinalIgnoreCase); var seen = new HashSet<int>(); var pages = AllPages();
            for (int p = 0; p < Math.Min(pages.Count, 500); p++)
                if (Cos.Resolve(Cos.Inherited(PageDict(p), "Resources")) is CosDict res) CollectFonts(res, fonts, seen, 0);
            return new PdfMetadata
            {
                Title = T("Title", Dc + "title"), Author = T("Author", Dc + "creator"), Subject = T("Subject", Dc + "description"), Keywords = T("Keywords", PdfNs + "Keywords"),
                Creator = T("Creator", Xmp + "CreatorTool"), Producer = T("Producer", PdfNs + "Producer"),
                Created = CosText.ParseDate(Cos.Text(i, "CreationDate")) ?? XmpDate(x, Xmp + "CreateDate"), Modified = CosText.ParseDate(Cos.Text(i, "ModDate")) ?? XmpDate(x, Xmp + "ModifyDate"),
                PdfVersion = Cos.HeaderVersion, Fonts = fonts.ToList()
            };
        });

        private void CollectFonts(CosDict res, SortedSet<string> names, HashSet<int> seen, int depth)
        {
            var f = Cos.Dict(res, "Font");
            if (f != null)
                foreach (var v in f.Items.Values)
                {
                    if (v is CosRef r && !seen.Add(r.Num)) continue;
                    var n = Cos.Name(Cos.Resolve(v) as CosDict, "BaseFont");
                    if (n != null) names.Add(n.Length > 7 && n[6] == '+' ? n.Substring(7) : n);
                }
            var xo = Cos.Dict(res, "XObject");
            if (xo == null || depth > 5) return;
            foreach (var v in xo.Items.Values) if (v is CosRef r && seen.Add(r.Num) && Cos.Resolve(v) is CosStream s && Cos.Dict(s.Dict, "Resources") is CosDict inner) CollectFonts(inner, names, seen, depth + 1);
        }

        public void SetMetadata(PdfMetadata m)
        {
            if (m == null) throw new ArgumentNullException(nameof(m));
            Require(PdfPermissions.Modify, "changing the document properties");
            Edit("Change properties", Change(ChangeKind.Metadata), () =>
            {
                var i = Cos.Dict(Cos.Trailer, "Info");
                if (i == null || !(Cos.Trailer["Info"] is CosRef)) { var n = new CosDict(); if (i != null) foreach (var kv in i.Items) n.Items[kv.Key] = kv.Value; i = n; Cos.Touch(Cos.Trailer); Cos.Trailer["Info"] = Cos.Add(i); }
                var now = DateTime.Now;
                string E(string s) => string.IsNullOrEmpty(s) ? null : s;
                i.SetText("Title", E(m.Title)).SetText("Author", E(m.Author)).SetText("Subject", E(m.Subject)).SetText("Keywords", E(m.Keywords)).SetText("ModDate", CosText.Date(now));
                Cos.Touch(i);

                // Info and XMP must say the same; everything else in the XMP packet is kept.
                var x = LoadXmp() ?? new XDocument(new XElement(MetaNs + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", MetaNs.NamespaceName), new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf.NamespaceName))));
                var rdf = x.Descendants(Rdf + "RDF").First();
                void Put(XName name, string prefix, string value, string container)
                {
                    foreach (var d in rdf.Elements(Rdf + "Description")) { d.Elements(name).Remove(); d.Attributes(name).Remove(); }
                    if (string.IsNullOrEmpty(value)) return;
                    value = new string(value.Where(XmlConvert.IsXmlChar).ToArray());
                    var t = rdf.Elements(Rdf + "Description").FirstOrDefault(); if (t == null) rdf.Add(t = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", "")));
                    if (t.GetPrefixOfNamespace(name.Namespace) == null) t.SetAttributeValue(XNamespace.Xmlns + prefix, name.NamespaceName);
                    var li = new XElement(Rdf + "li", value); if (container == "Alt") li.SetAttributeValue(XNamespace.Xml + "lang", "x-default");
                    t.Add(container == null ? new XElement(name, value) : new XElement(name, new XElement(Rdf + container, li)));
                }
                Put(Dc + "title", "dc", m.Title, "Alt"); Put(Dc + "creator", "dc", m.Author, "Seq"); Put(Dc + "description", "dc", m.Subject, "Alt"); Put(PdfNs + "Keywords", "pdf", m.Keywords, null);
                var stamp = now.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture); Put(Xmp + "ModifyDate", "xmp", stamp, null); Put(Xmp + "MetadataDate", "xmp", stamp, null);
                var body = Encoding.UTF8.GetBytes("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" + x.Root + "\n" + new string(' ', 200) + "\n<?xpacket end=\"w\"?>");
                var cat = Cos.Catalog;
                cat["Metadata"] = Cos.Add(new CosStream(new CosDict().SetName("Type", "Metadata").SetName("Subtype", "XML")) { Raw = body }); Cos.Touch(cat);
            });
        }

        private XDocument LoadXmp()
        {
            var s = Cos.Stream(Cos.Catalog, "Metadata");
            if (s == null) return null;
            try
            {
                using (var r = XmlReader.Create(new MemoryStream(Cos.Decode(s)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 20000000 }))
                {
                    var x = XDocument.Load(r);
                    return x.Descendants(Rdf + "RDF").Any() ? x : null;
                }
            }
            catch (Exception e) when (e is XmlException || e is ArgumentException) { return null; }
        }
        private static string XmpValue(XDocument x, XName n)
        {
            if (x == null) return null;
            foreach (var d in x.Descendants(Rdf + "Description"))
            {
                if (d.Attribute(n) is XAttribute a) return a.Value;
                if (d.Element(n) is XElement e) return e.Descendants(Rdf + "li").Any() ? string.Join("; ", e.Descendants(Rdf + "li").Select(l => l.Value)) : e.Value.Trim();
            }
            return null;
        }
        private static DateTime? XmpDate(XDocument x, XName n) =>
            DateTime.TryParse(XmpValue(x, n), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? t : (DateTime?)null;

        // ------------------------------------------------------------ attachments

        /// <summary>Name tree entries of /EmbeddedFiles in order.</summary>
        private List<KeyValuePair<CosString, object>> EmbeddedFiles()
        {
            var r = new List<KeyValuePair<CosString, object>>();
            WalkTree(Cos, Cos.Dict(Cos.Dict(Cos.Catalog, "Names"), "EmbeddedFiles"), "Names", (k, v) => { if (k is CosString s && Cos.Resolve(v) is CosDict) r.Add(new KeyValuePair<CosString, object>(s, v)); });
            return r;
        }
        private void WriteEmbeddedFiles(List<KeyValuePair<CosString, object>> files)
        {
            files.Sort((a, b) => { int n = Math.Min(a.Key.Bytes.Length, b.Key.Bytes.Length); for (int i = 0; i < n; i++) if (a.Key.Bytes[i] != b.Key.Bytes[i]) return a.Key.Bytes[i] - b.Key.Bytes[i]; return a.Key.Bytes.Length - b.Key.Bytes.Length; });
            var cat = Cos.Catalog; var names = Cos.Dict(cat, "Names");
            if (names == null) { names = new CosDict(); cat["Names"] = names; Cos.Touch(cat); }
            if (names.Owner > 0) Cos.Touch(names); else Cos.Touch(cat);
            var a1 = new CosArray(); foreach (var f in files) { a1.Add(f.Key); a1.Add(f.Value is CosContainer c ? Cos.Add(c) : f.Value); /* a file written inline becomes its own object; Owner would name the object around it */ }
            names["EmbeddedFiles"] = files.Count == 0 ? null : new CosDict().Set("Names", a1);
        }

        /// <summary>File name without any path, safe to combine with a folder.</summary>
        internal static string SafeName(string name)
        {
            name = (name ?? "").Replace('/', '\\'); name = name.Substring(name.LastIndexOf('\\') + 1);
            var bad = Path.GetInvalidFileNameChars();
            name = new string(name.Select(c => bad.Contains(c) || c < ' ' || c >= 0x202A && c <= 0x202E ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');   // also direction overrides that disguise extensions
            if (name.Length > 150) name = name.Substring(0, 100) + Path.GetExtension(name);
            var stem = name.Split('.')[0].ToUpperInvariant();
            if (System.Text.RegularExpressions.Regex.IsMatch(stem, "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$")) name = "_" + name;
            return name.Length == 0 ? "attachment" : name;
        }

        IReadOnlyList<PdfAttachmentInfo> IPdfAttachments.Get() => Read(() =>
        {
            var r = new List<PdfAttachmentInfo>();
            foreach (var f in EmbeddedFiles())
            {
                var d = (CosDict)Cos.Resolve(f.Value); var s = FileOf(d); var p = Cos.Dict(s?.Dict, "Params");
                long size = CosDocument.ToInt(Cos.Get(p, "Size"), -1);
                if (size < 0 && s != null) size = Cos.Decode(s).Length;
                r.Add(new PdfAttachmentInfo { Index = r.Count, Name = SafeName(Cos.Text(d, "UF") ?? Cos.Text(d, "F") ?? f.Key.Text), Size = Math.Max(0, size), Modified = CosText.ParseDate(Cos.Text(p, "ModDate")) });
            }
            return (IReadOnlyList<PdfAttachmentInfo>)r;
        });
        byte[] IPdfAttachments.GetData(int index) => Read(() =>
        {
            var l = EmbeddedFiles();
            if (index < 0 || index >= l.Count) throw new ArgumentOutOfRangeException(nameof(index));
            var s = FileOf((CosDict)Cos.Resolve(l[index].Value));
            if (s == null) throw new PdfException("The attached file is stored outside this document.");
            return Cos.Decode(s);
        });
        void IPdfAttachments.Add(string filePath)
        {
            Require(PdfPermissions.Modify, "adding attachments");
            var data = ReadUserFile(filePath); var name = Path.GetFileName(filePath);
            Edit("Add attachment", Change(ChangeKind.Attachments), () =>
            {
                var l = EmbeddedFiles(); var key = name; int n = 1;
                while (l.Any(f => f.Key.Text == key)) key = name + " (" + ++n + ")";
                l.Add(new KeyValuePair<CosString, object>(new CosString(key), AddFileSpec(name, data, File.GetLastWriteTime(filePath), null)));
                WriteEmbeddedFiles(l);
            });
        }
        void IPdfAttachments.Delete(int index)
        {
            Require(PdfPermissions.Modify, "deleting attachments");
            Edit("Delete attachment", Change(ChangeKind.Attachments), () =>
            {
                var l = EmbeddedFiles();
                if (index < 0 || index >= l.Count) throw new ArgumentOutOfRangeException(nameof(index));
                var gone = Cos.Resolve(l[index].Value) as CosDict; l.RemoveAt(index); var kept = l.Select(f => Cos.Resolve(f.Value) as CosDict).ToList();
                WriteEmbeddedFiles(l); DropAssociated(gone, kept);
            });
        }
        /// <summary>
        /// /AF of the document, a page, a comment, a tag or a drawing may list the file a second time, as the same object or as a copy. It must not stay behind unseen.
        /// A file attached to a comment is visible on its own and stays.
        /// </summary>
        private void DropAssociated(CosDict gone, List<CosDict> kept)
        {
            string NameOf(CosDict d) => Cos.Text(d, "UF") ?? Cos.Text(d, "F"); var name = NameOf(gone); var all = Streams(gone); var data = new HashSet<int>(all);
            foreach (var k in kept) data.ExceptWith(Streams(k)); bool sameName = kept.Any(k => NameOf(k) == name && Streams(k).Overlaps(all));
            bool Same(object o) => Cos.Resolve(o) is CosDict d && (ReferenceEquals(d, gone) || Streams(d) is HashSet<int> x && (x.Overlaps(data) || !sameName && x.Overlaps(all) && NameOf(d) == name));
            void Clean(CosDict d, string key)
            {
                var v = Cos.Resolve(d[key]);
                if (Same(v)) { d[key] = null; Cos.Touch(d); }
                else if (v is CosArray a && a.Items.RemoveAll(Same) > 0) { if (a.Count == 0) d[key] = null; Cos.Touch(a); Cos.Touch(d); }
            }
            var seen = new HashSet<int>(); var todo = new Stack<object>(); todo.Push(Cos.Trailer["Root"]);
            while (todo.Count > 0)
            {
                var o = todo.Pop(); if (o is CosRef r) { if (!seen.Add(r.Num)) continue; o = Cos.Resolve(r); }
                if (o is CosStream s) o = s.Dict;
                if (o is CosArray a) { foreach (var x in a.Items) if (x is CosRef || x is CosContainer) todo.Push(x); continue; }
                if (!(o is CosDict d)) continue;
                if (d.Has("AF")) Clean(d, "AF");
                if (Cos.Dict(d, "Properties") is CosDict props) foreach (var k in props.Items.Keys.ToList()) Clean(props, k);   // files named by marked content
                foreach (var x in d.Items.Values) if (x is CosRef || x is CosContainer) todo.Push(x);
            }
        }
        /// <summary>Object numbers of the data a file specification refers to.</summary>
        private HashSet<int> Streams(object spec)
        {
            var r = new HashSet<int>(); if (Cos.Dict(spec as CosDict, "EF") is CosDict ef) foreach (var v in ef.Items.Values) if (v is CosRef c) r.Add(c.Num); return r;
        }

        // ------------------------------------------------------------ signatures

        public bool HasSignatures => Read(DetectSignatures);
        private bool DetectSignatures() => SignatureFields().Any();
        private IEnumerable<CosDict> SignatureFields()
        {
            if (AcroForm == null) yield break;
            foreach (var f in AllFields()) if (FieldKind(f) == FormFieldKind.Signature && FieldAttr(f, "V") is CosDict v && v["ByteRange"] != null) yield return v;
        }

        public IReadOnlyList<PdfSignatureInfo> GetSignatures()
        {
            var list = Read(() => SignatureFields().Select(v => new
            {
                Range = Cos.Nums(v, "ByteRange"), Info = new PdfSignatureInfo { SignerName = Cos.Text(v, "Name"), Reason = Cos.Text(v, "Reason"), Location = Cos.Text(v, "Location"), Time = CosText.ParseDate(Cos.Text(v, "M")), SubFilter = Cos.Name(v, "SubFilter") }
            }).ToList());
            var r = new List<PdfSignatureInfo>();
            foreach (var x in list) { try { Validate(x.Info, x.Range); } catch (Exception e) when (e is CryptographicException || e is IOException || e is ArgumentException || e is OverflowException) { x.Info.Status = "The signature could not be checked: " + e.Message; } r.Add(x.Info); }
            return r;
        }

        private void Validate(PdfSignatureInfo s, double[] range)
        {
            s.Status = "The signature is damaged.";
            if (range == null || range.Length != 4 || range[0] != 0 || range[1] <= 0 || range[3] < 0) return;
            long len = Store.BaseLength, a = (long)range[1], b = (long)range[2], c = (long)range[3];
            if (a >= b || b + c > len || b - a > 10000000) return;
            // The gap must hold the signature value and nothing else.
            var gap = CosText.Latin1.GetString(Store.ReadBytes(a, (int)(b - a))).Trim();
            if (gap.Length < 4 || gap[0] != '<' || gap[gap.Length - 1] != '>' || gap.IndexOf('>') != gap.Length - 1) return;
            var der = ((CosString)new CosLexer(CosText.Latin1.GetBytes(gap), 0, gap.Length, false).Read()).Bytes;
            if (der.Length < 8 || der[0] != 0x30) return;
            int n = der[1] < 0x80 ? der[1] + 2 : 0; if (der[1] > 0x80 && der[1] <= 0x84) { int k = der[1] & 15; long v = 0; for (int i = 0; i < k; i++) v = v << 8 | der[2 + i]; n = (int)Math.Min(der.Length, v + 2 + k); }
            if (n > 0 && n < der.Length) Array.Resize(ref der, n);
            if (a + c > 400L << 20) { s.Status = "The document is too large to check the signature."; return; }
            var data = new byte[a + c]; Store.Read(0, data, 0, (int)a); Store.Read(b, data, (int)a, (int)c);
            bool edited; lock (_sync) edited = Cos.HasLogChanges;
            var rest = CosText.Latin1.GetString(Store.ReadBytes(b + c, (int)Math.Min(64, len - b - c)));
            s.CoversWholeDocument = !edited && rest.Trim('\r', '\n', ' ', '\0').Length == 0;

            bool sha1 = s.SubFilter == "adbe.pkcs7.sha1";
            if (!sha1 && s.SubFilter != "adbe.pkcs7.detached" && s.SubFilter != "ETSI.CAdES.detached") { s.Status = "This type of signature (" + s.SubFilter + ") cannot be checked."; return; }
            var cms = sha1 ? new SignedCms() : new SignedCms(new ContentInfo(data), true);
            cms.Decode(der);
            var signer = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0] : null;
            var cert = signer?.Certificate;
            if (cert != null) s.SignerName = cert.GetNameInfo(X509NameType.SimpleName, false);
            try
            {
                cms.CheckSignature(true);
                s.DigestValid = !sha1 || Sha1(data).SequenceEqual(cms.ContentInfo.Content);
            }
            catch (CryptographicException) { s.DigestValid = false; }
            if (s.DigestValid != true) { s.Status = "Invalid: the document was changed after it was signed, or the signature is damaged."; return; }
            if (cert != null)
                using (var chain = new X509Chain())
                {
                    // No network access: revocation is not checked.
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; chain.ChainPolicy.ExtraStore.AddRange(cms.Certificates);
                    chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
                    s.CertificateTrusted = chain.Build(cert);
                }
            s.Status = (s.CoversWholeDocument ? "The document has not been changed since it was signed." : "The signed version is intact, but the document was changed afterwards.")
                + (s.CertificateTrusted == true ? "" : " The identity of the signer could not be verified.");
        }
        private static byte[] Sha1(byte[] b) { using (var h = SHA1.Create()) return h.ComputeHash(b); }
    }
}
