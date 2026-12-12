using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Crucible.Core
{
    // Scene loads, game state, marks and every mod's exceptions, as C# events for the parts and rows in events.csv
    // (t_real,frame,load,game_state,kind,detail) and exceptions.csv.
    //
    // How loads / states are seen (all through Bindings, nothing patched):
    //  - game state: GameManager.Instance.Game.GlobalGameState.GetState(), polled 10x a second, and at once from the game's
    //    GameStateChangedMessage (persistent MessageCenter subscription, so it survives the game's per-load Shutdown).
    //  - a load runs while Game.SaveLoadManager.IsLoading (save loads, reverts) or the state is Loading / WarmUpLoading
    //    (going back to the space centre, the start-up load). GameLoadFinishedMessage triggers an immediate check.
    //    The load ends once neither holds and the state is a real scene (or 5 s later at most). The start-up load
    //    ("boot") is timed from game start, though its load_start row is written when Crucible starts.
    public static class Events
    {
        public static int LoadNumber { get; private set; }
        public static string GameState { get; private set; } = "";
        public static bool Loading { get; private set; }
        // The number a thing created NOW belongs to: while a load runs it is born into the next one (Kaizen counts loads from the
        // unload; LoadNumber only rises when the load has finished). Inside the load_start handlers it is still the old load.
        public static int BirthLoad => LoadNumber + (Loading && !startingLoad ? 1 : 0);
        static bool startingLoad;

        // Seconds since the game started (same clock as Time.realtimeSinceStartup); safe from any thread.
        public static double TReal => Clock.Now - clock0 + real0;
        // Frame number of the last frame the host saw; safe from any thread.
        public static int Frame { get; private set; }

        public static event Action<string> SceneLoadStarted;              // from (state before the load, or "boot")
        public static event Action<string, double> SceneLoadFinished;     // to, seconds
        public static event Action<string, string> GameStateChanged;      // old, now
        public static event Action<string> Marked;                        // label
        public static event Action<string, string, string, string> ExceptionSeen;   // type, message, stack, mod

        static double clock0, real0;
        static CsvLog events, exceptions;

        // bindings
        static PropertyInfo pInstance, pGame, pMessages, pGlobalState, pSaveLoad, pIsLoading, pCurrentState;
        static MethodInfo mGetState, mSubscribe;
        static Type tStateMsg, tLoadMsg, tAction;
        static int subscribedTo;            // identity hash of the MessageCenter we subscribed to (never the object)
        static bool bindingsOk;

        // load tracking
        static bool inLoad; static double loadStart, loadEndSeen = -1; static string lastScene = "boot";
        static double nextPoll; static int marks;

        // exceptions from any thread
        struct Seen { public string Condition, Stack; public double T; }
        static readonly Queue<Seen> queue = new Queue<Seen>();
        static int dropped;
        static readonly Dictionary<string, int> signatures = new Dictionary<string, int>();

        internal static void Init()
        {
            clock0 = Clock.Now; real0 = Time.realtimeSinceStartupAsDouble; Frame = Time.frameCount;
            events = Session.Csv("events", "t_real,frame,load,game_state,kind,detail");
            exceptions = Session.Csv("exceptions", "t_real,load,mod,type,message,first_frame_of_stack");
            Safe.Run("Core", "events.bind", Bind);
            if (Cfg.Bool("core.exceptions", true)) Application.logMessageReceivedThreaded += OnLog;
            Note("start", "session " + Session.Id);
        }

        internal static void Stop()
        {
            Application.logMessageReceivedThreaded -= OnLog;
        }

        static void Bind()
        {
            const string P = "Core";
            var gm = Bindings.Type(P, "KSP.Game.GameManager", false);
            var gi = Bindings.Type(P, "KSP.Game.GameInstance", false);
            var gsm = Bindings.Type(P, "KSP.Game.GameStateMachine", false);
            var slm = Bindings.Type(P, "KSP.Game.SaveLoadManager", false);
            var mc = Bindings.Type(P, "KSP.Messages.MessageCenter", false);
            var mcm = Bindings.Type(P, "KSP.Messages.MessageCenterMessage", false);
            tStateMsg = Bindings.Type(P, "KSP.Messages.GameStateChangedMessage", false);
            tLoadMsg = Bindings.Type(P, "KSP.Messages.GameLoadFinishedMessage", false);
            pInstance = Bindings.Property(P, gm, "Instance", gm, false);
            pGame = Bindings.Property(P, gm, "Game", gi, false);
            pGlobalState = Bindings.Property(P, gi, "GlobalGameState", gsm, false);
            pSaveLoad = Bindings.Property(P, gi, "SaveLoadManager", slm, false);
            pMessages = Bindings.Property(P, gi, "Messages", mc, false);
            mGetState = Bindings.Method(P, gsm, "GetState", Type.EmptyTypes, null, false);
            pIsLoading = Bindings.Property(P, slm, "IsLoading", null, false);
            pCurrentState = Bindings.Property(P, tStateMsg, "CurrentState", null, false);
            if (mcm != null)
            {
                tAction = typeof(Action<>).MakeGenericType(mcm);
                mSubscribe = Bindings.Method(P, mc, "Subscribe", new[] { typeof(Type), tAction, typeof(bool), typeof(bool) }, null, false);
            }
            bindingsOk = pInstance != null && pGame != null && pGlobalState != null && mGetState != null;
            if (!bindingsOk) Log.Warn(P, "game state bindings missing: game_state / loads will not be logged");
        }

        // Host Update.
        internal static void Tick()
        {
            Frame = Time.frameCount;
            DrainExceptions();
            if (!bindingsOk) return;
            double now = Clock.Now;
            if (now < nextPoll) return;
            nextPoll = now + 0.1;
            Poll();
        }

        static void Poll()
        {
            object game = Safe.Get("Core", "events.game", () => pGame.GetValue(pInstance.GetValue(null)));
            string state = "";
            bool saveLoading = false;
            if (game != null)
            {
                Safe.Run("Core", "events.state", () =>
                {
                    var sm = pGlobalState.GetValue(game);
                    if (sm != null) state = mGetState.Invoke(sm, null)?.ToString() ?? "";
                    if (pSaveLoad != null && pIsLoading != null)
                    {
                        var sl = pSaveLoad.GetValue(game);
                        if (sl != null) saveLoading = (bool)pIsLoading.GetValue(sl);
                    }
                });
                Safe.Run("Core", "events.subscribe", () => Subscribe(game));
            }
            SetState(state);
            Loading = saveLoading || state == "Loading" || state == "WarmUpLoading";
            double now = TReal;
            if (Loading)
            {
                loadEndSeen = -1;
                if (!inLoad)
                {
                    string from = lastScene;
                    inLoad = true; loadStart = from == "boot" ? 0 : now;     // the start-up load counts from game start
                    Note("load_start", from);
                    startingLoad = true;
                    try { Raise("load_start", SceneLoadStarted, h => h(from)); } finally { startingLoad = false; }
                }
            }
            else if (inLoad)
            {
                if (loadEndSeen < 0) loadEndSeen = now;
                if (Scene(state) || now - loadEndSeen > 5)
                {
                    inLoad = false;
                    LoadNumber++;
                    double secs = loadEndSeen - loadStart;
                    loadEndSeen = -1;
                    string to = state;
                    Note("load_end", to + " " + secs.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " s");
                    Raise("load_end", SceneLoadFinished, h => h(to, secs));
                }
            }
            if (!inLoad && Scene(state)) lastScene = state;
        }

        static bool Scene(string s) => s != "" && s != "Invalid" && s != "Loading" && s != "WarmUpLoading";

        static void SetState(string now)
        {
            if (now == GameState || now == "") return;
            string old = GameState;
            GameState = now;
            Note("state", (old == "" ? "-" : old) + " -> " + now);
            Raise("state", GameStateChanged, h => h(old, now));
        }

        // Persistent subscriptions (they survive MessageCenter.Shutdown at each load); redone if the MessageCenter changes.
        // The MessageCenter may exist before it is ready (its tables not built yet): not-ready is retried quietly every poll,
        // is never an error, and success is logged once per MessageCenter.
        static FieldInfo fMcSubs; static bool fMcLooked;
        static int stateDoneFor, loadDoneFor;     // identity hash of the MessageCenter each message type is subscribed on
        static bool McReady(object mc)
        {
            if (mc is UnityEngine.Object uo && !uo) return false;                       // destroyed
            if (!fMcLooked)
            {
                fMcLooked = true;
                fMcSubs = Bindings.Field("Core", mc.GetType(), "_subscriptions", null, false);
            }
            if (fMcSubs != null && fMcSubs.GetValue(mc) == null) return false;           // tables not built yet
            return true;
        }

        static void Subscribe(object game)
        {
            if (mSubscribe == null || pMessages == null || tAction == null) return;
            object mc;
            try { mc = pMessages.GetValue(game); } catch (TargetInvocationException) { return; }   // not ready
            if (mc == null || !McReady(mc)) return;
            int id = RuntimeHelpers.GetHashCode(mc);
            if (id == subscribedTo) return;
            var flags = BindingFlags.NonPublic | BindingFlags.Static;
            try
            {
                if (tStateMsg != null && stateDoneFor != id)
                {
                    mSubscribe.Invoke(mc, new object[] { tStateMsg, Delegate.CreateDelegate(tAction, typeof(Events).GetMethod(nameof(OnStateMessage), flags)), false, true });
                    stateDoneFor = id;
                }
                if (tLoadMsg != null && loadDoneFor != id)
                {
                    mSubscribe.Invoke(mc, new object[] { tLoadMsg, Delegate.CreateDelegate(tAction, typeof(Events).GetMethod(nameof(OnLoadMessage), flags)), false, true });
                    loadDoneFor = id;
                }
            }
            catch (TargetInvocationException e) when (e.InnerException is NullReferenceException)
            {
                return;     // game's MessageCenter not ready yet: try again next poll, quietly
            }
            subscribedTo = id;
            Log.Info("Core", "subscribed to the game's state / load messages");
        }

        static void OnStateMessage(object msg)
        {
            Safe.Run("Core", "events.state_msg", () =>
            {
                if (pCurrentState != null && msg != null) SetState(pCurrentState.GetValue(msg)?.ToString() ?? "");
            });
        }

        static void OnLoadMessage(object msg)
        {
            Safe.Run("Core", "events.load_msg", () => { nextPoll = 0; Poll(); });
        }

        // A mark in every log (hotkey, Status tab, flights). Empty label -> "mark N".
        public static void Mark(string label)
        {
            marks++;
            if (string.IsNullOrEmpty(label)) label = "mark " + marks;
            Note("mark", label);
            Raise("mark", Marked, h => h(label));
            Ui.Toast("Crucible: " + label, 2);
        }

        // A row in events.csv (parts use it for their own kinds, e.g. "flight").
        public static void Note(string kind, string detail)
        {
            events?.Row(TReal.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture), Frame, LoadNumber, GameState, kind, detail);
        }

        static void Raise<T>(string site, T handlers, Action<T> call) where T : Delegate
        {
            if (handlers == null) return;
            foreach (var d in handlers.GetInvocationList())
            {
                var h = (T)d;
                Safe.Run(Parts.PartOf(d), "event." + site, () => call(h));
            }
        }

        static void OnLog(string condition, string stack, LogType type)
        {
            if (type != LogType.Exception || condition == null || condition.StartsWith(Log.Prefix)) return;
            lock (queue)
            {
                if (queue.Count >= 5000) { dropped++; return; }
                queue.Enqueue(new Seen { Condition = condition, Stack = stack ?? "", T = TReal });
            }
        }

        static void DrainExceptions()
        {
            int n = 0;
            while (n++ < 200)
            {
                Seen s;
                lock (queue)
                {
                    if (queue.Count == 0) break;
                    s = queue.Dequeue();
                }
                Safe.Run("Core", "events.exception", () => OnException(s));
            }
            if (dropped > 0) { Log.Warn("Core", dropped + " exceptions not logged (queue full)"); dropped = 0; }
        }

        static void OnException(Seen s)
        {
            string cond = s.Condition, type = "Exception", msg = cond;
            int colon = cond.IndexOf(": ");
            if (colon > 0 && cond.IndexOf(' ') >= colon) { type = cond.Substring(0, colon); msg = cond.Substring(colon + 2); }
            string first = "";
            foreach (string l in s.Stack.Split('\n')) { if (l.Trim() != "") { first = l.Trim(); break; } }
            string mod = Mods.FromStack(s.Stack);
            exceptions.Row(s.T.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture), LoadNumber, mod, type, msg, first);
            string sig = type + "|" + first;
            signatures.TryGetValue(sig, out int count);
            if (signatures.Count < 10000) signatures[sig] = count + 1;
            if (count < 3) Note("exception", mod + ": " + type + ": " + msg);
            Raise("exception", ExceptionSeen, h => h(type, msg, s.Stack, mod));
        }
    }
}
