using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Leafline.App
{
    internal sealed class FileSettings : AppSettings
    {
        /// <summary>Per-user data folder. LEAFLINE_DATA overrides it (portable use, tests).</summary>
        public static readonly string Folder = Environment.GetEnvironmentVariable("LEAFLINE_DATA") is string s && s.Length > 0
            ? s : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Leafline PDF");
        readonly string path = Path.Combine(Folder, "settings.ini");
        readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
        bool dirty;

        public FileSettings()
        {
            try
            {
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) values[line.Substring(0, eq)] = Unescape(line.Substring(eq + 1));
                }
            }
            catch { }
        }
        static string Unescape(string v)
        {
            if (v.IndexOf('\\') < 0) return v;
            var sb = new StringBuilder(v.Length);
            for (int i = 0; i < v.Length; i++)
                if (v[i] == '\\' && i + 1 < v.Length) sb.Append(v[++i] == 'n' ? '\n' : v[i]); else sb.Append(v[i]);
            return sb.ToString();
        }
        public override string Get(string key, string fallback = null) => values.TryGetValue(key, out var v) ? v : fallback;
        public override void Set(string key, string value)
        {
            if (value == null) { dirty |= values.Remove(key); return; }
            if (values.TryGetValue(key, out var old) && old == value) return;
            values[key] = value; dirty = true;
        }
        public bool Flag(string key, bool fallback) { var v = Get(key); return v == null ? fallback : v == "1"; }
        public void SetFlag(string key, bool value) => Set(key, value ? "1" : "0");
        public int Int(string key, int fallback) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        public void SetInt(string key, int value) => Set(key, value.ToString(CultureInfo.InvariantCulture));
        public string[] List(string key) => (Get(key) ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
        public void SetList(string key, IEnumerable<string> v) => Set(key, string.Join("|", v)); // '|' cannot occur in a path

        public void Save()
        {
            if (!dirty) return;
            try
            {
                Directory.CreateDirectory(Folder);
                var temp = path + ".tmp";
                File.WriteAllLines(temp, values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n")), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
                dirty = false;
            }
            catch { } // settings are never worth an error message
        }

        // ---- recent files ----
        public string[] Recent => List("recent");
        public void AddRecent(string file)
        {
            var l = Recent.Where(p => !string.Equals(p, file, StringComparison.OrdinalIgnoreCase)).ToList();
            l.Insert(0, file); SetList("recent", l.Take(Math.Max(1, Int("recentCount", 20))));
        }
        public void RemoveRecent(string file) => SetList("recent", Recent.Where(p => !string.Equals(p, file, StringComparison.OrdinalIgnoreCase)));

        // ---- last view per file: "path?page,zoom,mode,layout,x,y" ----
        public string LastView(string file) => List("views").FirstOrDefault(v => v.StartsWith(file + "?", StringComparison.OrdinalIgnoreCase))?.Substring(file.Length + 1);
        public void SetLastView(string file, string view)
        {
            var l = List("views").Where(v => !v.StartsWith(file + "?", StringComparison.OrdinalIgnoreCase)).ToList();
            l.Insert(0, file + "?" + view); SetList("views", l.Take(100));
        }
    }
}
