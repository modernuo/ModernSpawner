using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>Script failures reach online staff once per spawner per minute, at most 20 a minute shard-wide (ruling P3).</summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ScriptFailureBroadcastTests : IDisposable
{
    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<string> _lines = [];
    private long _now = 1_000_000;

    public ScriptFailureBroadcastTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        ScriptFailureBroadcast.ResetForTests();
        ScriptFailureBroadcast.TestSink = _lines.Add;
        ScriptFailureBroadcast.Clock = () => _now;
    }

    public void Dispose()
    {
        ScriptFailureBroadcast.ResetForTests();
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }
    }

    private ModernSpawner NewSpawner()
    {
        var spawner = new ModernSpawner();
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private static ScriptResult Fail(ModernSpawner spawner)
    {
        var script = ScriptCompiler.Compile("target.Hue = nil", ScriptKind.EntrySpawn);
        Assert.True(script.IsValid);
        return ScriptRunner.Run(script, spawner, null, new Item(), null);
    }

    [Fact]
    public void Failure_BroadcastsOneLine_WithSerialHookAndPosition()
    {
        var spawner = NewSpawner();

        Assert.Equal(ScriptResult.Failed, Fail(spawner));

        var line = Assert.Single(_lines);
        Assert.Contains(spawner.Serial.ToString(), line);
        Assert.Contains("EntrySpawn", line);
        Assert.Contains("1:", line);
    }

    [Fact]
    public void SameSpawner_TwiceInAMinute_BroadcastsOnce()
    {
        var spawner = NewSpawner();

        Fail(spawner);
        _now += 1_000;
        Fail(spawner);
        Assert.Single(_lines);

        _now += 61_000;
        Fail(spawner);
        Assert.Equal(2, _lines.Count);
    }

    [Fact]
    public void GlobalCap_TwentyPerMinute_ThenSuppressedCount()
    {
        for (var i = 0; i < 25; i++)
        {
            Fail(NewSpawner());
        }

        Assert.Equal(ScriptFailureBroadcast.MaxPerMinute, _lines.Count);

        _now += 61_000;
        Fail(NewSpawner());

        Assert.Equal(22, _lines.Count);
        Assert.Contains("5 more script failures suppressed", _lines[20]);
        Assert.DoesNotContain("suppressed", _lines[21]);
    }

    [Fact]
    public void Disabled_SendsNothing()
    {
        ModernSpawnerAccess.SetForTests(broadcastFailures: false);

        Fail(NewSpawner());

        Assert.Empty(_lines);
    }

    [Fact]
    public void InvalidStoredScript_Broadcasts()
    {
        var spawner = NewSpawner();
        spawner.AddEntry("Rabbit", 100, 1);

        spawner.SetScriptFromImport(SpawnerScriptHook.BeforeSpawn, "spawner.Notes = ", null);
        spawner.Spawn();

        var line = Assert.Single(_lines);
        Assert.Contains(spawner.Serial.ToString(), line);
        Assert.Contains("BeforeSpawn", line);
    }
}
