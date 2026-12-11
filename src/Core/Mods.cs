using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Crucible.Core
{
    // Which mod a type / method / delegate / stack belongs to: an assembly under <game>/mods/<X>/ (or BepInEx/plugins/<X>)
    // -> X; Assembly-CSharp, Unity*, System*, mscorlib -> "game"; Redux* / SpaceWarp* -> "Redux"; Crucible -> "Crucible";
    // else the assembly name. Cached per assembly. Safe from any thread.
    public static class Mods
    {
        static readonly Dictionary<Assembly, string> byAsm = new Dictionary<Assembly, string>();
        static readonly Dictionary<string, string> byTypeName = new Dictionary<string, string>();

        public static string Of(Type t) => t == null ? "unknown" : Of(t.Assembly);
        public static string Of(MethodBase m) => m == null ? "unknown" : Of(m.DeclaringType);
        public static string Of(Delegate d) => d == null ? "unknown" : d.Target != null ? Of(d.Target.GetType()) : Of(d.Method);
        public static string Of(object o) => o switch
        {
            null => "unknown",
            Delegate d => Of(d),
            Type t => Of(t),
            MethodBase m => Of(m),
            Assembly a => Of(a),
            _ => Of(o.GetType()),
        };

        public static string Of(Assembly a)
        {
            if (a == null) return "unknown";
            lock (byAsm)
            {
                if (byAsm.TryGetValue(a, out string s)) return s;
                s = Name(a);
                byAsm[a] = s;
                return s;
            }
        }

        static string Name(Assembly a)
        {
            string n = a.GetName().Name ?? "";
            if (n == "Crucible") return "Crucible";
            string loc = "";
            try { if (!a.IsDynamic) loc = a.Location ?? ""; } catch (Exception) { }
            if (loc != "")
            {
                string full = Path.GetFullPath(loc).Replace('\\', '/');
                foreach (string root in new[] { "/mods/", "/BepInEx/plugins/" })
                {
                    string g = Path.GetFullPath(Paths.Game).Replace('\\', '/').TrimEnd('/') + root;
                    if (!full.StartsWith(g, StringComparison.OrdinalIgnoreCase)) continue;
                    string rest = full.Substring(g.Length);
                    int slash = rest.IndexOf('/');
                    if (slash > 0) return rest.Substring(0, slash);
                }
            }
            if (n == "Assembly-CSharp" || n == "Assembly-CSharp-firstpass" || n == "mscorlib" || n == "netstandard" ||
                n.StartsWith("Unity") || n.StartsWith("System") || n.StartsWith("Mono.")) return "game";
            if (n.StartsWith("Redux") || n.StartsWith("SpaceWarp") || n == "0Harmony") return "Redux";
            return n;
        }

        // The mod responsible for an exception stack: the first frame that belongs to a mod (not game / Redux),
        // else the first frame's owner ("game" / "Redux"), else "unknown".
        public static string FromStack(string stack)
        {
            if (string.IsNullOrEmpty(stack)) return "unknown";
            string first = null;
            foreach (string raw in stack.Split('\n'))
            {
                string type = TypeOfFrame(raw);
                if (type == null) continue;
                string mod = OfTypeName(type);
                if (mod == null) continue;
                if (mod != "game" && mod != "Redux") return mod;
                if (first == null) first = mod;
            }
            return first ?? "unknown";
        }

        // "Ns.Type.Method (args) (at ...)" / "  at Ns.Type.Method () [0x0] in ..." / "DMD<Ns.Type::Method> (...)" -> "Ns.Type"
        public static string TypeOfFrame(string line)
        {
            string s = line.Trim();
            if (s.StartsWith("at ")) s = s.Substring(3);
            if (s.StartsWith("(wrapper"))
            {
                int close = s.IndexOf(") ");
                if (close < 0) return null;
                s = s.Substring(close + 2);
            }
            int dmd = s.IndexOf("DMD<");
            if (dmd >= 0)
            {
                int cc = s.IndexOf("::", dmd);
                return cc > dmd ? s.Substring(dmd + 4, cc - dmd - 4) : null;
            }
            int paren = s.IndexOf(" (");
            if (paren < 0) paren = s.IndexOf('(');
            if (paren <= 0) return null;
            s = s.Substring(0, paren).Trim();
            int colon = s.IndexOf(':');
            if (colon > 0) return s.Substring(0, colon).Replace('/', '+');     // Unity's "Ns.Type:Method" form
            int gen = s.IndexOf('[');
            if (gen > 0) s = s.Substring(0, gen) + (s.LastIndexOf(']') is int e && e > gen ? s.Substring(e + 1) : "");
            if (s.EndsWith("..ctor") || s.EndsWith("..cctor")) s = s.Substring(0, s.LastIndexOf(".."));
            else
            {
                int dot = s.LastIndexOf('.');
                if (dot <= 0) return null;
                s = s.Substring(0, dot);
            }
            return s.Replace('/', '+');
        }

        static string OfTypeName(string name)
        {
            lock (byTypeName)
                if (byTypeName.TryGetValue(name, out string m)) return m;
            string r = null;
            try
            {
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.IsDynamic) continue;
                    if (a.GetType(name, false) != null) { r = Of(a); break; }
                }
            }
            catch (Exception) { }
            lock (byTypeName) { if (byTypeName.Count < 20000) byTypeName[name] = r; }
            return r;
        }
    }
}
