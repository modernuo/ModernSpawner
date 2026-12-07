using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Server.Engines.Spawners;
using Server.Json;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Serialization;

/// <summary>
/// The options, bounds and entry fields a spawner file carries through ModernUO's <see cref="SpawnerDto" />, the only
/// export format.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnerDtoRoundTripTests : IDisposable
{
    private readonly List<BaseSpawner> _spawners = [];

    public void Dispose()
    {
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }
    }

    private ModernSpawner RoundTrip(ModernSpawner source, out string json)
    {
        json = SpawnerJsonSerializer.SerializeCompact<List<SpawnerDto>>([source.ToDto()]);
        var dtos = JsonSerializer.Deserialize<List<SpawnerDto>>(json, SpawnerJsonSerializer.Options);
        var loaded = (ModernSpawner)Assert.Single(dtos).ToSpawner();
        _spawners.Add(loaded);
        return loaded;
    }

    private ModernSpawner Place()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    [Fact]
    public void Dto_RoundTrip_CarriesOptionsBoundsAndEntryFields()
    {
        var spawner = Place();
        spawner.Name = "options";
        spawner.MinDelay = TimeSpan.FromMinutes(3);
        spawner.MaxDelay = TimeSpan.FromMinutes(7);
        spawner.SpawnBounds = new Rectangle3D(1490, 1480, -10, 25, 30, 40);
        spawner.UseSmartPositioning = false;
        spawner.ReturnToSpawnOnIdle = true;
        spawner.MaxZDelta = 0;
        spawner.Notes = "keep me";
        spawner.ModernEntries[0].Properties = "Hue 0x8000";
        spawner.AddModernEntry("Bird", maxCount: 2).Subgroup = 3;
        spawner.AddModernEntry("Horse").Subgroup = 7;
        spawner.CycleMode = SpawnCycleMode.Sequential;
        spawner.CurrentSubgroup = 2;
        spawner.SequentialResetTime = TimeSpan.FromMinutes(10);
        spawner.SequentialResetTo = 1;
        spawner.HoldSequence = true;

        var loaded = RoundTrip(spawner, out _);

        Assert.Equal("options", loaded.Name);
        Assert.Equal(TimeSpan.FromMinutes(3), loaded.MinDelay);
        Assert.Equal(TimeSpan.FromMinutes(7), loaded.MaxDelay);
        Assert.Equal(spawner.SpawnBounds, loaded.SpawnBounds);
        Assert.False(loaded.UseSmartPositioning);
        Assert.True(loaded.ReturnToSpawnOnIdle);
        Assert.Equal(0, loaded.MaxZDelta);
        Assert.Equal("keep me", loaded.Notes);
        Assert.Equal("Hue 0x8000", loaded.ModernEntries[0].Properties);
        Assert.Equal([0, 3, 7], loaded.ModernEntries.Select(e => e.Subgroup));
        Assert.Equal(2, loaded.ModernEntries[1].SpawnedMaxCount);
        Assert.Equal(SpawnCycleMode.Sequential, loaded.CycleMode);
        Assert.Equal(2, loaded.CurrentSubgroup);
        Assert.Equal(TimeSpan.FromMinutes(10), loaded.SequentialResetTime);
        Assert.Equal(1, loaded.SequentialResetTo);
        Assert.True(loaded.HoldSequence);
    }

    [Fact]
    public void Dto_RoundTrip_KeepsZeroPendingCyclesAndZeroSpawnRange()
    {
        // Both have a non-zero default, so a zero must be written or it reads back as the default.
        var spawner = Place();
        spawner.MaxPendingCycles = 0;
        spawner.ModernEntries[0].SpawnRange = 0;

        var loaded = RoundTrip(spawner, out _);

        Assert.Equal(0, loaded.MaxPendingCycles);
        Assert.Equal(0, loaded.ModernEntries[0].SpawnRange);
    }

    [Fact]
    public void Dto_DefaultOptions_RandomOmitted_PositioningAlwaysWritten()
    {
        RoundTrip(Place(), out var json);

        // Random is the default and written as nothing; the two positioning options are always written, because
        // their defaults are not their types' defaults.
        Assert.DoesNotContain("cycleMode", json);
        Assert.Contains("\"useSmartPositioning\": true", json);
        Assert.Contains("\"maxZDelta\": 20", json);
    }

    [Fact]
    public void SpawnCycleMode_Group_AliasParses()
    {
        var options = JsonConfig.GetOptions();

        // "Group" was the exported name before the rename; saved files keep parsing into AllEntries.
        Assert.Equal(SpawnCycleMode.AllEntries, JsonSerializer.Deserialize<SpawnCycleMode>("\"Group\"", options));

        // ...and the canonical name is what gets written back out.
        Assert.Equal("\"AllEntries\"", JsonSerializer.Serialize(SpawnCycleMode.AllEntries, options));
    }
}
