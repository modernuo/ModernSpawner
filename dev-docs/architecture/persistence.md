# Architecture: persistence, import and export

Save formats, importers and exporters as built, and the single-DTO target (D5, D6). Part of the
[architecture](README.md).

## 1. As built (`Serialization/`, `Core/ModernSpawner.Dto.cs`, `Migration/`)

Four formats:

| Format | Writer/Reader | Completeness |
|---|---|---|
| Binary world save | generator | complete; round trip tested (`Binary_RoundTrip_RebuildsSpawnedOverModernEntries`) |
| ModernUO `SpawnerDto` JSON | `ModernSpawner.Dto.cs` | complete: base fields (base `Group` included), `List<ModernSpawnerEntry>` entries, scripts, options, the behaviour's name and settings, trigger definitions as `{ id, text }`, `maxPendingCycles`, the refractory range and cycle state; round trip tested, and `ToSpawner` registers the imported triggers. Runtime state — queued cycles, cooldowns, kill counts, `RefractoryUntil`, entry deadlines — is world-save only and never exported |
| Own JSON `modernspawner/v1/spawner.json` | `SpawnerJsonExporter/Importer` | carries the behaviour (`behavior: { name, settings }`, omitted when none; a file without one keeps the spawner's own); drops 8 entry fields, cooldowns, and the D2 fields the DTO carries (`maxPendingCycles`, the refractory range, trigger definition ids — triggers are bare strings, so ids are minted fresh on import); property syntax unusable (V-1) |
| XmlSpawner `.xml` | `XmlSpawnerImporter` (`<Spawns><Points>`; `[ImportXmlSpawners`), spawn strings through `Migration/XmlSpawnTranslator` | partial: translated or stopped (`xmlspawner-migration.md` §4) |

## 2. Target (D5, D6)

- **One export format**: ModernUO `SpawnerDto`. `ModernSpawnerDto` gains `List<ModernSpawnerEntryDto>`
  (all entry fields), `triggers: List<{ id, text }>` (the pre-id shape, a bare definition string, still
  reads), `maxPendingCycles`, `refractoryMin`/`refractoryMax`, `cycleMode`, `currentSubgroup`,
  `sequentialResetTime/To`, `holdSequence`. `WhenWritingDefault` defaults handled with `ShouldSerialize`
  modifiers like upstream `homeRange`. Own JSON removed with its gumps' import/export switched
  to the DTO path.
- **Entry `Properties`** use ModernUO's `Name Value` syntax everywhere. `PropertyBuilderGump` emits it;
  `{min-max}` ranges become `target.Str = random(80, 120)` in the entry spawn script.
- **Scripts** are plain strings in the DTO; there is no registry (`script-language.md`).
- **Migrations**: `Projects/ModernSpawner/Migrations/` with v0 schemas; `.config/dotnet-tools.json` in this
  repo pointing at `ModernUOSchemaGenerator`; CI asserts schemas are current.
