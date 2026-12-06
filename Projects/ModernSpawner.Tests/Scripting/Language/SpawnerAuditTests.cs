using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Server.Items;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>Audit logging (spec §5.7): which script events are logged, and what each line carries.</summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnerAuditTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);

    private static readonly string Bs = ((char)92).ToString();

    private readonly ModernSpawner _spawner;
    private readonly List<IEntity> _created = [];
    private readonly List<string> _lines = [];

    public SpawnerAuditTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        SpawnerAudit.TestSink = _lines.Add;
        _spawner = new ModernSpawner(4, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit", "Bird");
        _spawner.MoveToWorld(Home, Map.Felucca);
    }

    public void Dispose()
    {
        SpawnerAudit.TestSink = null;
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();

        foreach (var spawned in new List<ISpawnable>(_spawner.Spawned.Keys))
        {
            spawned.Delete();
        }

        _spawner.Delete();

        foreach (var entity in _created)
        {
            switch (entity)
            {
                case Mobile m:
                    {
                        m.Delete();
                        break;
                    }
                case Item i:
                    {
                        i.Delete();
                        break;
                    }
            }
        }
    }

    private PlayerMobile NewPlayer()
    {
        var player = new PlayerMobile { Name = "Audited", Player = true };
        _created.Add(player);
        player.AddItem(new Backpack());
        player.MoveToWorld(Home, Map.Felucca);
        return player;
    }

    private BaseCreature NewCreature()
    {
        var creature = new Rabbit();
        _created.Add(creature);
        creature.AddItem(new Backpack());
        creature.MoveToWorld(Home, Map.Felucca);
        return creature;
    }

    private void Run(string source, Mobile trigMob, IEntity target = null)
    {
        var script = ScriptCompiler.Compile(source, ScriptKind.EntrySpawn);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? script.Errors[0].ToString() : "no errors");
        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(script, _spawner, null, target, trigMob));
    }

    [Fact]
    public void Give_ToPlayer_IsLogged_WithEditorAndSpawner()
    {
        var player = NewPlayer();

        Run("give(trigMob, \"Key\")", player);

        var line = Assert.Single(_lines);
        Assert.Contains("give", line);
        Assert.Contains(_spawner.Serial.ToString(), line);
        Assert.Contains("EntrySpawn", line);
        Assert.Contains("editor unknown", line);
        Assert.Contains(player.Serial.ToString(), line);
        Assert.Contains("Audited", line);
        Assert.Contains("Key", line);
    }

    [Fact]
    public void Add_ToSpawnedCreature_NotLogged_ByDefault()
    {
        var creature = NewCreature();
        var player = NewPlayer();

        Run("add(target, \"Key\")", player, creature);

        Assert.Empty(_lines);
    }

    [Fact]
    public void Add_ToSpawnedCreature_Logged_WhenLogAllActions()
    {
        ModernSpawnerAccess.SetForTests(logAllActions: true);
        var creature = NewCreature();
        var player = NewPlayer();

        Run("add(target, \"Key\")", player, creature);

        var line = Assert.Single(_lines);
        Assert.Contains("add", line);
        Assert.Contains(creature.Serial.ToString(), line.Split("subject")[1]);
    }

    [Fact]
    public void PlayerPropertyWrite_IsLogged()
    {
        var player = NewPlayer();

        Run("trigMob.Hue = 5", player);

        var line = Assert.Single(_lines);
        Assert.Contains("set", line);
        Assert.Contains("Hue", line);
        Assert.Contains(player.Serial.ToString(), line);
    }

    [Fact]
    public void SetOn_Player_IsLogged()
    {
        var player = NewPlayer();

        Run("local p = trigMob\nsetOn(p, \"Hue\", 6)", player);

        var line = Assert.Single(_lines);
        Assert.StartsWith("script set:", line);
        Assert.Contains("Hue", line);
        Assert.Contains(player.Serial.ToString(), line);
    }

    [Fact]
    public void CreaturePropertyWrite_NotLogged()
    {
        var creature = NewCreature();

        Run("target.Hue = 5", null, creature);

        Assert.Empty(_lines);
    }

    [Fact]
    public void Take_FromPlayer_AndDelete_AreLogged()
    {
        var player = NewPlayer();
        var creature = NewCreature();
        player.Backpack.DropItem(new Key());

        Run("take(trigMob, \"Key\")", player);
        Run("delete(target)", player, creature);

        Assert.Equal(2, _lines.Count);
        Assert.Contains("take", _lines[0]);
        Assert.Contains("took 1", _lines[0]);
        Assert.Contains("delete", _lines[1]);
    }

    [Fact]
    public void ScriptChanged_LogsBothSourcesInFull()
    {
        SpawnerAudit.ScriptChanged(null, _spawner, "EntrySpawn", "give(a)\nadd(b)", "give(c)\r\nadd(d)");

        var line = Assert.Single(_lines);
        Assert.DoesNotContain('\n', line);
        Assert.Contains("give(a)\\nadd(b)", line);
        Assert.Contains("give(c)\\r\\nadd(d)", line);
        Assert.Contains(_spawner.Serial.ToString(), line);
        Assert.Contains("EntrySpawn", line);
    }

    [Fact]
    public void Say_OnPlayer_IsLogged_AndForgedNewlineStaysOneLine()
    {
        var player = NewPlayer();

        Run("say(trigMob, \"x" + Bs + "nFAKE: line\")", player);

        var line = Assert.Single(_lines);
        Assert.StartsWith("script say:", line);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        Assert.Contains("x" + Bs + "nFAKE", line);
    }

    [Fact]
    public void Freeze_OnPlayer_IsLogged()
    {
        var player = NewPlayer();

        Run("freeze(trigMob, 1)", player);

        var line = Assert.Single(_lines);
        Assert.StartsWith("script freeze:", line);
        Assert.Contains(player.Serial.ToString(), line);
    }

    [Theory]
    [InlineData("broadcast(\"hi\", 1000)", "range 64")]
    [InlineData("sound(0x1E5, 1000)", "range 64")]
    [InlineData("broadcast(\"hi\", 30)", "range 30")]
    public void Broadcast_And_Sound_Range_IsClampedTo64(string source, string expected)
    {
        ModernSpawnerAccess.SetForTests(logAllActions: true);

        Run(source, null);

        Assert.Contains(expected, Assert.Single(_lines));
    }

    [Fact]
    public void Msg_OnPlayer_NotLogged_ByDefault()
    {
        var player = NewPlayer();

        Run("msg(\"hello\")", player);

        Assert.Empty(_lines);
    }

    [Fact]
    public void PropertyWrite_OnItemHeldByPlayer_ThroughLink_IsLogged()
    {
        var player = NewPlayer();
        var creature = NewCreature();
        creature.Controlled = true;
        creature.ControlMaster = player;

        Run("target.ControlMaster.Backpack.Hue = 5", null, creature);

        var line = Assert.Single(_lines);
        Assert.StartsWith("script set:", line);
        Assert.Contains("Hue", line);
    }

    [Fact]
    public void PropertyWrite_NestedRunInLeafSetter_DoesNotBlameTheOuterWrite()
    {
        // The nested write walks through a player; the outer write touches none. The nested run must not leave
        // its player link behind for the outer write to be logged against.
        var player = NewPlayer();
        var creature = NewCreature();
        creature.Controlled = true;
        creature.ControlMaster = player;
        var outer = new NestedWriteTestMobile();
        _created.Add(outer);

        var nested = ScriptCompiler.Compile("target.ControlMaster.Backpack.Hue = 5", ScriptKind.EntrySpawn);
        NestedWriteTestMobile.NestedAction = () => ScriptRunner.Run(nested, _spawner, null, creature, null);
        try
        {
            Run("target.NestedWrite = 1", null, outer);
        }
        finally
        {
            NestedWriteTestMobile.NestedAction = null;
        }

        var line = Assert.Single(_lines);
        Assert.Contains("Backpack.Hue", line);
    }

    [Fact]
    public void Escape_HandlesQuotesBackslashesAndControlCharacters()
    {
        Assert.Equal("a" + Bs + "'b" + Bs + Bs + "c" + Bs + "r" + Bs + "n" + Bs + "u0001", SpawnerAudit.Escape("a'b" + Bs + "c" + (char)13 + (char)10 + (char)1));
    }

    [Fact]
    public void ScriptChanged_QuoteAndNewline_StaysOneUnambiguousLine()
    {
        SpawnerAudit.ScriptChanged(null, _spawner, "EntrySpawn", "a' new='x" + (char)10 + "b", "ok");

        var line = Assert.Single(_lines);
        Assert.DoesNotContain('\n', line);
        Assert.Contains("old='a" + Bs + "' new=" + Bs + "'x" + Bs + "nb' new='ok'", line);
    }
}

/// <summary>A mobile whose script-writable property runs a nested script from its setter (final review M3).</summary>
public class NestedWriteTestMobile : Mobile
{
    public static Action NestedAction { get; set; }

    [CommandProperty(AccessLevel.GameMaster)]
    public int NestedWrite
    {
        get => 0;
        set => NestedAction?.Invoke();
    }
}
