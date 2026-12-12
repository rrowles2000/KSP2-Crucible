using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using static Crucible.Report.Html;

namespace Crucible.Report
{
    // Entry point: Reports.Write(sessionDir [, compareDir]) -> path of the report.html written into sessionDir.
    // No Unity / game references: only System.*, so it also runs offline (tests/report/run.sh).
    public static class Reports
    {
        public static string Write(string sessionDir, string compareDir = null)
        {
            if (!Directory.Exists(sessionDir)) throw new DirectoryNotFoundException(sessionDir);
            string html = Render(sessionDir, compareDir);
            string path = Path.Combine(sessionDir, "report.html");
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, html, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            return path;
        }

        public static string Render(string sessionDir, string compareDir)
        {
            var d = Digest.Load(sessionDir);
            Digest c = !string.IsNullOrEmpty(compareDir) && Directory.Exists(compareDir) ? Digest.Load(compareDir) : null;
            var verdicts = Verdicts.Build(d);
            var cv = c == null ? null : Verdicts.Build(c);
            var b = new StringBuilder();

            b.Append("<h1>Crucible report</h1>");
            b.Append("<p class=\"sub\">Session " + CodeEl(d.Id) + (c != null ? " compared with " + CodeEl(c.Id) : "") + "</p>");
            var navs = new List<string[]> { new[] { "verdicts", "Verdicts" } };
            if (c != null) navs.Add(new[] { "compare", "Compare" });
            navs.Add(new[] { "frames", "Frames" }); navs.Add(new[] { "loads", "Loads" }); navs.Add(new[] { "exceptions", "Exceptions" });
            navs.Add(new[] { "leaks", "Leaks" }); navs.Add(new[] { "profiler", "Profiler" }); navs.Add(new[] { "flights", "Flights" });
            navs.Add(new[] { "hooks", "Hooks" }); navs.Add(new[] { "health", "Crucible health" }); navs.Add(new[] { "version", "Versions" });
            b.Append("<nav>" + string.Join("", navs.Select(n => "<a href=\"#" + n[0] + "\">" + Esc(n[1]) + "</a>")) + "</nav>");

            if (c != null) b.Append(BuildWarning(d, c));

            Verdict(b, d, verdicts);
            if (c != null) Compare(b, d, c, verdicts, cv);
            Frames(b, d, c);
            LoadsSec(b, d);
            Exceptions(b, d);
            LeaksSec(b, d);
            Profiler(b, d);
            FlightsSec(b, d);
            Hooks(b, d);
            Health(b, d);
            Version(b, d, c);
            b.Append("<p class=\"mut\">Written by Crucible " + Esc(d.Ver.ContainsKey("Crucible") ? d.Ver["Crucible"] : "") + " report generator, " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC. Everything above comes from the files in this session folder; sections without data say so.</p>");
            return Page("Crucible report " + d.Id, b.ToString());
        }

        static string Sec(string id, string title) { return "<h2 id=\"" + id + "\">" + Esc(title) + "</h2>"; }

        // ------------------------------------------------------------------ build mismatch
        static string BuildWarning(Digest a, Digest b)
        {
            var diff = new List<string>();
            foreach (var k in new[] { "Redux build", "Unity", "Game assembly (MVID)" })
            {
                string x, y; a.Ver.TryGetValue(k, out x); b.Ver.TryGetValue(k, out y);
                if (x != null && y != null && x != y) diff.Add(k + ": " + x + " vs " + y);
            }
            if (diff.Count == 0) return "";
            return "<div class=\"banner\">These two sessions ran on DIFFERENT game builds (" + Esc(string.Join("; ", diff)) + "). Differences below may come from the game, not from your mod.</div>";
        }

        // ------------------------------------------------------------------ verdicts
        static void Verdict(StringBuilder b, Digest d, List<Verdict> vs)
        {
            b.Append(Sec("verdicts", "Verdicts"));
            b.Append("<p class=\"mut\">Most serious first. Each line names the mod responsible where Crucible could tell.</p><ul class=\"v\">");
            foreach (var v in vs)
            {
                string text = Esc(v.Text);
                if (v.Mod != "" && text.StartsWith(Esc(v.Mod), StringComparison.Ordinal)) text = "<span class=\"mod\">" + Esc(v.Mod) + "</span>" + text.Substring(Esc(v.Mod).Length);
                b.Append("<li class=\"s" + v.Sev + "\"><span class=\"tag\">" + Verdicts_SevName(v.Sev) + "</span>" + text + " <a class=\"mut\" href=\"#" + v.Section + "\">details</a></li>");
            }
            b.Append("</ul>");
        }
        static string Verdicts_SevName(int s) { return Crucible.Report.Verdict.SevName(s); }

        // ------------------------------------------------------------------ compare
        sealed class Metric { public string Name, Unit; public double A, B; public bool LowerBetter; public string Fmt; }

        static List<Metric> Metrics(Digest a, Digest c)
        {
            Func<Digest, double> badSubs = x => x.Subs == null ? double.NaN : x.Subs.Where(s => Digest.BadVerdict(s.Verdict)).Sum(s => (double)s.Count);
            Func<Digest, double> oldCraft = x => x.Leaks == null || x.Leaks.Count == 0 ? double.NaN : x.Leaks.Max(l => l.OldCraft);
            Func<Digest, double> oldMb = x => x.Heap == null ? double.NaN : x.Heap.OldMb;
            Func<Digest, double> exc = x => x.Excs == null ? double.NaN : x.ExcTotal;
            Func<Digest, double> mono = x => x.Perf == null ? double.NaN : x.Perf.Where(p => !double.IsNaN(p.Mono)).Select(p => p.Mono).DefaultIfEmpty(double.NaN).Last();
            return new List<Metric>
            {
                new Metric { Name = "Median fps", Unit = "fps", A = a.MedianFps, B = c.MedianFps, LowerBetter = false, Fmt = "0.#" },
                new Metric { Name = "Median frame p95", Unit = "ms", A = a.MedianP95, B = c.MedianP95, LowerBetter = true, Fmt = "0.#" },
                new Metric { Name = "Scene load time (average)", Unit = "s", A = a.AvgLoadSeconds, B = c.AvgLoadSeconds, LowerBetter = true, Fmt = "0.#" },
                new Metric { Name = "Worst frame after a load", Unit = "ms", A = a.WorstAfterLoad, B = c.WorstAfterLoad, LowerBetter = true, Fmt = "#,##0" },
                new Metric { Name = "Mono heap growth per load", Unit = "MB", A = a.MonoMbPerLoad, B = c.MonoMbPerLoad, LowerBetter = true, Fmt = "0.#" },
                new Metric { Name = "Mono heap at end", Unit = "MB", A = mono(a), B = mono(c), LowerBetter = true, Fmt = "#,##0" },
                new Metric { Name = "Exceptions", Unit = "", A = exc(a), B = exc(c), LowerBetter = true, Fmt = "#,##0" },
                new Metric { Name = "Subscription problems", Unit = "", A = badSubs(a), B = badSubs(c), LowerBetter = true, Fmt = "#,##0" },
                new Metric { Name = "Old craft after a load (max)", Unit = "", A = oldCraft(a), B = oldCraft(c), LowerBetter = true, Fmt = "#,##0" },
                new Metric { Name = "Memory held by old craft", Unit = "MB", A = oldMb(a), B = oldMb(c), LowerBetter = true, Fmt = "#,##0" },
                new Metric { Name = "Hitch frames", Unit = "", A = a.Hitches < 0 ? double.NaN : a.Hitches, B = c.Hitches < 0 ? double.NaN : c.Hitches, LowerBetter = true, Fmt = "#,##0" },
            };
        }

        static string Val(double v, Metric m) { return double.IsNaN(v) ? "-" : F(v, m.Fmt) + " " + Esc(m.Unit); }

        static void Compare(StringBuilder b, Digest a, Digest c, List<Verdict> av, List<Verdict> cv)
        {
            b.Append(Sec("compare", "Compare with " + c.Id));
            b.Append("<p class=\"mut\">Left = this session, middle = the session compared with (baseline). Delta = this minus baseline. Green = better, red = worse.</p>");
            var t = new Tbl("Measure", ">This session", ">Baseline", ">Delta");
            foreach (var m in Metrics(a, c))
            {
                if (double.IsNaN(m.A) && double.IsNaN(m.B)) continue;
                string delta = "-", cls = "";
                if (!double.IsNaN(m.A) && !double.IsNaN(m.B))
                {
                    double dd = m.A - m.B;
                    delta = (dd > 0 ? "+" : "") + dd.ToString(m.Fmt, CultureInfo.InvariantCulture);
                    bool better = m.LowerBetter ? dd < 0 : dd > 0;
                    cls = Math.Abs(dd) < 1e-9 ? "" : better ? "good" : "bad";
                }
                t.Row(Esc(m.Name), Val(m.A, m), Val(m.B, m), "<span class=\"" + cls + "\">" + Esc(delta) + "</span>");
            }
            b.Append(t.ToString());
            var ak = new HashSet<string>(av.Select(x => x.Key)); var ck = new HashSet<string>(cv.Select(x => x.Key));
            var fresh = av.Where(x => x.Sev <= 1 && !ck.Contains(x.Key)).ToList();
            var gone = cv.Where(x => x.Sev <= 1 && !ak.Contains(x.Key)).ToList();
            var both = av.Where(x => x.Sev <= 1 && ck.Contains(x.Key)).ToList();
            b.Append("<h3>Verdicts that changed</h3>");
            Action<string, string, List<Verdict>> list = (head, cls, l) =>
            {
                if (l.Count == 0) { b.Append("<p class=\"mut\">" + Esc(head) + ": none.</p>"); return; }
                b.Append("<p><span class=\"" + cls + "\">" + Esc(head) + " (" + l.Count + ")</span></p><ul>");
                foreach (var v in l) b.Append("<li>" + Esc(v.Text) + "</li>");
                b.Append("</ul>");
            };
            list("New in this session", "bad", fresh);
            list("Gone since the baseline", "good", gone);
            list("Still present in both", "mut", both);
        }

        // ------------------------------------------------------------------ frames
        static void Frames(StringBuilder b, Digest d, Digest c)
        {
            b.Append(Sec("frames", "Frame time over the session"));
            if (d.Perf == null || d.Perf.Count == 0) { b.Append(Missing("No perf.csv in this session (Recorder off or part not installed), so no frame-time data.")); return; }
            var vl = new List<VLine>();
            if (d.Events != null)
                foreach (var e in d.Events)
                {
                    if (double.IsNaN(e.T)) continue;
                    if (e.Kind == "load_end") vl.Add(new VLine { X = e.T, Color = "load", Label = "L" + e.Load, Tip = "scene load " + e.Load + " finished: " + e.Detail });
                    else if (e.Kind == "mark") vl.Add(new VLine { X = e.T, Color = "mark", Label = Trunc(e.Detail == "" ? "mark" : e.Detail, 18), Tip = "mark: " + e.Detail });
                    else if (e.Kind == "flight" && (e.Detail.StartsWith("start ", StringComparison.Ordinal) || e.Detail.StartsWith("end ", StringComparison.Ordinal))) vl.Add(new VLine { X = e.T, Color = "flight", Label = Trunc(e.Detail, 14), Tip = "flight: " + e.Detail });
                }
            b.Append("<p class=\"mut\">One point per second. Blue dashed lines = scene loads (L1, L2, ...; see the loads table), orange = your marks, green dotted = flight events. Red triangles = off the top of the chart (hover for the value).</p>");
            var p = d.Perf;
            var t = p.Select(x => x.T).ToArray();
            var p95s = p.Where(x => !double.IsNaN(x.P95) && (x.State ?? "").IndexOf("Load", StringComparison.OrdinalIgnoreCase) < 0).Select(x => x.P95).OrderBy(x => x).ToList();
            if (p95s.Count == 0) p95s = p.Where(x => !double.IsNaN(x.P95)).Select(x => x.P95).OrderBy(x => x).ToList();
            double ymax = Svg.Nice(Math.Max(40, p95s.Count == 0 ? 40 : p95s[Math.Min(p95s.Count - 1, (int)(p95s.Count * 0.95))] * 1.8));
            var ser = new List<Series> {
                new Series { Name = "p95", X = t, Y = p.Select(x => x.P95).ToArray(), Max = true },
                new Series { Name = "p50", X = t, Y = p.Select(x => x.P50).ToArray(), Max = false } };
            if (c != null && c.Perf != null && c.Perf.Count > 0)
                ser.Add(new Series { Name = "baseline p95", X = c.Perf.Select(x => x.T).ToArray(), Y = c.Perf.Select(x => x.P95).ToArray(), Max = true, Dash = true });
            b.Append(Svg.Chart("Frame time", "ms", ser, vl, ymax, 1100, 250, 33.3, "30 fps"));
            var fser = new List<Series> { new Series { Name = "fps", X = t, Y = p.Select(x => x.Fps).ToArray(), Max = false } };
            if (c != null && c.Perf != null && c.Perf.Count > 0)
                fser.Add(new Series { Name = "baseline fps", X = c.Perf.Select(x => x.T).ToArray(), Y = c.Perf.Select(x => x.Fps).ToArray(), Max = false, Dash = true });
            b.Append(Svg.Chart("Frames per second", "fps", fser, vl, 0, 1100, 190));
            var mem = new List<Series>();
            if (p.Any(x => !double.IsNaN(x.Mono))) mem.Add(new Series { Name = "Mono", X = t, Y = p.Select(x => x.Mono).ToArray() });
            if (p.Any(x => !double.IsNaN(x.Unity))) mem.Add(new Series { Name = "Unity", X = t, Y = p.Select(x => x.Unity).ToArray() });
            if (p.Any(x => !double.IsNaN(x.Vram))) mem.Add(new Series { Name = "VRAM", X = t, Y = p.Select(x => x.Vram).ToArray() });
            if (mem.Count > 0) b.Append(Svg.Chart("Memory", "MB", mem, vl, 0, 1100, 190));
            if (p.Any(x => !double.IsNaN(x.GpuWait) && x.GpuWait > 0)) b.Append(Svg.Chart("GPU wait", "ms", new List<Series> { new Series { Name = "gpu wait", X = t, Y = p.Select(x => x.GpuWait).ToArray(), Max = true } }, vl, 0, 1100, 150));

            // per game state
            var tb = new Tbl("Game state", ">Seconds", ">Median fps", ">Median p95 ms", ">Worst frame ms");
            foreach (var g in p.GroupBy(x => string.IsNullOrEmpty(x.State) ? "?" : x.State).OrderByDescending(g => g.Count()))
            {
                var fps = g.Where(x => !double.IsNaN(x.Fps)).Select(x => x.Fps).OrderBy(x => x).ToList();
                var q = g.Where(x => !double.IsNaN(x.P95)).Select(x => x.P95).OrderBy(x => x).ToList();
                var mx = g.Where(x => !double.IsNaN(x.Max)).Select(x => x.Max).DefaultIfEmpty(double.NaN).Max();
                tb.Row(Esc(g.Key), g.Count().ToString(), F(fps.Count == 0 ? double.NaN : fps[fps.Count / 2]), F(q.Count == 0 ? double.NaN : q[q.Count / 2]), N0(mx));
            }
            b.Append("<h3>By game state</h3>" + tb);
            if (d.Hitches >= 0)
                b.Append("<p>" + d.Hitches + " hitch frame" + (d.Hitches == 1 ? "" : "s") + " recorded in hitch.csv" + (double.IsNaN(d.HitchWorst) ? "." : ", worst " + N0(d.HitchWorst) + " ms.") + "</p>");
        }

        static string Trunc(string s, int n) { s = s ?? ""; return s.Length <= n ? s : s.Substring(0, n - 1) + "~"; }

        // ------------------------------------------------------------------ loads
        static void LoadsSec(StringBuilder b, Digest d)
        {
            b.Append(Sec("loads", "Scene loads"));
            if (d.Loads == null || d.Loads.Count == 0) { b.Append(Missing("No scene loads recorded (no loads.csv and no load events).")); return; }
            if (d.LoadsFromEvents) b.Append("<p class=\"mut\">No loads.csv: durations are derived from events.csv; frame and memory columns are not available.</p>");
            var t = new Tbl("Load", "To", ">Seconds", ">Worst frame in first 10 s (ms)", ">First GPU wait (ms)", ">Mono MB before", ">Mono MB after", ">VRAM MB after");
            foreach (var l in d.Loads)
            {
                bool slow = (!double.IsNaN(l.Seconds) && l.Seconds >= 8) || (!double.IsNaN(l.Worst10) && l.Worst10 >= 500);
                bool boot = l.Load == 1;
                if (boot) slow = false;
                t.RowCls(slow ? "bad" : null, l.Load.ToString() + (boot ? " (game start)" : ""), Esc(l.To), F(l.Seconds), N0(l.Worst10), N0(l.GpuWait), N0(l.MonoBefore), N0(l.MonoAfter), N0(l.VramAfter));
            }
            b.Append(t.ToString());
            double mpl = d.MonoMbPerLoad;
            if (d.StartLoad != null && !double.IsNaN(d.StartLoad.Seconds)) b.Append("<p>Game start took " + F(d.StartLoad.Seconds) + " s (load 1, start-up: not in the scene-load figures below).</p>");
            b.Append("<p>Average " + F(d.AvgLoadSeconds) + " s per load" + (double.IsNaN(mpl) ? "." : ", Mono heap " + (mpl >= 0 ? "+" : "") + F(mpl) + " MB per load (first to last).") + "</p>");
        }

        // ------------------------------------------------------------------ exceptions
        static void Exceptions(StringBuilder b, Digest d)
        {
            b.Append(Sec("exceptions", "Exceptions by mod"));
            if (d.Excs == null) { b.Append(Missing("No exceptions.csv in this session.")); return; }
            if (d.Excs.Count == 0) { b.Append("<p class=\"good\">No exceptions were logged.</p>"); return; }
            b.Append("<p>" + N0(d.ExcTotal) + " exception" + (d.ExcTotal == 1 ? "" : "s") + " in " + d.Excs.Select(e => e.Mod).Distinct().Count() + " mod(s). 'game' = the stock game, 'Redux' = the mod loader itself.</p>");
            var t = new Tbl("Mod", "Exception type", ">Count", ">First at load", "First stack line / message");
            foreach (var e in d.Excs)
                t.Row("<b>" + Esc(e.Mod) + "</b>", CodeEl(e.Type), N0(e.Count), e.FirstLoad == int.MaxValue ? "-" : e.FirstLoad.ToString(),
                    CodeEl(Trunc(string.IsNullOrEmpty(e.Frame) ? "" : e.Frame, 160)) + (string.IsNullOrEmpty(e.Message) ? "" : "<br><span class=\"mut\">" + Esc(Trunc(e.Message, 200)) + "</span>"));
            b.Append(t.ToString());
        }

        // ------------------------------------------------------------------ leaks
        static void LeaksSec(StringBuilder b, Digest d)
        {
            b.Append(Sec("leaks", "Leaks by mod"));
            bool any = false;
            if (d.Subs != null)
            {
                any = true;
                var bad = d.Subs.Where(s => Digest.BadVerdict(s.Verdict)).OrderBy(s => s.Mod).ThenByDescending(s => s.Count).ToList();
                int okc = d.Subs.Where(s => !Digest.BadVerdict(s.Verdict)).Sum(s => s.Count);
                b.Append("<h3>Message subscriptions and update lists</h3>");
                if (bad.Count == 0) b.Append("<p class=\"good\">No subscription outlived its owner (" + N0(okc) + " ordinary rows).</p>");
                else
                {
                    var t = new Tbl("Mod", "Mechanism", "Verdict", ">Count", ">First at load", "Handlers");
                    foreach (var s in bad)
                        t.Row("<b>" + Esc(s.Mod) + "</b>", Esc(s.Mechanism), "<span class=\"bad\">" + Esc(s.Verdict) + "</span>", N0(s.Count), s.FirstLoad == int.MaxValue ? "-" : s.FirstLoad.ToString(), CodeEl(string.Join(", ", s.Handlers)));
                    b.Append(t.ToString() + "<p class=\"mut\">OUTLIVED = still subscribed after its scene ended. DOUBLE = subscribed twice. STRAY = update or input entry whose owner is gone. " + N0(okc) + " other rows were fine.</p>");
                }
            }
            else b.Append(Missing("No subs.csv (Leaks part off or not installed): subscription verdicts not available."));
            if (d.Leaks != null)
            {
                any = true;
                var t = new Tbl("Load", ">Old craft", ">Destroyed objects still referenced", ">Outlived subs", ">Double subs", ">Stray updates", ">Stray inputs");
                foreach (var l in d.Leaks) t.RowCls(l.OldCraft > 0 ? "bad" : null, l.Load.ToString(), l.OldCraft.ToString(), N0(l.DestroyedRef), N0(l.Outlived), N0(l.Doubles), N0(l.StrayUpd), N0(l.StrayInp));
                b.Append("<h3>Per load summary</h3>" + t);
            }
            else b.Append(Missing("No leaks.csv: per-load leak summary not available."));
            if (d.Heap != null) { any = true; HeapSec(b, d.Heap); }
            else b.Append(Missing("No heap census (heap-*.csv): memory growth and old-craft holders not available. Take one from the Crucible window or with a flight."));
            if (!any) { }
        }

        static void HeapSec(StringBuilder b, Heap h)
        {
            b.Append("<h3>Heap census" + (h.LabelA == "(none)" ? " '" + Esc(h.LabelB) + "'" : " '" + Esc(h.LabelA) + "' to '" + Esc(h.LabelB) + "'") + "</h3>");
            if (h.LabelA == "(none)") b.Append("<p class=\"mut\">Only one census file, so no growth can be shown; absolute values only.</p>");
            else b.Append("<p>Roots: " + F(h.RootMbA, "#,##0") + " to " + F(h.RootMbB, "#,##0") + " MB (" + (h.RootMbB - h.RootMbA >= 0 ? "+" : "") + F(h.RootMbB - h.RootMbA, "#,##0") + " MB), " + h.Files + " census files in the session (first and last compared).</p>");
            Func<string, IEnumerable<Tuple<string, HeapRow, HeapRow>>> rows = kind =>
            {
                var keys = new HashSet<string>(h.B.Keys.Concat(h.A.Keys).Where(k => k.StartsWith(kind + "\u0001", StringComparison.Ordinal)));
                return keys.Select(k => Tuple.Create(k.Substring(kind.Length + 1), h.A.ContainsKey(k) ? h.A[k] : null, h.B.ContainsKey(k) ? h.B[k] : null));
            };
            Func<HeapRow, long> by = r => r == null ? 0 : r.Bytes; Func<HeapRow, long> ob = r => r == null ? 0 : r.Objects;
            var roots = rows("root").Where(r => !r.Item1.StartsWith("OLD:", StringComparison.Ordinal)).OrderByDescending(r => by(r.Item3) - by(r.Item2)).Take(12).ToList();
            if (roots.Count > 0)
            {
                var t = new Tbl("Root (what holds the memory)", ">MB now", ">Growth MB", ">Objects now");
                foreach (var r in roots) t.Row(CodeEl(Trunc(r.Item1, 140)), F(by(r.Item3) / 1048576.0, "#,##0.0"), F((by(r.Item3) - by(r.Item2)) / 1048576.0, "+#,##0.0;-#,##0.0;0"), N0(ob(r.Item3)));
                b.Append("<h3>Biggest roots</h3>" + t);
            }
            var old = h.B.Values.Where(x => x.Kind == "old").OrderByDescending(x => x.Bytes).Take(10).ToList();
            if (h.OldMb >= 1 || old.Count > 0)
            {
                b.Append("<h3>Old craft still referenced</h3><p>" + F(h.OldMb, "#,##0") + " MB (" + N0(h.OldObjs) + " objects) are reachable only through old craft or destroyed objects: a leak.</p>");
                if (old.Count > 0)
                {
                    var t = new Tbl("Type", ">MB", ">Objects");
                    foreach (var x in old) t.Row(CodeEl(Trunc(x.Name, 140)), F(x.Bytes / 1048576.0, "#,##0.0"), N0(x.Objects));
                    b.Append(t.ToString());
                }
            }
            var hold = h.B.Values.Where(x => x.Kind == "hold").OrderByDescending(x => x.Bytes).ThenByDescending(x => x.Objects).Take(15).ToList();
            if (hold.Count > 0)
            {
                var t = new Tbl("Live object.field that keeps old objects alive", ">Old objects held", ">References");
                foreach (var x in hold) t.Row(CodeEl(Trunc(x.Name, 200)), N0(x.Bytes), N0(x.Objects));
                b.Append("<h3>Who holds the old craft</h3>" + t);
            }
            var ev = rows("event").Where(r => r.Item3 != null && r.Item3.Bytes > 0 || (r.Item3 != null && ob(r.Item3) > ob(r.Item2))).OrderByDescending(r => by(r.Item3)).ThenByDescending(r => ob(r.Item3) - ob(r.Item2)).Take(15).ToList();
            if (ev.Count > 0)
            {
                var t = new Tbl("Event never unsubscribed (field)", ">Subscribers now", ">Of them destroyed", ">Growth");
                foreach (var r in ev) t.Row(CodeEl(Trunc(r.Item1, 160)), N0(ob(r.Item3)), N0(by(r.Item3)), (ob(r.Item3) - ob(r.Item2) >= 0 ? "+" : "") + N0(ob(r.Item3) - ob(r.Item2)));
                b.Append("<h3>Events with subscribers that are gone</h3>" + t);
            }
            var dead = rows("dead").OrderByDescending(r => ob(r.Item3)).Take(10).ToList();
            if (dead.Count > 0)
            {
                var t = new Tbl("Destroyed Unity object type still referenced", ">Now", ">Growth");
                foreach (var r in dead) t.Row(CodeEl(Trunc(r.Item1, 140)), N0(ob(r.Item3)), (ob(r.Item3) - ob(r.Item2) >= 0 ? "+" : "") + N0(ob(r.Item3) - ob(r.Item2)));
                b.Append("<h3>Destroyed objects still referenced</h3>" + t);
            }
        }

        // ------------------------------------------------------------------ profiler
        static void Profiler(StringBuilder b, Digest d)
        {
            b.Append(Sec("profiler", "Profiler results"));
            if (d.Scripts.Count == 0) { b.Append(Missing("No scripts-*.csv: the script sampler was not run (use \"Profile 30 s\" in the Crucible window).")); return; }
            foreach (var kv in d.Scripts)
            {
                b.Append("<h3>Profile '" + Esc(kv.Key) + "': top methods by self time</h3>");
                var t = new Tbl("Method", "Mod", ">Self ms/frame", ">Total ms/frame", ">Self ms (whole run)", ">Calls (est.)");
                foreach (var r in kv.Value.Take(20)) t.Row(CodeEl(Trunc(r.Method, 140)), "<b>" + Esc(r.Mod) + "</b>", F(r.SelfPF, "0.###"), F(r.TotalPF, "0.###"), N0(r.Self), N0(r.Calls));
                b.Append(t.ToString());
                if (kv.Value.Take(20).Any(r => (r.Method ?? "").Contains(" [patched by ")))
                    b.Append("<p class=\"mut\">\"patched by\" = a game method that one or more mods have changed with Harmony. The time is the whole method as it runs now (the original, the patch and what they call); the stacks cannot split out the patch's own share. Rows named \"engine\" are Unity / runtime internals.</p>");
                var bymod = kv.Value.Where(r => !double.IsNaN(r.SelfPF)).GroupBy(r => r.Mod == "" ? "?" : r.Mod).Select(g => new { g.Key, S = g.Sum(x => x.SelfPF) }).OrderByDescending(x => x.S).Take(8).ToList();
                b.Append("<p class=\"mut\">Self time per mod: " + string.Join(", ", bymod.Select(x => Esc(x.Key) + " " + F(x.S, "0.##") + " ms")) + ".</p>");
            }
        }

        // ------------------------------------------------------------------ flights
        static void FlightsSec(StringBuilder b, Digest d)
        {
            b.Append(Sec("flights", "Flight results"));
            if (d.Flights.Count == 0) { b.Append(Missing("No test flight was run in this session.")); return; }
            foreach (var f in d.Flights)
            {
                int fail = f.Steps.Count(s => !s.Pass && !s.Skip);
                b.Append("<h3>Flight " + Esc(f.Name) + (f.Steps.Count > 0 ? " - " + (fail == 0 ? "<span class=\"good\">all " + f.Steps.Count + " steps passed</span>" : "<span class=\"bad\">" + fail + " of " + f.Steps.Count + " failed</span>") : "") + "</h3>");
                if (f.Steps.Count > 0)
                {
                    var t = new Tbl("Step / expectation", "Result", "Detail");
                    foreach (var s in f.Steps) t.RowCls(s.Pass || s.Skip ? null : "bad", Esc(s.Name), Esc(s.Result), Esc(s.Detail));
                    b.Append(t.ToString());
                }
                if (f.Lines.Count > 0) b.Append("<details><summary>Step log (" + f.Lines.Count + " lines)</summary><pre>" + Esc(string.Join("\n", f.Lines.Take(400))) + "</pre></details>");
            }
        }

        // ------------------------------------------------------------------ hooks / health / version
        static void Hooks(StringBuilder b, Digest d)
        {
            b.Append(Sec("hooks", "Hook check"));
            if (d.Bindings == null) { b.Append(Missing("No bindings.csv in this session.")); return; }
            if (d.Bindings.Count == 0) { b.Append("<p class=\"good\">All " + d.BindTotal + " game hooks were found. Crucible fits this game build.</p>"); return; }
            b.Append("<p>" + d.Bindings.Count + " of " + d.BindTotal + " hooks are not OK. MOVED = found under another name (still works); MISSING = the matching recorder is off.</p>");
            var t = new Tbl("Part", "Kind", "Name", "Status", "Found as");
            foreach (var x in d.Bindings) t.RowCls(x.Status.Equals("MISSING", StringComparison.OrdinalIgnoreCase) ? "bad" : null, Esc(x.Part), Esc(x.Kind), CodeEl(x.Name), Esc(x.Status), CodeEl(x.FoundAs));
            b.Append(t.ToString());
        }

        static void Health(StringBuilder b, Digest d)
        {
            b.Append(Sec("health", "Crucible's own health"));
            bool any = false;
            if (d.Events != null)
            {
                var off = d.Events.Where(e => e.Kind == "part_off").ToList();
                if (off.Count > 0)
                {
                    any = true;
                    var t = new Tbl(">Time", "A part switched itself off");
                    foreach (var e in off) t.Row(Clock(e.T), Esc(e.Detail));
                    b.Append(t.ToString());
                }
            }
            if (d.Excs != null)
            {
                var own = d.Excs.Where(e => e.Mod == "Crucible").ToList();
                if (own.Count > 0)
                {
                    any = true;
                    var t = new Tbl("Exception type", ">Count", "First stack line");
                    foreach (var e in own) t.Row(CodeEl(e.Type), N0(e.Count), CodeEl(Trunc(e.Frame, 160)));
                    b.Append(t.ToString());
                }
            }
            if (d.Events == null && d.Excs == null) b.Append(Missing("No events.csv or exceptions.csv, so Crucible's own faults cannot be checked."));
            else if (!any) b.Append("<p class=\"good\">Crucible switched nothing off and threw no exceptions.</p>");
            if (d.Absent.Count > 0) b.Append("<p class=\"mut\">Files not in this session folder (their sections say so): " + Esc(string.Join(", ", d.Absent)) + ".</p>");
        }

        static void Version(StringBuilder b, Digest d, Digest c)
        {
            b.Append(Sec("version", "Version stamp"));
            if (!d.HasSessionJson) { b.Append(Missing("No session.json: build and mod versions unknown.")); return; }
            var t = new StringBuilder("<table class=\"kv\">");
            Action<string, string> kv = (k, v) => { if (!string.IsNullOrEmpty(v)) t.Append("<tr><td>" + Esc(k) + "</td><td>" + Esc(v) + "</td></tr>"); };
            kv("Session", d.Id); kv("Started (UTC)", d.Started); kv("Ended (UTC)", d.Ended);
            if (d.CleanExit.HasValue) kv("Exit", d.CleanExit.Value ? "clean" : "NOT clean (crash or kill)");
            foreach (var p in d.Ver) kv(p.Key, p.Value);
            t.Append("</table>");
            b.Append(t);
            if (d.Mods.Count > 0)
            {
                var mt = new Tbl("Mod", "Version");
                foreach (var m in d.Mods.OrderBy(m => m.Key, StringComparer.OrdinalIgnoreCase)) mt.Row(Esc(m.Key), Esc(m.Value));
                b.Append("<h3>Mods loaded</h3>" + mt);
            }
            if (d.Changed.Count > 0) b.Append("<h3>Crucible settings that differ from the defaults</h3><p class=\"mono\">" + Esc(string.Join("   ", d.Changed)) + "</p>");
        }
    }
}
