# Configuration (crucible.cfg)

`<KSP2>/mods/Crucible/crucible.cfg` is made with every key and a comment the first time the game starts with Crucible. It is never
rewritten: your edits stay, and keys added by a newer version are appended at the end.

Format: `key=value`, one per line. `#` starts a comment. Booleans are `true` / `false`. The file is checked every 2 seconds, so
most changes work without a restart. Keys marked **(start)** are read once when the game starts: change them, then restart. The Status tab toggles write the on/off keys for you.

Keys are grouped by part. (This table is made from the keys in the source.)

## Core

| Key | Default | Meaning |
|---|---|---|
| `core.keep_sessions` | 20 | (start) keep the newest N session folders in `logs/`; older ones are deleted at start |
| `core.detour_guard` | true | repair Harmony 2.3.6 far-jump detours on Crucible's own patches (needed for patches to work) |
| `core.exceptions` | true | (start) capture every mod's exceptions to `exceptions.csv` / `events.csv` |
| `core.hotkey` | ctrl+alt+c | (start) show / hide the Crucible window |
| `core.mark_key` | ctrl+alt+m | (start) add a mark to the logs (label typed in the Status tab, else "mark N") |
| `core.toasts` | true | show short messages top-centre |
| `ui.x` | 60 | (start) window position (saved by the window) |
| `ui.y` | 60 | (start) window position |
| `ui.w` | 560 | (start) window width |
| `ui.h` | 520 | (start) window height |

## Recorder

| Key | Default | Meaning |
|---|---|---|
| `recorder.perf.enabled` | true | `perf.csv`: one row per second (fps, frame-time percentiles, breakdown, render counters, GC counts, memory, VRAM) |
| `recorder.hitch.enabled` | true | `hitch.csv`: one row per hitch frame |
| `recorder.hitch.ms` | 50 | a frame longer than this many ms is a hitch |
| `recorder.hitch.factor` | 2.5 | ...or longer than this times the previous second's median frame |
| `recorder.loads.enabled` | true | `loads.csv`: one row per scene load (time, worst frame in the next seconds, memory) |
| `recorder.loads.window_s` | 10 | seconds after a load finishes in which its worst frame is looked for |
| `recorder.vram.enabled` | true | VRAM columns (`vram_mb`, `vram_budget_mb`, `tex_mb`) in `perf.csv` / `loads.csv` |
| `recorder.gpu_probe.enabled` | false | `gpu.csv`: GPU time per render step from Unity's profiler markers (heavier) |
| `recorder.census.enabled` | false | `census.csv`: which scripts have per-frame messages (Update, ...); each scan is a short hitch |
| `recorder.census.state` | FlightView | game state in which the script census runs |
| `recorder.census.interval_s` | 60 | seconds between script census scans |
| `recorder.sampler.enabled` | true | allow the thread sampler on request (Profile button / flights). It never runs by itself; false refuses every request |
| `recorder.sampler.hz` | 100 | stack samples per second while profiling |
| `recorder.sampler.seconds` | 30 | length of a profile started from the button |

## Leaks

| Key | Default | Meaning |
|---|---|---|
| `leaks.bus` | true | owner + verdict for every MessageCenter subscription after each load (`subs.csv`). **(start)** the Harmony postfix is only installed at start; switching it off later only skips the verdicts, switching it on later needs a restart |
| `leaks.strays` | true | update lists, input bindings and plain subscribers left from earlier loads (`subs.csv`) |
| `leaks.census_after_load` | false | heap census after each load (`heap-<label>.csv`). **Pauses the game (about 18 s on the test save, more with bigger saves) per load** |
| `leaks.census_after_load_s` | 0 | with `leaks.census_after_load=true`: run the census this many seconds after each scene load (0 = as soon as the verdicts are done; never earlier than `leaks.verdict_delay_s` + 1) |
| `leaks.verdict_delay_s` | 5 | seconds after each scene load before the verdicts (things settle) |
| `leaks.verdict_s` | 0 | also judge every N seconds (0 = only after loads and on the button) |
| `leaks.scan_s` | 10 | seconds between cheap sweeps that note the load update-list items and input handlers were first seen in |

## Flights

| Key | Default | Meaning |
|---|---|---|
| `flights.max_hours` | 3 | a test flight not finished after this many hours is stopped (saving is allowed again) |

## Scan

| Key | Default | Meaning |
|---|---|---|
| `scan.copy_dll` | true | copy `Assembly-CSharp.dll` into `builds/<build>/` when scanning the game (local only, for a later build diff; about 13 MB per build) |

## Report

| Key | Default | Meaning |
|---|---|---|
| `report.on_quit` | true | write `report.html` into the session folder when the game quits |

## Not in the file

Flights read `queue.txt` (not `crucible.cfg`): see [flights.md](flights.md). If you type a key that Crucible does not know, it
is ignored.
