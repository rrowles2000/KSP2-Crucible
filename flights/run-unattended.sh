#!/bin/sh
# Runs one Crucible flight N times, unattended: each time it writes queue.txt, starts the game through Steam and waits
# for the game to close (the flight closes it at the end because quit_at_end=true).
#   ./run-unattended.sh FLIGHT.txt "Campaign/save" [N]
# Example:  ./run-unattended.sh loads.txt "Default/pad" 3
# FLIGHT: a file in this flights folder. Save: only needed if the flight uses $SAVE (use "" if not).
# Needs Steam running and logged in. Stop with Ctrl+C. The game must be closed when you start.
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"
MOD="$(dirname "$HERE")"
FLIGHT="${1:?usage: run-unattended.sh FLIGHT.txt \"Campaign/save\" [N]}"
SAVE="${2:-}"
N="${3:-1}"
[ -f "$HERE/$FLIGHT" ] || { echo "no flight $HERE/$FLIGHT"; exit 1; }
i=1
while [ "$i" -le "$N" ]; do
  echo "run $i of $N: $FLIGHT"
  printf '# written by run-unattended.sh\nflight=%s\nsave=%s\nquit_at_end=true\n' "$FLIGHT" "$SAVE" > "$MOD/queue.txt"
  steam steam://rungameid/954850 >/dev/null 2>&1 &
  # wait for the game to start (up to 5 minutes), then for it to exit
  t=0
  until pgrep -f 'KSP2_x64[.]exe' >/dev/null 2>&1; do
    sleep 5; t=$((t+5)); [ "$t" -gt 300 ] && { echo "the game did not start"; exit 1; }
  done
  while pgrep -f 'KSP2_x64[.]exe' >/dev/null 2>&1; do sleep 10; done
  echo "run $i finished"
  i=$((i+1)); sleep 10
done
