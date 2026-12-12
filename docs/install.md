# Install

## 1. Find your KSP2 folder

This is the folder that contains `KSP2_x64.exe`.

**Windows, Steam:** open Steam, right-click Kerbal Space Program 2, Manage, Browse local files. Usual place:
`C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program 2`

**Linux, Steam (Proton):** `~/.steam/steam/steamapps/common/Kerbal Space Program 2`. The same Steam menu works.

## 2. Copy the mod

Redux loads mods from the `mods` folder inside the KSP2 folder. Copy the whole `Crucible` folder from the release zip into it:

```
<KSP2>/mods/Crucible/Crucible.dll
<KSP2>/mods/Crucible/swinfo.json
<KSP2>/mods/Crucible/lib/Mono.Cecil.dll
<KSP2>/mods/Crucible/flights/...
```

Do not unpack the files loose into `mods`. If `mods` does not exist, Redux is not installed.

## 3. Start the game and check it loaded

Open Player.log and search for `[Crucible.Core] started`. The line looks like:

```
[Crucible.Core] started 0.1.0: session 20261212-101500, logs in ...\mods\Crucible\logs\20261212-101500
```

Player.log is here:

- **Windows:** `%USERPROFILE%\AppData\LocalLow\Intercept Games\Kerbal Space Program 2\Player.log`
- **Linux (Proton):** `~/.steam/steam/steamapps/compatdata/954850/pfx/drive_c/users/steamuser/AppData/LocalLow/Intercept Games/Kerbal Space Program 2/Player.log`

In the game, press Ctrl+Alt+C. The Crucible window should open. The first start also writes `crucible.cfg` into the mod folder.

## If it does not load

- No `[Crucible.` lines at all: wrong folder, or the folder is nested (`mods/Crucible/Crucible/...`). `Crucible.dll` must be
  directly inside `mods/Crucible`.
- Redux lists the mod as missing a dependency: install Space Warp 2.0 or newer.
- `[Crucible.Core] start failed`: copy that line and the lines after it into a bug report.

## Update or remove

To update, close the game and replace the folder contents. Keep your `crucible.cfg` and `logs/`; the new version appends any
new keys to the config without changing yours. To remove, delete the folder (see the README).
