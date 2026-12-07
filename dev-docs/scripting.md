# Spawner scripting

How staff write scripts for ModernSpawner: where they go, the language, what a script can see and do, and
what happens when one fails. This is the author's guide; the design behind it is `architecture/script-language.md`.

Scripting is Tier 1 of the D4 design. Anything that reaches beyond one spawner is Tier 2: a C# behaviour
attached to the spawner, which adds its own functions to that spawner's scripts (§11).

## 1. Where scripts run

A spawner has four hooks and each entry has three; each trigger can also carry a `when:` condition.

| Hook | Edited in | Runs |
|---|---|---|
| OnActivate | Scripts gump | when the spawner starts (`Running` becomes true) |
| OnDeactivate | Scripts gump | when the spawner stops |
| OnBeforeSpawn | Scripts gump | before each spawn cycle; `cancel()` vetoes the cycle |
| OnAfterSpawn | Scripts gump | after each spawn cycle |
| Entry condition | entry wizard, Scripts page | before each attempt to spawn from the entry; false skips the attempt (below) |
| Entry OnSpawn | entry wizard (Scripts page; the main grid holds a one-line field) | on each entity the entry spawns, right after it is placed |
| Entry OnDespawn | entry wizard, Scripts page | when a creature the entry spawned dies |
| Trigger `when:` | trigger definition | each time the trigger matches; false refuses the trigger |

Every hook except `when:` is a **script**: a list of statements. A `when:` and an entry
condition are each a **condition**: one expression and nothing else, so it can be evaluated at no cost to the
world. Conditions may not call actions or declare locals.

An **entry condition** gates one entry. It is evaluated before every attempt to spawn from that entry, on
every spawn path (timed, triggered, manual). When it is false, fails at run time, or is a stored source that
does not compile, that attempt is skipped: nothing spawns that cycle, and no other entry is rolled in its
place. The entry tries again after the shorter of its minimum delay and 30 seconds. An entry with no
condition costs one empty check. The roots are `spawner`, `entry` and `trigMob` (nil for a timed or manual
cycle); there is no `target`.

```lua
-- Entry condition: only spawn this entry while fewer than five players are near
playersNearby(30) < 5
```

`when:` is always the last token of a trigger definition and takes the rest of the line, colons included:

```
proximity:8:true:false:5:0:when:trigMob.Fame > 100
speech:<base64 keyword>:true:false:4:true:30:when:trigMob.Karma < 0 and not isDay()
```

### Editing in the gumps

Gump script fields are six lines of up to 239 characters each, 239 being the most a client sends back for
one text entry. A script that fits is shown across the lines, and a status line under the field reads
`(none)` for an empty field, `OK` when the text in the field compiles, or `line L, col C: message` for the
first error. Statements may also be separated by spaces or `;` within a line. When you save, the source is
compiled; if it does not compile, the save is refused, the old script is kept, and you see the first error
with its line and column. The gump comes back on the refused field's page with your text still in the field
and the error in its status line, so you can correct it and save again; until then the old script is the
one that runs. A stored script of more than six lines, or with a line over 239 characters (one
that arrived by import), is shown read-only, so pressing OK never rewrites it.

The Scripts gump holds two hooks per page. The entry wizard has a Scripts page with Condition, OnSpawn and
OnDespawn. The entry grid keeps a one-line OnSpawn field; a longer OnSpawn script shows a label there
instead and is edited on the wizard's Scripts page.

Saving a script needs `modernSpawner.access.editScripts` (GameMaster by default) and is always written to
the audit log (§8).

## 2. A first look

```lua
-- Entry OnSpawn: dress and toughen the spawned creature
target.Name = randomName("male") .. " the Bandit"
target.Hits = random(80, 120)
if chance(0.1) then equip(target, "Longsword") end
```

```lua
-- OnBeforeSpawn: only spawn at night and only if someone is around
if isDay() or playersNearby(30) == 0 then cancel() end
```

```lua
-- Entry OnDespawn: reward the killer
if trigMob and trigMob.Player then give(trigMob, "Gold", "Amount 50") msg(trigMob, "You feel richer.") end
```

```lua
-- Entry condition: skip this entry unless it is night
isNight()
```

```
-- Trigger condition: only red players set it off
proximity:10:true:false:30:0:when:trigMob.Kills >= 5
```

## 3. The language

A strict subset of Lua 5.x. If you know Lua, everything here behaves as Lua does; the differences are only
what is missing.

### 3.1 Statements

| Statement | Example |
|---|---|
| Local variable | `local hits = random(50, 80)` |
| Assignment to a local | `hits = hits + 10` |
| Property write | `target.Hits = hits` |
| Function or action call | `say(target, "Who goes there?")` |
| `if` / `elseif` / `else` / `end` | `if x > 3 then ... elseif x > 1 then ... else ... end` |
| `return` | ends the script; it must be the last statement of its block |

- A variable must be declared with `local` before use; an undeclared name is a compile error. Locals live
  for one run only and nothing carries over between runs. A script holds at most 32 locals.
- Statements are separated by whitespace, newlines or an optional `;`.
- Comments: `-- to end of line` and `--[[ block ]]`.
- Not available yet (all valid Lua, so they can be added later): loops, `function`, tables, `%`, `//`, `#`,
  multiple assignment, varargs, inline `if`.

### 3.2 Values

| Kind | Written as |
|---|---|
| number | `12`, `0.5`, `0x1F` |
| boolean | `true`, `false` |
| string | `"text"` or `'text'`, with Lua escapes `\n \t \\ \" \'` and `\ddd` |
| nil | `nil` |
| entity | a root (`target`, `trigMob`, …), a property that holds a mobile or item, or what `add`/`equip`/`give` return |
| enum, `TimeSpan`, `Point3D` | read from properties; `minutes(n)` and `seconds(n)` make a `TimeSpan` |

There is no way to turn a number or string into an entity: no lookup by serial and none by name. A script
reaches only the objects its roots lead to.

### 3.3 Operators

From loosest to tightest:

| Operators | Meaning |
|---|---|
| `or` | the first operand if it is truthy, else the second |
| `and` | the first operand if it is falsy, else the second |
| `==` `~=` `<` `<=` `>` `>=` | comparison (`!=` is accepted for `~=`) |
| `..` | string join; numbers, booleans and enums print as text |
| `+` `-` | arithmetic; `+` on strings is a compile error, use `..` |
| `*` `/` | arithmetic; `/` is always floating point, so `x/0` is ±inf and `0/0` is nan |
| `not` `-` | unary |

Lua truthiness: only `nil` and `false` are false. `0` and `""` are true. Because `and`/`or` return an
operand, `trigMob and trigMob.Karma < 0` is the safe way to read through a root that may be nil.

Comparisons:

- Numbers compare exactly.
- Ordering (`<`, `>`, …) a `nil` is a runtime error.
- An enum compares with a number by its underlying value, with a string by name ignoring case (`==`/`~=`
  only), and with the same enum by value: `target.Body == 400`, `trigMob.AccessLevel == "Player"`.

Expressions may nest at most 64 deep.

### 3.4 Case

Names, keywords, roots and functions are case-sensitive: `trigMob`, `playersNearby`, `if`. Property names
are not: `target.hits` and `target.Hits` are the same property.

## 4. Roots: what a script can see

A root is a name that refers to an object in the world. Which roots exist depends on the hook.

| Hook | `spawner` | `entry` | `target` | `trigMob` |
|---|---|---|---|---|
| OnActivate / OnDeactivate | this spawner | – | – | nil |
| OnBeforeSpawn / OnAfterSpawn | this spawner | – | – | the mobile that caused the cycle, or nil |
| Entry condition | this spawner | this entry | – | the mobile that caused the cycle, or nil |
| Entry OnSpawn | this spawner | this entry | the spawned entity | the mobile that caused the cycle, or nil |
| Entry OnDespawn | this spawner | this entry | the dying creature | the killer, or nil |
| Trigger `when:` | this spawner | – | – | the mobile the trigger is testing |

- Using a root the hook does not have (`target` in OnBeforeSpawn) is a compile error.
- `trigMob` is nil when no mobile caused the cycle: a timed spawn, a manual spawn, a kill without a killer.
  Guard it: `if trigMob then ... end`.
- A deleted entity reads as nil. A player who logged out is not deleted and still reads normally.
- Reading, writing or passing anything through a nil root stops the script (§7).

## 5. Properties

### 5.1 Reading and writing

Write `root.Property` or a longer path, `trigMob.Backpack.TotalWeight`. Assignment writes the leaf:

```lua
target.Hue = 0x455
target.Home = spawner
```

Paths bind when the script compiles, so a misspelled property on `spawner` or `entry` is a compile error.
For `target` and `trigMob` the type is only known at run time, so a missing property is a runtime failure.

The entry wizard's property builder writes its random rows as lines of this form at the top of OnSpawn,
`target.Str = random(80, 120)`, and reads them back as rows. Edit such a line by hand and the builder adopts it;
add anything to it (`+ 1`) and it becomes an ordinary line the builder leaves alone.

### 5.2 What may be reached

- **On `target`, `trigMob` and anything reached through them**, a property is visible only if it carries
  `[CommandProperty]`, the same attribute `[props` uses. Reading needs its read level at or below the
  script level; writing also needs its write level at or below it. A property without `[CommandProperty]`
  cannot be reached at all.
- **On the script's own `spawner` and `entry`**, a fixed list applies instead, so a script written at
  GameMaster can still use its own spawner:

  | Root | Read and write | Read only |
  |---|---|---|
  | `spawner` | `Notes`, `Running`, `HoldSequence` | `CurrentSubgroup`, `Count`, `HomeRange`, `Name` |
  | `entry` | – | `Subgroup`, `SpawnedName`, `SpawnedMaxCount`, `MinDelay`, `MaxDelay` |

  `Count` is the spawner's maximum count, not how many are spawned now; scripts cannot see the live count.

- **Never writable**, at any level: `AccessLevel`, `Account`, `Serial`, `Deleted`, `Player`, in any segment
  of the path. `Account` is also unreadable. The others can be read, so `when:trigMob.Player` and
  `trigMob.AccessLevel == "Player"` work.
- **Outranking.** A write refuses any object that outranks the script level: a mobile whose access level or
  account level is higher, or an item held by such a mobile. The root, every object along the path and the
  leaf's owner are all checked, as `[props` does.

The script level is the shard setting `modernSpawner.access.scriptLevel` (GameMaster by default). It is the
same for every script, whoever wrote it.

### 5.3 Conversion on write

A value is converted to the property's type, and a conversion that does not fit fails the script; it never
writes a silent default.

| Property type | Accepts |
|---|---|
| numeric | a number or boolean in range (a fraction into an integer property fails), or a decimal or `0x` hex string |
| bool | a boolean, a number (non-zero is true), or `"true"`/`"false"` |
| string | a string, number, boolean or nil |
| enum | a defined number, or a name ignoring case (`"A, B"` for a flags enum) |
| `TimeSpan` | seconds as a number, `minutes(n)`/`seconds(n)`, or a string such as `"00:05:00"` |
| `Point3D` | `"x,y,z"`, or an entity, whose `Location` is used |
| `Map` | a map name, an entity (its map), or nil |
| mobile or item | an entity of a matching type, or nil |

A value already of the property's type, such as a `TimeSpan` or `Point3D` read from another property, is
written as it is.

## 6. Functions and actions

### 6.1 Functions

Functions read the world and change nothing. They work in every hook, conditions included.

| Function | Returns |
|---|---|
| `random(min, max)` | a whole number from min to max, inclusive |
| `randomFrom(a, b, …)` | one argument picked at random; only that one is evaluated |
| `chance(p)` | true with probability p (`chance(0.25)`) |
| `min(a, b, …)`, `max(a, b, …)` | the smallest or largest |
| `abs(x)`, `floor(x)`, `ceiling(x)`, `round(x)` | as named |
| `length(s)`, `lower(s)`, `upper(s)` | string length and case |
| `randomName(list)` | a random name from a ModernUO name list (`"male"`, `"female"`, …), or `""` |
| `minutes(n)`, `seconds(n)` | a `TimeSpan` |
| `gameHour()`, `gameMinute()` | the game time at the spawner, 0–23 and 0–59 |
| `isDay()`, `isNight()` | game hour 06:00–19:59, and 20:00–05:59 |
| `playersNearby([range])` | living, visible players within range of the spawner (default 20) |
| `mobilesNearby([range])` | living mobiles within range of the spawner (default 20) |
| `inRegion(name)` | whether the spawner's region, or a parent region, has a name containing `name` |
| `hasItem(mobile, "Type")` | whether the mobile's backpack holds an item of the type |
| `carries(mobile, "Type" [, "name"])` | whether the mobile wears or carries anywhere in its pack an item of the type, and of exactly that name when given |
| `hasSkill(mobile, "Skill", value)` | whether the mobile's skill is at least the value (`hasSkill(trigMob, "Magery", 80)`) |

Ranges above 64 tiles are clamped to 64 so no script scans a whole map. Type names are simple class names,
matched ignoring case.

### 6.2 Actions

Actions change the world, so conditions may not call them. Every action is local: it acts on this spawner,
its spawns, `trigMob`, or an object the script already holds. Nothing reaches another spawner by name
(that is Tier 2, §11).

**Spawner**

| Action | Effect |
|---|---|
| `cancel()` | vetoes this spawn cycle; OnBeforeSpawn only |
| `spawn([subgroup])` | spawns once now, as a manual spawn does, or one entry from the subgroup. `spawn()` with no subgroup is refused in OnBeforeSpawn and OnAfterSpawn, where it would spawn from inside its own cycle |
| `despawn([subgroup])` | removes this spawner's spawns, all or one subgroup's |
| `goto(subgroup)` | moves a sequential spawner to the subgroup; nothing in other cycle modes |
| `activate()`, `deactivate()` | sets `Running` to true or false |

**Items and mobiles**

`props` is an optional string of `Name Value` pairs, the syntax of ModernUO's `[add`: `"Amount 50"`,
`"Name \"a dusty key\" Hue 1150"`. The item type must be constructible at or below the script level.

| Action | Effect |
|---|---|
| `add(container, "Type" [, props])` | creates the item in a container, or in a mobile's backpack; returns it |
| `equip(mobile, "Type" [, props])` | creates the item and equips it; returns it |
| `give(mobile, "Type" [, props])` | creates the item in the mobile's backpack, or at its feet if the pack is full; returns it, or nil when it stacked onto an existing pile |
| `take(mobile, "Type" [, "name" [, amount]])` | removes up to `amount` (default 1) matching items from the backpack; returns how many it took |
| `freeze(mobile, seconds)` | freezes the mobile, at most 3600 seconds; a mobile that is already frozen is left alone |
| `delete(obj)` | deletes an item or a non-player mobile; never a player, never the running spawner |
| `setOn(obj, "Prop.Path", value)` | a property write on an entity held in a variable, with every check an assignment makes |

An item that cannot be placed is deleted again and the action fails. Literal type names and literal `props`
strings are checked when the script is saved, so a typo is a compile error rather than a failure at spawn.

**Messages and effects**

| Action | Effect |
|---|---|
| `msg(text)`, `msg(mobile, text)` | a system message to `trigMob`, or to the mobile |
| `say(mobile, text)` | the mobile speaks overhead |
| `broadcast(text [, range [, hue]])` | a message to every client within range of the spawner (default 10) |
| `sound(id [, range])` | a sound at the spawner |
| `effect(id [, speed [, duration]])` | a graphical effect at `target`, or at the spawner when there is no target |

`broadcast` and `sound` ranges are clamped to 64. `add`, `equip`, `give`, `take`, `freeze`, `delete`, `say`
and `setOn` refuse a subject that outranks the script level (§5.2); `msg`, `broadcast`, `sound` and `effect`
do not.

## 7. Errors and failures

**Compile errors** are reported with line and column when the script is saved, and the save is refused.
Among them: syntax errors, undeclared locals, unknown functions or the wrong number of arguments, a root
the hook does not have, an action in a condition, a write to a denied or read-only property, an unknown
literal item type and bad literal `props`.

**Runtime failures** stop the whole script at that point. Statements that already ran keep their effects;
nothing is rolled back. A runtime failure is any of:

- reading, writing or calling an action through nil or a deleted entity;
- a value that does not convert to the property's type;
- a property that is not visible, or an object that outranks the script level;
- an action that cannot do its work (no backpack, an item that cannot be equipped, `delete` on a player);
- comparing nil with `<`, `>`, `<=` or `>=`;
- more than 10 scripts running inside each other (through `spawn()` calling spawn scripts, for example).

Each failure is logged with the spawner's serial, the hook, line:column and the message. A failure at the
same line of the same script is logged at most once a minute.

Failures are also **broadcast** to the staff who can fix them: every online mobile at or above
`modernSpawner.access.open` gets one line naming the spawner, its location, the hook and the message,
kept to about 200 characters (a long spawner name or message is shortened and ends in "…"). A
spawner sends at most one line a minute, and at most 20 lines go out per minute across the shard. Failures
over that limit are counted, and the count is sent as one "N more script failures suppressed" line with the
next failure that arrives after the minute has passed. Set `modernSpawner.audit.broadcastFailures` to false
to turn the broadcast off; the log is unaffected.

Failures in gating hooks fail closed:

- A `when:` that fails counts as false: the trigger is refused.
- An entry condition that fails, or that is stored but does not compile, counts as false: the entry is
  skipped for that attempt.
- An **OnBeforeSpawn that fails, or that is stored but does not compile, vetoes the spawn**. A spawner
  whose guard is broken stops spawning instead of spawning unguarded. A script that does not compile can
  only arrive by import or an old save; the gumps never store one.

## 8. Shard settings and the audit log

Access levels are shard settings in ModernUO's server configuration:

| Setting | Default | Controls |
|---|---|---|
| `modernSpawner.access.open` | GameMaster | who may open a spawner's gumps (double-click); every gump response checks it again, so a demoted staff member's open gump stops working |
| `modernSpawner.access.importExport` | Developer | who may use the import and export commands and gumps (`ImportModernSpawners`, `ImportXmlSpawners`, `ExportModernSpawner`) |
| `modernSpawner.access.editScripts` | GameMaster | who may save a script or condition |
| `modernSpawner.access.scriptLevel` | GameMaster | what scripts may read, write and create (§5.2) |
| `modernSpawner.access.attachBehavior` | GameMaster | who may attach, change or remove a spawner's behaviour (§11) |
| `modernSpawner.audit.logAllActions` | false | log every action, not only those touching players |
| `modernSpawner.audit.broadcastFailures` | true | send script failures to online staff at or above `open` (§7) |

Audit lines go to ModernUO's command log. Always logged:

- every script save: editor, spawner serial, hook, the old source and the new;
- every import that brings scripts in, with the staff member and file where known;
- every `delete`;
- actions that touch a player: `give`/`add`/`equip` into a player or a player's container, `take` from a
  player, `say` (with its text) and `freeze` on a player (`msg` is never audited), and any property write whose path touches a player.

Log text is escaped so a script cannot forge log lines. Each hook
remembers its last editor; a script that came in by import shows `import:` and the editor the file named.

## 9. Performance

A script is compiled once, when it is saved or first loaded, and the compiled program is shared by every
spawner with the same source. Running a script parses nothing, looks up nothing by name and allocates
nothing; a `when:` condition costs a few property reads. Writes of enum and decimal properties are the one
known exception and allocate a little.

## 10. Coming from XmlSpawner

`[ImportXmlSpawners` translates what it can into this language. A spawner with anything it cannot translate imports
stopped, with the original text and the reason in its Notes and in the report. Close matches (`TAKE`, `GOTO`,
`MSG` with a hue, `SOUND`, `EQUIP`, `EFFECT` in a `SETONTRIGMOB` chain, `SETONTRIGMOB/DELETE`) import running and
are listed as approximations.

| XmlSpawner | ModernSpawner |
|---|---|
| `PlayerPropertyName` test such as `Karma<0` | `when:trigMob.Karma < 0` on the trigger |
| `#CONDITION,expr/` on an entry | entry condition (§1); `TRIGMOB.` tests become `trigMob ~= nil and (…)` |
| keyword entry such as `GIVE/…`, `SETONTRIGMOB/…`, `SPAWN,n` | an action entry: no type, runs its spawn script with `target = nil`, never counts as a spawn |
| `ItemTriggerName`, `NoItemTriggerName` | `carries(trigMob, "Type", "name")` in the trigger's `when:` |
| `/Prop/Value` on a spawn line | entry `Properties` in `Name Value` form |
| `/Prop/RND,a,b` | entry OnSpawn `target.Prop = random(a, b)` |
| `SETONTHIS/prop/value` | `spawner.Prop = value` (within the visible list, §5.2) |
| `SETONTRIGMOB/prop/value` | `trigMob.Prop = value` |
| `=` and `!=` in conditions | `==` and `~=` |
| `null` | `nil` |
| `+` joining strings | `..` |

These have no Tier-1 equivalent and are not imported (the spawner is stopped): `SPAWN` and `DESPAWN` with a
spawner name, `ACTIVATE` and `DEACTIVATE` of another spawner, `SETONMOB`, `GETONSPAWN`/`SETONSPAWN`, teleporting
to a named spawner, `GUMP`, `WAIT`/`WAITUNTIL`, `COMMAND`, item-special types such as `ARMOR` and `LOOTPACK`,
and the positioning prefixes (`#XY`, `#WET` and the rest). Cross-spawner work belongs to Tier 2 behaviours (§11), which reach other
spawners through saved references rather than names. The full mapping is in `xmlspawner-migration.md`.

## 11. Behaviours

A behaviour is a piece of C#, written by a developer, that a spawner can run alongside its scripts. Scripts stay
small and local; a behaviour carries what they cannot: a whole encounter, or anything that involves other
spawners. Staff do not write behaviours. They attach one and configure it.

### 11.1 Attaching one

On the settings gump's Behavior tab, the **Behaviour** section has three parts:

- **Behaviour name**: the behaviour to attach, for example `KillWaveGauntlet`. Case does not matter. Leave it
  empty to remove the behaviour.
- Below it, the behaviour's one-line summary. `(missing)` means the spawner names a behaviour this shard does not
  have (an import from another shard, or one since removed). The spawner keeps the name and runs without it.
  `(not attached: settings refused, see log)` means the behaviour is there but refused the stored settings (an
  import with settings it does not accept); fix the settings and save.
- **Settings**: `Name Value` pairs in the same syntax as entry properties, for example
  `waves 3 waveDelay 10 bosses 0x4000A1B2,0x4000A1B3`. At most 512 characters; settings longer than the
  gump's 239-character field arrive only by import and show read-only.

Saving checks the name and asks the behaviour to check its settings. If either is refused, nothing changes, the
reason is shown, and the gump comes back with your text in place. Attaching or changing a behaviour needs
`modernSpawner.access.attachBehavior` and is written to the audit log.

A behaviour does not remember where it was across a server restart. When the shard comes back up, or when you
attach or change one, it starts from the beginning.

### 11.2 Behaviour functions in scripts

A behaviour can add functions to the scripts of the spawner it is attached to. They work like the built-ins in
§6, and only on that spawner. Conditions may call only the ones that change nothing. If you remove or change the
behaviour, a script that calls one of its functions stops compiling and shows the error until you fix it or put
the behaviour back. Trigger `when:` conditions cannot call behaviour functions yet.

### 11.3 The kill-wave gauntlet

`KillWaveGauntlet` ships as the sample. Waves are the spawner's own subgroups 1 to N. Each wave spawns whole,
and the next one starts after the last creature of the current wave dies. Then a chain of boss spawners runs in
order, each one spawned once and cleared by killing what it spawned. Then a cooldown runs before the gauntlet
can start again.

To set one up:

1. Put the wave creatures on the controller spawner in subgroups 1 to N, and give it a trigger (usually
   proximity).
2. Set its before-spawn script to `cancel()`, so its own timer and trigger spawn nothing; the trigger only
   starts the gauntlet.
3. Make each boss an ordinary spawner, and stop it.
4. Attach `KillWaveGauntlet` to the controller with settings such as `waves 3 waveDelay 10 bosses
   0x4000A1B2,0x4000A1B3 cooldown 600`.

| Setting | Default | Meaning |
|---|---|---|
| `waves` | required, 1–20 | how many subgroups are waves |
| `waveDelay` | 5 seconds | pause after a wave is cleared, before the next wave or the first boss |
| `bosses` | none, at most 10 | the boss spawners' serials, run in order |
| `cooldown` | 300 seconds | wait after the last stage before a new run may start |

Boss serials are shard-local. Exported settings carry them as they are, so after an import onto another shard,
or after the boss spawners are re-created, enter the serials again: a serial may now name a different spawner.
When the gauntlet attaches it logs each boss it resolved, with its location, so you can check them.

Its scripts can call `startGauntlet()` (starts a run if it is idle and returns whether it did),
`gauntletWave()` (the current wave, or 0 outside the waves) and `gauntletStage()` (`"idle"`, `"wave"`,
`"boss"` or `"cooldown"`). A boss spawner that has been deleted, or a stage whose creatures staff removed, is
skipped within about ten seconds.
