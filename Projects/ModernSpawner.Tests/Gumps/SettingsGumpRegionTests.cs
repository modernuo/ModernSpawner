using System;
using System.Collections.Generic;
using System.Text;
using Server.Gumps;
using Server.Mobiles;
using Server.Network;
using Server.Regions;
using Server.Tests.Network;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// The settings gump's spawn region field: a name that resolves on the spawner's map is saved, blank clears it, an
/// unknown one is refused and re-sent where it was typed, and a stored name typed back is left alone.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SettingsGumpRegionTests : IDisposable
{
    private const int Save = 1;

    private readonly List<Mobile> _mobiles = [];
    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<Region> _regions = [];

    public SettingsGumpRegionTests() => ModernSpawnerAccess.SetForTests();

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

        foreach (var region in _regions)
        {
            region.Unregister();
        }
    }

    [Fact]
    public void Settings_ValidRegion_IsSaved()
    {
        AddRegion("SettingsGumpRegionTests_Valid");
        var spawner = Place();
        var gm = NewConnectedGameMaster();

        Respond(spawner, gm, "SettingsGumpRegionTests_Valid");

        Assert.Equal("SettingsGumpRegionTests_Valid", spawner.SpawnRegionName);
        Assert.NotNull(spawner.SpawnRegion);
        Assert.Null(gm.FindGump<SpawnerSettingsGump>());
    }

    [Fact]
    public void Settings_UnknownRegion_IsRefusedAndKept()
    {
        AddRegion("SettingsGumpRegionTests_Kept");
        var spawner = Place();
        spawner.SpawnRegionName = "SettingsGumpRegionTests_Kept";
        var gm = NewConnectedGameMaster();

        Respond(spawner, gm, "SettingsGumpRegionTests_NoSuch");

        Assert.Equal("SettingsGumpRegionTests_Kept", spawner.SpawnRegionName);
        var resent = gm.FindGump<SpawnerSettingsGump>();
        Assert.NotNull(resent);
        var layout = GumpLayout.Compile(resent);
        Assert.Equal("SettingsGumpRegionTests_NoSuch", Entry(layout, SpawnerSettingsGump.TextId_SpawnRegion).Text);
        Assert.Empty(layout.FindProblems());
    }

    [Fact]
    public void Settings_BlankRegion_ClearsIt()
    {
        AddRegion("SettingsGumpRegionTests_Blank");
        var spawner = Place();
        spawner.SpawnRegionName = "SettingsGumpRegionTests_Blank";
        var gm = NewConnectedGameMaster();

        Respond(spawner, gm, "  ");

        Assert.Null(spawner.SpawnRegionName);
        Assert.Null(spawner.SpawnRegion);
    }

    [Fact]
    public void Settings_UntouchedRegionText_IsLeftAloneSilently()
    {
        // Imported for a region this shard does not have: saving other fields must not refuse it.
        var spawner = Place();
        spawner.SpawnRegionName = "SettingsGumpRegionTests_Gone";
        var gm = NewConnectedGameMaster();

        Respond(spawner, gm, "SettingsGumpRegionTests_Gone");

        Assert.Equal("SettingsGumpRegionTests_Gone", spawner.SpawnRegionName);
        Assert.Null(gm.FindGump<SpawnerSettingsGump>());
    }

    [Fact]
    public void Build_ResolvedRegion_SaysHomeRangeStillSetsWanderRange()
    {
        // The home range still sets each creature's wander range and the box-shaped rules, so the gump must not call
        // it unused.
        AddRegion("SettingsGumpRegionTests_Status");
        var spawner = Place();
        spawner.SpawnRegionName = "SettingsGumpRegionTests_Status";

        var layout = GumpLayout.Compile(new SpawnerSettingsGump(spawner));

        Assert.DoesNotContain(layout.Elements, e => e.Text != null && e.Text.Contains("unused"));
        Assert.Contains(layout.Elements, e => e.Text != null && e.Text.Contains("wander range"));
        Assert.Empty(layout.FindProblems());
    }

    private void AddRegion(string name)
    {
        var region = new BaseRegion(name, Map.Felucca, 50, new Rectangle3D(1600, 1500, -10, 6, 6, 30));
        region.Register();
        _regions.Add(region);
    }

    private static GumpElement Entry(GumpLayout layout, int textId) =>
        Assert.Single(layout.Elements, e => e.Name == "textentrylimited" && e.Args[5] == textId);

    private static void Respond(ModernSpawner spawner, Mobile from, string region)
    {
        var gump = new SpawnerSettingsGump(spawner);
        GumpLayout.Compile(gump);

        var bytes = Encoding.BigEndianUnicode.GetBytes(region);
        gump.OnResponse(
            from.NetState,
            new RelayInfo(Save, ReadOnlySpan<int>.Empty, [(ushort)SpawnerSettingsGump.TextId_SpawnRegion], [new Range(0, bytes.Length)], bytes)
        );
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
        var now = Core._now;
        var state = PacketTestUtilities.CreateTestNetState();
        Core._now = now;
        mobile.NetState = state;
        state.Mobile = mobile;
        return mobile;
    }
}
