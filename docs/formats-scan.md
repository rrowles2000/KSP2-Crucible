# Scan file formats

All files are UTF-8, comma separated, invariant culture, one header row, fields with commas / quotes / newlines in "double quotes".
Folder: `mods/Crucible/builds/<build>/`. Game scan names below; a mod DLL scan uses the prefix `scan-mod-<modfolder>-<dll>` instead of `scan`.

## scan-subs.csv - one row per class + mechanism + source (+ receiver), only pairs with at least one subscribe

Sorted: never_let_go, uneven, ok, static_handler; static sources first; biggest gap first.

| column | meaning |
|---|---|
| class | declaring class (nested `A/B`; compiler-generated closure / state-machine classes are folded into their outer class) |
| namespace | namespace of the outermost class (empty = global) |
| mechanism | event, field, unityevent, uitk event, uitk callback, inputsystem, message, update, input, api (see scan.md) |
| source | what is subscribed to: `Type.Event`, `MessageCenter`, `RegisterLateUpdate`, `BindAction`, `UnityEvent`... |
| receiver | for event / unityevent / uitk / inputsystem: the field or property the call is made on (tells apart several events of one class); else empty |
| subscribes | number of subscribe sites in the class |
| let_gos | number of let-go sites in the class for the same pair |
| verdict | never_let_go, uneven, ok, static_handler (see scan.md) |
| risk | `S` static source, `R` subscribed in a method that can run again, both or empty |
| handler_kinds | `+`-joined: `this` (instance method of this object), `closure` (captured instance), `static` (static method or cached lambda), `passed` (delegate came from a variable / parameter) |
| subscribed_in | methods that subscribe, space separated (lambdas show the method that contains them) |
| let_go_in | methods that let go, space separated (empty = never) |

## scan-subs.txt

Plain summary: counts, "N classes subscribe and never let go: ...", a mechanism table (subscribe, let go, static handlers, leads, classes),
the static sources that hold instance handlers (with the classes that never let go), and the top 40 leads.

## scan-hot.csv - one row per method and kind, worst first

| column | meaning |
|---|---|
| kind | ORDER (loops), API (slow Unity / reflection call), ALLOC (garbage) |
| grows | loop nesting along the call path from the entry point (ORDER: the "N^k"; API / ALLOC: depth in loops of the call) |
| entry | the per-frame entry point (`Type.Update`...) the row was reached from (the one with the worst `grows`, then fewest hops) |
| dll | assembly the method is in |
| method | `Namespace.Type.Method` |
| why | `loop`, `3 nested loops`, `List.IndexOf inside a loop`, `Material.SetInt by name`, `GetComponent`, `LINQ`, `new List`, `string building`... |
| hops | calls between the entry point and the method |
| patched_by | mod that has a `[HarmonyPatch]` on the method (found in the scanned DLLs), else empty |
| path | `entry > callee > ... > method`; `*` after a name = called from inside a loop |

## scan-hot.txt

Plain summary: entry points, reachable methods, counts per N, then the worst 30 loops, 15 slow calls, 15 garbage rows.

## builds/<build>/Assembly-CSharp.dll

Copy of the scanned game DLL (game scans only, `scan.copy_dll`), kept for a later build diff. Local only; never share it (game code).
