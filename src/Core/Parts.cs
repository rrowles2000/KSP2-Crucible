using System;
using System.Collections.Generic;
using System.Reflection;

namespace Crucible.Core
{
    // A part: a plain class with a public parameterless constructor, found by reflection (so PARTS= subsets just work).
    public interface IPart { string Name { get; } void Start(); void Stop(); }
    public interface IUpdate { void Tick(); }
    public interface ILateUpdate { void LateTick(); }
    public interface IFixed { void FixedTick(); }
    public interface IGui { void Gui(); }

    public static class Parts
    {
        public sealed class Info
        {
            public IPart Part;
            public string Name;
            public bool On = true;
            public string OffReason = "";
        }

        static readonly List<Info> all = new List<Info>();
        public static IReadOnlyList<Info> All => all;

        public static bool IsOn(string name)
        {
            foreach (var p in all) if (p.Name == name) return p.On;
            return false;
        }

        // Switches a part off (calls its Stop) and says so. Core itself is never switched off, only logged.
        public static void Disable(string name, string reason)
        {
            if (name == "Core") { Log.Error("Core", "would switch off: " + reason); return; }
            foreach (var p in all)
            {
                if (p.Name != name || !p.On) continue;
                p.On = false; p.OffReason = reason;
                try { p.Part.Stop(); } catch (Exception e) { Log.Error(name, "Stop: " + e); }
                Log.Error(name, "switched off: " + reason);
                Events.Note("part_off", name + ": " + reason);
                Ui.Toast("Crucible: " + name + " switched off (" + reason + ")", 8);
            }
        }

        // The part a delegate belongs to: Crucible.<Part>.* namespace -> <Part>, else "Core".
        public static string PartOf(Delegate d)
        {
            var t = d?.Method?.DeclaringType;
            string ns = t?.Namespace ?? "";
            if (ns.StartsWith("Crucible."))
            {
                string rest = ns.Substring(9);
                int dot = rest.IndexOf('.');
                return dot > 0 ? rest.Substring(0, dot) : rest;
            }
            return "Core";
        }

        internal static void StartAll()
        {
            Type[] types;
            try { types = typeof(Parts).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, t => t != null); }
            var found = new List<IPart>();
            foreach (var t in types)
            {
                if (t.IsAbstract || t.IsInterface || !typeof(IPart).IsAssignableFrom(t)) continue;
                if (t.GetConstructor(Type.EmptyTypes) == null) { Log.Warn("Core", t.FullName + " has no parameterless constructor"); continue; }
                var p = Safe.Get("Core", "part.new " + t.Name, () => (IPart)Activator.CreateInstance(t));
                if (p != null) found.Add(p);
            }
            found.Sort((a, b) => string.CompareOrdinal(Safe.Get("Core", "part.name", () => a.Name, ""), Safe.Get("Core", "part.name", () => b.Name, "")));
            foreach (var p in found)
            {
                string name = Safe.Get("Core", "part.name", () => p.Name, p.GetType().Name);
                var info = new Info { Part = p, Name = name };
                all.Add(info);
                try { p.Start(); Log.Info("Core", "part started: " + name); }
                catch (Exception e)
                {
                    info.On = false; info.OffReason = "Start failed: " + e.Message;
                    Log.Error(name, "Start failed: " + e);
                }
            }
            Log.Info("Core", all.Count + " parts: " + string.Join(", ", all.ConvertAll(i => i.Name + (i.On ? "" : " (off)"))));
        }

        internal static void StopAll()
        {
            foreach (var p in all)
                if (p.On) { var q = p.Part; Safe.Run(p.Name, "stop", q.Stop); }
        }

        internal static void Tick()
        {
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.On && p.Part is IUpdate u) try { u.Tick(); } catch (Exception e) { Safe.Fault(p.Name, "tick", e); }   // no delegate per frame
            }
        }

        internal static void LateTick()
        {
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.On && p.Part is ILateUpdate u) try { u.LateTick(); } catch (Exception e) { Safe.Fault(p.Name, "late", e); }   // no delegate per frame
            }
        }

        internal static void FixedTick()
        {
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.On && p.Part is IFixed u) try { u.FixedTick(); } catch (Exception e) { Safe.Fault(p.Name, "fixed", e); }   // no delegate per frame
            }
        }

        internal static void Gui()
        {
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.On && p.Part is IGui u) try { u.Gui(); } catch (Exception e) { Safe.Fault(p.Name, "gui", e); }   // no delegate per frame
            }
        }
    }
}
