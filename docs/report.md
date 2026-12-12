# The Report

Crucible turns the files of one game session into **one HTML page**, `report.html`, in that session's folder
(`<game>/mods/Crucible/logs/<session>/report.html`). It is a single self-contained file: open it in any browser, copy it,
attach it to a bug report. No internet, no scripts to run, no AI.

## Getting a report

- **In the game:** press `Ctrl+Alt+C`, open the **Report** tab, press **Save report**, then **Open**.
- **Compare two sessions:** in the Report tab press **Compare with...**, pick an older session, then **Save report**.
- **Automatically:** when the game quits (`report.on_quit=true` in `crucible.cfg`, the default) and at the end of every test flight.
- **Without the game:** `tests/report/run.sh <session folder> [<compare folder>]` builds the same page with plain `mono`.

## How to read it

Sections appear only when their files exist. A missing section says which part has not recorded it; nothing is invented.

1. **Verdicts** - the part to read first. Short plain sentences, most serious first, each starting with the **mod responsible**
   when Crucible could tell, e.g. `YourMod: 3 message subscriptions outlived their scene (OnVesselChanged)`.
   - PROBLEM: something is broken or leaking (exceptions, subscriptions that never let go, old craft kept in memory, failed flight steps).
   - WARNING: worth fixing (slow loads, low frame rate, a costly method, a hook that moved, a Crucible part that switched itself off).
   - NOTE: for information (average frame rate, loads that were fine).
   - "game" means the stock game, "Redux" the mod loader, "unknown" a mod Crucible could not identify.
2. **Compare** (only when a second session was chosen) - key numbers side by side with the difference (green better, red worse) and
   the verdicts that are new, gone or still present. A red banner appears if the two sessions ran on different game builds.
3. **Frame time** - charts of frame time (p95 and median per second), fps and memory over the session. Blue dashed lines are scene
   loads (L1, L2, ... as in the loads table), orange lines your marks (`Ctrl+Alt+M`), green dotted lines flight start / end.
   Red triangles are values above the chart. A table gives the same numbers per game state.
4. **Scene loads** - seconds per load, the worst frame in the 10 s after it, GPU wait, Mono heap before / after. Red rows are slow
   (8 s or more, or a frame over 500 ms). Mono memory rising across repeat loads hints at a leak, but it includes garbage not yet collected: confirm with a heap census before and after.
5. **Exceptions by mod** - every exception type, counted, with the mod, the first load it appeared in and the first stack line.
6. **Leaks by mod** - subscriptions that outlived their scene (OUTLIVED), were added twice (DOUBLE) or are update / input entries whose
   owner is gone (STRAY); per-load old-craft counts; heap census growth between the first and last census of the session; the biggest
   memory roots; **who holds the old craft** (live object.field -> old type); events that still have destroyed subscribers.
   The target after a scene load is 0 old craft.
7. **Profiler results** - for every `scripts-<label>.csv`: methods by self time per frame with their mod, and self time summed per mod.
8. **Flights** - each test flight, steps that passed / failed / were skipped, and its step log.
9. **Hook check** - game members Crucible could not find under their usual name (MOVED = found by shape, MISSING = that recorder is off).
10. **Crucible's own health** - parts that switched themselves off and Crucible's own exceptions. Report these.
11. **Version stamp** - Redux build, Unity, game assembly id, every mod with its version, settings changed from the defaults.

## Compare mode

The session you write the report for is "this session"; the one you pick is the "baseline" (usually an older run before your change).
Delta = this - baseline. The "verdicts that changed" lists compare the verdicts by what they are about (mod + kind of problem), not by their
numbers, so "YourMod: outlived subscriptions" is *still present* even if the count changed. Compare runs on the same game build, same save and
the same flight (`loads`) to keep the numbers meaningful.

## Files used

`session.json`, `events.csv`, `exceptions.csv`, `bindings.csv`, `perf.csv`, `hitch.csv`, `loads.csv`, `scripts-*.csv`, `subs.csv`, `leaks.csv`,
`heap-*.csv`, `flight.csv`, `flight-*.txt`. Column meanings: `formats-recorder.md`, `formats-flights.md` and the other `formats-*.md` files.
The report ignores columns it does not know and tolerates files that are still being written.
