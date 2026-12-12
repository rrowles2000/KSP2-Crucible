# Contributing

## Build
`./build.sh` (Linux) or `build.ps1 -GamePath ...` (Windows); see [docs/building.md](docs/building.md). Use `NOINSTALL=1` to
build without copying into the game. `./package.sh` makes the release zip. Run the game only with the mod you are testing in mind;
the build never starts it.

## Adding a part
Crucible is made of parts (Recorder, Leaks, Flights, Scan, Report, ...). Follow the contract in [DESIGN.md](DESIGN.md): one folder
under `src/`, resolve game members through `Bindings`, wrap every hook / Update / coroutine in `Safe.Run`, add a config key and
a file format page under `docs/`.

## Rules
- **Observe only.** Crucible records and reports; it never releases, fixes or changes game state (saving is blocked only while a
  flight runs). Check-mode code stays check-mode.
- Hold nothing: keep IDs and identity hashes, not game objects.
- Never Harmony-patch engine-called methods (`Update`, `LateUpdate`, `FixedUpdate`, `OnGUI`).
- Keep the README, `docs/` and `CHANGELOG.md` in step with the change.

By contributing you agree your work is released under the MIT licence of this repository.
