# Architecture: the script language (D4)

Tier 1, the language, is built. Tier 2, behaviours, is planned and described last. The design is
the D4 design. The author's guide, with examples, is `../scripting.md`.

Part of the [architecture](README.md).

## 1. Code map (`Scripting/`)

One language: a strict Lua subset (D4, Tier 1; the design is §2–§9). `Scripting/Language/` holds the
engine; `Scripting/Expressions/` is the lexer, the expression parser and the node types it builds on;
`PropertyAccessorCache` stays for the trigger and entry paths that still read by name.

- **Compile** (`ScriptCompiler`, `StatementParser`, `Binder`): lex, parse, bind roots, functions and
  property paths, and enforce purity and the per-hook rules. A source compiles once into an immutable
  `CompiledScript` (`Source`, `Kind`, `Errors` with line and column, `IsValid`), held in a static cache
  keyed by `(kind, behaviorName, source)`; `behaviorName` is always null until Tier 2.
- **Run** (`ScriptRunner`, `ScriptFrame`): a pooled frame (11 deep, 32 locals) carries the roots and the
  locals. `ScriptRunner.Run` catches everything; failures are logged with spawner serial, hook and
  line:column.
- **Actions and functions** (`ScriptFunctions`, `ScriptActions`, `ScriptItemFactory`): bound at compile
  time to a function slot, so there is no name lookup at run time.
- **Property access** (`ScriptPropertyPath`, `ScriptVisibleProperties`, `ScriptConvert`,
  `ScriptAccessGuard`): `[CommandProperty]`-gated typed accessor chains, the curated list for the script's
  own `spawner` and `entry`, the conversion table, and the access-level guard.
- **Audit** (`SpawnerAudit`): authoring events and player-touching actions, through ModernUO
  `CommandLogging`.
- **Settings** (`Core/ModernSpawnerAccess.cs`): the shard's access levels and the audit switch.

The six hooks (activate, deactivate, before-spawn, after-spawn, entry spawn, entry death) and every trigger
`when:` run through `ScriptRunner`. Spawner hook sources are four plain `string` fields on `ModernSpawner`;
entry sources are strings on the entry. There is no registry: a deleted spawner takes its scripts with it,
and dupe, DTO and own-JSON carry them as strings. The compile cache is the only shared state, and it holds
only immutable programs.

## 2. Grammar

A strict Lua subset. Names, keywords, roots and functions are case-sensitive; property names are not.

```
script      := block
block       := { statement [';'] }
statement   := assignment | localdecl | call | ifstat | 'return'
assignment  := lvalue '=' expr
localdecl   := 'local' NAME [ '=' expr ]
lvalue      := NAME | root { '.' NAME }+     -- a declared local, or a property write
ifstat      := 'if' expr 'then' block { 'elseif' expr 'then' block } [ 'else' block ] 'end'
call        := NAME '(' [ expr { ',' expr } ] ')'
comparison  := '==' | '~=' | '<' | '<=' | '>' | '>='      (precedence: or < and < comparison < .. < + - < * / < unary)
root        := 'target' | 'trigMob' | 'spawner' | 'entry'
```

- `~=` is not-equal (`!=` is also accepted); `nil` replaces `null`; `..` joins strings and `+` on strings is
  a compile error; `--` and `--[[ ]]` are comments; there is no inline `if` expression.
- Variables are `local`, scoped to one run. An undeclared name is a compile error.
- Statements are separated by whitespace, newlines or an optional `;`. `\r\n` counts as one line break in
  error positions. `return` ends the script and, as in Lua, must be the last statement of its block.
- Expressions nest at most 64 deep ("expression nested too deeply"), so a hostile source is a compile error,
  not a stack overflow.
- Not in v1, but valid Lua and so addable later: loops, `function`, tables, `%`, `//`, `#`, multiple
  assignment, varargs. Root aliases such as `spawned` or `trigmob` do not exist.

Semantics are Lua's: only `nil` and `false` are false; `and`/`or` return an operand; comparing `nil` with an
ordering operator is a runtime error; reading through a nil root is a runtime error (guard with
`trigMob and trigMob.Karma < 0`). Division follows Lua: `x/0` is ±inf and `0/0` is nan. Number equality is
exact. Enum values keep their own kind and compare three ways: against a number by underlying value,
against a string with `==`/`~=` by name ignoring case (ordering an enum against a string is an error), and
against another value of the same enum type by value; `..` prints the enum's name.

## 3. Roots per hook

| Hook | `spawner` | `entry` | `target` | `trigMob` | Pure |
|---|---|---|---|---|---|
| Spawner activate / deactivate | yes | – | – | nil | no |
| Spawner before-spawn | yes | – | – | cycle mobile | no |
| Spawner after-spawn | yes | – | – | cycle mobile | no |
| Entry spawn | yes | yes | the spawned entity | cycle mobile | no |
| Entry death | yes | yes | the dying entity | killer | no |
| Entry condition | yes | yes | – | cycle mobile | yes |
| Trigger `when:` | yes | – | – | candidate mobile | yes |

A root the hook does not provide is a compile error. A root that is nil at run time, or an entity that has
been deleted, reads as nil: a read through it, a write through it or passing it to an action stops the
script. Only deleted entities read as nil; a mobile that merely logged out is still a live entity.

## 4. Functions and actions

Pure functions work anywhere: the 20 built-ins (`random, gameHour, gameMinute, playersNearby,
mobilesNearby, min, max, abs, floor, ceiling, round, length, isNight, isDay, hasItem, hasSkill, inRegion,
lower, upper, randomFrom`) plus `chance`, `minutes`, `seconds`, `randomName` and `carries`. A
`playersNearby` or `mobilesNearby` range above 64 tiles is clamped to 64, silently, so no script scans a map.

Actions are refused in pure hooks (`when:`, entry condition). Every action is local: it targets this
spawner, its spawns, the trigger mobile or an object the script already holds.

| Function | Semantics |
|---|---|
| `cancel()` | Before-spawn only: veto this cycle |
| `spawn([subgroup])`, `despawn([subgroup])` | This spawner spawns once or from a subgroup, or removes its spawns; immediate; `spawn()` without a subgroup is a compile error in this spawner's own before/after-spawn |
| `goto(subgroup)`, `activate()`, `deactivate()` | Sequential-mode subgroup jump; `Running = true/false` |
| `add`, `equip`, `give(mobile, type [, props])`, `take(mobile, itemType [, name [, amount]])` | Item create and consume; `props` use ModernUO `Name Value` syntax with quoted values split as `CommandSystem.Split` does; the type must be constructible at or below the script level |
| `freeze(mobile, seconds)`, `delete(obj)` | Timed freeze, at most 3600 seconds (more fails the call); delete an item or non-player mobile (a script may not delete its own running spawner) |
| `msg`, `say`, `broadcast`, `sound`, `effect` | Messages and effects; a `broadcast` or `sound` range above 64 tiles is clamped to 64 |
| `setOn(obj, "Prop.Path", value)` | Property write with the same checks as assignment |

Literal type names and `props` strings are validated when the script is saved.

Removed with no Tier-1 equivalent, and not imported (Tier 2): `SPAWN`, `DESPAWN`, `ACTIVATE` and
`DEACTIVATE` aimed at another spawner by name; `SETONMOB`, `GETONSPAWN`/`SETONSPAWN`, teleport to a named
spawner; `GUMP`, `WAIT`/`WAITUNTIL`, `COMMAND`.

## 5. Values and coercion

Runtime values are number, bool, string, entity, `TimeSpan`, `Point3D`, enum and nil. Assignment converts
to the property's type through `ScriptConvert`; a pair the table does not allow is a typed failure, never an
exception and never a silent default. Numbers range-check; strings accept decimal or `0x` hex; enums take a
defined number or a name (case-insensitive); `TimeSpan` takes seconds or an invariant parse; `Point3D` takes
`x,y,z` or an entity's `Location`. No value converts to an entity from a number or string, so there is no
lookup by serial: entities come only from roots, from properties read through them and from actions that
return one (`add`, `equip`, `give`). A value that is not an entity, such as a mobile's `Skills` or a
`Region`, can be read and compared but cannot be a `setOn` subject: `setOn` takes only an entity, because
the outrank walk and the audit both start from one. A literal subject, or the bare `entry` root (write it by
assignment, `entry.Prop = value`), is a compile error; any other non-entity subject fails at the call.

## 6. Property access and safety

- Paths bind when the script compiles. For `spawner` and `entry` the CLR type is known; for `target` and
  `trigMob` each path keeps an inline cache from the last runtime `Type` to its typed accessor chain.
- **Reads** need `[CommandProperty]` with `ReadLevel` at or below the script level. **Writes** also need
  the leaf's `WriteLevel` at or below it. A property without `[CommandProperty]` is unreachable.
- **Deny-list.** `AccessLevel`, `Account`, `Serial`, `Deleted` and `Player` are denied on **writes**, in any
  path segment, at any script level, as a compile error with a runtime check behind it. On **reads** only
  `Account` is denied; the others pass the normal read gate, because `when: trigMob.Player` and staff
  exclusions need them.
- **Outranking.** Writes and actions refuse any object that outranks the script level: a mobile whose
  `AccessLevel` or account level is higher, or an item whose root parent is such a mobile. The check covers
  the root, every intermediate object on the path and the leaf owner, the way ModernUO `[props` does.
  `add`, `equip`, `give`, `take`, `freeze`, `delete`, `say` and `setOn` apply it; `msg`, `broadcast`,
  `sound` and `effect` do not.
- The script's own `spawner` and `entry` are reached through a curated list (`ScriptVisibleProperties`),
  separate from their `[CommandProperty]` levels.
- Script level is `modernSpawner.access.scriptLevel`, not per author.

## 7. Access levels and audit

Every minimum level is a shard setting read through `ServerConfiguration.GetOrUpdateSetting` into
`ModernSpawnerAccess`:

| Setting | Default | Gates |
|---|---|---|
| `modernSpawner.access.open` | GameMaster | Opening the gumps (double-click) and every gump response; a gump left open after a demotion stops working |
| `modernSpawner.access.editScripts` | GameMaster | Saving any script or condition |
| `modernSpawner.access.scriptLevel` | GameMaster | What scripts may read, write and create |
| `modernSpawner.access.attachBehavior` | GameMaster | Setting a spawner's behaviour (Tier 2) |
| `modernSpawner.access.importExport` | Developer | The import and export commands and gumps (`ImportModernSpawners`, `ImportXmlSpawners`, `ExportModernSpawner`); perf commands stay at Developer |
| `modernSpawner.audit.logAllActions` | false | Logs every script action, not only those touching players |
| `modernSpawner.audit.broadcastFailures` | true | Sends script failures to online staff at or above `open` (§8) |

The GameMaster defaults and the spawner's `[add` level (`[Constructible]`) all come from one constant,
`ModernSpawnerAccess.DefaultLevel`, so a developer moves them together in one place. The settings take it
only as the default written into `modernuo.json` on first start; a shard that already has the keys keeps its
configured values, while the `[add` level follows the constant.

Audit lines go to ModernUO's command log. Always logged: every script save (editor, spawner serial, hook,
old and new source) and every `delete`. Logged for actions that touch players: `give`/`add`/`equip` into a
player or a player's container, `take` from a player, `say` (with its text) and `freeze` on a player (`msg` is
not audited), and any property write when an object on the path touches a player. Detail text is
escaped so a script cannot forge log lines. Each hook records its last editor; a script that arrived by
import records `import:` and the editor the file named, or `import` when it named none. Every import path
writes an import line: the `[ModernSpawner` import commands, the XmlSpawner importer, the gump's
apply-from-file and the file manager's imports (with the staff member and the file), and ModernUO's
`[ImportSpawners` (one line per spawner from `ToSpawner`, without an editor, since ModernUO passes neither).

## 8. Compile, run and failures

- `ScriptCompiler.Compile(source, kind)` returns a `CompiledScript` with its `Errors`. Gump setters and the
  importer store only what the checked setter accepts; an invalid source that arrives by import or load is
  stored as it is and never runs.
- A runtime failure stops the whole script; statements already run keep their effects. A failure is a nil
  root written to or passed to an action, a failed conversion, denied access, an action that fails or the
  depth limit (10 nested script runs).
- A failure in a gating script counts as no: a failing `when:` is false, and a failing, false or
  non-compiling entry condition skips that attempt (nothing else spawns that cycle; the entry retries after
  `min(EffectiveMinDelay, 30 s)`). An **invalid before-spawn script
  vetoes the spawn** (fail closed), so a spawner whose guard no longer compiles stops spawning instead of
  spawning unguarded.
- Each failure is logged with the spawner serial, hook, line:column and message. `ScriptFailureBroadcast`
  also sends it to online mobiles at or above `modernSpawner.access.open`: one line per spawner per minute,
  at most 20 per minute shard-wide. A line is kept to about 200 characters: the spawner name (at most 40) and
  the message are cut with "…", and line breaks in them become spaces. Failures over the cap are counted, and the count goes out as one "N more
  script failures suppressed" line with the next failure after the minute rolls over. The broadcast is off
  when `modernSpawner.audit.broadcastFailures` is false.
- `when:` and spawn scripts allocate nothing per run, and a test proves it. Known gap: enum and decimal
  property writes still box.

## 9. Tier 2: behaviours (planned)

A `SpawnerBehavior` abstract class with virtual callbacks (`OnAttached`, `OnDetached`, `OnStarted`,
`OnStopped`, `OnSpawned`, `OnSpawnedDeath`, `OnTriggered`, `OnDeleted`), declared with
`[SpawnerBehavior("Name", "summary")]` and found by a one-time scan at `Configure()`. A spawner has one
optional `BehaviorName`. A behaviour exposes script functions statically with `[ScriptFunction]`, bound at
compile time; the compile cache key and the frame slot already carry `behaviorName`, currently always null.
Cross-spawner actions belong here, reaching other spawners through saved references and never by display
name.
