using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Crucible.Report
{
    public static class Html
    {
        public static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public static string Clock(double sec)
        {
            int s = (int)Math.Round(sec); if (s < 0) s = 0;
            return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        }

        public static string F(double v, string fmt = "0.#") => double.IsNaN(v) ? "-" : v.ToString(fmt, CultureInfo.InvariantCulture);
        public static string N0(double v) => double.IsNaN(v) ? "-" : v.ToString("#,##0", CultureInfo.InvariantCulture);

        public const string Css = @"
:root{--bg:#fff;--fg:#1d2330;--mut:#5b6475;--line:#d9dde5;--card:#f6f7fa;--bad:#b3261e;--warn:#9a5b00;--note:#31568a;--ok:#1b6e3a;--s0:#1f5fbf;--s1:#9aa5b8;--s2:#c4561a;--s3:#2c8a5a}
@media(prefers-color-scheme:dark){:root{--bg:#14171d;--fg:#e4e7ee;--mut:#9aa3b5;--line:#2c3240;--card:#1c2029;--bad:#ff8a80;--warn:#ffc266;--note:#8db4ee;--ok:#7bd69b;--s0:#6aa5ff;--s1:#6d7790;--s2:#ff9a5c;--s3:#6fd0a0}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--fg);font:14px/1.45 system-ui,-apple-system,Segoe UI,sans-serif}
main{max-width:1180px;margin:0 auto;padding:20px 18px 60px}h1{font-size:24px;margin:0 0 2px}h2{font-size:18px;margin:34px 0 8px;padding-top:8px;border-top:2px solid var(--line)}h3{font-size:15px;margin:18px 0 6px}
.sub{color:var(--mut);margin:0 0 14px}nav{margin:10px 0 0;font-size:13px}nav a{margin-right:12px;color:var(--note)}
table{border-collapse:collapse;width:100%;margin:6px 0 12px;font-size:13px}th,td{text-align:left;padding:4px 8px;border-bottom:1px solid var(--line);vertical-align:top}th{background:var(--card);font-weight:600;white-space:nowrap}
td.n,th.n{text-align:right;font-variant-numeric:tabular-nums}code,.mono{font-family:ui-monospace,Menlo,Consolas,monospace;font-size:12px;word-break:break-all}
.v{list-style:none;margin:0;padding:0}.v li{padding:7px 10px;margin:5px 0;border-left:5px solid var(--line);background:var(--card);border-radius:3px}
.v .tag{display:inline-block;font-size:11px;font-weight:700;letter-spacing:.04em;margin-right:8px}.s0{border-color:var(--bad)}.s0 .tag{color:var(--bad)}.s1{border-color:var(--warn)}.s1 .tag{color:var(--warn)}.s2{border-color:var(--note)}.s2 .tag{color:var(--note)}
.v .mod{font-weight:700}.banner{padding:10px 12px;border:2px solid var(--bad);background:var(--card);border-radius:4px;margin:10px 0;color:var(--bad);font-weight:600}
.miss{color:var(--mut);font-style:italic;margin:4px 0 10px}.bad{color:var(--bad);font-weight:600}.good{color:var(--ok);font-weight:600}.mut{color:var(--mut)}
.kv td:first-child{color:var(--mut);white-space:nowrap;width:1%}details{margin:6px 0}summary{cursor:pointer;color:var(--note)}pre{background:var(--card);padding:8px;overflow:auto;font-size:12px;max-height:340px}
svg.chart{width:100%;height:auto;margin:4px 0 10px;background:var(--card);border-radius:4px}.chart .grid{stroke:var(--line);stroke-width:1}.chart .ax{fill:var(--mut);font-size:10px}.chart .ref{stroke:var(--mut);stroke-dasharray:2 4}
.chart .s{fill:none;stroke-width:1.4}.chart .s0{stroke:var(--s0)}.chart .s1{stroke:var(--s1)}.chart .s2{stroke:var(--s2)}.chart .s3{stroke:var(--s3)}.chart .dash{stroke-dasharray:5 3}
.chart .l0{fill:var(--s0)}.chart .l1{fill:var(--s1)}.chart .l2{fill:var(--s2)}.chart .l3{fill:var(--s3)}.chart .clip{fill:var(--bad)}
.chart line.load{stroke:var(--note);stroke-dasharray:3 3;opacity:.8}.chart line.mark{stroke:var(--warn);stroke-width:1.4}.chart .vl{font-size:10px}.chart .loadt{fill:var(--note)}.chart .markt{fill:var(--warn)}
.chart line.flight{stroke:var(--ok);stroke-dasharray:1 3}.chart .flightt{fill:var(--ok)}
";

        public static string Page(string title, string body)
        {
            return "<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>"
                + Esc(title) + "</title><style>" + Css + "</style></head><body><main>\n" + body + "\n</main></body></html>\n";
        }

        public sealed class Tbl
        {
            readonly StringBuilder b = new StringBuilder();
            readonly bool[] right;
            public Tbl(params string[] heads)
            {
                right = new bool[heads.Length];
                b.Append("<table><thead><tr>");
                for (int i = 0; i < heads.Length; i++)
                {
                    bool r = heads[i].StartsWith(">", StringComparison.Ordinal);
                    right[i] = r;
                    b.Append(r ? "<th class=\"n\">" : "<th>").Append(Esc(r ? heads[i].Substring(1) : heads[i])).Append("</th>");
                }
                b.Append("</tr></thead><tbody>");
            }
            // cells are already HTML (use Esc / Code yourself)
            public Tbl Row(params string[] cells) { return RowCls(null, cells); }
            public Tbl RowCls(string cls, params string[] cells)
            {
                b.Append(cls == null ? "<tr>" : "<tr class=\"" + cls + "\">");
                for (int i = 0; i < cells.Length; i++) b.Append(i < right.Length && right[i] ? "<td class=\"n\">" : "<td>").Append(cells[i]).Append("</td>");
                b.Append("</tr>"); return this;
            }
            public override string ToString() { return b.Append("</tbody></table>").ToString(); }
        }

        public static string CodeEl(string s) { return "<code>" + Esc(s) + "</code>"; }
        public static string Missing(string what) { return "<p class=\"miss\">" + Esc(what) + "</p>"; }
    }
}
