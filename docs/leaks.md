# The Leaks tab

A leak here means something from an earlier scene or craft is still held in memory after the game has moved on. Each scene
load adds a bit, and the game slows down or runs out of memory after many loads.

Crucible only **reports**. It never lets go of anything and never changes game data.

Press **Ctrl+Alt+C**, open the **Leaks** tab.

![Leaks tab](img/leaks.png)

## When verdicts are made

Five seconds after each scene load (`leaks.verdict_delay_s`), or when you press **Verdicts now**. The tab shows the faults grouped
by mod, then the worst rows. Every row is also written to `subs.csv`, with one summary line per load in `leaks.csv`. Columns:
[formats-leaks.md](formats-leaks.md).

## Message subscriptions

The game has a message system. A mod subscribes a handler to a message. When the thing that owns the handler dies (a craft, a
part, a Unity object, a scene), the handler should be removed. If not, the game keeps calling a dead object.

| Verdict | Meaning |
|---|---|
| OUTLIVED | The owner died and the game still holds the subscription, pointing at a dead target. **A leak.** Reported once. |
| LIVE | The owner died but the target still works. Not a leak. Crucible guessed the owner wrongly. Should be 0. |
| gone | The owner died and the subscription is released. Correct behaviour. |
| missed | The subscription is held and its target is dead, but its owner still looks alive. A leak that Crucible could not link to an owner. |
| DOUBLE | The same handler on the same target is held twice or more for one message. It fires twice. |

## Update lists and input bindings (strays)

| Verdict | Meaning |
|---|---|
| STRAY | Left from an earlier load while a newer copy exists: it was replaced but never removed. |
| destroyed | A Unity object that has been destroyed but is still in an update list or bound to input. |
| kept | From an earlier load with no newer copy: a long-lived service, normal. Not written to `subs.csv`, only counted in the log line. |

## Heap census

The **Heap census** button (with a label next to it) walks the whole managed heap and writes `heap-<label>.csv`. It answers:

- **old craft**: craft no longer in the universe but still reachable. The target after a scene load is 0.
- **destroyed**: Unity objects that were destroyed but are still referenced from code.
- **who holds them**: the live object and field that points at the old thing (`hold` rows).
- **event never unsubscribed**: a delegate kept by a live object whose target is a destroyed object or an old craft. The row names
  the holding field and the mod whose method it calls.

**Why it pauses the game.** It has to look at every object, and the heap must not change while it does. Crucible pauses game time
and the census takes about 18 s on a test save (about 7 million objects), longer with bigger saves. The window may not respond meanwhile. Time is unpaused when it ends, unless the
game was already paused. A census at about the same point before and after a set of loads (for example the `loads` flight,
labels `a` and `b`) shows what grew.

To run one every load, set `leaks.census_after_load=true`. Leave it off for normal play.

## Reading the result

1. Fix OUTLIVED, DOUBLE and `missed` rows for your mod first.
2. Use the census `hold` and `unsub` rows to see which field keeps old objects alive.
3. Compare the `leaks.csv` rows between runs, or use Compare in the [report](report.md).
4. Do not count LIVE or kept as faults.

Verdicts for the game itself show as `game`. Those are not yours to fix, but they tell you whether a leak comes from your mod or
was already there.
