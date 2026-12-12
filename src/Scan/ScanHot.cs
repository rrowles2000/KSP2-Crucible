using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using CilCode = Mono.Cecil.Cil.Code;

namespace Crucible.Scan
{
    // Costly per-frame code leads, read from the IL with Mono.Cecil.
    // Loops = backward branches (constant loops up to 16 ignored); calls resolved exactly, virtual calls to at most MaxImpl overrides.
    // From each per-frame entry point (Update / LateUpdate / FixedUpdate / OnGUI ...) it follows calls (MaxHops) and adds up loops.
    // N (the loop count) is not known: a loop over 3 items counts the same as one over 200. A row is a lead, not a fault.
    // Pure managed, no Unity calls: safe on a worker thread.
    public sealed class HotRow
    {
        public string Kind, Entry, Dll, Method, Why, Patched, Path;
        public int Order, Hops;
    }

    public static class ScanHot
    {
        const int MaxHops = 6, MaxImpl = 12;
        static readonly string[] EntryNames = { "Update", "LateUpdate", "FixedUpdate", "OnGUI", "OnRenderObject", "OnWillRenderObject", "OnPreCull", "OnPostRender", "OnUpdate", "OnFixedUpdate", "OnLateUpdate" };
        // pure dispatchers: what they call is in the list itself; following them would count "for every object" twice
        static readonly Regex Dispatcher = new Regex(@"^(GameInstance|SpaceSimulation|UniverseModel|SimulationObjectModel)$");
        static readonly Regex Rare = new Regex(@"OAB|^(Try)?Init|^(OnActivate|OnDeactivate|Activate|Deactivate|Subscribe|Unsubscribe|Create|Setup|Register|Unregister|AddCamera|Load|Save|Seriali|Deseriali|Destroy|Instantiat|Spawn|Shutdown|Dispose|OnDestroy|Awake|Start$|Log|Error$|Warn|Assert|ToString|\.cctor)");
        static readonly HashSet<string> ListScan = new HashSet<string> { "Contains", "IndexOf", "LastIndexOf", "Find", "FindIndex", "FindAll", "FindLast", "Exists", "Remove", "RemoveAll", "RemoveAt", "Insert", "ForEach", "ToArray", "AddRange", "GetRange", "Reverse", "Sort", "TrueForAll", "ConvertAll" };
        static readonly Regex Api = new Regex(@"^(Find(First|Any)?Objects?(OfType|ByType)\w*|FindGameObject\w*|FindWithTag|FindObjectsOfTypeAll|GetComponents?(InChildren|InParent)?|Raycast\w*|SphereCast\w*|Overlap\w*|BroadcastMessage|SendMessage|get_main|get_materials?|get_mesh)$");

        sealed class Site { public int Depth; public string Why; }
        sealed class Info
        {
            public MethodDefinition M; public List<KeyValuePair<MethodDefinition, int>> Calls = new List<KeyValuePair<MethodDefinition, int>>();
            public int OwnLoops; public List<Site> Linear = new List<Site>(), Api = new List<Site>(), Alloc = new List<Site>();
        }

        sealed class Scanner
        {
            public readonly Dictionary<string, Info> Infos = new Dictionary<string, Info>();
            public readonly Dictionary<string, List<MethodDefinition>> Impls = new Dictionary<string, List<MethodDefinition>>();
            public readonly Dictionary<string, string> Patched = new Dictionary<string, string>();
            public int Skipped;

            public Info Get(MethodDefinition m)
            {
                Info i; string k = Key(m);
                if (Infos.TryGetValue(k, out i)) return i;
                try { i = Analyse(m); } catch (Exception) { Skipped++; i = null; }
                Infos[k] = i; return i;
            }

            Info Analyse(MethodDefinition m)
            {
                var info = new Info { M = m }; var ins = m.Body.Instructions;
                var loops = new Dictionary<int, int>();
                foreach (var x in ins)
                {
                    var tgt = x.Operand as Instruction;
                    if (tgt == null || tgt.Offset > x.Offset || x.OpCode.FlowControl == FlowControl.Call || x.OpCode.Code == CilCode.Leave || x.OpCode.Code == CilCode.Leave_S) continue;
                    if (x.OpCode.FlowControl == FlowControl.Cond_Branch && x.Previous != null && SmallConst(x.Previous)) continue;
                    int end; if (!loops.TryGetValue(tgt.Offset, out end) || x.Offset > end) loops[tgt.Offset] = x.Offset;
                }
                var skip = m.Body.ExceptionHandlers.Where(h => h.HandlerType == ExceptionHandlerType.Catch).Select(h => new[] { h.HandlerStart.Offset, h.HandlerEnd == null ? int.MaxValue : h.HandlerEnd.Offset }).ToList();
                Func<int, int> depth = o => loops.Count(l => l.Key <= o && o <= l.Value);
                foreach (var l in loops) info.OwnLoops = Math.Max(info.OwnLoops, depth(l.Key));
                var seen = new Dictionary<string, KeyValuePair<MethodDefinition, int>>();
                Action<MethodDefinition, int> call = (c, d) =>
                {
                    if (c == null || !c.HasBody || c == m || Rare.IsMatch(c.Name)) return;
                    string k = Key(c); KeyValuePair<MethodDefinition, int> o;
                    if (!seen.TryGetValue(k, out o) || o.Value < d) seen[k] = new KeyValuePair<MethodDefinition, int>(c, d);
                };
                foreach (var x in ins)
                {
                    if (skip.Any(s => x.Offset >= s[0] && x.Offset < s[1])) continue;
                    int d = depth(x.Offset);
                    if (x.OpCode.Code == CilCode.Newarr) { Note(info.Alloc, d, "new array"); continue; }
                    var r = x.Operand as MethodReference; if (r == null) continue;
                    if (x.OpCode.Code == CilCode.Ldftn)
                    {   // a lambda handed to LINQ / List.Find etc. runs once per element; other delegates are not followed
                        var n = x.Next;
                        for (int k = 0; k < 4 && n != null; k++, n = n.Next)
                        {
                            var q = n.Operand as MethodReference;
                            if (q != null && (TN(q.DeclaringType) == "System.Linq.Enumerable" || TN(q.DeclaringType).StartsWith("System.Collections.Generic.List`") || TN(q.DeclaringType) == "System.Array"))
                            { call(Try(() => r.Resolve()), d + 1); break; }
                        }
                        continue;
                    }
                    string tn = TN(r.DeclaringType); string at = Regex.Replace(tn, @"^.*\.|`\d+$", "") + "." + r.Name;
                    if (x.OpCode.Code == CilCode.Newobj)
                    {
                        if (Regex.IsMatch(r.DeclaringType.Name, @"^<.*>d__") && m.ReturnType.Name.StartsWith("IEnumerable"))
                        { var t = Try(() => r.DeclaringType.Resolve()); if (t != null) call(t.Methods.FirstOrDefault(q => q.Name == "MoveNext"), d); }
                        else if (tn.StartsWith("System.Collections.Generic.")) Note(info.Alloc, d, "new " + Regex.Replace(tn, @"^.*\.|`\d+$", ""));
                    }
                    if (tn == "System.Linq.Enumerable") { Note(info.Linear, d + 1, at + (d > 0 ? " inside a loop" : "")); Note(info.Alloc, d, "LINQ"); continue; }
                    if ((tn.StartsWith("System.Collections.Generic.List`") && ListScan.Contains(r.Name)) || (tn == "System.Array" && ListScan.Contains(r.Name)) || r.Name == "ContainsValue")
                    { Note(info.Linear, d + 1, at + (d > 0 ? " inside a loop" : "")); continue; }
                    if (tn == "System.String" && (r.Name == "Format" || r.Name == "Concat" || r.Name == "Join")) Note(info.Alloc, d, "string building");
                    if (tn.StartsWith("UnityEngine."))
                    {
                        if (Api.IsMatch(r.Name)) Note(info.Api, d, at);
                        if (r.Parameters.Count > 0 && r.Parameters[0].ParameterType.Name == "String" && (r.DeclaringType.Name == "Material" || r.DeclaringType.Name == "Shader" || r.DeclaringType.Name == "Animator")) Note(info.Api, d, at + " by name");
                    }
                    if (tn.StartsWith("System.Reflection.") && (r.Name == "GetValue" || r.Name == "SetValue" || r.Name == "Invoke")) Note(info.Api, d, at);
                    if (tn.StartsWith("System.") || tn.StartsWith("UnityEngine.")) continue;
                    var def = Try(() => r.Resolve()); if (def == null) continue;
                    if (!def.IsAbstract) call(def, d);
                    List<MethodDefinition> il;
                    if (x.OpCode.Code == CilCode.Callvirt && def.IsVirtual && Impls.TryGetValue(tn + "::" + Sig(r), out il) && il.Count <= MaxImpl) foreach (var c in il) call(c, d);
                }
                info.Calls.AddRange(seen.Values);
                return info;
            }
        }

        static string Key(MethodDefinition m) { return m.Module.Name + "|" + m.FullName; }
        static string Sig(MethodReference m) { return m.Name + "`" + m.Parameters.Count; }
        static string TN(TypeReference t) { var g = t as GenericInstanceType; if (g != null) t = g.ElementType; return t.FullName.Replace('/', '.'); }
        static string Nice(MethodDefinition m) { return Regex.Replace(TN(m.DeclaringType), @"^.*\.(?=[^.]+(\.<|$))", "") + "." + m.Name; }
        static IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> ts) { foreach (var t in ts) { yield return t; foreach (var n in All(t.NestedTypes)) yield return n; } }
        static T Try<T>(Func<T> f) where T : class { try { return f(); } catch (Exception) { return null; } }
        static void Note(List<Site> l, int d, string why) { var o = l.FirstOrDefault(s => s.Why == why); if (o == null) l.Add(new Site { Depth = d, Why = why }); else if (d > o.Depth) o.Depth = d; }
        static bool SmallConst(Instruction i)
        {
            if (!i.OpCode.Name.StartsWith("ldc.i4")) return false;
            if (i.Operand is sbyte) return (sbyte)i.Operand <= 16;
            if (i.Operand is int) return (int)i.Operand <= 16;
            return true;
        }

        public sealed class Result { public List<HotRow> Rows = new List<HotRow>(); public int Types, Entries, Reachable, Skipped; }

        // dllPath = the DLL whose per-frame entry points are scanned; extraPaths = DLLs read for call targets and overrides only
        // (e.g. Assembly-CSharp when scanning a mod). Rows are ordered worst first, one row per method and kind.
        public static Result Run(string dllPath, string[] extraPaths, string managedDir, Action<string> progress, Func<bool> cancel)
        {
            var res = new DefaultAssemblyResolver();
            res.AddSearchDirectory(managedDir); res.AddSearchDirectory(Path.GetDirectoryName(dllPath));
            var sc = new Scanner();
            var entryTypes = new List<TypeDefinition>(); var types = new List<TypeDefinition>();
            foreach (var p in new[] { dllPath }.Concat(extraPaths ?? new string[0]))
            {
                var mod = Try(() => ModuleDefinition.ReadModule(p, new ReaderParameters { AssemblyResolver = res }));
                if (mod == null) continue;
                var ts = All(mod.Types).ToList(); types.AddRange(ts);
                if (p == dllPath) entryTypes.AddRange(ts);
            }
            if (progress != null) progress("indexing " + types.Count + " types");
            foreach (var t in types)
            {
                foreach (var ca in t.CustomAttributes.Concat(t.Methods.SelectMany(m => m.CustomAttributes)))
                {
                    if (ca.AttributeType.Name == "HarmonyPatch" && ca.ConstructorArguments.Count >= 2)
                    {
                        var tr = ca.ConstructorArguments[0].Value as TypeReference; var n = ca.ConstructorArguments[1].Value as string;
                        if (tr != null && n != null) sc.Patched[TN(tr) + "." + n] = t.Module.Name.Replace(".dll", "");
                    }
                }
                if (t.IsInterface) continue;
                var bases = new HashSet<string>();
                for (var b = t; b != null; b = b.BaseType == null ? null : Try(() => b.BaseType.Resolve()))
                { if (b != t) bases.Add(TN(b)); foreach (var i in b.Interfaces) bases.Add(TN(i.InterfaceType)); }
                foreach (var m in t.Methods)
                {
                    if (!m.IsVirtual || !m.HasBody) continue;
                    foreach (var b in bases)
                    {
                        string k = b + "::" + Sig(m); List<MethodDefinition> l;
                        if (!sc.Impls.TryGetValue(k, out l)) sc.Impls[k] = l = new List<MethodDefinition>();
                        l.Add(m);
                    }
                }
            }
            // entry points: every per-frame message method of the scanned DLL
            var entries = new List<Info>(); int n2 = 0;
            foreach (var t in entryTypes)
                foreach (var m in t.Methods)
                {
                    if (!m.HasBody || Array.IndexOf(EntryNames, m.Name) < 0 || m.IsStatic || Dispatcher.IsMatch(t.Name)) continue;
                    var inf = sc.Get(m); if (inf != null) entries.Add(inf);
                    if (++n2 % 500 == 0 && progress != null) progress("entry points " + n2);
                }
            var rows = new Dictionary<string, HotRow>(); var reached = new HashSet<string>(); int ei = 0;
            foreach (var e in entries)
            {
                if (cancel != null && cancel()) break;
                if (++ei % 100 == 0 && progress != null) progress("following entry points " + ei + "/" + entries.Count + ", " + sc.Infos.Count + " methods read");
                var best = new Dictionary<string, KeyValuePair<int, string>> { { Key(e.M), new KeyValuePair<int, string>(0, Nice(e.M)) } };
                var front = new Dictionary<string, KeyValuePair<int, string>>(best);
                var byKey = new Dictionary<string, Info> { { Key(e.M), e } };
                for (int h = 0; h < MaxHops && front.Count > 0; h++)
                {
                    var next = new Dictionary<string, KeyValuePair<int, string>>();
                    foreach (var kv in front)
                    {
                        Info i; if (!byKey.TryGetValue(kv.Key, out i) || i == null) continue;
                        foreach (var c in i.Calls)
                        {
                            string k = Key(c.Key); int d = kv.Value.Key + c.Value;
                            KeyValuePair<int, string> o;
                            if (best.TryGetValue(k, out o) && o.Key >= d) continue;
                            if ((" > " + kv.Value.Value + " > ").Contains(" > " + Nice(c.Key) + (c.Value > 0 ? "*" : "") + " > ")) continue;   // recursion
                            var v = new KeyValuePair<int, string>(d, kv.Value.Value + " > " + Nice(c.Key) + (c.Value > 0 ? new string('*', c.Value) : ""));
                            best[k] = v; next[k] = v;
                            if (!byKey.ContainsKey(k)) byKey[k] = sc.Get(c.Key);
                        }
                    }
                    front = next;
                }
                foreach (var kv in best)
                {
                    Info i; if (!byKey.TryGetValue(kv.Key, out i) || i == null) continue;
                    reached.Add(kv.Key); int pre = kv.Value.Key;
                    Site w = null; if (i.OwnLoops > 0) w = new Site { Depth = i.OwnLoops, Why = i.OwnLoops > 1 ? i.OwnLoops + " nested loops" : "loop" };
                    foreach (var s in i.Linear) if (w == null || s.Depth > w.Depth) w = s;
                    if (w != null) Add(rows, sc, "ORDER", pre + w.Depth, i, w.Why, e, kv.Value.Value);
                    foreach (var s in i.Api) Add(rows, sc, "API", pre + s.Depth, i, s.Why, e, kv.Value.Value);
                    foreach (var s in i.Alloc) Add(rows, sc, "ALLOC", pre + s.Depth, i, s.Why, e, kv.Value.Value);
                }
            }
            // one row per method and kind: worst order first, then fewest hops
            var result = new Result { Types = types.Count, Entries = entries.Count, Reachable = reached.Count, Skipped = sc.Skipped };
            result.Rows = rows.Values.GroupBy(r => r.Kind + "|" + r.Method)
                .Select(g => g.OrderByDescending(r => r.Order).ThenBy(r => r.Hops).First())
                .OrderBy(r => r.Kind == "ORDER" ? 0 : r.Kind == "API" ? 1 : 2).ThenByDescending(r => r.Order).ThenBy(r => r.Hops).ThenBy(r => r.Method, StringComparer.Ordinal).ToList();
            return result;
        }

        static void Add(Dictionary<string, HotRow> rows, Scanner sc, string kind, int order, Info i, string why, Info e, string path)
        {
            string id = kind + Key(i.M) + why; HotRow o;
            if (rows.TryGetValue(id, out o) && o.Order >= order) return;
            string pt; sc.Patched.TryGetValue(TN(i.M.DeclaringType) + "." + i.M.Name, out pt);
            rows[id] = new HotRow
            {
                Kind = kind, Order = order, Entry = Nice(e.M), Dll = i.M.Module.Name.Replace(".dll", ""), Method = TN(i.M.DeclaringType) + "." + i.M.Name,
                Why = why, Patched = pt ?? "", Path = path, Hops = path.Split(new[] { " > " }, StringSplitOptions.None).Length - 1
            };
        }
    }
}
