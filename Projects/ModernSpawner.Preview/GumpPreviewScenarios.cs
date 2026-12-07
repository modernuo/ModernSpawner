using System;
using System.Collections.Generic;
using System.IO;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Gumps;

namespace Server.Engines.ModernSpawner.Preview;

/// <summary>
/// Named gump scenarios, shared by the layout tests and the <c>[GumpPreview</c> command so a screenshot
/// and a layout check always describe the same state.
/// </summary>
public static class GumpPreviewScenarios
{
    public const string Minimal = "minimal";
    public const string Full = "full";
    public const string FullBehaviorTab = "full-behavior-tab";
    public const string FullPage2 = "full-page-2";
    public const string FullBehaviorAttached = "full-behavior-attached";
    public const string FullBehaviorMissing = "full-behavior-missing";
    public const string FullBehaviorRefused = "full-behavior-refused";
    public const string FullRegionMissing = "full-region-missing";

    public static readonly string[] GumpNames =
    [
        nameof(ModernSpawnerGump),
        nameof(SpawnerSettingsGump),
        nameof(SpawnerEntryWizardGump),
        nameof(TriggerConfigGump),
        nameof(ScriptsConfigGump),
        nameof(ConditionBuilderGump),
        nameof(PropertyBuilderGump),
        nameof(SpawnerExportGump),
        nameof(SpawnerImportGump)
    ];

    /// <summary>Every (gump, scenario) pair worth checking.</summary>
    public static List<(string Gump, string Scenario)> Cases()
    {
        var cases = new List<(string, string)>();
        foreach (var gump in GumpNames)
        {
            cases.Add((gump, Minimal));
            cases.Add((gump, Full));
        }

        // States reached only through a button: the second settings tab opened first, the second trigger page,
        // and the script gumps re-opened on their second page (a refused save or a help button there).
        cases.Add((nameof(SpawnerSettingsGump), FullBehaviorTab));
        cases.Add((nameof(SpawnerSettingsGump), FullBehaviorAttached));
        cases.Add((nameof(SpawnerSettingsGump), FullBehaviorMissing));
        cases.Add((nameof(SpawnerSettingsGump), FullBehaviorRefused));
        cases.Add((nameof(SpawnerSettingsGump), FullRegionMissing));
        cases.Add((nameof(TriggerConfigGump), FullPage2));
        cases.Add((nameof(ScriptsConfigGump), FullPage2));
        cases.Add((nameof(SpawnerEntryWizardGump), FullPage2));
        return cases;
    }

    public static bool IsFull(string scenario) => scenario.StartsWith(Full, StringComparison.Ordinal);

    public static ModernSpawner CreateSpawner(string scenario, Point3D location, Map map)
    {
        var spawner = IsFull(scenario) ? CreateFull(location, map) : CreateMinimal(location, map);
        switch (scenario)
        {
            case FullBehaviorAttached:
                {
                    spawner.SetBehaviorFromImport(KillWaveGauntlet.Name, "waves 3 waveDelay 10 cooldown 300");
                    break;
                }
            // An unknown name with settings longer than the field holds: the summary reads (missing) and the
            // settings show read-only.
            case FullBehaviorMissing:
                {
                    spawner.SetBehaviorFromImport("RetiredEvent", $"note {new string('x', 300)}");
                    break;
                }
            // A registered name whose stored settings are refused: nothing attaches and the summary says why.
            case FullBehaviorRefused:
                {
                    spawner.SetBehaviorFromImport(KillWaveGauntlet.Name, "waves 0");
                    break;
                }
            // A spawn region this shard lacks, at the field's full length: the General tab says it is not found.
            case FullRegionMissing:
                {
                    spawner.SpawnRegionName = $"Missing Region {new string('x', 49)}";
                    break;
                }
        }

        return spawner;
    }

    public static ModernSpawner CreateMinimal(Point3D location, Map map)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, ["Rabbit"]);
        spawner.MoveToWorld(location, map);
        return spawner;
    }

    /// <summary>
    /// The largest realistic spawner: many entries, a long name and notes, six triggers, every script, multi-line
    /// scripts and an entry condition.
    /// </summary>
    public static ModernSpawner CreateFull(Point3D location, Map map)
    {
        string[] names =
        [
            "Rabbit", "Orc", "OrcishLord", "OrcCaptain", "Ettin", "Troll", "FrostTroll", "Ogre", "OgreLord",
            "Lich", "LichLord", "AncientLich", "Daemon", "Balron"
        ];

        var spawner = new ModernSpawner(6, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 3, default, names);
        spawner.MoveToWorld(location, map);
        spawner.Name = "Northern orc fort, outer palisade and gatehouse";
        spawner.Notes = "Rotates with the inner keep spawner; check the gate trigger after any edit.";
        spawner.AddTriggerDefinition("proximity:8:true");
        spawner.AddTriggerDefinition("kill:1:false:true:any:false:0");
        spawner.AddTriggerDefinition("speech:aGVsbG8=:true:false:10:true:5");
        spawner.AddTriggerDefinition("proximity:12:true:false:5:0");
        spawner.AddTriggerDefinition("kill:3:false:true:any:false:0");
        spawner.AddTriggerDefinition("proximity:4:true");
        spawner.SetScriptFromImport(
            SpawnerScriptHook.Activate,
            "broadcast(\"The gate opens\")\nspawner.Notes = \"Gate open\"",
            null
        );
        spawner.SetScriptFromImport(SpawnerScriptHook.Deactivate, "broadcast(\"The gate closes\")", null);
        spawner.SetScriptFromImport(SpawnerScriptHook.BeforeSpawn, "if spawner.Count >= 6 then cancel() end", null);
        spawner.SetScriptFromImport(SpawnerScriptHook.AfterSpawn, "sound(0x1F5)", null);

        var entry = spawner.ModernEntries[0];
        entry.Properties = "Hue 0x481 Name \"a gate rabbit\"";
        entry.SetScriptFromImport(
            EntryScriptHook.Spawn,
            "target.Str = random(80, 120)\nsound(0x1F5)",
            null
        );
        entry.SetScriptFromImport(EntryScriptHook.Condition, "playersNearby(30) < 5", null);

        // An action entry (no type name): the gump labels it "(action)".
        var action = spawner.AddModernEntry("", dotimer: false);
        action.SetScriptFromImport(EntryScriptHook.Spawn, "spawner.Notes = \"gate checked\"", null);
        return spawner;
    }

    /// <returns>The gump, or null when <paramref name="gumpName" /> is not a ModernSpawner gump.</returns>
    public static BaseGump CreateGump(string gumpName, ModernSpawner spawner, string scenario)
    {
        var entry = spawner.ModernEntries[0];
        var full = IsFull(scenario);
        return gumpName switch
        {
            nameof(ModernSpawnerGump)      => new ModernSpawnerGump(spawner, full ? entry : null),
            nameof(SpawnerSettingsGump)    => new SpawnerSettingsGump(spawner, scenario is FullBehaviorTab or FullBehaviorAttached or FullBehaviorMissing or FullBehaviorRefused)
            {
                // Sending sets this from the viewer; the full layouts check the button too.
                ShowImportExport = full
            },
            nameof(SpawnerEntryWizardGump) => new SpawnerEntryWizardGump(spawner, entry, null, scenario == FullPage2 ? 2 : 1),
            nameof(TriggerConfigGump)      => new TriggerConfigGump(spawner, scenario == FullPage2 ? 1 : 0),
            nameof(ScriptsConfigGump)      => new ScriptsConfigGump(spawner, null, scenario == FullPage2 ? 2 : 1),
            nameof(ConditionBuilderGump)   => new ConditionBuilderGump(spawner, entry, ConditionBuilderTarget.Spawner),
            nameof(PropertyBuilderGump)    => new PropertyBuilderGump(spawner, entry),
            nameof(SpawnerExportGump)      => full
                ? new SpawnerExportGump(spawner, Path.Combine("Export", "Spawners", "a-rather-long-spawner-export-name.json"))
                : new SpawnerExportGump(spawner),
            nameof(SpawnerImportGump)      => new SpawnerImportGump(spawner),
            _                              => null
        };
    }
}
