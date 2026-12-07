using System;
using System.Collections.Generic;
using System.Text.Json;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.Spawners;
using Xunit;
using RecordingBehavior = Server.Engines.ModernSpawner.Tests.Behaviors.SpawnerBehaviorLifecycleTests.RecordingBehavior;

namespace Server.Engines.ModernSpawner.Tests.Behaviors;

/// <summary>
/// The behaviour name and settings through the spawner DTO used by [ExportSpawners and [ImportSpawners.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class BehaviorDtoTests : IDisposable
{
    private readonly List<ModernSpawner> _spawners = [];

    public BehaviorDtoTests()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(RecordingBehavior)));
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }

        SpawnerBehaviors.UnregisterForTests(RecordingBehavior.Name);
        ScriptCompiler.ClearCache();
    }

    [Fact]
    public void DtoRoundTrip_KeepsBehavior()
    {
        var spawner = Place();
        spawner.SetBehaviorFromImport(RecordingBehavior.Name, "waves 3");

        var loaded = RoundTrip(spawner, out _);

        Assert.Equal(RecordingBehavior.Name, loaded.BehaviorName);
        Assert.Equal("waves 3", loaded.BehaviorSettings);
        var behavior = Assert.IsType<RecordingBehavior>(loaded.Behavior);
        Assert.Equal(3, behavior.Waves);
        Assert.NotSame(spawner.Behavior, behavior);
    }

    [Fact]
    public void DtoImport_UnknownBehavior_KeptInert()
    {
        var loaded = Track((ModernSpawner)MakeDto("NoSuch", "waves 2").ToSpawner());

        Assert.Equal("NoSuch", loaded.BehaviorName);
        Assert.Equal("waves 2", loaded.BehaviorSettings);
        Assert.Null(loaded.Behavior);
    }

    [Fact]
    public void DtoImport_OverCapSettings_Truncated()
    {
        var settings = "waves 2 note " + new string('x', BehaviorSettings.MaxLength);

        var loaded = Track((ModernSpawner)MakeDto(RecordingBehavior.Name, settings).ToSpawner());

        Assert.Equal(BehaviorSettings.MaxLength, loaded.BehaviorSettings.Length);
        Assert.Equal(settings[..BehaviorSettings.MaxLength], loaded.BehaviorSettings);
    }

    [Fact]
    public void DtoExport_NoBehavior_OmitsBothFields()
    {
        var spawner = Place();

        RoundTrip(spawner, out var json);

        Assert.DoesNotContain("\"behaviorName\"", json);
        Assert.DoesNotContain("\"behaviorSettings\"", json);
    }

    [Fact]
    public void DtoExport_WithBehavior_WritesBothFields()
    {
        var spawner = Place();
        spawner.SetBehaviorFromImport(RecordingBehavior.Name, "waves 3");

        RoundTrip(spawner, out var json);

        Assert.Contains("\"behaviorName\": \"Recording\"", json);
        Assert.Contains("\"behaviorSettings\": \"waves 3\"", json);
    }

    [Fact]
    public void ApplyDtoInPlace_ReplacesBehavior()
    {
        var spawner = Place();
        spawner.SetBehaviorFromImport(RecordingBehavior.Name, "waves 3");
        var source = Place();
        source.SetBehaviorFromImport(RecordingBehavior.Name, "waves 5");

        spawner.ApplyDtoInPlace((ModernSpawnerDto)source.ToDto());
        Assert.Equal(5, Assert.IsType<RecordingBehavior>(spawner.Behavior).Waves);

        // The file is the whole configuration: one without a behaviour removes the spawner's.
        spawner.ApplyDtoInPlace((ModernSpawnerDto)Place().ToDto());
        Assert.Null(spawner.BehaviorName);
        Assert.Null(spawner.Behavior);
    }

    private ModernSpawner RoundTrip(ModernSpawner spawner, out string json)
    {
        json = SpawnerJsonSerializer.SerializeCompact<List<SpawnerDto>>([spawner.ToDto()]);
        var dtos = JsonSerializer.Deserialize<List<SpawnerDto>>(json, SpawnerJsonSerializer.Options);
        return Track((ModernSpawner)dtos[0].ToSpawner());
    }

    private static ModernSpawnerDto MakeDto(string behaviorName, string behaviorSettings) =>
        new()
        {
            Guid = Guid.NewGuid(),
            Location = new Point3D(1500, 1500, 0),
            Map = Map.Felucca,
            Count = 1,
            MinDelay = TimeSpan.FromMinutes(5),
            MaxDelay = TimeSpan.FromMinutes(10),
            Entries = [],
            BehaviorName = behaviorName,
            BehaviorSettings = behaviorSettings
        };

    private ModernSpawner Place()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        return Track(spawner);
    }

    private ModernSpawner Track(ModernSpawner spawner)
    {
        _spawners.Add(spawner);
        return spawner;
    }
}
