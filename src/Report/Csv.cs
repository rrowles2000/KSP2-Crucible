using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Crucible.Report
{
    // Plain CSV table with header lookup by name (several aliases allowed). Lines starting with '#' are skipped.
    public sealed class Table
    {
        public string[] Cols = new string[0];
        public List<string[]> Rows = new List<string[]>();

        public static Table Read(string path)
        {
            if (!File.Exists(path)) return null;
            string text = ReadText(path);
            return text == null ? null : Parse(text);
        }

        // Reads a file another part may still hold open for writing (the session is live while the report is made).
        public static string ReadText(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8)) return sr.ReadToEnd();
            }
            catch (Exception) { return null; }
        }

        public static Table Parse(string text)
        {
            var t = new Table();
            var all = new List<string[]>();
            var row = new List<string>();
            var sb = new StringBuilder();
            bool q = false, any = false, comment = false;
            if (text.Length > 0 && text[0] == '﻿') text = text.Substring(1);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (comment) { if (c == '\n') { comment = false; } continue; }
                if (q)
                {
                    if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; } else q = false; }
                    else sb.Append(c);
                    continue;
                }
                if (!any && sb.Length == 0 && row.Count == 0 && c == '#') { comment = true; continue; }
                if (c == '"') { q = true; any = true; }
                else if (c == ',') { row.Add(sb.ToString()); sb.Length = 0; any = true; }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    if (any || sb.Length > 0 || row.Count > 0) { row.Add(sb.ToString()); all.Add(row.ToArray()); }
                    row.Clear(); sb.Length = 0; any = false;
                }
                else { sb.Append(c); any = true; }
            }
            if (any || sb.Length > 0 || row.Count > 0) { row.Add(sb.ToString()); all.Add(row.ToArray()); }
            if (all.Count == 0) return t;
            t.Cols = all[0];
            for (int i = 0; i < t.Cols.Length; i++) t.Cols[i] = t.Cols[i].Trim();
            for (int i = 1; i < all.Count; i++) t.Rows.Add(all[i]);
            return t;
        }

        public int Col(params string[] names)
        {
            foreach (var n in names)
                for (int i = 0; i < Cols.Length; i++)
                    if (string.Equals(Cols[i], n, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public static string S(string[] r, int c) => c >= 0 && c < r.Length ? r[c] : "";

        public static double N(string[] r, int c)
        {
            if (c < 0 || c >= r.Length) return double.NaN;
            double d;
            return double.TryParse(r[c], NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : double.NaN;
        }
    }

    // Tiny JSON reader (objects -> Dictionary, arrays -> List, numbers -> double, strings, bool, null).
    public static class MiniJson
    {
        public static object Parse(string s)
        {
            int i = 0;
            try { return Val(s, ref i); } catch (Exception) { return null; }
        }

        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object Val(string s, ref int i)
        {
            Ws(s, ref i);
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                i++; Ws(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i); string k = Str(s, ref i); Ws(s, ref i);
                    if (s[i] != ':') throw new FormatException(); i++;
                    d[k] = Val(s, ref i); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return d; }
                    throw new FormatException();
                }
            }
            if (c == '[')
            {
                var l = new List<object>(); i++; Ws(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Val(s, ref i)); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return l; }
                    throw new FormatException();
                }
            }
            if (c == '"') return Str(s, ref i);
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture);
        }

        static string Str(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException();
            i++; var b = new StringBuilder();
            while (s[i] != '"')
            {
                char c = s[i++];
                if (c != '\\') { b.Append(c); continue; }
                c = s[i++];
                switch (c)
                {
                    case 'n': b.Append('\n'); break;
                    case 'r': b.Append('\r'); break;
                    case 't': b.Append('\t'); break;
                    case 'u': b.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; break;
                    default: b.Append(c); break;
                }
            }
            i++; return b.ToString();
        }

        // First value under any key with this name, searched depth first.
        public static object Find(object o, string key)
        {
            var d = o as Dictionary<string, object>;
            if (d != null)
            {
                string nk = Norm(key);
                foreach (var kv in d) if (Norm(kv.Key) == nk && kv.Value != null) return kv.Value;
                foreach (var kv in d) { var r = Find(kv.Value, key); if (r != null) return r; }
            }
            var l = o as List<object>;
            if (l != null) foreach (var e in l) { var r = Find(e, key); if (r != null) return r; }
            return null;
        }

        static string Norm(string k) { return k.Replace("_", "").Replace("-", "").ToLowerInvariant(); }

        public static string Text(object o)
        {
            if (o == null) return null;
            if (o is double) return ((double)o).ToString("R", CultureInfo.InvariantCulture);
            if (o is bool) return (bool)o ? "true" : "false";
            return o as string;
        }
    }
}
