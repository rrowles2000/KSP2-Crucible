using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;
using Crucible.Core;

namespace Crucible.Scan
{
    // The "Scan" tab: scan the game's code (or one mod DLL) with Cecil on a worker thread, results to builds/<build>/.
    // Everything Cecil lives in ScanSubs / ScanHot / ScanRun; this class only touches Core + Unity, and only on the main thread
    // (the worker gets plain strings, and shares progress / summary through the lock below).
    public sealed class ScanPart : IPart
    {
        public string Name { get { return "Scan"; } }

        public static readonly Cfg.Entry[] CfgDefaults =
        {
            new Cfg.Entry("scan.copy_dll", "true", "copy Assembly-CSharp.dll into builds/<build>/ when scanning the game (local only, for a later build diff; ~13 MB per build)"),
        };

        readonly object gate = new object();
        Thread worker;
        string progress = "", title = "", resultText = "", resultDir = "", error = "";
        bool running;
        volatile bool cancel;
        List<string> modDlls = new List<string>();
        bool showMods, showHot;
        Vector2 scroll;

        public void Start()
        {
            Ui.Tab("Scan", 60, Draw);
            RefreshMods();
        }

        public void Stop()
        {
            cancel = true;      // the worker is a background thread: it ends with the game, or at the next check
        }

        void RefreshMods()
        {
            var list = new List<string>();
            try
            {
                string mods = Path.Combine(Paths.Game, "mods");
                if (Directory.Exists(mods))
                    foreach (var d in Directory.GetDirectories(mods))
                        foreach (var f in Directory.GetFiles(d, "*.dll"))
                            list.Add(f);
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) { Log.Warn("Scan", "mod list: " + e.Message); }
            modDlls = list;
        }

        void Draw()
        {
            bool busy; string prog, ttl, res, dir, err;
            lock (gate) { busy = running; prog = progress; ttl = title; res = resultText; dir = resultDir; err = error; }
            GUILayout.Label("Reads the game's code (no game objects touched) and lists LEADS: subscriptions that are never let go, and costly per-frame code. Not proofs - read the method.");
            GUI.enabled = !busy;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Scan game code", GUILayout.Height(26))) StartScan(Path.Combine(Paths.Managed, "Assembly-CSharp.dll"), true);
            if (GUILayout.Button(showMods ? "Hide mod list" : "Scan a mod DLL...", GUILayout.Height(26))) { showMods = !showMods; if (showMods) RefreshMods(); }
            GUILayout.EndHorizontal();
            if (showMods)
            {
                foreach (var f in modDlls)
                {
                    string rel = f.StartsWith(Paths.Game) ? f.Substring(Paths.Game.Length).TrimStart('/', '\\') : f;
                    if (GUILayout.Button(rel, GUILayout.Height(20))) { showMods = false; StartScan(f, false); }
                }
                if (modDlls.Count == 0) GUILayout.Label("(no DLLs found under mods/)");
            }
            GUI.enabled = true;
            if (busy)
            {
                GUILayout.Label("Scanning " + ttl + ": " + prog);
                if (GUILayout.Button("Cancel")) cancel = true;
            }
            else if (err != "") GUILayout.Label("Scan failed: " + err);
            if (res != "")
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(showHot ? "Show subscriptions" : "Show costly code")) showHot = !showHot;
                if (dir != "" && GUILayout.Button("Open folder")) Application.OpenURL("file:///" + dir.Replace('\\', '/').TrimStart('/'));
                GUILayout.EndHorizontal();
                string[] parts = res.Split(new[] { "\n#HOT#\n" }, StringSplitOptions.None);
                scroll = GUILayout.BeginScrollView(scroll, GUILayout.MinHeight(220));
                GUILayout.Label(showHot && parts.Length > 1 ? parts[1] : parts[0]);
                GUILayout.EndScrollView();
            }
        }

        void StartScan(string dll, bool isGame)
        {
            lock (gate)
            {
                if (running) return;
                running = true; cancel = false; error = ""; progress = "starting"; title = Path.GetFileName(dll);
            }
            // everything the worker needs is read here, on the main thread
            string managed = Paths.Managed, builds = Paths.Builds, build = Session.BuildId;
            bool copy = Cfg.Bool("scan.copy_dll", true);
            string name = Path.GetFileNameWithoutExtension(dll);
            string modName = isGame ? "" : Path.GetFileName(Path.GetDirectoryName(dll)) + "-" + name;
            string outDir = Path.Combine(builds, build);
            string prefix = isGame ? "scan" : "scan-mod-" + modName;
            Log.Info("Scan", "scan of " + dll + " started -> " + outDir);
            worker = new Thread(() => Work(dll, isGame, managed, outDir, prefix, copy)) { IsBackground = true, Name = "Crucible.Scan" };
            worker.Start();
        }

        // Worker thread: no Unity API here except Log (Debug.Log is allowed off the main thread).
        void Work(string dll, bool isGame, string managed, string outDir, string prefix, bool copy)
        {
            try
            {
                if (!File.Exists(dll)) throw new FileNotFoundException(dll);
                Directory.CreateDirectory(outDir);
                if (isGame && copy)
                {
                    string dest = Path.Combine(outDir, "Assembly-CSharp.dll");
                    if (!File.Exists(dest)) { SetProgress("copying Assembly-CSharp.dll"); File.Copy(dll, dest); }
                }
                var sum = ScanRun.Run(dll, managed, outDir, prefix, isGame, SetProgress, () => cancel);
                string text = sum.Subs + "\n#HOT#\n" + sum.Hot;
                lock (gate) { resultText = text; resultDir = outDir; }
                Log.Info("Scan", string.Format("done in {0:0.0} s: {1} subscription sites, {2} leads ({3} classes never let go), {4} costly-code rows -> {5}",
                    sum.Seconds, sum.Sites, sum.Leads, sum.NeverClasses, sum.HotRows, outDir));
            }
            catch (Exception e)
            {
                lock (gate) error = e.Message;
                Log.Error("Scan", "scan failed: " + e);
            }
            finally
            {
                lock (gate) running = false;
            }
        }

        void SetProgress(string s) { lock (gate) progress = s; }
    }
}
