using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Crucible.Core;
using KSP.Game;
using UnityEngine;

namespace Crucible.Flights
{
    // The Flights part: the "Flights" tab (run now / queue for next start), the queue file, the banner while a flight runs.
    public sealed class FlightsPart : IPart, Crucible.Core.IUpdate, IGui
    {
        public static readonly Cfg.Entry[] CfgDefaults = { new Cfg.Entry("flights.max_hours", "3", "a test flight that has not finished after this many hours is stopped (saving is allowed again)") };

        public string Name => "Flights";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly FlightRunner runner = new FlightRunner();

        // choices in the tab
        List<string> flights = new List<string>(); Dictionary<string, string> about = new Dictionary<string, string>();
        List<string> campaigns = new List<string>(); List<string> saves = new List<string>();
        string selFlight = "", selCampaign = "", selSave = "", message = "";
        bool quitAtEnd; Vector2 scrollFlights, scrollSaves, scrollSteps;

        // a flight queued from the last game run (queue.txt), waiting for the main menu
        string qFlight, qSave; bool qQuit, qPending; float qSince, menuSince;
        float bannerUntil;

        static string QueueFile => Path.Combine(Paths.Mod, "queue.txt");
        static string SavesDir => Path.Combine(Application.persistentDataPath, "Saves", "SinglePlayer");

        public void Start()
        {
            Hooks.Register();
            Refresh();
            Safe.Run(Name, "readqueue", ReadQueue);
            Ui.Tab("Flights", 40, () => Safe.Run(Name, "tab", Draw));
        }

        public void Stop()
        {
            try { runner.Stop("the Flights part was switched off"); } catch { }
            SaveGuard.End();
        }

        // ------------------------------------------------------------------ queue

        void ReadQueue()
        {
            string f = QueueFile;
            if (!File.Exists(f)) return;
            string flight = null, save = null; bool quit = false;
            try
            {
                foreach (var raw in File.ReadAllLines(f))
                {
                    string l = raw.Trim(); if (l.Length == 0 || l[0] == '#') continue;
                    int eq = l.IndexOf('='); if (eq < 0) continue;
                    string k = l.Substring(0, eq).Trim(), v = l.Substring(eq + 1).Trim();
                    if (k == "flight") flight = v; else if (k == "save") save = v;
                    else if (k == "quit_at_end") quit = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
                File.Delete(f);      // consumed: it runs once, a crash cannot start it again
            }
            catch (Exception e) { Glue.Warn("queue.txt: " + e.Message); return; }
            if (string.IsNullOrEmpty(flight) || flight.IndexOfAny(new[] { '/', '\\' }) >= 0 || flight.Contains(".."))
            { Glue.Warn("queue.txt names no usable flight (a file name from the flights folder)"); return; }
            qFlight = flight; qSave = save; qQuit = quit; qPending = true; qSince = Time.realtimeSinceStartup; menuSince = 0;
            Glue.Info("queued flight " + flight + (save != null ? " save " + save : "") + (quit ? " (closes the game at the end)" : "") + ": starts at the main menu");
            Glue.Event("queued " + flight);
            Ui.Toast("Crucible: queued flight " + flight + " starts at the main menu", 8);
        }

        void WriteQueue()
        {
            try
            {
                File.WriteAllLines(QueueFile, new[] {
                    "# Crucible: a flight to run once at the next game start (made by the Flights tab)",
                    "flight=" + selFlight, "save=" + (selSave ?? ""), "quit_at_end=" + (quitAtEnd ? "true" : "false") });
                message = "Queued: " + selFlight + " will run at the next game start (queue.txt).";
            }
            catch (Exception e) { message = "Cannot write queue.txt: " + e.Message; }
        }

        // ------------------------------------------------------------------ per frame

        public void Tick()
        {
            if (qPending) Safe.Run(Name, "queue", QueueStep);
            runner.Tick();
        }

        void QueueStep()
        {
            float now = Time.realtimeSinceStartup;
            if (G.State == GameState.MainMenu) { if (menuSince == 0) menuSince = now; }
            else menuSince = 0;
            if (menuSince != 0 && now - menuSince > 8)
            {
                qPending = false;
                string err = runner.Begin(Path.Combine(Paths.Flights, qFlight), qSave, qQuit);
                if (err != null) { Glue.Warn("queued flight not started: " + err); Ui.Toast("Crucible: queued flight not started: " + err, 15); message = err; if (qQuit) Application.Quit(); }
                else bannerUntil = float.MaxValue;
            }
            else if (now - qSince > 900) { qPending = false; Glue.Warn("queued flight: no main menu in 15 min, dropped"); if (qQuit) Application.Quit(); }
        }

        public void Gui()
        {
            if (!runner.Running && Time.realtimeSinceStartup > bannerUntil) return;
            if (runner.Running) bannerUntil = Time.realtimeSinceStartup + 20;
            GUI.Label(new Rect(Screen.width / 2 - 250, 4, 500, 24), runner.Running
                ? "Crucible: FLIGHT RUNNING - saving is off until it ends"
                : "Crucible: flight over (" + runner.LastSummary + ") - saving is on again");
        }

        // ------------------------------------------------------------------ tab

        void Refresh()
        {
            flights.Clear(); about.Clear(); campaigns.Clear(); saves.Clear();
            try
            {
                if (Directory.Exists(Paths.Flights))
                    foreach (var f in Directory.GetFiles(Paths.Flights, "*.txt").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string n = Path.GetFileName(f); flights.Add(n);
                        string first = File.ReadLines(f).FirstOrDefault(l => l.Trim().StartsWith("#")) ?? "";
                        about[n] = first.TrimStart('#', ' ');
                    }
            }
            catch (Exception e) { Glue.Warn("flights folder: " + e.Message); }
            try { if (Directory.Exists(SavesDir)) campaigns = Directory.GetDirectories(SavesDir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(); }
            catch (Exception e) { Glue.Warn("saves folder: " + e.Message); }
            if (selFlight != "" && !flights.Contains(selFlight)) selFlight = "";
            if (selFlight == "" && flights.Count > 0) selFlight = flights[0];
            if (selCampaign != "" && !campaigns.Contains(selCampaign)) selCampaign = "";
            ListSaves();
        }

        void ListSaves()
        {
            saves.Clear();
            if (selCampaign == "") return;
            try
            {
                string d = Path.Combine(SavesDir, selCampaign);
                if (Directory.Exists(d))
                    saves = Directory.GetFiles(d, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { }
        }

        bool NeedsSave(string flight)
        {
            try { return File.ReadAllText(Path.Combine(Paths.Flights, flight)).Contains("$SAVE"); } catch { return false; }
        }

        void Draw()
        {
            GUILayout.Label("Test flights. While one runs, saving is blocked (lifted when it ends, fails or is stopped).");
            if (runner.Running)
            {
                GUILayout.Label("Running: " + runner.Name + (runner.SaveName != "" ? "  (save " + runner.SaveName + ")" : ""));
                GUILayout.Label(runner.Status);
                GUILayout.Label(string.Format(Inv, "ok {0}   failed {1}   skipped {2}", runner.Ok, runner.Failed, runner.Skipped));
                if (GUILayout.Button("Stop the flight")) runner.Stop("stopped from the Flights tab");
                Steps();
                return;
            }

            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.Width(260));
            GUILayout.Label("Flight");
            scrollFlights = GUILayout.BeginScrollView(scrollFlights, GUILayout.Height(150));
            foreach (var f in flights) if (GUILayout.Toggle(selFlight == f, f, "Button")) selFlight = f;
            GUILayout.EndScrollView();
            if (about.TryGetValue(selFlight ?? "", out var d) && d.Length > 0) GUILayout.Label(d);
            GUILayout.EndVertical();

            GUILayout.BeginVertical(GUILayout.Width(260));
            GUILayout.Label("Save (used for $SAVE)" + (selFlight != "" && !NeedsSave(selFlight) ? " - not needed" : ""));
            scrollSaves = GUILayout.BeginScrollView(scrollSaves, GUILayout.Height(150));
            foreach (var c in campaigns)
            {
                if (GUILayout.Toggle(selCampaign == c, c, "Button") && selCampaign != c) { selCampaign = c; selSave = ""; ListSaves(); }
                if (selCampaign == c)
                    foreach (var s in saves) if (GUILayout.Toggle(selSave == c + "/" + s, "    " + s, "Button")) selSave = c + "/" + s;
            }
            GUILayout.EndScrollView();
            GUILayout.Label("Chosen: " + (selSave == "" ? "-" : selSave));
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            quitAtEnd = GUILayout.Toggle(quitAtEnd, "Close the game at the end (also after a failure)");
            GUILayout.BeginHorizontal();
            GUI.enabled = selFlight != "";
            if (GUILayout.Button("Run now")) Run();
            if (GUILayout.Button("Queue for next start")) { if (NeedsSave(selFlight) && selSave == "") message = "This flight needs a save: choose one."; else WriteQueue(); }
            GUI.enabled = true;
            if (GUILayout.Button("Refresh lists")) Refresh();
            GUILayout.EndHorizontal();
            if (message.Length > 0) GUILayout.Label(message);
            if (runner.LastSummary.Length > 0) { GUILayout.Label("Last flight: " + runner.LastSummary); Steps(); }
        }

        void Run()
        {
            string err = runner.Begin(Path.Combine(Paths.Flights, selFlight), selSave, quitAtEnd);
            message = err ?? "";
            if (err != null) Ui.Toast("Flight not started: " + err, 8);
        }

        void Steps()
        {
            scrollSteps = GUILayout.BeginScrollView(scrollSteps, GUILayout.Height(160));
            foreach (var s in runner.Recent) GUILayout.Label(s);
            GUILayout.EndScrollView();
        }
    }
}
