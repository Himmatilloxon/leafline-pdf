using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>Filling fields in place. A real text box, combo box or list box lies over the field while it is edited.</summary>
    partial class PdfViewerControl
    {
        Control editor; PdfFormField editing, focusField; bool closing; int editorFont;
        internal bool HighlightFields => shell.Preferences.Flag("highlightFields", true);
        internal bool HasFormFields => infos.TryGetValue(current, out var i) && i.Fields.Count > 0 || focusField != null || editor != null;
        PdfFormField FieldAt(PageHit h) => h.IsValid && (tool == null || tool is HandTool) ? Info(h.Page)?.Fields.LastOrDefault(f => !f.ReadOnly && f.Kind != FormFieldKind.Unknown && f.Bounds.Contains(h.Point)) : null;

        void SetFocusField(PdfFormField f) { if (focusField == f) return; if (focusField != null) InvalidatePage(focusField.Page); focusField = f; if (f != null) InvalidatePage(f.Page); }
        bool MayFill()
        {
            if ((Document.Permissions & (PdfPermissions.FillForms | PdfPermissions.Annotate | PdfPermissions.Modify)) == 0) { shell.SetStatus("This document does not allow filling in forms."); return false; }
            return shell.ConfirmSignatureChange();
        }
        void Try(Action a) { try { a(); } catch (Exception e) { shell.ShowError(e.Message); } }

        void ClickField(PdfFormField f)
        {
            CloseEditor(true); SetFocusField(f);
            switch (f.Kind)
            {
                case FormFieldKind.CheckBox: if (MayFill()) Try(() => Document.Forms.SetChecked(f, !f.Checked)); break;
                case FormFieldKind.Radio: if (!f.Checked && MayFill()) Try(() => Document.Forms.SetChecked(f, true)); break;
                case FormFieldKind.Text: case FormFieldKind.ComboBox: case FormFieldKind.ListBox: if (MayFill()) OpenEditor(f); break;
                case FormFieldKind.PushButton: shell.SetStatus("Form buttons and scripts are not run."); break;
                case FormFieldKind.Signature: shell.SetStatus("Signature field. Use the Sign tools to sign this document."); break;
            }
        }
        void OpenEditor(PdfFormField f)
        {
            editing = f; editorFont = 0; var ink = Color.Black; var paper = Color.FromArgb(235, 243, 255);
            if (f.Kind == FormFieldKind.Text)
            {
                var t = new TextBox { Multiline = f.Multiline, BorderStyle = BorderStyle.None, Text = f.Value ?? "", UseSystemPasswordChar = f.Password, AcceptsReturn = f.Multiline, WordWrap = true };
                if (f.Multiline) t.Text = (f.Value ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
                if (f.MaxLength > 0) t.MaxLength = f.MaxLength; t.SelectAll(); editor = t;
            }
            else if (f.Kind == FormFieldKind.ComboBox)
            {
                var c = new ComboBox { DropDownStyle = f.Editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
                c.Items.AddRange((f.Options ?? new string[0]).Cast<object>().ToArray());
                if (f.SelectedIndices != null && f.SelectedIndices.Length > 0 && f.SelectedIndices[0] < c.Items.Count) c.SelectedIndex = f.SelectedIndices[0]; else if (f.Editable) c.Text = f.Value ?? "";
                c.SelectionChangeCommitted += (s, e) => this.Post(() => CloseEditor(true)); editor = c;
            }
            else
            {
                var l = new ListBox { SelectionMode = f.MultiSelect ? SelectionMode.MultiExtended : SelectionMode.One, BorderStyle = BorderStyle.None, IntegralHeight = false };
                l.Items.AddRange((f.Options ?? new string[0]).Cast<object>().ToArray());
                foreach (var i in f.SelectedIndices ?? new int[0]) if (i < l.Items.Count) l.SetSelected(i, true); editor = l;
            }
            editor.Name = "FormEditor"; editor.AccessibleName = string.IsNullOrEmpty(f.Tooltip) ? f.Name : f.Tooltip; editor.BackColor = paper; editor.ForeColor = ink; editor.Tag = "notheme";
            editor.PreviewKeyDown += (s, e) => { if (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Escape) e.IsInputKey = true; };
            editor.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Tab) { e.Handled = e.SuppressKeyPress = true; NextField(e.Shift ? -1 : 1); }
                else if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; CloseEditor(false); canvas.Focus(); }
                else if (e.KeyCode == Keys.Return && !(editing?.Multiline ?? false)) { e.Handled = e.SuppressKeyPress = true; CloseEditor(true); canvas.Focus(); }
            };
            editor.LostFocus += (s, e) => { if (s == editor) this.Post(() => { if (s == editor && !((Control)s).Focused) CloseEditor(true); }); };
            canvas.Controls.Add(editor); PlaceEditor(); editor.Focus();
            if (editor is ComboBox cb && !f.Editable) this.Post(() => { if (editor == cb) cb.DroppedDown = true; });
        }
        void PlaceEditor()
        {
            if (editor == null) return; var r = Rectangle.Round(PageToClient(editing.Page, editing.Bounds)); if (r.Width <= 0) return;
            double px = editing.FontSize > 0 ? editing.FontSize * Px1 : Math.Min(12 * Px1, (editing.Multiline || editor is ListBox ? 12 * Px1 : r.Height * 0.68));
            px = Math.Max(6, Math.Min(px, 400));
            if (editorFont != (int)px) { var old = editor.Font; editor.Font = new Font("Segoe UI", (float)px, GraphicsUnit.Pixel); editorFont = (int)px; }
            if (editor is TextBox t && !t.Multiline) { int h = t.PreferredHeight; r = new Rectangle(r.X + 2, r.Y + Math.Max(0, (r.Height - h) / 2), Math.Max(10, r.Width - 4), Math.Min(h, Math.Max(h, r.Height))); }
            if (editor.Bounds != r) editor.Bounds = r;
        }
        void CloseEditor(bool commit)
        {
            if (editor == null || closing) return; closing = true;
            var e = editor; var f = editing; editor = null; editing = null; bool focused = e.ContainsFocus;
            try
            {
                if (commit)
                    if (e is TextBox t) { if (t.Text.Replace("\r\n", "\n") != (f.Value ?? "").Replace("\r\n", "\n").Replace('\r', '\n')) Try(() => Document.Forms.SetText(f, t.Text)); }
                    else if (e is ComboBox c)
                    {
                        int i = c.SelectedIndex; bool same = f.SelectedIndices != null && f.SelectedIndices.Length == 1 && f.SelectedIndices[0] == i;
                        if (i >= 0) { if (!same) Try(() => Document.Forms.SetSelected(f, new[] { i })); } else if (f.Editable && c.Text != (f.Value ?? "")) Try(() => Document.Forms.SetText(f, c.Text));
                    }
                    else if (e is ListBox l) { var sel = l.SelectedIndices.Cast<int>().ToArray(); if (!sel.SequenceEqual(f.SelectedIndices ?? new int[0])) Try(() => Document.Forms.SetSelected(f, sel)); }
            }
            finally { closing = false; }
            if (focused && canvas.CanFocus) canvas.Focus();
            canvas.Controls.Remove(e); if (e.IsHandleCreated) this.Post(e.Dispose); else e.Dispose();
            canvas.Invalidate();
        }
        /// <summary>Applies whatever is being typed on the page or in a comment, so that closing, saving and printing include it.</summary>
        internal void CommitEditor() { CloseEditor(true); Tools.InPlaceEditor.CommitIn(this); Tools.NotePopup.CommitIn(Document); }

        /// <summary>Tab order: fields of the page, then the following pages.</summary>
        bool NextField(int direction)
        {
            var from = editing ?? focusField; CloseEditor(true); int page = from?.Page ?? current;
            try { if (!Document.Forms.HasForm) return false; } catch { return false; }
            IReadOnlyList<PdfFormField> Fields(int p) { try { return Document.Forms.GetPage(p); } catch { return new PdfFormField[0]; } }
            var list = Fields(page); int i = from == null ? (direction > 0 ? -1 : list.Count) : list.ToList().FindIndex(f => f.WidgetIndex == from.WidgetIndex && f.Name == from.Name);
            while (true)
            {
                i += direction;
                if (i < 0 || i >= list.Count)
                {
                    page += direction; if (page < 0 || page >= sizes.Length) return true; // stay on the last field
                    list = Fields(page); i = direction > 0 ? -1 : list.Count; continue;
                }
                var f = list[i]; if (f.ReadOnly || f.Kind == FormFieldKind.PushButton || f.Kind == FormFieldKind.Unknown) continue;
                Reveal(f.Page, f.Bounds); canvas.Focus(); SetFocusField(f);
                if (f.Kind == FormFieldKind.Text || f.Kind == FormFieldKind.ComboBox || f.Kind == FormFieldKind.ListBox) { if (MayFill()) OpenEditor(f); }
                return true;
            }
        }
    }
}
