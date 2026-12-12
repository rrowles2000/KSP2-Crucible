# KSP2-Crucible - design contract (v0.1)

Crucible is a self-contained debugging mod for KSP2 Redux mod developers. It RECORDS what the game and every mod do
(frame cost, scene loads, exceptions, memory, leaks, subscriptions), RUNS repeatable test flights, SCANS the game's code,
and BOILS it all down ("crucible") into plain verdicts that name the mod responsible, in an in-game window and one
self-contained HTML report. No AI, no Python, nothing to install beyond the mod folder.

This file is the contract every part is built against. Change it only deliberately; parts must not invent their own
conventions for config, logs, hooks or UI.

## Hard rules
1. **Observe only.** Crucible never changes game behaviour. Harmony prefix/postfix only, prefixes always return true
   (never skip the original), no transpilers, no IL-offset dependence, no writes to game fields. Exceptions:
   (a) DetourGuard repairs a Harmony 2.3.6 detour fault (needed for any patch to work, `core.detour_guard`);
   (b) during a test flight only, saving is blocked (protects the player's saves; documented).
2. **No game code or assets in the repo.** No decompiled source, no game DLLs. Mono.Cecil.dll (MIT) is shipped in lib/.
3. **No personal paths.** Everything relative to the game folder / mod folder, found at run time.
4. **Every recorder has a switch** in crucible.cfg; heavy ones are off by default. Idle cost when everything default:
   < 0.1 ms/frame.
5. **Never break the game.** Every hook, Update and coroutine body is wrapped (Safe.Run); a part that throws repeatedly
   switches itself off and says so. A missing hook disables only the recorder that needs it.
6. **Survive game snapshots.** Every game member is reached through `Bindings` (resolved at start: by name, then by
   shape). Nothing reads a game `const` at compile time (use reflection: `GetRawConstantValue`).
7. **Hold nothing.** Never keep game objects in long-lived fields/lists/closures - keep IDs, type names, identity hashes.
   Scratch collections are cleared after use.
8. **Coexist.** Kaizen, PerfLog, KzTest may be installed alongside: Crucible uses its own Harmony id ("crucible"), its own
   files, its own GameObject, and does not depend on any of them. PerfLog's thread sampler and Crucible's must not run at
   the same time (sampler off by default; check for another sampler by class name before starting).
9. **Unity rule:** never Harmony-patch engine-called methods (Update / LateUpdate / FixedUpdate / OnGUI of MonoBehaviours)
   - it breaks them (NRE every call). Patch the game methods they call instead.
10. C# language version 9, target the game's Mono (.NET 4.x profile): `string.Split(char)` etc. are fine with -nostdlib +
    the game's own mscorlib, but avoid APIs missing from Unity's Mono (System.Text.Json, Span-heavy APIs). JSON: write by hand.

## Layout
```
Crucible/
  swinfo.json            Redux/SpaceWarp mod info (mod_id "Crucible", main_assembly Crucible.dll)
  build.sh               Linux: mono csc against the installed game. PARTS="Core Recorder" builds a subset (for checks)
  build.ps1              Windows: same with the game's / any csc (documented in docs/building.md)
  Crucible.csproj        for IDEs (references <GamePath>/KSP2_x64_Data/Managed/*.dll via GamePath property)
  lib/Mono.Cecil.dll     shipped; loaded on demand via AppDomain.AssemblyResolve (Core/Paths.cs)
  flights/*.txt          shipped test flights (installed with the mod)
  src/Core/              plugin entry, config, session/logs, events, bindings, mod attribution, patcher, UI shell, DetourGuard
  src/Recorder/          frame breakdown, hitches, GPU wait, memory, VRAM, script sampler (from PerfLog)
  src/Leaks/             message subscriptions, update lists, input bindings, heap census, old craft (from Kaizen Life/Bus/Strays + KzTest HeapCensus)
  src/Flights/           test-flight runner (from KzTest Runner)
  src/Scan/              Cecil scans of the game's code: subscriptions never let go, costly per-frame code, build diff
  src/Report/            digests + the HTML report + compare two sessions
  docs/                  user docs (README links here)
  tests/                 offline checks (no game)
```
Namespace per folder: `Crucible.Core`, `Crucible.Recorder`, `Crucible.Leaks`, `Crucible.Flights`, `Crucible.Scan`,
`Crucible.Report`. Parts may use Core; parts never reference each other directly EXCEPT through Core's interfaces/events
(so any part can be dropped from the build with PARTS=).

## Installed layout (in the game)
```
<game>/mods/Crucible/Crucible.dll, swinfo.json, crucible.cfg (made with defaults + comments on first start, never overwritten),
                    lib/Mono.Cecil.dll, flights/*.txt,
                    logs/<session>/...       one folder per game start, session = yyyyMMdd-HHmmss
                    builds/<build>/          saved per game build: Assembly-CSharp.dll copy (local only, for build diff), scan results
                    queue.txt                a flight queued to run on next start
```
Old sessions: keep the newest `core.keep_sessions` (20) folders, delete older ones at start (only folders matching the pattern).

## Core API (src/Core) - what parts may use
- `Plugin : Redux.ExtraModTypes.KerbalMod` - OnInitialized: Paths, Cfg, Session, Bindings, Patcher, DetourGuard, then
  creates GameObject "Crucible" (DontDestroyOnLoad) with `CrucibleHost` (MonoBehaviour: drives Update/LateUpdate/OnGUI for
  all parts), then calls every `IPart` found by reflection in the assembly (so PARTS= subsets just work).
- `interface IPart { string Name {get;} void Start(); void Stop(); }` + optional `IUpdate { void Tick(); }`,
  `ILateUpdate { void LateTick(); }`, `IFixed { void FixedTick(); }`, `IGui { void Gui(); }` (called by CrucibleHost, each
  inside Safe.Run). Parts are plain classes with a public parameterless constructor. Parts that need execution order
  extremes (Recorder's frame brackets) may add their own MonoBehaviours to `Host.Go`.
  **Name clash:** the game has global-namespace `IUpdate` / `ILateUpdate` interfaces, which win over a file-top
  `using Crucible.Core;`. Put `using Crucible.Core;` INSIDE your `namespace Crucible.X { ... }` block (or write
  `Crucible.Core.IUpdate`), otherwise you get CS0535 "does not implement IUpdate.OnUpdate(float)".
- `Paths`: `Game`, `Managed`, `Mod` (the mod folder), `Logs`, `Builds`, `Flights`. AssemblyResolve for lib/*.dll.
- `Cfg`: `bool Bool(string key, bool def)`, `double Num(string key, double def)`, `string Str(string key, string def)`.
  File crucible.cfg: `key=value`, `#` comments, sections are just key prefixes (`recorder.sampler.enabled=false`).
  Re-read when the file changes (checked every 2 s, cheap stat); `event Action Changed`. Every key a part reads must also
  be listed in `Cfg.Defaults` (one table, with a one-line comment each) - it is what writes the default file and the docs.
  As built: `Cfg.Defaults` holds Core's keys; a part lists its own in a field on any of its classes,
  `public static readonly Cfg.Entry[] CfgDefaults = { new Cfg.Entry("recorder.enabled", "true", "comment"), ... };`,
  collected into `Cfg.Defaults` by reflection at start (so parts never edit Core and PARTS= subsets list only their keys).
  An existing crucible.cfg is never rewritten; keys it lacks are appended with their comments. Also `Cfg.Set(key, value)`
  (rewrites the line in place, keeps comments / CRLF), `Cfg.Add(key, value, comment)` (run time; Recorders.Register uses it).
  Reading a key that is not listed logs one warning.
- `Session`: `Id`, `Dir`, `Started` (UTC), `Versions` (ReduxVersion via VersionID.VERSION_TEXT reflection, Channel, Unity
  `Application.unityVersion`, GameAssemblyMvid, GameAssemblySha256 (first 12 hex), CrucibleVersion, OS, mod list with versions
  from mods/*/swinfo.json). Writes `session.json` at start (and updates `ended`, `clean_exit` on quit).
  `Session.BuildId` = `<VERSION_TEXT>_<sha12>` - the folder name to use under `builds/`.
  `Session.Csv(string name, string header)` -> `CsvLog` (Row(params object[]) with invariant culture, flushed every 1 s
  by Core, closed on quit). `Session.Text(string name)` -> StreamWriter (append, flushed by Core).
- `Log`: `Info(part, msg)`, `Warn`, `Error` -> Player.log lines `[Crucible.<Part>] msg` (Error also counted per part).
- `Safe.Run(string part, string site, Action a)` and `Safe.Get<T>(...)`: catch, count per site, log the first 3 per site
  with stack, then every 100th; a site with > 50 errors in 10 s disables its part (`Parts.Disable(name, reason)`).
- `Events` (static, main thread): `LoadNumber` (int, +1 at each scene load finished), `GameState` (string),
  `SceneLoadStarted(string from)`, `SceneLoadFinished(string to, double seconds)`, `GameStateChanged(string old, string now)`,
  `Mark(string label)` (from hotkey or flights), `ExceptionSeen(string type, string message, string stack, string mod)`.
  As built: `Events.Mark(label)` is the method that adds a mark (empty label -> "mark N"); the C# event it raises is
  `Events.Marked(string label)`. Also `Events.Note(kind, detail)` (a row in events.csv - e.g. Flights' "flight"),
  `Events.Loading` (bool), `Events.TReal` (s since game start, any thread - use it for t_real columns), `Events.Frame`.
  Loads: a load runs while `Game.SaveLoadManager.IsLoading` (save loads, reverts) or the state is Loading / WarmUpLoading
  (back to the space centre, start-up); it ends once neither holds and the state is a real scene (max 5 s later). State:
  `GameStateMachine.GetState()` polled 10x/s plus the game's `GameStateChangedMessage`; `GameLoadFinishedMessage` forces a
  check (both persistent MessageCenter subscriptions - they survive the game's per-load MessageCenter.Shutdown). Nothing
  is patched. The start-up load ("boot", load 1) is timed from game start; its load_start row is written when Crucible starts.
  Core detects loads from the game's own messages / GameManager state (through Bindings) and logs every event to
  `events.csv`: `t_real,frame,load,game_state,kind,detail`. Core captures exceptions via `Application.logMessageReceivedThreaded`
  (all mods' exceptions) and attributes them to a mod with `Mods.FromStack`.
- `Mods`: `string Of(Type)`, `Of(MethodBase)`, `Of(Delegate)` (target type, else method's type), `Of(object)`, `FromStack(string)`
  -> mod name: an assembly under `<game>/mods/<X>/` (or BepInEx/plugins/<X>) -> X (or its swinfo name); Assembly-CSharp,
  Unity*, System*, mscorlib -> "game"; Redux*/SpaceWarp* -> "Redux"; Crucible -> "Crucible"; else assembly name. Cached by assembly.
- `Bindings`: hooks to game members, registered by a part with a purpose:
  `Bindings.Type(part, "KSP.Messages.MessageCenter", required: true)`,
  `Bindings.Field(part, type, "_subscriptions", shape: typeof(...) or null, required)`,
  `Bindings.Method(part, type, "Subscribe", paramTypes or null, shape: Func<MethodInfo,bool> or null, required)`.
  As built they return `System.Type` / `FieldInfo` / `MethodInfo` (null when MISSING; a null `type` gives MISSING), plus
  `Bindings.Property(part, type, "Instance", shape: typeof(...) or null, required)` -> `PropertyInfo`. Members are searched
  on the type and its bases (private included).
  Resolution: exact name (+ params) -> else the single member matching `shape` (field type / signature) -> else missing.
  Status per binding: OK / MOVED (found by shape: logs the new name) / MISSING. `Bindings.Ok(part)` = all required found.
  `Bindings.Report()` lines for the UI hook check and `bindings.csv` in the session. Parts must call Bindings in Start()
  and run degraded or not at all on MISSING.
- `Patcher`: one Harmony("crucible"). `Patcher.Prefix(part, MethodBase target, MethodInfo patch)`, `Postfix(...)`;
  refuses engine-called Unity methods (rule 9) and logs it; records every patch for the report. `Patcher.UnpatchAll()` on quit.
  Patch methods must be static; prefixes must return `void` (so they can never skip the original). Returns false if refused.
- `DetourGuard`: copy of Kaizen's (Harmony 2.3.6 far-jump fix), applied to Crucible's own patches 5 s after start and after
  each patch batch; `core.detour_guard=true`.
- `Recorders`: `Register(string name, string cfgKey, bool defaultOn, string what, string cost)` - shown in the UI status
  list with on/off toggles (toggling writes the cfg key).
- `Ui`: Core owns one IMGUI window (toggle `core.hotkey`, default `Ctrl+Alt+C`; `core.mark_key` default `Ctrl+Alt+M`).
  Parts add tabs: `Ui.Tab(string title, int order, Action draw)`. Core's own tabs: "Status" (session, versions, recorders,
  hook check summary, errors per part). `Ui.Toast(string text, float seconds)`: small box top-centre, also logged.
  IMGUI only (no assets, survives game UI changes); window size/position saved in cfg (`ui.*`).

## Log files (all in logs/<session>/, CSV = header row, invariant culture, '.' decimals, one file per kind)
| File | Written by | Columns / content |
|---|---|---|
| session.json | Core | versions, mods, started, ended, clean_exit, settings that differ from defaults |
| events.csv | Core | t_real,frame,load,game_state,kind,detail (kind: load_start, load_end, state, mark, exception, part_off, flight, toast) |
| exceptions.csv | Core | t_real,load,mod,type,message,first_frame_of_stack (deduplicated count in report) |
| bindings.csv | Core | part,kind,name,status,found_as |
| perf.csv | Recorder | one row per second (PerfLog columns: see docs/formats-*.md, must keep t_real, load, game_state, fps, frame_ms_p50/p95/max, mono_mb, unity_mb, vram_mb, gpu_wait_ms) |
| hitch.csv | Recorder | one row per hitch frame |
| scripts-<label>.csv | Recorder | sampler results: method, mod, self_ms, total_ms, calls_est |
| loads.csv | Recorder | load,to,seconds,worst_frame_first10s_ms,first_gpu_wait_ms,mono_mb_before,mono_mb_after,vram_mb_after |
| subs.csv | Leaks | per load verdict rows: load,mechanism,owner_kind,mod,type,handler,verdict,count |
| heap-<label>.csv | Leaks | KzTest heap census format (see docs/formats-*.md) |
| leaks.csv | Leaks | per load summary: load,old_craft,destroyed_referenced,outlived_subs,double_subs,stray_updates,stray_inputs |
| flight-<name>.txt + flight.csv | Flights | step log + pass/fail per expect |
| scan-*.csv/txt | Scan | in builds/<build>/ (not per session) |
| report.html | Report | the self-contained report |

## The parts
- **Recorder** (from mods/PerfLog: PerfLogPlugin frame brackets, hitch log, Census, GpuProbe, Sampler, settings; + VRAM
  from INCO VramLog; + loads.csv from Kaizen LoadWatch/kzloads logic). Leave out: GpuTest, FlowByVessel, ScriptTiming
  (Harmony on Update - rule 9; the Sampler replaces it). Sampler off by default, started from UI ("Profile 30 s") or flights.
- **Leaks** (from mods/Kaizen/src/Life + Messaging/Bus.cs + GameLeaks.cs, CHECK MODE ONLY, + tools/kztest/mod/src/HeapCensus.cs).
  Keep: owner model (craft / part / Unity object / load / session), bus over MessageCenter with verdicts (dead / LIVE / gone /
  missed, DOUBLE, OUTLIVED), Strays sweeps (update lists, input bindings: STRAY / destroyed / kept), heap census at chosen
  moments (button, flight `heap LABEL`, optional automatically N s after each load: off by default - it pauses minutes),
  old craft still referenced + who holds them. Delegates in the census whose target is destroyed / old craft are reported
  as "event never unsubscribed" with the holding field (replaces Kaizen's IL-site Subs patches, which are build-specific).
  Leave out: life.mode on / any releasing, SubsFixes, Fixes/*, SubsApi, Subs*Sites*.g.cs, the IL-site patching.
- **Flights** (from tools/kztest/mod: Runner, Recorder, Detours, HeapCensus hook). Commands as KzTest minus mod-specific ones
  (fido, static, drain, explode stay out unless generic). `load` takes any save chosen in the UI (`$SAVE` in flight files).
  Run now (current session) from the UI, or queue for next start (queue.txt) with optional quit at the end.
  Shipped flights: startup (menu check), scenes (every scene twice), loads (load $SAVE 4x + heap census a/b), warp,
  idle (60 s steady recording). Saving blocked only while a flight runs.
- **Scan** (C# + Mono.Cecil port of tools/kz/kzsubs and kzhot, reading <Managed>/Assembly-CSharp.dll and any mod DLL):
  subscriptions per class (subscribe vs let-go counts, static sources, never let go), costly per-frame code leads, and
  `diff` of two builds (members removed / renamed / signature / IL changed) - v0.1: subs + hot; diff after review.
  Runs on a worker thread from the UI; results to builds/<build>/; the build's Assembly-CSharp.dll copied there for later diffs.
- **Report** (C# port of tools/kz kzrun / kzloads / kzheap / kzcompare logic): reads one session folder (+ optional second
  for compare) and writes report.html: version stamp, VERDICTS first (plain sentences, each naming a mod), frame-time chart
  (inline SVG) with loads + marks, loads table, exceptions grouped by mod, leaks by mod, heap growth, hook check, flight results.
  Written on "Save report", at the end of a flight, and on quit (`report.on_quit=true`). Opened with Application.OpenURL.

## Build
`./build.sh` (Linux, mono + the csc.exe found in Steam's Proton/wine mono, like PerfLog): compiles src/<PARTS>/**/*.cs
(default all) against <game>/KSP2_x64_Data/Managed/*.dll + lib/Mono.Cecil.dll into obj/Crucible.dll; installs to
<game>/mods/Crucible unless NOINSTALL=1 or the game is running. `OUT=obj/x.dll` to build elsewhere (parallel checks).
Mono.Cecil: the game's 0Harmony.dll embeds a Cecil copy, but its types are internal, so a plain `-r:lib/Mono.Cecil.dll`
gives no CS0433 ambiguity (checked; no extern alias needed). At run time Paths' AssemblyResolve loads lib/Mono.Cecil.dll.
Keep Cecil types out of base classes / interfaces / IPart class signatures (Space Warp and Core enumerate the assembly's
types; only method bodies and fields of Scan's own classes should touch Cecil). Core never touches Cecil.
Windows: `build.ps1 -GamePath ... [-Parts "Core Scan"] [-NoInstall]`; `Crucible.csproj` is for IDEs (`-p:GamePath=...`).

## Definition of done for v0.1
Builds clean; `kztest run menu` and a scenes/loads flight with Crucible installed show no Crucible exceptions; each part's
numbers agree with the tool it was ported from on the same run (PerfLog perf CSV, Kaizen [Kaizen.Bus]/[Kaizen.Strays] verdicts,
KzTest heap census, kzsubs/kzhot top rows); report.html opens and states the right verdicts; README + docs complete.

## How to add a part
A folder `src/<Name>/`, namespace `Crucible.<Name>`, one class implementing `IPart` (found by reflection - nothing to
register). Note the `using` inside the namespace (see the name clash under Core API).
```csharp
namespace Crucible.Example
{
    using System.Reflection;
    using Crucible.Core;

    public sealed class ExamplePart : IPart, IUpdate
    {
        // every cfg key the part reads, with a one-line comment (collected into Cfg.Defaults / crucible.cfg)
        public static readonly Cfg.Entry[] CfgDefaults =
        {
            new Cfg.Entry("example.enabled", "false", "log the game state once a second (cheap)"),
        };

        public string Name => "Example";
        PropertyInfo instance;          // reflection handles are fine to keep; game OBJECTS are not (rule 7)
        CsvLog csv;
        double next;

        public void Start()
        {
            var gm = Bindings.Type(Name, "KSP.Game.GameManager", required: true);
            instance = Bindings.Property(Name, gm, "Instance", shape: gm, required: true);
            if (!Bindings.Ok(Name)) { Log.Warn(Name, "hooks missing - off"); return; }
            Recorders.Register("Example", "example.enabled", false, "game state once a second", "~0 ms");
            csv = Session.Csv("example", "t_real,load,game_state");
            Ui.Tab("Example", 50, () => UnityEngine.GUILayout.Label("state " + Events.GameState));
        }

        public void Tick()      // called inside Safe by CrucibleHost
        {
            if (csv == null || !Recorders.On("Example") || Clock.Now < next) return;
            next = Clock.Now + 1;
            csv.Row(Events.TReal, Events.LoadNumber, Events.GameState);
        }

        public void Stop() { }
    }
}
```
Check it alone: `PARTS=Example NOINSTALL=1 OUT=obj/example.dll ./build.sh` (Core is always included).
