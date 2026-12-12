using System;
using Redux.ExtraModTypes;
using UnityEngine;

namespace Crucible.Core
{
    // Redux mod entry. Start order: Paths, Cfg, Session, Bindings (+ versions, Events), Patcher, DetourGuard, the "Crucible"
    // GameObject with CrucibleHost, UI, then every IPart found in this assembly.
    public class Plugin : KerbalMod
    {
        public const string Version = "0.1.0";   // also in swinfo.json (which wins when present)
        static bool started;

        public override void OnInitialized()
        {
            base.OnInitialized();
            if (started) return;
            started = true;
            try
            {
                Paths.Init();
                Cfg.Init();
                Session.Start();
                Bindings.Tick();
                Session.ReadVersions();
                Events.Init();
                Patcher.Init();
                DetourGuard.Init();
                Session.WriteJson();
                var go = new GameObject("Crucible");
                DontDestroyOnLoad(go);
                Host.Go = go;
                go.AddComponent<CrucibleHost>();
                Ui.Init();
                Log.Info("Core", $"started {Version}: session {Session.Id}, logs in {Session.Dir}");
                Parts.StartAll();
                Session.WriteJson();
            }
            catch (Exception e) { Log.Error("Core", "start failed: " + e); }
        }
    }

    // The "Crucible" GameObject (DontDestroyOnLoad). Parts that need their own MonoBehaviours (e.g. execution order
    // extremes) add them to Host.Go.
    public static class Host
    {
        public static GameObject Go { get; internal set; }
    }

    // Drives Core and every part's Tick / LateTick / FixedTick / Gui, each inside Safe.
    public class CrucibleHost : MonoBehaviour
    {
        bool ended;

        void Update()
        {
            try
            {
                Events.Tick();
                Cfg.Poll();
                Bindings.Tick();
                DetourGuard.Tick();
                Ui.Tick();
            }
            catch (Exception e) { Safe.Fault("Core", "update", e); }
            Parts.Tick();
            try { Session.Tick(); } catch (Exception e) { Safe.Fault("Core", "flush", e); }
        }

        void LateUpdate() { Parts.LateTick(); }
        void FixedUpdate() { Parts.FixedTick(); }

        void OnGUI()
        {
            try { Ui.Gui(); } catch (Exception e) { Safe.Fault("Core", "gui", e); }
            Parts.Gui();
        }

        void OnApplicationQuit()
        {
            if (ended) return;
            ended = true;
            Log.Info("Core", "game quitting: closing session " + Session.Id);
            // session.json says clean_exit now, so parts' quit-time work (the report) sees a clean ending; End() rewrites it with "ended".
            try { Session.WriteJson(true); } catch (Exception e) { Log.Error("Core", "session.json: " + e); }
            Parts.StopAll();
            Events.Note("quit", "");
            Events.Stop();
            Patcher.UnpatchAll();
            try { Session.End(true); } catch (Exception e) { Log.Error("Core", "session end: " + e); }
        }
    }
}
