using System;
using System.Collections.Generic;

namespace Crucible.Core
{
    // Runs part code so that a fault never reaches the game. Per site: the first 3 errors are logged with their
    // stack, then every 100th; more than 50 in 10 s switches the part off (Parts.Disable).
    public static class Safe
    {
        class Site { public int total, window; public double windowStart; }
        static readonly Dictionary<string, Site> sites = new Dictionary<string, Site>();
        static readonly Dictionary<string, int> perPart = new Dictionary<string, int>();

        public static void Run(string part, string site, Action a)
        {
            try { a(); }
            catch (Exception e) { Fault(part, site, e); }
        }

        public static T Get<T>(string part, string site, Func<T> f, T def = default)
        {
            try { return f(); }
            catch (Exception e) { Fault(part, site, e); return def; }
        }

        // Errors caught per part so far (Status tab).
        public static Dictionary<string, int> Counts()
        {
            lock (sites) return new Dictionary<string, int>(perPart);
        }

        public static void Fault(string part, string site, Exception e)
        {
            part = part ?? "?";
            bool log, off = false; int total;
            lock (sites)
            {
                string key = part + "/" + site;
                if (!sites.TryGetValue(key, out var s)) sites[key] = s = new Site();
                double now = Clock.Now;
                if (now - s.windowStart > 10) { s.windowStart = now; s.window = 0; }
                s.total++; s.window++;
                total = s.total;
                log = s.total <= 3 || s.total % 100 == 0;
                if (s.window == 51) off = true;
                perPart.TryGetValue(part, out int n); perPart[part] = n + 1;
            }
            if (log) Log.Error(part, $"{site}: error #{total}: {e}");
            if (off) Parts.Disable(part, $"{site}: more than 50 errors in 10 s");
        }
    }

    // Real time in seconds, safe from any thread.
    public static class Clock
    {
        static readonly double tick = 1.0 / System.Diagnostics.Stopwatch.Frequency;
        public static double Now => System.Diagnostics.Stopwatch.GetTimestamp() * tick;
    }
}

// Unity 6000.6: Object.GetInstanceID() is gone; EntityId stands in. Implicit EntityId -> int (round-trips through Resources.EntityIdIsValid).
internal static class EntityIdExt
{
        static System.Reflection.MethodInfo conv;
    // The int cast is [Obsolete(error)]: call op_Implicit by reflection; falls back to GetHashCode.
    internal static int ToInt(this UnityEngine.EntityId e)
    {
        if (conv == null)
            foreach (var m in typeof(UnityEngine.EntityId).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                if (m.Name == "op_Implicit" && m.ReturnType == typeof(int)) { conv = m; break; }
        if (conv != null) return (int)conv.Invoke(null, new object[] { e });
        return e.GetHashCode();
    }
}
