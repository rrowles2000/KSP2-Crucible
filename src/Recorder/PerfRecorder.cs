using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Crucible.Core;
using Unity.Profiling;
using UnityEngine;

namespace Crucible.Recorder
{
    // Closes the previous frame at the start of each Update (execution order -31999, after PerfEarly), keeps the per-second
    // statistics and writes perf.csv, hitch.csv and loads.csv. Everything runs inside Safe.Run.
    [DefaultExecutionOrder(-31999)]
    internal class PerfRecorder : MonoBehaviour
    {
        static PerfRecorder me;
        Action tickBody;

        CsvLog perf, hitch, loads;
        readonly List<double> ft = new List<double>(256);
        double lastFrameStart, secStart, prevMedian = 16;
        double sumFixedScr, sumPhys, sumUpdate, sumRender, sumOther;
        int sumSteps, gc0, gc1, gc2;
        bool havePrev;
        double prevUpdateStart, prevLateEnd, prevEndOfFrame;
        string summary = "waiting for the first second ...";

        ProfilerRecorder rDraw, rBatch, rSetPass, rTris, rVerts, rGcAlloc;
        readonly FrameTiming[] timings = new FrameTiming[1];
        Census census;
        double nextSlow;                 // once-a-second housekeeping (config switches, census)
        bool gpuWanted;

        // ---- scene loads (loads.csv)
        sealed class LoadRow
        {
            public int load; public string to = ""; public double seconds, monoBefore, worst, firstWait = double.NaN, monoAfter = double.NaN, vramAfter = double.NaN;
            public double endAt, waitStart, waitSum; public int waitN; public bool settled;
        }
        LoadRow cur;
        double monoBefore = double.NaN;
        readonly List<string> recentLoads = new List<string>();

        static string Header =>
            "t_real,load,game_state,frames,fps,ft_avg_ms,ft_p50_ms,ft_p95_ms,ft_p99_ms,ft_max_ms,frame_ms_p50,frame_ms_p95,frame_ms_max," +
            "fixed_scripts_ms,physics_ms,fixed_steps,update_ms,render_ms,other_ms,gpu_wait_ms,gpu_ms,cpu_main_ms,cpu_render_ms," +
            "draw_calls,batches,setpass,tris,verts,gc_alloc_kb,gc0,gc1,gc2,mono_mb,unity_mb,vram_mb,vram_budget_mb,tex_mb,warp,body,alt_m,srf_speed";

        void Awake()
        {
            me = this;
            tickBody = Tick;
            rDraw = Rec(ProfilerCategory.Render, "Draw Calls Count");
            rBatch = Rec(ProfilerCategory.Render, "Batches Count");
            rSetPass = Rec(ProfilerCategory.Render, "SetPass Calls Count");
            rTris = Rec(ProfilerCategory.Render, "Triangles Count");
            rVerts = Rec(ProfilerCategory.Render, "Vertices Count");
            rGcAlloc = Rec(ProfilerCategory.Memory, "GC Allocated In Frame");
            gc0 = GC.CollectionCount(0); gc1 = GC.CollectionCount(1); gc2 = GC.CollectionCount(2);
            secStart = lastFrameStart = FrameClock.Ms;
            census = new Census();
            Events.SceneLoadStarted += OnLoadStart;
            Events.SceneLoadFinished += OnLoadEnd;
        }

        static ProfilerRecorder Rec(ProfilerCategory cat, string name)
        {
            try { return ProfilerRecorder.StartNew(cat, name); } catch { return default; }
        }

        void Update() { if (RecorderPart.On) Safe.Run("Recorder", "frame", tickBody); }

        internal static void Closing()
        {
            if (me == null) return;
            Safe.Run("Recorder", "closing", me.Close);
        }

        void Close()
        {
            Events.SceneLoadStarted -= OnLoadStart;
            Events.SceneLoadFinished -= OnLoadEnd;
            FlushLoad();
            rDraw.Dispose(); rBatch.Dispose(); rSetPass.Dispose(); rTris.Dispose(); rVerts.Dispose(); rGcAlloc.Dispose();
        }

        void OnDestroy() { if (me == this) me = null; }

        // ---------------------------------------------------------------- per frame
        void Tick()
        {
            double now = FrameClock.Ms;
            Frame.updateStart = now;
            double total = now - lastFrameStart;
            lastFrameStart = now;

            double fixedScr = Frame.fixedScriptsAcc, phys = Frame.physicsAcc;
            int steps = Frame.fixedSteps;
            Frame.fixedScriptsAcc = Frame.physicsAcc = 0; Frame.fixedSteps = 0;

            // PerfLate's LateUpdate (order 32000) and end-of-frame stamps are still the previous frame's.
            prevLateEnd = Frame.lateEnd;
            prevEndOfFrame = Frame.endOfFrame;

            if (havePrev)
            {
                double update = Math.Max(0, prevLateEnd - prevUpdateStart);
                double render = prevEndOfFrame > prevLateEnd ? prevEndOfFrame - prevLateEnd : 0;
                double other = Math.Max(0, total - fixedScr - phys - update - render);
                ft.Add(total);
                sumFixedScr += fixedScr; sumPhys += phys; sumSteps += steps;
                sumUpdate += update; sumRender += render; sumOther += other;

                if (cur != null) LoadFrame(now, total, other);
                if (Cfg.Bool("recorder.hitch.enabled", true) &&
                    (total > Cfg.Num("recorder.hitch.ms", 50) || total > Cfg.Num("recorder.hitch.factor", 2.5) * prevMedian))
                    WriteHitch(total, fixedScr, phys, steps, update, render, other);
            }
            havePrev = true;
            prevUpdateStart = now;

            Profiler.Frame();
            Profiler.Pump();
            if (gpuWanted) GpuProbe.Frame(now);

            if (now - secStart >= 1000 && ft.Count > 0)
            {
                WriteSecond(now);
                secStart = now;
                ft.Clear();
                sumFixedScr = sumPhys = sumUpdate = sumRender = sumOther = 0; sumSteps = 0;
            }
            if (now >= nextSlow) { nextSlow = now + 1000; Slow(now); }
        }

        // once a second: switches that start / stop something, census
        void Slow(double now)
        {
            bool g = Cfg.Bool("recorder.gpu_probe.enabled", false);
            if (g != gpuWanted) { gpuWanted = g; GpuProbe.Set(g); }
            if (Cfg.Bool("recorder.census.enabled", false)) census.Tick(Events.GameState ?? "", Time.realtimeSinceStartup);
        }

        // ---------------------------------------------------------------- scene loads
        void OnLoadStart(string from)
        {
            Safe.Run("Recorder", "load.start", () =>
            {
                FlushLoad();
                monoBefore = Mono();
            });
        }

        void OnLoadEnd(string to, double seconds)
        {
            Safe.Run("Recorder", "load.end", () =>
            {
                FlushLoad();
                if (!Cfg.Bool("recorder.loads.enabled", true)) return;
                double now = FrameClock.Ms;
                cur = new LoadRow
                {
                    load = Events.LoadNumber, to = to ?? "", seconds = seconds, monoBefore = monoBefore,
                    endAt = now + Cfg.Num("recorder.loads.window_s", 10) * 1000, waitStart = now
                };
            });
        }

        // every frame while a load row is open: worst frame, and the GPU wait of the first second after the load
        void LoadFrame(double now, double total, double other)
        {
            if (total > cur.worst) cur.worst = total;
            if (!cur.settled)
            {
                cur.waitSum += other; cur.waitN++;
                if (now - cur.waitStart >= 1000)
                {
                    cur.settled = true;
                    cur.firstWait = cur.waitN > 0 ? cur.waitSum / cur.waitN : double.NaN;
                    cur.monoAfter = Mono();
                    cur.vramAfter = VramNow();
                }
            }
            if (now >= cur.endAt) FlushLoad();
        }

        void FlushLoad()
        {
            var r = cur; cur = null;
            if (r == null) return;
            if (!r.settled) { r.monoAfter = Mono(); r.vramAfter = VramNow(); }
            if (loads == null) loads = Session.Csv("loads", "load,to,seconds,worst_frame_first10s_ms,first_gpu_wait_ms,mono_mb_before,mono_mb_after,vram_mb_after");
            loads.Row(r.load, r.to, Math.Round(r.seconds, 2), Math.Round(r.worst, 1), Math.Round(r.firstWait, 2), Math.Round(r.monoBefore, 1), Math.Round(r.monoAfter, 1), Math.Round(r.vramAfter, 0));
            recentLoads.Add($"load {r.load} -> {r.to}: {r.seconds:0.0} s, worst frame {r.worst:0} ms, mono {r.monoBefore:0} > {r.monoAfter:0} MB, vram {r.vramAfter:0} MB");
            if (recentLoads.Count > 8) recentLoads.RemoveAt(0);
        }

        static double Mono() => GC.GetTotalMemory(false) / 1048576.0;

        static double VramNow()
        {
            if (!Cfg.Bool("recorder.vram.enabled", true)) return double.NaN;
            return Vram.Read(out double used, out _) ? used : double.NaN;
        }

        // ---------------------------------------------------------------- output
        static string F(double v, string fmt = "0.###") =>
            double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString(fmt, CultureInfo.InvariantCulture);

        double Pct(double p)
        {
            int i = (int)Math.Round(p * (ft.Count - 1));
            return ft[Math.Max(0, Math.Min(ft.Count - 1, i))];
        }

        static object Rc(ProfilerRecorder r)
        {
            try { return r.Valid ? (object)r.LastValue : ""; } catch { return ""; }
        }

        void WriteSecond(double now)
        {
            int n = ft.Count;
            double sum = 0; foreach (var x in ft) sum += x;
            ft.Sort();
            double p50 = Pct(0.50), p95 = Pct(0.95), p99 = Pct(0.99), max = ft[n - 1];
            prevMedian = p50;
            double secs = (now - secStart) / 1000.0;

            double gpu = double.NaN, cpuMain = double.NaN, cpuRender = double.NaN;
            try
            {
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timings) > 0)
                {
                    gpu = timings[0].gpuFrameTime; cpuMain = timings[0].cpuMainThreadFrameTime; cpuRender = timings[0].cpuRenderThreadFrameTime;
                }
            }
            catch { }
            if (double.IsNaN(gpu) || gpu <= 0) gpu = gpuWanted ? GpuProbe.LastGpuMs : double.NaN;

            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            double monoMb = Mono(), unityMb = double.NaN;
            try { unityMb = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / 1048576.0; } catch { }

            double vram = double.NaN, vramBudget = double.NaN, texMb = double.NaN;
            if (Cfg.Bool("recorder.vram.enabled", true))
            {
                Vram.Read(out vram, out vramBudget);
                try { texMb = Texture.currentTextureMemory / 1048576.0; } catch { }
            }
            string state = Events.GameState ?? "";
            Flight.Read(out string alt, out string spd, out string body);
            double treal = Math.Round(Time.realtimeSinceStartup, 1);

            if (Cfg.Bool("recorder.perf.enabled", true))
            {
                if (perf == null) perf = Session.Csv("perf", Header);
                perf.Row(treal, Events.LoadNumber, state, n, Math.Round(n / secs, 1), Math.Round(sum / n, 3), Math.Round(p50, 3), Math.Round(p95, 3),
                    Math.Round(p99, 3), Math.Round(max, 3), Math.Round(p50, 3), Math.Round(p95, 3), Math.Round(max, 3),
                    Math.Round(sumFixedScr / n, 3), Math.Round(sumPhys / n, 3), Math.Round((double)sumSteps / n, 2), Math.Round(sumUpdate / n, 3),
                    Math.Round(sumRender / n, 3), Math.Round(sumOther / n, 3), Math.Round(sumOther / n, 3), Math.Round(gpu, 3), Math.Round(cpuMain, 3), Math.Round(cpuRender, 3),
                    Rc(rDraw), Rc(rBatch), Rc(rSetPass), Rc(rTris), Rc(rVerts),
                    rGcAlloc.Valid ? (object)Math.Round(rGcAlloc.LastValue / 1024.0, 1) : "",
                    g0 - gc0, g1 - gc1, g2 - gc2, Math.Round(monoMb, 1), Math.Round(unityMb, 1), Math.Round(vram, 0), Math.Round(vramBudget, 0), Math.Round(texMb, 0),
                    Flight.Warp(), body, alt, spd);
            }
            if (gpuWanted) GpuProbe.Second(Time.realtimeSinceStartup, Events.LoadNumber, state);
            summary = $"{state}  load {Events.LoadNumber}\n{n / secs:0.0} fps   frame p50 {p50:0.0}  p95 {p95:0.0}  max {max:0.0} ms\n" +
                      $"fixed {sumFixedScr / n:0.0} + physics {sumPhys / n:0.0} + update {sumUpdate / n:0.0} + render {sumRender / n:0.0} + wait {sumOther / n:0.0} ms\n" +
                      $"mono {monoMb:0} MB   unity {unityMb:0} MB   vram {F(vram, "0")} MB";
            gc0 = g0; gc1 = g1; gc2 = g2;
        }

        void WriteHitch(double total, double fixedScr, double phys, int steps, double update, double render, double other)
        {
            if (hitch == null)
                hitch = Session.Csv("hitch", "t_real,load,game_state,ft_ms,fixed_scripts_ms,physics_ms,fixed_steps,update_ms,render_ms,other_ms,gc0_delta,alt_m,srf_speed");
            Flight.Read(out string alt, out string spd, out _);
            hitch.Row(Math.Round(Time.realtimeSinceStartup, 3), Events.LoadNumber, Events.GameState ?? "", Math.Round(total, 2), Math.Round(fixedScr, 2),
                Math.Round(phys, 2), steps, Math.Round(update, 2), Math.Round(render, 2), Math.Round(other, 2), GC.CollectionCount(0) - gc0, alt, spd);
        }

        // ---------------------------------------------------------------- Ui text
        internal static string Summary() => me != null ? me.summary : "recorder not running";

        internal static string LoadsText()
        {
            if (me == null || me.recentLoads.Count == 0) return "no scene loads recorded yet";
            return "recent loads:\n" + string.Join("\n", me.recentLoads);
        }
    }
}
