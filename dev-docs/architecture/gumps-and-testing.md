# Architecture: gumps, perf and testing

The staff gumps and perf counters as built, the staff UI target, and the test architecture. Part of the
[architecture](README.md).

## 1. Gumps and perf as built (`Gumps/`, `Perf/`)

Eight `DynamicGump`s on the current API. Four overflow their fixed heights; the trigger gump writes
unregistered keys; script fields are six lines of up to 239 characters (the cap a client enforces per text entry), with a compile status line. `SpawnerMetrics` is
an opt-in, zero-alloc counter set with seven `[ModernSpawnerPerf*` commands.

## 2. Target: staff UI

- Gumps compute height from content and paginate unbounded lists.
- `TriggerConfigGump` builds trigger objects; supports all types with typed fields.
- Script fields are six lines of up to 239 characters each, with a status line `(none)`, `OK` or `line L, col C: message`, and save through the checked setters, which refuse
  an invalid source and show its errors. A field is saved only when its text differs from what it was
  rendered with. A stored source the field cannot hold as it is (more than six lines, or a line over 239
  characters; only an import can store one) is shown read-only, as its first line and a note, and an OK
  never rewrites it. The D7 long-script path is still open.
- `[ModernSpawner` command (open by target, create at location, list nearby) and a context menu entry.
- Condition builder removed.
- `PropertyBuilderGump` edits an entry's fixed `Name Value` properties and its OnSpawn `target.X = random(a, b)`
  lines (`Gumps/PropertyBuilderText`); a merge that would pass the six-line field is refused.

## 3. Testing architecture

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
- **Clock.** `Server.dll` grants `InternalsVisibleTo("ModernSpawner.Tests")` (ModernUO #2636), so
  `ModernSpawnerTestServer` seeds `Core._now` to a fixed `FixedStartTime` (2020-01-01 12:00 UTC, outside the
  night windows the trigger tests use) and every run takes the same wall-clock branches.
  `ModernSpawnerTestServer.AdvanceClock` only ever moves it forward, and the clock is shared by the whole
  collection, so a test asserts on elapsed intervals, never on an absolute `Core.Now` deadline.
  `TimerWheelScope` gives a test its own timer wheel; its `Advance` moves the clock and the tick count
  together and fires the timers that came due.
- `Projects/ModernSpawner.Tests/Core/ModernSpawnerLifecycleTests.cs` is the current end-to-end suite over
  the fixture: spawn/kill/respawn, stop/start (with activate-script dispatch), dupe (asserts every field
  `CloneEntry` copies), DTO round trip, binary save round trip, and kill-hook dispatch (`OnSpawnedDeath`
  running the despawn script and handing the kill to `TriggerSystem`). Extend this suite as trigger gate,
  entry-rule placement and loot-application coverage is added.
- Parser tests remain; add "producer→parser" tests for every gump/importer-generated string.
- Benchmarks stay in `ModernSpawner.Benchmarks`; add a tick-loop allocation benchmark.
