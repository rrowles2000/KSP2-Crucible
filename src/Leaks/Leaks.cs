using System;
using System.Collections.Generic;
using System.Linq;
using Crucible.Core;
using UnityEngine;

namespace Crucible.Leaks
{
    // The Leaks part (CHECK MODE ONLY: never releases, unsubscribes, unregisters or writes a game field).
    //   bus      - every MessageCenter subscription gets an owner; after each load: OUTLIVED / LIVE / gone / missed / DOUBLE (Bus.cs)
    //   strays   - update lists, input bindings, plain subscribers: STRAY / destroyed / kept (Strays.cs)
    //   census   - heap census on demand / optionally N s after each load: old craft and who holds them (Census.cs)
    // Files: subs.csv (rows per verdict group), leaks.csv (one row per load), heap-<label>.csv. Formats: docs/formats-leaks.md.
    public sealed class LeaksPart : IPart, Crucible.Core.IUpdate
    {
        public string Name => G.Part;

        public static readonly Cfg.Entry[] CfgDefaults =
        {
            new Cfg.Entry("leaks.bus", "true", "message bus watch: owner + verdict for every MessageCenter subscription (read at start only: a Harmony postfix on Subscribe)"),
            new Cfg.Entry("leaks.strays", "true", "strays: update lists, input bindings, plain subscribers left from earlier loads (switchable at run time)"),
            new Cfg.Entry("leaks.census_after_load", "false", "heap census after each scene load (pauses the game after each load: ~18 s on a test save, more with bigger saves; switchable at run time)"),
            new Cfg.Entry("leaks.verdict_delay_s", "5", "seconds after each scene load before the bus / strays verdicts (things settle)"),
            new Cfg.Entry("leaks.verdict_s", "0", "also judge every N seconds in flight (0 = only after loads and on the button)"),
            new Cfg.Entry("leaks.scan_s", "10", "seconds between cheap sweeps that note the load update-list items / input handlers were first seen in"),
            new Cfg.Entry("leaks.census_after_load_s", "0", "with leaks.census_after_load=true: heap census N s after each scene load (0 = as soon as the verdicts are done; at least verdict_delay_s + 1)"),
        };

        const string RBus = "Leaks: message bus", RStrays = "Leaks: strays", RCensus = "Leaks: census after load";

        static CsvLog subsCsv, leaksCsv;
        double verdictAt = -1, nextScan, nextPeriodic, censusAt = -1;
        int censusLoad = -1, rowLoad = -1;
        bool rowPending;
        static Summary last;

        // the last verdict, for the Ui tab (strings and numbers only)
        sealed class Summary
        {
            internal int load; internal string when = "", busLine = "", straysLine = "";
            internal Bus.Result bus; internal Strays.Result strays;
            internal readonly List<string[]> rows = new List<string[]>();
        }

        public void Start()
        {
            Recorders.Register(RBus, "leaks.bus", true, "owner + verdict for every MessageCenter subscription after each load (subs.csv)", "~0.01 ms/frame, a few ms per load");
            Recorders.Register(RStrays, "leaks.strays", true, "update lists, input bindings, plain subscribers left from earlier loads (subs.csv)", "a few ms every leaks.scan_s");
            Recorders.Register(RCensus, "leaks.census_after_load", false, "heap census leaks.census_after_load_s after each load (heap-<label>.csv)", "pauses the game after each load (~18 s on a test save, more with bigger saves)");
            G.Bind();
            if (Recorders.On(RBus)) Bus.Start();
            if (Strays.Ok) Strays.Start();
            Events.SceneLoadStarted += OnLoadStarted;
            Events.SceneLoadFinished += OnLoadFinished;
            Ui.Tab("Leaks", 30, Draw);
            Log.Info(G.Part, "started (check mode): bus " + (Bus.Active ? "on" : "off") + ", strays " + (Strays.Ok ? "on" : "off (bindings missing)") +
                             ", input " + (G.InputOk ? "on" : "off") + ", universe " + (G.UniverseOk ? "readable" : "NOT readable (craft owners not judged)"));
        }

        public void Stop()
        {
            Events.SceneLoadStarted -= OnLoadStarted;
            Events.SceneLoadFinished -= OnLoadFinished;
            Census.Abandon();
            Bus.Stop();
            Strays.Stop();
        }

        void OnLoadStarted(string from)
        {
            Safe.Run(G.Part, "load_started", () =>
            {
                // last look before the unload: births of everything still there (owners read while targets are whole)
                if (Bus.Active) Bus.Scan();
                if (Recorders.On(RStrays)) Strays.Sweep();
                if (rowPending) WriteLoadRow(null);       // the census for the last load never came: write what we have
                verdictAt = -1; censusAt = -1;
            });
        }

        void OnLoadFinished(string to, double seconds)
        {
            Safe.Run(G.Part, "load_finished", () =>
            {
                double now = Clock.Now;
                verdictAt = now + Cfg.Num("leaks.verdict_delay_s", 5);
                double c = Cfg.Num("leaks.census_after_load_s", 0);
                if (Recorders.On(RCensus)) { censusAt = now + Math.Max(c, Cfg.Num("leaks.verdict_delay_s", 5) + 1); censusLoad = Events.LoadNumber; }
            });
        }

        public void Tick()
        {
            Census.Tick();
            if (Events.Loading || Census.Running) return;
            double now = Clock.Now;
            if (verdictAt > 0 && now >= verdictAt) { verdictAt = -1; Judge("after load " + Events.LoadNumber, true); }
            double every = Cfg.Num("leaks.verdict_s", 0);
            if (every > 0 && now >= nextPeriodic) { if (nextPeriodic > 0) Judge("in flight", false); nextPeriodic = now + every; }
            if (censusAt > 0 && now >= censusAt)
            {
                censusAt = -1;
                int load = censusLoad;
                Census.Run("load" + load, job => { if (rowPending && rowLoad == load) WriteLoadRow(job); });
            }
            if (now >= nextScan)
            {
                nextScan = now + Math.Max(1, Cfg.Num("leaks.scan_s", 10));
                // the bus is not scanned here (a full read of _subscriptions is a few ms): its postfix sees births, and it scans at load start + verdicts
                if (!busScanned && Bus.Active && Recorders.On(RBus)) { busScanned = true; Bus.Scan(); }   // once: subscriptions made before Crucible started
                if (Recorders.On(RStrays)) Strays.Sweep();
            }
        }
        bool busScanned;

        // The verdicts: bus first (it prunes let-go records), then strays. afterLoad: also the leaks.csv row.
        void Judge(string when, bool afterLoad)
        {
            var s = new Summary { load = Events.LoadNumber, when = when };
            if (Bus.Active && Recorders.On(RBus))
            {
                s.bus = Bus.Verdicts(when);
                s.busLine = s.bus.line;
                Log.Info(G.Part, "[bus] " + s.bus.line);
                foreach (var r in s.bus.rows) Subs().Row(s.load, "message", r[0], r[1], r[2], r[3], r[4], r[5]);
                foreach (var r in s.bus.rows) s.rows.Add(new[] { "message", r[0], r[1], r[2], r[3], r[4], r[5] });
            }
            else s.busLine = Bus.Active ? "bus watch switched off" : "bus watch not running (switched off at start, or bindings missing)";
            if (Recorders.On(RStrays) && Strays.Ok)
            {
                s.strays = Strays.Check();
                s.straysLine = s.strays.line;
                Log.Info(G.Part, "[strays] " + s.strays.line);
                foreach (var r in s.strays.rows) { if (r[5] != "kept") Subs().Row(s.load, r[0], r[1], r[2], r[3], r[4], r[5], r[6]); s.rows.Add(r); }
            }
            else s.straysLine = Strays.Ok ? "strays off" : "strays not running (bindings missing)";
            last = s;
            if (!afterLoad) return;
            rowPending = true; rowLoad = s.load;
            if (censusAt < 0 && !Census.Running) WriteLoadRow(null);    // no census coming for this load
        }

        void WriteLoadRow(CensusJob job)
        {
            rowPending = false;
            var s = last;
            if (s == null) return;
            bool c = job != null && job.Error == null;
            Leaks().Row(s.load, c ? (object)job.OldCraft : "", c ? (object)job.DestroyedReferenced : "",
                s.bus != null ? (object)s.bus.outlived : "", s.bus != null ? (object)s.bus.doubled : "",
                s.strays != null ? (object)s.strays.strayUpdates : "", s.strays != null ? (object)s.strays.strayInputs : "");
        }

        static CsvLog Subs() => subsCsv ?? (subsCsv = Session.Csv("subs", "load,mechanism,owner_kind,mod,type,handler,verdict,count"));
        static CsvLog Leaks() => leaksCsv ?? (leaksCsv = Session.Csv("leaks", "load,old_craft,destroyed_referenced,outlived_subs,double_subs,stray_updates,stray_inputs"));

        // ---------------- Ui tab

        string label = "a";
        void Draw()
        {
            GUILayout.Label("Check mode: Crucible only reports; it never lets go of anything.");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Verdicts now", GUILayout.Width(120))) Safe.Run(G.Part, "ui.verdicts", () => Judge("on request", false));
            GUILayout.Label("label", GUILayout.Width(36));
            label = GUILayout.TextField(label ?? "", GUILayout.Width(80));
            GUI.enabled = !Census.Running;
            if (GUILayout.Button(Census.Running ? "Census running..." : "Heap census", GUILayout.Width(140))) Safe.Run(G.Part, "ui.census", () => Census.Run(label));
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.Label("Heap census pauses the game and can take minutes; the window may stop answering meanwhile. Result: heap-<label>.csv in the session folder.");
            var lj = Census.Last;
            if (lj != null) GUILayout.Label("Last census '" + lj.Label + "': " + (lj.Error ?? Trim(lj.Summary, 600)));

            var s = last;
            if (s == null) { GUILayout.Label("No verdict yet (5 s after the first scene load, or press Verdicts now)."); return; }
            GUILayout.Space(6);
            GUILayout.Label("Load " + s.load + " (" + s.when + ")");
            GUILayout.Label("Bus: " + Trim(s.busLine, 700));
            GUILayout.Label("Strays: " + Trim(s.straysLine, 700));
            GUILayout.Space(6);
            GUILayout.Label("Faults per mod (OUTLIVED / DOUBLE / missed / STRAY / destroyed):");
            var bad = s.rows.Where(r => IsFault(r[5])).ToList();
            foreach (var g in bad.GroupBy(r => r[2]).OrderByDescending(g => g.Sum(r => N(r[6]))))
                GUILayout.Label("  " + g.Key + ": " + string.Join(", ", g.GroupBy(r => r[5]).Select(v => v.Key + " " + v.Sum(r => N(r[6])))));
            if (bad.Count == 0) GUILayout.Label("  none");
            GUILayout.Space(6);
            GUILayout.Label("Worst rows:");
            foreach (var r in bad.OrderByDescending(r => N(r[6])).Take(20))
                GUILayout.Label($"  {r[6],5} {r[5]} {r[0]} {r[3]} {r[4]} ({r[2]}, owner {r[1]})");
            int live = s.rows.Where(r => r[5] == "LIVE").Sum(r => N(r[6]));
            if (live > 0) GUILayout.Label("LIVE " + live + ": owner died but the target still works - the owner model is wrong for these (not a leak).");
        }

        static bool IsFault(string v) => v == "OUTLIVED" || v == "DOUBLE" || v == "missed" || v == "STRAY" || v == "destroyed";
        static int N(string s) => int.TryParse(s, out int n) ? n : 0;
        static string Trim(string s, int n) => s == null ? "" : s.Length <= n ? s : s.Substring(0, n) + " ...";
    }
}
