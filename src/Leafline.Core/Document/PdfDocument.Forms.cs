using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using Leafline.Core.Cos;
using Leafline.Core.Fonts;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        private const int FfReadOnly = 1, FfRequired = 2, FfMultiline = 1 << 12, FfPassword = 1 << 13, FfNoToggleToOff = 1 << 14, FfRadio = 1 << 15, FfPush = 1 << 16, FfCombo = 1 << 17, FfEdit = 1 << 18,
            FfMulti = 1 << 21, FfComb = 1 << 24, FfUnison = 1 << 25;

        private CosDict AcroForm => Cos.Dict(Cos.Catalog, "AcroForm");
        bool IPdfForms.HasForm => Read(() => Cos.Array(AcroForm, "Fields") is CosArray a && a.Count > 0);
        bool IPdfForms.HasXfa => Read(() => AcroForm?["XFA"] != null);

        // ------------------------------------------------------------ field tree

        /// <summary>Attribute of a field, looked up through its parents.</summary>
        private object FieldAttr(CosDict d, string key)
        {
            for (int i = 0; d != null && i < 40; i++) { var v = Cos.Get(d, key); if (v != null) return v; d = Cos.Dict(d, "Parent"); }
            return null;
        }
        /// <summary>The dictionary that owns name and value of a widget.</summary>
        private CosDict FieldOf(CosDict widget)
        {
            var d = widget;
            for (int i = 0; i < 40 && d["T"] == null && Cos.Dict(d, "Parent") is CosDict p; i++) d = p;
            return d;
        }
        private string FieldName(CosDict d)
        {
            var parts = new List<string>();
            for (int i = 0; d != null && i < 40; i++) { var t = Cos.Text(d, "T"); if (t != null) parts.Insert(0, t); d = Cos.Dict(d, "Parent"); }
            return string.Join(".", parts);
        }
        private FormFieldKind FieldKind(CosDict d)
        {
            int ff = CosDocument.ToInt(FieldAttr(d, "Ff"));
            switch ((FieldAttr(d, "FT") as CosName)?.Value)
            {
                case "Tx": return FormFieldKind.Text;
                case "Btn": return (ff & FfPush) != 0 ? FormFieldKind.PushButton : (ff & FfRadio) != 0 ? FormFieldKind.Radio : FormFieldKind.CheckBox;
                case "Ch": return (ff & FfCombo) != 0 ? FormFieldKind.ComboBox : FormFieldKind.ListBox;
                case "Sig": return FormFieldKind.Signature;
                default: return FormFieldKind.Unknown;
            }
        }
        /// <summary>All terminal fields.</summary>
        private List<CosDict> AllFields()
        {
            var r = new List<CosDict>(); var seen = new HashSet<CosDict>();
            void Walk(CosArray a, int depth)
            {
                if (a == null || depth > 40) return;
                foreach (var x in a.Items)
                {
                    if (!(Cos.Resolve(x) is CosDict d) || !seen.Add(d) || seen.Count > 200000) continue;
                    var kids = Cos.Array(d, "Kids");
                    if (kids != null && kids.Items.Any(k => Cos.Resolve(k) is CosDict kd && kd["T"] != null)) Walk(kids, depth + 1); else r.Add(d);
                }
            }
            Walk(Cos.Array(AcroForm, "Fields"), 0);
            return r;
        }
        private List<CosDict> WidgetsOf(CosDict field)
        {
            var kids = Cos.Array(field, "Kids");
            if (kids == null) return new List<CosDict> { field };
            return kids.Items.Select(k => Cos.Resolve(k) as CosDict).Where(k => k != null && k["T"] == null).ToList();
        }
        private string OnState(CosDict w) => Cos.Dict(Cos.Dict(w, "AP"), "N")?.Items.Keys.FirstOrDefault(k => k != "Off") ?? Cos.Dict(Cos.Dict(w, "AP"), "D")?.Items.Keys.FirstOrDefault(k => k != "Off");

        private string ValueText(object v)
        {
            v = Cos.Resolve(v);
            if (v is CosString s) return s.Text;
            if (v is CosName n) return n.Value;
            if (v is CosStream st) return CosText.Decode(Cos.Decode(st));
            if (v is CosArray a) return string.Join("\n", a.Items.Select(ValueText));
            return null;
        }
        private List<KeyValuePair<string, string>> OptionsOf(CosDict f)
        {
            var r = new List<KeyValuePair<string, string>>();
            if (!(FieldAttr(f, "Opt") is CosArray a)) return r;
            foreach (var x in a.Items)
            {
                var o = Cos.Resolve(x);
                if (o is CosArray p) r.Add(new KeyValuePair<string, string>(ValueText(p[0]) ?? "", ValueText(p[1]) ?? ValueText(p[0]) ?? "")); else { var t = ValueText(o) ?? ""; r.Add(new KeyValuePair<string, string>(t, t)); }
            }
            return r;
        }
        private int[] SelectedOf(CosDict f, List<KeyValuePair<string, string>> opts)
        {
            var v = FieldAttr(f, "V");
            var vals = v is CosArray a ? a.Items.Select(ValueText).ToList() : v == null ? new List<string>() : new List<string> { ValueText(v) };
            var r = new List<int>();
            foreach (var s in vals) { int i = opts.FindIndex(o => o.Key == s); if (i < 0) i = opts.FindIndex(o => o.Value == s); if (i >= 0) r.Add(i); }
            return r.Distinct().OrderBy(i => i).ToArray();
        }

        private PdfFormField ReadField(int page, int index, CosDict w)
        {
            var f = FieldOf(w); int ff = CosDocument.ToInt(FieldAttr(w, "Ff"));
            var r = new PdfFormField
            {
                Name = FieldName(w), Tooltip = FieldAttr(w, "TU") is CosString tu ? tu.Text : null, Kind = FieldKind(w), Page = page, WidgetIndex = index, Bounds = Geometry(page).ToPageRect(Box.From(Cos.Nums(w, "Rect"))),
                ReadOnly = (ff & FfReadOnly) != 0 || (Cos.Int(w, "F") & 64) != 0, Required = (ff & FfRequired) != 0, Value = ValueText(FieldAttr(w, "V")) ?? "", MaxLength = Math.Max(0, CosDocument.ToInt(FieldAttr(w, "MaxLen"))),
                Options = new string[0], SelectedIndices = new int[0]
            };
            ParseDa((FieldAttr(w, "DA") as CosString ?? Cos.Get(AcroForm, "DA") as CosString)?.Text, out _, out var size, out _, out _);
            r.FontSize = (float)Math.Max(0, size);
            switch (r.Kind)
            {
                case FormFieldKind.Text: r.Multiline = (ff & FfMultiline) != 0; r.Password = (ff & FfPassword) != 0; r.Editable = true; break;
                case FormFieldKind.CheckBox: case FormFieldKind.Radio:
                    var on = OnState(w); r.ExportValue = on ?? "Yes";
                    var state = Cos.Name(w, "AS"); r.Checked = state != null ? state != "Off" && (on == null || state == on) : on != null && r.Value == on;
                    var opt = OptionsOf(f);
                    if (opt.Count > 0) { var ws = WidgetsOf(f); int i = ws.IndexOf(w); if (i >= 0 && i < opt.Count) r.ExportValue = opt[i].Value; }
                    break;
                case FormFieldKind.ComboBox: case FormFieldKind.ListBox:
                    var o = OptionsOf(f); r.Options = o.Select(x => x.Value).ToArray(); r.SelectedIndices = SelectedOf(f, o);
                    r.Editable = r.Kind == FormFieldKind.ComboBox && (ff & FfEdit) != 0; r.MultiSelect = r.Kind == FormFieldKind.ListBox && (ff & FfMulti) != 0;
                    if (r.SelectedIndices.Length > 0) { r.ExportValue = o[r.SelectedIndices[0]].Key; r.Value = string.Join("\n", r.SelectedIndices.Select(i => o[i].Value)); }
                    break;
            }
            return r;
        }

        IReadOnlyList<PdfFormField> IPdfForms.GetPage(int page)
        {
            CheckPage(page);
            return Read(() => (IReadOnlyList<PdfFormField>)PageFields(page));
        }
        private List<PdfFormField> PageFields(int page)
        {
            var l = AnnotDicts(page); var r = new List<PdfFormField>();
            for (int i = 0; i < l.Count; i++)
                if (Cos.Name(l[i].Value, "Subtype") == "Widget" && (Cos.Int(l[i].Value, "F") & (2 | 32)) == 0 && !Box.From(Cos.Nums(l[i].Value, "Rect")).IsEmpty) r.Add(ReadField(page, i, l[i].Value));
            switch (Cos.Name(PageDict(page), "Tabs"))
            {
                case "R": return r.OrderBy(f => (int)((f.Bounds.Top + f.Bounds.Bottom) / 2 / 8)).ThenBy(f => f.Bounds.Left).ToList();
                case "C": return r.OrderBy(f => (int)((f.Bounds.Left + f.Bounds.Right) / 2 / 8)).ThenBy(f => f.Bounds.Top).ToList();
                default: return r;
            }
        }
        PdfFormField IPdfForms.HitTest(int page, PointF p) { CheckPage(page); return Read(() => PageFields(page).LastOrDefault(f => f.Bounds.Contains(p))); }

        // ------------------------------------------------------------ filling

        private CosDict NeedWidget(PdfFormField f)
        {
            if (f == null) throw new ArgumentNullException(nameof(f));
            var l = AnnotDicts(f.Page);
            if (f.WidgetIndex >= 0 && f.WidgetIndex < l.Count && Cos.Name(l[f.WidgetIndex].Value, "Subtype") == "Widget" && FieldName(l[f.WidgetIndex].Value) == f.Name) return l[f.WidgetIndex].Value;
            return l.Select(x => x.Value).FirstOrDefault(d => Cos.Name(d, "Subtype") == "Widget" && FieldName(d) == f.Name) ?? throw new PdfException("The form field \"" + f.Name + "\" no longer exists.");
        }
        private int[] PagesOf(CosDict field) => WidgetsOf(field).Select(w => w["P"] is CosRef r ? PageIndex(r.Num) : -1).Where(p => p >= 0).Distinct().ToArray();

        private void Fill(PdfFormField field, string label, Action<CosDict, CosDict, FontSet> set)
        {
            Require(PdfPermissions.FillForms | PdfPermissions.Annotate | PdfPermissions.Modify, "filling in forms");
            CheckPage(field?.Page ?? 0);
            int[] pages;
            lock (_sync)
            {
                CheckOpen();
                var w0 = NeedWidget(field);
                if ((CosDocument.ToInt(FieldAttr(w0, "Ff")) & FfReadOnly) != 0) throw new PdfException("The field \"" + field.Name + "\" is read-only.");
                pages = PagesOf(FieldOf(w0)).Union(new[] { field.Page }).ToArray();
            }
            Edit(label, Change(ChangeKind.FormFields, pages), () =>
            {
                var w = NeedWidget(field); var fonts = new FontSet(Cos);
                CompleteAppearances(fonts);
                set(w, FieldOf(w), fonts);
                fonts.Finish();
            });
        }

        void IPdfForms.SetText(PdfFormField field, string value) => Fill(field, "Fill in form", (w, f, fonts) =>
        {
            var k = FieldKind(w);
            if (k == FormFieldKind.ComboBox) { SetChoice(f, w, null, value, fonts); return; }
            if (k != FormFieldKind.Text) throw new PdfException("This field does not take text.");
            SetTextValue(f, w, value, fonts);
        });
        private void SetTextValue(CosDict f, CosDict w, string value, FontSet fonts)
        {
            value = (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            int ff = CosDocument.ToInt(FieldAttr(w, "Ff")), max = CosDocument.ToInt(FieldAttr(w, "MaxLen"));
            if ((ff & FfMultiline) == 0) value = value.Replace('\n', ' ');
            if (max > 0 && value.Length > max) value = value.Substring(0, max);
            f.Set("V", new CosString(value)).Set("RV", null); Cos.Touch(f);
            foreach (var x in WidgetsOf(f)) DrawField(x, fonts);
        }

        void IPdfForms.SetSelected(PdfFormField field, int[] indices) => Fill(field, "Fill in form", (w, f, fonts) =>
        {
            var k = FieldKind(w);
            if (k != FormFieldKind.ComboBox && k != FormFieldKind.ListBox) throw new PdfException("This field has no list.");
            SetChoice(f, w, indices ?? new int[0], null, fonts);
        });
        private void SetChoice(CosDict f, CosDict w, int[] sel, string text, FontSet fonts)
        {
            var o = OptionsOf(f); int ff = CosDocument.ToInt(FieldAttr(w, "Ff"));
            if (sel == null)
            {
                int i = o.FindIndex(x => x.Value == text); if (i < 0) i = o.FindIndex(x => x.Key == text);
                if (i >= 0) sel = new[] { i };
                else if (string.IsNullOrEmpty(text)) sel = new int[0];
                else if ((ff & FfCombo) != 0 && (ff & FfEdit) != 0) { f.Set("V", new CosString(text)).Set("I", null); Cos.Touch(f); foreach (var x in WidgetsOf(f)) DrawField(x, fonts); return; }
                else throw new PdfException("\"" + text + "\" is not one of the choices.");
            }
            sel = sel.Distinct().OrderBy(i => i).ToArray();
            if (sel.Any(i => i < 0 || i >= o.Count)) throw new PdfException("This choice does not exist.");
            if (sel.Length > 1 && ((ff & FfMulti) == 0 || (ff & FfCombo) != 0)) throw new PdfException("Only one choice is allowed.");
            f["V"] = sel.Length == 0 ? null : sel.Length == 1 ? (object)new CosString(o[sel[0]].Key) : new CosArray(sel.Select(i => (object)new CosString(o[i].Key)));
            if (sel.Length == 0 && Cos.Dict(f, "Parent") != null && FieldAttr(f, "V") != null) f["V"] = new CosString("");
            f["I"] = sel.Length == 0 ? null : new CosArray(sel.Select(i => (object)(long)i));
            Cos.Touch(f);
            foreach (var x in WidgetsOf(f)) DrawField(x, fonts);
        }

        void IPdfForms.SetChecked(PdfFormField field, bool value) => Fill(field, "Fill in form", (w, f, fonts) =>
        {
            var k = FieldKind(w); int ff = CosDocument.ToInt(FieldAttr(w, "Ff"));
            if (k != FormFieldKind.CheckBox && k != FormFieldKind.Radio) throw new PdfException("This field cannot be ticked.");
            if (!value && k == FormFieldKind.Radio && (ff & FfNoToggleToOff) != 0) return;    // one choice must stay active
            SetButton(f, value ? (OnState(w) ?? DrawButton(w, k == FormFieldKind.Radio)) : "Off", k == FormFieldKind.Radio && (ff & FfUnison) == 0 ? w : null);
        });
        /// <summary>only: with radio buttons that share a state name, just this one is switched on.</summary>
        private void SetButton(CosDict f, string state, CosDict only)
        {
            f.SetName("V", state); Cos.Touch(f);
            foreach (var x in WidgetsOf(f))
            {
                x.SetName("AS", state != "Off" && OnState(x) == state && (only == null || ReferenceEquals(only, x)) ? state : "Off");
                Cos.Touch(x);
            }
        }

        void IPdfForms.Reset()
        {
            Require(PdfPermissions.FillForms | PdfPermissions.Annotate | PdfPermissions.Modify, "filling in forms");
            Edit("Reset form", Change(ChangeKind.FormFields), () =>
            {
                var fonts = new FontSet(Cos);
                foreach (var f in AllFields())
                {
                    var k = FieldKind(f); var dv = FieldAttr(f, "DV");
                    if (k == FormFieldKind.Signature || k == FormFieldKind.PushButton || k == FormFieldKind.Unknown) continue;
                    if (k == FormFieldKind.CheckBox || k == FormFieldKind.Radio) { SetButton(f, (dv as CosName)?.Value ?? "Off", null); continue; }
                    f["V"] = dv; f["RV"] = null; f["I"] = null; Cos.Touch(f);
                    foreach (var w in WidgetsOf(f)) DrawField(w, fonts);
                }
                fonts.Finish();
            });
        }

        void IPdfForms.Flatten()
        {
            Require(PdfPermissions.Modify, "flattening the form");
            Edit("Flatten form", Change(ChangeKind.FormFields), FlattenForm, Change(ChangeKind.Page));
        }
        private void FlattenForm()
        {
            var fonts = new FontSet(Cos);
            for (int i = 0, n = AllPages().Count; i < n; i++)
            {
                foreach (var a in AnnotDicts(i)) if (Cos.Name(a.Value, "Subtype") == "Widget" && Cos.Dict(a.Value, "AP") == null) Draw(a.Value, fonts);
                FlattenPage(i, d => Cos.Name(d, "Subtype") == "Widget");
            }
            fonts.Finish();
            var cat = Cos.Catalog; cat["AcroForm"] = null; Cos.Touch(cat);
        }

        // ------------------------------------------------------------ appearances

        /// <summary>NeedAppearances asks viewers to redraw everything, which would replace our appearances. Draw what is missing and clear it.</summary>
        private void CompleteAppearances(FontSet fonts)
        {
            var form = AcroForm;
            if (form == null || !Cos.Bool(form, "NeedAppearances")) return;
            foreach (var f in AllFields()) foreach (var w in WidgetsOf(f)) if (Cos.Dict(w, "AP") == null) Draw(w, fonts);
            form["NeedAppearances"] = null; Cos.Touch(form);
        }
        private void Draw(CosDict w, FontSet fonts)
        {
            var k = FieldKind(w);
            if (k == FormFieldKind.Text || k == FormFieldKind.ComboBox || k == FormFieldKind.ListBox) DrawField(w, fonts);
            else if (k == FormFieldKind.CheckBox || k == FormFieldKind.Radio)
            {
                var on = DrawButton(w, k == FormFieldKind.Radio);
                if (w["AS"] == null) w.SetName("AS", ValueText(FieldAttr(w, "V")) == on ? on : "Off");
            }
        }

        private void Frame(CosDict w, out double fw, out double fh, out Mx matrix, out double bw, StringBuilder ops, bool round)
        {
            var rect = Box.From(Cos.Nums(w, "Rect")); var mk = Cos.Dict(w, "MK"); int r = ((Cos.Int(mk, "R") / 90 % 4) + 4) % 4;
            fw = r % 2 == 0 ? rect.W : rect.H; fh = r % 2 == 0 ? rect.H : rect.W;
            matrix = r == 1 ? new Mx(0, 1, -1, 0, rect.W, 0) : r == 2 ? new Mx(-1, 0, 0, -1, rect.W, rect.H) : r == 3 ? new Mx(0, -1, 1, 0, 0, rect.H) : Mx.Identity;
            var bg = ReadColor(mk, "BG"); var bc = ReadColor(mk, "BC"); var bs = Cos.Dict(w, "BS"); var border = Cos.Nums(w, "Border");
            bw = bs != null ? Cos.Num(bs, "W", 1) : border != null && border.Length >= 3 ? border[2] : 1;
            if (bc == null) { if (bg != null && ops != null) ops.Append(Rgb(bg.Value, false)).Append(Shape(0, fw, fh, round)).Append("f\n"); return; }
            if (ops == null) return;
            if (bg != null) ops.Append(Rgb(bg.Value, false)).Append(Shape(0, fw, fh, round)).Append("f\n");
            if (bw <= 0) return;
            ops.Append(Rgb(bc.Value, true)).Append(Mx.N(bw)).Append(" w ");
            var style = Cos.Name(bs, "S");
            if (style == "D") ops.Append("[3] 0 d ");
            if (style == "U") ops.Append("0 " + Mx.N(bw / 2) + " m " + Mx.N(fw) + " " + Mx.N(bw / 2) + " l S\n"); else ops.Append(Shape(bw / 2, fw, fh, round)).Append("S\n");
            if (style == "D") ops.Append("[] 0 d ");
        }
        private static string Shape(double inset, double w, double h, bool round) => round ? Ellipse(w / 2, h / 2, Math.Max(.1, Math.Min(w, h) / 2 - inset), Math.Max(.1, Math.Min(w, h) / 2 - inset))
            : Mx.N(inset) + " " + Mx.N(inset) + " " + Mx.N(Math.Max(0, w - 2 * inset)) + " " + Mx.N(Math.Max(0, h - 2 * inset)) + " re ";

        /// <summary>Font family that a /DA resource name stands for.</summary>
        private string DaFamily(string res)
        {
            var bf = Cos.Name(Cos.Dict(Cos.Dict(Cos.Dict(AcroForm, "DR"), "Font"), res ?? ""), "BaseFont");
            if (bf == null || bf == "ZapfDingbats" || bf == "Symbol") return FontNames.FromResource(res);
            return bf;
        }

        private void DrawField(CosDict w, FontSet fonts)
        {
            var kind = FieldKind(w); int ff = CosDocument.ToInt(FieldAttr(w, "Ff")), q = CosDocument.ToInt(FieldAttr(w, "Q")), max = CosDocument.ToInt(FieldAttr(w, "MaxLen"));
            var f = FieldOf(w); var o = new StringBuilder();
            Frame(w, out var fw, out var fh, out var matrix, out var bw, o, false);
            ParseDa((FieldAttr(w, "DA") as CosString ?? Cos.Get(AcroForm, "DA") as CosString)?.Text, out var res, out var size, out var color, out _);
            var family = DaFamily(res); double pad = Math.Max(2, 2 * bw), iw = Math.Max(1, fw - 2 * pad), ih = Math.Max(1, fh - 2 * bw);
            string text = ValueText(FieldAttr(w, "V")) ?? "";
            var opts = kind == FormFieldKind.Text ? null : OptionsOf(f);
            if (kind == FormFieldKind.ComboBox) { int i = opts.FindIndex(x => x.Key == text); if (i >= 0) text = opts[i].Value; }
            if ((ff & FfPassword) != 0 && kind == FormFieldKind.Text) text = new string('*', text.Length);
            bool multi = kind == FormFieldKind.Text && (ff & FfMultiline) != 0;

            o.Append("/Tx BMC\nq ").Append(Shape(bw, fw, fh, false)).Append("W n\n");
            if (kind == FormFieldKind.ListBox)
            {
                if (size <= 0) size = 12;
                double lh = size * FontSet.LineHeight, y = fh - bw; var sel = new HashSet<int>(SelectedOf(f, opts));
                int top = Math.Max(0, Math.Min(Cos.Int(f, "TI"), opts.Count - 1));
                if (sel.Count > 0 && (sel.Min() < top || sel.Min() >= top + (int)(ih / lh))) top = Math.Max(0, sel.Min());
                for (int i = top; i < opts.Count && y > bw; i++, y -= lh)
                {
                    if (sel.Contains(i)) o.Append(".6 .757 .855 rg ").Append(Mx.N(bw)).Append(' ').Append(Mx.N(y - lh)).Append(' ').Append(Mx.N(fw - 2 * bw)).Append(' ').Append(Mx.N(lh)).Append(" re f\n");
                    o.Append(Rgb(color ?? Color.Black, false));
                    FontSet.Show(o, fonts.Layout(opts[i].Value, family, size, 0)[0], size, pad, y - size * FontSet.Ascent);
                }
            }
            else if (text.Length > 0)
            {
                o.Append(Rgb(color ?? Color.Black, false));
                List<TextLine> lines;
                if (multi)
                {
                    if (size <= 0) { size = 12; while (size > 4 && fonts.Layout(text, family, size, iw).Count * size * FontSet.LineHeight > ih - 2) size -= .5; }
                    lines = fonts.Layout(text, family, size, iw);
                }
                else
                {
                    if (size <= 0)
                    {
                        size = Math.Max(4, Math.Min(12, ih / FontSet.LineHeight));
                        double tw = fonts.Measure(text, family, size); if (tw > iw) size = Math.Max(4, size * iw / tw);
                    }
                    lines = null;
                }
                double y = multi ? fh - bw - 1 - size * FontSet.Ascent : fh / 2 - size * .3465;
                if (!multi && (ff & FfComb) != 0 && max > 0)
                {
                    double cell = fw / max; int start = q == 2 ? max - text.Length : q == 1 ? (max - text.Length) / 2 : 0;
                    for (int i = 0; i < text.Length; i++) { var l = fonts.Layout(text[i].ToString(), family, size, 0)[0]; FontSet.Show(o, l, size, (start + i + .5) * cell - l.Width / 2, y); }
                }
                else foreach (var l in lines ?? fonts.Layout(text.Replace('\n', ' '), family, size, 0))
                {
                    FontSet.Show(o, l, size, q == 1 ? (fw - l.Width) / 2 : q == 2 ? fw - pad - l.Width : pad, y);
                    y -= size * FontSet.LineHeight;
                }
            }
            o.Append("Q\nEMC\n");
            var r = new CosDict(); if (fonts.TakeResources() is CosDict fd) r["Font"] = fd;
            w["AP"] = new CosDict().Set("N", AddForm(o.ToString(), new Box(0, 0, fw, fh), matrix, r));
            Cos.Touch(w);
        }

        /// <summary>Creates on and off appearances for a check box or radio button that has none. Returns the on state.</summary>
        private string DrawButton(CosDict w, bool radio)
        {
            var f = FieldOf(w); string on = null;
            var v = ValueText(FieldAttr(w, "V")); int index = WidgetsOf(f).IndexOf(w);
            if (radio) on = index.ToString(); else on = !string.IsNullOrEmpty(v) && v != "Off" ? v : "Yes";
            var off = new StringBuilder(); Frame(w, out var fw, out var fh, out var m, out var bw, off, radio);
            var mark = new StringBuilder(off.ToString()); double s = Math.Min(fw, fh), x = (fw - s) / 2, y = (fh - s) / 2;
            string P(double a, double b) => Mx.N(Math.Round(x + a * s, 3)) + " " + Mx.N(Math.Round(y + b * s, 3)) + " ";
            if (radio) mark.Append("0 g ").Append(Ellipse(fw / 2, fh / 2, s * .24, s * .24)).Append("f\n");
            else mark.Append("0 G ").Append(Mx.N(s * .11)).Append(" w 1 J 1 j ").Append(P(.22, .5)).Append("m ").Append(P(.42, .27)).Append("l ").Append(P(.78, .74)).Append("l S\n");
            var box = new Box(0, 0, fw, fh);
            w["AP"] = new CosDict().Set("N", new CosDict().Set(on, AddForm(mark.ToString(), box, m, null)).Set("Off", AddForm(off.ToString(), box, m, null)));
            Cos.Touch(w);
            return on;
        }

        // ------------------------------------------------------------ data exchange

        void IPdfForms.ExportData(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".fdf" && ext != ".csv") throw new PdfException("Form data can be exported as .fdf or .csv.");
            Require(PdfPermissions.Copy | PdfPermissions.FillForms, "exporting form data");
            var data = Read(() =>
            {
                var fields = AllFields().Where(f => { var k = FieldKind(f); return k != FormFieldKind.PushButton && k != FormFieldKind.Signature && k != FormFieldKind.Unknown; }).ToList();
                if (ext == ".csv")
                {
                    string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
                    var sb = new StringBuilder("\uFEFF\"Field\",\"Value\"\r\n");
                    foreach (var f in fields) sb.Append(Q(FieldName(f))).Append(',').Append(Q(ValueText(FieldAttr(f, "V")))).Append("\r\n");
                    return Encoding.UTF8.GetBytes(sb.ToString());
                }
                var root = new CosArray();
                foreach (var f in fields)
                {
                    var level = root; CosDict node = null;
                    foreach (var part in FieldName(f).Split('.'))
                    {
                        node = level.Items.Cast<CosDict>().FirstOrDefault(d => ((CosString)d["T"]).Text == part);
                        if (node == null) { node = new CosDict().SetText("T", part); level.Add(node); }
                        var kids = node["Kids"] as CosArray; if (kids == null) node["Kids"] = kids = new CosArray();
                        level = kids;
                    }
                    var v = FieldAttr(f, "V");
                    node["V"] = v is CosArray a ? new CosArray(a.Items.Select(x => Cos.Resolve(x))) : v is CosStream ? new CosString(ValueText(v)) : v ?? (FieldKind(f) == FormFieldKind.CheckBox || FieldKind(f) == FormFieldKind.Radio ? (object)new CosName("Off") : new CosString(""));
                }
                void Prune(CosArray a) { foreach (CosDict d in a.Items) if (d["Kids"] is CosArray k) { if (k.Count == 0) d["Kids"] = null; else Prune(k); } }
                Prune(root);
                var ms = new MemoryStream(); var w = new CosOutput(ms);
                w.Raw("%FDF-1.2\n%\u00E2\u00E3\u00CF\u00D3\n1 0 obj\n");
                w.Object(new CosDict().SetName("Type", "Catalog").Set("FDF", new CosDict().Set("Fields", root)), null, null);
                w.Raw("\nendobj\ntrailer\n<</Root 1 0 R>>\n%%EOF\n"); w.Flush();
                return ms.ToArray();
            });
            WriteFile(path, data);
        }
        internal static void WriteFile(string path, byte[] data)
        {
            path = Path.GetFullPath(path);
            var temp = path + ".~lf" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try { File.WriteAllBytes(temp, data); Replace(temp, path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { try { File.Delete(temp); } catch (Exception) { } throw new PdfException("The file could not be saved: " + e.Message, e); }
        }

        void IPdfForms.ImportData(string path)
        {
            Require(PdfPermissions.FillForms | PdfPermissions.Annotate | PdfPermissions.Modify, "filling in forms");
            var b = ReadUserFile(path);
            if (CosDocument.IndexOf(b.Length > 1024 ? b.Take(1024).ToArray() : b, "%FDF-", 0) < 0) throw new PdfException("This is not a form data file (.fdf).");
            var objects = new Dictionary<int, object>(); CosDict fdf = null;
            try
            {
                var lx = new CosLexer(b, 0, b.Length, true); object p2 = null, p1 = null, o;
                while ((o = lx.Read()) != CosLexer.Eof)
                {
                    if (o is CosKeyword k && k.Value == "obj" && p2 is long n) { o = lx.Read(); objects[(int)n] = o; if (o is CosDict d && d["FDF"] != null) fdf = d; }
                    p2 = p1; p1 = o;
                }
            }
            catch (CosDamagedException e) { throw new PdfException("The form data file is damaged.", e); }
            object R(object x) { for (int i = 0; i < 10 && x is CosRef r; i++) x = objects.TryGetValue(r.Num, out var v) ? v : null; return x; }
            var values = new Dictionary<string, object>();
            void Walk(CosArray a, string prefix, int depth)
            {
                if (a == null || depth > 40) return;
                foreach (var x in a.Items)
                    if (R(x) is CosDict d)
                    {
                        var name = prefix + (R(d["T"]) as CosString)?.Text;
                        if (R(d["V"]) is object v) values[name] = v is CosArray va ? new CosArray(va.Items.Select(R)) : v;
                        Walk(R(d["Kids"]) as CosArray, name + ".", depth + 1);
                    }
            }
            Walk(R((R(fdf?["FDF"]) as CosDict)?["Fields"]) as CosArray, "", 0);
            if (values.Count == 0) throw new PdfException("The file contains no field values.");
            Edit("Import form data", Change(ChangeKind.FormFields), () =>
            {
                var fonts = new FontSet(Cos); CompleteAppearances(fonts);
                foreach (var f in AllFields())
                {
                    if (!values.TryGetValue(FieldName(f), out var v)) continue;
                    var w = WidgetsOf(f).FirstOrDefault(); if (w == null) continue;
                    switch (FieldKind(w))
                    {
                        case FormFieldKind.Text: SetTextValue(f, w, ValueText(v), fonts); break;
                        case FormFieldKind.CheckBox: case FormFieldKind.Radio:
                            var s = ValueText(v);
                            if (s == "Off" || string.IsNullOrEmpty(s)) SetButton(f, "Off", null); else if (WidgetsOf(f).Any(x => OnState(x) == s)) SetButton(f, s, null);
                            break;
                        case FormFieldKind.ComboBox: case FormFieldKind.ListBox:
                            var o = OptionsOf(f); var names = v is CosArray a ? a.Items.Select(ValueText).ToList() : new List<string> { ValueText(v) };
                            var idx = names.Select(n => o.FindIndex(x => x.Key == n)).Where(i => i >= 0).ToArray();
                            if (idx.Length == names.Count) SetChoice(f, w, idx, null, fonts); else if (names.Count == 1) try { SetChoice(f, w, null, names[0], fonts); } catch (PdfException) { }
                            break;
                    }
                }
                fonts.Finish();
            });
        }
    }
}
