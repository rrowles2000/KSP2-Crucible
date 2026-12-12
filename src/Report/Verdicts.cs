using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Crucible.Report
{
    public sealed class Verdict
    {
        public int Sev;        // 0 = problem, 1 = warning, 2 = note
        public string Key;     // stable id, used by compare mode to see which verdicts appeared / went away
        public string Mod;     // mod responsible ("" when it is not one mod)
        public string Text;
        public string Section; // anchor of the section with the details
        public static string SevName(int s) => s == 0 ? "PROBLEM" : s == 1 ? "WARNING" : "NOTE";
    }

    public static class Verdicts
    {
        static string F(double v, string fmt = "0.#") => v.ToString(fmt, CultureInfo.InvariantCulture);
        static string N0(double v) => v.ToString("#,##0", CultureInfo.InvariantCulture);
        static string Plural(int n, string one, string many) => n == 1 ? one : many;

        public static List<Verdict> Build(Digest d)
        {
            var v = new List<Verdict>();
            Action<int, string, string, string, string> add = (sev, key, mod, text, sec) => v.Add(new Verdict { Sev = sev, Key = key, Mod = mod ?? "", Text = text, Section = sec });

            if (d.CleanExit == false)
                add(1, "session|unclean", "", "The game did not exit cleanly (crash, kill or power loss); the last part of the data may be missing.", "version");

            // exceptions, grouped by mod + type
            if (d.Excs != null)
                foreach (var e in d.Excs)
                {
                    if (e.Mod == "Crucible") continue;  // shown under Crucible health
                    string first = e.FirstLoad == int.MaxValue ? "" : $" (first at load {e.FirstLoad})";
                    int sev = e.Count >= 100 || e.Mod != "game" ? 0 : 1;
                    add(sev, "exc|" + e.Mod + "|" + e.Type, e.Mod, $"{e.Mod}: {N0(e.Count)} x {e.Type}{first}", "exceptions");
                }

            // subscriptions that outlived their scene and other bad verdicts, per mod + mechanism
            if (d.Subs != null)
                foreach (var s in d.Subs.Where(x => Digest.BadVerdict(x.Verdict)).OrderByDescending(x => x.Count))
                {
                    string h = s.Handlers.Count > 0 ? " (" + string.Join(", ", s.Handlers.Take(3)) + (s.Handlers.Count > 3 ? ", ..." : "") + ")" : "";
                    string what = (s.Mechanism ?? "").Length > 0 ? s.Mechanism + " subscription" : "subscription";
                    string vd = (s.Verdict ?? "").ToLowerInvariant();
                    string text;
                    if (vd.Contains("outlived")) text = $"{s.Mod}: {N0(s.Count)} {what}{(s.Count == 1 ? "" : "s")} outlived {Plural(s.Count, "its", "their")} scene{h}";
                    else if (vd.Contains("double")) text = $"{s.Mod}: {N0(s.Count)} {what}{(s.Count == 1 ? "" : "s")} added twice (DOUBLE){h}";
                    else text = $"{s.Mod}: {N0(s.Count)} x {s.Verdict} ({(s.Mechanism ?? "")}){h}";
                    add(0, "subs|" + s.Mod + "|" + s.Mechanism + "|" + vd, s.Mod, text, "leaks");
                }

            // old craft still referenced, from leaks.csv (last load) and the heap census
            if (d.Leaks != null && d.Leaks.Count > 0)
            {
                var last = d.Leaks[d.Leaks.Count - 1];
                int worst = d.Leaks.Max(x => x.OldCraft);
                if (worst > 0)
                    add(0, "leak|oldcraft", "", $"{worst} old craft still in memory after a scene load (last load: {last.OldCraft}); they should be 0.", "leaks");
                if (last.DestroyedRef > 0)
                    add(1, "leak|destroyed", "", $"{N0(last.DestroyedRef)} destroyed Unity objects are still referenced after the last load.", "leaks");
            }
            if (d.Heap != null)
            {
                var h = d.Heap;
                var holders = h.B.Values.Where(x => x.Kind == "hold").OrderByDescending(x => x.Bytes).ThenByDescending(x => x.Objects).ToList();
                if (h.OldMb >= 1)
                {
                    string by = holders.Count > 0 ? " Held by: " + holders[0].Name + (holders.Count > 1 ? " (+" + (holders.Count - 1) + " more holders)" : "") + "." : "";
                    add(0, "heap|old", "", $"Old craft are still referenced: {F(h.OldMb, "#,##0")} MB reachable only through them.{by}", "leaks");
                }
                if (h.LabelA != "(none)")
                {
                    double grow = h.RootMbB - h.RootMbA;
                    if (grow >= 20)
                    {
                        var top = h.B.Values.Where(x => x.Kind == "root" && !x.Name.StartsWith("OLD:", StringComparison.Ordinal))
                            .Select(x => new { x.Name, G = x.Bytes - (h.A.ContainsKey("root\u0001" + x.Name) ? h.A["root\u0001" + x.Name].Bytes : 0) })
                            .OrderByDescending(x => x.G).FirstOrDefault();
                        string t = top != null && top.G > 0 && top.G / 1048576.0 >= grow * 0.25 ? $"; biggest growth: {top.Name} (+{F(top.G / 1048576.0, "#,##0")} MB)" : "";
                        add(grow >= 100 ? 0 : 1, "heap|growth", "", $"The heap census grew by {F(grow, "#,##0")} MB between '{h.LabelA}' and '{h.LabelB}'{t}.", "leaks");
                    }
                }
            }
            double perLoad = d.MonoMbPerLoad;
            // Mono "used" memory includes garbage not yet collected, so this is only a hint; a heap census pair is the real answer
            if (!double.IsNaN(perLoad) && perLoad >= 50 && d.Heap == null)
                add(1, "mono|perload", "", $"Mono memory in use rose about {F(perLoad, "#,##0")} MB per repeat scene load (loads.csv; includes garbage not yet collected - take a heap census before and after to confirm a leak).", "loads");

            // loads
            if (d.Loads != null && d.Loads.Count > 0)
            {
                var st = d.StartLoad;
                if (st != null && !double.IsNaN(st.Seconds)) add(2, "loads|start", "", $"The game start took {F(st.Seconds)} s (start-up load, not counted in the scene-load figures).", "loads");
                double avg = d.AvgLoadSeconds, worst = d.WorstAfterLoad;
                if (!double.IsNaN(avg) && (avg >= 8 || (!double.IsNaN(worst) && worst >= 500)))
                {
                    string w = double.IsNaN(worst) ? "" : $", the worst frame after loading was {N0(worst)} ms";
                    add(avg >= 20 || worst >= 2000 ? 0 : 1, "loads|slow", "", $"Scene loads take {F(avg)} s on average{w}.", "loads");
                }
                else if (!double.IsNaN(avg))
                    add(2, "loads|ok", "", $"{d.LoadCount} scene {Plural(d.LoadCount, "load", "loads")}, {F(avg)} s on average" + (double.IsNaN(worst) ? "." : $", worst frame after loading {N0(worst)} ms."), "loads");
            }

            // frame rate
            if (d.Perf != null && d.Perf.Count > 0)
            {
                double fps = d.MedianFps, p95 = d.MedianP95;
                if (!double.IsNaN(fps) && fps < 30)
                    add(fps < 15 ? 0 : 1, "perf|lowfps", "", $"Median frame rate is {F(fps)} fps (median frame p95 {F(p95)} ms).", "frames");
                else if (!double.IsNaN(fps))
                    add(2, "perf|fps", "", $"Median frame rate {F(fps)} fps (median frame p95 {F(p95)} ms).", "frames");
                var spikes = d.Perf.Count(p => !double.IsNaN(p.Max) && p.Max >= 250 && (p.State ?? "").IndexOf("Load", StringComparison.OrdinalIgnoreCase) < 0);
                if (spikes > 0)
                    add(spikes >= 10 ? 1 : 2, "perf|spikes", "", $"{spikes} seconds outside scene loads contained a frame slower than 250 ms.", "frames");
            }
            if (d.Hitches > 0)
                add(2, "hitch|count", "", $"{d.Hitches} hitch {Plural(d.Hitches, "frame", "frames")} recorded" + (double.IsNaN(d.HitchWorst) ? "." : $", the worst {N0(d.HitchWorst)} ms."), "frames");

            // profiler: the single costliest method that belongs to a mod
            foreach (var kv in d.Scripts)
            {
                Func<ScriptRow, double> cost = x => double.IsNaN(x.SelfPF) ? 0 : x.SelfPF;
                var top = kv.Value.Where(x => cost(x) > 0 && x.Mod != "game" && x.Mod != "Redux" && x.Mod != "Crucible" && x.Mod != "engine" && x.Mod != "?" && x.Mod != "")
                    .OrderByDescending(cost).FirstOrDefault();
                if (top != null && cost(top) >= 0.3)
                    add(cost(top) >= 2 ? 1 : 2, "prof|" + kv.Key + "|" + top.Mod, top.Mod, $"{top.Mod}: {top.Method} costs {F(cost(top), "0.##")} ms per frame (profile '{kv.Key}').", "profiler");
            }

            // profiler: patched game methods among the 10 costliest by total time (the cost includes the patch and what it calls)
            foreach (var kv in d.Scripts)
            {
                int rank = 0;
                foreach (var x in kv.Value.Where(x => !double.IsNaN(x.TotalPF)).OrderByDescending(x => x.TotalPF).Take(10))
                {
                    rank++;
                    int pb = (x.Method ?? "").IndexOf(" [patched by ");
                    if (pb < 0 || x.TotalPF < 0.05) continue;
                    string mods = x.Method.Substring(pb + 13).TrimEnd(']');
                    string m = x.Method.Substring(0, pb); int d2 = m.LastIndexOf('.'); if (d2 > 0) { int d1 = m.LastIndexOf('.', d2 - 1); m = m.Substring(d1 + 1); }
                    add(2, "prof|patched|" + kv.Key + "|" + m, "", $"{m} is patched by {mods} and costs {F(x.TotalPF, "0.##")} ms/frame in total, counting the patch and everything it calls (profile '{kv.Key}', rank {rank}).", "profiler");
                }
            }

            // flights
            foreach (var f in d.Flights)
            {
                int failed = f.Steps.Count(s => !s.Pass && !s.Skip), skipped = f.Steps.Count(s => s.Skip);
                string sk = skipped > 0 ? $" ({skipped} skipped)" : "";
                if (f.Steps.Count > 0)
                    add(failed > 0 ? 0 : 2, "flight|" + f.Name, "", failed > 0 ? $"Flight '{f.Name}': {failed} of {f.Steps.Count} steps failed{sk}." : $"Flight '{f.Name}': all {f.Steps.Count - skipped} steps passed{sk}.", "flights");
            }

            // hooks
            if (d.Bindings != null && d.Bindings.Count > 0)
            {
                var byPart = d.Bindings.GroupBy(b => b.Part);
                foreach (var g in byPart)
                {
                    int missing = g.Count(b => string.Equals(b.Status, "MISSING", StringComparison.OrdinalIgnoreCase));
                    int moved = g.Count() - missing;
                    string t = $"Game hook check, Crucible/{g.Key}: " + (missing > 0 ? $"{missing} hook{(missing == 1 ? "" : "s")} missing" : "") + (missing > 0 && moved > 0 ? ", " : "") + (moved > 0 ? $"{moved} found under another name" : "") + " (this game build differs from the one Crucible knows).";
                    add(missing > 0 ? 1 : 2, "bind|" + g.Key, "Crucible", t, "hooks");
                }
            }

            // Crucible's own health
            if (d.Events != null)
                foreach (var e in d.Events.Where(x => x.Kind == "part_off"))
                    add(1, "crucible|off|" + e.Detail, "Crucible", "Crucible switched a part off: " + e.Detail, "health");
            if (d.Excs != null)
            {
                int c = d.Excs.Where(e => e.Mod == "Crucible").Sum(e => e.Count);
                if (c > 0) add(1, "crucible|exc", "Crucible", $"Crucible itself threw {N0(c)} {Plural(c, "exception", "exceptions")}; see Crucible health.", "health");
            }

            if (!v.Any(x => x.Sev <= 1))
            {
                string have = d.Present.Count == 0 ? "no data files were found in this folder" : "checked: " + string.Join(", ", d.Present);
                v.Insert(0, new Verdict { Sev = 2, Key = "none", Mod = "", Text = "No problems found in the recorded data (" + have + ").", Section = "version" });
            }
            return v.OrderBy(x => x.Sev).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
        }
    }
}
