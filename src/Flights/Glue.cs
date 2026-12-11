using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Crucible.Core;

namespace Crucible.Flights
{
    // Everything the Flights part takes from Core (and from optional sibling parts, by reflection) is here, in one place.
    internal static class Glue
    {
        internal const string Part = "Flights";

        internal static void Info(string m) { Log.Info(Part, m); }
        internal static void Warn(string m) { Log.Warn(Part, m); }

        // events.csv entry of kind "flight"
        internal static void Event(string detail) { Events.Note("flight", detail); }

        // Looks up a type in any loaded assembly (sibling parts are not referenced at compile time).
        internal static Type FindType(string full)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { var t = asm.GetType(full, false); if (t != null) return t; } catch { }
            }
            return null;
        }

        // Calls Type.Method(args) when it exists; returns false (and the reason) when it does not. The result is in 'result'.
        internal static bool TryCall(string type, string method, object[] args, out object result, out string why)
        {
            result = null; why = null;
            var t = FindType(type);
            if (t == null) { why = type + " is not in this build"; return false; }
            MethodInfo best = null;
            foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (m.Name == method && Fits(m.GetParameters(), args.Length)) { best = m; break; }
            if (best == null) { why = type + "." + method + " with " + args.Length + " arguments not found"; return false; }
            try
            {
                var ps = best.GetParameters(); var conv = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                    conv[i] = i < args.Length ? Convert.ChangeType(args[i], ps[i].ParameterType, System.Globalization.CultureInfo.InvariantCulture) : ps[i].DefaultValue;
                result = best.Invoke(null, conv);
                return true;
            }
            catch (TargetInvocationException e) { why = (e.InnerException ?? e).Message; return false; }
            catch (Exception e) { why = e.Message; return false; }
        }

        // true when the method takes exactly n arguments, or n required ones plus optional ones
        static bool Fits(ParameterInfo[] ps, int n)
        {
            if (ps.Length < n) return false;
            for (int i = n; i < ps.Length; i++) if (!ps[i].IsOptional) return false;
            return true;
        }

        // A static bool property / field of a sibling part (e.g. Census.Busy); null when it has none of these names.
        internal static bool? TryBusy(string type, params string[] names)
        {
            var t = FindType(type);
            if (t == null) return null;
            const BindingFlags b = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var n in names)
            {
                try
                {
                    var p = t.GetProperty(n, b); if (p != null && p.PropertyType == typeof(bool)) return (bool)p.GetValue(null, null);
                    var f = t.GetField(n, b); if (f != null && f.FieldType == typeof(bool)) return (bool)f.GetValue(null);
                }
                catch { }
            }
            return null;
        }
    }
}
