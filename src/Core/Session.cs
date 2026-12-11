using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Crucible.Core
{
    public sealed class VersionInfo
    {
        public string ReduxVersion = "", Channel = "", Unity = "", GameAssemblyMvid = "", GameAssemblySha256 = "",
            CrucibleVersion = "", OS = "";
        public readonly List<KeyValuePair<string, string>> Mods = new List<KeyValuePair<string, string>>();   // mod id -> version
    }

    // One folder per game start: logs/<yyyyMMdd-HHmmss>/ with session.json and the CSV / text logs.
    public static class Session
    {
        public static string Id { get; private set; } = "";
        public static string Dir { get; private set; } = "";
        public static DateTime Started { get; private set; }
        public static DateTime? Ended { get; private set; }
        public static readonly VersionInfo Versions = new VersionInfo();
        // The game build, for builds/<BuildId>/: "<redux version>_<sha256 first 12 hex>".
        public static string BuildId { get; private set; } = "unknown";
        public static bool Ready => Dir != "";

        static readonly Dictionary<string, CsvLog> csvs = new Dictionary<string, CsvLog>();
        static readonly Dictionary<string, StreamWriter> texts = new Dictionary<string, StreamWriter>();
        static readonly Regex sessionName = new Regex(@"^\d{8}-\d{6}(-\d+)?$");
        static double nextFlush;

        internal static void Start()
        {
            Started = DateTime.UtcNow;
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture), dir = Path.Combine(Paths.Logs, id);
            for (int n = 2; Directory.Exists(dir); n++) dir = Path.Combine(Paths.Logs, id + "-" + n);
            Directory.CreateDirectory(dir);
            Id = Path.GetFileName(dir); Dir = dir;
            Safe.Run("Core", "session.cleanup", Cleanup);
        }

        // Versions need Bindings (VersionID), so they are read after Bindings is up.
        internal static void ReadVersions()
        {
            var v = Versions;
            v.Unity = Application.unityVersion;
            v.OS = SystemInfo.operatingSystem;
            v.CrucibleVersion = Plugin.Version;
            var vt = Bindings.Type("Core", "VersionID", required: false);
            if (vt != null)
            {
                v.ReduxVersion = Const(Bindings.Field("Core", vt, "VERSION_TEXT", typeof(string), false));
                v.Channel = Const(Bindings.Field("Core", vt, "CHANNEL_NAME", typeof(string), false));
            }
            Safe.Run("Core", "session.mvid", () =>
            {
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name == "Assembly-CSharp") { v.GameAssemblyMvid = a.ManifestModule.ModuleVersionId.ToString(); break; }
            });
            Safe.Run("Core", "session.sha", () =>
            {
                using (var sha = SHA256.Create())
                using (var f = File.OpenRead(Path.Combine(Paths.Managed, "Assembly-CSharp.dll")))
                {
                    var h = sha.ComputeHash(f);
                    var b = new StringBuilder();
                    for (int i = 0; i < 6; i++) b.Append(h[i].ToString("x2"));
                    v.GameAssemblySha256 = b.ToString();
                }
            });
            Safe.Run("Core", "session.mods", () =>
            {
                string mods = Path.Combine(Paths.Game, "mods");
                if (!Directory.Exists(mods)) return;
                var dirs = Directory.GetDirectories(mods);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                foreach (var d in dirs)
                {
                    string f = Path.Combine(d, "swinfo.json");
                    if (!File.Exists(f)) continue;
                    string text = File.ReadAllText(f);
                    string id = Match(text, "mod_id") ?? Path.GetFileName(d), ver = Match(text, "version") ?? "";
                    v.Mods.Add(new KeyValuePair<string, string>(id, ver));
                    if (id == "Crucible" && ver != "") v.CrucibleVersion = ver;
                }
            });
            string build = (v.ReduxVersion == "" ? "unknown" : v.ReduxVersion) + "_" + (v.GameAssemblySha256 == "" ? "nohash" : v.GameAssemblySha256);
            BuildId = Regex.Replace(build, @"[^A-Za-z0-9._-]", "_");
        }

        static string Const(FieldInfo f)
        {
            if (f == null) return "";
            try { return f.IsLiteral ? f.GetRawConstantValue() as string ?? "" : f.GetValue(null) as string ?? ""; }
            catch (Exception) { return ""; }
        }

        static string Match(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        // Opens (or returns the open) CSV "<name>.csv" in the session folder; header written only to a new file.
        public static CsvLog Csv(string name, string header)
        {
            if (!name.EndsWith(".csv")) name += ".csv";
            lock (csvs)
            {
                if (csvs.TryGetValue(name, out var c)) return c;
                c = new CsvLog(Path.Combine(Dir, name), header);
                csvs[name] = c;
                return c;
            }
        }

        // A text file in the session folder (append). Main thread only; flushed by Core every second.
        public static StreamWriter Text(string name)
        {
            lock (texts)
            {
                if (texts.TryGetValue(name, out var w)) return w;
                w = new StreamWriter(Path.Combine(Dir, name), true, new UTF8Encoding(false)) { NewLine = "\n" };
                texts[name] = w;
                return w;
            }
        }

        internal static void Tick()
        {
            double now = Clock.Now;
            if (now < nextFlush) return;
            nextFlush = now + 1;
            FlushAll();
        }

        static void FlushAll()
        {
            lock (csvs) foreach (var c in csvs.Values) Safe.Run("Core", "csv.flush", c.Flush);
            lock (texts) foreach (var w in texts.Values) Safe.Run("Core", "text.flush", w.Flush);
        }

        internal static void End(bool clean)
        {
            if (Ended != null || !Ready) return;
            Ended = DateTime.UtcNow;
            WriteJson(clean);
            lock (csvs) foreach (var c in csvs.Values) Safe.Run("Core", "csv.close", c.Close);
            lock (texts) foreach (var w in texts.Values) Safe.Run("Core", "text.close", w.Dispose);
        }

        // session.json, written by hand. Rewritten at start, after the parts started and on quit.
        internal static void WriteJson(bool clean = false)
        {
            if (!Ready) return;
            var v = Versions;
            var b = new StringBuilder();
            b.Append("{\n");
            b.Append("  \"session\": ").Append(Json.Str(Id)).Append(",\n");
            b.Append("  \"started\": ").Append(Json.Time(Started)).Append(",\n");
            b.Append("  \"ended\": ").Append(Ended == null ? "null" : Json.Time(Ended.Value)).Append(",\n");
            b.Append("  \"clean_exit\": ").Append(Json.Bool(clean)).Append(",\n");
            b.Append("  \"build\": ").Append(Json.Str(BuildId)).Append(",\n");
            b.Append("  \"versions\": {\n");
            b.Append("    \"redux\": ").Append(Json.Str(v.ReduxVersion)).Append(",\n");
            b.Append("    \"channel\": ").Append(Json.Str(v.Channel)).Append(",\n");
            b.Append("    \"unity\": ").Append(Json.Str(v.Unity)).Append(",\n");
            b.Append("    \"game_assembly_mvid\": ").Append(Json.Str(v.GameAssemblyMvid)).Append(",\n");
            b.Append("    \"game_assembly_sha256\": ").Append(Json.Str(v.GameAssemblySha256)).Append(",\n");
            b.Append("    \"crucible\": ").Append(Json.Str(v.CrucibleVersion)).Append(",\n");
            b.Append("    \"os\": ").Append(Json.Str(v.OS)).Append("\n  },\n");
            b.Append("  \"mods\": [");
            for (int i = 0; i < v.Mods.Count; i++)
                b.Append(i == 0 ? "\n" : ",\n").Append("    {\"id\": ").Append(Json.Str(v.Mods[i].Key)).Append(", \"version\": ").Append(Json.Str(v.Mods[i].Value)).Append('}');
            b.Append(v.Mods.Count > 0 ? "\n  ],\n" : "],\n");
            b.Append("  \"parts\": [");
            var parts = Parts.All;
            for (int i = 0; i < parts.Count; i++)
                b.Append(i == 0 ? "" : ", ").Append("{\"name\": ").Append(Json.Str(parts[i].Name)).Append(", \"on\": ").Append(Json.Bool(parts[i].On)).Append('}');
            b.Append("],\n");
            b.Append("  \"loads\": ").Append(Events.LoadNumber).Append(",\n");
            b.Append("  \"settings\": {");
            var nd = Cfg.NonDefault();
            for (int i = 0; i < nd.Count; i++)
                b.Append(i == 0 ? "\n" : ",\n").Append("    ").Append(Json.Str(nd[i].Key)).Append(": ").Append(Json.Str(nd[i].Value));
            b.Append(nd.Count > 0 ? "\n  }\n" : "}\n");
            b.Append("}\n");
            string file = Path.Combine(Dir, "session.json");
            File.WriteAllText(file + ".tmp", b.ToString());
            if (File.Exists(file)) File.Delete(file);
            File.Move(file + ".tmp", file);
        }

        // Keeps the newest core.keep_sessions session folders (only folders named like a session).
        static void Cleanup()
        {
            int keep = Math.Max(1, (int)Cfg.Num("core.keep_sessions", 20));
            var list = new List<string>();
            foreach (var d in Directory.GetDirectories(Paths.Logs))
                if (sessionName.IsMatch(Path.GetFileName(d)) && d != Dir) list.Add(d);
            list.Sort(StringComparer.Ordinal);
            int remove = list.Count - (keep - 1);
            for (int i = 0; i < remove; i++)
            {
                try { Directory.Delete(list[i], true); }
                catch (Exception e) { Log.Warn("Core", "can't delete old session " + list[i] + ": " + e.Message); }
            }
            if (remove > 0) Log.Info("Core", $"deleted {remove} old session folders");
        }
    }
}
