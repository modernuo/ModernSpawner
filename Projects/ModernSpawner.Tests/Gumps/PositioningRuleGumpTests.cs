using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.Spawners;
using Server.Gumps;
using Server.Json;
using Server.Mobiles;
using Server.Network;
using Server.Tests.Network;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// A positioning rule typed into a gump is saved only when it parses; a refused one keeps the old rule and says why.
/// An imported rule is kept as it came, and a spawn from it falls back to base positioning.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class PositioningRuleGumpTests : IDisposable
{
    private const int WizardSave = 1;
    private const int MainGumpRuleField = 6;

    private readonly List<Mobile> _mobiles = [];
    private readonly List<ModernSpawner> _spawners = [];

    public PositioningRuleGumpTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }

        foreach (var mobile in _mobiles)
        {
            mobile.Delete();
        }
    }

    private ModernSpawner Place(string rule = null)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        spawner.ModernEntries[0].PositioningRule = rule;
        _spawners.Add(spawner);
        return spawner;
    }

    private PlayerMobile NewConnectedGameMaster()
    {
        var mobile = new PlayerMobile { Name = "gm", AccessLevel = AccessLevel.GameMaster };
        _mobiles.Add(mobile);
        var now = Core._now;
        var state = PacketTestUtilities.CreateTestNetState();
        Core._now = now;
        mobile.NetState = state;
        state.Mobile = mobile;
        return mobile;
    }

    private static void WizardSaveRule(ModernSpawner spawner, Mobile from, string rule)
    {
        var bytes = Encoding.BigEndianUnicode.GetBytes(rule);
        var info = new RelayInfo(
            WizardSave,
            ReadOnlySpan<int>.Empty,
            [(ushort)SpawnerEntryWizardGump.TextId_PositioningRule],
            [new Range(0, bytes.Length)],
            bytes
        );
        new SpawnerEntryWizardGump(spawner, spawner.ModernEntries[0]).OnResponse(from.NetState, info);
    }

    [Fact]
    public void Wizard_InvalidRule_KeepsOldRule()
    {
        var spawner = Place("centered");
        var gm = NewConnectedGameMaster();

        WizardSaveRule(spawner, gm, "relative:2");

        Assert.Equal("centered", spawner.ModernEntries[0].PositioningRule);
    }

    [Fact]
    public void Wizard_ValidRule_IsSaved()
    {
        var spawner = Place("centered");
        var gm = NewConnectedGameMaster();

        WizardSaveRule(spawner, gm, " relative:2,3 ");

        Assert.Equal("relative:2,3", spawner.ModernEntries[0].PositioningRule);
    }

    [Fact]
    public void Wizard_EmptyRule_ClearsIt()
    {
        var spawner = Place("centered");
        var gm = NewConnectedGameMaster();

        WizardSaveRule(spawner, gm, "  ");

        Assert.Null(spawner.ModernEntries[0].PositioningRule);
    }

    [Fact]
    public void MainGump_InvalidRule_KeepsOldRuleAndReports()
    {
        var spawner = Place("centered");
        var gm = NewConnectedGameMaster();
        var messages = new List<string>();

        ModernSpawnerGumpLayoutTests.WithRelay(
            [(0, "rabbit"), (1, "1"), (2, "100"), (3, ""), (4, ""), (MainGumpRuleField, "nosuchrule")],
            info => new ModernSpawnerGump(spawner).CreateArray(info, gm, messages.Add)
        );

        Assert.Equal("centered", spawner.ModernEntries[0].PositioningRule);
        Assert.Contains(messages, m => m.StartsWith("Positioning rule not saved: ", StringComparison.Ordinal) && m.Contains("nosuchrule"));
    }

    [Fact]
    public void MainGump_UntouchedImportedRuleWithSpaces_IsLeftAloneSilently()
    {
        var spawner = Place(" row_fill:0 ");
        var gm = NewConnectedGameMaster();
        var messages = new List<string>();

        ModernSpawnerGumpLayoutTests.WithRelay(
            [(0, "rabbit"), (1, "1"), (2, "100"), (3, ""), (4, ""), (MainGumpRuleField, "row_fill:0")],
            info => new ModernSpawnerGump(spawner).CreateArray(info, gm, messages.Add)
        );

        Assert.Equal(" row_fill:0 ", spawner.ModernEntries[0].PositioningRule);
        Assert.DoesNotContain(messages, m => m.StartsWith("Positioning rule not saved: ", StringComparison.Ordinal));
    }

    [Fact]
    public void MainGump_EmptyRule_ClearsIt()
    {
        var spawner = Place("centered");
        var gm = NewConnectedGameMaster();

        ModernSpawnerGumpLayoutTests.WithRelay(
            [(0, "rabbit"), (1, "1"), (2, "100"), (3, ""), (4, ""), (MainGumpRuleField, "")],
            info => new ModernSpawnerGump(spawner).CreateArray(info, gm)
        );

        Assert.Null(spawner.ModernEntries[0].PositioningRule);
    }

    [Fact]
    public void DtoImport_InvalidRule_IsKeptAndFallsBack()
    {
        var source = Place("relative:2");
        var json = SpawnerJsonSerializer.SerializeCompact<List<SpawnerDto>>([source.ToDto()]);
        var dtos = JsonSerializer.Deserialize<List<SpawnerDto>>(json, SpawnerJsonSerializer.Options);
        var loaded = (ModernSpawner)Assert.Single(dtos).ToSpawner();
        _spawners.Add(loaded);

        var entry = loaded.ModernEntries[0];
        Assert.Equal("relative:2", entry.PositioningRule);
        Assert.Null(entry.GetPositioningRule());

        loaded.MoveToWorld(new Point3D(1510, 1500, 0), Map.Felucca);
        loaded.Spawn();
        Assert.Single(loaded.Spawned);
    }
}
