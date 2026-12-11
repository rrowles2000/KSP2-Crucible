# Scan - what it finds and how to read it

Scan reads the game's code (`KSP2_x64_Data/Managed/Assembly-CSharp.dll`) or a mod DLL you pick, straight from the IL
with Mono.Cecil. It never runs the code it reads and touches no game object, so it is safe at any time, even in a flight.
It runs on a worker thread; the game keeps running (the full game scan takes about 2 seconds of one core).

**Everything Scan prints is a LEAD, not a proof.** It reads what the code *says*, not what happens. Read the method (any
decompiler: ILSpy, dnSpy) before you believe a row, and use the Leaks part (runtime) to see whether it really goes wrong.

## Using it

Open the Crucible window (default `Ctrl+Alt+C`), tab **Scan**.

- **Scan game code** - both scans on Assembly-CSharp.dll. Also copies the DLL to `builds/<build>/Assembly-CSharp.dll`
  (for a later build diff; turn off with `scan.copy_dll=false` in crucible.cfg, it is ~13 MB per build).
- **Scan a mod DLL...** - lists `mods/*/*.dll`; click one. For a mod, call targets in the game are followed too.
- Progress text while running, then the summary; **Show costly code / Show subscriptions** switches the text;
  **Open folder** opens `builds/<build>/`. **Cancel** stops at the next check.

Results go to `mods/Crucible/builds/<build>/`, where `<build>` = Redux version + first 12 hex of the Assembly-CSharp
SHA-256 (e.g. `0.2.9_a1b2c3d4e5f6`). Files: `scan-subs.csv/.txt`, `scan-hot.csv/.txt`; for a mod DLL
`scan-mod-<modfolder>-<dll>-subs.csv` etc. Columns: [formats-scan.md](formats-scan.md).

## Subscriptions (scan-subs)

A "subscription" is anything that makes one object keep a reference to another so it can call back later:

| mechanism | what it is |
|---|---|
| event | C# `+=` / `-=` on an event |
| field | a delegate field combined with `Delegate.Combine` / `Remove` (`onX += h` on a plain field) |
| unityevent | `UnityEvent.AddListener` / `RemoveListener` / `RemoveAllListeners` |
| uitk event / uitk callback | UI Toolkit events and `RegisterCallback` |
| inputsystem | Unity Input System events |
| message | `MessageCenter.Subscribe` / `Unsubscribe` |
| update | `GameInstance.RegisterUpdate` / `RegisterLateUpdate` / `RegisterFixedUpdate` and their Unregister |
| input | `InputDefinition.BindAction` / `UnbindAction` |
| api | any other method whose name says subscribe / register / bind / add...Listener and that takes a delegate |

A subscription that is never let go keeps the subscriber (and everything it references) alive as long as the source lives. If
the source is **static** (`S` in the risk column) that is the whole game session: a leak that grows with every scene load.

Matching is per class + mechanism + source (+ the member it is called on). Verdicts:

- `never_let_go` - subscribes, no let-go anywhere in that class, handler is an instance (not a cached static lambda).
- `uneven` - more subscribes than let-gos in that class.
- `ok` - as many let-gos as subscribes (still no proof: the let-go may run on another path).
- `static_handler` - handler is a static method or cached lambda: holds nothing, harmless.

Risk letters: `S` static source (held forever); `R` subscribed in a method that can run again (OnEnable, Show, Init, Refresh...):
fires twice if not let go first.

**How it can be wrong.**
- The let-go may be done by a different class (a manager releases for its children), by `RemoveAllListeners`, by destroying the
  source object (events on a destroyed object die with it: harmless), or by a handle the code stores and releases later.
  Scan counts only direct calls in the same class.
- A subscribe in a method that runs once (a constructor of a singleton) is harmless even if never let go.
- Generic and interface events are matched by name only.
- Lambdas are attributed to the method that contains them.

Read order: static sources with `never` classes first (the txt lists them), then `never_let_go` rows with `S` or `R`, then `uneven`.
The in-game Leaks part tells you which of these actually outlive their scene.

## Costly per-frame code (scan-hot)

From every per-frame entry point in the DLL (`Update`, `LateUpdate`, `FixedUpdate`, `OnGUI`, `OnUpdate`, `OnFixedUpdate`,
`OnLateUpdate`, render callbacks) Scan follows calls up to 6 hops (virtual calls to at most 12 overrides) and notes:

- **ORDER** - loops. `grows` = loop nesting counted along the call path: a loop inside a loop in a callee scores 2 + the caller's.
  `N^3` means "three loops deep somewhere on that path", not an exact complexity. Constant loops up to 16 are ignored; `List.Contains`,
  `Find`, `IndexOf`, `Remove`, LINQ etc. count as a loop.
- **API** - slow Unity or reflection calls on every frame: `GetComponent*`, `Find*Object*`, `Raycast`, `SendMessage`,
  `Material.SetX("name")` (string lookup), `.material` / `.mesh` (copies), reflection `GetValue` / `Invoke`.
- **ALLOC** - garbage per frame: LINQ, `new List/Dictionary`, `new T[]`, string building.

**Limits.** N is not known: a loop over 3 items scores the same as one over 3000. Code behind an "only when changed" check, or
that never runs in practice (a menu that is closed), is listed too. Events, messages, coroutines and delegates other than LINQ / List
lambdas are not followed. Rows with a high `grows` are where to look first; measure with the Recorder's sampler before changing anything.
The row names the entry point and the call path (`path` column; `*` after a name = called inside a loop there).

## Build diff

Not in v0.1. The copied `builds/<build>/Assembly-CSharp.dll` is kept so a later version can say which members were removed, renamed
or changed between two game builds.

## Offline

`tests/scan/run.sh` runs the same code with the system mono on the installed game (no game running, no Unity) and prints both
summaries; it fails if the scan finds almost nothing. Needs `mcs` (mono-mcs) and Mono.Cecil (lib/Mono.Cecil.dll).
