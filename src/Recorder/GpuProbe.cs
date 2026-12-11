using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Crucible.Core;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;

namespace Crucible.Recorder
{
    // GPU time per render step (ported from PerfLog.GpuProbe). Every 30 s it lists every profiler marker Unity knows and starts a
    // recorder on each GPU-flagged marker (and on Render-category CPU markers), up to a cap. Each frame it adds the last values,
    // each second it writes the per-frame average. Off by default (recorder.gpu_probe): it costs a loop over a few hundred
    // recorders per frame. Files: gpu.csv, gpu-markers.txt. Read-only.
    internal static class GpuProbe
    {
        const int MaxRecorders = 250, MaxCpuRecorders = 250;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        sealed class Rec
        {
            public string name, cat;
            public bool gpu, dbl;     // dbl: Double counters (e.g. "GPU Frame Time") need LastValueAsDouble
            public ProfilerRecorder r;
            public double sum;
        }

        // Whole-frame GPU ms of the latest frame (FrameTime.GPU marker, else the "GPU Frame Time" counter); NaN if none.
        public static double LastGpuMs = double.NaN;
        public static bool Running => on;

        static readonly List<Rec> recs = new List<Rec>();
        static readonly HashSet<string> seen = new HashSet<string>();
        static readonly List<ProfilerRecorderHandle> handles = new List<ProfilerRecorderHandle>();
        static CsvLog rows;
        static StreamWriter list;
        static double lastScan = -1e9;
        static int frames, gpuCount, cpuCount;
        static bool on, failed;

        public static void Set(bool want)
        {
            if (want == on || failed) return;
            if (want)
            {
                try
                {
                    rows = Session.Csv("gpu", "t_real,load,game_state,marker,category,kind,ms_per_frame,frames");
                    list = Session.Text("gpu-markers");
                    bool ftm = false;
                    try { ftm = FrameTimingManager.IsFeatureEnabled(); } catch { }
                    list.WriteLine("# supportsGpuRecorder=" + SystemInfo.supportsGpuRecorder + " frameTimingManager=" + ftm +
                                   " graphicsMultiThreaded=" + SystemInfo.graphicsMultiThreaded + " renderingThreadingMode=" + Threading());
                    list.WriteLine("# scan_t_s,category,flags,unit,data,name");
                    lastScan = -1e9; on = true;
                }
                catch (Exception e) { failed = true; Log.Warn("Recorder", "gpu probe init failed: " + e.Message); }
            }
            else Stop();
        }

        static string Threading()
        {
            try { return SystemInfo.renderingThreadingMode.ToString(); } catch { return "?"; }
        }

        static void Scan(double tS)
        {
            handles.Clear();
            ProfilerRecorderHandle.GetAvailable(handles);
            int added = 0;
            foreach (var h in handles)
            {
                ProfilerRecorderDescription d;
                try { d = ProfilerRecorderHandle.GetDescription(h); } catch { continue; }
                string name = d.Name ?? "", cat = d.Category.Name ?? "";
                if (!seen.Add(cat + "/" + name)) continue;
                list.WriteLine(string.Format(Inv, "{0:0},{1},{2},{3},{4},{5}", tS, cat, d.Flags, d.UnitType, d.DataType, name.Replace(",", ";")));
                if ((d.Flags & MarkerFlags.SampleGPU) != 0 && gpuCount < MaxRecorders)
                {
                    try
                    {
                        var r = new ProfilerRecorder(h, 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.StartImmediately | ProfilerRecorderOptions.GpuRecorder);
                        recs.Add(new Rec { name = name, cat = cat, gpu = true, r = r });
                        gpuCount++; added++;
                    }
                    catch { }
                }
                if (cat == "Render" && d.UnitType == ProfilerMarkerDataUnit.TimeNanoseconds && cpuCount < MaxCpuRecorders)
                {
                    try
                    {
                        var r = new ProfilerRecorder(h, 1, ProfilerRecorderOptions.Default | ProfilerRecorderOptions.StartImmediately);
                        recs.Add(new Rec { name = name, cat = cat, gpu = false, dbl = d.DataType == ProfilerMarkerDataType.Double, r = r });
                        cpuCount++; added++;
                    }
                    catch { }
                }
            }
            handles.Clear();
            list.Flush();
            if (added > 0)
                Log.Info("Recorder", string.Format(Inv, "gpu probe: {0} markers known, recording {1} GPU + {2} render-CPU (supportsGpuRecorder={3})",
                    seen.Count, gpuCount, cpuCount, SystemInfo.supportsGpuRecorder));
        }

        // Every frame. nowMs = real time in ms.
        public static void Frame(double nowMs)
        {
            if (!on) return;
            if (nowMs - lastScan >= 30000) { lastScan = nowMs; Scan(nowMs / 1000.0); }
            frames++;
            double gpuMarker = double.NaN, gpuCounter = double.NaN;
            for (int i = 0; i < recs.Count; i++)
            {
                var x = recs[i];
                if (!x.r.Valid) continue;
                double v = x.dbl ? x.r.LastValueAsDouble : x.r.LastValue;
                x.sum += v;
                if (v > 0 && x.gpu && x.name == "FrameTime.GPU") gpuMarker = v / 1e6;
                else if (v > 0 && !x.gpu && x.name == "GPU Frame Time") gpuCounter = v / 1e6;
            }
            LastGpuMs = !double.IsNaN(gpuMarker) ? gpuMarker : gpuCounter;
        }

        public static void Second(double tReal, int load, string state)
        {
            if (!on || frames == 0) return;
            foreach (var x in recs)
            {
                if (x.sum > 0)
                {
                    double ms = x.sum / frames / 1e6;   // nanoseconds -> ms per frame
                    if (ms >= 0.005) rows.Row(Math.Round(tReal, 1), load, state, x.name, x.cat, x.gpu ? "gpu" : "cpu", Math.Round(ms, 4), frames);
                }
                x.sum = 0;
            }
            frames = 0;
        }

        public static void Stop()
        {
            on = false;
            foreach (var x in recs) { try { x.r.Dispose(); } catch { } }
            recs.Clear(); seen.Clear(); gpuCount = cpuCount = 0; frames = 0; LastGpuMs = double.NaN;
            try { list?.Flush(); } catch { }
            rows = null; list = null;   // Core closes the files on quit
        }
    }
}
