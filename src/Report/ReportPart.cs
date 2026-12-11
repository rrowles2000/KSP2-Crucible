using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Crucible.Core;
using UnityEngine;

namespace Crucible.Report
{
    // The thin in-game glue for the Report part: a "Report" tab and the write-on-quit hook.
    // All digest / HTML work is in Reports.cs and friends (plain C#, no game references; see tests/report/run.sh).
    public sealed class ReportPart : IPart
    {
        public string Name => "Report";

        public static readonly Cfg.Entry[] CfgDefaults =
        {
            new Cfg.Entry("report.on_quit", "true", "write report.html into the session folder when the game quits"),
        };

        static readonly Regex SessionName = new Regex(@"^\d{8}-\d{6}(-\d+)?$");
        List<string> others = new List<string>();
        string compareId = "";
        bool showList;
        Vector2 listScroll;
        volatile string message = "";
        volatile bool busy;
        string lastPath = "";
        bool started;

        public void Start()
        {
            started = true;
            Ui.Tab("Report", 50, () => Safe.Run(Name, "tab", Draw));
        }

        public void Stop()
        {
            // Called on quit (and when the part is switched off). Quit: write the final report synchronously.
            if (!started) return;
            started = false;
            if (!Cfg.Bool("report.on_quit", true) || !Session.Ready) return;
            Safe.Run(Name, "quit", () => { Reports.Write(Session.Dir, null); Log.Info(Name, "report written on quit"); });
        }

        void Refresh()
        {
            others = new List<string>();
            try
            {
                if (!Directory.Exists(Paths.Logs)) return;
                foreach (var d in Directory.GetDirectories(Paths.Logs))
                {
                    string n = Path.GetFileName(d);
                    if (SessionName.IsMatch(n) && n != Session.Id) others.Add(n);
                }
                others.Sort(StringComparer.Ordinal);
                others.Reverse();
            }
            catch (Exception e) { Log.Warn(Name, "listing sessions: " + e.Message); }
        }

        void Save()
        {
            if (busy) return;
            busy = true; message = "writing report ...";
            string dir = Session.Dir, cmp = compareId == "" ? null : Path.Combine(Paths.Logs, compareId);
            // Worker thread: the report only reads files (no Unity calls inside Reports).
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { lastPath = Reports.Write(dir, cmp); message = "written: " + lastPath; }
                catch (Exception e) { message = "report failed: " + e.Message; Log.Error("Report", "write: " + e); }
                finally { busy = false; }
            });
        }

        // Also callable by other parts (Flights does it by reflection through Reports.Write; this is for the tab).
        static string FileUrl(string path) { try { return new Uri(path).AbsoluteUri; } catch (Exception) { return "file:///" + path.Replace('\\', '/'); } }

        void Draw()
        {
            GUILayout.Label("A report is one HTML file in this session's folder: verdicts first, then charts and tables.");
            GUILayout.BeginHorizontal();
            GUI.enabled = !busy;
            if (GUILayout.Button("Save report", GUILayout.Width(120))) Save();
            GUI.enabled = true;
            string path = Path.Combine(Session.Dir, "report.html");
            bool exists = File.Exists(path);
            GUI.enabled = exists;
            if (GUILayout.Button("Open", GUILayout.Width(80))) Application.OpenURL(FileUrl(path));
            GUI.enabled = true;
            if (GUILayout.Button(showList ? "Hide sessions" : "Compare with...", GUILayout.Width(130))) { showList = !showList; if (showList) Refresh(); }
            GUILayout.EndHorizontal();
            GUILayout.Label(compareId == "" ? "Compare: none (report covers this session only)" : "Compare with: " + compareId + "   (Save report to include it)");
            if (compareId != "" && GUILayout.Button("Clear comparison", GUILayout.Width(140))) compareId = "";
            if (showList)
            {
                if (others.Count == 0) GUILayout.Label("No other sessions in the logs folder.");
                listScroll = GUILayout.BeginScrollView(listScroll, GUILayout.Height(160));
                foreach (var o in others)
                    if (GUILayout.Button((o == compareId ? "> " : "  ") + o + (File.Exists(Path.Combine(Paths.Logs, o, "report.html")) ? "   (has report)" : ""), GUILayout.ExpandWidth(true)))
                    { compareId = o; showList = false; }
                GUILayout.EndScrollView();
            }
            if (message != "") GUILayout.Label(message);
            GUILayout.Label(exists ? "report.html exists for this session (written " + File.GetLastWriteTime(path).ToString("HH:mm:ss") + ")." : "No report written yet for this session.");
            bool q = Cfg.Bool("report.on_quit", true);
            bool nq = GUILayout.Toggle(q, " Write the report when the game quits (report.on_quit)");
            if (nq != q) Cfg.Set("report.on_quit", nq ? "true" : "false");
        }
    }
}
