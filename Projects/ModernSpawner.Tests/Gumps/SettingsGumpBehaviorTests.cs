using System;
using System.Collections.Generic;
using System.Text;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Gumps;
using Server.Mobiles;
using Server.Network;
using Server.Tests.Network;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// The behaviour fields of the settings gump: a save attaches through the checked setter, a refused one re-sends the
/// gump with the typed text, and fields the editor left alone are not applied.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SettingsGumpBehaviorTests : IDisposable
{
    private const int Save = 1;

    private readonly List<Mobile> _mobiles = [];
    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<string> _audit = [];

    public SettingsGumpBehaviorTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        SpawnerAudit.TestSink = _audit.Add;
    }

    public void Dispose()
    {
        SpawnerAudit.TestSink = null;
        ModernSpawnerAccess.SetForTests();
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }

        foreach (var mobile in _mobiles)
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void SpiralScanToggle_FlipsUseSpiralScan()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        Assert.False(spawner.UseSpiralScan);

        Press(spawner, gm, SpawnerSettingsGump.ButtonId_ToggleSpiralScan);
        Assert.True(spawner.UseSpiralScan);

        Press(spawner, gm, SpawnerSettingsGump.ButtonId_ToggleSpiralScan);
        Assert.False(spawner.UseSpiralScan);
    }

    [Fact]
    public void Save_AttachesBehavior()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();

        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, "KillWaveGauntlet"),
            (SpawnerSettingsGump.TextId_BehaviorSettings, "waves 2"));

        Assert.IsType<KillWaveGauntlet>(spawner.Behavior);
        Assert.Equal("waves 2", spawner.BehaviorSettings);
        Assert.Single(_audit);
    }

    [Fact]
    public void Save_UnknownBehavior_Refused_ResentWithTypedText()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();

        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, "NoSuch"),
            (SpawnerSettingsGump.TextId_BehaviorSettings, "waves 2"));

        Assert.Null(spawner.BehaviorName);
        Assert.Empty(_audit);
        var resent = gm.FindGump<SpawnerSettingsGump>();
        Assert.NotNull(resent);

        var layout = GumpLayout.Compile(resent);
        var name = Entry(layout, SpawnerSettingsGump.TextId_BehaviorName);
        Assert.Equal("NoSuch", name.Text);
        Assert.Equal(1, name.Page);
        Assert.Equal("waves 2", Entry(layout, SpawnerSettingsGump.TextId_BehaviorSettings).Text);
        Assert.Empty(layout.FindProblems());
    }

    [Fact]
    public void Save_UntouchedFields_NotApplied_ReadOnlySettingsKept()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        var settings = $"note {new string('x', 300)}";
        spawner.SetBehaviorFromImport("RetiredEvent", settings);

        // The over-long settings show read-only, so the client sends back only the name, unchanged.
        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, "RetiredEvent"));

        Assert.Equal("RetiredEvent", spawner.BehaviorName);
        Assert.Equal(settings, spawner.BehaviorSettings);
        Assert.Empty(_audit);
    }

    [Fact]
    public void Save_BlankName_DetachesBehavior()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        spawner.SetBehaviorFromImport("KillWaveGauntlet", "waves 2");

        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, ""),
            (SpawnerSettingsGump.TextId_BehaviorSettings, "waves 2"));

        Assert.Null(spawner.BehaviorName);
        Assert.Null(spawner.Behavior);
    }

    [Fact]
    public void Save_StoredValuesTypedBack_DoesNotReattach()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        spawner.SetBehaviorFromImport("KillWaveGauntlet", "waves 2");
        var attached = spawner.Behavior;

        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, "KillWaveGauntlet"),
            (SpawnerSettingsGump.TextId_BehaviorSettings, "waves 2"));

        Assert.Same(attached, spawner.Behavior);
        Assert.Empty(_audit);
    }

    [Fact]
    public void Save_CaseOnlyNameChange_DoesNotReattach()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        spawner.SetBehaviorFromImport("KillWaveGauntlet", "waves 2");
        var attached = spawner.Behavior;

        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, "killwavegauntlet"),
            (SpawnerSettingsGump.TextId_BehaviorSettings, "waves 2"));

        Assert.Same(attached, spawner.Behavior);
        Assert.Empty(_audit);
    }

    [Fact]
    public void Save_RefusedTextSavedAgain_IsAttemptedAgain()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        spawner.SetBehaviorFromImport("KillWaveGauntlet", "waves 2");

        // Refused (waves 0); the stored values are untouched, so the same text differs from them on the next save
        // too and is tried again instead of being taken for what the gump drew.
        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, "KillWaveGauntlet"),
            (SpawnerSettingsGump.TextId_BehaviorSettings, "waves 0"));
        Respond(spawner, gm, (SpawnerSettingsGump.TextId_BehaviorName, "KillWaveGauntlet"),
            (SpawnerSettingsGump.TextId_BehaviorSettings, "waves 0"));

        Assert.Equal("waves 2", spawner.BehaviorSettings);
        Assert.Empty(_audit);
        Assert.NotNull(gm.FindGump<SpawnerSettingsGump>());
    }

    [Fact]
    public void Build_RegisteredNameWithRefusedSettings_SaysNotAttached()
    {
        var spawner = Place();
        spawner.SetBehaviorFromImport("KillWaveGauntlet", "waves 0");

        var layout = GumpLayout.Compile(new SpawnerSettingsGump(spawner, true));

        Assert.Contains(layout.Elements, e => e.Text != null && e.Text.Contains("(not attached: settings refused, see log)"));
        Assert.DoesNotContain(layout.Elements, e => e.Text != null && e.Text.Contains("(missing)"));
    }

    private static GumpElement Entry(GumpLayout layout, int textId) =>
        Assert.Single(layout.Elements, e => e.Name == "textentrylimited" && e.Args[5] == textId);

    private static void Respond(ModernSpawner spawner, Mobile from, params (int Id, string Text)[] fields) =>
        Press(spawner, from, Save, fields);

    private static void Press(ModernSpawner spawner, Mobile from, int button, params (int Id, string Text)[] fields)
    {
        // Built first, as sending would: rendering decides whether the settings field is editable.
        var gump = new SpawnerSettingsGump(spawner, true);
        GumpLayout.Compile(gump);

        var ids = new ushort[fields.Length];
        var ranges = new Range[fields.Length];
        var block = new List<byte>();
        for (var i = 0; i < fields.Length; i++)
        {
            var bytes = Encoding.BigEndianUnicode.GetBytes(fields[i].Text);
            ids[i] = (ushort)fields[i].Id;
            ranges[i] = new Range(block.Count, block.Count + bytes.Length);
            block.AddRange(bytes);
        }

        gump.OnResponse(from.NetState, new RelayInfo(button, ReadOnlySpan<int>.Empty, ids, ranges, block.ToArray()));
    }

    private ModernSpawner Place()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private PlayerMobile NewConnectedGameMaster()
    {
        var mobile = new PlayerMobile { Name = "gm", AccessLevel = AccessLevel.GameMaster };
        _mobiles.Add(mobile);
        // CreateTestNetState sets the engine clock to the wall clock; put back the suite's seeded clock.
        var now = Core._now;
        var state = PacketTestUtilities.CreateTestNetState();
        Core._now = now;
        mobile.NetState = state;
        state.Mobile = mobile;
        return mobile;
    }
}
