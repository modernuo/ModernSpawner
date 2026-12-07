using System;
using System.Collections.Generic;
using System.Text;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Gumps;
using Server.Mobiles;
using Server.Network;
using Server.Tests.Network;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// The property builder writes fixed rows to the entry's <c>Properties</c> as <c>Name Value</c> pairs and random
/// rows as range lines at the top of its OnSpawn script, and changes nothing when it refuses.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class PropertyBuilderGumpTests : IDisposable
{
    private const int Apply = 1;
    private const int PresetStr = 302;
    private const int NameId = 0;
    private const int ValueId = 20;
    private const int MinId = 40;
    private const int MaxId = 60;

    private readonly List<Mobile> _mobiles = [];
    private readonly List<ModernSpawner> _spawners = [];

    public PropertyBuilderGumpTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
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

    private ModernSpawnerEntry PlaceEntry()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        _spawners.Add(spawner);
        return spawner.ModernEntries[0];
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

    private static void Respond(BaseGump gump, Mobile from, int buttonId, params (int Id, string Text)[] fields)
    {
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

        gump.OnResponse(from.NetState, new RelayInfo(buttonId, ReadOnlySpan<int>.Empty, ids, ranges, block.ToArray()));
    }

    private PropertyBuilderGump Open(ModernSpawnerEntry entry) => new(_spawners[^1], entry);

    [Fact]
    public void Apply_FixedRows_WritesNameValue()
    {
        var entry = PlaceEntry();
        entry.Properties = "Hue 0 Name x";
        var gm = NewConnectedGameMaster();

        Respond(Open(entry), gm, Apply, (NameId, "Hue"), (ValueId, "1150"), (NameId + 1, "Name"), (ValueId + 1, "Custom Name"));

        Assert.Equal("Hue 1150 Name \"Custom Name\"", entry.Properties);
        Assert.Null(entry.GetScriptSource(EntryScriptHook.Spawn));
    }

    [Fact]
    public void Apply_RandomRow_WritesSpawnScriptLine()
    {
        var entry = PlaceEntry();
        var gm = NewConnectedGameMaster();

        Respond(Open(entry), gm, PresetStr);
        var resent = gm.FindGump<PropertyBuilderGump>();
        Assert.NotNull(resent);
        Respond(resent, gm, Apply, (NameId, "Str"), (MinId, "80"), (MaxId, "120"));

        Assert.Equal("target.Str = random(80, 120)", entry.GetScriptSource(EntryScriptHook.Spawn));
        Assert.Null(entry.Properties);
    }

    [Fact]
    public void Apply_KeepsHandWrittenScriptLines()
    {
        var entry = PlaceEntry();
        entry.SetScriptFromImport(EntryScriptHook.Spawn, "sound(5)\ntarget.Str = random(1, 2)", null);
        var gm = NewConnectedGameMaster();

        Respond(Open(entry), gm, Apply, (NameId, "Str"), (MinId, "80"), (MaxId, "120"));

        Assert.Equal("target.Str = random(80, 120)\nsound(5)", entry.GetScriptSource(EntryScriptHook.Spawn));
    }

    [Fact]
    public void Reopen_ShowsRangeLinesAsRandomRows()
    {
        var entry = PlaceEntry();
        entry.Properties = "Hue 5";
        entry.SetScriptFromImport(EntryScriptHook.Spawn, "target.Dex = random(3, 9)", null);

        var layout = GumpLayout.Compile(Open(entry));

        Assert.Equal("Hue", TextEntry(layout, NameId).Text);
        Assert.Equal("5", TextEntry(layout, ValueId).Text);
        Assert.Equal("Dex", TextEntry(layout, NameId + 1).Text);
        Assert.Equal("3", TextEntry(layout, MinId + 1).Text);
        Assert.Equal("9", TextEntry(layout, MaxId + 1).Text);
        Assert.Empty(layout.FindProblems());
    }

    [Fact]
    public void Apply_FixedOnly_NeedsNoScriptAccess()
    {
        ModernSpawnerAccess.SetForTests(editScripts: AccessLevel.Owner);
        var entry = PlaceEntry();
        entry.Properties = "Hue 0";
        var gm = NewConnectedGameMaster();

        Respond(Open(entry), gm, Apply, (NameId, "Hue"), (ValueId, "1150"));

        Assert.Equal("Hue 1150", entry.Properties);
    }

    [Fact]
    public void Apply_RandomWithoutScriptAccess_ChangesNothing()
    {
        ModernSpawnerAccess.SetForTests(editScripts: AccessLevel.Owner);
        var entry = PlaceEntry();
        entry.Properties = "Hue 0";
        entry.SetScriptFromImport(EntryScriptHook.Spawn, "target.Str = random(1, 2)", null);
        var gm = NewConnectedGameMaster();

        Respond(
            Open(entry), gm, Apply,
            (NameId, "Hue"), (ValueId, "1150"), (NameId + 1, "Str"), (MinId + 1, "80"), (MaxId + 1, "120")
        );

        Assert.Equal("Hue 0", entry.Properties);
        Assert.Equal("target.Str = random(1, 2)", entry.GetScriptSource(EntryScriptHook.Spawn));
        Assert.NotNull(gm.FindGump<PropertyBuilderGump>());
    }

    [Fact]
    public void Apply_LegacySlashString_IsRefused()
    {
        var entry = PlaceEntry();
        entry.Properties = "Hue=5/Str={1-2}";
        var gm = NewConnectedGameMaster();

        Respond(Open(entry), gm, Apply, (NameId, "Hue=5/Str={1-2}"), (ValueId, ""));

        Assert.Equal("Hue=5/Str={1-2}", entry.Properties);
        Assert.NotNull(gm.FindGump<PropertyBuilderGump>());
    }

    [Fact]
    public void Apply_OddTrailingName_IsRefused()
    {
        var entry = PlaceEntry();
        entry.Properties = "Hue 5 Blessed";
        var gm = NewConnectedGameMaster();

        Respond(Open(entry), gm, Apply, (NameId, "Hue"), (ValueId, "1150"), (NameId + 1, "Blessed"), (ValueId + 1, ""));

        Assert.Equal("Hue 5 Blessed", entry.Properties);
        Assert.NotNull(gm.FindGump<PropertyBuilderGump>());
    }

    [Fact]
    public void Apply_TooManyLines_IsRefused()
    {
        const string script = "sound(1)\nsound(2)\nsound(3)\nsound(4)\nsound(5)\nsound(6)";
        var entry = PlaceEntry();
        entry.SetScriptFromImport(EntryScriptHook.Spawn, script, null);
        var gm = NewConnectedGameMaster();

        Respond(Open(entry), gm, PresetStr);
        Respond(gm.FindGump<PropertyBuilderGump>(), gm, Apply, (NameId, "Str"), (MinId, "80"), (MaxId, "120"));

        Assert.Equal(script, entry.GetScriptSource(EntryScriptHook.Spawn));
        Assert.Null(entry.Properties);
    }

    private static GumpElement TextEntry(GumpLayout layout, int textId) =>
        Assert.Single(layout.Elements, e => e.Name == "textentry" && e.Args[5] == textId);
}
