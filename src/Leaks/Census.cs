using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Crucible.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crucible.Leaks
{
    // A census job: poll Done, or `yield return` it from a coroutine (it is an IEnumerator that runs until Done).
    public sealed class CensusJob : IEnumerator
    {
        public string Label { get; internal set; } = "";
        public string File { get; internal set; } = "";
        public volatile bool Done;
        public string Error { get; internal set; }       // null = fine
        public string Summary { get; internal set; } = "";
        public int OldCraft { get; internal set; } = -1;            // old craft (VesselComponent no longer in the universe) still referenced
        public long DestroyedReferenced { get; internal set; } = -1; // destroyed Unity objects still referenced from C#
        public int NeverUnsubscribed { get; internal set; } = -1;    // delegate holds whose target is old (rows "unsub")
        public double Seconds { get; internal set; }
        internal Action<CensusJob> Callback;
        public object Current => null;
        public bool MoveNext() => !Done;
        public void Reset() { }
    }

    // Heap census (port of tools/kztest/mod/src/HeapCensus.cs): what the Mono heap holds and who holds it.
    // Walks every object reachable from (1) every static field of game code + mods, (2) every live MonoBehaviour /
    // ScriptableObject, (3) every GC handle's target; writes heap-<label>.csv in KzTest's format (kzheap reads it) plus
    // "unsub" rows: a delegate whose target is old (a destroyed Unity object or an old craft) = an event never unsubscribed.
    // Pauses the game (UniverseModel.SetTimePaused, the game's own call; resumed after unless it was paused before) and
    // can take minutes. The walk runs on a worker thread; the job is finished on the main thread (Census.Tick).
    // The walk holds references only while it runs; everything is dropped when the job ends.
    public static class Census
    {
        static CensusJob current;
        static Walker walker;
        static bool resume;
        public static bool Running => current != null;
        public static CensusJob Last { get; private set; }

        // Start a census now (main thread). If one is running, returns that one. Flights: `yield return Census.Run("a")`
        // or poll `.Done`; callback (optional) is called on the main thread when it ends.
        public static CensusJob Run(string label, Action<CensusJob> done = null)
        {
            if (current != null) return current;
            var job = new CensusJob { Label = Clean(label), Callback = done };
            if (!Session.Ready) { job.Error = "no session folder"; job.Done = true; Finish(job); return job; }
            job.File = Path.Combine(Session.Dir, "heap-" + job.Label + ".csv");
            Safe.Run(G.Part, "census.start", () =>
            {
                Log.Info(G.Part, "heap census " + job.Label + ": started (the game is paused; this can take minutes)");
                Ui.Toast("Heap census '" + job.Label + "' running - game paused, can take minutes", 6);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                resume = Pause();
                try { walker = new Walker(job); current = job; }
                catch (Exception) { walker = null; Unpause(); throw; }
            });
            if (current == null && !job.Done) { job.Error = "could not start (see log)"; job.Done = true; Finish(job); }
            return job;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) s = "census";
            var b = new StringBuilder();
            foreach (char c in s) b.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return b.ToString();
        }

        static bool Pause()
        {
            if (G.umSetPaused == null) return false;
            if (G.Paused()) return false;
            var u = G.Universe();
            if (u == null) return false;
            try { G.umSetPaused.Invoke(u, new object[] { true, true }); return true; } catch (Exception) { return false; }
        }

        static void Unpause()
        {
            if (!resume) return;
            resume = false;
            var u = G.Universe();
            if (u != null) try { G.umSetPaused.Invoke(u, new object[] { false, true }); } catch (Exception) { }
        }

        // main thread, every frame (from the part): finish a job whose walk has ended
        internal static void Tick()
        {
            var job = current;
            if (job == null || walker != null && !walker.Ended) return;
            current = null;
            walker = null;          // drops every reference the walk took
            Unpause();
            job.Done = true;
            Finish(job);
        }

        // the part stopped: let the worker run out, drop it
        internal static void Abandon()
        {
            if (current == null) return;
            if (walker != null) walker.Cancel = true;
            current.Error = "cancelled (part stopped)"; current.Done = true;
            current = null; walker = null;
            Unpause();
        }

        static void Finish(CensusJob job)
        {
            Last = job;
            string msg = "heap census " + job.Label + ": " + (job.Error ?? job.Summary);
            if (job.Error == null) Log.Info(G.Part, msg); else Log.Warn(G.Part, msg);
            Ui.Toast("Heap census '" + job.Label + "' " + (job.Error == null ? "done" : "FAILED"), 4);
            Events.Note("heap", msg);
            var cb = job.Callback; job.Callback = null;
            if (cb != null) Safe.Run(G.Part, "census.callback", () => cb(job));
        }

        // ---------------------------------------------------------------- the walk (port of KzTest HeapCensus)

        sealed class Walker
        {
            internal volatile bool Ended, Cancel;
            readonly CensusJob job;
            readonly List<KeyValuePair<string, object>> unityRoots = new List<KeyValuePair<string, object>>();
            readonly List<KeyValuePair<string, object>> staticRoots = new List<KeyValuePair<string, object>>();
            readonly List<object> handleRoots = new List<object>();
            readonly HashSet<object> seen = new HashSet<object>(RefEq.I);
            readonly Dictionary<Type, long[]> byType = new Dictionary<Type, long[]>();
            readonly Dictionary<Type, long> dead = new Dictionary<Type, long>();
            readonly Dictionary<string, long[]> byRoot = new Dictionary<string, long[]>();
            readonly Dictionary<Type, FieldInfo[]> refFields = new Dictionary<Type, FieldInfo[]>();
            readonly Dictionary<Type, long> sizes = new Dictionary<Type, long>();
            readonly Queue<object> stack = new Queue<object>();     // breadth first: each object's link is its shortest chain from a root
            static readonly FieldInfo CachedPtr = typeof(Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic);
            readonly HashSet<object> liveSims = new HashSet<object>(RefEq.I);
            readonly HashSet<object> liveVessels = new HashSet<object>(RefEq.I);
            readonly HashSet<object> oldCraft = new HashSet<object>(RefEq.I);
            // the game's component definition templates (BuiltInObjectComponentDefList): never on a sim object, never old.
            // Without this the VesselComponent template counted as "old craft 1" in every census (12 Dec).
            readonly HashSet<object> templates = new HashSet<object>(RefEq.I);
            double gather_s;
            readonly bool vesselsRead;

            internal Walker(CensusJob job)
            {
                this.job = job;
                // main thread: Unity's own list of script objects (scene + DontDestroyOnLoad + hidden)
                foreach (var o in Resources.FindObjectsOfTypeAll<MonoBehaviour>()) unityRoots.Add(new KeyValuePair<string, object>("behaviour " + o.GetType().FullName, o));
                foreach (var o in Resources.FindObjectsOfTypeAll<ScriptableObject>()) unityRoots.Add(new KeyValuePair<string, object>("scriptable " + o.GetType().FullName, o));
                GatherStatics();
                GatherHandles();
                vesselsRead = G.LiveVessels(liveVessels);
                G.ComponentTemplates(templates);
                G.LiveSims(liveSims);
                var t = new Thread(Run) { IsBackground = true, Name = "Crucible heap census", Priority = System.Threading.ThreadPriority.AboveNormal };
                t.Start();
            }

            void Run()
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    foreach (var kv in staticRoots) { if (Cancel) return; SafeWalk(kv.Key, kv.Value); }
                    foreach (var kv in unityRoots) { if (Cancel) return; SafeWalk(kv.Key, kv.Value); }
                    foreach (var o in handleRoots) { if (Cancel) return; SafeWalk("gchandle " + o.GetType().FullName, o); }
                    pass2 = true;      // what only the old objects keep alive
                    foreach (var o in oldHit) if (seen.Add(o)) stack.Enqueue(o);
                    SafeWalk(OldRoot, null);
                    try { OldEvents(); } catch (Exception e) { Log.Warn(G.Part, "heap census: events: " + e.Message); }
                    job.Seconds = sw.Elapsed.TotalSeconds + gather_s;
                    Write(job.Seconds, staticRoots.Count);
                }
                catch (Exception e) { job.Error = e.ToString().Replace("\n", " | "); }
                finally { Ended = true; }
            }

            // main thread: every GC handle's target, read through the game's Mono (Unity build exports the iterator)
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void HandleCb(IntPtr obj, IntPtr user);
            [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mono_unity_gc_handles_foreach_get_target(HandleCb cb, IntPtr user);
            [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mono_unity_gc_disable();
            [DllImport("mono-2.0-bdwgc.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mono_unity_gc_enable();
            static IntPtr[] handlePtrs;
            static int handleCount, handleOverflow;
            static void OnHandle(IntPtr obj, IntPtr user)     // native callback: no allocation here
            {
                if (obj == IntPtr.Zero) return;
                if (handleCount < handlePtrs.Length) handlePtrs[handleCount++] = obj; else handleOverflow++;
            }
            static readonly HandleCb onHandle = OnHandle;

            void GatherHandles()
            {
                try
                {
                    int slot = ValueSlot();
                    if (slot < 0) { Log.Warn(G.Part, "heap census: gc handles skipped (TypedReference layout unknown)"); return; }
                    if (handlePtrs == null) handlePtrs = new IntPtr[1 << 22];
                    handleCount = 0; handleOverflow = 0;
                    handleRoots.Capacity = Math.Max(handleRoots.Capacity, 1 << 16);
                    mono_unity_gc_disable();     // nothing freed between reading a pointer and holding it as an object
                    try
                    {
                        mono_unity_gc_handles_foreach_get_target(onHandle, IntPtr.Zero);
                        for (int i = 0; i < handleCount; i++) handleRoots.Add(FromPtr(handlePtrs[i], slot));
                    }
                    finally { mono_unity_gc_enable(); Array.Clear(handlePtrs, 0, handleCount); }
                    if (handleOverflow > 0) Log.Warn(G.Part, "heap census: gc handles over " + handlePtrs.Length + ", " + handleOverflow + " not walked");
                }
                catch (Exception e) { Log.Warn(G.Part, "heap census: gc handles: " + e.Message); }
            }

            // Which word of a TypedReference points at the variable (Mono: type, value, klass). Found by reading only.
            static unsafe int ValueSlot()
            {
                object a = new object(), b = a;
                TypedReference ta = __makeref(a), tb = __makeref(b);
                IntPtr* fa = (IntPtr*)&ta, fb = (IntPtr*)&tb;
                int found = -1;
                for (int s = 0; s < 3; s++)
                {
                    if (fa[s] == fb[s]) continue;
                    if (found >= 0) return -1;
                    found = s;
                }
                if (found < 0 || *(IntPtr*)fa[found] != *(IntPtr*)fb[found]) return -1;
                return found;
            }
            static unsafe object FromPtr(IntPtr p, int slot)
            {
                object o = null;
                TypedReference t = __makeref(o);
                *(IntPtr*)((IntPtr*)&t)[slot] = p;
                return o;
            }

            // main thread: read every static field once (can run a type's static constructor - never on a worker).
            // Engine / framework assemblies are skipped (some static constructors crash the game out of turn).
            static readonly string[] GameAsm = { "Assembly-CSharp", "Assembly-CSharp-firstpass", "ReduxLib", "SpaceWarp2", "Newtonsoft.Json", "0Harmony", "DOTween", "KSPLogging", "UitkForKsp2" };
            static bool AsmFilter(Assembly asm)
            {
                string n = asm.GetName().Name, loc = "";
                if (n == "Crucible") return false;      // not our own bookkeeping
                try { loc = asm.Location ?? ""; } catch { }
                bool managed = loc.Replace('\\', '/').IndexOf("_Data/Managed/", StringComparison.OrdinalIgnoreCase) >= 0;
                return !managed && loc.Length > 0 || GameAsm.Any(x => n == x || n.StartsWith(x + "."));
            }

            void GatherStatics()
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.IsDynamic || !AsmFilter(asm)) continue;
                    Type[] types;
                    try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); } catch { continue; }
                    foreach (var type in types)
                    {
                        if (type == null || type.ContainsGenericParameters) continue;
                        FieldInfo[] fs;
                        try { fs = type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); } catch { continue; }
                        foreach (var f in fs)
                        {
                            try
                            {
                                if (f.IsLiteral || f.FieldType == null || f.FieldType.IsPrimitive || f.FieldType.IsPointer || f.FieldType.IsEnum) continue;
                                object v = f.GetValue(null);
                                if (v != null) staticRoots.Add(new KeyValuePair<string, object>("static " + type.FullName + "." + f.Name, v));
                            }
                            catch { }
                        }
                    }
                }
                gather_s = sw.Elapsed.TotalSeconds;
            }

            // the game's old named events (BaseGameEventObsolete.eventsByName): subscribers per event, how many destroyed
            readonly Dictionary<string, long[]> events = new Dictionary<string, long[]>();
            void OldEvents()
            {
                var t = AppDomain.CurrentDomain.GetAssemblies().Select(x => { try { return x.GetType("BaseGameEventObsolete", false); } catch { return null; } }).FirstOrDefault(x => x != null);
                var dict = t?.GetField("eventsByName", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) as IDictionary;
                if (dict == null) return;
                foreach (DictionaryEntry e in dict)
                {
                    if (e.Value == null) continue;
                    for (Type b = e.Value.GetType(); b != null; b = b.BaseType)
                        foreach (var f in b.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                        {
                            if (f.Name.IndexOf("Clone", StringComparison.Ordinal) >= 0 || !(f.GetValue(e.Value) is IList list)) continue;
                            foreach (object d in list)
                            {
                                if (d == null) continue;
                                object who = null;
                                foreach (var g in d.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                                    if (g.Name == "originator") who = g.GetValue(d);
                                if (who == null && d is Delegate dl) who = dl.Target;
                                string key = e.Key + " <- " + (who?.GetType().FullName ?? "static");
                                if (!events.TryGetValue(key, out var c)) events[key] = c = new long[2];
                                c[0]++;
                                if (IsDead(who)) c[1]++;
                            }
                        }
                }
            }

            int failed;
            void SafeWalk(string root, object v)
            {
                try { Walk(root, v); }
                catch (Exception e)
                {
                    stack.Clear();
                    if (++failed <= 5) Log.Warn(G.Part, "heap census: " + root + ": " + e.ToString().Replace("\n", " | "));
                    if (!byRoot.ContainsKey("FAILED " + root)) byRoot["FAILED " + root] = new long[2];
                }
            }

            void Walk(string root, object start)
            {
                long n = 0, bytes = 0;
                cur_root = root; cur = null;
                if (start == null) { }      // pass 2: the stack is already filled
                else if (start.GetType().IsValueType) Fields(start, start.GetType());
                else Push(start, root);
                while (stack.Count > 0)
                {
                    object o = stack.Dequeue();
                    Type t = o.GetType();
                    long size = Size(o, t);
                    n++; bytes += size;
                    if (!byType.TryGetValue(t, out var c)) byType[t] = c = new long[2];
                    c[0]++; c[1] += size;
                    if ((c[0] & 1023) == 1) sample[t] = o;     // an example object per type, ~1 in 1024
                    if (pass2) { if (!oldTypes.TryGetValue(t, out var oc)) oldTypes[t] = oc = new long[2]; oc[0]++; oc[1] += size; }
                    bool oldVessel = Kind(t) == KVessel && !templates.Contains(o) && (vesselsRead ? !liveVessels.Contains(o) : IsOld(o));
                    if (oldVessel) oldCraft.Add(o);
                    if (IsDead(o) || oldVessel) dead[t] = dead.TryGetValue(t, out long d) ? d + 1 : 1;
                    cur = o;
                    if (t == typeof(string)) continue;
                    if (t.IsArray)
                    {
                        Type e = t.GetElementType();
                        if (e.IsPrimitive || e.IsEnum || e.IsPointer) continue;
                        var arr = (Array)o;
                        if (e.IsValueType)
                        {
                            if (RefFields(e).Length == 0) continue;
                            foreach (object el in arr) if (el != null) Fields(el, el.GetType());
                        }
                        else foreach (object el in arr) Push(el, "[]");
                        continue;
                    }
                    Fields(o, t);
                }
                if (n == 0) return;
                if (!byRoot.TryGetValue(root, out var r)) byRoot[root] = r = new long[2];
                r[0] += n; r[1] += bytes;
            }

            void Fields(object o, Type t)
            {
                foreach (var f in RefFields(t))
                {
                    object v;
                    try { v = f.GetValue(o); } catch { continue; }
                    if (v == null) continue;
                    if (f.FieldType.IsValueType) Fields(v, v.GetType());
                    else Push(v, f.Name);
                }
            }

            void Push(object v, string field)
            {
                if (v == null) return;
                if (v.GetType().IsValueType) { Fields(v, v.GetType()); return; }
                if (ReferenceEquals(v, this) || ReferenceEquals(v, job)) return;
                if (!pass2 && IsOld(v)) { Hold(v, field); return; }                  // pass 1 never steps into an old object
                if (seen.Add(v)) { parent[v] = new Link(cur, cur == null ? cur_root : field); stack.Enqueue(v); }
            }

            // ---- every holder (census A) ----
            const string OldRoot = "OLD: reachable only through old craft / destroyed objects";
            bool pass2;
            readonly HashSet<object> oldSet = new HashSet<object>(RefEq.I);
            readonly List<object> oldHit = new List<object>();
            readonly Dictionary<Type, object> sample = new Dictionary<Type, object>();
            readonly Dictionary<Type, long[]> oldTypes = new Dictionary<Type, long[]>();
            class HoldGroup { internal long Edges; internal readonly HashSet<object> Old = new HashSet<object>(RefEq.I); internal object Holder; internal string Field; }
            readonly Dictionary<string, HoldGroup> holds = new Dictionary<string, HoldGroup>();
            // event never unsubscribed: a delegate (somewhere under a live holder) whose target is old
            class Unsub { internal long Edges; internal readonly HashSet<object> Old = new HashSet<object>(RefEq.I); internal string Mod; }
            readonly Dictionary<string, Unsub> unsubs = new Dictionary<string, Unsub>();

            // per type: 0 plain, 1 sim object, 2 sim component, 3 vessel component (also a sim component), 4 Unity object
            const int KPlain = 0, KSim = 1, KComp = 2, KVessel = 3, KUnity = 4;
            readonly Dictionary<Type, int> kinds = new Dictionary<Type, int>();
            int Kind(Type t)
            {
                if (kinds.TryGetValue(t, out int k)) return k;
                k = KPlain;
                if (typeof(Object).IsAssignableFrom(t)) k = KUnity;
                else if (G.SimObject != null && G.SimObject.IsAssignableFrom(t)) k = KSim;
                else if (G.VesselComponent != null && G.VesselComponent.IsAssignableFrom(t)) k = KVessel;
                else if (G.ObjectComponent != null && G.ObjectComponent.IsAssignableFrom(t)) k = KComp;
                return kinds[t] = k;
            }

            // old: a simulation object no longer in the universe, a component of one (or detached), a destroyed Unity object
            bool IsOld(object o)
            {
                int k = Kind(o.GetType());
                if (k == KPlain) return false;
                if (k == KUnity) return IsDead(o);
                if (liveSims.Count == 0) return false;      // universe not read: only destroyed Unity objects count
                if (k != KSim && templates.Contains(o)) return false;
                if (k == KSim) return !liveSims.Contains(o);
                var so = G.SimObjectOf(o);
                return so == null || !liveSims.Contains(so);
            }

            // a live object (cur, or a root when cur is null) points at old object v through field
            void Hold(object v, string field)
            {
                string key = (cur == null ? "root " + cur_root : Owner(cur, field)) + " -> " + Short(v.GetType());
                if (!holds.TryGetValue(key, out var g)) holds[key] = g = new HoldGroup { Holder = cur, Field = cur == null ? cur_root : field };
                g.Edges++; g.Old.Add(v);
                // a delegate pointing at the old object, or at a closure that does (a lambda capturing it)
                if (cur is Delegate d && ReferenceEquals(d.Target, v)) NoteUnsub(d, field, v);
                else if (cur != null && IsClosure(cur.GetType()) && parent.TryGetValue(cur, out var up) && up.From is Delegate dc && ReferenceEquals(dc.Target, cur)) NoteUnsub(dc, field, v);
                if (oldSet.Add(v)) { oldHit.Add(v); if (cur != null) parent[v] = new Link(cur, field); }
            }

            // "<holder type>.<field> -> <handler>": the field above the delegate (collections / closures looked through)
            void NoteUnsub(Delegate d, string field, object target)
            {
                string holder = "?";
                if (parent.TryGetValue(d, out var l))
                {
                    object o = l.From; string f = l.Field;
                    for (int i = 0; i < 64 && o != null && Transparent(o.GetType()); i++)
                    {
                        if (!parent.TryGetValue(o, out var up)) break;
                        if (up.From == null) { o = null; f = up.Field; break; }
                        f = up.Field; o = up.From;
                    }
                    holder = o == null ? "root " + f : Short(o.GetType()) + "." + f;
                }
                string key = holder + " -> " + Short(d.Method?.DeclaringType) + "." + (d.Method?.Name ?? "?") + " (target " + Short(target.GetType()) + (IsDead(target) ? " destroyed" : " old craft") + ")";
                if (!unsubs.TryGetValue(key, out var u)) unsubs[key] = u = new Unsub { Mod = Mods.Of(d.Method) };
                u.Edges++; u.Old.Add(target);
            }

            // name the edge by the nearest real object above it: collections, delegates and closures are looked through
            string Owner(object o, string field)
            {
                string via = "";
                for (int i = 0; i < 64 && Transparent(o.GetType()); i++)
                {
                    if (o is Delegate d && d.Method != null && via.Length == 0) via = " [" + Short(d.Method.DeclaringType) + "." + d.Method.Name + "]";
                    if (!parent.TryGetValue(o, out var l)) break;
                    if (l.From == null) return "root " + l.Field + via;
                    field = l.Field; o = l.From;
                }
                return Short(o.GetType()) + "." + field + via;
            }

            static bool IsClosure(Type t) => t.Name.IndexOf('<') >= 0 && (t.Name.IndexOf("DisplayClass", StringComparison.Ordinal) >= 0 || t.Name == "<>c");

            static bool Transparent(Type t)
            {
                if (t.IsArray || typeof(Delegate).IsAssignableFrom(t)) return true;
                string ns = t.Namespace ?? "";
                if (ns == "System.Collections.Generic" || ns == "System.Collections" || ns == "System.Collections.ObjectModel" || ns == "System.Collections.Concurrent") return true;
                return t.Name.IndexOf('<') >= 0 || t.DeclaringType != null && t.DeclaringType.Name.IndexOf('<') >= 0 && t.Name.IndexOf("DisplayClass", StringComparison.Ordinal) >= 0;
            }

            // shortest chain from a root to the holder object
            string Chain(object o)
            {
                var chain = new List<string>();
                string root = "?";
                for (int i = 0; i < 100000 && o != null && parent.TryGetValue(o, out var l); i++)
                {
                    if (l.From == null) { root = l.Field; break; }
                    chain.Add(Short(l.From.GetType()) + "." + l.Field);
                    o = l.From;
                }
                chain.Reverse();
                if (chain.Count > 40) chain = chain.Take(30).Concat(new[] { "(" + (chain.Count - 40) + " more)" }).Concat(chain.Skip(chain.Count - 10)).ToList();
                return root + (chain.Count > 0 ? " > " + string.Join(" > ", chain) : "");
            }

            struct Link { internal readonly object From; internal readonly string Field; internal Link(object f, string n) { From = f; Field = n; } }
            readonly Dictionary<object, Link> parent = new Dictionary<object, Link>(RefEq.I);
            object cur; string cur_root;

            static bool IsDead(object o) => o is Object uo && CachedPtr != null && (IntPtr)CachedPtr.GetValue(uo) == IntPtr.Zero;

            static string Short(Type t)
            {
                if (t == null) return "?";
                if (!t.IsGenericType) return t.IsArray ? Short(t.GetElementType()) + "[]" : t.Name;
                string n = t.Name; int i = n.IndexOf('`'); if (i > 0) n = n.Substring(0, i);
                return n + "<" + string.Join(",", t.GetGenericArguments().Select(Short)) + ">";
            }

            FieldInfo[] RefFields(Type t)
            {
                if (refFields.TryGetValue(t, out var r)) return r;
                refFields[t] = new FieldInfo[0];      // cycle guard for recursive struct checks
                var list = new List<FieldInfo>();
                for (Type b = t; b != null && b != typeof(object); b = b.BaseType)
                    foreach (var f in b.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        var ft = f.FieldType;
                        if (ft.IsPrimitive || ft.IsEnum || ft.IsPointer || ft == typeof(IntPtr) || ft == typeof(UIntPtr)) continue;
                        if (ft.IsValueType && RefFields(ft).Length == 0) continue;
                        list.Add(f);
                    }
                return refFields[t] = list.ToArray();
            }

            long Size(object o, Type t)
            {
                if (t == typeof(string)) return 20 + 2L * ((string)o).Length;
                if (t.IsArray) { var a = (Array)o; return 32 + a.LongLength * Inline(t.GetElementType()); }
                if (sizes.TryGetValue(t, out long s)) return s;
                s = 16;
                for (Type b = t; b != null && b != typeof(object); b = b.BaseType)
                    foreach (var f in b.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        s += Inline(f.FieldType);
                return sizes[t] = s;
            }

            long Inline(Type t)
            {
                if (!t.IsValueType || t.IsPointer) return 8;
                if (t.IsEnum) t = Enum.GetUnderlyingType(t);
                if (t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte)) return 1;
                if (t == typeof(short) || t == typeof(ushort) || t == typeof(char)) return 2;
                if (t == typeof(int) || t == typeof(uint) || t == typeof(float)) return 4;
                if (t.IsPrimitive) return 8;
                long s = 0;
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) s += f.FieldType == t ? 8 : Inline(f.FieldType);
                return Math.Max(1, s);
            }

            void Write(double secs, long statics)
            {
                var inv = CultureInfo.InvariantCulture;
                var sb = new StringBuilder("kind,name,objects,bytes\n");
                string Q(string x) => "\"" + x.Replace("\"", "'") + "\"";
                foreach (var kv in byRoot.OrderByDescending(x => x.Value[1])) sb.Append("root,").Append(Q(kv.Key)).Append(',').Append(kv.Value[0]).Append(',').Append(kv.Value[1]).Append('\n');
                foreach (var kv in byType.OrderByDescending(x => x.Value[1])) sb.Append("type,").Append(Q(kv.Key.FullName ?? kv.Key.Name)).Append(',').Append(kv.Value[0]).Append(',').Append(kv.Value[1]).Append('\n');
                foreach (var kv in dead.OrderByDescending(x => x.Value)) sb.Append("dead,").Append(Q(kv.Key.FullName ?? kv.Key.Name)).Append(",").Append(kv.Value).Append(",0\n");
                foreach (var kv in holds.OrderByDescending(x => x.Value.Old.Count))
                {
                    sb.Append("hold,").Append(Q(kv.Key)).Append(',').Append(kv.Value.Edges).Append(',').Append(kv.Value.Old.Count).Append('\n');
                    string ch = kv.Value.Holder == null ? "root" : Chain(kv.Value.Holder) + " > ." + kv.Value.Field;
                    sb.Append("chain,").Append(Q(kv.Key + " :: " + ch)).Append(",1,0\n");
                }
                foreach (var kv in byType.OrderByDescending(x => x.Value[1]).Take(80))
                    if (sample.TryGetValue(kv.Key, out var so)) sb.Append("sample,").Append(Q((kv.Key.FullName ?? kv.Key.Name) + " :: " + Chain(so))).Append(",1,0\n");
                foreach (var kv in oldTypes.OrderByDescending(x => x.Value[1])) sb.Append("old,").Append(Q(kv.Key.FullName ?? kv.Key.Name)).Append(',').Append(kv.Value[0]).Append(',').Append(kv.Value[1]).Append('\n');
                foreach (var kv in events.OrderByDescending(x => x.Value[0])) sb.Append("event,").Append(Q(kv.Key)).Append(',').Append(kv.Value[0]).Append(',').Append(kv.Value[1]).Append('\n');
                foreach (var kv in unsubs.OrderByDescending(x => x.Value.Old.Count))
                    sb.Append("unsub,").Append(Q(kv.Key + " (" + kv.Value.Mod + ")")).Append(',').Append(kv.Value.Edges).Append(',').Append(kv.Value.Old.Count).Append('\n');
                File.WriteAllText(job.File, sb.ToString());

                long objs = byType.Values.Sum(x => x[0]), bytes = byType.Values.Sum(x => x[1]);
                long oldObjs = oldTypes.Values.Sum(x => x[0]), oldBytes = oldTypes.Values.Sum(x => x[1]);
                long destroyed = dead.Where(kv => Kind(kv.Key) == KUnity).Sum(kv => kv.Value);
                job.OldCraft = oldCraft.Count;
                job.DestroyedReferenced = destroyed;
                job.NeverUnsubscribed = unsubs.Count;
                var top = unsubs.OrderByDescending(x => x.Value.Old.Count).Take(5).Select(x => "event never unsubscribed: " + x.Key + " (" + x.Value.Mod + ") x" + x.Value.Old.Count);
                job.Summary = string.Format(inv, "{0:n0} objects, {1:n0} MB from {2:n0} statics + {3:n0} Unity objects + {11:n0} gc handles; old craft still referenced {12:n0}, " +
                    "{4:n0} destroyed-but-referenced, {6} roots failed; old: {7:n0} MB / {8:n0} objects held by {9:n0} edges in {10:n0} groups; {5:n0} s",
                    objs, bytes / 1048576.0, statics, unityRoots.Count, destroyed, secs, failed,
                    oldBytes / 1048576.0, oldObjs, holds.Values.Sum(x => x.Edges), holds.Count, handleRoots.Count, oldCraft.Count)
                    + (holds.Count > 0 ? "; top holders: " + string.Join("; ", holds.OrderByDescending(x => x.Value.Old.Count).Take(3).Select(x => x.Key + " x" + x.Value.Old.Count)) : "")
                    + (unsubs.Count > 0 ? "; " + string.Join("; ", top) : "");
            }
        }

        sealed class RefEq : IEqualityComparer<object>
        {
            internal static readonly RefEq I = new RefEq();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
        }
    }
}
