using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Behaviors;

/// <summary>
/// A behaviour on a live spawner: attaching and detaching through the checked setter and the import path, the
/// lifecycle callbacks and their order against the Tier-1 scripts, <see cref="ModernSpawner.SpawnedDeath" />,
/// and what survives a dupe, a delete and a binary round trip.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnerBehaviorLifecycleTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);

    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<Mobile> _mobiles = [];
    private readonly List<string> _audit = [];
    private readonly Mobile _gm;

    public SpawnerBehaviorLifecycleTests()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(RecordingBehavior)));
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        SpawnerAudit.TestSink = _audit.Add;

        _gm = NewMobile("gm", AccessLevel.GameMaster);
        RecordingBehavior.Editor = _gm;
    }

    public void Dispose()
    {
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

        RecordingBehavior.Editor = null;
        SpawnerAudit.TestSink = null;
        ModernSpawnerAccess.SetForTests();
        SpawnerBehaviors.UnregisterForTests(RecordingBehavior.Name);
        ScriptCompiler.ClearCache();
    }

    private ModernSpawner Place(int count = 1)
    {
        var spawner = new ModernSpawner(count, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(Home, Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private Mobile NewMobile(string name, AccessLevel level)
    {
        var mobile = new PlayerMobile { Name = name, AccessLevel = level };
        _mobiles.Add(mobile);
        return mobile;
    }

    private RecordingBehavior Attach(ModernSpawner spawner, string settings = null)
    {
        Assert.True(spawner.TrySetBehavior(RecordingBehavior.Name, settings, _gm, out var error), error);
        return Assert.IsType<RecordingBehavior>(spawner.Behavior);
    }

    [Fact]
    public void TrySetBehavior_AttachesAndCallsOnAttached()
    {
        var spawner = Place();

        Assert.True(spawner.TrySetBehavior("recording", "waves 3", _gm, out var error));
        Assert.Null(error);

        var behavior = Assert.IsType<RecordingBehavior>(spawner.Behavior);
        Assert.Same(spawner, behavior.Spawner);
        Assert.Equal(RecordingBehavior.Name, spawner.BehaviorName);
        Assert.Equal("waves 3", spawner.BehaviorSettings);
        Assert.Equal(3, behavior.Waves);
        Assert.Equal(["OnAttached"], behavior.Log);
        Assert.Contains(_audit, line => line.Contains("changed behavior") && line.Contains($"new='{RecordingBehavior.Name}'"));
    }

    [Fact]
    public void TrySetBehavior_UnknownName_Refused_StateUnchanged()
    {
        var spawner = Place();
        var behavior = Attach(spawner, "waves 2");

        Assert.False(spawner.TrySetBehavior("NoSuch", "", _gm, out var error));

        Assert.Equal("unknown behaviour 'NoSuch'", error);
        Assert.Same(behavior, spawner.Behavior);
        Assert.Equal(RecordingBehavior.Name, spawner.BehaviorName);
        Assert.Equal("waves 2", spawner.BehaviorSettings);
        Assert.Equal(["OnAttached"], behavior.Log);
    }

    [Fact]
    public void TrySetBehavior_BelowAccessLevel_Refused()
    {
        var spawner = Place();
        var player = NewMobile("player", AccessLevel.Player);

        Assert.False(spawner.TrySetBehavior(RecordingBehavior.Name, null, player, out var error));
        Assert.Equal("access denied", error);
        Assert.Null(spawner.Behavior);
        Assert.Null(spawner.BehaviorName);

        Assert.False(spawner.TrySetBehavior(RecordingBehavior.Name, null, null, out error));
        Assert.Equal("access denied", error);
        Assert.Empty(_audit);
    }

    [Fact]
    public void TrySetBehavior_InvalidSettings_Refused_OldBehaviorStays()
    {
        var spawner = Place();
        var behavior = Attach(spawner, "waves 2");

        Assert.False(spawner.TrySetBehavior(RecordingBehavior.Name, "waves 0", _gm, out var error));
        Assert.Equal("waves must be 1 or more", error);

        Assert.False(spawner.TrySetBehavior(RecordingBehavior.Name, "waves", _gm, out error));
        Assert.Equal("'waves' has no value", error);

        Assert.Same(behavior, spawner.Behavior);
        Assert.Equal("waves 2", spawner.BehaviorSettings);
        Assert.Equal(["OnAttached"], behavior.Log);
    }

    [Fact]
    public void TrySetBehavior_Blank_DetachesAndClears()
    {
        var spawner = Place();
        var behavior = Attach(spawner, "waves 2");

        Assert.True(spawner.TrySetBehavior("  ", "waves 5", _gm, out var error), error);

        Assert.Null(spawner.Behavior);
        Assert.Null(spawner.BehaviorName);
        Assert.Null(spawner.BehaviorSettings);
        Assert.Equal(["OnAttached", "OnDetached"], behavior.Log);
        Assert.Contains(_audit, line => line.Contains($"old='{RecordingBehavior.Name}' new=''"));
    }

    [Fact]
    public void Callbacks_FireAfterTier1Script_InOrder()
    {
        var spawner = Place();
        var behavior = Attach(spawner);
        var entry = spawner.ModernEntries[0];

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, "record(\"script\")", _gm, out var errors), Describe(errors));
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Deactivate, "record(\"stop script\")", _gm, out errors), Describe(errors));
        spawner.Stop();
        Assert.Equal(["stop script", "OnStopped"], behavior.Log[^2..]);
        spawner.Start();
        Assert.Equal(["script", "OnStarted"], behavior.Log[^2..]);

        Assert.True(entry.TrySetScript(EntryScriptHook.Spawn, "record(\"spawn script\")", _gm, out errors), Describe(errors));
        spawner.Spawn();
        var rabbit = (BaseCreature)Assert.Single(spawner.Spawned).Key;
        Assert.Equal(["spawn script", "OnSpawned:Rabbit"], behavior.Log[^2..]);

        Assert.True(entry.TrySetScript(EntryScriptHook.Death, "record(\"death script\")", _gm, out errors), Describe(errors));
        spawner.SpawnedDeath += (s, e, spawned, killer) =>
        {
            Assert.Same(spawner, s);
            Assert.Same(entry, e);
            Assert.Same(rabbit, spawned);
            behavior.Log.Add("SpawnedDeath");
        };

        rabbit.Kill();

        Assert.Equal(["death script", "OnSpawnedDeath:Rabbit", "SpawnedDeath"], behavior.Log[^3..]);
        rabbit.Corpse?.Delete();
    }

    [Fact]
    public void OnTriggered_RunsOncePerTriggerCycle_EvenWhenVetoed()
    {
        var spawner = Place(3);
        spawner.AddTriggerDefinition("proximity:8:true:false:0:0");
        spawner.TriggerActivated = true;
        var behavior = Attach(spawner);
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "cancel()", _gm, out var errors), Describe(errors));

        var player = new PlayerMobile { Name = "Walker", Player = true };
        _mobiles.Add(player);
        player.MoveToWorld(new Point3D(Home.X + 3, Home.Y, 0), Map.Felucca);

        spawner.OnMovement(player, new Point3D(player.X + 1, player.Y, player.Z));

        Assert.Empty(spawner.Spawned);
        Assert.Equal(0, spawner.PendingCycleCount);
        Assert.Equal(["OnAttached", "OnTriggered:Walker"], behavior.Log);

        // A plain timer cycle is not a trigger cycle.
        spawner.OnTick();
        Assert.Equal(["OnAttached", "OnTriggered:Walker"], behavior.Log);
    }

    [Fact]
    public void OnTriggered_QueuedSlotSpentByTick_RunsOnce()
    {
        var spawner = Place(3);
        spawner.AddTriggerDefinition("proximity:8:true:false:0:0");
        spawner.TriggerActivated = true;
        var behavior = Attach(spawner);
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "cancel()", _gm, out var errors), Describe(errors));

        var player = new PlayerMobile { Name = "Walker", Player = true };
        _mobiles.Add(player);
        player.MoveToWorld(new Point3D(Home.X + 3, Home.Y, 0), Map.Felucca);

        Assert.True(spawner.EnqueuePendingForTest(spawner.TriggerDefinitions[0].Id, player.Serial));
        spawner.OnTick();

        Assert.Equal(0, spawner.PendingCycleCount);
        Assert.Empty(spawner.Spawned);
        Assert.Equal(["OnAttached", "OnTriggered:Walker"], behavior.Log);
    }

    [Fact]
    public void Delete_CallsOnDeletedOnly()
    {
        var spawner = Place();
        spawner.Stop();
        var behavior = Attach(spawner);

        spawner.Delete();

        Assert.Equal(["OnAttached", "OnDeleted"], behavior.Log);
        Assert.Null(spawner.Behavior);
    }

    [Fact]
    public void Dupe_GetsOwnInstanceAndSettings()
    {
        var spawner = Place();
        var behavior = Attach(spawner, "waves 4");
        Assert.Equal(1, spawner.SpawnedDeathSubscriberCount);

        var copy = new ModernSpawner();
        _spawners.Add(copy);
        spawner.Dupe(copy);

        var copied = Assert.IsType<RecordingBehavior>(copy.Behavior);
        Assert.NotSame(behavior, copied);
        Assert.Same(copy, copied.Spawner);
        Assert.Same(spawner, behavior.Spawner);
        Assert.Equal(RecordingBehavior.Name, copy.BehaviorName);
        Assert.Equal("waves 4", copy.BehaviorSettings);
        Assert.Equal(4, copied.Waves);
        Assert.Equal(["OnAttached"], copied.Log);
        Assert.Equal(["OnAttached"], behavior.Log);

        // Each instance subscribed to its own spawner; the original's subscriptions are untouched.
        Assert.Equal(1, spawner.SpawnedDeathSubscriberCount);
        Assert.Equal(1, copy.SpawnedDeathSubscriberCount);
    }

    [Fact]
    public void BehaviorChange_RecompilesScripts()
    {
        var spawner = Place();
        Attach(spawner);
        var entry = spawner.ModernEntries[0];

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, "record(\"x\")", _gm, out var errors), Describe(errors));
        Assert.True(entry.TrySetScript(EntryScriptHook.Spawn, "record(\"x\")", _gm, out errors), Describe(errors));
        Assert.True(spawner.GetScript(SpawnerScriptHook.Activate).IsValid);
        Assert.True(entry.GetScript(EntryScriptHook.Spawn).IsValid);

        Assert.True(spawner.TrySetBehavior(null, null, _gm, out var error), error);

        var activate = spawner.GetScript(SpawnerScriptHook.Activate);
        Assert.False(activate.IsValid);
        Assert.Equal("unknown function 'record'", activate.Errors[0].Message);
        var spawn = entry.GetScript(EntryScriptHook.Spawn);
        Assert.False(spawn.IsValid);
        Assert.Equal("unknown function 'record'", spawn.Errors[0].Message);

        Attach(spawner);

        Assert.True(spawner.GetScript(SpawnerScriptHook.Activate).IsValid);
        Assert.True(entry.GetScript(EntryScriptHook.Spawn).IsValid);
    }

    [Fact]
    public void CallbackThrows_SpawnerKeepsWorking()
    {
        var spawner = Place(2);
        var behavior = Attach(spawner, "throwOn OnSpawned");

        spawner.Spawn();
        Assert.Single(spawner.Spawned);

        spawner.Spawn();
        Assert.Equal(2, spawner.Spawned.Count);

        Assert.Same(behavior, spawner.Behavior);
        Assert.Equal(["OnAttached", "OnSpawned:Rabbit", "OnSpawned:Rabbit"], behavior.Log);
    }

    [Fact]
    public void DetachDuringOwnCallback_NoFurtherCalls()
    {
        var spawner = Place();
        var behavior = Attach(spawner, "detachOn OnSpawnedDeath");
        var events = new List<ISpawnable>();
        spawner.SpawnedDeath += (_, _, spawned, _) => events.Add(spawned);

        spawner.Spawn();
        var rabbit = (BaseCreature)Assert.Single(spawner.Spawned).Key;
        rabbit.Kill();

        Assert.Null(spawner.Behavior);
        Assert.Null(spawner.BehaviorName);
        Assert.Equal([rabbit], events);
        Assert.Equal(["OnAttached", "OnSpawned:Rabbit", "OnSpawnedDeath:Rabbit", "OnDetached"], behavior.Log);
        Assert.True(behavior.DetachSucceeded, behavior.DetachError);

        spawner.Spawn();
        spawner.Stop();
        spawner.Start();
        Assert.Equal("OnDetached", behavior.Log[^1]);
        rabbit.Corpse?.Delete();
    }

    [Fact]
    public void DeleteDuringOwnCallback_OnDeletedOnce_SubscribersStillNotified()
    {
        var spawner = Place();
        var behavior = Attach(spawner, "deleteOn OnSpawnedDeath");
        var events = new List<ISpawnable>();
        spawner.SpawnedDeath += (_, _, spawned, _) => events.Add(spawned);

        spawner.Spawn();
        var rabbit = (BaseCreature)Assert.Single(spawner.Spawned).Key;
        rabbit.Kill();

        Assert.True(spawner.Deleted);
        Assert.Null(spawner.Behavior);
        Assert.Equal([rabbit], events);
        Assert.Single(behavior.Log, line => line == "OnDeleted");
        Assert.Equal("OnDeleted", behavior.Log[^1]);
        Assert.DoesNotContain("OnDetached", behavior.Log);
        rabbit.Corpse?.Delete();
    }

    [Fact]
    public void TrySetBehavior_BlankWithNoBehavior_NoAuditNoChange()
    {
        var spawner = Place();

        Assert.True(spawner.TrySetBehavior("", "waves 2", _gm, out var error));

        Assert.Null(error);
        Assert.Null(spawner.BehaviorName);
        Assert.Null(spawner.BehaviorSettings);
        Assert.Empty(_audit);
    }

    [Fact]
    public void BinaryRoundTrip_KeepsNameAndSettings_AndReattachesOnWorldLoad()
    {
        var spawner = Place();
        Attach(spawner, "waves 3");

        var loaded = RoundTrip(spawner, (Serial)0x40004251u);

        Assert.Equal(RecordingBehavior.Name, loaded.BehaviorName);
        Assert.Equal("waves 3", loaded.BehaviorSettings);
        Assert.Null(loaded.Behavior);

        loaded.OnWorldLoaded();

        var behavior = Assert.IsType<RecordingBehavior>(loaded.Behavior);
        Assert.Same(loaded, behavior.Spawner);
        Assert.Equal(3, behavior.Waves);
        Assert.Equal(["OnAttached"], behavior.Log);

        var plain = RoundTrip(Place(), (Serial)0x40004252u);
        Assert.Null(plain.BehaviorName);
        Assert.Null(plain.BehaviorSettings);
        plain.OnWorldLoaded();
        Assert.Null(plain.Behavior);
    }

    [Fact]
    public void MissingBehaviorOnLoad_KeptAndInert()
    {
        var spawner = Place();

        spawner.SetBehaviorFromImport("NoSuch", "");

        Assert.Equal("NoSuch", spawner.BehaviorName);
        Assert.Null(spawner.BehaviorSettings);
        Assert.Null(spawner.Behavior);

        spawner.SetScriptFromImport(SpawnerScriptHook.Activate, "record(\"x\")", null);
        var script = spawner.GetScript(SpawnerScriptHook.Activate);
        Assert.False(script.IsValid);
        Assert.Equal("unknown function 'record'", script.Errors[0].Message);
    }

    [Fact]
    public void SetBehaviorFromImport_OverCapSettings_Truncated()
    {
        var spawner = Place();

        spawner.SetBehaviorFromImport(RecordingBehavior.Name, new string('a', BehaviorSettings.MaxLength + 10));

        Assert.Equal(BehaviorSettings.MaxLength, spawner.BehaviorSettings.Length);
        Assert.Equal(RecordingBehavior.Name, spawner.BehaviorName);
    }

    private ModernSpawner RoundTrip(ModernSpawner spawner, Serial serial)
    {
        var writer = new BufferWriter(true);
        spawner.Serialize(writer);
        var bytes = writer.Buffer.AsSpan(0, (int)writer.Position).ToArray();

        var loaded = new ModernSpawner(serial);
        _spawners.Add(loaded);
        loaded.Deserialize(new BufferReader(bytes));
        return loaded;
    }

    private static string Describe(IReadOnlyList<ScriptError> errors) => errors.Count > 0 ? errors[0].ToString() : "";

    [SpawnerBehavior(Name, "Records every callback")]
    public sealed class RecordingBehavior : SpawnerBehavior
    {
        public const string Name = "Recording";

        public static Mobile Editor;

        private string _throwOn;
        private string _detachOn;
        private string _deleteOn;

        public List<string> Log { get; } = [];

        public int Waves { get; private set; }

        // The outcome of a detachOn self-detach, checked by the test once the callback has returned: an assert
        // inside a callback would be swallowed by the spawner's guard.
        public bool DetachSucceeded { get; private set; }

        public string DetachError { get; private set; }

        public override bool TryConfigure(BehaviorSettings settings, out string error)
        {
            Waves = settings.TryGetInt("waves", out var waves) ? waves : 1;
            if (Waves < 1)
            {
                error = "waves must be 1 or more";
                return false;
            }

            settings.TryGetString("throwOn", out _throwOn);
            settings.TryGetString("detachOn", out _detachOn);
            settings.TryGetString("deleteOn", out _deleteOn);
            error = null;
            return true;
        }

        public override void OnAttached()
        {
            Record("OnAttached");
            Spawner.SpawnedDeath += OnAnyDeath;
        }

        public override void OnDetached()
        {
            Spawner.SpawnedDeath -= OnAnyDeath;
            Record("OnDetached");
        }

        public override void OnDeleted()
        {
            Spawner.SpawnedDeath -= OnAnyDeath;
            Record("OnDeleted");
        }

        public override void OnStarted() => Record("OnStarted");

        public override void OnStopped() => Record("OnStopped");

        public override void OnSpawned(ModernSpawnerEntry entry, ISpawnable spawned) =>
            Record($"OnSpawned:{spawned.GetType().Name}");

        public override void OnSpawnedDeath(ModernSpawnerEntry entry, ISpawnable spawned, Mobile killer) =>
            Record($"OnSpawnedDeath:{spawned.GetType().Name}");

        public override void OnTriggered(Mobile trigMob) => Record($"OnTriggered:{trigMob?.Name}");

        [ScriptFunction("record", MinArgs = 1, MaxArgs = 1)]
        public ScriptValue RecordFunction(ScriptFrame frame, ExpressionNode[] args)
        {
            Log.Add(args[0].EvaluateString(frame));
            return ScriptValue.Nil;
        }

        private void OnAnyDeath(ModernSpawner spawner, ModernSpawnerEntry entry, ISpawnable spawned, Mobile killer)
        {
        }

        private void Record(string callback)
        {
            Log.Add(callback);

            var name = callback.Split(':')[0];
            if (name == _throwOn)
            {
                throw new InvalidOperationException($"{name} threw");
            }

            if (name == _detachOn)
            {
                DetachSucceeded = Spawner.TrySetBehavior("", null, Editor, out var error);
                DetachError = error;
            }

            if (name == _deleteOn)
            {
                Spawner.Delete();
            }
        }
    }
}
