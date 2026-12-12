using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Crucible.Report
{
    public sealed class PerfPt { public double T, Fps, P50, P95, Max, Mono, Unity, Vram, GpuWait; public int Load; public string State; }
    public sealed class Ev { public double T; public int Load; public string State, Kind, Detail; }
    public sealed class LoadRow { public int Load; public string To; public double Seconds = double.NaN, Worst10 = double.NaN, GpuWait = double.NaN, MonoBefore = double.NaN, MonoAfter = double.NaN, VramAfter = double.NaN; }
    public sealed class ExcGroup { public string Mod, Type, Message, Frame; public int Count; public int FirstLoad = int.MaxValue; public double FirstT = double.NaN; }
    public sealed class SubGroup { public string Mod, Mechanism, Verdict, Type; public int Count; public int FirstLoad = int.MaxValue; public List<string> Handlers = new List<string>(); }
    public sealed class HeapRow { public string Kind, Name; public long Objects, Bytes; }
    public sealed class Heap
    {
        public string LabelA, LabelB; public int Files;
        public Dictionary<string, HeapRow> A = new Dictionary<string, HeapRow>(), B = new Dictionary<string, HeapRow>();
        public double RootMbA, RootMbB, OldMb; public long OldObjs;
    }
    public sealed class ScriptRow { public string Method, Mod; public double Self, Total, Calls, SelfPF = double.NaN, TotalPF = double.NaN; }
    public sealed class StepRow { public string Name, Result, Detail; public bool Pass, Skip; }
    public sealed class FlightInfo { public string Name; public List<StepRow> Steps = new List<StepRow>(); public List<string> Lines = new List<string>(); }
    public sealed class BindRow { public string Part, Kind, Name, Status, FoundAs; }
    public sealed class LeakRow { public int Load, OldCraft, DestroyedRef, Outlived, Doubles, StrayUpd, StrayInp; }

    // Everything the report knows about one session folder. Missing files leave the matching member null / empty.
    public sealed class Digest
    {
        public string Dir, Id;
        public bool HasSessionJson;
        public string Started, Ended; public bool? CleanExit;
        public Dictionary<string, string> Ver = new Dictionary<string, string>();
        public List<KeyValuePair<string, string>> Mods = new List<KeyValuePair<string, string>>();
        public List<string> Changed = new List<string>();
        public List<string> Present = new List<string>(), Absent = new List<string>();

        public List<PerfPt> Perf;            // null = no perf.csv
        public List<Ev> Events;              // null = no events.csv
        public List<LoadRow> Loads;          // null = neither loads.csv nor events with loads
        public bool LoadsFromEvents;
        public List<ExcGroup> Excs;          // null = no exceptions.csv
        public int ExcTotal;
        public List<SubGroup> Subs;          // null = no subs.csv
        public List<LeakRow> Leaks;          // null = no leaks.csv
        public Heap Heap;                    // null = no heap files
        public Dictionary<string, List<ScriptRow>> Scripts = new Dictionary<string, List<ScriptRow>>();
        public List<FlightInfo> Flights = new List<FlightInfo>();
        public List<BindRow> Bindings;       // null = no bindings.csv
        public int BindTotal;
        public int Hitches = -1; public double HitchWorst = double.NaN; public Table HitchTable;

        public static Digest Load(string dir)
        {
            var d = new Digest { Dir = dir, Id = Path.GetFileName(dir.TrimEnd('/', '\\')) };
            d.ReadSession(); d.ReadPerf(); d.ReadEvents(); d.ReadLoads(); d.ReadExceptions(); d.ReadSubs();
            d.ReadLeaks(); d.ReadHeap(); d.ReadScripts(); d.ReadFlights(); d.ReadBindings(); d.ReadHitch();
            return d;
        }

        string P(string f) => Path.Combine(Dir, f);
        void Have(string name, bool ok) { (ok ? Present : Absent).Add(name); }

        // ------------------------------------------------------------------ session.json
        void ReadSession()
        {
            string p = P("session.json");
            HasSessionJson = File.Exists(p);
            Have("session.json", HasSessionJson);
            if (!HasSessionJson) return;
            object o = null;
            string jt = Table.ReadText(p); if (jt != null) o = MiniJson.Parse(jt);
            if (o == null) return;
            string[][] keys =
            {
                new[] { "Redux build", "redux", "reduxversion", "redux_version" }, new[] { "Channel", "channel" },
                new[] { "Unity", "unity", "unityversion" }, new[] { "Game assembly (MVID)", "gameassemblymvid", "mvid" },
                new[] { "Game assembly (SHA-256)", "gameassemblysha256", "sha256" }, new[] { "Crucible", "crucibleversion", "crucible" },
                new[] { "OS", "os" }
            };
            foreach (var k in keys)
                for (int i = 1; i < k.Length; i++)
                {
                    string v = MiniJson.Text(MiniJson.Find(o, k[i]));
                    if (!string.IsNullOrEmpty(v)) { Ver[k[0]] = v; break; }
                }
            Started = MiniJson.Text(MiniJson.Find(o, "started"));
            Ended = MiniJson.Text(MiniJson.Find(o, "ended"));
            var ce = MiniJson.Find(o, "clean_exit");
            if (ce is bool) CleanExit = (bool)ce;
            var mods = MiniJson.Find(o, "mods");
            var ml = mods as List<object>;
            if (ml != null)
                foreach (var m in ml)
                {
                    var md = m as Dictionary<string, object>;
                    if (md != null)
                    {
                        string n = MiniJson.Text(MiniJson.Find(md, "name")) ?? MiniJson.Text(MiniJson.Find(md, "mod_id")) ?? MiniJson.Text(MiniJson.Find(md, "id")) ?? "?";
                        Mods.Add(new KeyValuePair<string, string>(n, MiniJson.Text(MiniJson.Find(md, "version")) ?? ""));
                    }
                    else Mods.Add(new KeyValuePair<string, string>(MiniJson.Text(m) ?? "?", ""));
                }
            var mdict = mods as Dictionary<string, object>;
            if (mdict != null) foreach (var kv in mdict) Mods.Add(new KeyValuePair<string, string>(kv.Key, MiniJson.Text(kv.Value) ?? ""));
            var ch = MiniJson.Find(o, "changed_settings") ?? MiniJson.Find(o, "settings_changed") ?? MiniJson.Find(o, "settings_differ") ?? MiniJson.Find(o, "non_default_settings") ?? MiniJson.Find(o, "settings");
            var chd = ch as Dictionary<string, object>;
            if (chd != null) foreach (var kv in chd) Changed.Add(kv.Key + "=" + MiniJson.Text(kv.Value));
            var chl = ch as List<object>;
            if (chl != null) foreach (var e in chl) Changed.Add(MiniJson.Text(e) ?? "?");
        }

        // ------------------------------------------------------------------ perf.csv
        void ReadPerf()
        {
            var t = Table.Read(P("perf.csv"));
            Have("perf.csv", t != null);
            if (t == null) return;
            int cT = t.Col("t_real", "t_s"), cL = t.Col("load"), cS = t.Col("game_state", "state"), cF = t.Col("fps"),
                c50 = t.Col("frame_ms_p50", "ft_p50_ms"), c95 = t.Col("frame_ms_p95", "ft_p95_ms"), cMx = t.Col("frame_ms_max", "ft_max_ms"),
                cM = t.Col("mono_mb"), cU = t.Col("unity_mb"), cV = t.Col("vram_mb"), cG = t.Col("gpu_wait_ms");
            Perf = new List<PerfPt>();
            foreach (var r in t.Rows)
            {
                double ti = Table.N(r, cT);
                if (double.IsNaN(ti)) continue;
                double l = Table.N(r, cL);
                Perf.Add(new PerfPt
                {
                    T = ti, Load = double.IsNaN(l) ? 0 : (int)l, State = Table.S(r, cS), Fps = Table.N(r, cF),
                    P50 = Table.N(r, c50), P95 = Table.N(r, c95), Max = Table.N(r, cMx),
                    Mono = Table.N(r, cM), Unity = Table.N(r, cU), Vram = Table.N(r, cV), GpuWait = Table.N(r, cG)
                });
            }
        }

        // ------------------------------------------------------------------ events.csv
        void ReadEvents()
        {
            var t = Table.Read(P("events.csv"));
            Have("events.csv", t != null);
            if (t == null) return;
            int cT = t.Col("t_real", "real_s"), cL = t.Col("load"), cS = t.Col("game_state"), cK = t.Col("kind", "event"), cD = t.Col("detail");
            Events = new List<Ev>();
            foreach (var r in t.Rows)
            {
                double l = Table.N(r, cL);
                Events.Add(new Ev { T = Table.N(r, cT), Load = double.IsNaN(l) ? 0 : (int)l, State = Table.S(r, cS), Kind = Table.S(r, cK), Detail = Table.S(r, cD) });
            }
        }

        // ------------------------------------------------------------------ loads.csv (else derived from events)
        void ReadLoads()
        {
            var t = Table.Read(P("loads.csv"));
            Have("loads.csv", t != null);
            if (t != null)
            {
                int cL = t.Col("load"), cTo = t.Col("to"), cS = t.Col("seconds"), cW = t.Col("worst_frame_first10s_ms"),
                    cG = t.Col("first_gpu_wait_ms"), cMb = t.Col("mono_mb_before"), cMa = t.Col("mono_mb_after"), cV = t.Col("vram_mb_after");
                Loads = new List<LoadRow>();
                foreach (var r in t.Rows)
                    Loads.Add(new LoadRow
                    {
                        Load = (int)(double.IsNaN(Table.N(r, cL)) ? 0 : Table.N(r, cL)), To = Table.S(r, cTo), Seconds = Table.N(r, cS),
                        Worst10 = Table.N(r, cW), GpuWait = Table.N(r, cG), MonoBefore = Table.N(r, cMb), MonoAfter = Table.N(r, cMa), VramAfter = Table.N(r, cV)
                    });
                foreach (var l in Loads) if (l.Seconds <= 0.001) l.Seconds = double.NaN;  // 0 = not measured
                return;
            }
            if (Events == null) return;
            var ends = Events.Where(e => e.Kind == "load_end").ToList();
            if (ends.Count == 0) return;
            LoadsFromEvents = true;
            Loads = new List<LoadRow>();
            Ev start = null;
            foreach (var e in Events)
            {
                if (e.Kind == "load_start") start = e;
                else if (e.Kind == "load_end")
                {
                    var lr = new LoadRow { Load = e.Load, To = e.Detail };
                    if (start != null && !double.IsNaN(start.T) && !double.IsNaN(e.T)) lr.Seconds = e.T - start.T;
                    Loads.Add(lr); start = null;
                }
            }
        }

        // ------------------------------------------------------------------ exceptions.csv
        void ReadExceptions()
        {
            var t = Table.Read(P("exceptions.csv"));
            Have("exceptions.csv", t != null);
            if (t == null) return;
            int cT = t.Col("t_real"), cL = t.Col("load"), cM = t.Col("mod"), cTy = t.Col("type"), cMs = t.Col("message"),
                cF = t.Col("first_frame_of_stack", "first_frame", "stack"), cN = t.Col("count");
            var g = new Dictionary<string, ExcGroup>();
            Excs = new List<ExcGroup>();
            foreach (var r in t.Rows)
            {
                string mod = Table.S(r, cM), type = Table.S(r, cTy);
                if (mod == "") mod = "unknown";
                double n = Table.N(r, cN); int cnt = double.IsNaN(n) ? 1 : (int)n;
                string key = mod + "|" + type;
                ExcGroup e;
                if (!g.TryGetValue(key, out e))
                {
                    g[key] = e = new ExcGroup { Mod = mod, Type = type, Message = Table.S(r, cMs), Frame = Table.S(r, cF), FirstT = Table.N(r, cT) };
                    Excs.Add(e);
                }
                e.Count += cnt; ExcTotal += cnt;
                double l = Table.N(r, cL);
                if (!double.IsNaN(l) && (int)l < e.FirstLoad) e.FirstLoad = (int)l;
            }
            Excs = Excs.OrderByDescending(e => e.Count).ToList();
        }

        // ------------------------------------------------------------------ subs.csv / leaks.csv
        public static bool BadVerdict(string v)
        {
            v = (v ?? "").ToLowerInvariant();
            // docs/formats-leaks.md: bad = OUTLIVED, DOUBLE, STRAY, destroyed, missed, event-never-unsubscribed, old craft.
            // Not bad: kept (normal service), gone (let go properly), LIVE (owner model wrong for it, informational, should be 0).
            if (v == "kept" || v == "gone" || v == "live" || v == "live?") return false;
            return v.Contains("outlived") || v.Contains("double") || v.Contains("stray") || v.Contains("destroyed") || v.Contains("missed") || v.Contains("never") || v.Contains("old craft");
        }

        void ReadSubs()
        {
            var t = Table.Read(P("subs.csv"));
            Have("subs.csv", t != null);
            if (t == null) return;
            int cL = t.Col("load"), cMe = t.Col("mechanism"), cM = t.Col("mod"), cTy = t.Col("type"), cH = t.Col("handler"), cV = t.Col("verdict"), cN = t.Col("count");
            var g = new Dictionary<string, SubGroup>();
            Subs = new List<SubGroup>();
            foreach (var r in t.Rows)
            {
                string mod = Table.S(r, cM); if (mod == "") mod = "unknown";
                string mech = Table.S(r, cMe), ver = Table.S(r, cV);
                string key = mod + "|" + mech + "|" + ver.ToLowerInvariant();
                SubGroup s;
                if (!g.TryGetValue(key, out s)) { g[key] = s = new SubGroup { Mod = mod, Mechanism = mech, Verdict = ver }; Subs.Add(s); }
                double n = Table.N(r, cN);
                s.Count += double.IsNaN(n) ? 1 : (int)n;
                if (s.Type == null) s.Type = Table.S(r, cTy);
                double l = Table.N(r, cL);
                if (!double.IsNaN(l) && (int)l < s.FirstLoad) s.FirstLoad = (int)l;
                string h = Table.S(r, cH);
                if (h != "" && !s.Handlers.Contains(h) && s.Handlers.Count < 6) s.Handlers.Add(h);
            }
        }

        void ReadLeaks()
        {
            var t = Table.Read(P("leaks.csv"));
            Have("leaks.csv", t != null);
            if (t == null) return;
            int cL = t.Col("load"), cO = t.Col("old_craft"), cD = t.Col("destroyed_referenced"), cOu = t.Col("outlived_subs"),
                cDb = t.Col("double_subs"), cSu = t.Col("stray_updates"), cSi = t.Col("stray_inputs");
            Leaks = new List<LeakRow>();
            Func<string[], int, int> I = (r, c) => { double v = Table.N(r, c); return double.IsNaN(v) ? 0 : (int)v; };
            foreach (var r in t.Rows)
                Leaks.Add(new LeakRow { Load = I(r, cL), OldCraft = I(r, cO), DestroyedRef = I(r, cD), Outlived = I(r, cOu), Doubles = I(r, cDb), StrayUpd = I(r, cSu), StrayInp = I(r, cSi) });
        }

        // ------------------------------------------------------------------ heap-*.csv (kind,name,objects,bytes)
        void ReadHeap()
        {
            var files = Directory.GetFiles(Dir, "heap-*.csv");
            Have("heap-*.csv", files.Length > 0);
            if (files.Length == 0) return;
            var ordered = files.OrderBy(f => File.GetLastWriteTimeUtc(f)).ThenBy(f => f, StringComparer.Ordinal).ToList();
            Heap = new Heap { Files = files.Length };
            Func<string, Dictionary<string, HeapRow>> rd = f =>
            {
                var d = new Dictionary<string, HeapRow>();
                var t = Table.Read(f); if (t == null) return d;
                int cK = t.Col("kind"), cN = t.Col("name"), cO = t.Col("objects"), cB = t.Col("bytes");
                foreach (var r in t.Rows)
                {
                    double o = Table.N(r, cO), b = Table.N(r, cB);
                    var hr = new HeapRow { Kind = Table.S(r, cK), Name = Table.S(r, cN), Objects = double.IsNaN(o) ? 0 : (long)o, Bytes = double.IsNaN(b) ? 0 : (long)b };
                    d[hr.Kind + "\u0001" + hr.Name] = hr;
                }
                return d;
            };
            string fa = ordered[0], fb = ordered[ordered.Count - 1];
            Heap.LabelA = Path.GetFileNameWithoutExtension(fa).Substring(5);
            Heap.LabelB = Path.GetFileNameWithoutExtension(fb).Substring(5);
            Heap.A = rd(fa); Heap.B = ordered.Count > 1 ? rd(fb) : new Dictionary<string, HeapRow>();
            if (ordered.Count == 1) { Heap.B = Heap.A; Heap.A = new Dictionary<string, HeapRow>(); Heap.LabelA = "(none)"; }
            Func<Dictionary<string, HeapRow>, string, double> mb = (m, kind) => m.Values.Where(x => x.Kind == kind).Sum(x => (double)x.Bytes) / 1048576.0;
            Heap.RootMbA = mb(Heap.A, "root"); Heap.RootMbB = mb(Heap.B, "root");
            // "OLD: reachable only through old craft" is a root row in the census; it is part of the root total.
            foreach (var x in Heap.B.Values) if (x.Kind == "old") { Heap.OldMb += x.Bytes / 1048576.0; Heap.OldObjs += x.Objects; }
            foreach (var x in Heap.B.Values) if (x.Kind == "root" && x.Name.StartsWith("OLD:", StringComparison.Ordinal)) { Heap.OldMb = Math.Max(Heap.OldMb, x.Bytes / 1048576.0); Heap.OldObjs = Math.Max(Heap.OldObjs, x.Objects); }
        }

        // ------------------------------------------------------------------ scripts-*.csv
        void ReadScripts()
        {
            var files = Directory.GetFiles(Dir, "scripts-*.csv");
            Have("scripts-*.csv", files.Length > 0);
            foreach (var f in files.OrderBy(x => x, StringComparer.Ordinal))
            {
                var t = Table.Read(f); if (t == null) continue;
                int cM = t.Col("method"), cMo = t.Col("mod"), cS = t.Col("self_ms"), cT = t.Col("total_ms"), cC = t.Col("calls_est", "calls"), cSp = t.Col("self_ms_per_frame"), cTp = t.Col("total_ms_per_frame");
                var l = new List<ScriptRow>();
                foreach (var r in t.Rows) l.Add(new ScriptRow { Method = Table.S(r, cM), Mod = Table.S(r, cMo), Self = Table.N(r, cS), Total = Table.N(r, cT), Calls = Table.N(r, cC), SelfPF = Table.N(r, cSp), TotalPF = Table.N(r, cTp) });
                Scripts[Path.GetFileNameWithoutExtension(f).Substring(8)] = l.OrderByDescending(x => double.IsNaN(x.Self) ? -1 : x.Self).ToList();
            }
        }

        // ------------------------------------------------------------------ flight-<name>.txt + flight.csv
        void ReadFlights()
        {
            var txts = Directory.GetFiles(Dir, "flight-*.txt").OrderBy(x => x, StringComparer.Ordinal).ToList();
            var csv = Table.Read(P("flight.csv"));
            Have("flight-*.txt / flight.csv", txts.Count > 0 || csv != null);
            foreach (var f in txts)
            {
                var fi = new FlightInfo { Name = Path.GetFileNameWithoutExtension(f).Substring(7) };
                string ft = Table.ReadText(f); if (ft != null) fi.Lines = ft.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                Flights.Add(fi);
            }
            if (csv == null) return;
            // flight.csv: pass/fail per expect. Column names are guessed (Flights documents them in docs/formats-flights.md).
            int cF = csv.Col("flight", "name"), cS = csv.Col("command", "expect", "check", "what", "step"), cR = csv.Col("result", "status", "pass", "ok", "verdict"),
                cD = csv.Col("detail", "message", "note", "actual");
            if (cR < 0) return;  // not a step table (e.g. a telemetry flight.csv): leave it out rather than guess
            var byName = new Dictionary<string, FlightInfo>();
            foreach (var fi in Flights) byName[fi.Name] = fi;
            foreach (var r in csv.Rows)
            {
                string fname = cF >= 0 ? Table.S(r, cF) : (Flights.Count > 0 ? Flights[0].Name : "flight");
                FlightInfo fi;
                if (!byName.TryGetValue(fname, out fi)) { byName[fname] = fi = new FlightInfo { Name = fname }; Flights.Add(fi); }
                string res = Table.S(r, cR).Trim();
                string low = res.ToLowerInvariant();
                fi.Steps.Add(new StepRow { Name = Table.S(r, cS), Result = res, Detail = Table.S(r, cD), Pass = low == "pass" || low == "ok" || low == "true" || low == "1" || low == "passed", Skip = low == "skip" });
            }
        }

        // ------------------------------------------------------------------ bindings.csv, hitch.csv
        void ReadBindings()
        {
            var t = Table.Read(P("bindings.csv"));
            Have("bindings.csv", t != null);
            if (t == null) return;
            int cP = t.Col("part"), cK = t.Col("kind"), cN = t.Col("name"), cS = t.Col("status"), cF = t.Col("found_as");
            Bindings = new List<BindRow>();
            foreach (var r in t.Rows)
            {
                BindTotal++;
                var b = new BindRow { Part = Table.S(r, cP), Kind = Table.S(r, cK), Name = Table.S(r, cN), Status = Table.S(r, cS), FoundAs = Table.S(r, cF) };
                if (!string.Equals(b.Status, "OK", StringComparison.OrdinalIgnoreCase)) Bindings.Add(b);
            }
        }

        void ReadHitch()
        {
            var t = Table.Read(P("hitch.csv"));
            Have("hitch.csv", t != null);
            if (t == null) return;
            Hitches = t.Rows.Count; HitchTable = t;
            int c = t.Col("frame_ms", "ms", "ft_ms", "frame_time_ms", "total_ms");
            if (c >= 0) foreach (var r in t.Rows) { double v = Table.N(r, c); if (!double.IsNaN(v) && (double.IsNaN(HitchWorst) || v > HitchWorst)) HitchWorst = v; }
        }

        // ------------------------------------------------------------------ helpers shared by verdicts / html
        public double MedianFps
        {
            get
            {
                if (Perf == null) return double.NaN;
                var v = Perf.Where(p => !double.IsNaN(p.Fps) && p.State != null && p.State.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) < 0).Select(p => p.Fps).OrderBy(x => x).ToList();
                if (v.Count == 0) v = Perf.Where(p => !double.IsNaN(p.Fps)).Select(p => p.Fps).OrderBy(x => x).ToList();
                return v.Count == 0 ? double.NaN : v[v.Count / 2];
            }
        }

        public double MedianP95
        {
            get
            {
                if (Perf == null) return double.NaN;
                var v = Perf.Where(p => !double.IsNaN(p.P95)).Select(p => p.P95).OrderBy(x => x).ToList();
                return v.Count == 0 ? double.NaN : v[v.Count / 2];
            }
        }

        // Load 1 is the game's own start-up load: shown separately, left out of the scene-load average / worst / growth.
        public LoadRow StartLoad => Loads == null || Loads.Count == 0 || Loads[0].Load != 1 ? null : Loads[0];
        public List<LoadRow> SceneLoads => Loads == null ? new List<LoadRow>() : Loads.Where(l => l.Load != 1).ToList();

        public double AvgLoadSeconds
        {
            get { var v = SceneLoads.Where(l => !double.IsNaN(l.Seconds)).Select(l => l.Seconds).ToList(); return v.Count == 0 ? double.NaN : v.Average(); }
        }

        public double WorstAfterLoad
        {
            get { var v = SceneLoads.Where(l => !double.IsNaN(l.Worst10)).Select(l => l.Worst10).ToList(); return v.Count == 0 ? double.NaN : v.Max(); }
        }

        // Mono heap growth per load from loads.csv (after - before of the next load), falling back to perf.csv samples.
        public double MonoMbPerLoad
        {
            get
            {
                if (Loads != null)
                {
                    // the first load into each scene fills caches once: count growth only between repeat loads of the same scene
                    var seen = new HashSet<string>();
                    var after = SceneLoads.Where(l => !double.IsNaN(l.MonoAfter) && !seen.Add(l.To ?? "")).Select(l => l.MonoAfter).ToList();
                    if (after.Count >= 3) return (after[after.Count - 1] - after[0]) / (after.Count - 1);
                }
                return double.NaN;
            }
        }

        public int LoadCount => SceneLoads.Count;
    }
}
