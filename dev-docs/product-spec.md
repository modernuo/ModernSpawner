# ModernSpawner — Product Specification

Status: draft v1, 2026-09-08. Rebuilt from a code audit after the original specs were lost; the §5 Status
columns now track the code on `main`. Sections marked **Decision** need a maintainer ruling; each carries the
recommended default the rest of this document assumes.

## 1. What it is

ModernSpawner is the advanced spawner for [ModernUO](https://github.com/modernuo/ModernUO). It replaces
XmlSpawner for shards that need more than the stock `Spawner`: scripted spawns, triggers, positioning rules,
sequenced encounters, loot overrides, and a migration path for existing XmlSpawner content.

It is a separate repository from ModernUO and consumes ModernUO as a submodule. It will not ship inside
ModernUO for the foreseeable future.

## 2. Who it is for

| Persona | Needs | Today's tool |
|---|---|---|
| **Shard owner / developer** (AccessLevel.Developer) | Deploy once, migrate an XmlSpawner world, keep it working across ModernUO upgrades | XmlSpawner fork, hand-patched |
| **World builder / GM** (GameMaster) | Place spawners, define entries and triggers, tune without code, export/import spawn sets | XmlSpawner gumps + books |
| **Event staff** (Counselor/GM) | Turn encounters on/off, respawn, inspect status | `[SpawnAdmin`, XmlSpawner gump |

Players never interact with it directly; they experience its output.

## 3. Positioning

| | ModernUO `Spawner` | XmlSpawner (legacy) | ModernSpawner (target) |
|---|---|---|---|
| Entries with props/params | yes | yes (slash DSL) | yes |
| Per-entry scripts, conditions | no | keyword DSL, runtime string parsing | compiled scripts, one language |
| Triggers | proximity only | proximity, speech, skill, TOD, property, external | proximity, speech, kill, skill, time windows, external |
| Positioning | random in bounds, sector cache | 15 prefixes | base positioning + named rules |
| Sequencing | no | subgroups, GOTO, hold | subgroups, sequential/group cycle |
| Loot overrides | no | via SET on Backpack | loot templates |
| Persistence | binary + JSON DTO | binary + XML DataSet | binary + ModernUO JSON DTO |
| Staff UI | one gump | gumps + books | gumps for structure; external editor for scripts (**Decision D7**) |
| Performance | hot-path clean | reflection per spawn | compiled accessors, zero-alloc paths |

## 4. Goals and non-goals

### Goals

- **G1** Spawn any `Mobile` or `Item` type with constructor parameters and property overrides, using ModernUO's own entry semantics.
- **G2** Triggers: proximity, speech, kill, skill use, game-time window, wall-clock window, external (`Trigger()` from scripts/commands). Triggers can *gate* a spawner (no spawning until triggered) or *fire* a spawn cycle.
- **G3** Positioning: keep every stock ModernUO positioning guarantee (sector cache, spiral scan, house blocking, multi-Z) and add named rules per entry (waypoint, relative, player-relative, absolute, perimeter, row/column fill, tile filters, water, near/avoid water, at-item), plus a spawn region that replaces a spawner's bounds as the area it spawns into.
- **G4** One script language for spawner hooks (activate/deactivate/before/after spawn), entry hooks (spawn/despawn), and entry conditions, with compile-time validation and errors visible to staff.
- **G5** Sequenced encounters: subgroups, Sequential and Group cycle modes, hold/advance/reset, per-entry delays.
- **G6** Loot templates applied at spawn, loaded from data files, editable without code.
- **G7** Import XmlSpawner `.xml` saves with a written report of what converted, what was approximated, and what was dropped.
- **G8** Match or beat XmlSpawner runtime cost; zero allocations on the per-tick and per-movement paths.
- **G9** Staff can do everything structural in-game; long scripts have a first-class authoring path that is not a 239-character text box.
- **G10** Round-trip a ModernSpawner losslessly through ModernUO's `[ExportSpawners`/`[ImportSpawners` so spawn sets live in `Distribution/Data/Spawns` like stock ones.

### Non-goals (v1)

- XmlSpawner attachments (XmlAttach), quests (XmlQuest), talking NPCs, XmlItems switches/traps. Separate projects if ever.
- 100% XmlSpawner keyword compatibility. Keywords are translated where a clean equivalent exists and reported otherwise.
- Reading XmlSpawner *binary world saves*. Migration is from XmlSpawner's `.xml` export only.
- Web/REST stats. Any external tool talks to the server through a dedicated, authenticated channel designed later (**D7**).
- In-world side-by-side replacement of live XmlSpawner items.

## 5. Feature scope for v1

"Status" is the state of the code on `main` (last checked 2026-12-06): update a row in the PR that changes it. "Target" is the v1 commitment.

### 5.1 Spawner and entries

| Feature | Status | v1 target |
|---|---|---|
| Entries with name, probability, max count, properties, parameters | Done | Single entry list shared with ModernUO base (**D1**) |
| Per-entry min/max delay override | Done | Implemented |
| Per-entry subgroup, Sequential/Group cycle, hold, advance, reset, auto-reset | Done | Kept; auto-reset survives restart |
| Group mode "whole group respawns together" | Done | Implemented as documented |
| Count/IsFull semantics | Done | `Count` = total live spawns cap, honoured by both timer and `Spawn()` |
| Start/Stop/Running/Reset/Respawn/Delete lifecycle | Done | All paths correct, including trigger and script hooks |
| Dupe | Done | Supported |
| Property list (tooltip) shows entries | Done | Shows first N entries like stock |
| `[SpawnAdmin` / stock gumps see entries | Done: entries are the shared base list and `CloneEntry` keeps modern fields; the stock gump's copy path has no test | Stock gumps, updated upstream to the entry interface, list and copy modern entries without losing modern fields (consequence of **D1**) |
| Per-entry enable/disable (XmlSpawner "lock") | Done: stored upstream as `Disabled` (written only when set), with `Enabled` derived from it | Implemented upstream on `SpawnerEntry` as `Enabled` (default true, omitted from JSON when true) so stock and modern spawners share it; disabled entries are skipped by selection and keep their live spawns |
| Notes | Done | Kept |

### 5.2 Triggers

| Feature | Status | v1 target |
|---|---|---|
| Proximity (≤24 tiles) | Done | Kept |
| Proximity beyond 24 tiles | Done | Range clamped with a warning; wider ranges need a ModernUO area-subscription API (tracked in `modernuo-prerequisites.md`) |
| Speech | Done | Kept; regex timeout; whether it may wake a stopped spawner is per-trigger (`wake:`) under **D2** |
| Kill | Done | Wired via a new upstream `BaseSpawner.OnSpawnedDeath` hook (the creature-death event fires after the spawner link is cleared) |
| Skill | Done | Wired to ModernUO's `SkillEvents.SkillUsed`, forwarded to players only (**D3**); outcome (any/success/failure) and min/max value-window semantics; `RequireLOS` is line of sight (`Mobile.InLOS`), not visibility; grammar owned by `SkillTrigger.Serialize()` |
| Game-time window | Done: re-registers on a map change and on a same-map move that changes `X / 16` | Constant derived from `Clock.SecondsPerUOMinute`; recomputed on a map change or a move that shifts the local clock (`X / 16`) |
| Wall-clock window | Partial: day/month filters apply to the open edge only; recurrence is exposed only as day/month filters | Day/month filters apply to the open edge only; weekly/monthly recurrence exposed |
| Legacy `timeofday` | Done | Retired as a trigger class; parses only as an alias onto `game_time_window` (importer maps to it) |
| Gate vs fire semantics | Done | Implemented as a state machine (gate set + bounded pending-cycle queue); tick precedence and event/administration transition table in `architecture/triggers.md` §2 |
| Triggers on stopped spawners | Done | Implemented: registered whenever `TriggerActivated`, independent of `Running`; an event on a stopped spawner queues a cycle and only starts the timer when the trigger carries `wake:true` |
| Composition (AND/OR) | Done as scoped | Implemented as scoped for v1: implicit OR across triggers plus a per-trigger `when:` expression; migration folds XmlSpawner's conjunctive proximity+speech+property triggers into one `speech` trigger with a `when:` condition; explicit AND groups still deferred |
| Definition grammar | Done | Implemented: one grammar per trigger's `Serialize()`; `wake:`/`mode:`/`when:` tokens are a suffix recognised only after each grammar's positional list; gumps and importers construct trigger objects through the definition-list wrappers rather than writing strings directly |

### 5.3 Scripting

| Feature | Status | v1 target |
|---|---|---|
| Language | Done: a strict Lua subset, compiled once and run on pooled frames; one language for all hooks and `when:` | One language: statements over the expression engine (**D4**) |
| Hooks | Done: 4 spawner + 3 entry hooks, including the entry `condition`, evaluated before each attempt to spawn from that entry; false or failed skips the attempt | Same, plus entry `condition` evaluated before each spawn of that entry |
| Actions | Done for the Tier-1 set: `cancel`, `spawn`, `despawn`, `goto`, `activate`, `deactivate`, `add`, `equip`, `give`, `take`, `freeze`, `delete`, `msg`, `say`, `broadcast`, `sound`, `effect`, `setOn`; `COMMAND` deliberately excluded. Cross-spawner actions are Tier 2 by design, through behaviours | Local actions only in Tier 1; cross-spawner actions through behaviours (Tier 2) |
| Conditionals | Done: `if … then … elseif … else … end` statements | `if … then … [else …]` statements |
| Values | Done: locals, hex literals, `random()`, property paths with `.`, Lua truthiness and `and`/`or` | expression values everywhere; hex literals; random(); property paths with `.` |
| Coercion | Done: the full matrix (numbers, hex, `TimeSpan`, `Point3D`, enums, map names); a failed conversion is a runtime failure, not a default. Known gap: enum and decimal property writes still box | Full matrix; failures are errors, not exceptions |
| Validation and errors | Done: compile errors with line and column returned to the caller; a refused gump save keeps the typed text in its field and shows the error in that field's status line; runtime errors logged and broadcast to online staff at or above `open`, once per spawner per minute, capped at 20 per minute | Compile errors returned to the caller; runtime errors logged and broadcast to online GMs once per spawner per minute |
| Re-entrancy | Done: events a script raises inside a cycle are queued, not nested, and the drain stops at 10 per spawner per round; nested script runs are limited to 10 | Depth limit 10 (XmlSpawner parity) |
| Persistence | Done: scripts stored on the spawner as plain strings; no registry | Scripts stored on the spawner and entry as strings; compiled programs cached by source |
| Access and audit | Done: shard access levels (`modernSpawner.access.*`), a script level with outranking and deny-list checks, audit log of script saves and player-touching actions | Settings in `modernuo.json`; audit through ModernUO's command log |

### 5.4 Positioning

| Feature | Status | v1 target |
|---|---|---|
| Base behaviour | Done: the entry rule, then its `SpawnAreaOffset`, then `BaseSpawner.GetSpawnPosition` (sector cache, spiral scan, `SpawnPositionMode`); a rule that does not parse or finds no spot falls through | Delegate to `BaseSpawner.GetSpawnPosition` unless an entry rule applies |
| Per-entry rule reachable | Done | Entry known before positioning (**D1** makes this natural) |
| Rule parameters | Done: each rule checks its parameters once and the entry keeps the parsed rule; the gumps refuse a rule that does not parse, with the error; a DTO import keeps it and logs it | Parsed once, cached on the entry, validated in gumps/importers |
| `player_relative` | Done | Receives the triggering mobile |
| Spawn region, `#ITEMID`/`#NOITEMID`, no-surface `*` | Done: a spawner-level `SpawnRegionName` replaces `SpawnBounds` as the spawner's area (base positioning, the area rules, and each creature's home), set in the settings gump, `[props`, the DTO (`spawnRegion`) and from XmlSpawner's `RegionName`; `items:`/`noitems:` filter by item id over statics and dynamic items, and all four id filters take `lo-hi` ranges; `*` correctly absent | A region (a spawner setting: in XmlSpawner it excludes the bounds); item-id filters yes; `*` no |
| Row/column fill state | Done: per-spawner counters, not saved, cleared by `Reset()` | Stored on the spawner, reset on Reset/Delete |
| `SpawnArea` vs `SpawnBounds` | Done: `SpawnBounds` is the only bounds, in the engine and in the export | One concept: `SpawnBounds` |
| `UseSmartPositioning`, `MaxZDelta`, `DefaultPositioner` | Done (Removed): the settings gump's smart toggle is now a spiral-scan toggle (`Spawner.UseSpiralScan`) | Removed; base positioning covers it |

### 5.5 Loot

| Feature | Status | v1 target |
|---|---|---|
| Template format | Done | Kept (JSON) |
| Loading | Not started: the loaders exist but nothing calls them; no `[LootTemplates` command | `Distribution/Data/ModernSpawner/Loot/*.json` loaded at Configure; `[LootTemplates reload` |
| Application | Done: applied at spawn, additive | Kept; `ClearDefaultLoot` documented as spawn-time only |
| UI | Not started | Entry gump exposes template name with validation; template editing stays file-based |

### 5.6 Persistence and export

| Feature | Status | v1 target |
|---|---|---|
| Binary world save | Done: schemas in `Migrations/`, tool manifest in `.config/`, save/load round trip tested (`Binary_RoundTrip_RebuildsSpawnedOverModernEntries`) | Tested; `Migrations/*.v0.json` generated; tool manifest in repo |
| ModernUO DTO (`[ExportSpawners`/`[ImportSpawners`) | Done: round-trip tests cover entries, scripts, triggers and cycle state | Canonical, lossless (**D5**) |
| Own JSON (`modernspawner/v1/spawner.json`) | Done (Removed): the commands and gumps read and write the DTO; an old file is refused with a "re-export" message | Removed |
| YAML script format | Done (Removed): scripts are strings in the DTO | Removed; scripts are strings in the DTO |
| Entry `Properties` syntax | Done: entries use ModernUO's `Name Value` pairs everywhere; the property builder writes fixed rows to `Properties` and random ranges as `target.X = random(a, b)` lines at the top of the OnSpawn script | One syntax: ModernUO's `Name Value` pairs; random ranges move to entry scripts (**D6**) |
| Export/import gump | Done: writes and reads the DTO under `Core.BaseDirectory/Exports/Spawners`, rejecting rooted, `..` and subfolder names; import applies a one-ModernSpawner file onto the open spawner | Uses the DTO path, rooted under `Core.BaseDirectory`, rejects rooted/`..` names |

### 5.7 XmlSpawner migration

See `xmlspawner-migration.md`. v1 target: offline conversion of `<Spawns><Points>` files into DTO JSON with
a report; live ModernUO import of the result.

Status: Partial. One in-game importer, `[ImportXmlSpawners`, reads `<Spawns><Points>` files and creates spawners
directly in the world. Spawn strings are translated into entries, spawn scripts, entry conditions and action entries;
a spawner with anything untranslatable imports **stopped**, with the original text and reason in its Notes and the
report, and approximations are listed in the report. Positioning prefixes, cross-spawner keywords and item-special
types are not translated. There is no offline conversion to DTO JSON yet.

### 5.8 Staff UI

| Feature | Status | v1 target |
|---|---|---|
| Main entry gump | Partial: opens from double-click (GameMaster by default, `modernSpawner.access.open`); no `[ModernSpawner` command or context menu | Fixed; opens from double-click, `[ModernSpawner` command, and context menu |
| Settings / Scripts / Export / Trigger / Condition gumps | Partial: every gump fits its frame (layout tests) and the trigger list paginates; heights are fixed constants | Heights computed from content; pagination where unbounded |
| Trigger editor | Partial: builds trigger objects; can add only proximity and the two time windows | Builds trigger objects; offers all trigger types |
| Script fields | Partial: six-line editable fields (239 characters per line) with a compile status line; sources over that stay read-only; no D7 path yet | Show read-only preview + compile status; edit via **D7** path |
| Condition builder | Not started: still exists and opens from the scripts and entry gumps | Removed until the external editor exists |
| Property builder | Done: reads and writes `Name Value` pairs; random rows become OnSpawn range lines, which it reads back and replaces while keeping every other line; a refused script or an invalid row applies nothing | Emits the canonical `Properties` syntax |
| Access level | Done: open and every gump response at GameMaster, import/export at Developer, perf commands at Developer (settings `modernSpawner.access.open` / `importExport`) | GameMaster for open/edit; Developer for import/export/perf (**D8**) |

## 6. Distribution

**Decision D0 — how a shard consumes ModernSpawner.** Recommended: source-level. The shard adds this
repository as a submodule beside their ModernUO checkout (or inside it under `Projects/ModernSpawner`) and
adds the project to their solution. Reasons: ModernSpawner requires engine changes that reach ModernUO as
individual upstream pull requests, so until each one merges the submodule is pinned to that PR's head;
ModernUO's `Directory.Build.props` pins RIDs and the serialization generator per-project; and
code-generated events and `protected` hooks do not survive a DLL boundary well.
A prebuilt DLL into `Distribution/Assemblies` remains possible for shards on a ModernUO release that already
contains every prerequisite, and `AssemblyHandler` discovers `Configure`/`Initialize`, commands and
`[JsonDiscoverableType]` in it, but it is not the primary path for v1. (Engine prerequisites and the PR each
one is waiting on are listed in `modernuo-prerequisites.md`.)

## 7. Compatibility

- Requires ModernUO `main` plus any open PRs listed in `modernuo-prerequisites.md` (the submodule is pinned to a PR head while one is open).
- .NET 11, C# 15, same analyzers and rules as ModernUO.
- Era-agnostic: nothing in ModernSpawner checks `Core.AOS` etc.; loot behaviour differs by era only through `BaseCreature`.
- World saves: every serialized type stays at version 0, edited in place, until the first release; from then on each change bumps the version with a `MigrateFrom`. Saves produced by the pre-rebuild code (`XmlSpawner-for-Modernuo`) are **not** supported; there are no known deployments.

## 8. Quality bar

- Every spawn-path behaviour has an xunit test that constructs a real `ModernSpawner` on a test map (ModernUO's `TestServerInitializer` pattern). No feature is "covered by in-game testing" alone.
- Hot paths (tick, movement dispatch, spawn) add no allocations beyond constructing the spawned entity itself; engine overhead per spawn and per movement event has an allocation and CPU budget measured by benchmark during the phase that implements each path, not at the end.
- `dotnet build -c Analyze` clean.
- Every string a gump or importer produces is parsed by a test through the same parser the runtime uses.
- Every ModernUO change is a ModernUO PR with a line in `modernuo-prerequisites.md`, and none regresses the engine's hot paths (measured; shards run 12k+ spawners).

## 9. Release criteria (v1)

1. Every §5 row's Status is **Done**, or **Done as scoped** where its Target states the narrower v1 scope.
2. A stock-shard smoke script: place, add entries, spawn, kill, respawn, stop, start, export, import, restart server, repeat.
3. An XmlSpawner sample save (≥ 200 spawners) migrates with a report and runs.
4. Every prerequisite PR merged into ModernUO main; submodule on main.
5. README, this spec, architecture and migration docs current.

## 10. Decisions required

Rulings recorded 2026-09-08 (maintainer). "Ruled" means the default below is now the decision, with the
stated conditions.

| ID | Question | Decision | Status |
|---|---|---|---|
| **D0** | Distribution: source submodule vs DLL | Source submodule for v1; DLL later | Open (default assumed) |
| **D1** | Entry ownership | Change ModernUO: abstract entry ownership (`architecture/entries.md` §2), including any streamlining of `BaseSpawner` that makes it more agnostic. **Condition:** no performance regression; trade-offs reported before merge | **Ruled** |
| **D2** | Trigger semantics | State machine: gate set (windows) + bounded pending-cycle queue (events); `architecture/triggers.md`. **Condition:** no per-tick/per-movement cost growth at 12k+ spawners; implementation reviewed | **Ruled and implemented** (perf condition met) |
| **D3** | Skill trigger source | Upstream `SkillEvents.SkillUsed` hook (ModernUO #2636) | **Ruled** |
| **D4** | Script language | Retire ModernSpawner's current `SET/Hits/100` command syntax (a copy of XmlSpawner's style, not XmlSpawner itself); add statements and actions on top of the existing, tested expression engine rather than writing a new engine | **Ruled and implemented (Tier 1)** |
| **D4** Tier 2 | Behaviours | A C# `SpawnerBehavior` seam for cross-spawner actions and encounter logic that scripts deliberately cannot express; built: attach by name with `Name Value` settings, callbacks after the matching Tier-1 hook, compile-time bound script functions, the `SpawnedDeath` event for cross-spawner encounters, and the `KillWaveGauntlet` sample (`architecture/script-language.md` §9) | **Ruled and implemented** |
| **D5** | Canonical export format | ModernUO `SpawnerDto`; own JSON and YAML removed; generalise upstream where needed | **Ruled and implemented** |
| **D6** | Entry `Properties` syntax | ModernUO's `Name Value` pairs; ranges/expressions live in entry scripts | **Ruled and implemented** |
| **D7** | Long-script authoring | External staff tool with an authenticated channel to the server (offline authoring alone is insufficient: staff have no box access). A structured, non-free-text gump representation of the expression language is a second option to explore. Gumps show read-only previews meanwhile | **Ruled** (direction); design pending |
| **D8** | Gump access level | GameMaster | Open (default assumed) |
| **D9** | XmlSpawner migration scope | Offline `.xml` → DTO JSON with report; lossless translation only; unreproducible encounter logic imports **stopped** with a report line | Open (default assumed). The stopped rule is built into the in-game importer; the offline DTO converter is not |
| **D10** | Action entries and per-spawn lifetimes | Wanted. Entity-free action entries and per-entry despawn timers, compiled once at definition time; no per-spawn string parsing | **Ruled** (perf condition). Action entries are built; per-spawn lifetimes are not |
| **D11** | Base class | Derive from `Spawner`; where `Spawner` is not extensible enough, add virtuals/hooks upstream rather than bypassing it | **Ruled** |
| **D12** | Per-entry enable/disable | Add `Enabled` to ModernUO's `SpawnerEntry` (default true, not written when default) so both stock and modern spawners get XmlSpawner's entry lock | **Ruled** |
