using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Crucible.Core
{
    // Every game member Crucible uses is reached through here, so a new game build can't break it silently.
    // Resolution: exact name (+ parameter types) -> else the single member matching the shape (field type / signature)
    // -> else missing. OK / MOVED (found by shape, new name logged) / MISSING. Every binding is a row in bindings.csv.
    public static class Bindings
    {
        public enum State { OK, MOVED, MISSING }

        public sealed class Entry
        {
            public string Part, Kind, Name, FoundAs; public State Status; public bool Required;
        }

        public const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                        BindingFlags.Static | BindingFlags.DeclaredOnly;

        static readonly List<Entry> entries = new List<Entry>();
        static readonly List<Entry> unwritten = new List<Entry>();
        static CsvLog csv;
        static Assembly game;

        public static IReadOnlyList<Entry> Entries => entries;

        public static Type Type(string part, string name, bool required = true)
        {
            Type t = null, moved = null;
            Safe.Run(part, "bind.type", () =>
            {
                var asms = Assemblies();
                foreach (var a in asms) { t = a.GetType(name, false); if (t != null) return; }
                // moved to another namespace: the single type with the same simple name in Assembly-CSharp
                string simple = name.Substring(name.LastIndexOf('.') + 1);
                var g = GameAssembly();
                if (g == null) return;
                var hits = SafeTypes(g).Where(x => x.Name == simple).Take(2).ToList();
                if (hits.Count == 1) moved = hits[0];
            });
            Add(part, "type", name, t != null ? State.OK : moved != null ? State.MOVED : State.MISSING,
                t != null ? "" : moved?.FullName ?? "", required);
            return t ?? moved;
        }

        public static FieldInfo Field(string part, Type type, string name, Type shape = null, bool required = true)
        {
            FieldInfo f = null; State s = State.MISSING;
            if (type != null)
                Safe.Run(part, "bind.field", () =>
                {
                    var fields = Members(type, t => t.GetFields(All));
                    f = fields.FirstOrDefault(x => x.Name == name);
                    if (f != null) { s = State.OK; return; }
                    if (shape == null) return;
                    var hits = fields.Where(x => x.FieldType == shape).Take(2).ToList();
                    if (hits.Count == 1) { f = hits[0]; s = State.MOVED; }
                });
            Add(part, "field", Name(type) + "." + name, s, s == State.MOVED ? f.Name : "", required);
            return f;
        }

        public static PropertyInfo Property(string part, Type type, string name, Type shape = null, bool required = true)
        {
            PropertyInfo p = null; State s = State.MISSING;
            if (type != null)
                Safe.Run(part, "bind.property", () =>
                {
                    var props = Members(type, t => t.GetProperties(All));
                    p = props.FirstOrDefault(x => x.Name == name && x.GetIndexParameters().Length == 0);
                    if (p != null) { s = State.OK; return; }
                    if (shape == null) return;
                    var hits = props.Where(x => x.PropertyType == shape && x.GetIndexParameters().Length == 0).Take(2).ToList();
                    if (hits.Count == 1) { p = hits[0]; s = State.MOVED; }
                });
            Add(part, "property", Name(type) + "." + name, s, s == State.MOVED ? p.Name : "", required);
            return p;
        }

        public static MethodInfo Method(string part, Type type, string name, Type[] paramTypes = null,
                                        Func<MethodInfo, bool> shape = null, bool required = true)
        {
            MethodInfo m = null; State s = State.MISSING;
            if (type != null)
                Safe.Run(part, "bind.method", () =>
                {
                    var methods = Members(type, t => t.GetMethods(All));
                    var named = methods.Where(x => x.Name == name && (paramTypes == null || SameParams(x, paramTypes))).ToList();
                    if (named.Count > 1 && shape != null) named = named.Where(shape).ToList();
                    if (named.Count >= 1) { m = named[0]; s = State.OK; return; }
                    if (shape == null) return;
                    var hits = methods.Where(x => (paramTypes == null || SameParams(x, paramTypes)) && shape(x)).Take(2).ToList();
                    if (hits.Count == 1) { m = hits[0]; s = State.MOVED; }
                });
            string sig = paramTypes == null ? "" : "(" + string.Join(",", paramTypes.Select(t => t?.Name ?? "?")) + ")";
            Add(part, "method", Name(type) + "." + name + sig, s, s == State.MOVED ? m.Name : "", required);
            return m;
        }

        // True when every required binding of the part was found (OK or MOVED).
        public static bool Ok(string part)
        {
            lock (entries) return entries.All(e => e.Part != part || !e.Required || e.Status != State.MISSING);
        }

        // One line per binding, problems first (UI hook check).
        public static List<string> Report()
        {
            lock (entries)
                return entries.OrderBy(e => e.Status == State.OK ? 1 : 0).ThenBy(e => e.Part)
                    .Select(e => $"{e.Status,-7} {e.Part}: {e.Kind} {e.Name}" + (e.FoundAs != "" ? " -> " + e.FoundAs : "") +
                                 (e.Status == State.MISSING && !e.Required ? " (optional)" : ""))
                    .ToList();
        }

        public static int Count(State s) { lock (entries) return entries.Count(e => e.Status == s); }

        // Called by the host: writes rows made before the session folder existed.
        internal static void Tick()
        {
            if (unwritten.Count == 0 || !Session.Ready) return;
            if (csv == null) csv = Session.Csv("bindings", "part,kind,name,status,found_as");
            lock (entries)
            {
                foreach (var e in unwritten) csv.Row(e.Part, e.Kind, e.Name, e.Status.ToString(), e.FoundAs);
                unwritten.Clear();
            }
        }

        static void Add(string part, string kind, string name, State s, string foundAs, bool required)
        {
            var e = new Entry { Part = part, Kind = kind, Name = name, Status = s, FoundAs = foundAs ?? "", Required = required };
            lock (entries) { entries.Add(e); unwritten.Add(e); }
            if (s == State.MOVED) Log.Warn(part, $"binding {kind} {name} MOVED: found as {foundAs}");
            else if (s == State.MISSING) Log.Warn(part, $"binding {kind} {name} MISSING" + (required ? "" : " (optional)"));
            Tick();
        }

        static string Name(Type t) => t == null ? "?" : t.FullName;

        static bool SameParams(MethodInfo m, Type[] want)
        {
            var p = m.GetParameters();
            if (p.Length != want.Length) return false;
            for (int i = 0; i < p.Length; i++) if (want[i] != null && p[i].ParameterType != want[i]) return false;
            return true;
        }

        // Members declared on the type and its bases (private base members included), nearest first.
        static List<T> Members<T>(Type type, Func<Type, T[]> get)
        {
            var r = new List<T>();
            for (var t = type; t != null && t != typeof(object); t = t.BaseType) r.AddRange(get(t));
            return r;
        }

        static Assembly GameAssembly()
        {
            if (game != null) return game;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "Assembly-CSharp") return game = a;
            return null;
        }

        static List<Assembly> Assemblies()
        {
            var r = new List<Assembly>();
            var g = GameAssembly();
            if (g != null) r.Add(g);
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) if (a != g && !a.IsDynamic) r.Add(a);
            return r;
        }

        static Type[] SafeTypes(Assembly a)
        {
            try { return a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray(); }
        }
    }
}
