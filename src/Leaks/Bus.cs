using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Crucible.Core;
using UnityEngine;

namespace Crucible.Leaks
{
    // Watch over the game's MessageCenter (port of Kaizen Messaging/Bus.cs, CHECK MODE ONLY: nothing is released).
    // Every subscription gets a record keyed by (message type, handler method, target identity hash) and an owner from its
    // handler's target (G.OwnerOf): craft / part by sim id, Unity object by instance id, load, session. No reference kept.
    // Births: a postfix on MessageCenter.Subscribe (owner known while the target is still whole) + scans of _subscriptions
    // (subscriptions made before Crucible started, or off the main thread: "adopted").
    // Verdicts (5 s after each load, on the button, optionally every leaks.verdict_s), for each record whose owner has died:
    //   OUTLIVED - the game still holds it and its target is destroyed / gone from the universe (Kaizen's "dead")
    //   LIVE     - the game still holds it and its target still works (the owner model was wrong for this one)
    //   gone     - the game (or Kaizen with life.mode=on) let go of it
    // plus missed - held subscriptions with a dead target whose record's owner is not dead (or no record),
    //      DOUBLE - the same (type, handler, target) held twice right now.
    internal static class Bus
    {
        sealed class Rec
        {
            internal string type, handler, targetType, mod, site;
            internal G.Owner owner;
            internal int load;
            internal bool judged, live;
        }

        struct Key : IEquatable<Key>
        {
            internal readonly IntPtr msg, method; internal readonly int target;
            internal Key(Type m, Delegate d)
            {
                msg = m.TypeHandle.Value; method = Handle(d.Method);
                target = d.Target == null ? 0 : RuntimeHelpers.GetHashCode(d.Target);
            }
            static IntPtr Handle(MethodInfo mi)
            {
                try { return mi.MethodHandle.Value; }                     // a DynamicMethod has no handle
                catch (Exception) { return (IntPtr)RuntimeHelpers.GetHashCode(mi); }
            }
            public bool Equals(Key o) => msg == o.msg && method == o.method && target == o.target;
            public override bool Equals(object o) => o is Key k && Equals(k);
            public override int GetHashCode() => (msg.GetHashCode() * 397 ^ method.GetHashCode()) * 397 ^ target;
        }

        static readonly Dictionary<Key, Rec> recs = new Dictionary<Key, Rec>();
        static int mainThread;
        internal static bool Active;
        internal static int Records => recs.Count;

        internal static void Start()
        {
            mainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            if (!G.BusOk) { Log.Warn(G.Part, "message bus watch NOT running: MessageCenter members missing (see hook check)"); return; }
            Active = true;
            if (G.mcSubscribe != null)
                Patcher.Postfix(G.Part, G.mcSubscribe, typeof(Bus).GetMethod(nameof(SubscribePostfix), BindingFlags.Static | BindingFlags.NonPublic));
            else Log.Warn(G.Part, "MessageCenter.Subscribe not found: births only from scans (owners of short-lived targets may be missed)");
        }

        internal static void Stop() { Active = false; recs.Clear(); }

        // Harmony postfix: never changes anything (no __result write, no ref args)
        static void SubscribePostfix(object __0, object __1)
        {
            if (!Active || System.Threading.Thread.CurrentThread.ManagedThreadId != mainThread) return;
            Safe.Run(G.Part, "bus.subscribe", () =>
            {
                if (__0 is Type t && __1 is Delegate cb) Adopt(t, cb, "Subscribe");
            });
        }

        static void Adopt(Type t, Delegate cb, string site)
        {
            var k = new Key(t, cb);
            int load = Events.LoadNumber;
            if (recs.TryGetValue(k, out var old))
            {
                // subscribed again (it let go and came back, e.g. a long-lived object re-subscribing at each load): born now,
                // as Kaizen's record is (its let-go hooks forget the old one) - keeps Strays' "kept" comparable
                if (site == "Subscribe" && !old.judged) old.load = load;
                return;
            }
            recs[k] = new Rec
            {
                type = t.Name, handler = G.Handler(cb), mod = Mods.Of(cb), site = site, load = load,
                targetType = cb.Target == null ? "static" : cb.Target.GetType().Name, owner = G.OwnerOf(cb.Target, load),
            };
        }

        // Adopt every held subscription that has no record yet (no pruning here: verdicts prune).
        internal static int Scan()
        {
            if (!Active) return 0;
            var subs = G.Subscriptions();
            if (subs == null) return 0;
            int n = 0;
            foreach (DictionaryEntry kv in subs)
            {
                if (!(kv.Key is Type t) || !(kv.Value is IList list)) continue;
                foreach (var h in list)
                {
                    var cb = G.CallbackOf(h);
                    if (cb == null) continue;
                    n++;
                    if (!recs.ContainsKey(new Key(t, cb))) Adopt(t, cb, "adopted by scan");
                }
            }
            return n;
        }

        // ---------------- verdicts

        internal sealed class Result
        {
            internal int held, records, outlived, live, gone, missed, doubled;
            internal readonly List<string[]> rows = new List<string[]>();     // mechanism-less subs.csv rows: owner_kind,mod,type,handler,verdict,count
            internal string line;
        }

        // scratch, cleared after use
        static readonly Dictionary<Key, int> heldCount = new Dictionary<Key, int>();
        static readonly Dictionary<Key, bool> heldDead = new Dictionary<Key, bool>();
        static readonly Dictionary<string, int> group = new Dictionary<string, int>();
        static readonly Dictionary<string, int> vLive = new Dictionary<string, int>(), vDead = new Dictionary<string, int>(), vMissed = new Dictionary<string, int>();
        static readonly List<Key> forget = new List<Key>();
        static readonly HashSet<string> liveIds = new HashSet<string>();

        internal static Result Verdicts(string when)
        {
            var r = new Result();
            if (!Active) { r.line = "bus watch not running"; return r; }
            var subs = G.Subscriptions();
            if (subs == null) { r.line = "no MessageCenter"; return r; }
            try
            {
                Scan();
                bool universe = G.LiveIds(liveIds);
                var ids = universe ? liveIds : null;
                int loadNow = Events.LoadNumber;
                foreach (DictionaryEntry kv in subs)
                {
                    if (!(kv.Key is Type t) || !(kv.Value is IList list)) continue;
                    foreach (var h in list)
                    {
                        var cb = G.CallbackOf(h);
                        if (cb == null) continue;
                        var k = new Key(t, cb);
                        r.held++;
                        heldCount[k] = heldCount.TryGetValue(k, out int c) ? c + 1 : 1;
                        if (c == 0) heldDead[k] = G.Dead(cb.Target, ids);
                    }
                }
                foreach (var kv in recs)
                {
                    var rec = kv.Value;
                    bool held = heldCount.ContainsKey(kv.Key);
                    if (rec.judged)
                    {
                        if (!held) forget.Add(kv.Key);
                        else if (rec.live && heldDead[kv.Key])       // judged LIVE earlier, its target has died since: OUTLIVED now
                        {
                            rec.live = false; r.outlived++; Row(rec, "OUTLIVED"); Count(vDead, rec.targetType + " " + rec.type + " (" + rec.owner.how + ", was LIVE)");
                        }
                        continue;
                    }
                    if (!G.OwnerDead(rec.owner, loadNow, ids)) { if (!held) forget.Add(kv.Key); continue; }
                    rec.judged = true;
                    string what = rec.targetType + " " + rec.type + " (" + rec.owner.how + ")";
                    if (!held) { r.gone++; Row(rec, "gone"); forget.Add(kv.Key); }
                    else if (heldDead[kv.Key]) { r.outlived++; Row(rec, "OUTLIVED"); Count(vDead, what); }
                    else { r.live++; rec.live = true; Row(rec, "LIVE"); Count(vLive, what); }
                }
                foreach (var kv in heldCount)
                {
                    recs.TryGetValue(kv.Key, out var rec);
                    if (kv.Value >= 2) { r.doubled++; if (rec != null) Row(rec, "DOUBLE", kv.Value - 1); }
                    if (!heldDead[kv.Key]) continue;
                    if (rec != null && rec.judged) continue;            // OUTLIVED / LIVE already, now or at an earlier verdict
                    r.missed++;
                    if (rec != null) { Row(rec, "missed"); Count(vMissed, rec.targetType + " " + rec.type + " (owner " + G.Kinds[rec.owner.kind] + ", " + rec.owner.how + ")"); }
                    else Count(vMissed, "(no record)");
                }
                foreach (var k in forget) recs.Remove(k);
                foreach (var kv in group)
                {
                    var p = kv.Key.Split('\u0001');
                    r.rows.Add(new[] { p[0], p[1], p[2], p[3], p[4], kv.Value.ToString() });
                }
                r.records = recs.Count;
                int judged = recs.Values.Count(x => x.judged);
                r.line = $"verdict {when}: held {r.held}, records {r.records}; owner died: OUTLIVED {r.outlived}, LIVE {r.live}, gone {r.gone}" +
                         (r.outlived > 0 ? " [outlived: " + Top(vDead, 10) + "]" : "") +
                         (r.live > 0 ? " [live: " + Top(vLive, 10) + "]" : "") +
                         $"; missed {r.missed}" + (r.missed > 0 ? " [" + Top(vMissed, 10) + "]" : "") +
                         $"; DOUBLE {r.doubled}; owners now: " + OwnersNow() +
                         (judged > 0 ? $"; owner dead but still subscribed {judged}" : "") +
                         (universe ? "" : "; universe not readable: craft / part owners not judged");
                return r;
            }
            finally
            {
                heldCount.Clear(); heldDead.Clear(); group.Clear(); vLive.Clear(); vDead.Clear(); vMissed.Clear(); forget.Clear(); liveIds.Clear();
            }
        }

        static void Row(Rec rec, string verdict, int n = 1)
        {
            string k = G.Kinds[rec.owner.kind] + "\u0001" + rec.mod + "\u0001" + rec.type + "\u0001" + rec.handler + "\u0001" + verdict;
            group[k] = group.TryGetValue(k, out int c) ? c + n : n;
        }

        static string OwnersNow()
        {
            var by = new Dictionary<string, int>();
            foreach (var r in recs.Values) if (!r.judged) Count(by, G.Kinds[r.owner.kind] + (r.owner.how == "part" || r.owner.how == "craft" ? "" : " (" + r.owner.how + ")"));
            return Top(by, 12);
        }

        // Strays: every live record of a plain C# subscriber (owner session, not static): group (message + method), what, load born.
        internal static void ForEachPlain(Action<string, string, int, string> f)
        {
            foreach (var r in recs.Values)
                if (!r.judged && r.owner.kind == G.KSession && r.owner.how == "object")
                    f(r.type + " " + r.handler, r.targetType + " " + r.type, r.load, r.mod);
        }

        internal static void Count(Dictionary<string, int> d, string k) { d[k] = d.TryGetValue(k, out int n) ? n + 1 : 1; }
        internal static string Top(Dictionary<string, int> d, int n) =>
            d.Count == 0 ? "none" : string.Join(", ", d.OrderByDescending(x => x.Value).Take(n).Select(x => x.Key + " x" + x.Value)) + (d.Count > n ? " ..." : "");
    }
}
