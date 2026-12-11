# Flights - file formats

All files are in the session folder (`logs/<session>/`). CSV: header row, '.' decimals, text with commas quoted.

## flight.csv
One row per finished step. Several flights in one session append to the same file.

| Column | Meaning |
|---|---|
| step | 1-based line number among the commands (comments and blank lines not counted) |
| command | the line after `$SAVE` was substituted |
| result | `ok`, `fail` (an `expect` that did not hold, a refused / timed-out command, a stopped flight) or `skip` (part not installed) |
| detail | notes of the step, `; `-separated (value read, scene reached in N s, why it failed) |
| seconds | real seconds the step took |
| flight | flight file name without `.txt` |

## flight-NAME.txt
Plain text step log. First lines start with `#` (flight, save, step count, start time). Then one line per step:
`real_s  step  command  RESULT  detail`, and an `END` line with the totals and the number of blocked saves.

## flight-texts.csv (`texts` command)
`real_s,alt,speed,id,path,text` - an on-screen text when it changes; `path` is the text object's name with up to 4 parents.

## detours.txt, shot-NAME.png
`detours`: per Harmony-patched method its owners, code address and first 24 bytes, and the jump target's first 16 bytes.

## events.csv (written through Core)
Kind `flight`: `start NAME save S`, `NAME step N info|NOT OK: detail`, `blocked save: OPERATION`, `end NAME: X ok, Y failed, Z skipped`, `queued FILE`.

## queue.txt (mod folder, input)
`flight=FILE` (a name in flights/), `save=Campaign/save` (optional), `quit_at_end=true|false`. `#` comments. Deleted when read.
