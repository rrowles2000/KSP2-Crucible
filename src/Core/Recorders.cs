using System.Collections.Generic;

namespace Crucible.Core
{
    // Every recorder with its cfg switch, shown in the Status tab with an on/off toggle (toggling writes the cfg key).
    public static class Recorders
    {
        public sealed class Info
        {
            public string Name, CfgKey, What, Cost; public bool DefaultOn;
            public bool On => Cfg.Bool(CfgKey, DefaultOn);
        }

        static readonly List<Info> all = new List<Info>();
        public static IReadOnlyList<Info> All => all;

        // what: one line on what it records; cost: e.g. "~0.02 ms/frame" or "pauses ~2 min".
        public static void Register(string name, string cfgKey, bool defaultOn, string what, string cost)
        {
            foreach (var r in all) if (r.Name == name) return;
            Cfg.Add(cfgKey, defaultOn ? "true" : "false", what + " (" + cost + ")");
            all.Add(new Info { Name = name, CfgKey = cfgKey, DefaultOn = defaultOn, What = what, Cost = cost });
        }

        public static bool On(string name)
        {
            foreach (var r in all) if (r.Name == name) return r.On;
            return false;
        }

        public static void Set(string name, bool on)
        {
            foreach (var r in all) if (r.Name == name) Cfg.Set(r.CfgKey, on ? "true" : "false");
        }
    }
}
