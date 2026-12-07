# Architecture: positioning and loot

Spawn positioning rules and loot templates, as built and target. Part of the [architecture](README.md).

## 1. Positioning as built (`Positioning/`)

`PositioningRules` is a name→`IPositioningRule` registry with 16 rules. A rule checks its parameter text once, in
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

**The spawner's area** is its spawn region when one resolves, else `SpawnBounds`. `SpawnRegionName` (field 27,
`ModernSpawner.Region.cs`) names a `BaseRegion` on the spawner's map, looked up when the name or the map changes and
after world load, never per spawn. While it resolves, the `GetBoundsForSpawnAttempt`/`GetAllSpawnBounds` overrides hand
base positioning the region's rectangles by weight (as ModernUO's `RegionSpawner` does) with spiral scan off, and a
spawned creature's home is where it was placed. A region that is unregistered is dropped at the next spawn; a name that
does not resolve leaves the spawner on its bounds, is logged when set, and is looked up again at most once a minute.
The rules that search for a spot — `tiles`, `notiles`, `items`, `noitems`, `water`, `near_water`, `avoid_water` —
sample the area through `RandomAreaPoint()`; `centered`, `perimeter` and the fill rules keep the `HomeRange` square
around the spawner, and the anchored rules their anchor.

**Id filters** read one id space each: `tiles`/`notiles` the land tile (ids to `0x3FFF`), `items`/`noitems` statics
and dynamic items (ids to `0xFFFF`). Each takes ids and `lo-hi` ranges, parsed once into a sorted `IdRanges`. `items`
lists the area's dynamic items and picks a matching one at random, then tries spots for a matching static, and
spawns on top of what it found; `noitems` refuses any spot that has a match.

## 2. Loot as built (`Loot/`)

`LootTemplate` (guaranteed items, weighted tables, gold, clear flag) and a static in-memory
`LootTemplateRegistry` with JSON file load/save that nothing calls. Applied in the `OnSpawned(entry,
spawned)` hook — together with the entry's `OnSpawnScript` — after the base spawn path has placed the
entity.

## 3. Target

- The no-surface `*` stays out. XmlSpawner's `#` positioning prefixes are translated onto these rules by a later
  importer change (`xmlspawner-migration.md`).
- Loot templates load from `Distribution/Data/ModernSpawner/Loot/` in `Configure()` (files are small;
  synchronous is acceptable at startup) and via `[LootTemplates reload` (off-loop parse, on-loop swap).
