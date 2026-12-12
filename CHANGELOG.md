# Changelog

## 0.1.0

First release.

- **Core:** in-game window (Ctrl+Alt+C), marks (Ctrl+Alt+M), config file `crucible.cfg`, one folder of logs per game start,
  exception capture attributed to the mod responsible, scene load detection, hook check with a version stamp.
- **Recorder:** per-second frame breakdown, hitch log, scene load table, VRAM, optional GPU probe and script census, on-request
  thread sampler (Profile 30 s).
- **Leaks:** message subscription verdicts after each load (OUTLIVED, LIVE, gone, missed, DOUBLE), strays in update lists and
  input bindings, heap census with old craft and the object that holds them. Check mode only.
- **Flights:** test-flight runner with 5 shipped flights, queue for next start, unattended run scripts. Saving blocked while a
  flight runs.
- **Scan:** subscriptions never let go and costly per-frame code in the game or a mod DLL. Build diff is not in this version.
- **Report:** one self-contained `report.html` with verdicts first, frame-time chart, load table, exceptions, leaks, flights,
  hook check, and compare with an older session.
- Tested on Redux 0.2.8.5.103184, Unity 6000.4.1f1.
