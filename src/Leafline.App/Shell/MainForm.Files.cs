using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    partial class MainForm
    {
        readonly List<string> closed = new List<string>(); bool closing; Timer recovery;

        /// <summary>Replaceable for tests: questions, the save dialog and passwords.</summary>
        internal Func<string, string, MessageBoxButtons, DialogResult> AskUser; internal Func<string, string> AskPath; internal Func<string> AskPassword;
        DialogResult Question(string text, string caption, MessageBoxButtons buttons) => AskUser != null ? AskUser(text, caption, buttons) : offscreen ? DialogResult.No : MessageBox.Show(this, text, caption, buttons, MessageBoxIcon.Question);

        // ---------- open ----------
        internal void OpenWithDialog()
        {
            using (var d = new OpenFileDialog { Title = "Open PDF", Filter = "PDF files (*.pdf)|*.pdf|All files (*.*)|*.*", Multiselect = true })
            {
                if (Document?.FilePath != null) d.InitialDirectory = Path.GetDirectoryName(Document.FilePath);
                if (d.ShowDialog(this) == DialogResult.OK) foreach (var f in d.FileNames) OpenFile(f);
            }
        }
        public void OpenFile(string path) => Open(path, null);
        /// <summary>Opening already started by Program, in parallel with building the window.</summary>
        internal Task<IPdfDocument> Early; internal string EarlyPath;

        internal bool Open(string path, string state)
        {
            try { path = Path.GetFullPath(path); } catch (Exception e) { ShowError(e.Message); return false; }
            int i = tabs.Tabs.FindIndex(t => string.Equals(t.Document.FilePath, path, StringComparison.OrdinalIgnoreCase)); if (i >= 0) { Activate(i); return true; }
            var doc = Read(path); if (doc == null) return false;
            Preferences.AddRecent(path); var tab = AddTab(doc, Path.GetFileName(path));
            var last = state == null && Preferences.Flag("restoreView", true) ? Preferences.LastView(path) : null;
            if (state != null) tab.View.LoadState(state); else if (!string.IsNullOrEmpty(last)) tab.View.LoadState(last, false); else InitialView(tab);
            Announce(tab); return true;
        }
        void InitialView(DocumentTab t)
        {
            PdfInitialView v; try { v = t.Document.GetInitialView(); } catch (Exception e) { Debug.WriteLine(e); return; }
            t.View.SetInitial(v); if (readMode || fullScreen) return;
            switch (v.PageMode) { case "UseOutlines": t.Nav.Show("bookmarks", false); break; case "UseThumbs": t.Nav.Show("pages", false); break; case "UseOC": t.Nav.Show("layers", false); break; case "UseAttachments": t.Nav.Show("attachments", false); break; case "UseNone": t.Nav.Show(""); break; }
        }
        IPdfDocument Read(string path)
        {
            string password = null; var early = path == EarlyPath ? Early : null; Early = null;
            while (true)
            {
                try
                {
                    IPdfDocument doc = null; string pw = password;
                    if (!RunWithProgress("Opening " + Path.GetFileName(path), (p, ct) => { doc = early != null ? early.GetAwaiter().GetResult() : PdfEngine.Open(path, pw); if (ct.IsCancellationRequested) { doc.Dispose(); ct.ThrowIfCancellationRequested(); } })) return null;
                    return doc;
                }
                catch (PdfOpenException e) when (e.Error == PdfOpenError.PasswordRequired || e.Error == PdfOpenError.WrongPassword)
                {
                    early = null; if (AskPassword != null) { password = AskPassword(); if (password == null) return null; continue; } if (offscreen) { ShowError(e.Message); return null; }
                    using (var d = new PasswordDialog(Path.GetFileName(path), e.Error == PdfOpenError.WrongPassword || password != null)) { if (d.ShowDialog(this) != DialogResult.OK) return null; password = d.Password; }
                }
                catch (PdfOpenException e)
                {
                    if (e.Error == PdfOpenError.FileNotFound && Preferences.Recent.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        if (!offscreen && MessageBox.Show(this, "The file was not found:\n" + path + "\n\nRemove it from the recent files?", "Leafline PDF", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) { Preferences.RemoveRecent(path); home?.RefreshList(); }
                    }
                    else ShowError(Path.GetFileName(path) + "\n\n" + e.Message);
                    return null;
                }
                catch (Exception e) { ShowError(Path.GetFileName(path) + " could not be opened.\n\n" + e.Message); return null; }
            }
        }
        public void OpenDocument(IPdfDocument doc, string title) { AddTab(doc, title); }
        DocumentTab AddTab(IPdfDocument doc, string title)
        {
            var t = new DocumentTab(this, doc, title) { Visible = false }; Theme.Apply(t); t.Nav.ApplyTheme(); t.BackColor = Theme.Current.Window; body.Controls.Add(t); tabs.Tabs.Add(t);
            t.View.SetInitial((PageArrangement)Preferences.Int("arrangement", 1), Preferences.Flag("cover", false), (ZoomMode)Preferences.Int("zoomMode", (int)ZoomMode.FitWidth), Preferences.Int("zoom", 100) / 100f); t.View.ColorMode = (PageColorMode)Preferences.Int("pageColors", 0);
            t.View.ViewChanged += () => { if (t == Tab) ViewMoved(); }; t.View.SelectionChanged += () => { if (t == Tab) RefreshCommands(); }; t.View.ToolChanged += (s, e) => { if (t == Tab) { RefreshCommands(); SetStatus(t.View.Tool?.Name ?? ""); } };
            if (readMode || fullScreen) t.Nav.SetVisible(false); Activate(tabs.Tabs.Count - 1); t.View.ActivateDefaultTool();
            if (Preferences.Flag("openPane", false)) t.Nav.Show(Preferences.Get("pane.last", "pages")); return t;
        }
        /// <summary>Things worth knowing about a file that was just opened. Read off the UI thread, after the first page.</summary>
        void Announce(DocumentTab t)
        {
            bool started = false; var wait = new Timer { Interval = 2500 }; void Begin() { if (started) return; started = true; wait.Dispose(); if (!t.IsDisposed) Inspect(t); }
            wait.Tick += (s, e) => Begin(); wait.Start(); t.View.SharpTile += Begin; // the first page comes first
        }
        void Inspect(DocumentTab t)
        {
            var doc = t.Document; Task.Run(() =>
            {
                try
                {
                    bool repaired = doc.WasRepaired, signed = doc.HasSignatures, form = doc.Forms.HasForm, xfa = form && doc.Forms.HasXfa, locked = doc.IsEncrypted && !doc.IsOwnerUnlocked && doc.Permissions != PdfPermissions.All, files = doc.Attachments.Get().Count > 0;
                    t.Post(() =>
                    {
                        if (repaired) t.ShowBanner("This file is damaged and was repaired for viewing. Something may be missing. Saving asks for a new name, so the original stays as it is.", "Save as…", () => { if (t == Tab) SaveTab(t, true); }); else if (signed) t.ShowBanner("This document has a digital signature.", "Show signatures", () => t.Nav.Show("signatures")); else if (xfa) t.ShowBanner("This form uses a format (XFA) that is only partly supported."); else if (locked) t.ShowBanner("Some actions are restricted by the author of this document.", "Details", () => Run("file.properties"));
                        else if (form && (doc.Permissions & PdfPermissions.FillForms) != 0) t.ShowBanner("This document contains a form. Click a field to fill it in.");
                        if (files && t.Nav.Open == "" && !readMode && !fullScreen && Preferences.Flag("openAttachments", true)) t.Nav.Show("attachments"); RefreshCommands();
                    });
                }
                catch (Exception e) { Debug.WriteLine(e); }
            });
        }

        // ---------- save ----------
        internal bool SaveTab(DocumentTab t, bool ask)
        {
            t.View.CommitEditor(); var doc = t.Document; string path = doc.FilePath; int seen = t.MarksAccepted; if (!Tools.RedactOps.ConfirmMarks(this, doc, "Saving", ref seen) || doc.IsModified && !ConfirmSignatureChange(t)) return false; t.MarksAccepted = seen;
            bool repaired = doc.WasRepaired && !t.RepairSaved && path != null; // the repair may have lost something: never replace the damaged original without asking
            if (ask || path == null || t.RecoveredFrom != null || repaired || IsTemporary(path) || IsReadOnly(path)) { path = AskSavePath(t, SuggestedPath(t, path, repaired), repaired ? "Save the repaired document as" : "Save as"); if (path == null) return false; }
            if (!ask && !File.Exists(path) && !Directory.Exists(Path.GetDirectoryName(path))) { ShowError("The folder no longer exists. Choose another place."); return SaveTab(t, true); }
            try
            {
                if (!RunWithProgress("Saving " + Path.GetFileName(path), (p, ct) => doc.Save(path))) return false;
                t.RepairSaved = true; t.RecoveredFrom = null; t.TouchFile(); DropRecovery(t); Preferences.AddRecent(path); UpdateTitle(); RefreshCommands(); SetStatus("Saved " + path); return true;
            }
            catch (Exception e) { ShowError("The file was not saved. Your changes are still open and the file on disk is untouched.\n\n" + e.Message); return false; }
        }
        internal static string SuggestedPath(DocumentTab t, string path, bool repaired)
        {
            var p = t.RecoveredFrom ?? (path == null || IsTemporary(path) ? t.FileName : path); if (!repaired) return p;
            var name = Path.GetFileNameWithoutExtension(p) + "_repaired.pdf"; return Path.IsPathRooted(p) ? Path.Combine(Path.GetDirectoryName(p), name) : name;
        }
        static bool IsReadOnly(string p) { try { return File.Exists(p) && (File.GetAttributes(p) & FileAttributes.ReadOnly) != 0; } catch { return false; } }
        static bool IsTemporary(string p) => p.StartsWith(Path.Combine(Path.GetTempPath(), "LeaflinePDF"), StringComparison.OrdinalIgnoreCase) || p.StartsWith(RecoveryFolder, StringComparison.OrdinalIgnoreCase);
        string AskSavePath(DocumentTab t, string suggestion, string title)
        {
            if (AskPath != null) return AskPath(suggestion);
            using (var d = new SaveFileDialog { Title = title, Filter = "PDF files (*.pdf)|*.pdf", DefaultExt = "pdf", AddExtension = true, OverwritePrompt = true, FileName = Path.GetFileName(suggestion) })
            {
                if (Path.IsPathRooted(suggestion)) d.InitialDirectory = Path.GetDirectoryName(suggestion); if (d.ShowDialog(this) != DialogResult.OK) return null;
                if (tabs.Tabs.Any(o => o != t && string.Equals(o.Document.FilePath, d.FileName, StringComparison.OrdinalIgnoreCase))) { ShowError("That file is open in another tab. Close it first or choose another name."); return null; }
                return d.FileName;
            }
        }
        void SaveCopy()
        {
            Tab.View.CommitEditor(); var doc = Tab.Document; if (!Tools.RedactOps.ConfirmMarks(this, doc, "Saving a copy")) return; var name = Path.GetFileNameWithoutExtension(Tab.FileName) + " (copy).pdf"; var path = AskSavePath(null, doc.FilePath == null ? name : Path.Combine(Path.GetDirectoryName(doc.FilePath), name), "Save a copy"); if (path == null) return;
            if (RunWithProgress("Saving a copy", (p, ct) => doc.SaveCopy(path, null, p, ct))) SetStatus("Copy saved to " + path);
        }
        void Revert()
        {
            var t = Tab; if (t.Document.FilePath == null || MessageBox.Show(this, "Discard all changes since the last save?", "Revert", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return; Reload(t);
        }
        void Reload(DocumentTab t)
        {
            var path = t.Document.FilePath; var state = t.View.SaveState(); int index = tabs.Tabs.IndexOf(t); var pane = t.Nav.Open; Remove(t); if (!Open(path, state)) return;
            var n = Tab; tabs.Tabs.Remove(n); tabs.Tabs.Insert(Math.Min(index, tabs.Tabs.Count), n); tabs.Active = tabs.Tabs.IndexOf(n); if (pane != "") n.Nav.Show(pane);
        }

        // ---------- close ----------
        internal bool CloseTab(DocumentTab t)
        {
            t.View.CommitEditor();
            if (t.Unsaved)
            {
                Activate(tabs.Tabs.IndexOf(t)); var r = Question(t.RecoveredFrom != null ? "“" + t.FileName + "” was recovered and is not saved yet. Save it?\n\nIf you choose No, the recovered copy is deleted." : "Save changes to “" + t.FileName + "”?", "Leafline PDF", MessageBoxButtons.YesNoCancel);
                if (r == DialogResult.Cancel || (r == DialogResult.Yes && !SaveTab(t, false))) return false;
            }
            Remove(t); return true;
        }
        void Remove(DocumentTab t)
        {
            var path = t.Document.FilePath; if (fullScreen && t == Tab) ToggleFullScreen(); Remember(t); if (path != null) { closed.Remove(path); closed.Add(path); } DropRecovery(t);
            int i = tabs.Tabs.IndexOf(t); bool was = t == Tab; tabs.Tabs.RemoveAt(i);
            if (was) { if (!closing) Activate(Math.Min(i, tabs.Tabs.Count - 1)); else { Tab = null; } } else tabs.Active = Tab == null ? -1 : tabs.Tabs.IndexOf(Tab);
            body.Controls.Remove(t); t.Dispose();
        }
        void Remember(DocumentTab t) { if (t.Document.FilePath != null && !IsTemporary(t.Document.FilePath)) Preferences.SetLastView(t.Document.FilePath, t.View.SaveState()); }
        void ReopenClosed() { if (closed.Count == 0) return; var p = closed[closed.Count - 1]; closed.RemoveAt(closed.Count - 1); OpenFile(p); }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e); if (e.Cancel || closing) return; foreach (var t in tabs.Tabs.ToArray()) t.View.CommitEditor(); if (fullScreen) ToggleFullScreen();
            if (e.CloseReason == CloseReason.UserClosing && tabs.Tabs.Count > 1 && !offscreen && Preferences.Flag("confirmCloseTabs", true) && !ConfirmDialog.Ask(this, "Close all " + tabs.Tabs.Count + " open documents?", "Close all", "Do not ask again", () => Preferences.SetFlag("confirmCloseTabs", false))) { e.Cancel = true; return; }
            var session = tabs.Tabs.Select(t => t.Document.FilePath).Where(p => p != null && !IsTemporary(p)).ToArray(); var active = Tab?.Document.FilePath;
            foreach (var t in tabs.Tabs.ToArray()) if (t.Unsaved && !CloseTab(t)) { e.Cancel = true; return; }
            closing = true; foreach (var t in tabs.Tabs.ToArray()) { Remember(t); DropRecovery(t); } if (session.Length > 0) { Preferences.SetList("session", session); Preferences.Set("session.active", active); }
            SavePlacement(); if (!offscreen) Preferences.Save();
        }
        protected override void OnFormClosed(FormClosedEventArgs e) { Theme.Changed -= ApplyTheme; recovery?.Dispose(); statusTimer.Dispose(); foreach (var t in tabs.Tabs.ToArray()) { tabs.Tabs.Remove(t); t.Dispose(); } base.OnFormClosed(e); }
        internal void ReopenSession() { var active = Preferences.Get("session.active"); foreach (var f in Preferences.List("session")) if (File.Exists(f)) OpenFile(f); int i = tabs.Tabs.FindIndex(t => t.Document.FilePath == active); if (i >= 0) Activate(i); }

        // ---------- file changed by another program ----------
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e); var t = Tab; if (t?.Document.FilePath == null || t.FileTime == default || offscreen) return; DateTime now; try { now = File.GetLastWriteTimeUtc(t.Document.FilePath); } catch { return; }
            if (now == t.FileTime) return; t.FileTime = now;
            if (now.Year < 1700) { t.ShowBanner("This file was moved, renamed or deleted. It is still open here. Save it to keep a copy.", "Save as…", () => SaveTab(t, true)); return; }
            t.ShowBanner("This file was changed by another program." + (t.Document.IsModified ? " Reloading discards your changes." : ""), "Reload", () => Reload(t));
        }

        // ---------- crash recovery ----------
        internal static readonly string RecoveryFolder = Path.Combine(FileSettings.Folder, "recovery"); bool savingRecovery;
        void ScheduleRecovery()
        {
            if (offscreen || !tabs.Tabs.Any(t => t.Document.IsModified) || !Preferences.Flag("autosave", true)) return;
            if (recovery == null) { recovery = new Timer(); recovery.Tick += (s, e) => { recovery.Stop(); SaveRecovery(); }; }
            if (!recovery.Enabled) { recovery.Interval = Math.Max(1, Preferences.Int("autosaveMinutes", 3)) * 60000; recovery.Start(); }
        }
        static string NewRecoveryPath() => Path.Combine(RecoveryFolder, Process.GetCurrentProcess().Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".pdf");
        internal void SaveRecovery()
        {
            if (savingRecovery) return; var work = tabs.Tabs.Where(t => t.Document.IsModified).ToArray(); if (work.Length == 0) return; savingRecovery = true;
            Task.Run(() =>
            {
                foreach (var t in work)
                    try
                    {
                        Directory.CreateDirectory(RecoveryFolder); // The older copy goes only when the new one is complete.
                        string f = NewRecoveryPath(), old = t.RecoveryFile; t.Document.SaveCopy(f + ".tmp"); File.WriteAllText(f + ".txt", t.RecoveredFrom ?? t.Document.FilePath ?? t.FileName); File.Move(f + ".tmp", f);
                        t.RecoveryFile = f; if (old != null) Discard(old);
                    }
                    catch (Exception e) { Debug.WriteLine(e); }
                this.Post(() => { savingRecovery = false; foreach (var t in work) if (t.IsDisposed || !t.Unsaved) DropRecovery(t); });
            });
        }
        static void DropRecovery(DocumentTab t) { var f = t.RecoveryFile; t.RecoveryFile = null; if (f != null) Discard(f); }
        /// <summary>The engine may hold the file for a moment after its tab was closed.</summary>
        static void Discard(string f) => Task.Run(async () => { for (int i = 0; i < 20; i++) try { File.Delete(f); File.Delete(f + ".txt"); return; } catch { await Task.Delay(250); } });
        internal void OfferRecovery()
        {
            string[] files; try { files = Directory.Exists(RecoveryFolder) ? Directory.GetFiles(RecoveryFolder, "*.pdf").Where(f => !IsRunning(Path.GetFileName(f).Split('-')[0])).ToArray() : new string[0]; } catch { return; } if (files.Length == 0) return;
            string Origin(string f) { try { return File.ReadAllText(f + ".txt"); } catch { return "Untitled"; } }
            var answer = Question("Leafline PDF did not close normally. Unsaved changes were kept for:\n\n" + string.Join("\n", files.Take(8).Select(f => "• " + Path.GetFileName(Origin(f)))) + (files.Length > 8 ? "\n… and " + (files.Length - 8) + " more" : "") + "\n\nOpen the recovered copies? The original files were not changed.\n\nNo deletes the copies. Cancel keeps them and asks again next time.", "Recover documents", MessageBoxButtons.YesNoCancel);
            if (answer == DialogResult.No) { foreach (var f in files) Discard(f); return; } if (answer != DialogResult.Yes) return;
            foreach (var found in files)
            {
                // Under this process's number no other window offers it, and it is offered again if this one crashes too.
                var f = found; string origin = Origin(f); try { var own = NewRecoveryPath(); if (File.Exists(f + ".txt")) File.Copy(f + ".txt", own + ".txt"); File.Move(f, own); f = own; File.Delete(found + ".txt"); } catch (Exception e) { Debug.WriteLine(e); }
                var doc = Read(f); if (doc == null) continue; // wrong password or unreadable: the copy stays
                var t = AddTab(doc, Path.GetFileName(origin)); t.RecoveredFrom = origin; t.RecoveryFile = f; t.FileTime = default; UpdateTitle(); RefreshCommands();
                t.ShowBanner("Recovered copy of " + Path.GetFileName(origin) + ". Save it to keep it.", "Save as…", () => SaveTab(t, true));
            }
        }
        static bool IsRunning(string pid) { try { using (var p = Process.GetProcessById(int.Parse(pid))) return p.ProcessName.StartsWith("Leafline", StringComparison.OrdinalIgnoreCase); } catch { return false; } }
    }
}
