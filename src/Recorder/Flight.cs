using System;
using System.Reflection;
using Crucible.Core;

namespace Crucible.Recorder
{
    // Optional flight-state columns (body, alt_m, srf_speed, parts, warp). Every game member is reached through Core Bindings,
    // all optional: a missing one leaves its column empty, nothing else changes. Game objects are only ever locals here.
    internal static class Flight
    {
        static bool bound;
        static Type tGm;
        static MemberInfo gmInstance, gameOf, viewOf, warpOf;
        static MethodInfo tryActive;
        static PropertyInfo rate;

        static void Bind()
        {
            bound = true;
            tGm = Bindings.Type("Recorder", "KSP.Game.GameManager", false);
            if (tGm == null) return;
            gmInstance = (MemberInfo)Bindings.Property("Recorder", tGm, "Instance", null, false) ?? Bindings.Field("Recorder", tGm, "Instance", null, false);
            gameOf = Bindings.Property("Recorder", tGm, "Game", null, false);
            var tGame = gameOf != null ? ((PropertyInfo)gameOf).PropertyType : null;
            viewOf = tGame != null ? Bindings.Property("Recorder", tGame, "ViewController", null, false) : null;
            var tView = viewOf != null ? ((PropertyInfo)viewOf).PropertyType : null;
            if (tView != null)
            {
                tryActive = Bindings.Method("Recorder", tView, "TryGetActiveSimVessel", null, null, false);
                warpOf = Bindings.Property("Recorder", tView, "TimeWarp", null, false);
            }
            var tWarp = warpOf != null ? ((PropertyInfo)warpOf).PropertyType : null;
            if (tWarp != null) rate = Bindings.Property("Recorder", tWarp, "CurrentRateIndex", null, false);
            // the vessel's members, registered now (not at the first vessel) so they show in bindings.csv / the hook check
            var tVes = Bindings.Type("Recorder", "KSP.Sim.impl.VesselComponent", false);
            if (tVes != null) cache = Make(tVes);
        }

        static object Get(MemberInfo m, object o)
        {
            if (o == null || m == null) return null;
            return m is PropertyInfo p ? p.GetValue(o, null) : ((FieldInfo)m).GetValue(o);
        }

        static object Game()
        {
            if (!bound) Bind();
            object inst = gmInstance is PropertyInfo ip ? ip.GetValue(null, null) : (gmInstance as FieldInfo)?.GetValue(null);
            return Get(gameOf, inst);
        }

        static object Vessel(object game)
        {
            var view = Get(viewOf, game);
            if (view == null || tryActive == null) return null;
            // TryGetActiveSimVessel(out VesselComponent, bool requireValidInSim = true): reflection needs every argument
            var ps = tryActive.GetParameters();
            var args = new object[ps.Length];
            for (int i = 1; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
            return (bool)tryActive.Invoke(view, args) ? args[0] : null;
        }

        static string Fmt(object v, string f)
        {
            if (v == null) return "";
            if (v is double d) return double.IsNaN(d) || double.IsInfinity(d) ? "" : d.ToString(f, System.Globalization.CultureInfo.InvariantCulture);
            if (v is float s) return s.ToString(f, System.Globalization.CultureInfo.InvariantCulture);
            return v.ToString();
        }

        sealed class Props { public Type type; public PropertyInfo alt, srfVel, body; }
        static Props cache;

        static Props For(Type t)
        {
            if (cache != null && cache.type == t) return cache;
            // a subclass of the registered type: the same members, found on the subclass
            return cache = Make(t);
        }

        static Props Make(Type t)
        {
            var p = new Props { type = t };
            p.alt = Bindings.Property("Recorder", t, "AltitudeFromSeaLevel", typeof(double), false);
            p.srfVel = Bindings.Property("Recorder", t, "SurfaceVelocity", null, false);
            p.body = Bindings.Property("Recorder", t, "mainBody", null, false);
            return p;
        }

        // warp rate index, "" when unknown.
        public static string Warp()
        {
            try
            {
                var game = Game();
                var w = Get(warpOf, Get(viewOf, game));
                return w == null || rate == null ? "" : rate.GetValue(w, null).ToString();
            }
            catch { return ""; }
        }

        // alt_m, srf_speed of the active vessel ("" if none / unknown).
        public static void Read(out string altM, out string srfSpeed, out string body)
        {
            altM = srfSpeed = body = "";
            try
            {
                var v = Vessel(Game());
                if (v == null) return;
                var p = For(v.GetType());
                if (p.alt != null) altM = Fmt(p.alt.GetValue(v, null), "0");
                if (p.srfVel != null)
                {
                    var vel = p.srfVel.GetValue(v, null);
                    var mag = vel?.GetType().GetProperty("magnitude");
                    if (mag != null) srfSpeed = Fmt(mag.GetValue(vel, null), "0.0");
                }
                if (p.body != null)
                {
                    var b = p.body.GetValue(v, null);
                    var n = b?.GetType().GetProperty("Name");
                    if (n != null) body = n.GetValue(b, null) as string ?? "";
                }
            }
            catch { }
        }
    }
}
