using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Crucible.Core;
using Unity.Profiling;
using UnityEngine;

namespace Crucible.Recorder
{
    // The Recorder part (ported from PerfLog): frame breakdown, one perf.csv row per second, hitch.csv, loads.csv,
    // optional GPU probe / census, and the thread sampler (Profiler.cs). Frame breakdown uses no Harmony: two behaviours at the
    // extreme execution orders bracket Unity's player loop, plus WaitForFixedUpdate / WaitForEndOfFrame coroutines:
    //
    //   [FixedUpdate scripts][PhysX simulate+callbacks] x steps  [Update..LateUpdate scripts]  [render]  [present/vsync/GPU wait]
    //    fixed_scripts_ms     physics_ms                          update_ms                     render_ms  other_ms (= gpu_wait_ms)
    public sealed class RecorderPart : IPart
    {
        public string Name => "Recorder";

        public static readonly Cfg.Entry[] CfgDefaults =
        {
            new Cfg.Entry("recorder.perf.enabled", "true", "perf.csv: one row per second (fps, frame-time percentiles, breakdown, render counters, GC, memory, VRAM)"),
            new Cfg.Entry("recorder.hitch.enabled", "true", "hitch.csv: one row per hitch frame"),
            new Cfg.Entry("recorder.hitch.ms", "50", "a frame longer than this many ms is a hitch"),
            new Cfg.Entry("recorder.hitch.factor", "2.5", "...or longer than this times the previous second's median frame"),
            new Cfg.Entry("recorder.loads.enabled", "true", "loads.csv: one row per scene load (time, worst frame in the next seconds, memory)"),
            new Cfg.Entry("recorder.loads.window_s", "10", "seconds after a load finishes in which its worst frame is looked for"),
            new Cfg.Entry("recorder.vram.enabled", "true", "VRAM columns (vram_mb, vram_budget_mb, tex_mb) in perf.csv / loads.csv (DXGI query once a second)"),
            new Cfg.Entry("recorder.gpu_probe.enabled", "false", "gpu.csv: GPU time per render step from Unity's profiler markers (a few hundred recorders per frame: heavier)"),
            new Cfg.Entry("recorder.census.enabled", "false", "census.csv: which scripts have per-frame messages (Update, ...), each scan is a short hitch"),
            new Cfg.Entry("recorder.census.state", "FlightView", "game state in which the census runs"),
            new Cfg.Entry("recorder.census.interval_s", "60", "seconds between census scans"),
        };

        internal static volatile bool On;   // false after Stop (the part was switched off): the behaviours do nothing
        GameObject go;

        public void Start()
        {
            On = true;
            Profiler.Start();
            Recorders.Register("Frame breakdown", "recorder.perf.enabled", true, "perf.csv: fps, frame-time percentiles, fixed / physics / update / render / GPU-wait split, draw counters, GC, memory", "tiny (a few timestamps per frame)");
            Recorders.Register("Hitches", "recorder.hitch.enabled", true, "hitch.csv: every frame over the hitch limit, with its breakdown", "none unless a hitch happens");
            Recorders.Register("Loads", "recorder.loads.enabled", true, "loads.csv: per scene load, time, worst frame afterwards, memory", "none");
            Recorders.Register("VRAM", "recorder.vram.enabled", true, "vram_mb / tex_mb columns (DXGI + Unity texture memory)", "one COM call a second");
            Recorders.Register("GPU probe", "recorder.gpu_probe.enabled", false, "gpu.csv: GPU time per render step", "a few hundred profiler recorders read per frame");
            Recorders.Register("Script census", "recorder.census.enabled", false, "census.csv: scripts with per-frame messages by type and mod", "a short hitch every scan");
            Recorders.Register("Thread sampler", "recorder.sampler.enabled", true, "scripts-<label>.csv from the Profile button: where main-thread time goes, by method and mod (never runs by itself)", "none while idle; ~1% while profiling");
            Ui.Tab("Recorder", 30, Draw);

            go = new GameObject("Crucible.Recorder");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<PerfEarly>();
            go.AddComponent<PerfLate>();
            go.AddComponent<PerfRecorder>();
        }

        public void Stop()
        {
            On = false;
            Profiler.Stop();
            GpuProbe.Stop();
            PerfRecorder.Closing();
            if (go != null) { UnityEngine.Object.Destroy(go); go = null; }
        }

        static void Draw()
        {
            GUILayout.Label(PerfRecorder.Summary());
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUI.enabled = !Profiler.Active;
            if (GUILayout.Button("Profile 30 s", GUILayout.Width(120)))
                Profiler.Run(Cfg.Num("recorder.sampler.seconds", 30), "ui-" + DateTime.Now.ToString("HHmmss"));
            GUI.enabled = true;
            GUILayout.Label("sampler: " + Profiler.Status);
            GUILayout.EndHorizontal();
            GUILayout.Label("Profile writes scripts-<label>.csv: self / total ms per method with the mod that owns it.");
            GUILayout.Space(4);
            GUILayout.Label(PerfRecorder.LoadsText());
        }
    }

    internal static class FrameClock
    {
        static readonly double tickMs = 1000.0 / Stopwatch.Frequency;
        public static double Ms => Stopwatch.GetTimestamp() * tickMs;
    }

    // Shared per-frame timestamps, written by the early / late behaviours.
    internal static class Frame
    {
        public static double fixedStart, fixedScriptsEnd, fixedScriptsAcc, physicsAcc;
        public static int fixedSteps;
        public static double updateStart, lateEnd, endOfFrame;
    }

    // The brackets take their timestamp FIRST (before any wrapper, delegate call or flag check), exactly like PerfLog's, so the
    // measured spans hold none of Crucible's own bookkeeping. try/catch instead of Safe.Run: a stamp cannot fail, and a
    // fault here only costs one sample.
    [DefaultExecutionOrder(-32000)]
    internal class PerfEarly : MonoBehaviour
    {
        void FixedUpdate()
        {
            double t = FrameClock.Ms;
            try { if (RecorderPart.On) { Frame.fixedStart = t; Frame.fixedSteps++; } } catch (Exception e) { Safe.Fault("Recorder", "early.fixed", e); }
        }
    }

    [DefaultExecutionOrder(32000)]
    internal class PerfLate : MonoBehaviour
    {
        static readonly WaitForFixedUpdate waitFixed = new WaitForFixedUpdate();
        static readonly WaitForEndOfFrame waitEnd = new WaitForEndOfFrame();

        void Start() { StartCoroutine(AfterPhysics()); StartCoroutine(EndOfFrame()); }

        void FixedUpdate()
        {
            double t = FrameClock.Ms;
            try { if (RecorderPart.On) { Frame.fixedScriptsEnd = t; Frame.fixedScriptsAcc += t - Frame.fixedStart; } } catch (Exception e) { Safe.Fault("Recorder", "late.fixed", e); }
        }

        void LateUpdate()
        {
            double t = FrameClock.Ms;
            try { if (RecorderPart.On) Frame.lateEnd = t; } catch (Exception e) { Safe.Fault("Recorder", "late.late", e); }
        }

        // The loops never run user code outside try / catch, so a fault cannot end the coroutine.
        // NOTE: WaitForFixedUpdate coroutines of every script resume in one pass; this one's position in that pass decides how
        // much of the others' work lands in physics_ms (PerfLog has the same property, with its own position).
        IEnumerator AfterPhysics()
        {
            while (RecorderPart.On)
            {
                yield return waitFixed;
                double t = FrameClock.Ms;
                try { Frame.physicsAcc += t - Frame.fixedScriptsEnd; } catch (Exception e) { Safe.Fault("Recorder", "late.afterPhysics", e); }
            }
        }

        IEnumerator EndOfFrame()
        {
            while (RecorderPart.On)
            {
                yield return waitEnd;
                double t = FrameClock.Ms;
                try { Frame.endOfFrame = t; } catch (Exception e) { Safe.Fault("Recorder", "late.endOfFrame", e); }
            }
        }
    }
}
