# XmlSpawner → ModernSpawner Migration Requirements

Status: spawn-string translation implemented; the offline DTO converter is not built. Source-format facts were verified against the legacy XmlSpawner code in
`modernuo/XmlSpawner-for-Modernuo` (`XmlSpawner/XmlSpawner.cs`, `BaseXmlSpawner.cs`, `SpawnerExporter.cs`)
and the archived knowledge base (`docs/archive/XmlSpawner-Knowledge-Base.md`, gitignored). Assumes decisions D4–D6 and D9
from `product-spec.md`.

## 1. Scope

**In:** converting XmlSpawner `.xml` files (produced by `[XmlSave`, `[XmlSaveAll`, `XmlSaveSingle`) into
spawners in the world through the in-game `[ImportXmlSpawners` command, with a per-file, per-spawner report.
Translation of spawn strings into entries, scripts and conditions is covered in §4–§5.

**Out:** reading XmlSpawner binary world saves; in-world replacement of live `XmlSpawner` items;
XmlAttachments, XmlQuests, XmlItems, talking NPCs; the RunUO distro `<spawners>` format (ModernUO's own
`[ImportSpawners` reads it already); the invented `//XmlSpawner` and `//SpawnPoint` layouts, which the importer does not read.

## 2. Source format

XmlSpawner saves a `DataSet("Spawns")` with one table `Points` via `DataSet.WriteXml`:

```xml
<Spawns>
  <Points>
    <Name>…</Name><UniqueId>guid</UniqueId><Map>Felucca</Map>
    <X>…</X><Y>…</Y><Width>…</Width><Height>…</Height>
    <CentreX/><CentreY/><CentreZ/>
    <ContainerX/><ContainerY/><ContainerZ/><InContainer>False</InContainer>
    <Range/><MaxCount/><DelayInSec>False</DelayInSec><MinDelay/><MaxDelay/>
    <TODStart/><TODEnd/><TODMode/>            <!-- TotalMinutes; 0 = Realtime, 1 = Gametime -->
    <KillReset/><MinRefractory/><MaxRefractory/><Duration/><DespawnTime/>
    <ExternalTriggering/><ProximityRange/><ProximityTriggerSound/><ProximityTriggerMessage/>
    <ObjectPropertyItemName/><ObjectPropertyName/><SetPropertyItemName/>
    <ItemTriggerName/><NoItemTriggerName/><MobTriggerName/><MobPropertyName/><PlayerPropertyName/>
    <TriggerProbability/><SequentialSpawning/><RegionName/>
    <AllowGhostTriggering/><AllowNPCTriggering/><SpawnOnTrigger/><ConfigFile/><TickReset/>
    <SpeechTrigger/><SkillTrigger/><Amount/><Team/><WayPoint/>
    <IsGroup/><IsRunning/><IsHomeRangeRelative/>
    <Objects2>…</Objects2>                     <!-- legacy files may have <Objects> instead -->
  </Points>
</Spawns>
```

`Objects2` is a colon-delimited list, one entry per `OBJ=` segment (writer: `XmlSpawner.cs:11561-11592`):

```
typestring:MX=n:SB=n:RT=d:TO=n:KL=n:RK=0|1:CA=0|1:DN=d:DX=d:SP=n:PR=n[:OBJ=typestring:MX=…]
MX max count            SB subgroup                 RT sequential reset time (min)
TO reset-to subgroup    KL kills required           RK restrict kills to subgroup (0|1)
CA clear on advance     DN/DX subgroup min/max delay (min)   SP spawns per tick   PR pack range
```

`typestring` is the spawn string (§4) and may itself contain colons and commas (substitutions such as
`{RND,4,8}`), so the parser must split on the known `:MX=`/`:OBJ=` key boundaries, not on every colon.
Legacy `<Objects>` (pre-Objects2 files) is `type=count:type=count`.

Numeric columns are written with `ToString()` in the server's culture; parse invariant with fallback.
`MinDelay`/`MaxDelay` are minutes unless `DelayInSec` is `True`. `TODStart`/`TODEnd` are `TotalMinutes`.
`Duration` is in **minutes**, `DespawnTime` in **hours** (`XmlSpawner.cs:6695,6742`). `TriggerProbability` is a
fraction compared against `RandomDouble()`, not a percentage (`XmlSpawner.cs:2324`). `WayPoint` is a name or
`SERIAL,n`. The supported dialect is the ServUO-era XmlSpawner carried in `XmlSpawner-for-Modernuo`;
older RunUO XmlSpawner2 exports may differ and are reported, not silently accepted.

## 3. Column mapping

| XmlSpawner column | ModernSpawner target | Disposition |
|---|---|---|
| `Name` | `name` | copy |
| `UniqueId` | `guid` | copy (keeps re-import idempotent) |
| `Map`, `CentreX/Y/Z` | `map`, `location` | copy; `X/Y/Width/Height` → `spawnBounds` (the spawn area); Width/Height 0 → bounds = the spawner tile |
| `Range` | `walkingRange` | XmlSpawner `HomeRange` is the creature's `RangeHome` (`XmlSpawner.cs:8604`), not the spawn area |
| `IsHomeRangeRelative` | `spawnLocationIsHome` | true = home is where it spawned; false = home is the spawner |
| `MaxCount` | `count` | copy |
| `MinDelay`, `MaxDelay`, `DelayInSec` | `minDelay`, `maxDelay` | convert to TimeSpan |
| `Team` | `team` | copy |
| `WayPoint` | `wayPoint` (base) | name or `SERIAL,n`; resolve at import; warn if missing |
| `IsGroup` | base `Group` | XmlSpawner "group" = respawn all when all dead; maps to base `Group` (all-dead-then-bulk-respawn), not the `AllEntries` cycle mode |
| `IsRunning` | `running` | copy; a spawner with an untranslated piece is stopped regardless (§4.1) |
| `SequentialSpawning` (≥0) | `cycleMode = Sequential`, `currentSubgroup` | value is the starting subgroup |
| `Amount` | — | stack amount for item spawns; emit `target.Amount = n` in entry script when > 1 |
| `ProximityRange` (≥0) | trigger `proximity:range`, or the range folded into a `speech` trigger when `SpeechTrigger` is also present | with `AllowGhostTriggering`, `AllowNPCTriggering` → `playersOnly` = !NPC; ghost flag unsupported → warn |
| `ProximityTriggerSound`, `ProximityTriggerMessage` | — | dropped with an approximation line (`dropped (no trigger feedback hook yet)`); XmlSpawner fired them on an *accepted* trigger with the triggering mobile (`XmlSpawner.cs:2324`) |
| `TriggerProbability` (fraction) | spawner-level trigger `chance` | one roll per accepted trigger, not per trigger type |
| `SpeechTrigger` | trigger `speech:text`, folding `ProximityRange` (or a default range) and `PlayerPropertyName` into the same definition | one case-insensitive substring match (`XmlSpawner.cs:2385`); do not split on commas; XmlSpawner tests proximity, speech and the player property conjunctively, so all three become one `speech` trigger with a `when:` condition rather than independent (effectively OR'd) triggers |
| `SkillTrigger` | trigger `skill:<Skill>[+\|-]:<range>:<min>[-<max>]:<los>:<cooldown>` | XmlSpawner syntax `SkillName[+/-][,min,max]` (`+` success only, `-` failure only) maps directly onto the outcome suffix and value window; `<range>` is the node's `ProximityRange` (10 when absent); XmlSpawner's own skill trigger never fired (verified in both the ServUO sources and the ModernUO port: the parsed skill-trigger fields are declared and read, but never assigned), so there is no runtime behaviour to preserve — only the intended semantics carry over |
| `TODStart`, `TODEnd`, `TODMode` | `game_time_window` (mode 1) / `wall_time_window` (mode 0) gate | minutes → hour:minute; XmlSpawner despawned live spawns when the window closed, D2 keeps them running (lifetimes are D10) — reported as a difference |
| `MinRefractory`, `MaxRefractory` | spawner-wide `RefractoryMin`/`RefractoryMax` | minutes → `TimeSpan`; belongs to the spawner's accepted-event state (rolled once per accepted event), not to each translated trigger |
| `KillReset` | kill trigger `resetAfterTicks` | count of spawn ticks without a kill before the kill counter resets (`XmlSpawner.cs:6735`) — add field or warn |
| `TickReset` | `disableGlobalAutoReset` | XmlSpawner semantics; drop only with a warning, never silently |
| `Duration` (minutes) | — | per-spawn lifetime; **not in ModernSpawner today** (D10, still open) — reported in the migration report and dropped, not approximated |
| `DespawnTime` (hours) | spawner `despawnWhenIdle` | spawner-level despawn when no players nearby; distinct mechanism — warn in v1 |
| `ExternalTriggering` | `triggerActivated = true` with no event triggers | external only via `Trigger()` |
| `SpawnOnTrigger` | `mode:tick` + `MaxPendingCycles = 1`, or `MaxPendingCycles = 0` | `False` defers the accepted event to the next tick behind a one-slot queue (`mode:tick`); absent or `True` reproduces XmlSpawner's own run-now-or-drop semantics (`MaxPendingCycles = 0`, never latches) |
| `RegionName` | trigger/positioning `region:name` | positioning rule `region` (planned) |
| `PlayerPropertyName` | per-trigger `when:` expression on the folded `speech`/`proximity` trigger (§5.2) | translated where the property test allows it; an untranslatable expression stops the spawner with a Notes and report line, and the trigger is still migrated without its `when:` condition |
| `ItemTriggerName`, `NoItemTriggerName` | folded into the trigger's `when:` as `carries(…)` (§5.2) | translate |
| `ObjectPropertyItemName/Name`, `SetPropertyItemName`, `Mob/Player*TriggerName` | property triggers | **unsupported** (PropertyTrigger removed by design) → warn and drop, include the expression in the report. `PlayerTriggerName` belongs here too: it names a specific player who may trigger the spawner, which no D2 trigger class expresses |
| `InContainer`, `Container*` | container spawning | unsupported → warn |
| `ConfigFile`, `TickReset` | — | drop silently |

## 4. Spawn-string grammar → entry

XmlSpawner: `[#prefix[,args]/][#CONDITION,expr/]TypeName[,arg,…]/Prop/Value[/Prop/Value…]`.
`XmlSpawnString` parses it once and `XmlSpawnTranslator.Translate` maps it. Parsing follows the source:
`{…}` substitutions first, then the `#PREFIX` directives (separated by `;`, they stack), then a split on `/`
at the top level only, then the first segment on `,` for constructor arguments. A `/` inside a `<…>` item
group or an `@` literal never splits, and `@` consumes the rest of the string. A trailing `/` is accepted.

Every spawn string yields an `XmlEntryTranslation`: the type name, `Parameters`, literal `Properties`, a spawn
script, an entry condition, the approximations and the untranslated pieces. An entry whose type name is `""` is
an **action entry** (below).

### 4.1 Untranslated means stopped

Any piece the translator cannot reproduce sets the spawner `Running = false` on import. Each piece appends
`XmlSpawner not imported: {original} ({reason})` to the spawner's `Notes` on a new line (existing text kept) and
adds one report line, `{spawner}: not imported: {original} ({reason}); imported stopped`.

- An entry with a real type keeps everything that did translate and loses only the piece.
- A keyword entry that translates to nothing is not added. A spawner whose entries were all untranslated imports
  stopped with no entries.
- A `PlayerPropertyName`, `ItemTriggerName` or `NoItemTriggerName` that does not translate is also untranslated:
  the trigger is migrated without that test and the spawner is stopped.
- A script that would not compile is untranslated, never stored: a `SETONTHIS` property outside the visible
  list, a `#CONDITION` on a property that is not visible, an unknown item type.

**Approximations** are translated but differ from XmlSpawner. They add `{spawner}: approximated: {original}
({what changed})` to the report; the spawner is not stopped.

### 4.2 Entry mapping

| Element | Target | Disposition |
|---|---|---|
| `TypeName` | entry type | resolved with `AssemblyHandler.FindTypeByName`; unresolved → untranslated (`unknown type`), no entry |
| `,arg1,arg2` | entry `Parameters` (space-separated, quoted when needed) | translate. A `{…}` in a constructor argument is untranslated: there is no per-spawn parameters expression |
| `/Prop/Value` literal | entry `Properties` (`Prop Value`) | translate, after the property gate |
| `/Prop/@literal` | `Prop literal` | `@` stripped; the rest of the string is the value |
| `/Prop/RND,a,b` | spawn script `target.Prop = random(a, b)` | translate |
| `/Prop/INC,a[,b]` | `target.Prop = target.Prop + random(a, b)` (or `+ a`) | translate (not inside an item group) |
| `/Prop/RNDLIST`, `RNDSTRLIST`, `RNDBOOL`, `TRIGMOB`, `RANDNAME,type`, `PLAYERSINRANGE,r` | `randomFrom(…)`, `chance(0.5)`, `trigMob`, `randomName(…)`, `playersNearby(r)` | translate |
| `/Prop/{expr}` | spawn script assignment, text pieces joined with `..` | translate. Only inside a `/Prop/` value |
| `/Prop/MOB`, `MUL`, `AMOUNTCARRIED`, `TRIGSKILL`, every `GET*`, `MY`, `[…]` groups | — | untranslated |
| `#CONDITION,test` | entry condition (compiled once) | translate through the property-test grammar (§5.2); a second `#CONDITION` is untranslated |
| other `#` prefixes (`#XY`, `#DXY`, `#RELXY`, `#WET`, `#TILES`, `#NOTILES`, `#XFILL`, `#YFILL`, `#EDGE`, `#PLAYER`, `#WAYPOINT`), leading `*` | — | untranslated, `positioning prefix not translated yet`. Mapping them to positioning rules is a separate row |
| `MX=` | `maxCount` | copy |
| `SB=` | `subgroup` | copy |
| `SP=` | spawn probability | the importer reads it as a probability (1 = 100%); XmlSpawner's writer documents it as spawns per tick. Known gap (§8) |
| `DN=`/`DX=` | entry `minDelay`/`maxDelay` | copy (per-subgroup in XmlSpawner, per-entry here) |
| `RT=`, `KL=`, `RK=`, `CA=`, `TO=`, `PR=` | — | read past and dropped |

Every `/Prop/` on an entry whose type resolves, literal or scripted, passes the **property gate**: the path is
resolved for write at the script access level (`ScriptPropertyPath`) against the entry's type. A failure is
untranslated with the gate's message. Literals that pass stay in entry `Properties`; keyword values go into the
spawn script.

### 4.3 Object modifiers (the `/…` chain)

These are the modifiers XmlSpawner runs against the spawned object. They translate into the entry spawn script,
with spawned items held in locals (`i1`, `i2`).

| Modifier | Script | Notes |
|---|---|---|
| `ADD/<Type/Prop/Value…>`, `ADD/Type` | `local i1 = add(target, "Type"[, "props"])`, then `setOn(i1, …)` for scripted values | the item type must be constructible at the script level; item constructor arguments, a `{` in the type and `ADD` nested in an `ADD`/`EQUIP`/`GIVE` group are untranslated |
| `EQUIP/<…>` | `local i1 = equip(target, "Type")` | approximation: fails and stops the script where XmlSpawner fell back to the pack |
| `GIVE/<…>` | `give(target, "Type"…)` | scripted properties are guarded with `if i1 then … end` because `give` returns nil when the item stacks |
| `MSG,p[,hue]/text`, `SENDMSG/text` | `say(target, …)`, `msg(target, …)` | approximation when a hue is present: the hue is dropped |
| `SOUND,n` | `sound(n)` | approximation: plays at the spawner, not the object |
| `EFFECT,id[,dur]` | `effect(id, speed, dur)` | the x/y/z form is untranslated. Approximation inside a `SETONTRIGMOB` chain: plays at the spawner |
| `DELETE` | `delete(target)` | |
| `ATTACH/xmlfreeze,seconds` | `freeze(target, seconds)` | only `0 < seconds ≤ 3600`; every other attachment is untranslated |
| a `p` below 1 (`ADD,0.1`, `ATTACH,0.5`) | statements wrapped in `if chance(p) then … end` | |

Item-special types (`ARMOR`, `WEAPON`, `JARMOR`, `JWEAPON`, `SHIELD`, `SARMOR`, `LOOT`, `JEWELRY`, `POTION`,
`SCROLL`, `NECROSCROLL`, `LOOTPACK`, `TAKEN`, `GIVEN`, `ITEM`, `MULTIADDON`) and the modifiers `KILL`, `POISON`,
`DAMAGE`, `UNEQUIP`, `MUSIC`, `MEFFECT`, `BOLTEFFECT`, `PEFFECT`, `ANIMATE`, `OFFSET`, `ASCIIMSG`,
`SENDASCIIMSG`, `SAY`, `SPEECH` and `BCAST` are untranslated (`{KEYWORD} not translated`). `BCAST` is
shard-wide, and `broadcast` is local.

## 5. Keyword and condition translation

The translation targets the Tier-1 script language and its local actions (`architecture.md` §6.3). Emitted
scripts are the Lua subset: `~=`, `nil`, `..`, `and`/`or`/`not`, one statement per line. Every emitted script is
compiled at import. Nothing is stored that does not compile.

### 5.1 Keyword entries (action entries)

An entry whose type is a keyword runs instead of spawning. It imports as an **action entry**: `SpawnedName` is
`""`, the translated statements are the entry's spawn script, and `#CONDITION` is its entry condition.

At spawn time an action entry runs the entry condition, then the spawn script with `target = nil`. The attempt
counts as placed (full entry delay), but nothing joins `Spawned`, so the entry never fills and does not count
toward the spawner's `Count`. An action entry with no spawn script does nothing. The spawn loop makes one attempt
per cycle, so an action entry cannot spin it.

| XmlSpawner | Script | Disposition |
|---|---|---|
| `SETONTRIGMOB/<modifier chain>` | `trigMob.Prop = …`, `setOn(trigMob, …)` | translate. Properties are gated against `Mobile`. `DELETE` is an approximation: it fails on a player, where XmlSpawner skipped players silently |
| `SETONTHIS/<chain>` | `spawner.Prop = …` | translate for the script-visible, writable properties (`scripting.md` §5.2); anything else is untranslated with the gate's message |
| `GIVE[,p]/Type`, `GIVE[,p]/<Type/Prop/Value…>` | `give(trigMob, "Type", …)` | translate; item-special types and constructor arguments are untranslated |
| `TAKE[,p[,q[,bank[,type]]]]/name` | `take(trigMob, "Item"\|type, "name"[, q])` | approximation, always: takes up to `q` matching items (default 1) where XmlSpawner removed the first matching item whole, or `q` from a stack. A bank flag other than `false` is untranslated |
| `TAKEBYTYPE[,p[,q[,bank]]]/Type` | `take(trigMob, "Type"[, nil, q])` | as `TAKE` |
| `SPAWN,subgroup` | `spawn(subgroup)` | translate |
| `DESPAWN,subgroup` | `despawn(subgroup)` | translate |
| `SPAWN,name,subgroup`, `DESPAWN,name,subgroup` | — | untranslated, `on another spawner not translated` (Tier 2) |
| `GOTO/subgroup` | `goto(subgroup)` and `spawner.HoldSequence = true` | approximation, always: `goto` only moves a sequential spawner, and XmlSpawner also switched the spawner to sequential. The importer does not change the cycle mode |
| `EFFECT,id[,dur]` | `effect(id, speed, dur)` | translate; plays at the spawner, as the keyword does |
| `SOUND,n` | `sound(n)` | translate |

The `trigMob` keywords (`SETONTRIGMOB`, `GIVE`, `TAKE`, `TAKEBYTYPE`) are wrapped in `if trigMob then … end`.
XmlSpawner does nothing when no mobile triggered the spawn, and a timed cycle has none, so the guard stops the
script failing and broadcasting.

Untranslated keyword heads, each reported as `{KEYWORD} not translated` or `{KEYWORD} arguments not translated`:
`SETONMOB`, `SETONSPAWN`, `SETONCARRIED`, `SET`, `SETVAR`, `GETONMOB`, `GETONSPAWN`, `GUMP`, `WAIT`,
`WAITUNTIL`, `WHILE`, `IF`, `COMMAND`, `CAST`, `ACTIVATE`/`DEACTIVATE` of another spawner, and the other names in
§4.3. A target that XmlSpawner resolved by name or serial is not imported.

### 5.2 Property tests: `#CONDITION`, `PlayerPropertyName`, carried items

Condition grammar (`BaseXmlSpawner.TestItemProperty` family): `prop op value` with `=`, `!=`/`!`, `<`, `>`,
`<=`, `>=` and `~` (not), joined by `&` and `|`. `XmlSpawnerPropertyExpression` translates it.

| XmlSpawner | ModernSpawner | Disposition |
|---|---|---|
| `A=B`, `A!=B`, `A<B`… | `A == B`, `A ~= B`, `A < B`… | translate |
| `~expr` | `not expr` | translate |
| `&`, `\|` | `and`, `or` | translate **preserving XmlSpawner's grouping**: mixed operators nest right-recursively (`A & B \| C` = `A and (B or C)`) |
| bare `Prop` | `spawner.Prop` in `#CONDITION`; `trigMob.Prop` in `PlayerPropertyName` | translate; the property must be script-visible |
| `TRIGMOB.Prop` | `trigMob.Prop` | translate. A `#CONDITION` that reads `TRIGMOB.` becomes `trigMob ~= nil and (…)`, so a timed spawn does not raise a failure broadcast |
| `GETONTHIS,prop` | `spawner.prop` | translate |
| `RND,a,b`, `PLAYERSINRANGE,r` | `random(a, b)`, `playersNearby(r)` | translate |
| other `GET*` | — | untranslated |

`PlayerPropertyName` becomes the `when:` of the folded `speech`/`proximity` trigger. `ItemTriggerName` and
`NoItemTriggerName` use `XmlCarriedExpression` and are joined to it with `and`:

| XmlSpawner | ModernSpawner |
|---|---|
| `ItemTriggerName=Type,name` | `carries(trigMob, "Type", "name")` |
| `ItemTriggerName=Type,*` | `carries(trigMob, "Type")`; `*` is a wildcard, and other names match exactly (case-sensitive) |
| `A&B\|C` | nested right-recursively, `A and (B or C)` |
| `NoItemTriggerName=…` | `not (` the translation of the carried test `)`, as XmlSpawner applies De Morgan to it |
| `EQUIPPED`, numeric objectives, `ATTACHMENT` terms, an empty name | untranslated |

If a carried test is present with no proximity or speech trigger, the default-range (10) proximity trigger
carries it, as for `PlayerPropertyName` alone.

## 6. Tool shape

`[ImportXmlSpawners <glob>` (Developer, `modernSpawner.access.importExport`) is the one XmlSpawner importer. It
reads `<Spawns><Points>` files and creates the spawners in the world; it does not write DTO JSON.

- Per file: imported, failed and **stopped** counts, then the report lines.
- Report lines: `{spawner}: not imported: {original} ({reason}); imported stopped` for an untranslated piece
  (the spawner is stopped, and the same text is in its `Notes`), `{spawner}: approximated: {original} ({what
  changed})` for an approximation, and plain notes for dropped columns (`Duration`, time-of-day behaviour,
  `ProximityTriggerSound`/`ProximityTriggerMessage` with `(dropped (no trigger feedback hook yet))`).
- A spawner imported stopped is not respawned. A running spawner is respawned when the command asks for it.
- Legacy `<Objects>` files are read when `Objects2` is absent.

An offline converter that writes DTO JSON with a dry-run mode is not built; D9 and D7 decide whether it is.


## 7. Acceptance

- Fixture corpus: a real `[XmlSaveAll` export from a partner shard (promised; the shard is not named in
  this repo or the fixtures) plus synthetic files covering every row in §3–§5. The real export includes
  XmlAttach, XmlSockets and XmlQuest content, which is out of scope: the converter must classify those
  spawners/entries and report them rather than fail, and the fixture may be filtered to the in-scope subset.
  Fixtures are anonymised (spawner names and notes that identify the shard are scrubbed) before commit.
- Golden tests: `Fixtures/XmlSpawner/translation.xml` is synthetic (no XmlSpawner-format export exists in
  any distributed source); a partner export can be added later as a golden fixture, anonymised as above. Tests
  import it and assert spawner fields, entries, action entries, `when:` conditions and Notes, and that every
  stored script and `when:` compiles.
- Report tests: every untranslated piece yields exactly one report line and one Notes line with the original
  text and reason; every approximation yields one report line.

## 8. Known gaps

- `SP=` is read as a spawn probability; XmlSpawner's writer documents it as spawns per tick.
- `IsHomeRangeRelative` is not read: `Range` always becomes the spawner's `HomeRange` when the bounds are empty.
- Positioning prefixes (`#XY`, `#DXY`, `#RELXY`, `#WET`, `#TILES`, `#NOTILES`, `#XFILL`, `#YFILL`, `#EDGE`,
  `#PLAYER`, `#WAYPOINT`, a leading `*`) are untranslated and stop the spawner.
- `{…}` substitutions in a type name or constructor arguments are untranslated; there is no per-spawn parameters
  expression.
- Cross-spawner and by-name keywords are untranslated (Tier 2). `Duration`, `KillReset`, `TickReset`, `WayPoint` and the
  `RT`/`TO`/`KL`/`RK`/`CA`/`PR` entry keys are not carried.
