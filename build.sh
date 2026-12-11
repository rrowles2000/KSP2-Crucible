#!/usr/bin/env bash
# Builds Crucible.dll against the installed KSP2 Redux runtime and installs it to <game>/mods/Crucible.
#   KSP2=<game folder>   (default: Steam's)       CSC=<csc.exe>   (default: Proton's wine-mono Roslyn)
#   PARTS="Core Recorder" folders under src/ to build (default: all; Core is always included)
#   OUT=obj/x.dll        output (default obj/Crucible.dll)        NOINSTALL=1   build only
# Install copies Crucible.dll, swinfo.json, lib/, flights/; never overwrites crucible.cfg, never deletes logs/ or builds/.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
KSP2="${KSP2:-$HOME/.steam/steam/steamapps/common/Kerbal Space Program 2}"
MANAGED="$KSP2/KSP2_x64_Data/Managed"
[ -d "$MANAGED" ] || { echo "game not found at $KSP2; set KSP2=" >&2; exit 1; }
CSC="${CSC:-$(find -L "$HOME/.steam/steam/steamapps/common" -path '*wine/mono*Roslyn/csc.exe' 2>/dev/null | sort | tail -1 || true)}"
[ -f "$CSC" ] || { echo "csc.exe not found; set CSC=" >&2; exit 1; }
OUT="${OUT:-obj/Crucible.dll}"
if [ -z "${PARTS:-}" ]; then PARTS="$(cd src && ls -d */ | tr -d /)"; fi
case " $PARTS " in *" Core "*) ;; *) PARTS="Core $PARTS";; esac
mkdir -p "$(dirname "$OUT")" obj
RSP="obj/$(basename "$OUT" .dll).rsp"
{
  echo "-target:library -nostdlib+ -langversion:9.0 -optimize+ -unsafe+ -nologo"
  echo "-out:\"$OUT\""
  for dll in "$MANAGED"/*.dll; do echo "-r:\"$dll\""; done
  echo "-r:lib/Mono.Cecil.dll"
  for p in $PARTS; do
    [ -d "src/$p" ] || { echo "no such part: src/$p" >&2; exit 1; }
    find "src/$p" -name '*.cs' | sort | sed 's/.*/"&"/'
  done
} > "$RSP"
mono "$CSC" @"$RSP"
echo "Built $OUT (parts: $(echo $PARTS))"
[ "${NOINSTALL:-}" = 1 ] && exit 0
# the game's Linux process is "Unity Main Thre" with args "S:\...\KSP2_x64.exe" (pgrep -x KSP2_x64.exe never matches)
if pgrep -f '^S:.*KSP2_x64[.]exe' >/dev/null; then echo "KSP2 is running - built $OUT, NOT installed (quit the game first)" >&2; exit 2; fi
DEST="$KSP2/mods/Crucible"
mkdir -p "$DEST/lib"
cp "$OUT" "$DEST/.Crucible.dll.new" && mv -f "$DEST/.Crucible.dll.new" "$DEST/Crucible.dll"
cp swinfo.json "$DEST/"
cp lib/*.dll "$DEST/lib/"
if ls flights/*.txt >/dev/null 2>&1; then mkdir -p "$DEST/flights"; cp flights/*.txt "$DEST/flights/"; fi
echo "Installed to $DEST"
