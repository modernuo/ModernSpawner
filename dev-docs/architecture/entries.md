# Architecture: entries and the spawn path

How a spawner owns its entries and spawns them, and the entry-ownership design (D1). Part of the
[architecture](README.md).

## 1. Core as built (`Core/`)

`ModernSpawner` derives from `Spawner` and adds 28 serialized fields (v0, orders 0–27): `_spawnEntries`
(`List<ModernSpawnerEntry>`, field 0), four script source strings (1–4), `ReturnToSpawnOnIdle` (5), the
trigger definition list and the `TriggerActivated` flag (6–7), `_notes` (8), five fields of cycle-mode
state (9–13), and the D2 trigger runtime — the pending-cycle queue (14), `MaxPendingCycles` (15), the
refractory range and its absolute deadline (16–18) and the per-definition state list (19) — then the
last sequence advance (20) and the last editor of each of the four hook scripts (21–24), and the behaviour's name and settings (25–26, `[SaveFlag]`, so a
spawner without a behaviour writes nothing for them; see `script-language.md` §9), and the spawn region's name (27,
`[SaveFlag]`; see `positioning-loot.md` §1).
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

Spawn flow: the timer calls the overridden `OnTick`, which applies the T0–T6 precedence of `triggers.md` §2 and either
parks (leaving the timer unarmed) or runs one cycle. `Spawn()` is no longer the tick path — it is the
manual API (M1), trigger-bypassing and deadline-bypassing, and both it and the tick end in the same
private cycle body. That body runs the before-spawn script veto, defrags, then selects an entry by cycle
mode (`SpawnWeightedOne` for Random/Sequential, `SpawnAllEntries` for `AllEntries`) over `_spawnEntries`
with plain `for` loops, filtering on `IsEligible && (bypassDeadlines || entry.IsDue(now))`, and calls the
base `Spawn(entry, out flags)` for the chosen entry. That base call positions the entity through the
entry-aware `GetSpawnPosition(entry, spawned, map)` override (entry `PositioningRule`, else the entry's
`SpawnAreaOffset`, else ModernUO's base positioning) and, once placed, calls `OnSpawned(entry, spawned)`
to apply the entry's loot template and `OnSpawnScript`. An **action entry** (`IsActionEntry`: empty `SpawnedName`) skips `Spawn(entry, out flags)`.
It runs the entry condition, then the spawn script with `target = nil`, and counts as placed with
`Valid = None`. It never joins `Spawned`, so it never fills and is not part of `Count`; with no spawn script it
does nothing. Each attempt then moves the entry's own
`NextEligible`: its full delay after a placement, `min(30s, MinDelay)` after a failure. On death,
`OnSpawnedDeath(entry, spawned, killer)` notifies `TriggerSystem` for kill triggers and runs the entry's
`OnDespawnScript`.

## 2. Entry ownership (D1)

### 2.1 Options considered

| Option | ModernUO change | ModernSpawner change | Result |
|---|---|---|---|
| **A. Abstract entry ownership** (archived plan Phase 1) | `BaseSpawner` works over an `IReadOnlyList` of a shared abstract entry type provided by the subclass; `CreateEntry` factory; `Spawner`/`Proximity`/`Region` own `List<SpawnerEntry>` (v13 migration moves `_entries` down); gumps/DTO/commands use that abstract entry type | Own `List<ModernSpawnerEntry>` becomes *the* list; `ModernSpawnerEntry` implements the shared abstract entry type; delete the parallel `_modernSpawned`, temp-entry trick, `new` hides | Every base member works; stock gumps, `[SpawnAdmin`, DTO see modern entries; positioning knows the entry |
| B. Subclass entry | `AddEntry` becomes virtual/`CreateEntry`; base `_entries` deserialization must construct the subclass (generator does not support polymorphic lists) → still needs a base change to let the subclass own serialization of the list | `ModernSpawnerEntry : SpawnerEntry` | Same benefits as A once the list-serialization problem is solved, which is most of A anyway |
| C. Virtualise everything | ~12 members virtual (`Start/Stop/Defrag/Remove/RemoveSpawns/CountSpawns/RemoveEntry/RemoveSpawn/IsFull/NextSpawn/GetProperties`) | Override all of them, keep two lists | Base gumps/DTO/`[EditSpawner` still blind; every new base feature needs another override |

**Decision (D1, D11): A**, implemented as subclass-owned entries over the concrete `SpawnerEntry` base
class — Option B's shape, once B's list-serialization problem was solved, rather than a separate
abstract entry interface; see §2.2 for what actually merged. `ModernSpawner` derives from `Spawner`,
the first concrete owner of the abstract contract; C was rejected as a treadmill. Performance constraint:
entry access goes through a concrete-typed `ReadOnlySpan<SpawnerEntry>` (`EntrySpan`), not `List<T>` or
per-entry interface dispatch, so the once-per-spawn-cycle (minutes apart, not per-tick or per-movement)
entry selection loop gained no measurable cost — measured before merge. The per-entry `Enabled`/`Disabled`
flag (D12) is part of the same upstream change (`SpawnerEntry` v2).

### 2.2 Shape as merged (ModernUO side, PR #2621)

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
for its own list, and any subclass owning a different list — `ModernSpawner` included (§2.3) — must call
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
`Spawner`. `ModernSpawner : Spawner` (§2.3) instead declares its own `List<ModernSpawnerEntry>` and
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

### 2.3 Shape of A (ModernSpawner side)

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
