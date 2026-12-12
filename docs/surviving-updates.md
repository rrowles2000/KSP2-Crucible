# Surviving game updates

Crucible has to look at game code by name. When Redux or the game updates, a name can change. Crucible is built to cope.

## The version stamp

Every session records: Redux version, channel, Unity version, a short id of the game's `Assembly-CSharp.dll`, the Crucible
version, every mod with its version, and any settings that differ from the defaults. It is shown on the Status tab, saved in
`session.json`, and printed at the foot of `report.html`. Scan results go in `builds/<build>/`, where `<build>` is the
Redux version plus that DLL id, so builds never mix.

## The hook check

At start Crucible looks up every game type, field and method it needs. The Status tab shows the count
(`Hook check: N OK, N moved, N missing`) and lists every one that is not OK. The same rows are in `bindings.csv`
and in the report's Hook check section.

| Status | Meaning | What happens |
|---|---|---|
| OK | found by its usual name | normal |
| MOVED | the name changed, but one member of the right shape was found | works; the new name is logged |
| MISSING | not found | **only the recorder that needs it is switched off**. The rest keep working |

A line marked `(optional)` can be missing without any loss. In the report, MISSING rows are red.

## After a Redux or game update

1. Start the game once. Open the Status tab. If it says 0 moved and 0 missing, you are done.
2. If some are moved, nothing to do. It still works.
3. If some are missing, look at which recorders are affected. Flights will not start if the save block cannot be put in place.
4. Run the `startup` flight (Flights tab) as a quick check.
5. Check for a newer Crucible release.

## Reporting a red hook

Please open an issue at https://github.com/rrowles2000/KSP2-Crucible and paste:

- the Hook check lines from the Status tab (or `bindings.csv`),
- the version line from the Status tab (Redux, Unity, Crucible),
- the `[Crucible.` lines from Player.log,
- `session.json` from the session folder.

That is enough to find the renamed member.
