using System;
using System.Collections.Generic;
using Server.Accounting;
using Server.Accounting.Security;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.Spawners;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests;

/// <summary>
/// The per-entry condition (ruling P1): a pure script evaluated in <c>OnBeforeSpawn</c> before every attempt to
/// spawn from the entry. False, a runtime failure or an invalid stored source (P2) skips the attempt like any
/// failed placement: nothing spawns, the entry's flags stay <see cref="EntryFlags.None" /> and it backs off.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class EntryConditionTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(30);

    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<Mobile> _mobiles = [];
    private readonly List<Account> _accounts = [];
    private readonly List<string> _lines = [];

    public EntryConditionTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        SpawnerAudit.TestSink = _lines.Add;

        // The fixture does not configure account security; a cheap algorithm lets the tests build accounts.
        if (AccountSecurity.CurrentAlgorithm == PasswordProtectionAlgorithm.None)
        {
            AccountSecurity.CurrentAlgorithm = PasswordProtectionAlgorithm.SHA2;
        }
    }

    public void Dispose()
    {
        SpawnerAudit.TestSink = null;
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

        foreach (var mobile in _mobiles)
        {
            mobile.Delete();
        }

        foreach (var account in _accounts)
        {
            account.Delete();
        }
    }

    private ModernSpawner Place(int count = 1, params ReadOnlySpan<string> names)
    {
        var spawner = new ModernSpawner(count, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, names);
        spawner.MoveToWorld(Home, Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private Mobile NewGameMaster(string username)
    {
        var account = new Account($"{username}-{Guid.NewGuid():N}", "hunter2");
        _accounts.Add(account);

        var mobile = new PlayerMobile { Name = username, AccessLevel = AccessLevel.GameMaster };
        mobile.Account = account;
        _mobiles.Add(mobile);
        return mobile;
    }

    private static string EditorOf(Mobile mobile) => $"{mobile.Account.Username}/{mobile.Serial}";

    private ModernSpawnerEntry RabbitWithCondition(string condition, out ModernSpawner spawner)
    {
        spawner = Place(1, "Rabbit");
        var entry = spawner.ModernEntries[0];
        Assert.True(entry.TrySetScript(EntryScriptHook.Condition, condition, NewGameMaster("cond"), out var errors),
            errors.Count > 0 ? errors[0].ToString() : "no errors");
        return entry;
    }

    [Fact]
    public void Condition_False_SkipsEntry()
    {
        var entry = RabbitWithCondition("false", out var spawner);
        entry.MinDelay = TimeSpan.FromMinutes(5);

        var now = Core.Now;
        spawner.Spawn();

        Assert.Empty(spawner.Spawned);
        Assert.Equal(EntryFlags.None, entry.Valid);
        var minDelay = entry.EffectiveMinDelay;
        Assert.Equal(now + (minDelay < FailureBackoff ? minDelay : FailureBackoff), entry.NextEligible);
    }

    [Fact]
    public void Condition_True_Spawns()
    {
        // spawner.Count is the spawner's maximum (1 here), so the condition holds.
        RabbitWithCondition("spawner.Count == 1", out var spawner);

        spawner.Spawn();

        Assert.Single(spawner.Spawned);
    }

    [Fact]
    public void Condition_ReadsEntryRoot()
    {
        var entry = RabbitWithCondition("entry.SpawnedMaxCount > 1", out var spawner);
        Assert.Equal(1, entry.SpawnedMaxCount);

        spawner.Spawn();

        Assert.Empty(spawner.Spawned);
    }

    [Fact]
    public void Condition_NilTrigMob_OnTimedSpawn_SkipsAndDoesNotThrow()
    {
        RabbitWithCondition("trigMob.Karma < 0", out var spawner);

        var exception = Record.Exception(() => spawner.Spawn());

        Assert.Null(exception);
        Assert.Empty(spawner.Spawned);
    }

    [Fact]
    public void Condition_FailsAtRunTime_SkipsBacksOffAndBroadcastsOnce()
    {
        var broadcast = new List<string>();
        ScriptFailureBroadcast.ResetForTests();
        ScriptFailureBroadcast.TestSink = broadcast.Add;
        ScriptFailureBroadcast.Clock = static () => 1_000_000;
        try
        {
            // trigMob is nil on a manual spawn, so reading through it fails the condition at run time.
            var entry = RabbitWithCondition("trigMob.Karma < 0", out var spawner);
            entry.MinDelay = TimeSpan.FromMinutes(5);

            var now = Core.Now;
            spawner.Spawn();

            Assert.Empty(spawner.Spawned);
            Assert.Equal(EntryFlags.None, entry.Valid);
            var minDelay = entry.EffectiveMinDelay;
            Assert.Equal(now + (minDelay < FailureBackoff ? minDelay : FailureBackoff), entry.NextEligible);

            var line = Assert.Single(broadcast);
            Assert.Contains(spawner.Serial.ToString(), line);
            Assert.Contains("EntryCondition failed at 1:", line);
        }
        finally
        {
            ScriptFailureBroadcast.ResetForTests();
        }
    }

    [Fact]
    public void Condition_InvalidImported_SkipsEntry()
    {
        var spawner = Place(1, "Rabbit");
        var entry = spawner.ModernEntries[0];

        entry.SetScriptFromImport(EntryScriptHook.Condition, "not (", null);
        Assert.False(entry.GetScript(EntryScriptHook.Condition).IsValid);

        spawner.Spawn();
        Assert.Empty(spawner.Spawned);

        // Clearing it opens the entry again.
        entry.SetScriptFromImport(EntryScriptHook.Condition, null, null);
        spawner.Spawn();
        Assert.Single(spawner.Spawned);
    }

    [Fact]
    public void Condition_AppliesToScriptSubgroupSpawn()
    {
        var entry = RabbitWithCondition("false", out var spawner);
        entry.Subgroup = 2;
        var spawnTwo = ScriptCompiler.Compile("spawn(2)", ScriptKind.Activate);
        Assert.True(spawnTwo.IsValid);

        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(spawnTwo, spawner, null, null, null));
        Assert.Empty(spawner.Spawned);

        // The same script spawns once the condition is cleared, so the condition is what held it back.
        entry.SetScriptFromImport(EntryScriptHook.Condition, null, null);
        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(spawnTwo, spawner, null, null, null));
        Assert.Single(spawner.Spawned);
    }

    [Fact]
    public void Condition_RejectsActionsAndTarget()
    {
        var spawner = Place(1, "Rabbit");
        var entry = spawner.ModernEntries[0];
        var gm = NewGameMaster("pure");

        Assert.False(entry.TrySetScript(EntryScriptHook.Condition, "cancel()", gm, out var errors));
        Assert.NotEmpty(errors);
        Assert.False(entry.TrySetScript(EntryScriptHook.Condition, "target.Hue > 0", gm, out errors));
        Assert.NotEmpty(errors);
        Assert.Null(entry.GetScriptSource(EntryScriptHook.Condition));
    }

    [Fact]
    public void Condition_Save_IsAuditedAsEntryCondition()
    {
        var spawner = Place(1, "Rabbit");
        var gm = NewGameMaster("audit");

        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Condition, "true", gm, out _));

        var line = Assert.Single(_lines);
        Assert.Contains("changed script 'EntryCondition'", line);
        Assert.DoesNotContain("EntryDeath", line);
        Assert.Equal(EditorOf(gm), spawner.ModernEntries[0].GetScriptEditor(EntryScriptHook.Condition));
    }

    [Fact]
    public void Condition_CopiedByDupe()
    {
        var gm = NewGameMaster("dupe");
        var spawner = Place(1, "Rabbit");
        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Condition, "entry.Subgroup == 0", gm, out _));

        var copy = new ModernSpawner();
        _spawners.Add(copy);
        spawner.Dupe(copy);

        var clone = Assert.Single(copy.ModernEntries);
        Assert.Equal("entry.Subgroup == 0", clone.GetScriptSource(EntryScriptHook.Condition));
        Assert.Equal(EditorOf(gm), clone.GetScriptEditor(EntryScriptHook.Condition));
    }

    [Fact]
    public void Condition_Binary_RoundTrip_CarriesSourceAndEditor()
    {
        var gm = NewGameMaster("binary");
        var spawner = Place(1, "Rabbit");
        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Condition, "entry.Subgroup == 0", gm, out _));

        var writer = new BufferWriter(true);
        spawner.Serialize(writer);
        var bytes = writer.Buffer.AsSpan(0, (int)writer.Position).ToArray();

        var loaded = new ModernSpawner((Serial)0x40004260u);
        _spawners.Add(loaded);
        loaded.Deserialize(new BufferReader(bytes));

        var entry = loaded.ModernEntries[0];
        Assert.Equal("entry.Subgroup == 0", entry.GetScriptSource(EntryScriptHook.Condition));
        Assert.Equal(EditorOf(gm), entry.GetScriptEditor(EntryScriptHook.Condition));
        Assert.True(entry.GetScript(EntryScriptHook.Condition).IsValid);
    }

    [Fact]
    public void Condition_OwnJson_RoundTrip_CarriesSourceAndEditor()
    {
        var gm = NewGameMaster("json");
        var spawner = Place(1, "Rabbit");
        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Condition, "entry.Subgroup == 0", gm, out _));

        var json = SpawnerJsonExporter.ToJson(spawner);
        Assert.Contains("\"condition\"", json);

        var restored = SpawnerJsonImporter.CreateSpawner(SpawnerJsonImporter.FromJson(json), Map.Felucca);
        _spawners.Add(restored);

        var entry = restored.ModernEntries[0];
        Assert.Equal("entry.Subgroup == 0", entry.GetScriptSource(EntryScriptHook.Condition));
        Assert.Equal($"import:{EditorOf(gm)}", entry.GetScriptEditor(EntryScriptHook.Condition));
    }
}
