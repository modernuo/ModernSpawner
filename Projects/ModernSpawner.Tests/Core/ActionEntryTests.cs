using System;
using System.Collections.Generic;
using System.Text.Json;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.Spawners;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests;

/// <summary>
/// Action entries (ruling Q8): an entry with no type name runs its condition and spawn script with
/// <c>target = nil</c>, spawns nothing and counts as a placed attempt.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ActionEntryTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);

    private readonly List<ModernSpawner> _spawners = [];

    public ActionEntryTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();

        foreach (var spawner in _spawners)
        {
            foreach (var spawned in new List<ISpawnable>(spawner.Spawned.Keys))
            {
                spawned.Delete();
            }

            spawner.Delete();
        }
    }

    private ModernSpawner Place(out ModernSpawnerEntry entry, string script)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, [""]);
        spawner.MoveToWorld(Home, Map.Felucca);
        _spawners.Add(spawner);
        entry = spawner.ModernEntries[0];
        entry.SetScriptFromImport(EntryScriptHook.Spawn, script, null);
        return spawner;
    }

    [Fact]
    public void ActionEntry_RunsSpawnScript_SpawnsNothing()
    {
        var spawner = Place(out var entry, "spawner.Notes = \"ran\"");
        Assert.True(entry.IsActionEntry);

        spawner.Spawn();

        Assert.Equal("ran", spawner.Notes);
        Assert.Empty(entry.Spawned);
        Assert.Empty(spawner.Spawned);
        Assert.Equal(EntryFlags.None, entry.Valid);
    }

    [Fact]
    public void ActionEntry_ConditionFalse_SkipsScript()
    {
        var spawner = Place(out var entry, "spawner.Notes = \"ran\"");
        spawner.Notes = "before";
        entry.SetScriptFromImport(EntryScriptHook.Condition, "false", null);

        spawner.Spawn();

        Assert.Equal("before", spawner.Notes);
        Assert.Equal(EntryFlags.None, entry.Valid);
    }

    [Fact]
    public void ActionEntry_TargetIsNil()
    {
        var spawner = Place(out _, "if target == nil then spawner.Notes = \"nil\" end");

        spawner.Spawn();

        Assert.Equal("nil", spawner.Notes);
    }

    [Fact]
    public void ActionEntry_SetsFullDelay()
    {
        var spawner = Place(out var entry, "spawner.Notes = \"ran\"");
        entry.MinDelay = TimeSpan.FromMinutes(10);
        entry.MaxDelay = TimeSpan.FromMinutes(10);

        var now = Core.Now;
        spawner.Spawn();

        Assert.True(entry.NextEligible >= now + TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void ActionEntry_RoundTripsDto()
    {
        var spawner = Place(out _, "spawner.Notes = \"ran\"");

        var json = SpawnerJsonSerializer.SerializeCompact<List<SpawnerDto>>([spawner.ToDto()]);
        var dtos = JsonSerializer.Deserialize<List<SpawnerDto>>(json, SpawnerJsonSerializer.Options);
        var imported = (ModernSpawner)dtos[0].ToSpawner();
        _spawners.Add(imported);

        var entry = Assert.Single(imported.ModernEntries);
        Assert.Equal("", entry.SpawnedName);
        Assert.Equal("spawner.Notes = \"ran\"", entry.GetScriptSource(EntryScriptHook.Spawn));
    }

    [Fact]
    public void ActionEntry_NoScript_DoesNothing()
    {
        var spawner = Place(out var entry, null);

        var exception = Record.Exception(() => spawner.Spawn());

        Assert.Null(exception);
        Assert.Empty(spawner.Spawned);
        Assert.Equal(EntryFlags.None, entry.Valid);
    }
}
