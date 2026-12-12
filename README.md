# Crucible

A debugging mod for people who make mods for Kerbal Space Program 2 (with Redux).

Crucible **records** what the game and your mods do: frame time, scene loads, exceptions, memory and leaks. It can **test-fly**
the game by itself, running a plain text script of steps. It **scans** the game's code for risky patterns. Then it **boils it all
down** to a short list of verdicts, in plain sentences, each naming the mod responsible. You see them in an in-game window and in
one HTML report you can attach to a bug report.

No Python, no extra tools, nothing to install beyond the mod folder.

![The Crucible window, Status tab](docs/img/status.png)

## What it is not

- It does not change how the game behaves. It watches. It only hooks game methods in a way that always lets the original run.
- It does not fix leaks or exceptions. It tells you where they are.
- The one exception: **while a test flight runs, saving is blocked.** This protects your saves. Saving works again when the
  flight ends, fails or is stopped. See [docs/flights.md](docs/flights.md).

## Requirements

- KSP2 with Redux.
- Tested on Redux build `0.2.8.5.103184`, Unity `6000.4.1f1`. Other builds may work; see
  [docs/surviving-updates.md](docs/surviving-updates.md) for what happens when the game changes.
- Space Warp 2.0 or newer (listed in `swinfo.json`; Redux mod setups normally include it).
- Nothing else.

## Install

1. Download the release zip.
2. Copy the `Crucible` folder into `<KSP2>/mods/`.
3. Start the game.

Full steps, including how to find your KSP2 folder: [docs/install.md](docs/install.md).

Linux / Proton: the mod folder goes in the same place inside the Steam game folder. Log paths differ; see the install page.

## First run

Start the game. Press **Ctrl+Alt+C** to open or close the Crucible window. Press **Ctrl+Alt+M** to drop a mark in the logs
(a labelled point in time, shown on the report chart). You can change both keys; see [docs/configuration.md](docs/configuration.md).

Tabs:

| Tab | What it shows |
|---|---|
| Status | Session, game and mod versions, the recorder switches, the hook check, whether each part is on, an Open log folder button, a Mark button with a label box. |
| Recorder | Frame-time summary, scene load summary, and a **Profile 30 s** button that samples where main-thread time goes, by method and mod. |
| Leaks | **Verdicts now**, **Heap census**, and the faults found after the last scene load, per mod. See [docs/leaks.md](docs/leaks.md). |
| Flights | Pick a test flight and a save, then **Run now** or **Queue for next start**. See [docs/flights.md](docs/flights.md). |
| Report | **Save report**, **Open**, and **Compare with...** an older session. See [docs/report.md](docs/report.md). |
| Scan | **Scan game code** or **Scan a mod DLL...**. See [docs/scan.md](docs/scan.md). |

![Leaks tab](docs/img/leaks.png)

## Five-minute tour

1. Start the game and play as normal: load a save, fly, go back to the space centre. Crucible records in the background.
2. Press **Ctrl+Alt+M** at moments you care about ("before burn", "after load").
3. Press **Ctrl+Alt+C**, open the **Report** tab, press **Save report**, then **Open**. The report opens in your browser.
4. Read the **Verdicts** section first. Most serious first. Each line names a mod, for example
   `YourMod: 3 message subscriptions outlived their scene`.
5. For the evidence behind a verdict, read the sections below it. See [docs/report.md](docs/report.md).

Want a repeatable test? Open the Flights tab, choose `loads`, choose a save, press **Run now**. The game loads the save five
times and takes a heap census after the first and the last load.

![The top of a report](docs/img/report-html.png)

## Releases

Release zips (`Crucible-<version>.zip`, one `Crucible/` folder to unzip into `<KSP2>/mods/`) are attached to the
[GitHub releases](https://github.com/rrowles2000/KSP2-Crucible/releases). To make one yourself: `./package.sh`
([docs/building.md](docs/building.md)).

## Tested

Measured on one game build and one PC, on one launch-pad save, 12 Dec 2026 (nothing else is claimed):

- Scenes flight: 30 of 30 steps passed. Loads flight: 12 of 12 steps passed, with two heap censuses (`heap a`, `heap b`).
- Profiler: a 30 s profile of an idle flight took 3000 samples (one every 10 ms) and wrote `scripts-idle.csv`.
- Crucible's per-second recorder against an independent recorder running in the same game (loads flight, 238 against 240
  one-second rows; medians): fps 58.65 against 58.70, frame time p50 16.69 against 16.69 ms, p95 23.93 against 23.96 ms,
  physics 2.25 against 2.24 ms; all within 1 %, except the slowest frame of each second (27.85 against 28.52 ms, 2 %).
- Leak verdicts against an independent leak tracker in the same game (5 loads of the save): 15,311 subscriptions let go per load
  in both, OUTLIVED / LIVE / DOUBLE 0 in both, the same update-list, input and subscriber counts. Each heap census took about
  18 s on this save (about 7 million objects).
- Idle cost: not measured here. There is no fair Crucible-only against other-recorder-only pair yet, so no figure is given.

## Documentation

All pages are listed in [docs/README.md](docs/README.md). The main ones:

- [Install](docs/install.md)
- [Configuration (every crucible.cfg key)](docs/configuration.md)
- [Leaks: what the verdicts mean](docs/leaks.md)
- [Flights](docs/flights.md), [Scan](docs/scan.md), [Report](docs/report.md)
- [Surviving game updates](docs/surviving-updates.md)
- [Building from source](docs/building.md)

## Safety and cost

Design goal: under 0.1 ms per frame with the defaults (not yet measured on its own). Everything is written inside the Crucible folder.

| Recorder | Default | Cost | Writes |
|---|---|---|---|
| Frame breakdown | on | a few timestamps per frame | `perf.csv` |
| Hitches | on | none unless a hitch happens | `hitch.csv` |
| Loads | on | none | `loads.csv` |
| VRAM | on | one query a second | columns in `perf.csv` and `loads.csv` |
| GPU probe | **off** | a few hundred profiler counters read per frame | `gpu.csv` |
| Script census | **off** | a short hitch at every scan | `census.csv` |
| Thread sampler | allowed, runs only on request | suspends the main thread for a moment 100 times a second while profiling; none idle | `scripts-<label>.csv` |
| Leaks: message bus | on | small (not measured on its own); a full read at each load | `subs.csv` |
| Leaks: strays | on | a few ms every 10 s | `subs.csv` |
| Leaks: census after load | **off** | **pauses the game after every load** (about 18 s on the test save; longer with bigger saves) | `heap-<label>.csv` |
| Exceptions capture | on | negligible | `exceptions.csv`, `events.csv` |
| Report on quit | on | a moment at quit | `report.html` |
| Scan copy of game DLL | on | about 13 MB per game build, only when you scan | `builds/<build>/` |

Switch any of these in the Status tab or in `crucible.cfg`. A heap census you start yourself (Leaks tab or a flight) also pauses
the game (about 18 s on the test save; it grows with the number of objects). Details: [docs/leaks.md](docs/leaks.md).

## Uninstall

Close the game and delete the `Crucible` folder from `<KSP2>/mods/`. The logs live inside that folder
(`logs/<session>/`), so copy out any you want to keep first. Crucible writes nothing outside its own folder.

## FAQ and troubleshooting

**The window does not open.** Check Player.log for a line starting `[Crucible.Core] started`. If it is missing, the mod did not
load: see [docs/install.md](docs/install.md). If it is there, make sure the game window has focus and press Ctrl+Alt+C
(all three keys). If another mod uses the same keys, change `core.hotkey` in `crucible.cfg`.

**The Status tab lists hooks that are moved or missing.** The game changed since the build Crucible was tested on. MOVED means
Crucible found the member under another name and carries on. MISSING means the recorder that needs it is switched off; the
rest keep working. See [docs/surviving-updates.md](docs/surviving-updates.md). In the report, MISSING rows are shown red.

**A part switched itself off.** If a part keeps throwing errors, Crucible switches it off, shows a message on screen, and
lists the reason in the Status tab and the report. The game is not affected. Please report it with the session's logs.

**Where are the logs?** `<KSP2>/mods/Crucible/logs/<session>/`, one folder per game start, named `yyyyMMdd-HHmmss`.
The Status tab has an **Open log folder** button. The newest 20 sessions are kept (`core.keep_sessions`). Crucible's own
messages in Player.log start with `[Crucible.`.

**The game froze during a heap census.** It pauses the game on purpose; with a big save it can take minutes. Wait for it to finish.

**My flight will not start.** It could not block saving (the game changed), or it needs a save and none is chosen.
The Flights tab says which.

## Contributing and building

Bug reports and pull requests are welcome. To build from source see [docs/building.md](docs/building.md). The design rules every
part follows are in [DESIGN.md](DESIGN.md). When you report a bug, attach the session's `report.html` and `session.json`.

## Licence

MIT. See [LICENSE](LICENSE).

## Third-party

- Mono.Cecil (MIT, Copyright Jb Evain / Novell) is shipped in `lib/`; its licence is [lib/Mono.Cecil.LICENSE.txt](lib/Mono.Cecil.LICENSE.txt).
- Harmony is provided by the game / Redux and is not shipped with Crucible.

## Credits

Written by rrowles2000. Built on Harmony, Mono.Cecil, Redux and Space Warp. The recorders, leak checks and test flights grew out
of the author's own debugging tools.
