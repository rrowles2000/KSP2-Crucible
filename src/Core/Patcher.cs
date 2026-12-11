using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Crucible.Core
{
    // Crucible's one Harmony instance ("crucible"). Observe only: prefix / postfix, prefixes must return void (they can't
    // skip the original), no transpilers. Refuses engine-called MonoBehaviour methods (DESIGN rule 9: patching them
    // breaks them - NRE every call). Every patch is recorded for the report.
    public static class Patcher
    {
        public sealed class Record
        {
            public string Part, Kind, Target, Patch, Result;
        }

        public const string Id = "crucible";
        static Harmony harmony;
        static readonly List<Record> records = new List<Record>();
        public static IReadOnlyList<Record> Records => records;

        static readonly HashSet<string> engineCalled = new HashSet<string>
            { "Update", "LateUpdate", "FixedUpdate", "OnGUI", "Awake", "Start", "OnEnable", "OnDisable" };

        internal static void Init()
        {
            harmony = new Harmony(Id);
        }

        public static bool Prefix(string part, MethodBase target, MethodInfo patch) => Patch(part, "prefix", target, patch);
        public static bool Postfix(string part, MethodBase target, MethodInfo patch) => Patch(part, "postfix", target, patch);

        static bool Patch(string part, string kind, MethodBase target, MethodInfo patch)
        {
            var r = new Record
            {
                Part = part, Kind = kind,
                Target = target == null ? "?" : (target.DeclaringType?.FullName ?? "?") + "." + target.Name,
                Patch = patch == null ? "?" : (patch.DeclaringType?.FullName ?? "?") + "." + patch.Name,
            };
            records.Add(r);
            string why = Refuse(kind, target, patch);
            if (why != null)
            {
                r.Result = "refused: " + why;
                Log.Error(part, $"patch {kind} {r.Target} refused: {why}");
                return false;
            }
            try
            {
                var hm = new HarmonyMethod(patch);
                if (kind == "prefix") harmony.Patch(target, prefix: hm);
                else harmony.Patch(target, postfix: hm);
                r.Result = "ok";
                DetourGuard.Soon();
                return true;
            }
            catch (Exception e)
            {
                r.Result = "failed: " + e.Message;
                Log.Error(part, $"patch {kind} {r.Target} failed: {e}");
                return false;
            }
        }

        static string Refuse(string kind, MethodBase target, MethodInfo patch)
        {
            if (harmony == null) return "Patcher not started";
            if (target == null) return "no target (missing binding?)";
            if (patch == null) return "no patch method";
            if (!patch.IsStatic) return "patch method must be static";
            if (kind == "prefix" && patch.ReturnType != typeof(void)) return "prefixes must return void (observe only: never skip the original)";
            if (target.IsAbstract) return "abstract target";
            if (engineCalled.Contains(target.Name) && target.GetParameters().Length == 0 &&
                typeof(MonoBehaviour).IsAssignableFrom(target.DeclaringType))
                return "engine-called MonoBehaviour." + target.Name + " (patch the game method it calls instead)";
            return null;
        }

        // On quit: removes only Crucible's own patches.
        public static void UnpatchAll()
        {
            try { harmony?.UnpatchAll(Id); }
            catch (Exception e) { Log.Warn("Core", "unpatch: " + e.Message); }
        }
    }
}
