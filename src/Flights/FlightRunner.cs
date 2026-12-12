using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Crucible.Core;
using KSP.Game;
using KSP.Sim;
using KSP.Sim.impl;
using UnityEngine;

namespace Crucible.Flights
{
    // Runs one flight file: one command at a time, in order ('#' = comment). Commands are listed in docs/flights.md.
    // Ported from KzTest's Runner. Differences: no fido / static / drain / explode; the heap census and the profiler are
    // other parts of Crucible, called by reflection (skipped with a note when that part is not installed); results go to the
    // session folder (flight-<name>.txt, flight.csv, events.csv); saving is blocked only while this runs.
    internal sealed class FlightRunner
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static double MaxFlightSeconds => Cfg.Num("flights.max_hours", 3) * 3600;      // a flight not finished by then is stopped

        // ---- what the UI shows
        internal bool Running;
        internal string Name = "", SaveName = "", Status = "";
        internal int StepNo => at + 1;
        internal int StepCount => lines == null ? 0 : lines.Length;
        internal string CurrentLine => lines != null && at >= 0 && at < lines.Length ? lines[at] : "";
        internal int Ok, Failed, Skipped;
        internal readonly List<string> Recent = new List<string>();      // last step results, newest last
        internal string LastSummary = "";

        string[] lines; int at = -1;
        string cmd; string[] a; float cmd_at; int phase; double cmd_ut;
        float started, next_look, text_until;
        bool quitAtEnd, loaded, load_ok, flying_expected, runInBgBefore, stepFail;
        string loadError, stepNote = "";
        float vessel_gone; double profUntil;
        CsvLog csv; StreamWriter txt; TextLog texts;
        readonly List<UnityEngine.InputSystem.InputDevice> off = new List<UnityEngine.InputSystem.InputDevice>();

        // ------------------------------------------------------------------ start / end

        /// <summary>Starts a flight. Returns null when started, else why not.</summary>
        internal string Begin(string flightFile, string save, bool quit)
        {
            if (Running) return "a flight is already running";
            string[] raw;
            try { raw = File.ReadAllLines(flightFile); } catch (Exception e) { return "cannot read " + flightFile + ": " + e.Message; }
            var list = new List<string>();
            foreach (var r in raw)
            {
                string t = r.Trim();
                if (t.Length == 0 || t[0] == '#') continue;
                if (t.Contains("$SAVE"))
                {
                    if (string.IsNullOrEmpty(save)) return "this flight uses $SAVE: choose a save first";
                    t = t.Replace("$SAVE", save);
                }
                list.Add(t);
            }
            if (list.Count == 0) return "the flight has no commands";
            if (!SaveGuard.Begin(out string why)) return "saving cannot be blocked, so no flight runs: " + why;

            lines = list.ToArray(); at = -1; Name = Path.GetFileNameWithoutExtension(flightFile); SaveName = save ?? ""; quitAtEnd = quit;
            Ok = Failed = Skipped = 0; Recent.Clear(); LastSummary = ""; stepFail = false; stepNote = ""; profUntil = 0;
            flying_expected = false; vessel_gone = 0;
            started = Time.realtimeSinceStartup; runInBgBefore = Application.runInBackground; Application.runInBackground = true;
            try
            {
                csv = csv ?? Session.Csv("flight.csv", "step,command,result,detail,seconds,flight");
                txt?.Flush();
                txt = Session.Text("flight-" + Name + ".txt");
                txt.WriteLine(string.Format(Inv, "# flight {0}  save {1}  {2} steps  quit_at_end {3}  started {4:yyyy-MM-dd HH:mm:ss} UTC", Name, SaveName == "" ? "-" : SaveName, lines.Length, quit, DateTime.UtcNow));
                txt.WriteLine("# real_s  step  command  result  detail");
            }
            catch (Exception e) { SaveGuard.End(); Application.runInBackground = runInBgBefore; return "cannot open flight log: " + e.Message; }
            Running = true;
            Status = "running";
            Glue.Info("flight " + Name + ": " + lines.Length + " commands; saving is off until it ends");
            Glue.Event("start " + Name + (SaveName == "" ? "" : " save " + SaveName));
            Next();
            return null;
        }

        /// <summary>Ends the flight (any reason), lifts the save block, writes the summary.</summary>
        internal void End(string reason, bool failed)
        {
            if (!Running) return;
            Running = false;
            try { Deafen(false); } catch (Exception e) { Glue.Warn("input restore: " + e.Message); }
            SaveGuard.End();
            try { texts?.Close(); } catch { } texts = null;
            try { Application.runInBackground = runInBgBefore; } catch { }
            int blocked = SaveGuard.Blocked;
            LastSummary = string.Format(Inv, "{0}: {1} ok, {2} failed, {3} skipped{4}", Name, Ok, Failed, Skipped, failed ? " (" + reason + ")" : "");
            Status = failed ? "failed: " + reason : "finished";
            try
            {
                txt?.WriteLine(string.Format(Inv, "{0,8:0.00}  END  {1}  blocked saves {2}", Time.realtimeSinceStartup - started, LastSummary, blocked));
                txt?.Flush();
            } catch { }
            Glue.Info("flight end - " + LastSummary + "; blocked saves " + blocked + "; saving allowed again");
            Glue.Event("end " + LastSummary + "; blocked saves " + blocked);
            Safe.Run(Glue.Part, "end.toast", () => Ui.Toast("Flight " + LastSummary, 15));
            Safe.Run(Glue.Part, "end.report", () =>
            {
                if (Glue.TryCall("Crucible.Report.Reports", "Write", new object[] { Session.Dir }, out _, out string why)) Glue.Info("report written");
                else Glue.Info("no report written: " + why);
            });
        }

        internal void Stop(string reason)
        {
            if (!Running) return;
            Note("NOT OK", "stopped: " + reason);
            FinishStep(true);
            End(reason, true);
        }

        // ------------------------------------------------------------------ step bookkeeping

        // A note on the running step. kind "NOT OK" makes the step fail (the flight goes on).
        internal void Note(string kind, string detail)
        {
            if (kind == "NOT OK") stepFail = true;
            if (!string.IsNullOrEmpty(detail)) stepNote += (stepNote.Length > 0 ? "; " : "") + detail;
            Glue.Event(string.Format(Inv, "{0} step {1} {2}: {3}", Name, at + 1, kind, detail));
        }

        void FinishStep(bool failedHard)
        {
            if (at < 0 || at >= lines.Length || cmd == null) return;
            string result = failedHard || stepFail ? "fail" : (stepNote.StartsWith("skipped") ? "skip" : "ok");
            if (result == "fail") Failed++; else if (result == "skip") Skipped++; else Ok++;
            double secs = Time.realtimeSinceStartup - cmd_at;
            try { csv?.Row(at + 1, lines[at], result, stepNote, secs, Name); } catch { }
            try { txt?.WriteLine(string.Format(Inv, "{0,8:0.00}  {1,3}  {2}  {3}  {4}", Time.realtimeSinceStartup - started, at + 1, lines[at], result.ToUpperInvariant(), stepNote)); } catch { }
            Recent.Add((at + 1) + " " + lines[at] + " - " + result + (stepNote.Length > 0 ? " (" + stepNote + ")" : ""));
            if (Recent.Count > 12) Recent.RemoveAt(0);
            stepFail = false; stepNote = ""; cmd = null;
        }

        void Next()
        {
            FinishStep(false);
            at++; phase = 0; cmd_at = Time.realtimeSinceStartup; cmd_ut = G.UT;
            if (at >= lines.Length) { End("", false); if (quitAtEnd) Quit(); return; }
            a = lines[at].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); cmd = a[0];
            Status = "step " + (at + 1) + "/" + lines.Length + ": " + lines[at];
        }

        // a failed flight stops at once; with quit_at_end (or a final quit line) the game then closes
        void Fail(string why)
        {
            Glue.Warn("flight FAILED: " + why);
            Note("NOT OK", why);
            FinishStep(true);
            bool quit = quitAtEnd || (lines.Length > 0 && lines[lines.Length - 1] == "quit");
            End(why, true);
            if (quit) Quit();
        }

        void Quit() { Glue.Info("closing the game"); Application.Quit(); }

        // ------------------------------------------------------------------ per frame

        // The game must not hear a stray key (one staged the rocket in the middle of a test, 8 Dec).
        void Deafen(bool on)
        {
            if (!on) { foreach (var d in off) UnityEngine.InputSystem.InputSystem.EnableDevice(d); off.Clear(); return; }
            foreach (var d in UnityEngine.InputSystem.InputSystem.devices)
            {
                if (!d.native || !d.enabled) continue;      // the game's own virtual mouse is left alone
                UnityEngine.InputSystem.InputSystem.DisableDevice(d);
                if (!off.Contains(d)) { off.Add(d); Glue.Info("ignoring input device " + d.name + " until the flight ends"); }
            }
        }

        internal void Tick()
        {
            if (!Running) { if (off.Count > 0) Deafen(false); return; }
            G.Frame();
            float now = Time.realtimeSinceStartup;
            try
            {
                Deafen(true);
                if (now - started > MaxFlightSeconds) { Fail("flight over " + (MaxFlightSeconds / 3600) + " h"); return; }
                if (now < text_until) { if (texts == null) texts = new TextLog(); texts.Tick(now); }
                if (flying_expected && G.State == GameState.FlightView)
                {
                    if (G.Vessel != null) vessel_gone = 0;
                    else if (vessel_gone == 0) vessel_gone = now;
                    else if (now - vessel_gone > 10) { Fail("the craft is gone"); return; }
                }
                if (Step(now)) Next();
            }
            catch (Exception e) { Fail((cmd ?? "?") + ": " + e.Message); Glue.Warn("flight error: " + e); }
        }

        float Num(int i, float def) => a.Length > i && float.TryParse(a[i], NumberStyles.Float, Inv, out float f) ? f : def;
        string Arg(int i) { if (a.Length <= i) throw new Exception("missing argument " + i + " for " + cmd); return a[i]; }

        /// <summary>True when the command is finished.</summary>
        bool Step(float now)
        {
            float t = now - cmd_at;
            string skip = Hooks.Check(cmd);
            if (skip != null) { Note("NOT OK", "skipped: " + skip); return true; }
            var game = G.Game;
            switch (cmd)
            {
                case "menu":
                    if (G.State == GameState.MainMenu && t > 8) return true;
                    if (t > 400) Fail("no main menu");
                    return false;
                case "load": return Load(now, t);
                case "until":
                    {
                        double v = G.Value(Arg(1));
                        if (Test(v, Arg(2), double.Parse(Arg(3), Inv))) { Note("info", "reached at " + v.ToString("0.###", Inv)); return true; }
                        if (t > Num(4, 300)) Fail("timeout: " + lines[at] + ", is " + v.ToString("0.###", Inv));
                        return false;
                    }
                case "expect":
                    {
                        double v = G.Value(Arg(1));
                        bool ok = Test(v, Arg(2), double.Parse(Arg(3), Inv));
                        Note(ok ? "info" : "NOT OK", "is " + v.ToString("0.###", Inv));
                        return true;
                    }
                case "sleep": return t >= Num(1, 1);
                case "usleep":
                    if (t > 1800) Fail("timeout: " + lines[at]);
                    return G.UT - cmd_ut >= Num(1, 1);
                case "warp":
                    {
                        bool ok = game.ViewController.TimeWarp.SetRateIndex((int)Num(1, 0), true);
                        Note(ok ? "info" : "NOT OK", ok ? "warp " + Num(1, 0).ToString("0", Inv) : "lower than asked");
                        return true;
                    }
                case "pause": game.UniverseModel.SetTimePaused(Arg(1) == "on"); return true;
                case "sas":
                    {
                        var v = G.Vessel; if (v == null) { Fail("sas: no craft"); return false; }
                        if (Arg(1) == "off") v.SetAutopilotEnableDisable(false);
                        else { v.SetAutopilotEnableDisable(true); if (!v.SetAutopilotMode((AutopilotMode)Enum.Parse(typeof(AutopilotMode), a[1], true))) Note("NOT OK", "SAS refused " + a[1]); }
                        return true;
                    }
                case "stage": { var v = G.Vessel; if (v == null) { Fail("stage: no craft"); return false; } v.ActivateNextStage(); return true; }
                case "switch":
                    {
                        string name = lines[at].Substring(7).Trim();
                        var v = game.UniverseModel.GetAllVessels().FirstOrDefault(x => x.Name == name);
                        if (v == null) Fail("no craft " + name); else if (!game.ViewController.SetActiveVehicle(v)) Note("NOT OK", "could not switch to " + name);
                        return true;
                    }
                case "revert": return Revert(now, t);
                case "scene": return Scene(now, t);
                case "map": return Map(now, t);
                case "texts": text_until = now + Num(1, 10); return true;
                case "patch":
                    {
                        string err = Detours.Patch(Arg(1), Arg(2));
                        Note(err == null ? "info" : "NOT OK", err ?? "patched " + a[1] + "." + a[2]);
                        return true;
                    }
                case "detours":
                    {
                        var w = Session.Text("detours.txt"); Detours.Dump(w); Note("info", "written detours.txt");
                        return true;
                    }
                case "mark": Events.Mark(a.Length > 1 ? lines[at].Substring(5).Trim() : "flight"); return true;
                case "gc":      // gc LABEL: full GC, then Mono used / reserved - cheap, for a series over many loads
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    Note("info", string.Format(Inv, "{0}: used {1:n0} MB, heap {2:n0} MB", a.Length > 1 ? a[1] : "", UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() / 1048576.0, UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong() / 1048576.0));
                    return true;
                case "heap": return Heap(now, t);
                case "prof": return Prof(now, t);
                case "ui":      // ui TAB | ui off: show the Crucible window on a tab (for screenshots), or hide it
                    Crucible.Core.Ui.Show(a.Length > 1 && a[1] != "off" ? lines[at].Substring(3).Trim() : null); return true;
                case "shot":
                    {
                        string f = Path.Combine(Session.Dir, "shot-" + Arg(1) + ".png"); ScreenCapture.CaptureScreenshot(f); Note("info", f); return true;
                    }
                case "quit":
                    if (phase == 0) { phase = 1; Note("info", "blocked saves " + SaveGuard.Blocked); FinishStep(false); End("", false); Quit(); }
                    return false;
                default: Fail("unknown command: " + lines[at]); return false;
            }
        }

        static bool Test(double v, string op, double n)
        {
            switch (op) { case "<": return v < n; case ">": return v > n; case "<=": return v <= n; case ">=": return v >= n; }
            throw new Exception("comparison " + op + " (use < > <= >=)");
        }

        // ------------------------------------------------------------------ commands that call other parts

        bool Heap(float now, float t)
        {
            string label = Arg(1);
            if (phase == 0)
            {
                if (!Glue.TryCall("Crucible.Leaks.Census", "Run", new object[] { label }, out object job, out string why))
                { Note("info", "skipped: heap census not available (" + why + ")"); return true; }
                if (job == null) { Note("NOT OK", "heap census did not start"); return true; }
                phase = 1;
                return false;
            }
            if (t < 1) return false;
            bool? busy = Glue.TryBusy("Crucible.Leaks.Census", "Busy", "Running", "IsRunning", "Active");
            if (busy != true) return true;
            if (t > 1500) { Fail("heap census not done in 1500 s"); return false; }
            if (now >= next_look) { next_look = now + 30; Status = "step " + (at + 1) + ": heap " + label + " walking, " + t.ToString("0", Inv) + " s"; }
            return false;
        }

        bool Prof(float now, float t)
        {
            double secs = Num(1, 30); string label = Arg(2); bool bg = a.Length > 3 && a[3] == "bg";
            if (phase == 0)
            {
                if (ProfBusy(now)) { if (t > secs + 120) Fail("an earlier prof did not end"); return false; }     // the one before must end first
                if (!Glue.TryCall("Crucible.Recorder.Profiler", "Run", new object[] { secs, label }, out object started, out string why))
                { Note("info", "skipped: profiler not available (" + why + ")"); return true; }
                if (started is bool sb && !sb) { Note("NOT OK", "profiler did not start (already running or off)"); return true; }
                profUntil = now + secs + 3; phase = 1;
                if (bg) return true;
                cmd_at = now; return false;
            }
            if (t < 1) return false;
            if (!ProfBusy(now)) return true;
            if (t > secs + 120) { Note("NOT OK", "profile did not end"); return true; }
            return false;
        }

        bool ProfBusy(float now)
        {
            bool? b = Glue.TryBusy("Crucible.Recorder.Profiler", "Busy", "Running", "IsRunning", "Active");
            return b ?? now < profUntil;
        }

        // ------------------------------------------------------------------ scene commands (ported)

        bool Load(float now, float t)
        {
            var game = G.Game;
            if (t > 300) { Fail("load took over 300 s" + (loadError ?? "")); return false; }
            if (phase == 0)
            {
                string name = lines[at].Substring(cmd.Length).Trim();
                if (name.Length == 0) { Fail("load: which save? (campaign/save, or $SAVE)"); return false; }
                if (name.Contains("..")) { Fail("load: bad save name"); return false; }
                string file = Path.Combine(Application.persistentDataPath, "Saves", "SinglePlayer", name + ".json");
                if (!File.Exists(file)) { Fail("no save " + file); return false; }
                loaded = false; loadError = null; phase = 1; flying_expected = false;
                string campaign = name.Split('/', '\\')[0];
                // as the game's own load menu does it
                game.ResetUniverse(() =>
                {
                    bool ok = game.SaveLoadManager.LoadGameFromFile(file, (ticket, good) => { loaded = true; load_ok = good; try { game.SessionManager.SetActiveCampaignName(campaign); } catch { } });
                    if (!ok) { loaded = true; load_ok = false; }
                });
                return false;
            }
            if (phase == 1)
            {
                if (!loaded) return false;
                if (!load_ok) { Fail("the save did not load"); return false; }
                phase = 2; Note("info", "loaded");
            }
            if (phase == 2) { if (G.State == GameState.FlightView && G.Vessel != null) { phase = 3; cmd_ut = now; } return false; }
            if (now - cmd_ut < 15) return false;       // settle
            flying_expected = true; vessel_gone = 0;
            return true;
        }

        static readonly Dictionary<string, GameState> scenes = new Dictionary<string, GameState> {
            { "ksc", GameState.KerbalSpaceCenter }, { "vab", GameState.VehicleAssemblyBuilder }, { "rd", GameState.ResearchAndDevelopment },
            { "tracking", GameState.Map3DView }, { "mission", GameState.MissionControl }, { "training", GameState.TrainingCenter } };

        // scene NAME [settle_s]: the game's own escape-menu transition (as a player does it), then wait for the state + settle.
        bool Scene(float now, float t)
        {
            var game = G.Game;
            if (!scenes.TryGetValue(a.Length > 1 ? a[1] : "", out var want)) { Fail("scene: one of " + string.Join(" ", scenes.Keys)); return false; }
            if (phase == 0)
            {
                var esc = game.UI.EscapeMenu;
                if (esc == null) { Fail("scene: no escape menu (not in a game?)"); return false; }
                flying_expected = false; phase = 1;
                switch (a[1])
                {
                    case "ksc": esc.TransitionToKSC(); break;            // the Transition* forms skip the collision-course question
                    case "vab": esc.VehicleAssemblyBuilding(); break;
                    case "rd": esc.TransitionToResearchDevelopment(); break;
                    case "tracking": esc.TrackingStation(); break;
                    case "mission": esc.TransitionToMissionControl(); break;
                    case "training": esc.TransitionToTrainingCenter(); break;
                }
                return false;
            }
            if (phase == 1)
            {
                if (G.State == want) { phase = 2; cmd_ut = now; Note("info", a[1] + " reached in " + t.ToString("0.0", Inv) + " s"); }
                else if (t > 180) { Note("NOT OK", "scene " + a[1] + " not reached in 180 s, state " + G.State); return true; }
                return false;
            }
            return now - cmd_ut >= Num(2, 10);
        }

        // map on|off [settle_s]: flight map view as the M key does it.
        bool Map(float now, float t)
        {
            var game = G.Game;
            bool on = a.Length > 1 && a[1] == "on";
            var want = on ? GameState.Map3DView : GameState.FlightView;
            if (phase == 0)
            {
                phase = 1;
                if (on) game.UI.LoadMap(); else game.UI.TransitionAwayFromMapState();
                return false;
            }
            if (phase == 1)
            {
                if (G.State == want) { phase = 2; cmd_ut = now; Note("info", "map " + a[1] + " in " + t.ToString("0.0", Inv) + " s"); }
                else if (t > 60) { Note("NOT OK", "map " + a[1] + " not reached in 60 s, state " + G.State); return true; }
                return false;
            }
            return now - cmd_ut >= Num(2, 5);
        }

        VesselComponent before;
        bool Revert(float now, float t)
        {
            var game = G.Game;
            if (t > 180) { Fail("revert did not finish in 180 s"); return false; }
            if (phase == 0)
            {
                var m = game.Messages.CreateMessage<KSP.Messages.RevertToLaunchMessage>();
                before = G.Vessel; flying_expected = false; phase = 1;
                if (before != null) m.vesselID = before.SimulationObject.GlobalId;
                game.Messages.Publish(m);
                return false;
            }
            if (phase == 1) { if (G.State == GameState.FlightView && G.Vessel != null && !ReferenceEquals(G.Vessel, before)) { phase = 2; cmd_ut = now; Note("info", "reverted"); } return false; }
            if (now - cmd_ut < 15) return false;       // settle
            before = null; flying_expected = true; vessel_gone = 0;
            return true;
        }
    }
}
