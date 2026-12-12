using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Crucible.Core;
using UnityEngine;

namespace Crucible.Leaks
{
    // Strays (port of Kaizen Life/Strays.cs, CHECK MODE ONLY): GameInstance's update / late / fixed lists, the handlers
    // bound to input actions, and the bus's plain-object subscriptions each get the number of the load they were first
    // seen in (kept by identity hash + type, no reference). Births come from sweeps (periodic, at load start and at the
    // check), not from hooks. 5 s after each load, per group (list + item type; input action + handler; message + handler):
    //   STRAY     - from an earlier load while the same group has a newer one (replaced but never let go)
    //   destroyed - a Unity object Unity has destroyed, still in an update list or bound to input
    //   kept      - from an earlier load with no newer twin (a long-lived service: normal, counted only)
    internal static class Strays
    {
        struct Birth { internal int load; internal Type type; }
        static readonly Dictionary<int, Birth> born = new Dictionary<int, Birth>();

        internal sealed class Result
        {
            internal int updates, inputs, plain, stray, destroyed, kept;
            internal int strayUpdates, strayInputs;           // STRAY + destroyed per mechanism (leaks.csv)
            internal readonly List<string[]> rows = new List<string[]>();   // mechanism,owner_kind,mod,type,handler,verdict,count
            internal string line;
        }

        sealed class Item { internal string group, what, mech, mod, type, handler; internal int load; internal bool destroyed; }

        // scratch, cleared after use
        static readonly List<Item> items = new List<Item>();
        static readonly HashSet<int> seen = new HashSet<int>();
        static readonly List<int> forget = new List<int>();
        static readonly Dictionary<string, int> newest = new Dictionary<string, int>();
        static readonly Dictionary<string, int> stray = new Dictionary<string, int>(), kept = new Dictionary<string, int>(), gone = new Dictionary<string, int>();
        static readonly Dictionary<string, int> group = new Dictionary<string, int>();
        static bool collect;
        static int nInput;

        internal static bool Ok => G.StraysOk;

        static int mainThread;

        // Postfixes on GameInstance.Unregister*: an item that leaves an update list is forgotten, so one that comes back later
        // is born again (as in Kaizen; without this a re-registered item looked "kept" from an earlier load). Observe only.
        internal static void Start()
        {
            mainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            var post = typeof(Strays).GetMethod(nameof(UnregisterPostfix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            foreach (var m in G.Unregister) if (m != null) Patcher.Postfix(G.Part, m, post);
        }

        static void UnregisterPostfix(object __0)
        {
            if (__0 == null || System.Threading.Thread.CurrentThread.ManagedThreadId != mainThread) return;
            Safe.Run(G.Part, "strays.unregister", () => born.Remove(RuntimeHelpers.GetHashCode(__0)));
        }

        internal static void Stop() { born.Clear(); Clear(); }

        static void Clear()
        {
            items.Clear(); seen.Clear(); forget.Clear(); newest.Clear(); stray.Clear(); kept.Clear(); gone.Clear(); group.Clear();
            collect = false;
        }

        // Births only (periodic and at load start): cheap, no item list.
        internal static void Sweep()
        {
            if (!Ok) return;
            try { SweepAll(false); }
            finally { Clear(); }
        }

        static int SweepAll(bool collectItems)
        {
            collect = collectItems;
            int n = 0;
            for (int i = 0; i < G.UpdateLists.Length; i++) n += Gather(i);
            nInput = GatherInput();
            foreach (var kv in born) if (!seen.Contains(kv.Key)) forget.Add(kv.Key);
            foreach (var h in forget) born.Remove(h);
            return n;
        }

        static int LoadOf(object o)
        {
            int h = RuntimeHelpers.GetHashCode(o);
            seen.Add(h);
            var t = o.GetType();
            if (!born.TryGetValue(h, out var b) || b.type != t) born[h] = b = new Birth { load = Events.LoadNumber, type = t };
            return b.load;
        }

        static int Gather(int i)
        {
            var l = G.UpdateList(i);
            if (l == null) return 0;
            string list = G.ListKinds[i];
            int n = 0;
            foreach (var it in l)
            {
                if (it == null) continue;
                n++;
                int load = LoadOf(it);
                if (!collect) continue;
                string type = it.GetType().Name;
                items.Add(new Item
                {
                    group = list + " " + type, what = list + " " + type, mech = list, mod = Mods.Of(it.GetType()), type = type, handler = list,
                    load = load, destroyed = it is UnityEngine.Object uo && uo == null,
                });
            }
            return n;
        }

        static int GatherInput()
        {
            int n = 0;
            G.ForEachBinder((def, action, binder) =>
            {
                var all = G.BinderAction(binder);
                if (all == null) return;
                foreach (var h in all.GetInvocationList())
                {
                    var target = h.Target;
                    if (target == null) continue;             // static handlers live with the session
                    n++;
                    int load = LoadOf(target);
                    if (!collect) continue;
                    string m = G.Handler(h);
                    items.Add(new Item
                    {
                        group = "input " + def + "/" + action + " " + m, what = "input " + target.GetType().Name + "." + h.Method.Name, mech = "input",
                        mod = Mods.Of(h), type = def + "/" + action, handler = m, load = load, destroyed = target is UnityEngine.Object uo && uo == null,
                    });
                }
            });
            return n;
        }

        // The settled check (5 s after a load, or the button). Run after Bus.Verdicts (which prunes let-go records).
        internal static Result Check()
        {
            var r = new Result();
            if (!Ok) { r.line = "strays not running: GameInstance update lists missing (see hook check)"; return r; }
            try
            {
                r.updates = SweepAll(true);
                r.inputs = nInput;
                Bus.ForEachPlain((grp, what, load, mod) =>
                {
                    r.plain++;
                    int sp = grp.IndexOf(' ');
                    items.Add(new Item { group = "msg " + grp, what = what, mech = "message", mod = mod, type = sp > 0 ? grp.Substring(0, sp) : grp, handler = sp > 0 ? grp.Substring(sp + 1) : "", load = load });
                });
                foreach (var i in items) if (!newest.TryGetValue(i.group, out int n) || i.load > n) newest[i.group] = i.load;
                int now = Events.LoadNumber;
                foreach (var i in items)
                {
                    string v;
                    if (i.destroyed) { Bus.Count(gone, i.what); v = "destroyed"; }
                    else if (i.load < newest[i.group]) { Bus.Count(stray, i.what); v = "STRAY"; }
                    else if (i.load < now) { Bus.Count(kept, i.what); v = "kept"; }
                    else continue;
                    if (v != "kept") { if (i.mech == "input") r.strayInputs++; else if (i.mech != "message") r.strayUpdates++; }
                    string k = i.mech + "\u0001" + (i.mech == "message" ? "session" : i.destroyed ? "object" : "load") + "\u0001" + i.mod + "\u0001" + i.type + "\u0001" + i.handler + "\u0001" + v;
                    group[k] = group.TryGetValue(k, out int c) ? c + 1 : 1;
                }
                foreach (var kv in group) { var p = kv.Key.Split('\u0001'); r.rows.Add(new[] { p[0], p[1], p[2], p[3], p[4], p[5], kv.Value.ToString() }); }
                r.stray = stray.Values.Sum(); r.destroyed = gone.Values.Sum(); r.kept = kept.Values.Sum();
                r.line = "load " + now + ": update lists " + r.updates + " items, input handlers " + r.inputs + ", plain subscriptions " + r.plain +
                         "; STRAY " + r.stray + (r.stray > 0 ? " [" + Bus.Top(stray, 12) + "]" : "") +
                         "; destroyed " + r.destroyed + (r.destroyed > 0 ? " [" + Bus.Top(gone, 8) + "]" : "") +
                         "; kept from earlier loads " + r.kept + (r.kept > 0 ? " [" + Bus.Top(kept, 8) + "]" : "") +
                         (G.InputOk ? "" : "; input bindings not read (InputManager members missing)");
                return r;
            }
            finally { Clear(); }
        }
    }
}
