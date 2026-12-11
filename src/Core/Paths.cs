using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace Crucible.Core
{
    // Every folder Crucible uses, found at run time (no fixed paths).
    public static class Paths
    {
        public static string Game { get; private set; } = "";      // the game folder (holds KSP2_x64_Data)
        public static string Managed { get; private set; } = "";   // <game>/KSP2_x64_Data/Managed
        public static string Mod { get; private set; } = "";       // <game>/mods/Crucible (where Crucible.dll is)
        public static string Logs => Path.Combine(Mod, "logs");
        public static string Builds => Path.Combine(Mod, "builds");
        public static string Flights => Path.Combine(Mod, "flights");
        public static string Lib => Path.Combine(Mod, "lib");

        static bool resolving;

        internal static void Init()
        {
            Mod = Path.GetDirectoryName(typeof(Paths).Assembly.Location) ?? "";
            Game = Path.GetDirectoryName(Application.dataPath) ?? "";
            Managed = Path.Combine(Application.dataPath, "Managed");
            if (!resolving)
            {
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                resolving = true;
            }
        }

        // Loads lib/<Name>.dll (e.g. Mono.Cecil) when something asks for it.
        static Assembly Resolve(object sender, ResolveEventArgs e)
        {
            try
            {
                string name = new AssemblyName(e.Name).Name;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name == name) return a;
                string file = Path.Combine(Lib, name + ".dll");
                if (File.Exists(file)) return Assembly.LoadFrom(file);
            }
            catch (Exception) { }
            return null;
        }
    }
}
