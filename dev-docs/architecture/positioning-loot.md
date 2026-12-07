# Architecture: positioning and loot

Spawn positioning rules and loot templates, as built and target. Part of the [architecture](README.md).

## 1. Positioning as built (`Positioning/`)

`PositioningRules` is a name→`IPositioningRule` registry with 14 rules. A rule checks its parameter text once, in
`TryParse`, and returns an immutable `ParsedPositioningRule`; an entry keeps that in a `PositioningSlot` beside its
`PositioningRule` string and parses again only when the string changes, so a spawn never parses text. Text that does
not parse is refused by the gumps with the parse error, kept as it came by a DTO import, and logged once.
`ModernSpawner.GetSpawnPosition(entry, spawned, map)` tries the entry's parsed rule, then its `SpawnAreaOffset`,
then ModernUO's base `GetSpawnPosition`: a rule that does not parse or finds no spot (`Point3D.Zero`) falls through,
so spawns keep the base sector cache, spiral scan (`Spawner.UseSpiralScan`, a settings-gump toggle and the DTO's
`useSpiralScan`), `SpawnPositionMode`, house blocking and multi-Z search. Rules get a `readonly struct
PositioningContext` by reference. `row_fill` and `column_fill` take their next grid cell from per-spawner counters
(`NextFillIndex`), which are not saved and which `Reset()` clears.
There is no separate `SpawnArea` any more: `Spawner.SpawnBounds` is the one bounds, and `HomeRange` is a
computed view over it (its setter rewrites `SpawnBounds`); base positioning draws its random tries from it.

## 2. Loot as built (`Loot/`)

`LootTemplate` (guaranteed items, weighted tables, gold, clear flag) and a static in-memory
`LootTemplateRegistry` with JSON file load/save that nothing calls. Applied in the `OnSpawned(entry,
spawned)` hook — together with the entry's `OnSpawnScript` — after the base spawn path has placed the
entity.

## 3. Target

- A region rule and item-id filters (`#ITEMID`/`#NOITEMID`); the no-surface `*` stays out.
- Loot templates load from `Distribution/Data/ModernSpawner/Loot/` in `Configure()` (files are small;
  synchronous is acceptable at startup) and via `[LootTemplates reload` (off-loop parse, on-loop swap).
