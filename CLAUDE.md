# ModernSpawner

Advanced spawner engine for [ModernUO](https://github.com/modernuo/ModernUO), built to replace XmlSpawner.
.NET 11, single-threaded game loop, same rules and conventions as ModernUO.

**This repository requires ModernUO.** It is consumed as the `ModernUO/` git submodule, and the build,
style rules, dev-docs, and Claude skills all come from there. Run `git submodule update --init` after
cloning. The submodule tracks ModernUO `main`. Engine changes ModernSpawner needs go upstream as ModernUO
pull requests; until a PR merges, the submodule may be pinned to that PR's head commit (see
`dev-docs/modernuo-prerequisites.md`).

## Layout

- `Projects/ModernSpawner/` — the engine (namespace `Server.Engines.ModernSpawner`). Primary editing target.
- `Projects/ModernSpawner.Tests/` — xunit tests. Run after every change.
- `Projects/ModernSpawner.Benchmarks/` — BenchmarkDotNet; standalone, no ModernUO reference.
- `ModernUO/` — submodule. Do NOT edit files inside it from this repo. Engine changes go upstream as
  ModernUO pull requests from branches off `main` (see "ModernUO changes" below).
- `dev-docs/` — committed, **living** specs and design docs for this project. Only current documents live
  here; nothing historical.
- `docs/` — gitignored. Working notes (implementation guide, audits, reviews) and anything historical:
  `docs/archive/` holds the pre-rebuild documents, which are **not** authoritative — verify any claim there
  against the code. Proposals, decisions and history logs also go here, never in `dev-docs/`.

## Build and test

```sh
dotnet build ModernSpawner.slnx            # builds ModernUO Server/UOContent from the submodule too
dotnet test Projects/ModernSpawner.Tests   # the lifecycle collection boots a ModernUO test server
dotnet build -c Analyze                    # analyzers + Rules.ruleset
```

`Directory.Build.props` here applies only to `Projects/**`; the submodule keeps its own.
`TreatWarningsAsErrors` is on. The ModernUO serialization generator is referenced directly by
`ModernSpawner.csproj` (it is a private asset in ModernUO and does not flow through project references).
World-backed tests (`Projects/ModernSpawner.Tests/Core/ModernSpawnerLifecycleTests.cs`) share a
process-wide ModernUO bootstrap in `Projects/ModernSpawner.Tests/Fixtures/ModernSpawnerTestServer.cs`
and run in a `DisableParallelization` xunit collection; use that fixture for any new test that needs a
live spawner rather than standing up World/Core state by hand. The 12k-spawner trigger perf harness
(`Projects/ModernSpawner.Tests/Perf/TriggerPerfHarness.cs`) is part of that count but is a no-op unless
`MODERNSPAWNER_PERF=1` is set, so the default run stays sub-second.

### Gump verification

Gumps are checked in two layers. `Projects/ModernSpawner.Tests/Gumps/` decodes each gump's 0xDD packet
(`GumpLayout.FindProblems()`) for every scenario in `Projects/ModernSpawner.Preview/GumpPreviewScenarios.cs`:
elements outside the frame, colliding reply or text-entry ids, page buttons to missing pages, empty pages.
For a visual check, `[GumpPreview <gump> <scenario>` opens any scenario on a live server.
`Projects/ModernSpawner.DevServer` runs a local test shard under `dotnet watch` (output goes to
`bin/shard` when `TestShardDir` is set), so a saved gump edit shows up at the next `[GumpPreview`.
The scripts that stage that shard and screenshot it with a client are machine-specific and kept
out of the repo (`tools/` is gitignored).

## Rules

All ModernUO rules apply. The brief below is the ModernUO **Code Audit Rules** as they apply to this repo,
and it is enough for writing code here: an implementer does not need to read `ModernUO/CLAUDE.md`. Read the
full rule there (and its linked dev-doc) only when a change touches something the brief does not settle, such
as background work, a non-v0 serialization change, or an upstream bug. Branch-level reviews check against
the full rules.

- **Threading:** one game loop. No threads, `Task.Run`, `lock`, `volatile` or concurrent collections touching
  game state (`ModernUO/dev-docs/threading-model.md`).
- **Serialization:** partial classes; a new one gets `[SerializationGenerator(0)]`; `TimerExecutionToken` is never a
  `[SerializableField]`; use `allowFieldChange:`/`fieldChanged:` for setters with side effects, and
  `[DeserializeTimer]`/`[SaveFlag]` where they fit (`ModernUO/dev-docs/serialization.md`). ModernSpawner is
  **unreleased**: its types stay at version 0 and are edited in place. No version bumps, no `MigrateFrom`,
  no migration tests. After any field change, regenerate the v0 schema JSON in
  `Projects/ModernSpawner/Migrations/` with `dotnet tool run ModernUOSchemaGenerator -- ModernSpawner.slnx`.
- **Hot paths** (tick, movement, speech, script run): no LINQ tier 3, no reflection, no `StringBuilder`, no
  `new List<T>`. Use `PropertyAccessorCache`, `ValueStringBuilder` (`using var`), `PooledRefList<T>`, and
  `STArrayPool<T>.Shared` (never `ArrayPool<T>.Shared`).
- **World access:** never iterate `World.Mobiles`/`World.Items`; use `map.GetMobilesInRange<T>()` and the like.
- **Deletion:** cancel timers and null `Item`/`Mobile` references in `OnDelete`/`OnAfterDelete`.
- **Ticks:** compare `Core.TickCount` values only by subtraction (`a - b < 0`), never use 0 or the sign as a
  sentinel, and seed deadlines from a real tick (`ModernUO/dev-docs/tick-counts.md`).
- **Strings:** on `Send*`/`Say`/`AddLabel`/`AddHtml`/`IPropertyList.Add`, pass the `$"..."` literal straight
  in, with no ternaries, prebuilt locals, `.ToString()`, or concatenation in holes. Use `{x:L}` for
  lowercase.
- **Property lists:** literals are holes (`$"{"label"}\t{value}"`), and `GetProperties` never calls
  `InvalidateProperties()`.
- **Gumps:** no gump may render empty; validate in a static `DisplayTo()` before constructing.
- **Logging:** `LogFactory.GetLogger(typeof(T))`, never `Console.WriteLine`.
- **Style:** braces on all control flow; `_camelCase` private fields; switch expressions where readable. If
  code depends on an era (`Core.AOS` and the like), ask which era to target.
- **Comments** explain why, never what changed. Before a PR leaves draft, sweep `git diff main...HEAD` for
  change narrative, review dialogue, hedges and commented-out code.
- **Workflow:** a bug you were not asked to fix gets reported to the user, not fixed. Nothing goes upstream
  (issue, PR, push) until the user has read the exact draft and approved it.

ModernSpawner-specific:

- Scripts and expressions parse once and execute many times. Never re-parse a script per spawn tick.
- `ModernSpawner : Spawner` owns `List<ModernSpawnerEntry>` where `ModernSpawnerEntry : SpawnerEntry`; the
  base contract (`Entries`, `EntrySpan`, `CreateEntry`, `AddEntryCore`, …) runs over it and the lifecycle
  hooks (`OnStarted`, `OnSpawned`, `OnSpawnedDeath`, entry-aware `GetSpawnPosition`) carry the modern
  behaviour. Never add a parallel entry list or hide base members with `new`.
- Triggers are a state machine, not a bool: dispatch (`OnMovement`/`OnSpeech`/kill/skill) never spawns —
  a match calls `spawner.RequestCycle(trigger, in context)`, which only mutates spawner state (cooldown,
  refractory, the pending-cycle queue) and asks `TriggerSystem` for a drain; the outermost dispatch runs
  the cycle once it returns. All of that state (the gate set, the queue, cooldowns, kill counts, per-entry
  deadlines) lives on the spawner, so a tick never looks anything up. See `dev-docs/architecture/triggers.md` §2
  for the tick-precedence and event transition table.
- Trigger definitions are `TriggerDefinition { Id, Text }` with a stable id generated once; mutate the list
  only through `AddTriggerDefinition`/`RemoveTriggerDefinitionAt`/`ClearTriggerDefinitions` — they assign
  the id and call `EnsureTriggersActive()` for you. Never call `TriggerSystem.ActivateTriggers` directly:
  it is not idempotent on its own, and within `Projects/ModernSpawner`, `ModernSpawner.EnsureTriggersActive`
  is its only caller (tests call it deliberately, to build the stale-registration cases teardown has to
  survive). Registration follows `TriggerActivated` and the definition list, never `Running` — `Start()`/
  `Stop()` only arm or disarm the timer.
- Proximity uses `Item.HandlesOnMovement`/`OnMovement`, speech uses `HandlesOnSpeech`, skill uses
  `Server.Misc.SkillEvents.SkillUsed` (players only). Extended (beyond 24-tile) proximity is clamped to
  `Core.GlobalMaxUpdateRange` with a warning.
- Per-event-trigger tokens (`wake:`, `mode:`, `when:`) are a suffix, recognised only after a grammar's full
  positional list — never write one where a positional field could be misread as a token name.

## ModernUO changes

When ModernSpawner needs an engine change (a `protected` member, a new hook), make it in the ModernUO repo on
a branch off `main` (use a worktree under `C:\Repositories\ModernUO`), open a ModernUO pull request, then pin
the submodule here to the PR head until it merges and to `main` afterwards. Record the change, its reason and
the PR number in `dev-docs/modernuo-prerequisites.md`. Do not fork engine code into this repo. Performance is
the overriding requirement for any ModernUO change: no new allocations or virtual dispatch on per-tick or
per-movement paths without a measurement.

## Dev-docs and skills

ModernUO reference docs live at `ModernUO/dev-docs/` (see the table in `ModernUO/CLAUDE.md`). Most relevant here:
`serialization.md`, `gump-system.md`, `timers.md`, `event-scheduler.md`, `commands-targeting.md`,
`string-handling.md`, `threading-model.md`, `property-lists.md`, `code-standards.md`.

Claude skills are **opt-in** and live in `ModernUO/dev-docs/claude-skills/`. They are not auto-loaded.
Enable one with:

```sh
mkdir -p .claude/skills/<name> && cp ModernUO/dev-docs/claude-skills/<name>.md .claude/skills/<name>/SKILL.md
```

`.claude/` is gitignored, so skills are enabled per clone. Offer the relevant skills when the task matches:

| Task | Skills |
|---|---|
| Any `.cs` edit | `modernuo-code-audit` (keep this one enabled) |
| Spawner / entry / serialization work | `modernuo-serialization`, `modernuo-content-patterns`, `modernuo-timers` |
| Gumps | `modernuo-gump-system`, `modernuo-commands-targeting` |
| Triggers, events, scheduling | `modernuo-events`, `modernuo-event-scheduler`, `modernuo-timers` |
| Scripting / expressions / string work | `modernuo-string-handling` |
| Commands | `modernuo-commands-targeting` |
| XmlSpawner import / migration | `migrate-from-runuo/migrate-foundation`, `migrate-from-runuo/migrate-systems` |

## Project docs

Read the document for your topic, not the whole tree. The architecture files are small enough to read
whole. Each of the other three large docs (~5.5k tokens each) opens with numbered sections. Read only the
section you need: get line numbers from `grep -n '^#' <doc>`, or from the doc-index outline where that tool
is installed (`dev-docs/.doc-index/` is a local, gitignored build).

| Doc | Purpose |
|---|---|
| `dev-docs/product-spec.md` | What ModernSpawner is for, who uses it, feature scope, decisions D1–D12 (§10) |
| `dev-docs/architecture/README.md` | System context, cross-cutting facts, and the map of the architecture files |
| `dev-docs/architecture/entries.md` | `Core/`: spawner, entries, spawn flow; entry ownership (D1) |
| `dev-docs/architecture/triggers.md` | Trigger state machine, tick precedence, dispatch, grammar, perf (D2, D3) |
| `dev-docs/architecture/script-language.md` | Script language design: grammar, roots, functions, access, failures, Tier 2 (D4) |
| `dev-docs/architecture/persistence.md` | Save formats, importers and exporters; the DTO target (D5, D6) |
| `dev-docs/architecture/positioning-loot.md` | Positioning rules and loot templates |
| `dev-docs/architecture/gumps-and-testing.md` | Staff gumps, perf counters, test fixture and suites |
| `dev-docs/scripting.md` | Author's guide to the spawner script language |
| `dev-docs/xmlspawner-migration.md` | Importing XmlSpawner files: column mapping, spawn-string translation, gaps |
| `dev-docs/modernuo-prerequisites.md` | Engine changes needed upstream, with their PRs |
| `docs/archive/` (gitignored) | Historical, untrusted |
