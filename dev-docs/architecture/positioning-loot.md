# Architecture: positioning and loot

Spawn positioning rules and loot templates, as built and target. Part of the [architecture](README.md).

## 1. Positioning as built (`Positioning/`)

`PositioningRules` is a name→`IPositioningRule` registry with 14 rules. `ModernSpawner.GetSpawnPosition`
replaces the base implementation entirely (losing `SpawnPositionMode`, sector cache, spiral scan, house
blocking, multi-Z search) with: entry rule → entry offset → spawn bounds random → "smart" random → random.
There is no separate `SpawnArea` any more: `Spawner.SpawnBounds` is the one bounds, and `HomeRange` is a
computed view over it (its setter rewrites `SpawnBounds`), so the bounds branch is the normal path.

## 2. Loot as built (`Loot/`)

`LootTemplate` (guaranteed items, weighted tables, gold, clear flag) and a static in-memory
`LootTemplateRegistry` with JSON file load/save that nothing calls. Applied in the `OnSpawned(entry,
spawned)` hook — together with the entry's `OnSpawnScript` — after the base spawn path has placed the
entity.

## 3. Target

- `GetSpawnPosition(entry, spawned, map)`: if `entry.PositioningRule` is set, run the parsed rule (cached
  `ParsedRule` on the entry) with a `PositioningContext` carrying the triggering mobile; otherwise
  `base.GetSpawnPosition`. Spiral scanning is a `Spawner` capability (`SupportsSpiralScan`), not a
  `BaseSpawner` one; `ModernSpawner` opts in explicitly (or derives from `Spawner`, to be decided with D1).
  Remove `UseSmartPositioning`, `MaxZDelta`, `DefaultPositioner`, `_spawnArea` (use `SpawnBounds`), and the
  two duplicate `IsValidWater` copies.
- Rules validate their parameters at parse time; row/column indices live on the spawner.
- Loot templates load from `Distribution/Data/ModernSpawner/Loot/` in `Configure()` (files are small;
  synchronous is acceptable at startup) and via `[LootTemplates reload` (off-loop parse, on-loop swap).
