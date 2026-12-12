using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace Crucible.Core
{
    // crucible.cfg in the mod folder: "key=value" lines, '#' comments, keys case-insensitive, CRLF or LF.
    // Sections are key prefixes ("recorder.sampler.enabled"). Checked for changes every 2 s (a cheap stat).
    //
    // Defaults: every key a part reads is listed in Cfg.Defaults - Core's own below, plus each class's
    // "public static readonly Cfg.Entry[] CfgDefaults" (collected by reflection, so a part brings its keys with it).
    // The first start writes the file from this table with a comment per key; later starts never overwrite it,
    // they only append keys that are missing (new parts / versions).
    public static class Cfg
    {
        public sealed class Entry
        {
            public readonly string Key, Value, Comment;
            public Entry(string key, string value, string comment) { Key = key; Value = value; Comment = comment; }
        }

        // Core's own keys (parts add theirs through CfgDefaults fields).
        public static readonly List<Entry> Defaults = new List<Entry>
        {
            new Entry("core.keep_sessions", "20", "keep the newest N session folders in logs/, older ones are deleted at start"),
            new Entry("core.detour_guard", "true", "repair Harmony 2.3.6 far-jump detours on Crucible's own patches (needed for patches to work)"),
            new Entry("core.exceptions", "true", "capture every mod's exceptions to exceptions.csv / events.csv"),
            new Entry("core.hotkey", "ctrl+alt+c", "show / hide the Crucible window"),
            new Entry("core.mark_key", "ctrl+alt+m", "add a mark to the logs (label typed in the Status tab, else 'mark N')"),
            new Entry("core.toasts", "true", "show short messages top-centre"),
            new Entry("ui.x", "60", "window position / size (saved by the window)"),
            new Entry("ui.y", "60", "window position"),
            new Entry("ui.w", "760", "window width"),
            new Entry("ui.h", "640", "window height"),
        };

        public static event Action Changed;
        public static string File => Path.Combine(Paths.Mod, "crucible.cfg");

        static Dictionary<string, string> values = new Dictionary<string, string>();
        static readonly HashSet<string> known = new HashSet<string>(), warned = new HashSet<string>();
        static DateTime stamp; static long size = -1;
        static double nextCheck;

        internal static void Init()
        {
            Collect();
            Safe.Run("Core", "cfg.write", WriteDefaults);
            Read();
        }

        public static bool Bool(string key, bool def)
        {
            string v = Raw(key);
            if (v == null) return def;
            v = v.ToLowerInvariant();
            if (v == "true" || v == "1" || v == "on" || v == "yes") return true;
            if (v == "false" || v == "0" || v == "off" || v == "no") return false;
            return def;
        }

        public static double Num(string key, double def)
        {
            string v = Raw(key);
            return v != null && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : def;
        }

        public static string Str(string key, string def) => Raw(key) ?? def;

        // Lists a key at run time (Recorders.Register uses it); appended to the file if missing.
        public static void Add(string key, string value, string comment)
        {
            if (known.Contains(key.ToLowerInvariant())) return;
            Defaults.Add(new Entry(key, value, comment));
            known.Add(key.ToLowerInvariant());
            Safe.Run("Core", "cfg.write", WriteDefaults);
        }

        // The default listed for a key (null if not listed).
        public static string Default(string key)
        {
            key = key.ToLowerInvariant();
            foreach (var e in Defaults) if (e.Key.ToLowerInvariant() == key) return e.Value;
            return null;
        }

        // Keys whose value differs from the default (for session.json).
        public static List<KeyValuePair<string, string>> NonDefault()
        {
            var r = new List<KeyValuePair<string, string>>();
            foreach (var kv in values)
            {
                string d = Default(kv.Key);
                if (d == null || !string.Equals(d, kv.Value, StringComparison.OrdinalIgnoreCase)) r.Add(kv);
            }
            r.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return r;
        }

        // Sets key=value in the file: the first live line for the key is rewritten in place (comments, order and line
        // ends kept); a key not in the file is added at the end. Main thread.
        public static void Set(string key, string value)
        {
            Safe.Run("Core", "cfg.set", () =>
            {
                string want = key.Trim().ToLowerInvariant();
                string text = System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File) : "";
                string nl = text.Contains("\r\n") || text.Length == 0 ? "\r\n" : "\n";
                var lines = new List<string>(text.Replace("\r\n", "\n").Split('\n'));
                if (lines.Count > 0 && lines[lines.Count - 1] == "") lines.RemoveAt(lines.Count - 1);
                bool done = false;
                for (int i = 0; i < lines.Count && !done; i++)
                {
                    string t = lines[i].Trim();
                    if (t.StartsWith("#")) continue;
                    int eq = t.IndexOf('=');
                    if (eq <= 0 || t.Substring(0, eq).Trim().ToLowerInvariant() != want) continue;
                    if (t.Substring(eq + 1).Trim() == value) return;
                    lines[i] = key.Trim() + "=" + value;
                    done = true;
                }
                if (!done) lines.Add(key.Trim() + "=" + value);
                System.IO.File.WriteAllText(File, string.Join(nl, lines) + nl);
                Read();
                RaiseChanged();
            });
        }

        // Called by the host every frame; re-reads the file when its time or size changed.
        internal static void Poll()
        {
            double now = Clock.Now;
            if (now < nextCheck) return;
            nextCheck = now + 2;
            var fi = new FileInfo(File);
            DateTime t = fi.Exists ? fi.LastWriteTimeUtc : DateTime.MinValue;
            long n = fi.Exists ? fi.Length : -1;
            if (t == stamp && n == size) return;
            Read();
            RaiseChanged();
        }

        static void RaiseChanged()
        {
            var h = Changed;
            if (h == null) return;
            foreach (Action a in h.GetInvocationList()) Safe.Run(Parts.PartOf(a), "cfg.changed", a);
        }

        static string Raw(string key)
        {
            string k = key.ToLowerInvariant();
            if (!known.Contains(k) && warned.Add(k))
                Log.Warn("Core", "config key '" + key + "' is not listed in Cfg.Defaults / a CfgDefaults field");
            return values.TryGetValue(k, out string v) ? v : null;
        }

        static void Read()
        {
            var v = new Dictionary<string, string>();
            try
            {
                var fi = new FileInfo(File);
                stamp = fi.Exists ? fi.LastWriteTimeUtc : DateTime.MinValue;
                size = fi.Exists ? fi.Length : -1;
                if (fi.Exists)
                    foreach (string line in System.IO.File.ReadAllLines(File))
                    {
                        string t = line.Trim();
                        if (t.Length == 0 || t.StartsWith("#")) continue;
                        int eq = t.IndexOf('=');
                        if (eq <= 0) continue;
                        v[t.Substring(0, eq).Trim().ToLowerInvariant()] = t.Substring(eq + 1).Trim();
                    }
            }
            catch (Exception e) { Log.Warn("Core", "can't read " + File + ": " + e.Message); }
            values = v;
        }

        // Adds every class's CfgDefaults to the table.
        static void Collect()
        {
            Type[] types;
            try { types = typeof(Cfg).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, t => t != null); }
            foreach (var t in types)
            {
                var f = t.GetField("CfgDefaults", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (f == null || f.FieldType != typeof(Entry[])) continue;
                if (f.GetValue(null) is Entry[] list) Defaults.AddRange(list);
            }
            foreach (var e in Defaults) known.Add(e.Key.ToLowerInvariant());
        }

        // First start: the whole commented file. Later: append missing keys only.
        static void WriteDefaults()
        {
            bool exists = System.IO.File.Exists(File);
            var have = new HashSet<string>();
            string nl = "\r\n";
            if (exists)
            {
                string text = System.IO.File.ReadAllText(File);
                if (!text.Contains("\r\n")) nl = "\n";
                foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
                {
                    string t = line.Trim().TrimStart('#').Trim();
                    int eq = t.IndexOf('=');
                    if (eq > 0) have.Add(t.Substring(0, eq).Trim().ToLowerInvariant());
                }
            }
            var b = new StringBuilder();
            if (!exists)
            {
                b.Append("# Crucible settings. key=value, '#' starts a comment. Read again within 2 s of saving.").Append(nl);
                b.Append("# Made with the defaults on first start; Crucible never overwrites it (it only appends new keys).").Append(nl);
            }
            string section = null; int added = 0;
            foreach (var e in Defaults)
            {
                if (have.Contains(e.Key.ToLowerInvariant())) continue;
                int dot = e.Key.IndexOf('.');
                string s = dot > 0 ? e.Key.Substring(0, dot) : "";
                if (s != section) { b.Append(nl).Append("# --- ").Append(s).Append(" ---").Append(nl); section = s; }
                b.Append("# ").Append(e.Comment).Append(nl).Append(e.Key).Append('=').Append(e.Value).Append(nl);
                have.Add(e.Key.ToLowerInvariant());
                added++;
            }
            if (added == 0) return;
            if (exists)
            {
                System.IO.File.AppendAllText(File, nl + "# added by Crucible " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + b);
                Log.Info("Core", $"crucible.cfg: added {added} new keys");
            }
            else
            {
                Directory.CreateDirectory(Paths.Mod);
                System.IO.File.WriteAllText(File, b.ToString());
                Log.Info("Core", "wrote " + File + " with defaults");
            }
        }
    }
}
