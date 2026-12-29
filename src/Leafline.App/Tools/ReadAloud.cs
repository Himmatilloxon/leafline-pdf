using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Speech.Synthesis;
using System.Windows.Forms;
using Leafline.App.Dialogs;
using Leafline.Core;

namespace Leafline.App.Tools
{
    public sealed class ReadAloudModule : IFeatureModule
    {
        private const string M = "View/Read Aloud"; private const Keys CS = Keys.Control | Keys.Shift;
        private static bool Allowed(IAppHost h) => h.Document != null && (h.Document.Permissions & (PdfPermissions.Copy | PdfPermissions.Accessibility)) != 0;
        public IEnumerable<AppCommand> GetCommands()
        {
            yield return Kit.Cmd("speak.page", "Read This &Page", M, 100, "speak", h => ReadAloud.Start(h, false), shortcut: CS | Keys.V, enabled: Allowed);
            yield return Kit.Cmd("speak.end", "Read to &End of Document", M, 101, "speak", h => ReadAloud.Start(h, true), shortcut: CS | Keys.B, enabled: Allowed);
            yield return Kit.Cmd("speak.selection", "Read &Selected Text", M, 102, "speak", h => ReadAloud.Selection(h), enabled: h => Allowed(h) && h.View?.TextSelection?.IsEmpty == false);
            yield return Kit.Cmd("speak.pause", "Pa&use or Resume", M, 200, "pause", h => ReadAloud.Pause(h), shortcut: CS | Keys.C, enabled: h => ReadAloud.Active);
            yield return Kit.Cmd("speak.stop", "S&top", M, 201, "stop", h => ReadAloud.Stop(h), shortcut: CS | Keys.E, enabled: h => ReadAloud.Active);
            yield return Kit.Cmd("speak.settings", "&Voice and Speed…", M, 300, null, h => ReadAloud.Voice(h), needsDocument: false);
        }
    }

    /// <summary>Reads pages with an installed Windows voice. System.Speech is loaded only when this is used.</summary>
    internal static class ReadAloud
    {
        public static bool Active { get; private set; }
        private static IDocumentView _view; private static int _page = -1; private static RectangleF[] _word;

        public static void Start(IAppHost h, bool toEnd) => Impl.Start(h, h.View.CurrentPage, toEnd, null);
        public static void Selection(IAppHost h) => Impl.Start(h, h.View.CurrentPage, false, h.View.TextSelection.GetText());
        public static void Pause(IAppHost h) { if (Active) Impl.Pause(h); }
        public static void Stop(IAppHost h) { if (Active) Impl.Stop(); h?.SetStatus(""); }
        public static void Voice(IAppHost h) => Impl.Voice(h);
        public static void PaintWord(Graphics g, IDocumentView view, int page, Func<RectangleF, RectangleF> map)
        {
            if (!Active || page != _page || _word == null || !ReferenceEquals(view, _view)) return;
            using (var b = new SolidBrush(Color.FromArgb(90, 255, 150, 0))) foreach (var r in _word) g.FillRectangle(b, map(r));
        }

        // Separate class so that System.Speech is not touched by the members above.
        private static class Impl
        {
            private static SpeechSynthesizer _s; private static bool _toEnd, _pages; private static IAppHost _host; private static int _run;
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static void Start(IAppHost h, int page, bool toEnd, string text)
            {
                if (Active) Stop(); _s = new SpeechSynthesizer();
                if (_s.GetInstalledVoices().Count(v => v.Enabled) == 0) { _s.Dispose(); throw new PdfException("Windows has no text-to-speech voice installed. Add one in Settings > Time & language > Speech."); }
                _host = h; _view = h.View; _toEnd = toEnd; _pages = text == null; int run = ++_run;
                var voice = h.Settings.Get("speak.voice"); if (voice != null) try { _s.SelectVoice(voice); } catch (ArgumentException) { /* voice was removed */ }
                _s.Rate = int.TryParse(h.Settings.Get("speak.rate", "0"), out int r) ? Math.Max(-10, Math.Min(10, r)) : 0; _s.SetOutputToDefaultAudioDevice(); Active = true;
                var s = _s; var win = h.Window; var view = _view;
                s.SpeakProgress += (o, e) => Kit.Post(win, () => { if (run == _run && _pages) Word(e.CharacterPosition, e.CharacterCount); });
                s.SpeakCompleted += (o, e) => Kit.Post(win, () => { if (run == _run && !e.Cancelled) Next(); });
                if (text != null) { _page = -1; _s.SpeakAsync(text); h.SetStatus("Reading the selection. Ctrl+Shift+C pauses, Ctrl+Shift+E stops."); } else Speak(page);
                h.RefreshCommands();
            }
            private static void Speak(int page)
            {
                int count; try { count = _view.Document.PageCount; } catch (ObjectDisposedException) { Stop(); return; }
                for (; page < count; page++)
                {
                    var t = _view.Document.Text.GetText(page); if (string.IsNullOrWhiteSpace(t)) { if (_toEnd) continue; Stop(); _host.SetStatus("This page has no text to read."); return; }
                    _page = page; if (_view.CurrentPage != page) _view.GoTo(page); _host.SetStatus("Reading page " + (page + 1) + ". Ctrl+Shift+C pauses, Ctrl+Shift+E stops.");
                    // Same length as the source, so that word positions still match; control characters upset some voices.
                    _s.SpeakAsync(new string(t.Select(c => char.IsControl(c) ? ' ' : c).ToArray())); return;
                }
                Stop(); _host.SetStatus("Finished reading.");
            }
            private static void Next() { if (_toEnd) Speak(_page + 1); else { Stop(); _host.SetStatus("Finished reading."); } }
            private static void Word(int start, int length)
            {
                if (_page < 0) return; if (!ReferenceEquals(_host.View, _view)) { Stop(); return; }
                try { _word = length > 0 ? _view.Document.Text.GetRects(_page, start, length) : null; _view.InvalidatePage(_page); } catch (Exception) { Stop(); }
            }
            public static void Pause(IAppHost h) { if (_s.State == SynthesizerState.Paused) { _s.Resume(); h.SetStatus("Reading."); } else { _s.Pause(); h.SetStatus("Paused. Ctrl+Shift+C continues."); } }
            public static void Stop()
            {
                _run++; Active = false; var s = _s; _s = null; int p = _page; _page = -1; _word = null; if (p >= 0 && !_view.Canvas.IsDisposed) _view.InvalidatePage(p); _view = null;
                if (s != null) { if (s.State == SynthesizerState.Paused) s.Resume(); s.SpeakAsyncCancelAll(); System.Threading.Tasks.Task.Run(() => s.Dispose()); }
                _host?.RefreshCommands();
            }
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static void Voice(IAppHost h)
            {
                using (var s = new SpeechSynthesizer()) using (var d = new FormDialog(h, "Read aloud", "Save"))
                {
                    var v = s.GetInstalledVoices().Where(x => x.Enabled).Select(x => x.VoiceInfo).ToList(); if (v.Count == 0) throw new PdfException("Windows has no text-to-speech voice installed. Add one in Settings > Time & language > Speech.");
                    var cur = h.Settings.Get("speak.voice"); var c = d.Choice("Voice", v.Select(x => x.Name + " (" + x.Culture.DisplayName + ")"), Math.Max(0, v.FindIndex(x => x.Name == cur)));
                    var r = d.Number("Speed (-10 to 10)", int.TryParse(h.Settings.Get("speak.rate", "0"), out int n) ? n : 0, -10, 10); d.Note("Use a voice in the language of the document."); if (!d.Run()) return;
                    h.Settings.Set("speak.voice", v[c.SelectedIndex].Name); h.Settings.Set("speak.rate", ((int)r.Value).ToString());
                }
            }
        }
    }
}
