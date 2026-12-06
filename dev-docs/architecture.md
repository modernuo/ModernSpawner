# ModernSpawner — Architecture

Status: draft v1, 2026-09-08. Describes the code as it is (§2–3) and the target design the product spec
assumes (§4–9). Decisions are labelled with the IDs from `product-spec.md` §10.

## 1. System context

```
ModernUO (submodule, main + open prerequisite PRs)        ModernSpawner (this repo)
┌──────────────────────────────────────────┐              ┌──────────────────────────────────────────┐
│ Server: Item, Mobile, Map, Timer, World, │◄─references──│ Projects/ModernSpawner                   │
│   AssemblyHandler, EventSink, Json       │              │   Core        spawner, entry, commands   │
│ UOContent: BaseSpawner, SpawnerEntry,    │              │   Triggers    7 triggers + TriggerSystem │
│   SpawnerDto, EventScheduler, Clock,     │              │   Scripting   script language (Lua subset)│
│   CreatureEvents, gumps, [ExportSpawners │              │   Positioning rules + registry           │
└──────────────────────────────────────────┘              │   Loot        templates + registry       │
        ▲ Configure/Initialize discovery,                 │   Serialization DTO, JSON, XML           │
        │ [JsonDiscoverableType], CommandSystem           │   Gumps       8 DynamicGumps             │
        └─────────────────────────────────────────────────│   Perf        metrics + commands         │
                                                          └──────────────────────────────────────────┘
```

ModernSpawner is a single assembly loaded by ModernUO. It participates in the engine through five seams:

| Seam | Mechanism | Used by |
|---|---|---|
| Item lifecycle | `ModernSpawner : BaseSpawner : Item` (serialization generator, timers, OnDelete, dupe) | Core |
| Bootstrap | `AssemblyHandler.Invoke("Configure"/"Initialize")` finds static `Configure()`/`Initialize()` | `ModernSpawnerConfiguration`, `ModernSpawnerAccess`, commands, perf |
| Events | `Item.HandlesOnMovement/OnMovement`, `HandlesOnSpeech/OnSpeech`, `Timer`, `EventScheduler`, `CreatureEvents` | Triggers |
| Persistence | Generator-attributed fields; scripts are plain string fields; `SpawnerDto` polymorphic JSON via `[JsonDiscoverableType]` | Core, Scripting, Serialization |
| Commands and UI | `CommandSystem.Register`, `DynamicGump` | Commands, Gumps |

Everything runs on the game loop. There are no threads, locks or `Task.Run` anywhere in the assembly.

## 2. Subsystems as built

### 2.1 Core (`Core/`)

`ModernSpawner` derives from `Spawner` and adds 27 serialized fields (v0, orders 0–26): `_spawnEntries`
(`List<ModernSpawnerEntry>`, field 0), four script source strings (1–4), three positioning flags (5–7), the
trigger definition list and the `TriggerActivated` flag (8–9), `_notes` (10), five fields of cycle-mode
state (11–15), and the D2 trigger runtime — the pending-cycle queue (16), `MaxPendingCycles` (17), the
refractory range and its absolute deadline (18–20) and the per-definition state list (21) — then the
last sequence advance (22) and the last editor of each of the four hook scripts (23–26).
`ModernSpawnerEntry` derives from `SpawnerEntry` and adds 14 extra fields (0–13): scripts, delays,
positioning rule, group, LOS, area offset, range, loot template, subgroup, `NextEligible` and the last
editor of each of its two scripts (12–13) — the six `SpawnerEntry` fields and the `Disabled` flag come from
the base class.

**Entry ownership.** `ModernSpawner` owns `_spawnEntries` and implements the base contract over it:
`Entries` and `EntrySpan` (via `ReadOnlySpan<SpawnerEntry>.CastUp`) expose it to `Spawner`/`BaseSpawner`,
and `CreateEntry`, `AddEntryCore`, `RemoveEntryCore`, `ClearEntriesCore`, `AdoptEntries` (converting a
foreign entry with `CloneEntry` and carrying its live spawns over with `TransferSpawned`) and `CloneEntry`
(copying the 11 modern fields) let every base spawn path — `Spawn`, `Defrag`, `Remove`,
`RemoveAllEntries`, dupe, DTO and binary round trips — run over `ModernSpawnerEntry` with no parallel
list. Typed conveniences (`ModernEntries`, `AddModernEntry`) remain for callers that want
`ModernSpawnerEntry` directly instead of the base `SpawnerEntry` view. This replaced an earlier
"dual-list" design where the spawner kept its own `_spawnEntries` alongside an always-empty base
`_entries`; that design, and the bugs it caused, is history — see `docs/audit/core.md` §3.

Spawn flow: the timer calls the overridden `OnTick`, which applies the T0–T6 precedence of §5 and either
parks (leaving the timer unarmed) or runs one cycle. `Spawn()` is no longer the tick path — it is the
manual API (M1), trigger-bypassing and deadline-bypassing, and both it and the tick end in the same
private cycle body. That body runs the before-spawn script veto, defrags, then selects an entry by cycle
mode (`SpawnWeightedOne` for Random/Sequential, `SpawnAllEntries` for `AllEntries`) over `_spawnEntries`
with plain `for` loops, filtering on `IsEligible && (bypassDeadlines || entry.IsDue(now))`, and calls the
base `Spawn(entry, out flags)` for the chosen entry. That base call positions the entity through the
entry-aware `GetSpawnPosition(entry, spawned, map)` override (entry `PositioningRule`, else the entry's
`SpawnAreaOffset`, else the spawner's own positioning) and, once placed, calls `OnSpawned(entry, spawned)`
to apply the entry's loot template and `OnSpawnScript`. An **action entry** (`IsActionEntry`: empty `SpawnedName`) skips `Spawn(entry, out flags)`.
It runs the entry condition, then the spawn script with `target = nil`, and counts as placed with
`Valid = None`. It never joins `Spawned`, so it never fills and is not part of `Count`; with no spawn script it
does nothing. Each attempt then moves the entry's own
`NextEligible`: its full delay after a placement, `min(30s, MinDelay)` after a failure. On death,
`OnSpawnedDeath(entry, spawned, killer)` notifies `TriggerSystem` for kill triggers and runs the entry's
`OnDespawnScript`.

### 2.2 Triggers (`Triggers/`)

`TriggerSystem` keeps one `TriggerSet` per registered spawner in a single dictionary, so a movement,
speech or kill dispatch does one lookup and then walks a typed list by index. Triggers are parsed from
`type:field:field` strings held as `List<TriggerDefinition>` (`{ Id, Text }`, stable `Guid.CreateVersion7`
ids). Registration goes through one guarded helper, `ModernSpawner.EnsureTriggersActive()`, the only
caller of `TriggerSystem.ActivateTriggers` outside the trigger system, within the engine project (tests
call it deliberately too, to build the stale-registration cases teardown has to survive): it deactivates
first — retiring the previous `TriggerSet`'s window timers and skill candidacy instead of leaving them
live alongside the replacement — rebinds trigger state by id, then re-registers only when the spawner is
not deleted, is `TriggerActivated` and actually has definitions. **Registration is independent of
`Running`** (A1/A2 of §5): `Start()`/`Stop()` only arm or disarm the timer and never call
`EnsureTriggersActive`, so a stopped spawner keeps hearing its own triggers and a `wake:` one can restart
it. The mandatory callers are the `TriggerActivated` setter; `AddTriggerDefinition`/
`RemoveTriggerDefinitionAt`/`ClearTriggerDefinitions` (the only way to mutate the definition list — they
wrap the generated collection helpers so the change is tracked for serialization first); the deferred
`[AfterDeserialization(false)]` load hook; and every construction path that hands back an already-running
spawner (`OnAfterDuped`, `ModernSpawnerDto.ToSpawner`, both JSON importer entry points,
`XmlSpawnerImporter`). Wiring:

| Trigger | Source event | Wired |
|---|---|---|
| proximity | `Item.OnMovement` (24-tile radius, engine-fixed; wider ranges clamp to `Core.GlobalMaxUpdateRange`) | yes |
| speech | `Item.OnSpeech` (15/18-tile radius); regex match has a timeout | yes |
| kill | `OnSpawnedDeath` via `BaseSpawner.NotifySpawnedDeath`, called from `BaseCreature.OnDeath` | yes, tested |
| skill | `SkillEvents.SkillUsed` → `ModernSpawnerEvents.OnSkillUsed` (players only) → `TriggerSystem.OnSkillUse` | yes, tested |
| game_time_window | one transition timer; `timeofday` is retired as a trigger class and parses only as an alias onto this one | yes; real time per game hour is derived from `Clock.SecondsPerUOMinute` (5 s per UO minute → 5 real minutes per game hour) |
| wall_time_window | `EventScheduler` + `BaseScheduledEvent` subclass; day/month filters apply to the open edge only, by design | yes |

Dispatch never calls `Spawn()` directly: a match calls
`spawner.RequestCycle(trigger, set.Generation, in context)`, which only mutates spawner state (cooldown,
refractory, the pending-cycle queue) and asks `TriggerSystem` for a drain; the outermost dispatch runs the
actual cycle once it returns (§5). The generation stamp is what makes a request from a registration the
spawner has since replaced — a definition edit, a map move, a deactivation — a no-op instead of a cycle
run against state its trigger is no longer bound to. A trigger that matches but is refused does not end
the dispatch: the loop moves on to the next trigger until one is accepted.

### 2.3 Scripting (`Scripting/`)

One language: a strict Lua subset (D4, Tier 1; the full design is in §6). `Scripting/Language/` holds the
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

### 2.4 Positioning (`Positioning/`)

`PositioningRules` is a name→`IPositioningRule` registry with 14 rules. `ModernSpawner.GetSpawnPosition`
replaces the base implementation entirely (losing `SpawnPositionMode`, sector cache, spiral scan, house
blocking, multi-Z search) with: entry rule → entry offset → spawn bounds random → "smart" random → random.
There is no separate `SpawnArea` any more: `Spawner.SpawnBounds` is the one bounds, and `HomeRange` is a
computed view over it (its setter rewrites `SpawnBounds`), so the bounds branch is the normal path.

### 2.5 Loot (`Loot/`)

`LootTemplate` (guaranteed items, weighted tables, gold, clear flag) and a static in-memory
`LootTemplateRegistry` with JSON file load/save that nothing calls. Applied in the `OnSpawned(entry,
spawned)` hook — together with the entry's `OnSpawnScript` — after the base spawn path has placed the
entity.

### 2.6 Serialization (`Serialization/`, `Core/ModernSpawner.Dto.cs`, `Migration/`)

Four formats:

| Format | Writer/Reader | Completeness |
|---|---|---|
| Binary world save | generator | complete; round trip tested (`Binary_RoundTrip_RebuildsSpawnedOverModernEntries`) |
| ModernUO `SpawnerDto` JSON | `ModernSpawner.Dto.cs` | complete: base fields (base `Group` included), `List<ModernSpawnerEntry>` entries, scripts, options, trigger definitions as `{ id, text }`, `maxPendingCycles`, the refractory range and cycle state; round trip tested, and `ToSpawner` registers the imported triggers. Runtime state — queued cycles, cooldowns, kill counts, `RefractoryUntil`, entry deadlines — is world-save only and never exported |
| Own JSON `modernspawner/v1/spawner.json` | `SpawnerJsonExporter/Importer` | drops 8 entry fields, cooldowns, and the D2 fields the DTO carries (`maxPendingCycles`, the refractory range, trigger definition ids — triggers are bare strings, so ids are minted fresh on import); property syntax unusable (V-1) |
| XmlSpawner `.xml` | `XmlSpawnerImporter` (`<Spawns><Points>`; `[ImportXmlSpawners`), spawn strings through `Migration/XmlSpawnTranslator` | partial: translated or stopped (`xmlspawner-migration.md` §4) |

### 2.7 Gumps and perf (`Gumps/`, `Perf/`)

Eight `DynamicGump`s on the current API. Four overflow their fixed heights; the trigger gump writes
unregistered keys; script fields are six lines of up to 239 characters (the cap a client enforces per text entry), with a compile status line. `SpawnerMetrics` is
an opt-in, zero-alloc counter set with seven `[ModernSpawnerPerf*` commands.

## 3. Cross-cutting facts

- **Assembly boundary.** ModernSpawner subclasses `BaseSpawner` from another assembly. Anything the base
  keeps `private`/`private protected`/non-virtual is unreachable. ModernUO PR #2619 widened the DTO
  helpers for exactly this reason.
- **Serialization generator** must be referenced directly (`PrivateAssets="all"` upstream). Every
  serialized type is at v0 until the first release (see CLAUDE.md); its `Migrations/*.v0.json` is
  regenerated by `ModernUOSchemaGenerator` whenever its fields change. The repo has five: `ModernSpawner`,
  `ModernSpawnerEntry`, `PendingCycle`, `TriggerDefinition` and `TriggerRuntimeState`.
- **Bootstrap order.** `EventScheduler.Configure` runs before world load, so scheduling during
  deserialization is safe; the `TriggerSystem` instance and the `ModernSpawnerAccess` settings are created in `Configure()`.
- **Hot paths.** `OnTick`→`Spawn()`, `OnMovement` (every step of every mobile within 24 tiles of a spawner
  with proximity triggers), `OnSpeech`, and script execution per spawn. The closure and temp-entry
  allocations the dual-list design forced on the spawn path are gone: entry selection is plain `for` loops
  over `_spawnEntries` and the base `Spawn(entry, out flags)` is handed the real entry. `TriggerContext`
  is a `readonly record struct` passed `in`, so proximity, speech, kill and skill dispatch allocate
  nothing, and the skill candidate list carries each spawner's `TriggerSet` so an attempt costs one
  dictionary lookup for the map and none per candidate.
- **Script execution** allocates nothing: a `when:` or spawn script runs on a pooled frame, and a test
  proves it (zero bytes per run). The known gap is property writes of enum and decimal values, which still
  box on the write path; numeric and boolean writes do not.
- **Trigger definition strings** are `Split` only in `Parse`, once at activation, never per event; `when:`
  scripts are compiled there too.

## 4. Target: entry ownership (D1)

### 4.1 Options considered

| Option | ModernUO change | ModernSpawner change | Result |
|---|---|---|---|
| **A. Abstract entry ownership** (archived plan Phase 1) | `BaseSpawner` works over an `IReadOnlyList` of a shared abstract entry type provided by the subclass; `CreateEntry` factory; `Spawner`/`Proximity`/`Region` own `List<SpawnerEntry>` (v13 migration moves `_entries` down); gumps/DTO/commands use that abstract entry type | Own `List<ModernSpawnerEntry>` becomes *the* list; `ModernSpawnerEntry` implements the shared abstract entry type; delete the parallel `_modernSpawned`, temp-entry trick, `new` hides | Every base member works; stock gumps, `[SpawnAdmin`, DTO see modern entries; positioning knows the entry |
| B. Subclass entry | `AddEntry` becomes virtual/`CreateEntry`; base `_entries` deserialization must construct the subclass (generator does not support polymorphic lists) → still needs a base change to let the subclass own serialization of the list | `ModernSpawnerEntry : SpawnerEntry` | Same benefits as A once the list-serialization problem is solved, which is most of A anyway |
| C. Virtualise everything | ~12 members virtual (`Start/Stop/Defrag/Remove/RemoveSpawns/CountSpawns/RemoveEntry/RemoveSpawn/IsFull/NextSpawn/GetProperties`) | Override all of them, keep two lists | Base gumps/DTO/`[EditSpawner` still blind; every new base feature needs another override |

**Decision (D1, D11): A**, implemented as subclass-owned entries over the concrete `SpawnerEntry` base
class — Option B's shape, once B's list-serialization problem was solved, rather than a separate
abstract entry interface; see §4.2 for what actually merged. `ModernSpawner` derives from `Spawner`,
the first concrete owner of the abstract contract; C was rejected as a treadmill. Performance constraint:
entry access goes through a concrete-typed `ReadOnlySpan<SpawnerEntry>` (`EntrySpan`), not `List<T>` or
per-entry interface dispatch, so the once-per-spawn-cycle (minutes apart, not per-tick or per-movement)
entry selection loop gained no measurable cost — measured before merge. The per-entry `Enabled`/`Disabled`
flag (D12) is part of the same upstream change (`SpawnerEntry` v2).

### 4.2 Shape as merged (ModernUO side, PR #2621)

`BaseSpawner.Entries.cs` declares the abstract owner contract, typed on the concrete `SpawnerEntry` base
class throughout — no interface anywhere:

```csharp
public abstract partial class BaseSpawner
{
    public abstract IReadOnlyList<SpawnerEntry> Entries { get; }             // cold, read-only view
    protected abstract ReadOnlySpan<SpawnerEntry> EntrySpan { get; }         // hot loops, zero-alloc
    protected abstract SpawnerEntry CreateEntry(
        string name, int probability, int maxCount, string properties, string parameters);
    protected abstract void AddEntryCore(SpawnerEntry entry);
    protected abstract bool RemoveEntryCore(SpawnerEntry entry);
    protected abstract void ClearEntriesCore();
    protected abstract void AdoptEntries(IReadOnlyList<SpawnerEntry> entries); // legacy save / DTO import
    protected virtual SpawnerEntry CloneEntry(SpawnerEntry source);           // deep copy; no spawns
    protected static void TransferSpawned(SpawnerEntry source, SpawnerEntry target);
    protected void RebuildSpawned();                                          // rebuild Spawned, re-arm timer
}
```

`CreateEntry` is the one factory per owner that keeps each owner's serialized list concrete for the
generator — the rationale that survives from the interface sketch this section used to carry. `AdoptEntries`
takes ownership of entries built elsewhere (a legacy save or a DTO import); an owner that converts a
foreign entry into its own type must carry its live spawns across with the static `TransferSpawned`
helper, since `CloneEntry` deliberately does not copy them. `RebuildSpawned` rebuilds the `Spawned`
registry from `EntrySpan` and re-arms the timer; `Spawner` calls it from the base `[AfterDeserialization]`
for its own list, and any subclass owning a different list — `ModernSpawner` included (§4.3) — must call
it again from its own `[AfterDeserialization]` once that list is loaded.

Lifecycle hooks live in `BaseSpawner.Hooks.cs`, all `protected virtual`, all typed on `SpawnerEntry`:
`OnStarted()`/`OnStopped()` (after `Start()`/`Stop()`), `OnBeforeSpawn(entry) => true` (veto point before
construction), `OnConfigureSpawned(entry, spawned)` (after property application, before positioning, so
computed properties (D6) apply first), `GetSpawnPosition(entry, spawned, map)` (entry-aware, defaults to
the entry-agnostic overload), `OnSpawned(entry, spawned)` (after placement) and
`OnSpawnedDeath(entry, spawned, killer)`, reached through the public `NotifySpawnedDeath(spawned, killer)`
that `BaseCreature.OnDeath` calls while the spawner link is still intact.

`Spawner` (`[SerializationGenerator(2)]`) is the first concrete owner: it declares
`[SerializableField(2)] List<SpawnerEntry> _entryList` and implements the abstract members directly over
it; `ProximitySpawner`/`RegionSpawner` inherit that ownership unchanged since they already derive from
`Spawner`. `ModernSpawner : Spawner` (§4.3) instead declares its own `List<ModernSpawnerEntry>` and
re-implements the same members over that list — two sibling concrete owners of one abstract contract, not
an interface layer over both.

`SpawnerEntry` (`[SerializationGenerator(2, false)]`) gained a `Disabled` flag (`Enabled` is its inverted
public toggle, so the common enabled case writes nothing) that weighted selection now skips, and
`protected BaseSpawner Parent => _parent` with a public `SetParent(BaseSpawner)` so an out-of-assembly
owner can re-parent an entry it adopts in `AdoptEntries`.

Save migration: `BaseSpawner` bumped to v13. The existing `MigrateFrom(V10Content/V11Content/V12Content)`
legacy readers keep populating their own `Entries` field as before; each now finishes by calling
`AdoptEntries(content.Entries ?? [])` so the concrete owner takes the list over exactly once, instead of
`BaseSpawner` keeping its own `_entries` field for `AfterDeserialization` to rebuild from. Old readers and
their encoding are untouched.

DTO: `SpawnerDto` is an `abstract record` with `abstract IReadOnlyList<SpawnerEntry> EntryView { get; }`;
each concrete DTO owns its own typed collection and overrides the view (`SpawnerDataDto.Entries :
List<SpawnerEntry>`, `ModernSpawnerDto.Entries : List<ModernSpawnerEntry>`), and `BaseSpawner.ApplyDto`
calls `AdoptEntries(dto.EntryView)` — it never touches entries itself.

Copy operations are explicit on the base: `RemoveAllEntries()` (deletes every live spawn, then
`ClearEntriesCore()`) and `CopyEntriesTo(BaseSpawner target)` (clones this spawner's entries onto `target`
via `CreateEntry`/`CloneEntry`); `BaseSpawner.OnAfterDuped` and `SpawnerControllerGump.CopyEntry` both use
`CopyEntriesTo` so modern entry fields survive duplication and controller copies.

### 4.3 Shape of A (ModernSpawner side)

This shape is implemented (ModernSpawner main after the port PR) exactly as listed below, with two
differences from the original plan noted inline.

- `ModernSpawnerEntry : SpawnerEntry` (class inheritance; only the extra fields are declared here).
  Because it lives in another assembly, it must declare
  `[DirtyTrackingEntity] private BaseSpawner Owner => Parent;` so its generated setters mark the
  spawner dirty (see `modernuo-prerequisites.md`, generator follow-up).
- `ModernSpawner.Entries => _spawnEntries`; `CreateEntry` returns a `ModernSpawnerEntry`; the temp-entry
  path, `_modernSpawned`, `RemoveModernEntry`, `ModernSpawned`, and the `new` `AddEntry`/`Start`/`Stop`
  hides were deleted. **Difference:** `ModernEntries` and `AddModernEntry` were kept as typed
  conveniences over the base `SpawnerEntry`-typed contract, not deleted — callers that want
  `ModernSpawnerEntry` directly (tests, gumps) still use them.
- `Spawn()` override keeps cycle-mode selection and calls `base.Spawn(entry, out flags)`.
- **Difference:** `OnBeforeSpawn(entry)` is not overridden. The before-spawn script veto (`cancel()`, or an invalid stored before-spawn script) runs
  inline at the top of `Spawn()`, ahead of `Defrag()` and entry selection, rather than through the base
  hook. `OnSpawned(entry, spawned)` applies loot and the entry spawn script as planned.
- `GetSpawnPosition(entry, spawned, map)` applies the entry rule, else the entry's `SpawnAreaOffset`, else
  `base`.
- Start/Stop hooks: `BaseSpawner.Start/Stop` gained `protected virtual OnStarted/OnStopped` callbacks
  (upstream change), overridden here so `Running = …` reaches trigger activation and the
  activate/deactivate scripts.

## 5. Triggers (D2, D3) — as built

- **Two trigger classes.** *Gate* triggers (`wall_time_window`, `game_time_window`) open and close a
  spawner's gate; `timeofday` is retired as a class and parses only as an alias onto `game_time_window`.
  *Event* triggers (proximity, speech, kill, skill, and the external `Trigger()` source) each buy at most
  one spawn cycle per accepted match and never latch.
- **State lives on the spawner**, not the trigger system, so a tick compares fields and does no lookup:
  the open-gate set (a `ulong` bitmask over definition index, with a `List<int>` overflow past 64), a
  bounded FIFO of pending cycles (`PendingCycle { TriggerId, TriggeringMobile }`, `0..MaxPendingCycles`
  entries, default 1), a spawner-wide `RefractoryUntil`, per-definition `TriggerRuntimeState
  { CooldownUntil, KillCount }` keyed by the definition's stable `Id`, and a per-entry `NextEligible`
  deadline with failure backoff.
- **Tick authorization** (`IsAuthorizedForTick`): `Running && !Deleted && GateOpen && !IsFull &&
  (EventCount == 0 || PendingCycleCount > 0)`. `GateOpen` is true whenever the spawner has no gates, is not
  `TriggerActivated`, or at least one window is currently open.
- **Tick precedence** (`OnTick`, evaluated top to bottom, first match wins) and the rest of the state
  machine, by row id (T = tick, E = event acceptance, D = drain, G = gate edge, A = administration,
  M = manual API, L = load, X = delete, F = base arms a tick):

  | Row | Meaning |
  |---|---|
  | T0 | Deleted or not running: nothing, never re-arm |
  | T1 | Base `Group`: any spawn alive → park until removed; else if authorized → consume one pending slot (if any), run the bulk group respawn once, re-arm |
  | T2 | Gate closed: park until a gate opens |
  | T3 | Full: park until a spawn is removed |
  | T4 | Event-sourced with nothing queued: park until an event |
  | T5 | No entry due: arm at the earliest future entry deadline |
  | T6 | Otherwise: pop one slot if event-sourced, run the cycle, re-arm at the earliest deadline |
  | E0 | Event candidate not accepted: no state change |
  | E1 | Accepted, `mode:now`, running/open/not full: push a slot; drain once the dispatch that raised it returns |
  | E2 | Accepted, `mode:now`, gate closed or full: `Max > 0` → push and wait (T2/T3 arm later); `Max = 0` → drop |
  | E3 | Accepted, `mode:tick`: push a slot; arm an immediate tick so it runs with normal T0–T6 ordering |
  | E4 | Accepted, stopped, `wake:true`: push a slot, `Start()`; run as E1/E2 if it started, else keep the slot |
  | E5 | Accepted, stopped, `wake:false`: `Max > 0` → push; `Max = 0` → drop |
  | E6 | Queue already at `Max`: reject before any acceptance side effect |
  | D1 | Drain requested but deleted/stopped/deactivated/gate-closed/full: discard the slot if deleted/deactivated, else keep it |
  | G1 | Gate opens, `0 → 1`, running: add the id; run a cycle now (event-free) or drain one queued slot (event-sourced); re-arm |
  | G2 | Gate opens, already open or the set stays non-empty: add the id only |
  | G3 | Gate closes, `1 → 0`: remove the id; live spawns and queued cycles are untouched |
  | G4 | Gate closes, id absent/stale: no-op |
  | A1 | `Start()`: arms the timer only; never reparses or re-registers |
  | A2 | `Stop()`: stops the timer only; registration, cooldowns, counters and gate schedulers stay live |
  | A3 | `TriggerActivated` false→true, definitions change, or map/location change: (re)register, hydrate the gate set and counts silently, rebind state by id |
  | A4 | `TriggerActivated` true→false: unregister; clears the gate set, the queue and any pending drain |
  | A5 | `MaxPendingCycles` changed: clamp ≥ 0; lowering trims the oldest queued slots |
  | M1 | Manual `Spawn()`/indexed `Spawn(entry)`/script `spawn()`: bypasses triggers and entry deadlines; queue and cooldowns untouched |
  | M2 | `Respawn()`: trigger-bypassing bulk op; queue untouched; re-arms only if running |
  | M3 | `Reset()`: stops and clears spawns; clears the queue, cooldowns, refractory and kill counters; keeps registration |
  | M4 | `ResetTrigger()`: clears the queue and cancels any pending drain |
  | L1 | Load, activated and not deleted: rebind state by id, clamp the queue, hydrate the gate set from the clock, register; no spawn during load |
  | L2 | Load, deactivated or deleted: no registration; queue cleared |
  | X1 | Delete: invalidate the registration first, cancel timers and drains, unregister after lifecycle scripts |
  | F1 | A spawn is removed or `Count` changes: the resulting tick follows T0–T6 as usual |

- **Acceptance order** (`RequestCycle`, every check runs before any state change): registration live →
  the trigger matches (kill triggers evaluate here, since their threshold is spawner state; every other
  class arrives already evaluated by its dispatcher) → the trigger's own `CooldownUntil` has passed → the
  spawner's `RefractoryUntil` has passed → the `when:` expression passes → the queue has room, or
  (`MaxPendingCycles == 0`) the cycle can run right now. Only an accepted event moves the cooldown and the
  refractory, together.
- **Drain after dispatch.** A trigger match never calls `Spawn()`. `RequestCycle` mutates state and asks
  `TriggerSystem` to drain the spawner; the outermost dispatch (proximity, speech, kill, skill, or a
  script's `spawn()`) runs the actual cycle once it returns. A cycle's own scripts can raise further
  events; those queue into the same drain list rather than nesting, bounded by 10 drains per spawner per
  outer round (matching the script recursion limit) and by a per-spawner re-entry guard.
- **Registration is independent of `Running`.** `Start()`/`Stop()` only arm or disarm the timer; the
  `TriggerActivated` setter, the definition-list mutators (`AddTriggerDefinition`/
  `RemoveTriggerDefinitionAt`/`ClearTriggerDefinitions` — the only way to change the list), load and
  delete are what (re)register. A stopped spawner keeps hearing its own triggers, and an event with
  `wake:true` can restart it.
- **Rulings that affect semantics.** The kill counter advances on every counted kill, including while its
  trigger is on cooldown, and resets only when a cycle is accepted (otherwise `kill:N>1` could never fire).
  `mode:` is ignored when `MaxPendingCycles = 0` — there is no slot to defer into, so the event runs now or
  is dropped; the migrator compensates by mapping XmlSpawner's `SpawnOnTrigger=false` to
  `MaxPendingCycles = 1` plus `mode:tick`. Only the `mode:now` drain path bypasses per-entry deadlines — a
  `mode:tick` slot later consumed by a `mode:now` drain still gets the bypass, and a gate's window-open
  cycle (G1) honours deadlines like a timer cycle. On a base-`Group` spawner, T1's "any spawn alive → park,
  else one bulk respawn" applies identically whether the cycle source is the tick, a drained slot, or a
  gate opening. `wake:`/`mode:`/`when:` are recognised only as a suffix after each grammar's full
  positional list, so a positional value spelled like a token is never misread.
- **Shape.** `TriggerSet` (one per registered spawner, in one dictionary keyed by spawner) replaces six
  per-type dictionaries; gate and pending-cycle state stay on the spawner so ticks do no lookup.
  `TriggerContext` is a `readonly record struct` passed `in`; `ITrigger.Evaluate` is pure (reads
  `TriggerRuntimeState` but never writes it) and contains no iterator (`yield`). Extended proximity clamps
  to `Core.GlobalMaxUpdateRange` with a warning.
- **Kill.** `CreatureEvents.CreatureDeathEvent` fires *after* `Mobile.OnDeath`, which deletes non-player
  mobiles and clears `Spawner` on the way, so `bc.Spawner` is null by then. `BaseSpawner.OnSpawnedDeath(entry,
  spawned, killer)` (an upstream hook, merged) is invoked from `BaseCreature.OnDeath` before base death
  runs, while the link is intact. Death is distinct from removal (taming, pickup, delete). Because the
  notification precedes removal, `RequireAllDead` is evaluated against the spawner's live count with the
  dying spawn excluded — otherwise the kill that actually clears the pack could never satisfy it.
- **Skill.** `SkillCheck`'s four `Mobile_SkillCheck*` handlers raise `SkillEvents.SkillUsed(Mobile, Skill,
  bool success)` once per attempt (short-circuited attempts included; not raised when the mobile lacks the
  skill). `ModernSpawnerEvents.OnSkillUsed` forwards only players (`mobile is { Player: true }`) to
  `TriggerSystem.OnSkillUse`, which pre-scans `SkillTrigger.MatchesSkill` before allocating a
  `TriggerContext` so spawners with no matching trigger allocate nothing. `SkillTrigger` adds an outcome
  filter (any/success/failure) and a min/max skill-value window on top of range and line-of-sight. Line of
  sight is `Mobile.InLOS`: `CanSee` ends in `Item.Visible`, which a spawner never is. Dispatch iterates a
  pooled snapshot of the registration map, because a script reached from `Trigger()`'s drain can delete or
  register a spawner.
- **Grammar.** One definition grammar per trigger's `Serialize()`; gumps and importers construct trigger
  objects and call it. The per-event-trigger tokens (`wake:true|false`, `mode:now|tick`, `when:<expr>`) are
  a suffix recognised only after the grammar's full positional list.
- **Clock.** `timeofday` is retired and parses only as an alias onto `game_time_window`. The game-time
  window derives real time per game hour from `Clock.SecondsPerUOMinute` (5 s per UO minute, so a game
  hour is 5 real minutes and a game day two real hours) rather than restating it. A map change
  re-registers a spawner's triggers, so a gate recomputes its window against the new map's clock and
  skill candidacy moves with it. The local clock also shifts by one minute per 16 tiles of X
  (`Clock.GetTime`), so a same-map move that changes `X / 16` re-registers a spawner that holds a
  game-time gate; other moves re-register nothing.
- **Performance** (D2's own condition: no per-tick/per-movement regression at 12k+ spawners). Measured in
  `Release`, 12,000 spawners on one map, one player walking a 2,000-step lap: movement-dispatch steady
  state was ~144–162 ns/call and 72 B/call before D2, ~131–133 ns/call and 0 B/call after; ticking the
  whole population (gate closed or open, queues empty) costs roughly 49–70 ns/call, 0 B/call either way.
  BenchmarkDotNet micro-benchmarks (mock types, no ModernUO reference) cover `TriggerSet` lookup and the
  request/drain path in isolation. Run the world-backed harness with:
  ```sh
  MODERNSPAWNER_PERF=1 dotnet test Projects/ModernSpawner.Tests \
    --filter "FullyQualifiedName~TriggerPerfHarness" --logger "console;verbosity=detailed"
  ```
  and the micro-benchmarks with `dotnet run -c Release --project Projects/ModernSpawner.Benchmarks --triggers`.

## 6. One script language (D4)

Tier 1, the language, is built. Tier 2, behaviours, is planned and described last. The design is
the D4 design. The author's guide, with examples, is `scripting.md`.

### 6.1 Grammar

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

### 6.2 Roots per hook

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

### 6.3 Functions and actions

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

### 6.4 Values and coercion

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

### 6.5 Property access and safety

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

### 6.6 Access levels and audit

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
| `modernSpawner.audit.broadcastFailures` | true | Sends script failures to online staff at or above `open` (§6.7) |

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

### 6.7 Compile, run and failures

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

### 6.8 Tier 2: behaviours (planned)

A `SpawnerBehavior` abstract class with virtual callbacks (`OnAttached`, `OnDetached`, `OnStarted`,
`OnStopped`, `OnSpawned`, `OnSpawnedDeath`, `OnTriggered`, `OnDeleted`), declared with
`[SpawnerBehavior("Name", "summary")]` and found by a one-time scan at `Configure()`. A spawner has one
optional `BehaviorName`. A behaviour exposes script functions statically with `[ScriptFunction]`, bound at
compile time; the compile cache key and the frame slot already carry `behaviorName`, currently always null.
Cross-spawner actions belong here, reaching other spawners through saved references and never by display
name.

## 7. Target: persistence and export (D5, D6)

- **One export format**: ModernUO `SpawnerDto`. `ModernSpawnerDto` gains `List<ModernSpawnerEntryDto>`
  (all entry fields), `triggers: List<{ id, text }>` (the pre-id shape, a bare definition string, still
  reads), `maxPendingCycles`, `refractoryMin`/`refractoryMax`, `cycleMode`, `currentSubgroup`,
  `sequentialResetTime/To`, `holdSequence`. `WhenWritingDefault` defaults handled with `ShouldSerialize`
  modifiers like upstream `homeRange`. Own JSON removed with its gumps' import/export switched
  to the DTO path.
- **Entry `Properties`** use ModernUO's `Name Value` syntax everywhere. `PropertyBuilderGump` emits it;
  `{min-max}` ranges become `target.Str = random(80, 120)` in the entry spawn script.
- **Scripts** are plain strings in the DTO; there is no registry (§6).
- **Migrations**: `Projects/ModernSpawner/Migrations/` with v0 schemas; `.config/dotnet-tools.json` in this
  repo pointing at `ModernUOSchemaGenerator`; CI asserts schemas are current.

## 8. Target: positioning and loot

- `GetSpawnPosition(entry, spawned, map)`: if `entry.PositioningRule` is set, run the parsed rule (cached
  `ParsedRule` on the entry) with a `PositioningContext` carrying the triggering mobile; otherwise
  `base.GetSpawnPosition`. Spiral scanning is a `Spawner` capability (`SupportsSpiralScan`), not a
  `BaseSpawner` one; `ModernSpawner` opts in explicitly (or derives from `Spawner`, to be decided with D1).
  Remove `UseSmartPositioning`, `MaxZDelta`, `DefaultPositioner`, `_spawnArea` (use `SpawnBounds`), and the
  two duplicate `IsValidWater` copies.
- Rules validate their parameters at parse time; row/column indices live on the spawner.
- Loot templates load from `Distribution/Data/ModernSpawner/Loot/` in `Configure()` (files are small;
  synchronous is acceptable at startup) and via `[LootTemplates reload` (off-loop parse, on-loop swap).

## 9. Target: staff UI

- Gumps compute height from content and paginate unbounded lists.
- `TriggerConfigGump` builds trigger objects; supports all types with typed fields.
- Script fields are six lines of up to 239 characters each, with a status line `(none)`, `OK` or `line L, col C: message`, and save through the checked setters, which refuse
  an invalid source and show its errors. A field is saved only when its text differs from what it was
  rendered with. A stored source the field cannot hold as it is (more than six lines, or a line over 239
  characters; only an import can store one) is shown read-only, as its first line and a note, and an OK
  never rewrites it. The D7 long-script path is still open.
- `[ModernSpawner` command (open by target, create at location, list nearby) and a context menu entry.
- Condition builder removed.

## 10. Testing architecture

- `Projects/ModernSpawner.Tests/Fixtures/ModernSpawnerTestServer.cs` boots a ModernUO test server and
  places a `ModernSpawner` on a **non-Internal** test map (`BaseSpawner.Spawn` refuses `Map.Internal`).
  ModernUO's own `TestServerInitializer` (in `UOContent.Tests`) is `internal` to that assembly, so this is
  a copy of the initializer modelled on it — not an upstream `InternalsVisibleTo` grant — that also loads
  `ModernSpawner.dll` and runs `ModernSpawnerConfiguration.Configure()`; it reuses ModernUO's own map table
  through `Server.Tests.Maps.TestMapDefinitions` (a project reference) so the two cannot drift.
  `Projects/ModernSpawner.Tests/Fixtures/ModernSpawnerFixture.cs` is the xunit `ICollectionFixture` that
  calls `Initialize()` once per process; every world-backed test carries
  `[Collection("Sequential ModernSpawner Tests")]` (`DisableParallelization = true`) since the bootstrap
  and `World` are process-global singletons.
- Known limitation: `Core._now` is `internal` to `Server.dll` with `InternalsVisibleTo` naming only
  `Server.Tests` and `UOContent.Tests`, so `ModernSpawnerTestServer` cannot seed the loop clock and
  `Core.Now` stays `DateTime.MinValue` for this host. Nothing on the spawner lifecycle paths currently
  depends on an absolute wall clock, but a future test that reads or advances the clock needs the
  prerequisite in §11.
- `Projects/ModernSpawner.Tests/Core/ModernSpawnerLifecycleTests.cs` is the current end-to-end suite over
  the fixture: spawn/kill/respawn, stop/start (with activate-script dispatch), dupe (asserts every field
  `CloneEntry` copies), DTO round trip, binary save round trip, and kill-hook dispatch (`OnSpawnedDeath`
  running the despawn script and handing the kill to `TriggerSystem`). Extend this suite as trigger gate,
  entry-rule placement and loot-application coverage is added.
- Parser tests remain; add "producer→parser" tests for every gump/importer-generated string.
- Benchmarks stay in `ModernSpawner.Benchmarks`; add a tick-loop allocation benchmark.

## 11. ModernUO prerequisites created by this design

Tracked in `modernuo-prerequisites.md`: DTO helper visibility (done), abstract entry ownership (§4.2,
done), `OnStarted/OnStopped` and `OnConfigureSpawned` virtuals (done), `OnSpawnedDeath` hook (done),
`SkillEvents.SkillUsed` (done, #2636) with `InternalsVisibleTo("ModernSpawner.Tests")` on `Server.csproj`
(so the test fixture can seed `Core._now`), virtual `BaseSpawner.OnTick` and `group` in the stock DTO
(done, #2640 — §5 needs a tick gate that does not also gate manual `Spawn()`), GUID-based replacement in
`[ImportSpawners` (today it deletes co-located same-type spawners and calls `Respawn()` unconditionally,
`ImportSpawnersCommand.cs:259`), sector-range movement subscription (deferred).

## 12. Review history

- 2026-09-08 Codex (gpt-6-astra) review of the audit and these specs: `docs/reviews/2026-09-08-codex-spec-review.md`
  (uncommitted). Its verified corrections are folded into §4–§10 and into `xmlspawner-migration.md`.
