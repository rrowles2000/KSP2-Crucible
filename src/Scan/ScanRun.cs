using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Crucible.Scan
{
    // One scan run: reads a DLL, writes scan-subs.csv/.txt and scan-hot.csv/.txt into outDir. No Core and no Unity references,
    // so the offline harness (tests/scan) runs the same code. Safe on a worker thread.
    public sealed class ScanSummary
    {
        public string Subs = "", Hot = "";
        public int Sites, Pairs, Leads, NeverClasses, HotRows;
        public double Seconds;
        public string[] Files = new string[0];
    }

    public static class ScanRun
    {
        // prefix = "scan" for the game, "scan-mod-<Name>" for a mod DLL. Both files of each kind: <prefix>-subs.csv/.txt, <prefix>-hot.csv/.txt.
        public static ScanSummary Run(string dllPath, string managedDir, string outDir, string prefix, bool isGame, Action<string> progress, Func<bool> cancel)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Directory.CreateDirectory(outDir);
            var sum = new ScanSummary(); var files = new List<string>();
            string name = Path.GetFileName(dllPath);

            if (progress != null) progress("reading subscriptions in " + name);
            var sites = ScanSubs.Read(dllPath, managedDir, progress, cancel);
            var pairs = ScanSubs.Pairs(sites);
            var leads = ScanSubs.Leads(pairs);
            var statics = ScanSubs.Statics(sites);
            sum.Sites = sites.Count; sum.Pairs = pairs.Count; sum.Leads = leads.Count;
            WriteSubsCsv(Path.Combine(outDir, prefix + "-subs.csv"), pairs);
            sum.Subs = SubsText(name, sites, pairs, leads, statics, out sum.NeverClasses);
            File.WriteAllText(Path.Combine(outDir, prefix + "-subs.txt"), sum.Subs, new UTF8Encoding(false));
            files.Add(prefix + "-subs.csv"); files.Add(prefix + "-subs.txt");
            if (cancel != null && cancel()) { sum.Seconds = sw.Elapsed.TotalSeconds; sum.Files = files.ToArray(); return sum; }

            if (progress != null) progress("looking for costly per-frame code in " + name);
            var extra = isGame ? new string[0] : new[] { Path.Combine(managedDir, "Assembly-CSharp.dll") }.Where(File.Exists).ToArray();
            var hot = ScanHot.Run(dllPath, extra, managedDir, progress, cancel);
            sum.HotRows = hot.Rows.Count;
            WriteHotCsv(Path.Combine(outDir, prefix + "-hot.csv"), hot.Rows);
            sum.Hot = HotText(name, hot);
            File.WriteAllText(Path.Combine(outDir, prefix + "-hot.txt"), sum.Hot, new UTF8Encoding(false));
            files.Add(prefix + "-hot.csv"); files.Add(prefix + "-hot.txt");
            sum.Seconds = sw.Elapsed.TotalSeconds; sum.Files = files.ToArray();
            return sum;
        }

        static string Q(string s)
        {
            if (s == null) return "";
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
        static string I(int n) { return n.ToString(CultureInfo.InvariantCulture); }

        public const string SubsHeader = "class,namespace,mechanism,source,receiver,subscribes,let_gos,verdict,risk,handler_kinds,subscribed_in,let_go_in";
        static void WriteSubsCsv(string path, List<SubPair> pairs)
        {
            using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                w.WriteLine(SubsHeader);
                Func<SubPair, int> rank = p => p.Verdict == "never_let_go" ? 0 : p.Verdict == "uneven" ? 1 : p.Verdict == "ok" ? 2 : 3;
                foreach (var p in pairs.Where(p => p.Add > 0).OrderBy(rank).ThenBy(p => !p.StaticSource).ThenByDescending(p => p.Add - p.Rem).ThenBy(p => p.Owner, StringComparer.Ordinal))
                    w.WriteLine(string.Join(",", new[] { Q(p.Owner), Q(p.Namespace), Q(p.Kind), Q(p.Source), Q(p.Receiver), I(p.Add), I(p.Rem), p.Verdict, p.Risk,
                        Q(string.Join("+", p.HandlerKinds.OrderBy(x => x, StringComparer.Ordinal))), Q(string.Join(" ", p.AddIn)), Q(string.Join(" ", p.RemIn)) }));
            }
        }

        public const string HotHeader = "kind,grows,entry,dll,method,why,hops,patched_by,path";
        static void WriteHotCsv(string path, List<HotRow> rows)
        {
            using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                w.WriteLine(HotHeader);
                foreach (var r in rows) w.WriteLine(string.Join(",", new[] { r.Kind, I(r.Order), Q(r.Entry), Q(r.Dll), Q(r.Method), Q(r.Why), I(r.Hops), Q(r.Patched), Q(r.Path) }));
            }
        }

        static string SubsText(string dll, List<SubSite> sites, List<SubPair> pairs, List<SubPair> leads, List<ScanSubs.StaticSrc> statics, out int neverClasses)
        {
            var sb = new StringBuilder();
            var never = pairs.Where(p => p.Add > 0 && p.Rem == 0 && p.InstanceHandlers > 0).Select(p => p.Owner).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            neverClasses = never.Count;
            var uneven = leads.Select(p => p.Owner).Distinct().Count();
            sb.AppendLine("Subscriptions in " + dll + ": " + sites.Count(s => s.Op == "+") + " subscribe sites, " + sites.Count(s => s.Op == "-") + " let-go sites, " + sites.Select(s => s.Owner).Distinct().Count() + " classes.");
            sb.AppendLine(never.Count + " classes subscribe and never let go: " + Cut(string.Join(", ", never.Take(25)), never.Count > 25 ? never.Count - 25 : 0));
            sb.AppendLine(uneven + " classes subscribe more often than they let go (" + leads.Count + " source pairs). These are LEADS, not proofs: read the method before believing one.");
            sb.AppendLine();
            sb.AppendLine(string.Format("{0,-14} {1,9} {2,8} {3,8} {4,8} {5,8}", "mechanism", "subscribe", "let go", "static h", "leads", "classes"));
            foreach (var g in sites.GroupBy(s => s.Kind).OrderByDescending(g => g.Count(s => s.Op == "+")))
            {
                var kp = leads.Where(p => p.Kind == g.Key).ToList();
                sb.AppendLine(string.Format("{0,-14} {1,9} {2,8} {3,8} {4,8} {5,8}", g.Key, g.Count(s => s.Op == "+"), g.Count(s => s.Op == "-"), g.Count(s => s.Op == "+" && s.HandlerKind == "static"), kp.Count, kp.Select(p => p.Owner).Distinct().Count()));
            }
            sb.AppendLine();
            sb.AppendLine("Static sources (held for the whole game: an instance handler there lives forever unless let go), worst first:");
            foreach (var s in statics.Take(15))
                sb.AppendLine("  " + s.Full + "  [" + s.Kind + "]  " + s.Classes + " classes, " + s.Never.Count + " never let go" + (s.Never.Count > 0 ? ": " + Cut(string.Join(", ", s.Never.Take(8)), s.Never.Count > 8 ? s.Never.Count - 8 : 0) : ""));
            sb.AppendLine();
            sb.AppendLine("Top leads (S = static source, R = subscribed in a method that can run again):");
            sb.AppendLine(string.Format("{0,-34} {1,-13} {2,-44} {3,-4} {4,3} {5,3}  {6}", "class", "mechanism", "source", "risk", "+", "-", "subscribed in -> let go in"));
            foreach (var p in leads.Take(40))
                sb.AppendLine(string.Format("{0,-34} {1,-13} {2,-44} {3,-4} {4,3} {5,3}  {6}", Trim(p.Owner, 34), p.Kind, Trim(p.Source + (p.Receiver != "" ? " on " + p.Receiver : ""), 44), p.Risk, p.Add, p.Rem,
                    Trim(string.Join(",", p.AddIn.Take(3)) + " -> " + (p.RemIn.Count == 0 ? "never" : string.Join(",", p.RemIn.Take(3))), 90)));
            if (leads.Count > 40) sb.AppendLine("... " + (leads.Count - 40) + " more in the csv");
            return sb.ToString();
        }

        static string HotText(string dll, ScanHot.Result hot)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Costly per-frame code in " + dll + ": " + hot.Entries + " per-frame entry points (Update, LateUpdate, FixedUpdate, OnGUI ...), " + hot.Reachable + " methods reachable from them, " + hot.Types + " types read.");
            var o = hot.Rows.Where(r => r.Kind == "ORDER").GroupBy(r => r.Order).OrderByDescending(g => g.Key).Select(g => "N^" + g.Key + ": " + g.Count());
            sb.AppendLine(hot.Rows.Count(r => r.Kind == "ORDER") + " methods with loops (" + string.Join(", ", o) + "), " + hot.Rows.Count(r => r.Kind == "API") + " with slow Unity / reflection calls, " + hot.Rows.Count(r => r.Kind == "ALLOC") + " that allocate.");
            sb.AppendLine("N is not known: a loop over 3 items counts the same as one over 200. Each row is a LEAD, not a fault; read the method.");
            foreach (var kind in new[] { "ORDER", "API", "ALLOC" })
            {
                sb.AppendLine();
                sb.AppendLine(kind == "ORDER" ? "Loops (grows = nesting incl. calls in loops), worst first:" : kind == "API" ? "Slow Unity / reflection calls per frame (GetComponent, Find, Raycast, material by name ...):" : "Garbage per frame (LINQ, new array / list, string building):");
                foreach (var r in hot.Rows.Where(r => r.Kind == kind).Take(kind == "ORDER" ? 30 : 15))
                    sb.AppendLine("  " + (kind == "ORDER" ? "N^" + r.Order + " " : "") + r.Method + " | " + r.Why + (r.Patched != "" ? " [patched: " + r.Patched + "]" : "") + "   <- " + r.Entry + " (" + r.Hops + " hops)");
            }
            return sb.ToString();
        }

        static string Cut(string s, int more) { return more > 0 ? s + " ... +" + more : s; }
        static string Trim(string s, int n) { return s.Length <= n ? s : s.Substring(0, n - 1) + "~"; }
    }
}
