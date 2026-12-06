using System;
using System.Collections.Generic;
using System.IO;
using Server.Gumps;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// Compiles every ModernSpawner gump against a live spawner and checks the decoded layout for what a
/// client would show wrong: elements past the frame, colliding reply ids, dead page buttons, empty
/// pages. Set <c>MODERNSPAWNER_GUMP_DUMP</c> to a directory to also write each layout as text, which is
/// the quickest way to see where a gump's content actually lands.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class ModernSpawnerGumpLayoutTests
{
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var gump in GumpNames)
        {
            data.Add(gump, "minimal");
            data.Add(gump, "full");
        }

        // States reached only through a button: the second settings tab opened first, the second trigger page.
        data.Add(nameof(SpawnerSettingsGump), "full-behavior-tab");
        data.Add(nameof(TriggerConfigGump), "full-page-2");

        return data;
    }

    private static readonly string[] GumpNames =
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

    [Theory]
    [MemberData(nameof(Cases))]
    public void Gump_LayoutFitsAndIsWellFormed(string gumpName, string scenario)
    {
        var spawner = scenario.StartsWith("full", StringComparison.Ordinal) ? PlaceFull() : PlaceMinimal();
        try
        {
            var layout = GumpLayout.Compile(Create(gumpName, spawner, scenario));
            DumpIfRequested(layout, scenario);

            var problems = layout.FindProblems();
            Assert.True(
                problems.Count == 0,
                $"{gumpName} ({scenario}): {problems.Count} problem(s)\n  {string.Join("\n  ", problems)}\n\n{layout.Dump()}"
            );
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Theory]
    [InlineData(false, "Name:")]
    [InlineData(true, "Smart Positioning (avoid obstacles)")]
    public void SettingsGump_OpensOnTheRequestedTab(bool openOnBehavior, string firstTabLabel)
    {
        var spawner = PlaceMinimal();
        try
        {
            // The client shows page 1 first, so the requested tab's content must be on page 1.
            var layout = GumpLayout.Compile(new SpawnerSettingsGump(spawner, openOnBehavior));
            var label = Assert.Single(layout.Elements, e => e.Text == firstTabLabel);
            Assert.Equal(1, label.Page);
        }
        finally
        {
            spawner.Delete();
        }
    }

    private static BaseGump Create(string gumpName, ModernSpawner spawner, string scenario)
    {
        var entry = spawner.ModernEntries[0];
        return gumpName switch
        {
            nameof(ModernSpawnerGump)      => new ModernSpawnerGump(spawner, scenario == "full" ? entry : null),
            nameof(SpawnerSettingsGump)    => new SpawnerSettingsGump(spawner, scenario == "full-behavior-tab"),
            nameof(SpawnerEntryWizardGump) => new SpawnerEntryWizardGump(spawner, entry),
            nameof(TriggerConfigGump)      => new TriggerConfigGump(spawner, scenario == "full-page-2" ? 1 : 0),
            nameof(ScriptsConfigGump)      => new ScriptsConfigGump(spawner),
            nameof(ConditionBuilderGump)   => new ConditionBuilderGump(spawner, entry, ConditionBuilderTarget.Spawner),
            nameof(PropertyBuilderGump)    => new PropertyBuilderGump(spawner, entry),
            nameof(SpawnerExportGump)      => scenario == "full"
                ? new SpawnerExportGump(spawner, true, Path.Combine("Export", "Spawners", "a-rather-long-spawner-export-name.yaml"))
                : new SpawnerExportGump(spawner),
            nameof(SpawnerImportGump)      => new SpawnerImportGump(spawner),
            _ => throw new ArgumentOutOfRangeException(nameof(gumpName), gumpName, null)
        };
    }

    private static ModernSpawner PlaceMinimal()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, ["Rabbit"]);
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        return spawner;
    }

    private static ModernSpawner PlaceFull()
    {
        string[] names =
        [
            "Rabbit", "Orc", "OrcishLord", "OrcCaptain", "Ettin", "Troll", "FrostTroll", "Ogre", "OgreLord",
            "Lich", "LichLord", "AncientLich", "Daemon", "Balron"
        ];

        var spawner = new ModernSpawner(6, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 3, default, names);
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        spawner.Name = "Northern orc fort, outer palisade and gatehouse";
        spawner.Notes = "Rotates with the inner keep spawner; check the gate trigger after any edit.";
        spawner.AddTriggerDefinition("proximity:8:true");
        spawner.AddTriggerDefinition("kill:1:false:true:any:false:0");
        spawner.AddTriggerDefinition("speech:aGVsbG8=:true:false:10:true:5");
        spawner.AddTriggerDefinition("proximity:12:true:false:5:0");
        spawner.AddTriggerDefinition("kill:3:false:true:any:false:0");
        spawner.AddTriggerDefinition("proximity:4:true");
        spawner.SetOnActivateScript("Spawner.Name == \"gate\"");
        spawner.SetOnDeactivateScript("Spawner.Count > 2");
        spawner.SetOnBeforeSpawnScript("Spawner.Count < 6");
        spawner.SetOnAfterSpawnScript("Spawner.Count >= 1");
        return spawner;
    }

    private static void DumpIfRequested(GumpLayout layout, string scenario)
    {
        var dir = Environment.GetEnvironmentVariable("MODERNSPAWNER_GUMP_DUMP");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        var lines = new List<string> { layout.Dump(), "Problems:" };
        lines.AddRange(layout.FindProblems());
        lines.Add("");
        lines.Add("Raw layout:");
        lines.Add(layout.RawLayout);
        File.WriteAllLines(Path.Combine(dir, $"{layout.TypeName}.{scenario}.txt"), lines);
    }
}
