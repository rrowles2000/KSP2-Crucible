using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Crucible.Core;
using UnityEngine;

namespace Crucible.Recorder
{
    /// <summary>
    /// Sampling profiler for the main thread (ported from PerfLog.Sampler). Nothing is patched. A worker thread stops the main thread
    /// for a moment hz times a second, copies its registers and stack, lets it run, and walks the copy. At the end the stacks are
    /// folded into scripts-LABEL.csv: per method self / total time, with the mod that owns it (Core Mods.Of).
    /// Start with Profiler.Run(seconds, label) (Ui button "Profile 30 s", or a flight). Refuses (toast) if another sampler is running.
    /// RULES while the main thread is stopped: no allocation, no lock, nothing that could need compiling (it may hold those locks
    /// and deadlock). Capture() therefore runs once on a dummy thread first. The walk reads only the copy, every read bounds-checked.
    /// </summary>
    public static unsafe class Profiler
    {
        public static readonly Cfg.Entry[] CfgDefaults =
        {
            new Cfg.Entry("recorder.sampler.enabled", "true", "allow the thread sampler on request (Profile button / flights). It never runs by itself; false refuses every request"),
            new Cfg.Entry("recorder.sampler.hz", "100", "stack samples per second while profiling"),
            new Cfg.Entry("recorder.sampler.seconds", "30", "length of a profile started from the button"),
        };

        const int MaxStack = 96 * 1024, MaxDepth = 250;
        const uint ThreadAccess = 0x0002 | 0x0008 | 0x0040;   // suspend, get context, query

        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, int inherit, uint id);
        [DllImport("kernel32.dll")] static extern int CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr h);
        [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr h);
        [DllImport("kernel32.dll")] static extern int GetThreadContext(IntPtr h, byte* ctx);
        [DllImport("kernel32.dll")] static extern UIntPtr VirtualQuery(void* addr, ulong* info, UIntPtr len);
        [DllImport("kernel32.dll")] static extern uint* RtlLookupFunctionEntry(ulong pc, ulong* imageBase, IntPtr history);
        [DllImport("kernel32.dll")] static extern int GetModuleHandleExW(uint flags, ulong addr, out IntPtr module);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetModuleFileNameW(IntPtr module, StringBuilder name, uint len);
        [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mono_domain_get();
        [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mono_jit_info_table_find(IntPtr domain, ulong ip);
        [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mono_jit_info_get_method(IntPtr ji);
        [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern ulong mono_jit_info_get_code_start(IntPtr ji);
        [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mono_method_full_name(IntPtr method, int signature);

        // ---- public face
        public static bool Active => running;
        public static string Status { get; private set; } = "idle";

        /// <summary>Profile the main thread for `seconds`. Returns false (and says why in a toast) if it cannot start.</summary>
        public static bool Run(double seconds, string label)
        {
            string why = Refuse();
            if (why != null) { Ui.Toast("Profile refused: " + why, 6); Log.Warn("Recorder", "profile refused: " + why); return false; }
            seconds = Math.Max(2, Math.Min(600, seconds));
            label = Clean(label);
            int hz = (int)Math.Max(10, Math.Min(500, Cfg.Num("recorder.sampler.hz", 100)));
            Init();
            running = true; quit = false;
            Status = "profiling " + label;
            var th = new Thread(() => Record(seconds, hz, label)) { IsBackground = true, Name = "Crucible sampler", Priority = System.Threading.ThreadPriority.AboveNormal };
            th.Start();
            Ui.Toast("Profiling " + label + " for " + seconds.ToString("0") + " s", 4);
            Log.Info("Recorder", $"profile {label}: {seconds:0} s at {hz} Hz started");
            return true;
        }

        // ---- part plumbing
        internal static void Start()
        {
            // main thread: remember its id and where its stack ends
            mainId = GetCurrentThreadId();
            int local = 0; stackTop = RegionEnd(&local);
            started = true;
        }

        internal static void Stop() { quit = true; }

        internal static void Frame() { frames++; }   // main thread, once per frame

        // Main thread, once per frame: writes the result of a finished profile.
        internal static void Pump()
        {
            Result r = null;
            lock (done) { if (done.Count > 0) { r = done[0]; done.RemoveAt(0); } }
            if (r != null) Finish(r);
        }

        // ---- refusing
        static string Refuse()
        {
            if (!started) return "not started yet";
            if (!Cfg.Bool("recorder.sampler.enabled", true)) return "recorder.sampler.enabled is false";
            if (running) return "a Crucible profile is already running";
            if (!Environment.OSVersion.Platform.ToString().StartsWith("Win")) return "needs Windows / Proton (thread suspend + stack walk)";
            return OtherSampler();
        }

        // PerfLog's Sampler (idle, polls sample.req): refuse if a request is pending or it wrote a profile in the last few seconds.
        static string OtherSampler()
        {
            try
            {
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.IsDynamic) continue;
                    Type t = null;
                    try { t = a.GetType("PerfLog.Sampler", false); } catch { }
                    if (t == null) continue;
                    string dir = Path.GetDirectoryName(a.Location);
                    if (File.Exists(Path.Combine(dir, "sample.req"))) return "PerfLog's sampler has a request pending";
                    string logs = Path.Combine(dir, "logs");
                    if (Directory.Exists(logs))
                        foreach (var f in Directory.GetFiles(logs, "prof-*.bin"))
                            if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalSeconds < 5) return "PerfLog's sampler is recording";
                }
            }
            catch { }
            return null;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) s = "profile";
            var b = new StringBuilder();
            foreach (char c in s) b.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return b.Length > 40 ? b.ToString(0, 40) : b.ToString();
        }

        // ---- sampling
        static volatile bool running, quit, started;
        static volatile int frames;
        static uint mainId; static ulong stackTop;
        static byte* ctx, copy; static ulong copyLen;
        static IntPtr domain;
        struct Entry { public ulong image; public uint* fn; public bool jit; public ulong jitStart; }
        static readonly Dictionary<ulong, Entry> entries = new Dictionary<ulong, Entry>();

        sealed class Result
        {
            public string label; public double wallMs; public int frameCount, samples, missed, broken, hz;
            public string state;
            public Dictionary<string, Row> rows = new Dictionary<string, Row>();
            public string error;
        }
        sealed class Row { public string name; public long self, total, calls; public Type type; public bool native; }
        static readonly List<Result> done = new List<Result>();

        static ulong RegionEnd(void* p)
        {
            ulong* info = stackalloc ulong[6];           // MEMORY_BASIC_INFORMATION: base, allocation base, protect, size, ...
            return VirtualQuery(p, info, (UIntPtr)48) == UIntPtr.Zero ? 0 : info[0] + info[3];
        }

        static void Init()
        {
            if (ctx != null) return;
            byte* raw = (byte*)Marshal.AllocHGlobal(4096 + MaxStack);
            ctx = (byte*)(((ulong)raw + 15) & ~15UL);
            copy = ctx + 2048;
            domain = mono_domain_get();
        }

        // The only code that runs while the thread is stopped. See RULES above.
        static bool Capture(IntPtr h, ulong top)
        {
            if (SuspendThread(h) == 0xFFFFFFFF) return false;
            *(uint*)(ctx + 0x30) = 0x10000B;             // CONTEXT_FULL
            bool ok = GetThreadContext(h, ctx) != 0;
            copyLen = 0;
            if (ok)
            {
                ulong sp = *(ulong*)(ctx + 0x98);
                if (sp < top && top - sp < 64UL << 20)
                {
                    ulong n = top - sp; if (n > MaxStack) n = MaxStack;
                    ulong* s = (ulong*)sp, d = (ulong*)copy;
                    for (ulong i = 0; i < n / 8; i++) d[i] = s[i];
                    copyLen = n & ~7UL;
                }
            }
            ResumeThread(h);
            return ok && copyLen > 0;
        }

        static void Record(double seconds, int hz, string label)
        {
            var res = new Result { label = label, hz = hz, state = "" };
            string bin = Path.Combine(Session.Dir, "prof-" + label + ".bin");
            try
            {
                // compile everything Capture needs, on a thread that holds no locks
                uint id = 0; ulong dtop = 0; bool stop = false;
                var dummy = new Thread(() => { int l = 0; dtop = RegionEnd(&l); id = GetCurrentThreadId(); while (!Volatile.Read(ref stop)) Thread.Sleep(5); }) { IsBackground = true };
                dummy.Start(); Thread.Sleep(100);
                IntPtr hd = OpenThread(ThreadAccess, 0, id);
                bool warm = hd != IntPtr.Zero && Capture(hd, dtop) && Capture(hd, dtop);
                Volatile.Write(ref stop, true);
                if (hd != IntPtr.Zero) CloseHandle(hd);
                if (!warm || stackTop == 0) { res.error = "test capture failed, not sampling"; return; }

                IntPtr h = OpenThread(ThreadAccess, 0, mainId);
                if (h == IntPtr.Zero) { res.error = "cannot open the main thread"; return; }
                var ips = new ulong[MaxDepth]; var bytes = new byte[4 + MaxDepth * 8];
                int f0 = frames;
                var sw = Stopwatch.StartNew();
                try
                {
                    using (var f = new FileStream(bin, FileMode.Create))
                    {
                        double next = 0;
                        while (!quit && sw.Elapsed.TotalSeconds < seconds)
                        {
                            next += 1000.0 / hz;
                            double wait = next - sw.Elapsed.TotalMilliseconds;
                            if (wait >= 1) Thread.Sleep((int)wait); else if (wait < -100) next = sw.Elapsed.TotalMilliseconds;
                            bool ok = Capture(h, stackTop);
                            if (!ok) { res.missed++; continue; }
                            int n = Walk(ips, out bool whole);
                            if (!whole) res.broken++;
                            bytes[0] = (byte)n; bytes[1] = (byte)(n >> 8); bytes[2] = (byte)(whole ? 1 : 0); bytes[3] = 0;
                            Buffer.BlockCopy(ips, 0, bytes, 4, n * 8);
                            f.Write(bytes, 0, 4 + n * 8);
                            res.samples++;
                        }
                    }
                    res.wallMs = sw.Elapsed.TotalMilliseconds; res.frameCount = frames - f0;
                }
                finally { CloseHandle(h); }
                Fold(bin, res);
            }
            catch (Exception e) { res.error = e.GetType().Name + ": " + e.Message; }
            finally
            {
                entries.Clear();
                try { if (File.Exists(bin)) File.Delete(bin); } catch { }
                lock (done) done.Add(res);
            }
        }

        // Worker thread, after sampling: names every address once, then folds each stack into rows.
        static void Fold(string bin, Result res)
        {
            var names = new Dictionary<ulong, string>();
            var sb = new StringBuilder(520);
            var stacks = new List<ulong[]>();
            using (var f = new FileStream(bin, FileMode.Open, FileAccess.Read))
            {
                var hdr = new byte[4];
                while (f.Read(hdr, 0, 4) == 4)
                {
                    int n = hdr[0] | (hdr[1] << 8);
                    var buf = new byte[n * 8];
                    if (f.Read(buf, 0, buf.Length) != buf.Length) break;
                    var s = new ulong[n];
                    Buffer.BlockCopy(buf, 0, s, 0, buf.Length);
                    stacks.Add(s);
                    foreach (ulong ip in s) if (!names.ContainsKey(ip)) names[ip] = Name(ip, sb);
                }
            }
            var prev = new HashSet<string>(); var cur = new HashSet<string>();
            foreach (var s in stacks)
            {
                cur.Clear();
                for (int i = 0; i < s.Length; i++)
                {
                    string nm = Label(names[s[i]]);
                    if (nm == null) continue;
                    if (!res.rows.TryGetValue(nm, out var r)) res.rows[nm] = r = new Row { name = nm, native = nm[0] == '[' };
                    if (i == 0) r.self++;   // self time: the innermost frame
                    if (cur.Add(nm)) { r.total++; if (!prev.Contains(nm)) r.calls++; }
                }
                var t = prev; prev = cur; cur = t;
            }
            foreach (var r in res.rows.Values) if (!r.native) r.type = FindType(r.name);
        }

        // "M Ns.Type:Method" -> "Ns.Type:Method";  "N dll+off" -> "[native] dll";  unknown -> null
        static string Label(string raw)
        {
            if (raw.StartsWith("M ")) return raw.Substring(2);
            if (raw.StartsWith("N "))
            {
                int plus = raw.LastIndexOf('+');
                return "[native] " + (plus > 2 ? raw.Substring(2, plus - 2) : raw.Substring(2));
            }
            return null;
        }

        static readonly Dictionary<string, Type> typeCache = new Dictionary<string, Type>();

        // Worker: "Ns.Outer/Inner`1<T>:Method" -> the Type, looked up in the loaded assemblies (Assembly-CSharp first).
        static Type FindType(string method)
        {
            int colon = method.IndexOf(':');
            string tn = colon > 0 ? method.Substring(0, colon) : method;
            int lt = tn.IndexOf('<'); if (lt > 0 && tn[lt - 1] != '/') tn = tn.Substring(0, lt);
            tn = tn.Replace('/', '+');
            if (typeCache.TryGetValue(tn, out var t)) return t;
            Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var a in asms)
            {
                if (a.IsDynamic) continue;
                try { t = a.GetType(tn, false); } catch { t = null; }
                if (t != null) break;
            }
            typeCache[tn] = t;
            return t;
        }

        // Main thread: the result of a finished profile -> scripts-LABEL.csv.
        static void Finish(Result r)
        {
            try
            {
                if (r.error != null)
                {
                    Log.Warn("Recorder", $"profile {r.label}: {r.error}");
                    Ui.Toast("Profile failed: " + r.error, 6);
                    return;
                }
                var csv = Session.Csv("scripts-" + r.label, "method,mod,self_ms,total_ms,calls_est,self_ms_per_frame,total_ms_per_frame");
                double msPer = r.samples > 0 ? r.wallMs / r.samples : 0;      // wall ms one sample stands for
                double fr = Math.Max(1, r.frameCount);
                var list = new List<Row>(r.rows.Values);
                list.Sort((a, b) => b.total.CompareTo(a.total));
                int written = 0;
                foreach (var row in list)
                {
                    if (written >= 600) break;
                    string name = row.name;
                    string mod = row.native ? "engine" : row.type != null ? Mods.Of(row.type) : "?";
                    if (mod == "?") Attribute(ref name, ref mod);
                    csv.Row(name, mod, Math.Round(row.self * msPer, 2), Math.Round(row.total * msPer, 2), row.calls,
                            Math.Round(row.self * msPer / fr, 4), Math.Round(row.total * msPer / fr, 4));
                    written++;
                }
                Log.Info("Recorder", $"profile {r.label}: {r.samples} samples in {r.wallMs / 1000:0} s, {r.frameCount} frames, {r.missed} missed, {r.broken} cut short -> scripts-{r.label}.csv ({written} rows)");
                Ui.Toast("Profile " + r.label + " done: scripts-" + r.label + ".csv", 6);
                Events.Mark("profile " + r.label);
            }
            finally { running = false; Status = "idle"; r.rows.Clear(); typeCache.Clear(); attributed.Clear(); }
        }

        // Rows the stack walker cannot map to a type. Harmony-patched game methods show as
        // "(wrapper dynamic-method) MonoMod.Utils.DynamicMethodDefinition:Ns.Type.Method_Patch3": name them
        // "Ns.Type.Method [patched by Mod, ...]" (owners of the patches on that method; the patch's own cost cannot be told
        // from the stacks, so this is attribution only; the row's mod stays the game's). Runtime / wrapper rows -> engine.
        // Once per distinct name (cached), after sampling, main thread.
        static readonly Dictionary<string, string[]> attributed = new Dictionary<string, string[]>();

        static void Attribute(ref string name, ref string mod)
        {
            if (!attributed.TryGetValue(name, out var res)) attributed[name] = res = ResolvePatched(name);
            if (res != null) { name = res[0]; mod = res[1]; }
            else if (name.StartsWith("(wrapper ") || name.StartsWith("(unknown")) mod = "engine";
        }

        static string[] ResolvePatched(string name)
        {
            const string tag = "DynamicMethodDefinition:";
            int i = name.IndexOf(tag);
            if (i < 0) return null;
            try
            {
                string full = name.Substring(i + tag.Length);
                int pi = full.LastIndexOf("_Patch");
                if (pi < 0) return null;
                full = full.Substring(0, pi);
                int dot = full.LastIndexOf('.');
                if (dot < 0) return null;
                var t = FindType(full.Substring(0, dot) + ":" + full.Substring(dot + 1));
                if (t == null) return null;
                string mn = full.Substring(dot + 1);
                var owners = new List<string>();
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != mn) continue;
                    var info = HarmonyLib.Harmony.GetPatchInfo(m);
                    if (info == null) continue;
                    foreach (var list in new[] { info.Prefixes, info.Postfixes, info.Transpilers, info.Finalizers })
                        foreach (var p in list)
                        {
                            string o = p.PatchMethod != null ? Mods.Of(p.PatchMethod) : p.owner;
                            if (!owners.Contains(o)) owners.Add(o);
                        }
                }
                if (owners.Count == 0) return null;
                return new[] { full + " [patched by " + string.Join(", ", owners.ToArray()) + "]", Mods.Of(t) };
            }
            catch (Exception) { return null; }
        }

        // ---- stack walk (see PerfLog.Sampler)
        static Entry Look(ulong ip)
        {
            if (entries.TryGetValue(ip, out var e)) return e;
            if (ip < 0x10000 || ip >> 47 != 0) return e;
            ulong img = 0;
            e.fn = RtlLookupFunctionEntry(ip, &img, IntPtr.Zero); e.image = img;
            if (e.fn == null)
            {
                var ji = mono_jit_info_table_find(domain, ip);
                if (ji != IntPtr.Zero) { e.jit = true; e.jitStart = mono_jit_info_get_code_start(ji); }
            }
            if (entries.Count > 200000) entries.Clear();
            entries[ip] = e;
            return e;
        }

        static bool Read(ulong origin, ulong addr, out ulong v)
        {
            ulong off = addr - origin;
            if (addr < origin || (off & 7) != 0 || off + 8 > copyLen) { v = 0; return false; }
            v = *(ulong*)(copy + off); return true;
        }

        // Is ip just after a call instruction inside known code?
        static bool IsReturn(ulong ip)
        {
            var e = Look(ip);
            ulong start = e.fn != null ? e.image + e.fn[0] : e.jit ? e.jitStart : 0;
            if (start == 0 || ip < start + 7) return false;
            byte* p = (byte*)ip;
            return p[-5] == 0xE8 || (p[-2] == 0xFF && (p[-1] & 0x38) == 0x10) || (p[-3] == 0xFF && (p[-2] & 0x38) == 0x10)
                || (p[-6] == 0xFF && (p[-5] & 0x38) == 0x10) || (p[-4] == 0xFF && (p[-3] & 0x38) == 0x10);
        }

        // Win64 unwinding over the copied stack. whole = reached the end of the stack properly.
        static int Walk(ulong[] ips, out bool whole)
        {
            ulong* r = stackalloc ulong[16];
            for (int i = 0; i < 16; i++) r[i] = *(ulong*)(ctx + 0x78 + 8 * i);
            ulong origin = r[4], ip = *(ulong*)(ctx + 0xF8);
            int n = 0; whole = true;
            while (n < MaxDepth && ip != 0)
            {
                ips[n++] = ip;
                ulong sp = r[4];
                var e = Look(ip);
                bool ok;
                if (e.fn != null) ok = Unwind(r, origin, ip, e);
                else if (e.jit && Read(origin, r[5], out ulong bp) && Read(origin, r[5] + 8, out ulong ra) && IsReturn(ra)) { r[4] = r[5] + 8; r[5] = bp; ok = true; }
                else ok = n == 1 && !e.jit;                   // a leaf function: the return address is on top
                if (ok && Read(origin, r[4], out ulong next) && (next == 0 || Look(next).fn != null || Look(next).jit)) { ip = next; r[4] += 8; continue; }
                if (ok && r[4] - origin + 8 >= copyLen) return n;
                // lost: take the next thing up the stack that looks like a return address
                whole = false; ip = 0;
                for (int i = 0; i < 512 && Read(origin, sp, out ulong v); i++, sp += 8)
                    if (IsReturn(v)) { ip = v; r[4] = sp + 8; break; }
            }
            return n;
        }

        static bool Unwind(ulong* r, ulong origin, ulong ip, Entry e)
        {
            uint* fn = e.fn; ulong off = ip - (e.image + fn[0]);
            for (int chain = 0; chain < 16; chain++)
            {
                if ((fn[2] & 1) != 0) { fn = (uint*)(e.image + (fn[2] & ~1u)); continue; }
                byte* u = (byte*)(e.image + fn[2]);
                int cnt = u[2], freg = u[3] & 15; ulong foff = (ulong)(u[3] >> 4) * 16;
                byte* c = u + 4;
                ulong frame = r[4];
                if (freg != 0)
                {
                    bool set = off >= u[1];
                    for (int i = 0; i < cnt && !set; i += Slots(c + 2 * i)) if ((c[2 * i + 1] & 15) == 3 && off >= c[2 * i]) set = true;
                    if (set) frame = r[freg] - foff;
                }
                for (int i = 0; i < cnt;)
                {
                    byte* q = c + 2 * i; int op = q[1] & 15, info = q[1] >> 4;
                    i += Slots(q);
                    if (off < q[0] && op != 6) continue;
                    ulong v;
                    switch (op)
                    {
                        case 0: if (!Read(origin, r[4], out v)) return false; r[4] += 8; r[info] = v; break;
                        case 1: r[4] += info == 0 ? *(ushort*)(q + 2) * 8UL : *(uint*)(q + 2); break;
                        case 2: r[4] += (ulong)info * 8 + 8; break;
                        case 3: r[4] = frame; break;
                        case 4: if (!Read(origin, frame + *(ushort*)(q + 2) * 8UL, out v)) return false; r[info] = v; break;
                        case 5: if (!Read(origin, frame + *(uint*)(q + 2), out v)) return false; r[info] = v; break;
                        case 10: return false;
                    }
                }
                if ((u[0] >> 3 & 4) == 0) return true;
                fn = (uint*)(c + 2 * ((cnt + 1) & ~1));
                off = ulong.MaxValue;
            }
            return false;
        }

        static int Slots(byte* q)
        {
            switch (q[1] & 15)
            {
                case 1: return q[1] >> 4 == 0 ? 2 : 3;
                case 4: case 8: return 2;
                case 5: case 9: return 3;
                case 7: return 2;
                default: return 1;
            }
        }

        static string Name(ulong ip, StringBuilder sb)
        {
            try
            {
                var ji = mono_jit_info_table_find(domain, ip);
                if (ji != IntPtr.Zero)
                {
                    var m = mono_jit_info_get_method(ji);
                    if (m != IntPtr.Zero) return "M " + Marshal.PtrToStringAnsi(mono_method_full_name(m, 0));
                }
                ulong img = 0; var fn = RtlLookupFunctionEntry(ip, &img, IntPtr.Zero);
                if (GetModuleHandleExW(6, ip, out var mod) != 0)
                {
                    sb.Length = 0; sb.EnsureCapacity(512);
                    GetModuleFileNameW(mod, sb, 512);
                    return "N " + Path.GetFileName(sb.ToString().Replace('\\', '/')) + "+" + (fn != null ? fn[0] : ip - (ulong)mod).ToString("x");
                }
            }
            catch { }
            return "N ?";
        }
    }
}
