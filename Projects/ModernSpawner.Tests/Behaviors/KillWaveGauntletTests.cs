using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Behaviors;

/// <summary>
/// The sample <see cref="KillWaveGauntlet" /> on live spawners: its settings, the wave and boss chain driven by
/// kills and the timer wheel, the trigger and script entry points, and what a reattach or a world load resets.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class KillWaveGauntletTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);
    private static readonly TimeSpan WaveDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<Mobile> _mobiles = [];
    private readonly List<Item> _items = [];
    private readonly Mobile _gm;
    private readonly TimerWheelScope _wheel = new();

    public KillWaveGauntletTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        _gm = new PlayerMobile { Name = "gm", AccessLevel = AccessLevel.GameMaster };
        _mobiles.Add(_gm);
    }

    public void Dispose()
    {
        foreach (var spawner in _spawners)
        {
            if (spawner.Deleted)
            {
                continue;
            }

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

        foreach (var item in _items)
        {
            item.Delete();
        }

        _wheel.Dispose();
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    /// <summary>A controller: subgroup 1 holds two rabbits, subgroup 2 one; its own cycles are vetoed.</summary>
    private ModernSpawner PlaceController()
    {
        var spawner = new ModernSpawner(10, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10));
        spawner.MoveToWorld(Home, Map.Felucca);
        _spawners.Add(spawner);
        spawner.AddModernEntry("Rabbit", maxCount: 2).Subgroup = 1;
        spawner.AddModernEntry("Rabbit", maxCount: 1).Subgroup = 2;
        spawner.AddTriggerDefinition("proximity:8:true:false:0:0");
        spawner.TriggerActivated = true;
        return spawner;
    }

    private ModernSpawner PlaceBoss()
    {
        var boss = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        boss.MoveToWorld(new Point3D(Home.X + 5, Home.Y, 0), Map.Felucca);
        boss.Running = false;
        _spawners.Add(boss);
        return boss;
    }

    private KillWaveGauntlet Attach(ModernSpawner spawner, string settings)
    {
        Assert.True(spawner.TrySetBehavior("KillWaveGauntlet", settings, _gm, out var error), error);
        Assert.True(
            spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "cancel()", _gm, out var errors),
            errors.Count > 0 ? errors[0].ToString() : ""
        );
        return Assert.IsType<KillWaveGauntlet>(spawner.Behavior);
    }

    private static string Settings(int waves, params ModernSpawner[] bosses)
    {
        var text = $"waves {waves} waveDelay {WaveDelay.TotalSeconds} cooldown {Cooldown.TotalSeconds}";
        if (bosses.Length == 0)
        {
            return text;
        }

        var serials = new string[bosses.Length];
        for (var i = 0; i < bosses.Length; i++)
        {
            serials[i] = bosses[i].Serial.ToString();
        }

        return $"{text} bosses {string.Join(",", serials)}";
    }

    private void Trigger(ModernSpawner spawner)
    {
        var player = new PlayerMobile { Name = "Walker", Player = true };
        _mobiles.Add(player);
        player.MoveToWorld(new Point3D(Home.X + 3, Home.Y, 0), Map.Felucca);

        Assert.True(spawner.EnqueuePendingForTest(spawner.TriggerDefinitions[0].Id, player.Serial));
        spawner.OnTick();
    }

    private static List<BaseCreature> Alive(ModernSpawner spawner, int subgroup)
    {
        var alive = new List<BaseCreature>();
        foreach (var entry in spawner.ModernEntries)
        {
            if (entry.Subgroup != subgroup)
            {
                continue;
            }

            foreach (var spawned in entry.Spawned)
            {
                if (spawned is BaseCreature { Deleted: false } creature)
                {
                    alive.Add(creature);
                }
            }
        }

        return alive;
    }

    private static BaseCreature AliveBoss(ModernSpawner boss)
    {
        var alive = Alive(boss, 0);
        return Assert.Single(alive);
    }

    private static void Kill(BaseCreature creature)
    {
        creature.Kill();
        creature.Corpse?.Delete();
    }

    /// <summary>An item serial nothing holds: one the world handed out and that was freed again.</summary>
    private static Serial UnusedItemSerial()
    {
        var item = new Item(0x1F14);
        var serial = item.Serial;
        item.Delete();
        Assert.Null(World.FindItem(serial));
        return serial;
    }

    private static bool Evaluate(ModernSpawner spawner, string condition) =>
        ScriptRunner.EvaluateCondition(
            ScriptCompiler.Compile(condition, ScriptKind.EntryCondition, "KillWaveGauntlet"), spawner, null, null
        );

    [Fact]
    public void Settings_Validation()
    {
        var spawner = PlaceController();

        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", "waves 0", _gm, out var error));
        Assert.Equal("waves must be 1 or more", error);

        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", "", _gm, out error));
        Assert.Equal("waves must be 1 or more", error);

        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", "waves 21", _gm, out error));
        Assert.Equal("waves must be 20 or fewer", error);

        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", "waves 2 bosses 0x1", _gm, out error));
        Assert.Contains("0x00000001", error);

        var plain = new Item(0x1F14);
        _items.Add(plain);
        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", $"waves 2 bosses {plain.Serial}", _gm, out error));
        Assert.Contains(plain.Serial.ToString(), error);

        var boss = PlaceBoss();
        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", $"waves 2 bosses {boss.Serial},{boss.Serial}", _gm, out error));
        Assert.Contains("more than once", error);

        var eleven = new ModernSpawner[11];
        for (var i = 0; i < eleven.Length; i++)
        {
            eleven[i] = PlaceBoss();
        }

        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", Settings(1, eleven), _gm, out error));
        Assert.Equal("at most 10 bosses", error);

        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", "waves 1 waveDelay soon", _gm, out error));
        Assert.Equal("waveDelay must be a number of seconds", error);

        Assert.False(spawner.TrySetBehavior("KillWaveGauntlet", $"waves 1 bosses {spawner.Serial}", _gm, out error));
        Assert.Equal($"bosses: {spawner.Serial} is the gauntlet's own spawner", error);

        Assert.True(spawner.TrySetBehavior("KillWaveGauntlet", Settings(1, eleven[..10]), _gm, out error), error);
        Assert.Equal(10, Assert.IsType<KillWaveGauntlet>(spawner.Behavior).BossCount);

        // A serial that names nothing (a boss deleted before a restart) is accepted and dropped on attach.
        var missing = UnusedItemSerial();
        Assert.True(spawner.TrySetBehavior("KillWaveGauntlet", $"waves 1 bosses {missing},{boss.Serial}", _gm, out error), error);
        Assert.Equal(1, Assert.IsType<KillWaveGauntlet>(spawner.Behavior).BossCount);
        Assert.Equal(1, boss.SpawnedDeathSubscriberCount);
    }

    [Fact]
    public void Gauntlet_RunsWavesInOrder()
    {
        var spawner = PlaceController();
        var gauntlet = Attach(spawner, Settings(2));
        Assert.Equal(GauntletStage.Idle, gauntlet.Stage);
        Assert.True(Evaluate(spawner, "gauntletWave() == 0"));
        Assert.True(Evaluate(spawner, "gauntletStage() == \"idle\""));

        Trigger(spawner);

        Assert.Equal(GauntletStage.Wave, gauntlet.Stage);
        Assert.Equal(1, gauntlet.Wave);
        var wave1 = Alive(spawner, 1);
        Assert.Equal(2, wave1.Count);
        Assert.Empty(Alive(spawner, 2));
        Assert.True(Evaluate(spawner, "gauntletStage() == \"wave\""));

        Kill(wave1[0]);
        TimerWheelScope.Advance(WaveDelay);
        Assert.Equal(1, gauntlet.Wave);
        Assert.Empty(Alive(spawner, 2));

        Kill(wave1[1]);
        Assert.Equal(1, gauntlet.Wave);
        TimerWheelScope.Advance(WaveDelay);

        Assert.Equal(2, gauntlet.Wave);
        Assert.Single(Alive(spawner, 2));
        Assert.True(Evaluate(spawner, "gauntletWave() == 2"));
    }

    [Fact]
    public void Gauntlet_BossChain_ThenCooldown_ThenIdle()
    {
        var spawner = PlaceController();
        var boss1 = PlaceBoss();
        var boss2 = PlaceBoss();
        var gauntlet = Attach(spawner, Settings(1, boss1, boss2));

        Trigger(spawner);
        foreach (var rabbit in Alive(spawner, 1))
        {
            Kill(rabbit);
        }

        Assert.Empty(boss1.Spawned);
        TimerWheelScope.Advance(WaveDelay);

        Assert.Equal(GauntletStage.Boss, gauntlet.Stage);
        Assert.True(Evaluate(spawner, "gauntletStage() == \"boss\""));
        Assert.True(Evaluate(spawner, "gauntletWave() == 0"));
        Assert.Empty(boss2.Spawned);

        Kill(AliveBoss(boss1));

        Assert.Equal(GauntletStage.Boss, gauntlet.Stage);
        Kill(AliveBoss(boss2));

        Assert.Equal(GauntletStage.Cooldown, gauntlet.Stage);
        Assert.True(Evaluate(spawner, "gauntletStage() == \"cooldown\""));

        // Triggers during the cooldown do nothing.
        Trigger(spawner);
        Assert.Equal(GauntletStage.Cooldown, gauntlet.Stage);
        Assert.Empty(Alive(spawner, 1));

        TimerWheelScope.Advance(Cooldown);
        Assert.Equal(GauntletStage.Idle, gauntlet.Stage);
        Assert.True(Evaluate(spawner, "gauntletStage() == \"idle\""));

        Trigger(spawner);
        Assert.Equal(GauntletStage.Wave, gauntlet.Stage);
        Assert.Equal(2, Alive(spawner, 1).Count);
    }

    [Fact]
    public void Gauntlet_DeletedBossSkipped()
    {
        var spawner = PlaceController();
        var boss1 = PlaceBoss();
        var boss2 = PlaceBoss();
        var boss3 = PlaceBoss();
        var gauntlet = Attach(spawner, Settings(1, boss1, boss2, boss3));

        // Deleted before the chain reaches it: skipped outright.
        boss1.Delete();

        Trigger(spawner);
        foreach (var rabbit in Alive(spawner, 1))
        {
            Kill(rabbit);
        }

        TimerWheelScope.Advance(WaveDelay);
        Assert.Equal(GauntletStage.Boss, gauntlet.Stage);
        AliveBoss(boss2);

        // Deleted while its boss is alive: no death ever comes, so the stall check moves the chain on.
        boss2.Delete();
        Assert.Equal(GauntletStage.Boss, gauntlet.Stage);
        TimerWheelScope.Advance(KillWaveGauntlet.StallCheckInterval);

        Assert.Equal(GauntletStage.Boss, gauntlet.Stage);
        Kill(AliveBoss(boss3));
        Assert.Equal(GauntletStage.Cooldown, gauntlet.Stage);

        // The deleted spawners' subscriptions go with the detach.
        Assert.True(spawner.TrySetBehavior(null, null, _gm, out var error), error);
        Assert.Equal(0, boss3.SpawnedDeathSubscriberCount);
    }

    [Fact]
    public void Gauntlet_WaveRemovedWithoutDeath_StallCheckAdvances()
    {
        var spawner = PlaceController();
        var gauntlet = Attach(spawner, Settings(2));

        Trigger(spawner);
        foreach (var rabbit in Alive(spawner, 1))
        {
            rabbit.Delete();
        }

        TimerWheelScope.Advance(KillWaveGauntlet.StallCheckInterval);
        Assert.Equal(1, gauntlet.Wave);
        TimerWheelScope.Advance(WaveDelay);

        Assert.Equal(2, gauntlet.Wave);
        Assert.Single(Alive(spawner, 2));
    }

    [Fact]
    public void Gauntlet_WaveThatPlacesNothing_ClearsAtOnce()
    {
        var spawner = PlaceController();
        spawner.ModernEntries[0].Disabled = true;
        var gauntlet = Attach(spawner, Settings(2));

        Assert.True(gauntlet.Start());

        Assert.Equal(1, gauntlet.Wave);
        Assert.Empty(Alive(spawner, 1));
        TimerWheelScope.Advance(WaveDelay);

        Assert.Equal(2, gauntlet.Wave);
        Assert.Single(Alive(spawner, 2));
    }

    [Fact]
    public void Gauntlet_ControllerDeletedMidRun_TearsDown()
    {
        var spawner = PlaceController();
        var boss = PlaceBoss();
        var gauntlet = Attach(spawner, Settings(1, boss));

        Trigger(spawner);
        Assert.Equal(1, boss.SpawnedDeathSubscriberCount);

        // The wave is cleared, so the delay to the boss is pending when the controller goes.
        foreach (var rabbit in Alive(spawner, 1))
        {
            Kill(rabbit);
        }

        spawner.Delete();

        Assert.Equal(GauntletStage.Idle, gauntlet.Stage);
        Assert.Equal(0, boss.SpawnedDeathSubscriberCount);

        // Neither the stall check nor a wave delay outlives the controller.
        TimerWheelScope.Advance(KillWaveGauntlet.StallCheckInterval + WaveDelay);
        TimerWheelScope.Advance(KillWaveGauntlet.StallCheckInterval + WaveDelay);
        Assert.Equal(GauntletStage.Idle, gauntlet.Stage);
        Assert.Empty(boss.Spawned);
    }

    [Fact]
    public void Gauntlet_TriggerWhileRunning_Ignored()
    {
        var spawner = PlaceController();
        var gauntlet = Attach(spawner, Settings(2));

        Trigger(spawner);
        var wave1 = Alive(spawner, 1);
        Kill(wave1[0]);

        Trigger(spawner);

        Assert.Equal(GauntletStage.Wave, gauntlet.Stage);
        Assert.Equal(1, gauntlet.Wave);
        Assert.Single(Alive(spawner, 1));
        Assert.Empty(Alive(spawner, 2));
    }

    [Fact]
    public void Gauntlet_StartGauntletFromScript()
    {
        var spawner = PlaceController();
        var gauntlet = Attach(spawner, Settings(1));
        var start = ScriptCompiler.Compile("if startGauntlet() then spawner.Notes = \"started\" else spawner.Notes = \"refused\" end", ScriptKind.Activate, "KillWaveGauntlet");
        Assert.True(start.IsValid, start.Errors.Count > 0 ? start.Errors[0].ToString() : "");

        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(start, spawner, null, null, null));
        Assert.Equal("started", spawner.Notes);
        Assert.Equal(GauntletStage.Wave, gauntlet.Stage);
        Assert.Equal(2, Alive(spawner, 1).Count);

        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(start, spawner, null, null, null));
        Assert.Equal("refused", spawner.Notes);
        Assert.Equal(2, Alive(spawner, 1).Count);
    }

    [Fact]
    public void Gauntlet_Reattach_ResetsToIdle_AndClearsWaveSpawns()
    {
        var spawner = PlaceController();
        spawner.AddModernEntry("Rabbit", maxCount: 1).Subgroup = 3;
        var gauntlet = Attach(spawner, Settings(2));

        Trigger(spawner);
        Assert.Equal(2, Alive(spawner, 1).Count);
        spawner.FillSubgroup(3);

        Assert.True(spawner.TrySetBehavior("KillWaveGauntlet", Settings(2), _gm, out var error), error);
        var reattached = Assert.IsType<KillWaveGauntlet>(spawner.Behavior);

        Assert.NotSame(gauntlet, reattached);
        Assert.Equal(GauntletStage.Idle, reattached.Stage);
        Assert.Empty(Alive(spawner, 1));
        Assert.Single(Alive(spawner, 3)); // outside 1..N: not the gauntlet's

        // The old instance's timers are gone with it.
        TimerWheelScope.Advance(KillWaveGauntlet.StallCheckInterval + WaveDelay);
        Assert.Equal(GauntletStage.Idle, reattached.Stage);
        Assert.Empty(Alive(spawner, 2));
    }

    [Fact]
    public void Gauntlet_BossRefsResolveAfterWorldLoad()
    {
        var spawner = PlaceController();
        var boss1 = PlaceBoss();
        var boss2 = PlaceBoss();
        Attach(spawner, Settings(1, boss1, boss2));

        var writer = new BufferWriter(true);
        spawner.Serialize(writer);
        var bytes = writer.Buffer.AsSpan(0, (int)writer.Position).ToArray();

        // The world reads the controller before its bosses exist; they attach only once loading is done.
        Assert.True(spawner.TrySetBehavior(null, null, _gm, out var error), error);
        var loaded = new ModernSpawner(UnusedItemSerial());
        _spawners.Add(loaded);
        loaded.Deserialize(new BufferReader(bytes));
        Assert.Null(loaded.Behavior);

        loaded.OnWorldLoaded();

        var gauntlet = Assert.IsType<KillWaveGauntlet>(loaded.Behavior);
        Assert.Equal(1, boss1.SpawnedDeathSubscriberCount);
        Assert.Equal(1, boss2.SpawnedDeathSubscriberCount);

        gauntlet.Start();
        foreach (var rabbit in Alive(loaded, 1))
        {
            Kill(rabbit);
        }

        TimerWheelScope.Advance(WaveDelay);
        Kill(AliveBoss(boss1));
        Kill(AliveBoss(boss2));

        Assert.Equal(GauntletStage.Cooldown, gauntlet.Stage);
    }
}
