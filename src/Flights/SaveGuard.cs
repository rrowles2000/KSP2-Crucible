using System;
using System.Reflection;
using Crucible.Core;
using KSP.Game;

namespace Crucible.Flights
{
    // While a flight runs, NOTHING is written to or deleted from the Saves folder. This is the one place Crucible stops a
    // game method (DESIGN hard rule 1b). The four methods are patched once, the first time a flight starts; the prefix lets
    // everything through unless Active is true, so outside a flight it does nothing at all. Active is set when a flight
    // starts and cleared by FlightRunner.End (flight finished, stopped, failed, scene error, part switched off, quit).
    // If any of the four methods cannot be patched, no flight starts ("flights need save protection").
    internal static class SaveGuard
    {
        internal static volatile bool Active;
        internal static int Blocked;
        static bool patched;
        // Own Harmony id: Core's Patcher refuses prefixes that can skip the original, and this one must (DESIGN hard rule 1b).
        static readonly HarmonyLib.Harmony harmony = new HarmonyLib.Harmony("crucible.saveguard");
        static readonly string[] Names = { "PrivateSaveGameToFile", "PrivateSaveSpecificPlayerToFileOrMemory", "PrivateDeleteSaveFile", "PrivateDeleteDirectory" };

        /// <summary>True when saving is now blocked (all four ways patched).</summary>
        internal static bool Begin(out string why)
        {
            why = null;
            Hooks.Register();
            if (!Hooks.SaveGuardOk) { why = "save-protection hooks missing (see bindings.csv, part Flights)"; return false; }
            try
            {
                if (!patched)
                {
                    var stop = typeof(SaveGuard).GetMethod(nameof(Stop), BindingFlags.Static | BindingFlags.NonPublic);
                    foreach (var n in Names)
                    {
                        var m = typeof(SaveLoadManager).GetMethod(n, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        if (m == null) { why = "save method " + n + " not found (game changed?)"; return false; }
                        if (!Patch(m, stop)) { why = "cannot patch " + n; return false; }
                    }
                    patched = true;
                }
                Blocked = 0; Active = true;
                return true;
            }
            catch (Exception e) { why = e.Message; Log.Error(Glue.Part, "SaveGuard: " + e); return false; }
        }

        internal static void End() { Active = false; }

        static bool Patch(MethodBase target, MethodInfo prefix)
        {
            try { harmony.Patch(target, prefix: new HarmonyLib.HarmonyMethod(prefix)); DetourGuard.Soon(); return true; }
            catch (Exception e) { Log.Error(Glue.Part, "SaveGuard patch " + target.Name + ": " + e.Message); return false; }
        }

        // Harmony prefix: parameter names must match the game's.
        static bool Stop(LoadOrSaveCampaignTicket loadOrSaveCampaignTicket, ref bool __result)
        {
            if (!Active) return true;
            var t = loadOrSaveCampaignTicket;
            if (t != null && t.LoadOrSaveCampaignOperation == LoadOrSaveCampaignOperation.Save_SaveSpecificPlayerToMemory) return true;
            Blocked++; __result = false;
            string what = t == null ? "?" : t.LoadOrSaveCampaignOperation.ToString();
            Log.Info(Glue.Part, "blocked " + what + " (a flight is running)");
            Glue.Event("blocked save: " + what);
            try { t?.TriggerFailure(LoadOrSaveCampaignFailureCode.Error_SaveFileIsReadOnly); } catch (Exception e) { Log.Warn(Glue.Part, e.Message); }
            return false;
        }
    }
}
