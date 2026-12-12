using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using CilCode = Mono.Cecil.Cil.Code;

namespace Crucible.Scan
{
    // Subscriptions in a DLL, read from the IL with Mono.Cecil. Pure managed, no Unity calls:
    // safe on a worker thread. This is the only place (with ScanHot) that references Cecil.
    // Leads, not proofs: a subscribe without a let-go in the same class may still be released elsewhere.
    public sealed class SubSite
    {
        public string Owner, Namespace, Method, Kind, Op, Source, Receiver, HandlerKind, Handler, Full;
        public bool StaticSource;
    }

    public sealed class SubPair
    {
        public string Owner, Namespace, Kind, Source, Receiver;
        public int Add, Rem, InstanceHandlers;
        public bool StaticSource, Again;
        public readonly List<string> AddIn = new List<string>(), RemIn = new List<string>();
        public readonly HashSet<string> HandlerKinds = new HashSet<string>();
        public bool Lead => Add > Rem && InstanceHandlers > 0;
        public string Verdict => Add == 0 ? "none" : InstanceHandlers == 0 ? "static_handler" : Rem == 0 ? "never_let_go" : Add > Rem ? "uneven" : "ok";
        public string Risk => (StaticSource ? "S" : "") + (Again ? "R" : "");
    }

    public static class ScanSubs
    {
        static readonly Regex DelegateName = new Regex(@"System\.(Action|Func|EventHandler|Delegate|Predicate)|UnityAction|EventCallback|Callback|Handler|Listener|Delegate");
        static readonly Regex ApiAdd = new Regex(@"^(Subscribe\w*|Register\w*|Bind\w*|Add\w*(Listener|Callback|Handler|Observer|Action)s?|Listen\w*|AddOn\w+|Watch\w*)$");
        static readonly Regex ApiRemove = new Regex(@"^(Unsubscribe\w*|Unregister\w*|Deregister\w*|Unbind\w*|Remove\w*(Listener|Callback|Handler|Observer|Action)s?|RemoveAll\w*|Unlisten\w*|Stop\w*Listen\w*|RemoveOn\w+|Unwatch\w*)$");
        static readonly Regex UpdateReg = new Regex(@"^(Unr|R)egister(Late|Fixed)?Update$");
        static readonly Regex Again = new Regex(@"^(OnEnable|Start|Show\w*|Open\w*|Init\w*|Setup\w*|SetUp\w*|Bind\w*|OnShow\w*|OnOpen\w*|Refresh\w*|Set[A-Z]\w*|On\w*(Loaded|Started|Changed|Selected|Activated|Spawned|Enter\w*)|Activate\w*|Enable\w*|Register\w*|Add\w*|Load\w*|Populate\w*|Configure\w*|Attach\w*|Create\w*|Build\w*)$");
        // Game wrappers recorded by their own route (their body's MessageCenter.Subscribe is the record).
        static readonly HashSet<string> Wrappers = new HashSet<string> { "KSPAudioEventManager.SubscribeAndStore" };

        public static List<SubSite> Read(string dllPath, string managedDir, Action<string> progress, Func<bool> cancel)
        {
            var res = new DefaultAssemblyResolver();
            res.AddSearchDirectory(managedDir);
            res.AddSearchDirectory(Path.GetDirectoryName(dllPath));
            var mod = ModuleDefinition.ReadModule(dllPath, new ReaderParameters { AssemblyResolver = res });
            var sites = new List<SubSite>();
            var delegCache = new Dictionary<string, bool>();
            int done = 0;
            foreach (var t in AllTypes(mod.Types))
            {
                if (cancel != null && cancel()) break;
                foreach (var m in t.Methods)
                {
                    if (!m.HasBody) continue;
                    try { ReadMethod(t, m, sites, delegCache); } catch (Exception) { /* one unreadable body never stops the scan */ }
                }
                if (++done % 2000 == 0 && progress != null) progress("types " + done + ", " + sites.Count + " sites");
            }
            return sites;
        }

        static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> ts)
        {
            foreach (var t in ts) { yield return t; foreach (var n in AllTypes(t.NestedTypes)) yield return n; }
        }

        static string Elem(TypeReference t) { var g = t as GenericInstanceType; return g != null ? g.ElementType.FullName : t.FullName; }

        // Short type name: no namespace, no generic arity ("MessageCenter"); nested kept as A/B.
        public static string Short(string full)
        {
            full = Regex.Replace(full, @"`\d+", "");
            int lt = full.IndexOf('<'); if (lt > 0 && !full.Contains("/")) full = full.Substring(0, lt);
            var parts = full.Split('/');
            for (int i = 0; i < parts.Length; i++) { int d = parts[i].LastIndexOf('.'); if (d >= 0) parts[i] = parts[i].Substring(d + 1); }
            return string.Join("/", parts);
        }

        static string OwnerOf(TypeDefinition t)
        {
            var chain = new List<string>();
            for (var c = t; c != null; c = c.DeclaringType) chain.Insert(0, c.Name);
            var names = chain.Where(c => !c.StartsWith("<")).ToList();
            if (names.Count == 0) return Short(chain[0]);
            return string.Join("/", names.Select(n => Regex.Replace(n, @"`\d+", "")));
        }

        // Any parameter of the call is a delegate (by name, else the type derives from MulticastDelegate).
        static bool IsDelegateArg(MethodReference r, Dictionary<string, bool> cache)
        {
            foreach (var prm in r.Parameters)
            {
                var p = prm.ParameterType;
                string full = Elem(p);
                if (DelegateName.IsMatch(full)) return true;
                bool v;
                if (!cache.TryGetValue(full, out v))
                {
                    v = false;
                    try
                    {
                        var d = p.Resolve();
                        v = d != null && d.BaseType != null && (d.BaseType.FullName == "System.MulticastDelegate" || d.BaseType.FullName == "System.Delegate");
                    }
                    catch (Exception) { }
                    cache[full] = v;
                }
                if (v) return true;
            }
            return false;
        }

        static void ReadMethod(TypeDefinition t, MethodDefinition m, List<SubSite> sites, Dictionary<string, bool> delegCache)
        {
            if (m.Name.StartsWith("add_") || m.Name.StartsWith("remove_")) return;     // the event accessors themselves
            var ins = m.Body.Instructions;
            string owner = OwnerOf(t);
            string ns = t.Namespace;
            if (string.IsNullOrEmpty(ns)) { var top = t; while (top.DeclaringType != null) top = top.DeclaringType; ns = top.Namespace; }
            string method = m.Name;
            if (method.StartsWith("<")) { int e = method.IndexOf('>'); if (e > 1) method = method.Substring(1, e - 1); }   // lambda / state machine: the method that wrote it
            if (t.Name.StartsWith("<") && t.DeclaringType != null && method == "MoveNext") { int e = t.Name.IndexOf('>'); if (e > 1) method = t.Name.Substring(1, e - 1); }
            for (int i = 0; i < ins.Count; i++)
            {
                var x = ins[i];
                if (x.OpCode.Code != CilCode.Call && x.OpCode.Code != CilCode.Callvirt) continue;
                var r = x.Operand as MethodReference; if (r == null) continue;
                string dfull = Elem(r.DeclaringType);
                if (dfull == "System.Delegate" && (r.Name == "Combine" || r.Name == "Remove"))
                {
                    for (int k = i + 1; k < Math.Min(ins.Count, i + 4); k++)
                    {
                        var f = ins[k].Operand as FieldReference;
                        if (f != null && (ins[k].OpCode.Code == CilCode.Stfld || ins[k].OpCode.Code == CilCode.Stsfld))
                        {
                            string hn; int hs; string hk = HandlerKind(ins, i, out hn, out hs);
                            sites.Add(new SubSite
                            {
                                Owner = owner, Namespace = ns, Method = method, Kind = "field", Op = r.Name == "Combine" ? "+" : "-",
                                Source = Short(Elem(f.DeclaringType)) + "." + f.Name, Receiver = "", StaticSource = ins[k].OpCode.Code == CilCode.Stsfld,
                                HandlerKind = hk, Handler = hn, Full = Elem(f.DeclaringType) + "::" + f.Name
                            });
                            break;
                        }
                    }
                    continue;
                }
                string name = r.Name, d = Short(dfull), kind = null, op = null, src = null;
                bool isStaticCall = !r.HasThis;
                if ((name.StartsWith("add_") || name.StartsWith("remove_")) && IsDelegateArg(r, delegCache))
                {
                    kind = "event"; op = name.StartsWith("add_") ? "+" : "-"; src = d + "." + name.Substring(name.IndexOf('_') + 1);
                    if (dfull.StartsWith("UnityEngine.UIElements.")) kind = "uitk event";
                    if (dfull.Contains("InputSystem")) kind = "inputsystem";
                }
                else if ((name == "AddListener" || name == "RemoveListener" || name == "RemoveAllListeners") && dfull.Contains("UnityEvent")) { kind = "unityevent"; op = name == "AddListener" ? "+" : "-"; src = "UnityEvent"; }
                else if (name == "RegisterCallback" || name == "UnregisterCallback" || name == "RegisterValueChangedCallback" || name == "UnregisterValueChangedCallback")
                { kind = "uitk callback"; op = name.StartsWith("Un") ? "-" : "+"; src = name.Replace("Unregister", "Register"); }
                else if (d == "MessageCenter" && (name == "Subscribe" || name == "Unsubscribe" || name == "PersistentSubscribe")) { kind = "message"; op = name == "Unsubscribe" ? "-" : "+"; src = "MessageCenter"; }
                else if ((d == "GameInstance" || d == "IUpdateDriver" || d == "PrevisGameInstance") && UpdateReg.IsMatch(name)) { kind = "update"; op = name.StartsWith("Un") ? "-" : "+"; src = name.Replace("Unregister", "Register"); }
                else if (d.Contains("InputDefinition") && (name == "BindAction" || name == "UnbindAction")) { kind = "input"; op = name.StartsWith("Un") ? "-" : "+"; src = "BindAction"; }
                else if (Wrappers.Contains(d + "." + name)) continue;
                else if ((ApiAdd.IsMatch(name) || ApiRemove.IsMatch(name)) && IsDelegateArg(r, delegCache) && !dfull.StartsWith("System."))
                { kind = "api"; op = ApiRemove.IsMatch(name) ? "-" : "+"; src = d + "." + BaseApi(name); }
                if (kind == null) continue;
                string handler; int hstart; string hkind = HandlerKind(ins, i, out handler, out hstart);
                bool stat = isStaticCall && (kind == "event" || kind == "uitk event" || kind == "inputsystem");
                string recv = stat ? "" : Receiver(ins, hkind != "passed" ? hstart : i);
                string memberName = (kind == "event" || kind == "uitk event" || kind == "inputsystem") ? name.Substring(name.IndexOf('_') + 1) : name;
                sites.Add(new SubSite
                {
                    Owner = owner, Namespace = ns, Method = method, Kind = kind, Op = op, Source = src, Receiver = recv, StaticSource = stat,
                    HandlerKind = hkind, Handler = handler, Full = dfull + "::" + memberName
                });
            }
        }

        static string BaseApi(string name)
        {
            string[][] map = { new[] { "Unsubscribe", "Subscribe" }, new[] { "Unregister", "Register" }, new[] { "Deregister", "Register" }, new[] { "Unbind", "Bind" },
                new[] { "RemoveAllListeners", "AddListener" }, new[] { "RemoveAll", "Add" }, new[] { "Remove", "Add" }, new[] { "Unlisten", "Listen" }, new[] { "Unwatch", "Watch" } };
            foreach (var p in map) if (name.StartsWith(p[0])) return p[1] + name.Substring(p[0].Length);
            return name;
        }

        // Look back from the subscribing call for the delegate's creation: ldftn + what it is bound to.
        static string HandlerKind(Mono.Collections.Generic.Collection<Instruction> ins, int i, out string name, out int start)
        {
            for (int j = i - 1; j > Math.Max(-1, i - 30); j--)
            {
                var l = ins[j];
                if (l.OpCode.Code == CilCode.Ldftn || l.OpCode.Code == CilCode.Ldvirtftn)
                {
                    var mr = l.Operand as MethodReference; name = mr != null ? mr.Name : "?"; start = j;
                    var prev = l.OpCode.Code == CilCode.Ldvirtftn ? (j > 1 ? ins[j - 2] : null) : (j > 0 ? ins[j - 1] : null);
                    if (prev == null) return "closure";
                    if (prev.OpCode.Code == CilCode.Ldnull) return "static";
                    var pf = prev.Operand as FieldReference;
                    if (pf != null && pf.Name == "<>9") return "static";
                    if (prev.OpCode.Code == CilCode.Ldarg_0) return "this";
                    return "closure";
                }
                var f = l.Operand as FieldReference;
                if (f != null && l.OpCode.Code == CilCode.Ldsfld && f.Name.StartsWith("<>9__")) { name = "lambda"; start = j; return "static"; }
            }
            name = "?"; start = i; return "passed";
        }

        // The member the subscription is made on: nearest field / getter loaded before the handler.
        static string Receiver(Mono.Collections.Generic.Collection<Instruction> ins, int start)
        {
            for (int j = start - 1; j > Math.Max(-1, start - 8); j--)
            {
                var l = ins[j];
                if (l.OpCode.Code == CilCode.Ldftn || l.OpCode.Code == CilCode.Ldvirtftn) continue;
                var f = l.Operand as FieldReference;
                if (f != null && (l.OpCode.Code == CilCode.Ldfld || l.OpCode.Code == CilCode.Ldsfld)) return f.Name.Replace("'", "");
                var mr = l.Operand as MethodReference;
                if (mr != null && (l.OpCode.Code == CilCode.Call || l.OpCode.Code == CilCode.Callvirt) && mr.Name.StartsWith("get_")) return mr.Name.Substring(4);
            }
            return "";
        }

        // ---- grouping ----

        static readonly HashSet<string> ReceiverKinds = new HashSet<string> { "unityevent", "inputsystem", "uitk event", "uitk callback", "event" };

        // Per class + mechanism + source (+ the member it is called on): subscribe and let-go counts and the methods.
        public static List<SubPair> Pairs(List<SubSite> sites)
        {
            var map = new Dictionary<string, SubPair>(); var order = new List<SubPair>();
            foreach (var s in sites)
            {
                string recv = ReceiverKinds.Contains(s.Kind) ? s.Receiver : "";
                string key = s.Owner + "|" + s.Kind + "|" + s.Source + "|" + recv;
                SubPair p;
                if (!map.TryGetValue(key, out p))
                {
                    p = new SubPair { Owner = s.Owner, Namespace = s.Namespace, Kind = s.Kind, Source = s.Source, Receiver = recv };
                    map[key] = p; order.Add(p);
                }
                if (s.Op == "+")
                {
                    p.Add++; if (!p.AddIn.Contains(s.Method)) p.AddIn.Add(s.Method);
                    p.HandlerKinds.Add(s.HandlerKind); if (s.HandlerKind != "static") p.InstanceHandlers++;
                    p.StaticSource |= s.StaticSource || s.Source.EndsWith("static");
                    p.Again |= Again.IsMatch(s.Method);
                }
                else { p.Rem++; if (!p.RemIn.Contains(s.Method)) p.RemIn.Add(s.Method); }
            }
            return order;
        }

        // Leads first: static source, then biggest gap.
        public static List<SubPair> Leads(List<SubPair> pairs)
        {
            return pairs.Where(p => p.Lead).OrderBy(p => !p.StaticSource).ThenBy(p => p.Kind == "message" || p.Kind == "update" || p.Kind == "input" ? 0 : 1)
                .ThenByDescending(p => p.Add - p.Rem).ThenBy(p => p.Owner, StringComparer.Ordinal).ToList();
        }

        public sealed class StaticSrc { public string Full, Kind; public int Classes; public List<string> Never = new List<string>(); }

        // Every static source (static event / delegate field): classes holding instance handlers, let go or not.
        public static List<StaticSrc> Statics(List<SubSite> sites)
        {
            var map = new Dictionary<string, Dictionary<string, int[]>>(); var kinds = new Dictionary<string, string>(); var inst = new Dictionary<string, HashSet<string>>();
            foreach (var s in sites)
            {
                if (!s.StaticSource) continue;
                Dictionary<string, int[]> cls;
                if (!map.TryGetValue(s.Full, out cls)) { map[s.Full] = cls = new Dictionary<string, int[]>(); kinds[s.Full] = s.Kind; inst[s.Full] = new HashSet<string>(); }
                int[] c; if (!cls.TryGetValue(s.Owner, out c)) cls[s.Owner] = c = new int[2];
                if (s.Op == "+") { c[0]++; if (s.HandlerKind != "static") inst[s.Full].Add(s.Owner); } else c[1]++;
            }
            var list = new List<StaticSrc>();
            foreach (var kv in map)
            {
                var holders = kv.Value.Where(c => inst[kv.Key].Contains(c.Key)).ToList();
                if (holders.Count == 0) continue;
                var ss = new StaticSrc { Full = kv.Key, Kind = kinds[kv.Key], Classes = holders.Count };
                ss.Never = holders.Where(c => c.Value[0] > c.Value[1]).Select(c => c.Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
                list.Add(ss);
            }
            return list.OrderByDescending(s => s.Never.Count).ThenByDescending(s => s.Classes).ThenBy(s => s.Full, StringComparer.Ordinal).ToList();
        }
    }
}
