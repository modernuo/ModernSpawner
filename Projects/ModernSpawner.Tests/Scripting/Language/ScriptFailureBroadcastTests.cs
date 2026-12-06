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
        Assert.Contains(" at 1:", line);
        Assert.Contains("cannot convert nil", line);
    }

    [Fact]
    public void LongNameAndMessage_AreCut_AndLineBreaksRemoved()
    {
        var spawner = NewSpawner();
        spawner.Name = $"{new string('n', 30)}\r\n{new string('m', 100)}";

        ScriptFailureBroadcast.Report(spawner, ScriptKind.EntrySpawn, 3, 7, $"first\nsecond {new string('x', 400)}");

        var line = Assert.Single(_lines);
        Assert.True(line.Length <= ScriptFailureBroadcast.MaxLineLength, $"{line.Length}: {line}");
        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('\n', line);
        Assert.Contains($"{new string('n', 30)}  {new string('m', ScriptFailureBroadcast.MaxNameLength - 33)}\u2026 (", line);
        Assert.Contains(" at 3:7: first second x", line);
        Assert.EndsWith("\u2026", line);
    }

    [Fact]
    public void ShortNameAndMessage_AreSentWhole()
    {
        var spawner = NewSpawner();
        spawner.Name = "crypt";

        ScriptFailureBroadcast.Report(spawner, ScriptKind.EntrySpawn, 1, 2, "boom");

        var line = Assert.Single(_lines);
        Assert.StartsWith("[ModernSpawner] crypt (", line);
        Assert.EndsWith("EntrySpawn failed at 1:2: boom", line);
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
