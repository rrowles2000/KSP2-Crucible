#!/bin/bash
# Offline harness: compiles src/Report (except ReportPart.cs) with system mono and writes report.html for a session folder.
# usage: tests/report/run.sh SESSION_DIR [COMPARE_DIR]     (no args: sample-session)
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(dirname "$(dirname "$HERE")")"
OUT="${TMPDIR:-/tmp}/crucible-report-test.exe"
CSC=$(command -v csc || command -v mcs)
SRC=$(ls "$ROOT"/src/Report/*.cs | grep -v ReportPart.cs)
$CSC -nologo -out:"$OUT" $SRC "$HERE/Main.cs"
if [ $# -eq 0 ]; then set -- "$HERE/sample-session"; fi
mono "$OUT" "$@"
