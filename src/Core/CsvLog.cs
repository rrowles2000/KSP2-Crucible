using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Crucible.Core
{
    // One CSV file in the session folder. Row() may be called from any thread; Core flushes every second and closes on quit.
    public sealed class CsvLog
    {
        public readonly string Name, FilePath;
        readonly StreamWriter w;
        readonly StringBuilder b = new StringBuilder(256);
        bool closed;

        internal CsvLog(string path, string header)
        {
            FilePath = path; Name = Path.GetFileName(path);
            bool fresh = !File.Exists(path);
            w = new StreamWriter(path, true, new UTF8Encoding(false)) { NewLine = "\n" };
            if (fresh && !string.IsNullOrEmpty(header)) w.WriteLine(header);
        }

        public void Row(params object[] cells)
        {
            lock (b)
            {
                if (closed) return;
                b.Length = 0;
                for (int i = 0; i < cells.Length; i++)
                {
                    if (i > 0) b.Append(',');
                    b.Append(Cell(cells[i]));
                }
                w.WriteLine(b.ToString());
            }
        }

        // Invariant culture, '.' decimals; text with commas / quotes / line breaks is quoted.
        public static string Cell(object o)
        {
            switch (o)
            {
                case null: return "";
                case string s: return Quote(s);
                case double d: return double.IsNaN(d) || double.IsInfinity(d) ? "" : d.ToString("0.######", CultureInfo.InvariantCulture);
                case float f: return float.IsNaN(f) || float.IsInfinity(f) ? "" : f.ToString("0.######", CultureInfo.InvariantCulture);
                case bool v: return v ? "1" : "0";
                case IFormattable x: return Quote(x.ToString(null, CultureInfo.InvariantCulture));
                default: return Quote(o.ToString());
            }
        }

        static string Quote(string s)
        {
            if (s.IndexOfAny(special) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " | ") + "\"";
        }
        static readonly char[] special = { ',', '"', '\n', '\r' };

        internal void Flush() { lock (b) if (!closed) w.Flush(); }
        internal void Close() { lock (b) { if (closed) return; closed = true; w.Flush(); w.Dispose(); } }
    }
}
