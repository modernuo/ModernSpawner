using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Server.Engines.ModernSpawner.Preview;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// Compiles every ModernSpawner gump against a live spawner and checks the decoded layout for what a
/// client would show wrong: elements past the frame, colliding reply ids, dead page buttons, empty
/// pages. The scenarios are <see cref="GumpPreviewScenarios" />, the same ones <c>[GumpPreview</c> opens
/// for screenshots. Set <c>MODERNSPAWNER_GUMP_DUMP</c> to a directory to also write each layout as text.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class ModernSpawnerGumpLayoutTests
{
    private static readonly Point3D Location = new(1500, 1500, 0);

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var (gump, scenario) in GumpPreviewScenarios.Cases())
        {
            data.Add(gump, scenario);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Gump_LayoutFitsAndIsWellFormed(string gumpName, string scenario)
    {
        var spawner = GumpPreviewScenarios.CreateSpawner(scenario, Location, Map.Felucca);
        try
        {
            var gump = GumpPreviewScenarios.CreateGump(gumpName, spawner, scenario);
            Assert.NotNull(gump);

            var layout = GumpLayout.Compile(gump);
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
        var spawner = GumpPreviewScenarios.CreateMinimal(Location, Map.Felucca);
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

    [Fact]
    public void TriggerGump_DescribesEveryTriggerType()
    {
        var spawner = GumpPreviewScenarios.CreateFull(Location, Map.Felucca);
        try
        {
            // The full scenario's first page: proximity, kill, speech, proximity, kill.
            var layout = GumpLayout.Compile(new TriggerConfigGump(spawner));
            var rows = layout.Elements.Where(e => e.Name == "htmlgump" && e.Text?.Contains("#F4F4F4") == true).ToList();

            Assert.Collection(
                rows,
                r => Assert.Contains("Proximity: 8 tiles (players only)", r.Text),
                r => Assert.Contains("Kill: 1 kill", r.Text),
                r => Assert.Contains("Speech: \"hello\" within 10 tiles", r.Text),
                r => Assert.Contains("Proximity: 12 tiles", r.Text),
                r => Assert.Contains("Kill: 3 kills", r.Text)
            );
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Preview_UnknownGumpName_IsNull()
    {
        var spawner = GumpPreviewScenarios.CreateMinimal(Location, Map.Felucca);
        try
        {
            Assert.Null(GumpPreviewScenarios.CreateGump("NoSuchGump", spawner, GumpPreviewScenarios.Minimal));
        }
        finally
        {
            spawner.Delete();
        }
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
