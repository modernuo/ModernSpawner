# Architecture: triggers (D2, D3)

The trigger subsystem as built: a state machine of gates and a pending-cycle queue on the spawner. Part of
the [architecture](README.md).

## 1. Code map (`Triggers/`)

`TriggerSystem` keeps one `TriggerSet` per registered spawner in a single dictionary, so a movement,
speech or kill dispatch does one lookup and then walks a typed list by index. Triggers are parsed from
`type:field:field` strings held as `List<TriggerDefinition>` (`{ Id, Text }`, stable `Guid.CreateVersion7`
ids). Registration goes through one guarded helper, `ModernSpawner.EnsureTriggersActive()`, the only
caller of `TriggerSystem.ActivateTriggers` outside the trigger system, within the engine project (tests
call it deliberately too, to build the stale-registration cases teardown has to survive): it deactivates
first — retiring the previous `TriggerSet`'s window timers and skill candidacy instead of leaving them
live alongside the replacement — rebinds trigger state by id, then re-registers only when the spawner is
not deleted, is `TriggerActivated` and actually has definitions. **Registration is independent of
`Running`** (A1/A2 of §2): `Start()`/`Stop()` only arm or disarm the timer and never call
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
actual cycle once it returns (§2). The generation stamp is what makes a request from a registration the
spawner has since replaced — a definition edit, a map move, a deactivation — a no-op instead of a cycle
run against state its trigger is no longer bound to. A trigger that matches but is refused does not end
the dispatch: the loop moves on to the next trigger until one is accepted.

## 2. State machine and tick precedence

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

## 3. Registration and dispatch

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

## 4. Grammar, clock and performance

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
