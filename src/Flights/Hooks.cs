using System;
using System.Collections.Generic;
using System.Reflection;
using Crucible.Core;

namespace Crucible.Flights
{
    // The game types / members the Flights part calls directly (GameView.cs, FlightRunner.cs, SaveGuard.cs), registered with
    // Core Bindings (part "Flights") so they show in bindings.csv and the hook check. The direct calls stay (they are the
    // compiled references), but a command whose hooks are missing is skipped with a clear note instead of throwing.
    internal static class Hooks
    {
        const string P = "Flights";
        static bool done;
        static readonly Dictionary<string, List<string>> missing = new Dictionary<string, List<string>>();

        // command -> hook groups it needs
        static readonly Dictionary<string, string[]> needs = new Dictionary<string, string[]>
        {
            { "menu", new[] { "core" } }, { "until", new[] { "core", "vars" } }, { "expect", new[] { "core", "vars" } }, { "usleep", new[] { "core" } },
            { "load", new[] { "core", "load" } }, { "warp", new[] { "core", "warp" } }, { "pause", new[] { "core", "pause" } },
            { "sas", new[] { "core", "sas" } }, { "stage", new[] { "core", "stage" } }, { "switch", new[] { "core", "switch" } },
            { "revert", new[] { "core", "revert" } }, { "scene", new[] { "core", "scene" } }, { "map", new[] { "core", "map" } },
        };

        // null = go ahead; else the reason the command is skipped.
        internal static string Check(string cmd)
        {
            Register();
            if (!needs.TryGetValue(cmd ?? "", out var groups)) return null;
            foreach (var g in groups)
                if (missing.TryGetValue(g, out var list) && list.Count > 0)
                    return "hook missing for '" + cmd + "' (" + string.Join(", ", list.GetRange(0, Math.Min(3, list.Count))) + (list.Count > 3 ? ", ..." : "") + "): this game build differs from the one Crucible knows";
            return null;
        }

        static void Need(string group, object found, string what)
        {
            if (found != null) return;
            if (!missing.TryGetValue(group, out var l)) missing[group] = l = new List<string>();
            l.Add(what);
        }

        static Type T(string group, string full)
        {
            var t = Bindings.Type(P, full, false);
            Need(group, t, full);
            return t;
        }

        // A property, field or method by name (whichever the type has), registered under the group.
        static void M(string group, Type t, params string[] names)
        {
            foreach (var n in names)
            {
                object r = null;
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                if (t != null)
                {
                    PropertyInfo p = null; FieldInfo f = null; bool method = false;
                    try
                    {
                        for (var x = t; x != null && x != typeof(object); x = x.BaseType)
                        {
                            if (p == null) p = x.GetProperty(n, F | BindingFlags.DeclaredOnly);
                            if (f == null) f = x.GetField(n, F | BindingFlags.DeclaredOnly);
                            if (!method) foreach (var mm in x.GetMethods(F | BindingFlags.DeclaredOnly)) if (mm.Name == n) { method = true; break; }
                        }
                    }
                    catch (Exception) { }
                    if (p != null) r = Bindings.Property(P, t, n, null, false);
                    else if (f != null) r = Bindings.Field(P, t, n, null, false);
                    else if (method) r = Bindings.Method(P, t, n, null, null, false);
                }
                if (r == null && (t == null || r == null)) r = t == null ? null : Bindings.Property(P, t, n, null, false);   // logs MISSING
                Need(group, r, (t == null ? "?" : t.Name) + "." + n);
            }
        }

        internal static void Register()
        {
            if (done) return;
            done = true;
            Safe.Run(P, "hooks", () =>
            {
                var gm = T("core", "KSP.Game.GameManager");
                var gi = T("core", "KSP.Game.GameInstance");
                var gsm = T("core", "KSP.Game.GameStateMachine");
                var ves = T("core", "KSP.Sim.impl.VesselComponent");
                var uni = T("core", "KSP.Sim.impl.UniverseModel");
                var vc = T("core", "KSP.Sim.impl.ViewController");
                T("core", "KSP.Game.GameState");
                M("core", gm, "Instance", "Game");
                M("core", gi, "GlobalGameState", "ViewController", "UniverseModel");
                M("core", gsm, "GetGameState");
                M("core", vc, "TryGetActiveSimVessel");
                M("core", uni, "UniverseTime");

                // until / expect variables (GameView.cs)
                M("vars", ves, "AltitudeFromSeaLevel", "AltitudeFromTerrain", "SrfSpeedMagnitude", "VerticalSrfSpeed", "OrbitalSpeed", "MachNumber",
                    "DynamicPressure_kPa", "Pitch_HorizonRelative", "Heading", "Roll_HorizonRelative", "AngularVelocity", "flightCtrlState",
                    "totalMass", "SimulationObject", "Orbit", "VesselDeltaV", "Situation", "Name");
                M("vars", uni, "GetAllVessels");
                M("vars", gi, "ResourceDefinitionDatabase");

                var tw = T("warp", "KSP.Sim.impl.TimeWarp");
                M("warp", vc, "TimeWarp"); M("warp", tw, "SetRateIndex", "CurrentRateIndex");
                M("pause", uni, "SetTimePaused");
                T("sas", "KSP.Sim.AutopilotMode");
                M("sas", ves, "SetAutopilotEnableDisable", "SetAutopilotMode");
                M("stage", ves, "ActivateNextStage");
                M("switch", vc, "SetActiveVehicle"); M("switch", uni, "GetAllVessels");

                var slm = T("load", "KSP.Game.SaveLoadManager");
                var sm = T("load", "KSP.Game.SessionManager");
                M("load", gi, "ResetUniverse", "SaveLoadManager", "SessionManager");
                M("load", slm, "LoadGameFromFile");
                M("load", sm, "SetActiveCampaignName");

                var ui = T("scene", "KSP.Game.UIManager");
                var esc = T("scene", "KSP.Game.GlobalEscapeMenu");
                M("scene", gi, "UI"); M("scene", ui, "EscapeMenu");
                M("scene", esc, "TransitionToKSC", "VehicleAssemblyBuilding", "TransitionToResearchDevelopment", "TrackingStation", "TransitionToMissionControl", "TransitionToTrainingCenter");
                M("map", gi, "UI"); M("map", ui, "LoadMap", "TransitionAwayFromMapState");

                var mc = T("revert", "KSP.Messages.MessageCenter");
                var rm = T("revert", "KSP.Messages.RevertToLaunchMessage");
                M("revert", gi, "Messages"); M("revert", mc, "CreateMessage", "Publish"); M("revert", rm, "vesselID");

                // SaveGuard (a flight does not start without these; see SaveGuard.Begin)
                foreach (var n in new[] { "PrivateSaveGameToFile", "PrivateSaveSpecificPlayerToFileOrMemory", "PrivateDeleteSaveFile", "PrivateDeleteDirectory" }) M("saveguard", slm, n);
                var tk = T("saveguard", "KSP.Game.LoadOrSaveCampaignTicket");
                M("saveguard", tk, "LoadOrSaveCampaignOperation", "TriggerFailure");
                T("saveguard", "KSP.Game.LoadOrSaveCampaignOperation");
                T("saveguard", "KSP.Game.LoadOrSaveCampaignFailureCode");

                int n2 = 0; foreach (var l in missing.Values) n2 += l.Count;
                if (n2 > 0) Log.Warn(P, n2 + " game hooks missing: commands that need them will be skipped (see bindings.csv)");
            });
        }

        // true when SaveGuard's hooks are all there (SaveGuard.Begin also checks when it patches).
        internal static bool SaveGuardOk => !missing.ContainsKey("saveguard") || missing["saveguard"].Count == 0;
    }
}
