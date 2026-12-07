using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Server.Engines.Spawners;
using Server.Mobiles;
using Server.Regions;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Positioning;

/// <summary>
/// A spawn region replaces the spawner's bounds as the area it spawns into: rule-less spawns and the area rules land
/// in the region, and a region that does not resolve leaves the spawner on its bounds.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnRegionTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);
    private static readonly Rectangle3D AreaA = new(1600, 1500, -10, 6, 6, 30);
    private static readonly Rectangle3D AreaB = new(1700, 1500, -10, 6, 6, 30);

    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<Region> _regions = [];

    private readonly List<string> _warnings = [];

    public SpawnRegionTests() => ModernSpawner.RegionWarningTestSink = _warnings.Add;

    public void Dispose()
    {
        ModernSpawner.RegionWarningTestSink = null;
        foreach (var spawner in _spawners)
        {
            spawner.RemoveSpawns();
            spawner.Delete();
        }

        foreach (var region in _regions)
        {
            region.Unregister();
        }
    }

    private BaseRegion AddRegion(string name, Rectangle3D area, Map map = null)
    {
        var region = new BaseRegion(name, map ?? Map.Felucca, 50, area);
        region.Register();
        _regions.Add(region);
        return region;
    }

    private ModernSpawner Place(string region = null, string rule = null)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(Home, Map.Felucca);
        spawner.HomeRange = 5;
        spawner.ModernEntries[0].PositioningRule = rule;
        spawner.SpawnRegionName = region;
        _spawners.Add(spawner);
        return spawner;
    }

    private static Mobile SpawnOne(ModernSpawner spawner)
    {
        spawner.RemoveSpawns();
        spawner.Spawn();
        return (Mobile)Assert.Single(spawner.Spawned).Key;
    }

    private static void AssertAllIn(ModernSpawner spawner, Rectangle3D area, int count = 20)
    {
        for (var i = 0; i < count; i++)
        {
            var location = SpawnOne(spawner).Location;
            Assert.True(area.Contains(location), $"{location} is outside {area}");
        }
    }

    [Fact]
    public void Region_SpawnsInsideRegion()
    {
        AddRegion("SpawnRegionTests_Inside", AreaA);
        var spawner = Place("SpawnRegionTests_Inside");

        Assert.NotNull(spawner.SpawnRegion);
        AssertAllIn(spawner, AreaA);
    }

    [Fact]
    public void Region_Cleared_UsesSpawnBounds()
    {
        AddRegion("SpawnRegionTests_Cleared", AreaA);
        var spawner = Place("SpawnRegionTests_Cleared");

        spawner.SpawnRegionName = null;

        Assert.Null(spawner.SpawnRegion);
        AssertAllIn(spawner, spawner.SpawnBounds);
    }

    [Fact]
    public void Region_OnOtherMap_UsesSpawnBounds()
    {
        AddRegion("SpawnRegionTests_OtherMap", AreaA, Map.Trammel);
        var spawner = Place("SpawnRegionTests_OtherMap");

        Assert.Null(spawner.SpawnRegion);
        AssertAllIn(spawner, spawner.SpawnBounds);
    }

    [Fact]
    public void Region_Unknown_UsesSpawnBounds()
    {
        var spawner = Place("SpawnRegionTests_NoSuchRegion");

        Assert.Equal("SpawnRegionTests_NoSuchRegion", spawner.SpawnRegionName);
        Assert.Null(spawner.SpawnRegion);
        AssertAllIn(spawner, spawner.SpawnBounds);
    }

    [Fact]
    public void Region_Change_ResetsBasePositioningState()
    {
        AddRegion("SpawnRegionTests_ChangeA", AreaA);
        AddRegion("SpawnRegionTests_ChangeB", AreaB);
        var spawner = Place("SpawnRegionTests_ChangeA");
        AssertAllIn(spawner, AreaA, 10);

        // What base positioning does when an area keeps failing; a new area deserves another try.
        spawner.SpawnPositionMode = SpawnPositionMode.Abandoned;
        spawner.SpawnRegionName = "SpawnRegionTests_ChangeB";

        Assert.Equal(SpawnPositionMode.Automatic, spawner.SpawnPositionMode);
        AssertAllIn(spawner, AreaB, 10);
    }

    [Fact]
    public void Region_Unregistered_IsDropped()
    {
        var region = AddRegion("SpawnRegionTests_Unregistered", AreaA);
        var spawner = Place("SpawnRegionTests_Unregistered");
        Assert.NotNull(spawner.SpawnRegion);

        region.Unregister();

        AssertAllIn(spawner, spawner.SpawnBounds, 1);
        Assert.Null(spawner.SpawnRegion);
    }

    [Fact]
    public void Region_RegisteredLater_IsPickedUpAfterRetry()
    {
        using var wheel = new TimerWheelScope();
        var spawner = Place("SpawnRegionTests_Later");
        Assert.Null(spawner.SpawnRegion);

        AddRegion("SpawnRegionTests_Later", AreaA);
        AssertAllIn(spawner, spawner.SpawnBounds, 1);

        TimerWheelScope.Advance(TimeSpan.FromSeconds(61));

        AssertAllIn(spawner, AreaA, 5);
        Assert.NotNull(spawner.SpawnRegion);
    }

    [Fact]
    public void Region_AreaRules_SampleRegion()
    {
        AddRegion("SpawnRegionTests_Rules", AreaA);
        var spawner = Place("SpawnRegionTests_Rules", rule: "tiles:0");

        AssertAllIn(spawner, AreaA);
    }

    [Fact]
    public void Region_Home_IsSpawnPoint()
    {
        AddRegion("SpawnRegionTests_Home", AreaA);
        var spawner = Place("SpawnRegionTests_Home");
        Assert.False(spawner.SpawnLocationIsHome);

        var creature = (BaseCreature)SpawnOne(spawner);

        Assert.Equal(creature.Location, creature.Home);
    }

    [Fact]
    public void NoRegion_Home_IsSpawner()
    {
        var spawner = Place();

        var creature = (BaseCreature)SpawnOne(spawner);

        Assert.Equal(spawner.Location, creature.Home);
    }

    [Fact]
    public void Region_IsInSpawnBounds_FollowsRegion()
    {
        // BaseAI asks this to decide whether a deactivated creature is sent back; a region spawn must count as home.
        AddRegion("SpawnRegionTests_Bounds", AreaA);
        var spawner = Place("SpawnRegionTests_Bounds");
        var creature = SpawnOne(spawner);

        Assert.True(spawner.IsInSpawnBounds(creature.Location));
        Assert.False(spawner.IsInSpawnBounds(Home));
    }

    [Fact]
    public void Region_SetBeforePlacing_LogsNothing()
    {
        // A DTO import or a dupe sets the name before the spawner is on a map; the map change resolves it.
        AddRegion("SpawnRegionTests_Unplaced", AreaA);
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        _spawners.Add(spawner);

        spawner.SpawnRegionName = "SpawnRegionTests_Unplaced";
        spawner.MoveToWorld(Home, Map.Felucca);

        Assert.NotNull(spawner.SpawnRegion);
        Assert.Empty(_warnings);
    }

    [Fact]
    public void Region_UnknownOnMap_LogsOnce()
    {
        Place("SpawnRegionTests_Unknown_Logged");

        var warning = Assert.Single(_warnings);
        Assert.Contains("SpawnRegionTests_Unknown_Logged", warning);
    }

    [Fact]
    public void Region_BinaryRoundTrip_KeepsName()
    {
        var spawner = Place("SpawnRegionTests_RoundTrip");

        var writer = new BufferWriter(true);
        spawner.Serialize(writer);
        var bytes = writer.Buffer.AsSpan(0, (int)writer.Position).ToArray();

        var loaded = new ModernSpawner((Serial)0x40004343u);
        loaded.Deserialize(new BufferReader(bytes));

        Assert.Equal("SpawnRegionTests_RoundTrip", loaded.SpawnRegionName);
        loaded.Delete();
    }
}
