#!/bin/bash
# Offline Scan check (no game running, no Unity): compiles src/Scan engine files + tests/scan/Main.cs with system mono against Mono.Cecil
# and runs them on the installed Assembly-CSharp.dll.  Usage: tests/scan/run.sh [game dir] [dll]
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"; MOD="$(cd "$HERE/../.." && pwd)"
GAME="${1:-${GAME:-$HOME/.steam/steam/steamapps/common/Kerbal Space Program 2}}"
MANAGED="$GAME/KSP2_x64_Data/Managed"
CECIL="$MOD/lib/Mono.Cecil.dll"; [ -f "$CECIL" ] || CECIL=$(ls /usr/lib/mono/gac/Mono.Cecil/0.11*/Mono.Cecil.dll | head -1)
WORK="${WORK:-$(mktemp -d)}"; mkdir -p "$WORK"
CSC="$(command -v mcs || command -v csc)"
"$CSC" -nologo -langversion:7.2 -optimize+ -out:"$WORK/scantest.exe" -r:"$CECIL" \
  "$MOD/src/Scan/ScanSubs.cs" "$MOD/src/Scan/ScanHot.cs" "$MOD/src/Scan/ScanRun.cs" "$MOD/tests/scan/Main.cs"
cp "$CECIL" "$WORK/"
mono "$WORK/scantest.exe" "$MANAGED" "$WORK/out" ${2:+"$2"}
echo "results in $WORK/out"
