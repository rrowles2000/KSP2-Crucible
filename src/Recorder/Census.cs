using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Crucible.Core;
using UnityEngine;

namespace Crucible.Recorder
{
    // Census of live per-frame script work (ported from PerfLog.Census). No patching. While the game is in the chosen state
    // (recorder.census.state, default FlightView) it lists, every recorder.census.interval_s (first scan 20 s after entering the
    // state), every active enabled MonoBehaviour type with the Unity per-frame messages it has (Update, LateUpdate, FixedUpdate,
    // OnGUI - Unity calls each for every enabled instance, even when the body returns at once). The scan itself is a hitch
    // (FindObjectsByType), its cost is logged. Output: census.csv + one "[Crucible.Recorder] census ..." line. Off by default.
    internal sealed class Census
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        static readonly string[] Msgs = { "Update", "LateUpdate", "FixedUpdate", "OnGUI" };
        readonly Dictionary<Type, int> mask = new Dictionary<Type, int>();
        readonly Dictionary<Type, int> count = new Dictionary<Type, int>();
        readonly List<KeyValuePair<Type, int>> top = new List<KeyValuePair<Type, int>>();
        CsvLog csv;
        double next = -1;
        string lastState = "";

        int Mask(Type t)
        {
            if (mask.TryGetValue(t, out int m)) return m;
            m = 0;
            for (var b = t; b != null && b != typeof(MonoBehaviour); b = b.BaseType)
                for (int i = 0; i < Msgs.Length; i++)
                    if ((m & (1 << i)) == 0 && b.GetMethod(Msgs[i], Any, null, Type.EmptyTypes, null) != null) m |= 1 << i;
            mask[t] = m; return m;
        }

        // Called about once a second.
        public void Tick(string state, double nowS)
        {
            string want = Cfg.Str("recorder.census.state", "FlightView");
            if (state != want) { lastState = state; return; }
            if (lastState != state) { lastState = state; next = nowS + 20; return; }
            if (nowS < next) return;
            next = nowS + Math.Max(10, Cfg.Num("recorder.census.interval_s", 60));
            Scan(state, nowS);
        }

        void Scan(string state, double nowS)
        {
            long t0 = Stopwatch.GetTimestamp();
            var all = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            count.Clear(); int live = 0;
            foreach (var mb in all)
            {
                if (mb == null || !mb.isActiveAndEnabled) continue;
                live++; var t = mb.GetType();
                count.TryGetValue(t, out int c); count[t] = c + 1;
            }
            all = null;
            int canvases = 0;
            foreach (var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)) if (c.isActiveAndEnabled) canvases++;
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (csv == null) csv = Session.Csv("census", "t_real,load,game_state,type,assembly,mod,count,update,late,fixed,ongui");
            int[] calls = new int[4]; int types = 0;
            top.Clear();
            foreach (var kv in count)
            {
                int m = Mask(kv.Key); if (m == 0) continue;
                types++; top.Add(kv);
                for (int i = 0; i < 4; i++) if ((m & (1 << i)) != 0) calls[i] += kv.Value;
                csv.Row(Math.Round(nowS, 1), Events.LoadNumber, state, kv.Key.FullName, kv.Key.Assembly.GetName().Name, Mods.Of(kv.Key),
                        kv.Value, m & 1, (m >> 1) & 1, (m >> 2) & 1, (m >> 3) & 1);
            }
            string tops = string.Join(", ", top.OrderByDescending(k => k.Value).Take(8).Select(k => k.Key.Name + " x" + k.Value));
            Log.Info("Recorder", $"census: {live} live behaviours, {types} types with per-frame messages: Update x{calls[0]}, LateUpdate x{calls[1]}, FixedUpdate x{calls[2]}, OnGUI x{calls[3]}; {canvases} canvases; scan {ms:0} ms; most: {tops}");
            count.Clear(); top.Clear();   // hold nothing (types only, but scratch is cleared after use)
        }
    }
}
