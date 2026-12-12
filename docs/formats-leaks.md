# Leaks - file formats

All files are in `logs/<session>/`. CSV: header row, invariant culture, `.` decimals. Leaks is **check mode only**:
it never lets go of a subscription, update-list item or input binding, and never writes a game field. The only game
call that changes anything is the heap census's pause (`UniverseModel.SetTimePaused`), undone when the census ends
(unless the game was already paused).

## When things are written

| Moment | What |
|---|---|
| `leaks.verdict_delay_s` (5) after each scene load | bus verdicts + strays check -> `subs.csv` rows, Player.log lines `[Crucible.Leaks] [bus] ...` / `[strays] ...`, the `leaks.csv` row |
| "Verdicts now" button, or every `leaks.verdict_s` (0 = off) | the same verdicts -> `subs.csv` rows (no `leaks.csv` row) |
| "Heap census" button, `Crucible.Leaks.Census.Run(label)` (flights), or `leaks.census_after_load_s` (0 = right after the verdicts) after each load when `leaks.census_after_load=true` | `heap-<label>.csv` (after-load censuses are labelled `load<N>`) |

When an after-load census is due, that load's `leaks.csv` row waits for it (and gets its numbers); if the next load
starts first, the row is written without them.

## subs.csv

One row per verdict group per judgement: `load,mechanism,owner_kind,mod,type,handler,verdict,count`

| Column | Meaning |
|---|---|
| load | `Events.LoadNumber` at the judgement |
| mechanism | `message` (MessageCenter subscription), `update` / `late` / `fixed` (GameInstance update lists, pending lists included), `input` (a handler bound to an input action) |
| owner_kind | who the thing belongs to: `session`, `load`, `craft`, `part`, `object` (a Unity object: the handler's target, or a part / craft view). Strays rows: `load` (the load it was first seen in), `object` for destroyed items, `session` for plain message subscribers |
| mod | the mod responsible (Core `Mods.Of`: the handler's target type's mod, else the method's; update items: the item's type) - `game`, `Redux`, a mod folder name, `Crucible` |
| type | message: the message type name; update lists: the item's type name; input: `<definition>/<action>` |
| handler | `DeclaringType.Method` of the handler; update lists: the list kind |
| verdict | see below |
| count | subscriptions / items in the group (DOUBLE: extra copies held) |

Verdicts:

| Verdict | Mechanism | Meaning |
|---|---|---|
| OUTLIVED | message | the owner died (craft / part left the universe, Unity object destroyed, its load ended) and the game still holds the subscription, with a dead target - **a leak** (Kaizen's "dead"). Each subscription is reported once, at the first judgement after its owner died |
| LIVE | message | the owner died but the target still works - the owner model is wrong for this one (not a leak; should be 0) |
| gone | message | the owner died and the subscription is no longer held: let go properly (or by Kaizen's `life.mode=on`) |
| missed | message | held, target dead, but its owner is still alive (or it has no record): a leak the owner model does not see |
| DOUBLE | message | the same handler on the same target held twice or more for one message type right now (fires twice) |
| STRAY | update/late/fixed/input/message | from an earlier load while the same group (list + type; action + handler; message + handler) has a newer one: replaced but never let go |
| destroyed | update/late/fixed/input | a Unity object Unity has destroyed, still in an update list or bound to input |
| kept | (log / Leaks tab only) | from an earlier load with no newer twin: a long-lived service (normal). Not written to subs.csv: only counted in the `[strays]` log line |

## leaks.csv

One row per scene load (after its verdicts): `load,old_craft,destroyed_referenced,outlived_subs,double_subs,stray_updates,stray_inputs`

| Column | Meaning |
|---|---|
| load | `Events.LoadNumber` |
| old_craft | craft (VesselComponent) no longer in the universe but still reachable on the heap (the game's component templates in BuiltInObjectComponentDefList excluded) - from that load's after-load census; blank without one. Target: 0 |
| destroyed_referenced | destroyed Unity objects still referenced from C# (census `dead` rows of Unity types); blank without a census |
| outlived_subs | OUTLIVED subscriptions found at this load's verdict |
| double_subs | (type, handler, target) keys held twice or more |
| stray_updates | STRAY + destroyed items in the update / late / fixed lists |
| stray_inputs | STRAY + destroyed input handlers |

Blank = not measured (part switched off, bindings missing, no census).

## heap-&lt;label&gt;.csv

KzTest's heap census format (read by `tools/kz/kzheap`): `kind,name,objects,bytes`. Walks every object reachable
from (1) every static field of game code and mods (engine / framework assemblies skipped), (2) every live MonoBehaviour /
ScriptableObject, (3) every GC handle's target; each object counted once, for the first root that reaches it. "Old" = a
simulation object no longer in the universe, a sim component of one (or detached), a destroyed Unity object. Sizes are
estimates (64-bit Mono layout). Not seen: closed generic types' statics, thread stacks.

| kind | name | objects | bytes |
|---|---|---|---|
| root | `static T.f`, `behaviour T`, `scriptable T`, `gchandle T`, `OLD: ...`, `FAILED <root>` | objects this root keeps alive that no earlier root reached | their bytes |
| type | type full name | objects of the type reached | bytes |
| dead | type full name | destroyed Unity objects / old craft of this type still referenced | 0 |
| hold | `OWNER.field -> OldType` (OWNER = nearest object above the edge that is not a collection, delegate or closure; a delegate adds ` [Decl.Method]`; `root ...` when a root points straight at it) | edges from live to old objects | distinct old objects |
| chain | `<hold row> :: ROOT > T.f > ... > .field` | 1 | 0 (one shortest example chain per hold row) |
| sample | `Type :: chain` | 1 | 0 (an example chain for the 80 biggest types) |
| old | type full name | objects reachable only through old objects (what cutting every hold would free) | bytes |
| event | `EVENT <- SubscriberType` (the game's old named events, BaseGameEventObsolete) | subscribers | destroyed subscribers |
| unsub | `HOLDER.field -> Decl.Method (target T destroyed\|old craft) (mod)`: **event never unsubscribed** - a delegate under a live holder whose target is old, or whose target is a closure (lambda) capturing an old object | delegate edges | distinct old targets |

`unsub` rows are new in Crucible (kzheap ignores kinds it does not know). They replace Kaizen's build-specific IL-site
subscription patches: whatever the mechanism (C# event, delegate field, list of callbacks), a delegate kept by a live
object and pointing at a dead one shows up here with the field that holds it and the mod whose method it calls.

The census's one-line summary (Player.log `[Crucible.Leaks] heap census <label>: ...`, events.csv kind `heap`, Leaks tab)
gives totals, old craft still referenced, the top 3 holders and the top 5 never-unsubscribed events.

## Config (crucible.cfg)

| Key | Default | Meaning |
|---|---|---|
| leaks.bus | true | message bus watch (read at start: a Harmony postfix on MessageCenter.Subscribe; off later = verdicts skipped) |
| leaks.strays | true | strays sweeps and check |
| leaks.census_after_load | false | heap census after each load (pauses the game for minutes) |
| leaks.census_after_load_s | 0 | ... this many seconds after the load (0 = as soon as the verdicts are done) |
| leaks.verdict_delay_s | 5 | seconds after a load before the verdicts |
| leaks.verdict_s | 0 | also judge every N s (0 = off) |
| leaks.scan_s | 10 | seconds between cheap sweeps that note first-seen loads of update-list items and input handlers (the bus is read in full only at load start, at verdicts and once after start; its Subscribe postfix sees the rest) |

## For flights / other parts

```csharp
var job = Crucible.Leaks.Census.Run("a");          // starts now (or returns the running one)
yield return job;                                   // in a coroutine: waits until Done; or poll job.Done
// job.Error (null = ok), job.Summary, job.File, job.OldCraft, job.DestroyedReferenced, job.NeverUnsubscribed, job.Seconds
Crucible.Leaks.Census.Run("b", j => { /* main thread, when done */ });
```
