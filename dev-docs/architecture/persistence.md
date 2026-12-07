# Architecture: persistence, import and export

Save formats, importers and exporters as built, and the single-DTO target (D5, D6). Part of the
[architecture](README.md).

## 1. As built (`Serialization/`, `Core/ModernSpawner.Dto.cs`, `Migration/`)

Three formats:

| Format | Writer/Reader | Completeness |
|---|---|---|
| Binary world save | generator | complete; round trip tested (`Binary_RoundTrip_RebuildsSpawnedOverModernEntries`) |
| ModernUO `SpawnerDto` JSON | `ModernSpawner.Dto.cs` | complete: the only export format, written and read by ModernUO's `[ExportSpawners`/`[ImportSpawners` and by our `[ExportModernSpawner`/`[ImportModernSpawners` and export/import gumps through `Serialization/SpawnerDtoFiles` (bare file names under `Exports/Spawners`, a JSON array of polymorphic `SpawnerDto`; `[ImportModernSpawners` always adds new spawners, where `[ImportSpawners` first replaces same-type spawners at the same spot; the gump's import applies a one-ModernSpawner file onto the open spawner with `ApplyDtoInPlace`); base fields (base `Group` included), `List<ModernSpawnerEntry>` entries, scripts, options, the behaviour's name and settings, trigger definitions as `{ id, text }`, `maxPendingCycles`, the refractory range and cycle state; round trip tested, and `ToSpawner` registers the imported triggers. Runtime state — queued cycles, cooldowns, kill counts, `RefractoryUntil`, entry deadlines — is world-save only and never exported |
| XmlSpawner `.xml` | `XmlSpawnerImporter` (`<Spawns><Points>`; `[ImportXmlSpawners`), spawn strings through `Migration/XmlSpawnTranslator` | partial: translated or stopped (`xmlspawner-migration.md` §4) |

## 2. Target (D5, D6)

- **One export format**: ModernUO `SpawnerDto`. `ModernSpawnerDto` gains `List<ModernSpawnerEntryDto>`
  (all entry fields), `triggers: List<{ id, text }>` (the pre-id shape, a bare definition string, still
  reads), `maxPendingCycles`, `refractoryMin`/`refractoryMax`, `cycleMode`, `currentSubgroup`,
  `sequentialResetTime/To`, `holdSequence`. `WhenWritingDefault` defaults handled with `ShouldSerialize`
  modifiers like upstream `homeRange`.
  Done: the own JSON format (`modernspawner/v1/spawner.json`) is removed and the commands and gumps read
  and write the DTO; a file in the old shape is refused with a "re-export" message. `maxPendingCycles` and
  the entry `spawnRange` are always written, because their defaults (1, -1) are not their types' defaults.
  `useSpiralScan` carries the inherited `Spawner.UseSpiralScan`, which the base `SpawnerDto` does not, and
  `spawnRegion` the spawn region's name, kept on import even when the importing shard lacks the region.
- **Entry `Properties`** use ModernUO's `Name Value` syntax everywhere. Done: `PropertyBuilderGump` reads and
  writes it, and a random range row becomes a `target.Str = random(80, 120)` line at the top of the entry's OnSpawn
  script. The builder owns only lines of exactly that form: on Apply it replaces them and keeps every other line
  in order. The script is written first, through the checked setter, so a refusal leaves `Properties` unchanged.
- **Scripts** are plain strings in the DTO; there is no registry (`script-language.md`).
- **Migrations**: `Projects/ModernSpawner/Migrations/` with v0 schemas; `.config/dotnet-tools.json` in this
  repo pointing at `ModernUOSchemaGenerator`; CI asserts schemas are current.
