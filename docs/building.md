# Building from source

You do not need this to use Crucible. It is for people who change it.

Crucible is built with `csc` directly against the game's own `KSP2_x64_Data/Managed/*.dll` and `lib/Mono.Cecil.dll`. C# language
version 9. The build is a plain list of source files, so there is no package restore.

## Linux (build.sh)

Needs `mono` and a Roslyn `csc.exe`. By default the script finds the one in Steam's Proton wine-mono.

```
./build.sh
```

Environment variables:

| Variable | Default | Meaning |
|---|---|---|
| `KSP2` | `~/.steam/steam/steamapps/common/Kerbal Space Program 2` | game folder |
| `CSC` | the Roslyn `csc.exe` found under Steam's `wine/mono` | compiler to run with `mono` |
| `PARTS` | all folders under `src/` | parts to build, for example `PARTS="Core Recorder"`. Core is always included |
| `OUT` | `obj/Crucible.dll` | where the DLL goes |
| `NOINSTALL` | unset | `1` = build only, do not copy into the game |

Install copies `Crucible.dll`, `swinfo.json`, `lib/` and `flights/` to `<KSP2>/mods/Crucible`. It never overwrites
`crucible.cfg` and never deletes `logs/` or `builds/`. If the game is running, it builds but does not install (exit code 2).

Check one part alone: `PARTS=Recorder NOINSTALL=1 OUT=obj/recorder.dll ./build.sh`.

## Packaging a release (package.sh)

```
./package.sh
```

Builds with `NOINSTALL=1`, then writes `dist/Crucible-<version>.zip` (version from `swinfo.json`; `dist/` is not tracked). The zip
holds one folder, `Crucible/`, with `Crucible.dll`, `swinfo.json`, `lib/Mono.Cecil.dll`, `flights/*`, `LICENSE`, `README.md` and a
short `INSTALL.txt`. To release: raise `version` in `swinfo.json` (and `CHANGELOG.md`), run `./package.sh`, attach the zip to a
GitHub release. Needs `zip` or `python3`. A clean clone must build and package: everything the zip needs is tracked in git.

## Windows (build.ps1)

In PowerShell, in the Crucible folder:

```
.\build.ps1 -GamePath "C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program 2"
```

Options: `-Parts "Core Scan"`, `-Out obj\Crucible.dll`, `-Csc path\to\csc.exe`, `-NoInstall`. If `-Csc` is not given, the script
looks for Roslyn from Visual Studio or Build Tools, then for the .NET SDK. If none is found, install Visual Studio Build Tools or
the .NET SDK. If scripts are blocked, run `powershell -ExecutionPolicy Bypass -File .\build.ps1 ...`. The Windows script has had
less testing than the Linux one.

## IDE (Crucible.csproj)

`Crucible.csproj` is only for IDE editing and IntelliSense. It targets net472 and finds the game through the `GamePath`
property:

```
dotnet build -p:GamePath="C:\...\Kerbal Space Program 2"
```

The real build is `build.sh` / `build.ps1`, which compile against the game's own runtime.

## Offline checks

`tests/report/run.sh` builds a report from a sample session. `tests/scan/run.sh` runs the scanner against the installed game.
Both use system `mono` and need no running game.

## Adding a part

Make `src/<Name>/`, namespace `Crucible.<Name>`, with one class that implements `IPart`. Nothing needs registering. The full
example, the config-key rules and the name-clash warning are in [DESIGN.md](../DESIGN.md) under "How to add a part". Read the "Hard
rules" in the same file first: observe only, wrap everything in `Safe.Run`, never hold game objects.
