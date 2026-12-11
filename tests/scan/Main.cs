using System;
using System.IO;
using Crucible.Scan;

// Offline harness: runs the Scan engine on an installed game (or any DLL) with no Unity. Usage: Main.exe <Managed dir> <out dir> [dll]
static class Harness
{
    static int Main(string[] a)
    {
        string managed = a.Length > 0 ? a[0] : "", outDir = a.Length > 1 ? a[1] : "out";
        string dll = a.Length > 2 ? a[2] : Path.Combine(managed, "Assembly-CSharp.dll");
        bool game = Path.GetFileName(dll) == "Assembly-CSharp.dll";
        string last = "";
        var s = ScanRun.Run(dll, managed, outDir, game ? "scan" : "scan-mod-" + Path.GetFileNameWithoutExtension(dll), game,
            m => { if (m != last && m.Split(' ')[0] != last.Split(' ')[0]) Console.Error.WriteLine("  .. " + m); last = m; }, null);
        Console.WriteLine(s.Subs); Console.WriteLine(s.Hot);
        Console.WriteLine("sites " + s.Sites + ", pairs " + s.Pairs + ", leads " + s.Leads + ", never-let-go classes " + s.NeverClasses + ", hot rows " + s.HotRows + ", " + s.Seconds.ToString("0.0") + " s");
        // sanity checks make the harness a test: a scan that finds nothing is a failure
        if (s.Sites < 100 || s.HotRows < 1) { Console.Error.WriteLine("FAIL: scan found almost nothing"); return 1; }
        return 0;
    }
}
