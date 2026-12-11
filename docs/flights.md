# Flights - repeatable test flights

A flight is a plain text file in `<mod>/flights/`: one command per line, run in order. It starts the game's own scene
changes (load a save, go to the VAB, warp ...), waits, and checks a few numbers, while the other Crucible parts record.
Result: `flight-<name>.txt` (step log) and `flight.csv` in the session folder, `flight` lines in `events.csv`, a pop-up
with pass / fail counts, and (if the Report part is installed) a fresh `report.html`.

## Running a flight

**Run now.** Open the Crucible window (`Ctrl+Alt+C`), tab **Flights**: pick a flight, pick a save (needed only when the flight
uses `$SAVE`), press **Run now**. The tab shows the step being run and the last results; **Stop the flight** ends it.

**Queue for next start.** Same tab, **Queue for next start** writes `<mod>/queue.txt`:

```
flight=loads.txt
save=Default/pad
quit_at_end=true
```

At the next game start the file is read and deleted (it runs once), and the flight starts when the main menu has been up for
8 s. `quit_at_end=true` closes the game when the flight ends - also when it fails. `flights/run-unattended.sh` (Linux) and
`flights/run-unattended.bat` (Windows) write that file and start the game through Steam (`steam://rungameid/954850`) N
times, waiting for each run to exit:

```
./run-unattended.sh loads.txt "Default/pad" 3
```

Needs Steam running. A queued flight that cannot start (bad file name, saving cannot be blocked) logs why, shows a pop-up,
and closes the game if `quit_at_end` was set.

## Writing a flight

Lines starting with `#` and empty lines are ignored; put a plain-English description in the first `#` line (the tab shows it).
`$SAVE` anywhere in a line is replaced by the chosen save as `Campaign/save` (the file
`Saves/SinglePlayer/Campaign/save.json` under the game's data folder). A flight using `$SAVE` refuses to start without one.
Run-now flights start wherever the game is; queued flights start at the main menu. A failed step stops the flight.

| Command | What it does | Example |
|---|---|---|
| `menu` | wait for the main menu (and 8 s) | `menu` |
| `load SAVE` | load a save the way the load menu does; wait until flying, then 15 s to settle | `load $SAVE` |
| `scene NAME [S]` | escape-menu transition to `ksc` `vab` `rd` `tracking` `mission` `training`; wait for it, then settle S s (default 10); not reached in 180 s = failed step, flight goes on | `scene vab 15` |
| `map on\|off [S]` | flight map view as the M key; settle S s (default 5) | `map on` |
| `revert` | revert to launch; waits for the new craft, 15 s settle | `revert` |
| `switch CRAFT` | make the craft with that exact name the active one | `switch Probe 1` |
| `warp N` | set time-warp rate index (0 = none) | `warp 3` |
| `pause on\|off` | pause / resume game time | `pause on` |
| `sas MODE\|off` | autopilot on with a mode (`StabilityAssist`, `Prograde` ...) or off | `sas Prograde` |
| `stage` | activate the next stage | `stage` |
| `sleep S` | wait S real seconds | `sleep 60` |
| `usleep S` | wait S game seconds (not for paused game) | `usleep 30` |
| `until VAR OP NUM [T]` | wait until the comparison is true, at most T real seconds (default 300); timeout fails the flight. OP is `<` `>` `<=` `>=` | `until alt > 10000 400` |
| `expect VAR OP NUM` | note ok / NOT OK for the step and carry on | `expect fps > 30` |
| `mark TEXT` | a mark in events.csv (shown on the report chart) | `mark before-burn` |
| `shot NAME` | screenshot to `shot-NAME.png` in the session folder | `shot orbit` |
| `texts S` | log every on-screen text when it changes, for S seconds, in the background (`flight-texts.csv`) | `texts 10` |
| `gc LABEL` | full garbage collection, then Mono memory used / reserved (cheap series over many loads) | `gc after-load` |
| `heap LABEL` | heap census (Leaks part: `Crucible.Leaks.Census.Run(LABEL)`), waits for it; minutes. Skipped with a note when Leaks is not installed | `heap a` |
| `prof S LABEL [bg]` | profiler (Recorder part: `Crucible.Recorder.Profiler.Run(S, LABEL)`) for S s, waits; `bg` goes on at once (the next `prof` waits for it). Skipped with a note when absent | `prof 30 climb` |
| `detours` | write `detours.txt`: how every Harmony-patched method's code starts (Windows / Proton game) | `detours` |
| `patch TYPE METHOD` | a Harmony patch that does nothing, to see whether patching that method breaks it (careful: it patches a game method until the game closes) | `patch KSP.Game.GameManager Update` |
| `quit` | end the flight and close the game | `quit` |

Variables for `until` / `expect`: `fps` (1 s average), `frame_ms`, `mono_mb`, `ut`, `warp`, `crafts`, `load` (scene
loads so far), and for the flown craft: `alt agl speed vspeed ospeed mach q pitch heading roll turn throttle stages mass
parts ap pe inc ecc dv dvvac situation` and the resources `Methane Oxidizer SolidFuel MonoPropellant Hydrogen XenonGas
ElectricCharge`. A craft value with no craft in view reads as "not a number", so a comparison is false.

Commands dropped from KzTest because they are mod-specific or destructive: `fido`, `static`, `drain`, `explode`.

## Shipped flights

`startup.txt` main menu check (no save) - `scenes.txt` every scene twice - `loads.txt` four loads with heap census a / b -
`warp.txt` each warp rate 60 s - `idle.txt` 60 s steady + 30 s profile.

## Safety

- **Saving is blocked only while a flight runs.** At the first flight Crucible puts a prefix on the game's four save /
  delete methods (`PrivateSaveGameToFile`, `PrivateSaveSpecificPlayerToFileOrMemory`, `PrivateDeleteSaveFile`,
  `PrivateDeleteDirectory`); the prefix lets everything pass unless a flight is running. A blocked save is reported to the game
  as a read-only failure and counted ("blocked saves N" in the log). Autosaves and the game's own saves on scene change are
  blocked too, so a flight can never overwrite a campaign. If the four methods cannot all be patched (the game changed) no flight
  starts. The block is lifted when the flight finishes, fails (any step), is stopped, hits an error in a scene change, runs over
  3 h, or the Flights part is switched off.
- While a flight runs, the keyboard / mouse devices are disabled in the game's input system so a stray key cannot stage a rocket;
  they are re-enabled when it ends.
- Loading never writes, but the game may then think it is a normal session: a flight that ends without `quit` leaves you in a game
  where saving works again.
- A flight runs `Application.runInBackground` so it keeps going when the window loses focus (restored at the end).
