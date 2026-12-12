using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Crucible.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crucible.Leaks
{
    // Every game type and member Leaks reads, resolved once through Core Bindings (name, then shape). No compile-time
    // reference to game code: a renamed member shows as MOVED / MISSING in the hook check and only the check that needs
    // it stops. Read-only, except the census's pause (Census.cs, UniverseModel.SetTimePaused, the game's own call).
    // Holds no game object: everything here is reflection metadata.
    internal static class G
    {
        internal const string Part = "Leaks";

        internal static Type GameManager, GameInstance, MessageCenter, UniverseModel, SimObject, ObjectComponent,
            VesselComponent, PartComponent, PartComponentModule, VesselBehavior, PartBehavior, PartBehaviourModule, InputManager, VesselDeltaV;
        static PropertyInfo gmInstance, gmGame, giMessages, giUniverse, giInput, soGlobalId, soDestroyed, soPart,
            ocSimObject, pcmPart, dvVessel, umIsPaused, idActions;
        static MethodInfo umAllSims, umAllVessels;
        internal static MethodInfo umSetPaused, mcSubscribe;
        internal static FieldInfo mcSubs, imDefs;
        internal static readonly MethodInfo[] Unregister = new MethodInfo[3];     // GameInstance.UnregisterUpdate / Late / Fixed
        internal static readonly string[] ListNames = { "_updateList", "_pendingUpdateAdds", "_lateUpdateList", "_pendingLateUpdateAdds", "_fixedUpdateList", "_pendingFixedUpdateAdds" };
        internal static readonly string[] ListKinds = { "update", "update", "late", "late", "fixed", "fixed" };
        internal static readonly FieldInfo[] UpdateLists = new FieldInfo[6];

        internal static bool BusOk, StraysOk, InputOk, UniverseOk;

        internal static void Bind()
        {
            GameManager = Bindings.Type(Part, "KSP.Game.GameManager", true);
            GameInstance = Bindings.Type(Part, "KSP.Game.GameInstance", true);
            MessageCenter = Bindings.Type(Part, "KSP.Messages.MessageCenter", true);
            UniverseModel = Bindings.Type(Part, "KSP.Sim.impl.UniverseModel", true);
            SimObject = Bindings.Type(Part, "KSP.Sim.impl.SimulationObjectModel", true);
            ObjectComponent = Bindings.Type(Part, "KSP.Sim.impl.ObjectComponent", false);
            VesselComponent = Bindings.Type(Part, "KSP.Sim.impl.VesselComponent", false);
            PartComponent = Bindings.Type(Part, "KSP.Sim.impl.PartComponent", false);
            PartComponentModule = Bindings.Type(Part, "KSP.Sim.impl.PartComponentModule", false);
            VesselBehavior = Bindings.Type(Part, "KSP.Sim.impl.VesselBehavior", false);
            PartBehavior = Bindings.Type(Part, "KSP.Sim.impl.PartBehavior", false);
            PartBehaviourModule = Bindings.Type(Part, "KSP.Sim.Definitions.PartBehaviourModule", false);
            InputManager = Bindings.Type(Part, "KSP.Input.InputManager", false);
            VesselDeltaV = Bindings.Type(Part, "KSP.Sim.DeltaV.VesselDeltaVComponent", false);

            gmInstance = Bindings.Property(Part, GameManager, "Instance", GameManager, true);
            gmGame = Bindings.Property(Part, GameManager, "Game", GameInstance, true);
            giMessages = Bindings.Property(Part, GameInstance, "Messages", MessageCenter, true);
            giUniverse = Bindings.Property(Part, GameInstance, "UniverseModel", UniverseModel, true);
            giInput = Bindings.Property(Part, GameInstance, "InputManager", InputManager, false);
            umAllSims = Bindings.Method(Part, UniverseModel, "GetAllSimObjects", Type.EmptyTypes, null, true);
            umAllVessels = Bindings.Method(Part, UniverseModel, "GetAllVessels", Type.EmptyTypes, null, false);
            umSetPaused = Bindings.Method(Part, UniverseModel, "SetTimePaused", new[] { typeof(bool), typeof(bool) }, null, false);
            umIsPaused = Bindings.Property(Part, UniverseModel, "IsTimePaused", null, false);
            soGlobalId = Bindings.Property(Part, SimObject, "GlobalId", null, true);
            soDestroyed = Bindings.Property(Part, SimObject, "IsDestroyedOrBeingDestroyed", null, false);
            soPart = Bindings.Property(Part, SimObject, "Part", PartComponent, false);
            ocSimObject = Bindings.Property(Part, ObjectComponent, "SimulationObject", SimObject, false);
            pcmPart = Bindings.Property(Part, PartComponentModule, "Part", PartComponent, false);
            dvVessel = Bindings.Property(Part, VesselDeltaV, "Vessel", VesselComponent, false);

            mcSubs = Bindings.Field(Part, MessageCenter, "_subscriptions", null, true);
            mcSubscribe = Bindings.Method(Part, MessageCenter, "Subscribe", null,
                m => m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(Type) && typeof(Delegate).IsAssignableFrom(m.GetParameters()[1].ParameterType), false);
            if (GameInstance != null)
                for (int i = 0; i < ListNames.Length; i++) UpdateLists[i] = Bindings.Field(Part, GameInstance, ListNames[i], null, i % 2 == 0);
            if (GameInstance != null)
            {
                string[] un = { "UnregisterUpdate", "UnregisterLateUpdate", "UnregisterFixedUpdate" };
                for (int i = 0; i < un.Length; i++) Unregister[i] = Bindings.Method(Part, GameInstance, un[i], null, m => m.GetParameters().Length == 1, false);
            }
            imDefs = Bindings.Field(Part, InputManager, "InputDefinitions", null, false);
            var inputDef = Bindings.Type(Part, "KSP.Input.InputDefinition", false);
            idActions = Bindings.Property(Part, inputDef, "Actions", null, false);

            bool game = gmInstance != null && gmGame != null;
            BusOk = game && giMessages != null && mcSubs != null;
            StraysOk = game && UpdateLists[0] != null;
            InputOk = game && giInput != null && imDefs != null && idActions != null;
            UniverseOk = game && giUniverse != null && umAllSims != null && soGlobalId != null;
        }

        static object Get(PropertyInfo p, object o)
        {
            if (p == null || o == null && !(p.GetGetMethod(true)?.IsStatic ?? false)) return null;
            try { return p.GetValue(o, null); } catch (Exception) { return null; }
        }

        // ---------------- reading the game (main thread)

        internal static object Game() => Get(gmGame, Get(gmInstance, null));
        internal static object Center() => Get(giMessages, Game());
        internal static object Universe() => Get(giUniverse, Game());
        static object Input() => Get(giInput, Game());

        internal static bool Paused() => Get(umIsPaused, Universe()) is bool b && b;

        // the game's subscription table: message type -> List<SubscriptionHandle> (structs, read boxed)
        internal static IDictionary Subscriptions()
        {
            var c = Center();
            if (c == null || mcSubs == null) return null;
            try { return mcSubs.GetValue(c) as IDictionary; } catch (Exception) { return null; }
        }

        static PropertyInfo handleCallback; static Type handleType;
        internal static Delegate CallbackOf(object handle)
        {
            if (handle == null) return null;
            var t = handle.GetType();
            if (t != handleType)
            {
                handleType = t; handleCallback = null;
                foreach (var p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (typeof(Delegate).IsAssignableFrom(p.PropertyType) && p.GetIndexParameters().Length == 0) { handleCallback = p; break; }
            }
            return handleCallback?.GetValue(handle, null) as Delegate;
        }

        internal static IList UpdateList(int i)
        {
            var g = Game();
            if (g == null || UpdateLists[i] == null) return null;
            try { return UpdateLists[i].GetValue(g) as IList; } catch (Exception) { return null; }
        }

        // every input action binder: (definition name, action name, binder)
        internal static void ForEachBinder(Action<string, string, object> f)
        {
            if (!InputOk) return;
            var im = Input();
            if (im == null || !(imDefs.GetValue(im) is IDictionary defs)) return;
            foreach (DictionaryEntry d in defs)
            {
                if (!(Get(idActions, d.Value) is IDictionary actions)) continue;
                foreach (DictionaryEntry a in actions) if (a.Value != null) f(d.Key as string, a.Key as string, a.Value);
            }
        }

        // the multicast delegate a binder calls ("_action" on InputActionBinder / InputActionBinder<T>)
        static readonly Dictionary<Type, FieldInfo> actionField = new Dictionary<Type, FieldInfo>();
        internal static Delegate BinderAction(object binder)
        {
            var bt = binder.GetType();
            if (!actionField.TryGetValue(bt, out var f))
            {
                for (var t = bt; t != null && f == null; t = t.BaseType)
                    f = t.GetField("_action", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                actionField[bt] = f;
            }
            return f?.GetValue(binder) as Delegate;
        }

        // every live sim object's id. False if the universe could not be read.
        internal static bool LiveIds(HashSet<string> into)
        {
            if (!UniverseOk) return false;
            var u = Universe();
            if (u == null) return false;
            try
            {
                if (!(umAllSims.Invoke(u, null) is IEnumerable all)) return false;
                foreach (var so in all) { var id = IdOf(so); if (id != null) into.Add(id); }
                return true;
            }
            catch (Exception) { return false; }
        }

        internal static void LiveSims(HashSet<object> into)
        {
            var u = Universe();
            if (u == null || umAllSims == null) return;
            try { if (umAllSims.Invoke(u, null) is IEnumerable all) foreach (var so in all) if (so != null) into.Add(so); } catch (Exception) { }
        }

        // false if the vessel list could not be read
        internal static bool LiveVessels(HashSet<object> into)
        {
            var u = Universe();
            if (u == null || umAllVessels == null) return false;
            try { if (umAllVessels.Invoke(u, null) is IEnumerable all) { foreach (var v in all) if (v != null) into.Add(v); return true; } } catch (Exception) { }
            return false;
        }

        // A sim object's id for the owner model: GlobalId + identity hash. GlobalId alone is NOT enough: reloading the same save
        // makes new sim objects with the same GlobalIds, so an owner by GlobalId never died at a reload (12 Dec fix: Kaizen's
        // registry kills owners at UnloadAll; ours compares this key with the live sim objects).
        internal static string IdOf(object simObject)
        {
            var g = Get(soGlobalId, simObject);
            return g == null ? null : g + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(simObject).ToString("x");
        }
        internal static bool SimDestroyed(object so) => Get(soDestroyed, so) is bool b && b;
        internal static object SimObjectOf(object comp) => Get(ocSimObject, comp);

        // every component template the game keeps in BuiltInObjectComponentDefList's statics (optional binding; main thread)
        static Type defList; static bool defListBound;
        internal static void ComponentTemplates(HashSet<object> into)
        {
            if (!defListBound) { defListBound = true; defList = Bindings.Type(Part, "KSP.Sim.BuiltInObjectComponentDefList", false); }
            if (defList == null || ObjectComponent == null) return;
            foreach (var f in defList.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                object v;
                try { v = f.GetValue(null); } catch (Exception) { continue; }
                if (Is(ObjectComponent, v)) into.Add(v);
                else if (v is IEnumerable e && !(v is string)) foreach (var x in e) if (Is(ObjectComponent, x)) into.Add(x);
            }
        }

        internal static bool Is(Type t, object o) => t != null && o != null && t.IsInstanceOfType(o);

        // the sim object a sim component sits on (a delta-v component: through its vessel - it subscribes before it is added)
        internal static object SimOf(object comp)
        {
            if (comp == null) return null;
            if (Is(PartComponentModule, comp)) return Get(ocSimObject, Get(pcmPart, comp));
            var so = Get(ocSimObject, comp);
            if (so == null && Is(VesselDeltaV, comp)) so = Get(ocSimObject, Get(dvVessel, comp));
            return so;
        }

        // ---------------- the owner model (Kaizen Bus.SubOwnerOf / OwnerOf, without a registry: ids only)

        internal const int KSession = 0, KLoad = 1, KCraft = 2, KPart = 3, KObject = 4;
        internal static readonly string[] Kinds = { "session", "load", "craft", "part", "object" };

        internal struct Owner
        {
            internal int kind;          // index into Kinds
            internal string id;         // craft / part: sim object GlobalId; object: Unity instance id; load: load number; session: ""
            internal string how;        // how it was decided (Kaizen's "how")
        }

        // Whose is a handler: from its target. Unity objects (and part / craft views) own themselves and die when Unity
        // destroys them; sim components belong to their craft / part; a target that is none of these lives with the session.
        internal static Owner OwnerOf(object target, int load)
        {
            if (target == null) return new Owner { kind = KSession, id = "", how = "static" };
            try
            {
                if (target is Component tc)
                {
                    if (tc == null) return Obj(tc, "destroyed object");
                    if (Is(PartBehavior, tc) || Is(PartBehaviourModule, tc)) return Obj(tc, "part view");
                    if (Is(VesselBehavior, tc)) return Obj(tc, "craft view");
                    try
                    {
                        if (PartBehavior != null && tc.GetComponentInParent(PartBehavior, true) != null) return Obj(tc, "part view");
                        if (VesselBehavior != null && tc.GetComponentInParent(VesselBehavior, true) != null) return Obj(tc, "craft view");
                        return Obj(tc, tc.gameObject.scene.name == "DontDestroyOnLoad" ? "kept object" : "scene object");
                    }
                    catch (NullReferenceException)
                    {
                        // still being built (a subscribe in a constructor): no GameObject yet
                        int iid = 0;
                        try { iid = tc.GetInstanceID(); } catch (Exception) { }
                        if (iid != 0) return Obj(tc, "object under construction (own)");
                        return new Owner { kind = KLoad, id = load.ToString(), how = "object under construction" };
                    }
                }
                if (target is Object uo) return Obj(uo, uo == null ? "destroyed object" : "asset");
                if (Is(VesselComponent, target)) return Sim(Get(ocSimObject, target), KCraft, "craft", load);
                if (Is(PartComponent, target)) return Sim(Get(ocSimObject, target), KPart, "part", load);
                if (Is(PartComponentModule, target)) return Sim(SimOf(target), KPart, "part", load);
                if (Is(ObjectComponent, target))
                {
                    var so = SimOf(target);
                    if (so == null) return new Owner { kind = KLoad, id = load.ToString(), how = "sim object not linked" };
                    bool part = Get(soPart, so) != null;
                    return Sim(so, part ? KPart : KCraft, (part ? "part" : "craft") + " (" + target.GetType().Name + ")", load);
                }
            }
            catch (Exception) { }
            return new Owner { kind = KSession, id = "", how = "object" };
        }

        static Owner Obj(Object uo, string how)
        {
            int iid = 0;
            try { iid = uo.GetInstanceID(); } catch (Exception) { }
            return new Owner { kind = KObject, id = iid.ToString(), how = how };
        }

        static Owner Sim(object so, int kind, string how, int load)
        {
            string id = IdOf(so);
            if (id == null) return new Owner { kind = KLoad, id = load.ToString(), how = how + " not linked" };
            return new Owner { kind = kind, id = id, how = how };
        }

        // Unity object id still valid? Prefers Resources.EntityIdIsValid (newer Unity), falls back to InstanceIDIsValid; both by
        // reflection so a Unity change cannot break the build (and no obsolete warning). Unknown = treated as valid (not dead).
        static Func<int, bool> idValid;
        static bool IdValid(int id)
        {
            if (idValid == null) idValid = MakeIdValid();
            return idValid(id);
        }

        static Func<int, bool> MakeIdValid()
        {
            try
            {
                var res = typeof(Resources);
                var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static;
                foreach (var m in res.GetMethods(flags))
                {
                    if (m.Name != "EntityIdIsValid" || m.GetParameters().Length != 1) continue;
                    var pt = m.GetParameters()[0].ParameterType;
                    if (pt == typeof(int)) { var mm = m; return i => (bool)mm.Invoke(null, new object[] { i }); }
                    System.Reflection.MethodInfo conv = null;
                    foreach (var c in pt.GetMethods(flags))
                        if ((c.Name == "op_Implicit" || c.Name == "op_Explicit") && c.ReturnType == pt && c.GetParameters().Length == 1 && c.GetParameters()[0].ParameterType == typeof(int)) { conv = c; break; }
                    if (conv == null)
                        foreach (var c in pt.GetMethods(flags))
                            if (c.Name == "FromULong" && c.GetParameters().Length == 1) { conv = c; break; }
                    if (conv != null)
                    {
                        var mm = m; var cc = conv; bool ul = cc.GetParameters()[0].ParameterType == typeof(ulong);
                        return i => (bool)mm.Invoke(null, new object[] { cc.Invoke(null, new object[] { ul ? (object)(ulong)i : i }) });
                    }
                }
                var old = res.GetMethod("InstanceIDIsValid", flags, null, new[] { typeof(int) }, null);
                if (old != null) return i => (bool)old.Invoke(null, new object[] { i });
            }
            catch (Exception e) { Log.Warn("Leaks", "Unity id validity check not available: " + e.Message); }
            return i => true;
        }

        // Has the owner died? liveIds null = universe not readable: craft / part owners count as alive.
        internal static bool OwnerDead(Owner o, int loadNow, HashSet<string> liveIds)
        {
            switch (o.kind)
            {
                case KCraft: case KPart: return liveIds != null && !liveIds.Contains(o.id);
                case KObject: return int.TryParse(o.id, out int iid) && iid != 0 && !IdValid(iid);
                case KLoad: return int.TryParse(o.id, out int l) && l < loadNow;
                default: return false;
            }
        }

        // Is the target of a handler dead (Kaizen Bus.Dead): a destroyed Unity object, or a sim component whose object is gone.
        internal static bool Dead(object t, HashSet<string> liveIds)
        {
            if (t == null) return false;
            if (t is Object uo) return uo == null;
            if (Is(VesselComponent, t) || Is(PartComponent, t) || Is(PartComponentModule, t) || Is(ObjectComponent, t))
            {
                var so = SimOf(t);
                if (so == null) return !Is(VesselDeltaV, t);       // detached (OnRemoved clears it); a delta-v component may not be added yet
                return SimDestroyed(so) || liveIds != null && !liveIds.Contains(IdOf(so) ?? "");
            }
            return false;           // a plain object: no way to tell, counted as live
        }

        // "Type.Method" of a handler
        internal static string Handler(Delegate d)
        {
            if (d == null) return "?";
            var m = d.Method;
            return (m?.DeclaringType?.Name ?? "?") + "." + (m?.Name ?? "?");
        }
    }
}
