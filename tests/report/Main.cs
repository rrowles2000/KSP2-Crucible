using System;
class Prog
{
    static int Main(string[] a)
    {
        if (a.Length < 1) { Console.Error.WriteLine("usage: report-test SESSION_DIR [COMPARE_DIR]"); return 2; }
        Console.WriteLine(Crucible.Report.Reports.Write(a[0], a.Length > 1 ? a[1] : null));
        return 0;
    }
}
