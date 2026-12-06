using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Server.Items;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// The Tier-1 actions (spec §5.4) against a live world: each asserts its world effect, its compile-time checks,
/// and that every failure is a <see cref="ScriptRuntimeError" /> at the call's line and column, never another
/// exception.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ScriptActionsTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);

    private readonly ModernSpawner _spawner;
    private readonly List<IEntity> _created = [];

    public ScriptActionsTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        _spawner = new ModernSpawner(4, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit", "Bird");
        _spawner.MoveToWorld(Home, Map.Felucca);
    }

    public void Dispose()
    {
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

    private T Track<T>(T entity) where T : IEntity
    {
        _created.Add(entity);
        return entity;
    }

    private PlayerMobile NewPlayer(AccessLevel level = AccessLevel.Player)
    {
        var player = Track(new PlayerMobile { AccessLevel = level });
        player.AddItem(new Backpack());
        player.MoveToWorld(Home, Map.Felucca);
        return player;
    }

    private static CompiledScript CompileValid(string source, ScriptKind kind = ScriptKind.EntrySpawn)
    {
        var script = ScriptCompiler.Compile(source, kind);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? script.Errors[0].ToString() : "no errors");
        return script;
    }

    private static ScriptError CompileError(string source, ScriptKind kind = ScriptKind.EntrySpawn)
    {
        var script = ScriptCompiler.Compile(source, kind);
        Assert.False(script.IsValid, $"'{source}' compiled");
        return script.Errors[0];
    }

    private ScriptResult Run(string source, Mobile trigMob, IEntity target = null, ScriptKind kind = ScriptKind.EntrySpawn) =>
        ScriptRunner.Run(CompileValid(source, kind), _spawner, null, target, trigMob);

    /// <summary>Runs on a bare frame so a failure surfaces as the exception itself, with its position.</summary>
    private void Execute(string source, Mobile trigMob, IEntity target = null, ScriptKind kind = ScriptKind.EntrySpawn)
    {
        var script = CompileValid(source, kind);
        var frame = new ScriptFrame();
        frame.Initialize(script, _spawner, null, target, trigMob);
        script.Body.Execute(frame);
    }

    private ScriptRuntimeError ExecuteFailing(
        string source, Mobile trigMob, IEntity target = null, ScriptKind kind = ScriptKind.EntrySpawn
    ) => Assert.Throws<ScriptRuntimeError>(() => Execute(source, trigMob, target, kind));

    private static List<T> PackItems<T>(Mobile mobile) where T : Item
    {
        var list = new List<T>();
        foreach (var item in mobile.Backpack.FindItems())
        {
            if (item is T t)
            {
                list.Add(t);
            }
        }

        return list;
    }

    // ---------- Registration and hooks ----------

    [Theory]
    [InlineData("cancel")]
    [InlineData("spawn")]
    [InlineData("despawn")]
    [InlineData("goto")]
    [InlineData("add")]
    [InlineData("equip")]
    [InlineData("give")]
    [InlineData("take")]
    [InlineData("freeze")]
    [InlineData("delete")]
    [InlineData("msg")]
    [InlineData("say")]
    [InlineData("broadcast")]
    [InlineData("sound")]
    [InlineData("effect")]
    [InlineData("setOn")]
    [InlineData("activate")]
    [InlineData("deactivate")]
    public void Actions_AreRegistered_AndImpure(string name)
    {
        Assert.True(ScriptFunctions.TryGet(name, out var fn));
        Assert.False(fn.Pure);
    }

    [Fact]
    public void Configure_IsIdempotent()
    {
        ScriptActions.Configure();
        ModernSpawnerConfiguration.Configure();

        Assert.True(ScriptFunctions.TryGet("give", out _));
    }

    [Fact]
    public void Actions_InPureHook_AreCompileErrors()
    {
        var error = CompileError("give(trigMob, \"Key\")", ScriptKind.TriggerWhen);

        Assert.Equal("'give' has side effects and is not allowed in TriggerWhen", error.Message);
    }

    [Fact]
    public void Action_Failure_IsRuntimeErrorAtTheCall()
    {
        var error = ExecuteFailing("local x = 1\n  msg(x)", null);

        Assert.Equal(2, error.Line);
        Assert.Equal(3, error.Column);
        Assert.Contains("'msg'", error.Reason);
    }

    // ---------- cancel / spawn / despawn / goto / activate / deactivate ----------

    [Fact]
    public void Cancel_OnlyInBeforeSpawn()
    {
        Assert.Equal(ScriptResult.Cancelled, Run("cancel()", null, kind: ScriptKind.BeforeSpawn));

        Assert.Equal("'cancel' is not available in AfterSpawn", CompileError("cancel()", ScriptKind.AfterSpawn).Message);
        Assert.Equal("'cancel' is not available in EntrySpawn", CompileError("cancel()").Message);
    }

    [Theory]
    [InlineData(ScriptKind.BeforeSpawn)]
    [InlineData(ScriptKind.AfterSpawn)]
    public void Spawn_NoArg_InOwnAfterSpawn_IsCompileError(ScriptKind kind)
    {
        var error = CompileError("local x = 1\nspawn()", kind);

        Assert.Contains("'spawn'", error.Message);
        Assert.Contains($"not allowed in {kind}", error.Message);
        Assert.Equal(2, error.Line);
        Assert.Equal(1, error.Column);

        // With a subgroup it names other entries, so it is allowed there.
        CompileValid("spawn(1)", kind);
    }

    [Fact]
    public void Spawn_NoArg_SpawnsOnce()
    {
        Assert.Equal(ScriptResult.Completed, Run("spawn()", null, kind: ScriptKind.Activate));

        Assert.Single(_spawner.Spawned);
    }

    [Fact]
    public void Spawn_Subgroup_SpawnsFromThatSubgroup()
    {
        var bird = _spawner.ModernEntries[1];
        bird.Subgroup = 1;

        Assert.Equal(ScriptResult.Completed, Run("spawn(1) spawn(1) spawn(1)", null, kind: ScriptKind.AfterSpawn));

        Assert.Equal(3, _spawner.Spawned.Count);
        Assert.Empty(_spawner.ModernEntries[0].Spawned);
        Assert.Equal(3, bird.Spawned.Count);
    }

    [Fact]
    public void Spawn_NegativeSubgroup_Fails()
    {
        var error = ExecuteFailing("spawn(-1)", null);

        Assert.Contains("subgroup", error.Reason);
        Assert.Empty(_spawner.Spawned);
    }

    [Fact]
    public void Despawn_Subgroup_RemovesOnlyThatSubgroup()
    {
        _spawner.ModernEntries[1].Subgroup = 1;
        Run("spawn(0) spawn(1)", null);
        Assert.Equal(2, _spawner.Spawned.Count);

        Run("despawn(1)", null);

        Assert.Single(_spawner.ModernEntries[0].Spawned);
        Assert.Empty(_spawner.ModernEntries[1].Spawned);
        Assert.Single(_spawner.Spawned);

        Run("despawn()", null);

        Assert.Empty(_spawner.Spawned);
    }

    [Fact]
    public void Goto_MovesSequentialSpawner()
    {
        _spawner.CycleMode = SpawnCycleMode.Sequential;

        Run("goto(2)", null);

        Assert.Equal(2, _spawner.CurrentSubgroup);
    }

    [Fact]
    public void Activate_Deactivate_SetRunning()
    {
        Run("deactivate()", null);
        Assert.False(_spawner.Running);

        Run("activate()", null);
        Assert.True(_spawner.Running);
    }

    // ---------- add / equip / give ----------

    [Fact]
    public void Give_PutsItemInPack_AndReturnsIt()
    {
        var player = NewPlayer();

        Assert.Equal(
            ScriptResult.Completed,
            Run("local k = give(trigMob, \"Key\", 'Name \"Gift\"')\nsetOn(k, \"Hue\", 5)", player)
        );

        var key = Assert.Single(PackItems<Key>(player));
        Assert.Equal("Gift", key.Name);
        Assert.Equal(5, key.Hue);
    }

    [Fact]
    public void Give_NoBackpack_DropsAtFeet()
    {
        var player = Track(new PlayerMobile());
        player.MoveToWorld(Home, Map.Felucca);

        Execute("local k = give(trigMob, \"Key\")\nsetOn(k, \"Name\", \"Dropped\")", player);

        var dropped = FindItemNamed("Dropped");
        Assert.NotNull(Track(dropped));
        Assert.Null(dropped.Parent);
        Assert.Equal(Home, dropped.Location);
    }

    [Fact]
    public void Give_UnconstructibleAtLevel_Fails()
    {
        // ShardPoller is [Constructible(AccessLevel.Administrator)], above the GameMaster script level.
        var player = NewPlayer();

        var compile = CompileError("give(trigMob, \"ShardPoller\")");
        Assert.Contains("not constructible", compile.Message);

        var error = ExecuteFailing("local t = \"Shard\" .. \"Poller\"\ngive(trigMob, t)", player);
        Assert.Contains("not constructible", error.Reason);
        Assert.Equal(2, error.Line);
        Assert.Empty(PackItems<Item>(player));
    }

    [Fact]
    public void Give_UnknownType_IsCompileError_AndRuntimeFailure()
    {
        var player = NewPlayer();

        Assert.Contains("unknown item type 'NoSuchItem'", CompileError("give(trigMob, \"NoSuchItem\")").Message);
        Assert.Contains("is not an item type", CompileError("give(trigMob, \"PlayerMobile\")").Message);

        var error = ExecuteFailing("local t = \"NoSuch\" .. \"Item\"\ngive(trigMob, t)", player);
        Assert.Contains("unknown item type", error.Reason);
    }

    [Fact]
    public void Give_ToAdministrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);

        var error = ExecuteFailing("give(trigMob, \"Key\")", admin);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, error.Reason);
        Assert.Empty(PackItems<Item>(admin));
    }

    [Fact]
    public void Give_NilMobile_Fails()
    {
        var error = ExecuteFailing("give(trigMob, \"Key\")", null);

        Assert.Contains("mobile expected, got nil", error.Reason);
    }

    [Fact]
    public void Add_QuotedProps_AppliesBoth()
    {
        // Review Focus 5: the quoted name is one value, split as CommandSystem.Split splits it.
        var player = NewPlayer();

        Run("add(trigMob, \"Key\", 'Name \"Key To Free The Captain\" Hue 0x497')", player);

        var key = Assert.Single(PackItems<Key>(player));
        Assert.Equal("Key To Free The Captain", key.Name);
        Assert.Equal(0x497, key.Hue);
    }

    [Fact]
    public void Add_IntoContainer_PutsItThere()
    {
        var bag = Track(new Bag());
        bag.MoveToWorld(Home, Map.Felucca);

        Execute("add(target, \"Gold\", \"Amount 25\")", null, bag);

        var gold = Assert.IsType<Gold>(Assert.Single(bag.Items));
        Assert.Equal(25, gold.Amount);
    }

    [Fact]
    public void Add_DestinationDeletedByALaterArgument_Fails_AndLeavesNoItem()
    {
        var bag = Track(new Bag());
        bag.MoveToWorld(Home, Map.Felucca);
        var before = World.Items.Count;

        var error = ExecuteFailing("add(target, \"Gold\", delete(target) or \"Amount 5\")", null, bag);

        Assert.Contains("'add'", error.Reason);
        Assert.True(bag.Deleted);
        Assert.Empty(bag.Items);
        Assert.Equal(before - 1, World.Items.Count);
    }

    [Fact]
    public void SetOn_SubjectDeletedByALaterArgument_Fails_WithNoWrite()
    {
        var rabbit = Track(new Rabbit { Name = "before" });

        var error = ExecuteFailing("setOn(target, \"Name\", delete(target))", null, rabbit);

        Assert.Contains("'setOn'", error.Reason);
        Assert.True(rabbit.Deleted);
        Assert.Equal("before", rabbit.Name);
    }

    [Theory]
    [InlineData("give(target, \"Gold\", delete(target) or \"Amount 5\")")]
    [InlineData("equip(target, \"Cloak\", delete(target) or \"Hue 5\")")]
    [InlineData("take(target, \"Gold\", delete(target))")]
    [InlineData("freeze(target, delete(target) or 5)")]
    [InlineData("say(target, delete(target) or \"hi\")")]
    public void MobileActions_SubjectDeletedByALaterArgument_Fail(string source)
    {
        var rabbit = Track(new Rabbit());
        rabbit.AddItem(new Backpack());
        rabbit.MoveToWorld(Home, Map.Felucca);
        var before = World.Items.Count;

        var error = ExecuteFailing(source, null, rabbit);

        Assert.Contains("mobile expected, got nil", error.Reason);
        Assert.True(rabbit.Deleted);
        Assert.False(rabbit.Frozen);
        // Deleting the rabbit deleted its backpack; nothing new was left behind.
        Assert.Equal(before - 1, World.Items.Count);
    }

    [Fact]
    public void Add_IntoNonContainer_Fails()
    {
        var rabbit = Track(new Rabbit());

        var error = ExecuteFailing("add(target, \"Gold\")", null, rabbit);

        Assert.Contains("'add'", error.Reason);
    }

    [Theory]
    [InlineData("'Name \"x\" Serial 5'", "access denied")]
    [InlineData("\"Name\"", "name/value pairs")]
    [InlineData("\"Hue lots\"", "Hue")]
    [InlineData("\"NoSuchProperty 1\"", "NoSuchProperty")]
    public void Add_BadLiteralProps_AreCompileErrors(string props, string expected)
    {
        Assert.Contains(expected, CompileError($"add(trigMob, \"Key\", {props})").Message);
    }

    [Fact]
    public void Add_BadRuntimeProps_Fails_AndLeavesNoItem()
    {
        var player = NewPlayer();
        var before = World.Items.Count;

        var error = ExecuteFailing("local p = \"Hue \" .. \"lots\"\nadd(trigMob, \"Key\", p)", player);
        Assert.Contains("Hue", error.Reason);

        var denied = ExecuteFailing("local p = \"Deleted\" .. \" true\"\nadd(trigMob, \"Key\", p)", player);
        Assert.Contains("access denied", denied.Reason);

        Assert.Equal(before, World.Items.Count);
        Assert.Empty(PackItems<Item>(player));
    }

    [Fact]
    public void ItemFactory_FailingSetter_DeletesHalfBuiltItem()
    {
        var before = World.Items.Count;

        // Key.Link is null on a new key, so a props path through it fails after the key is constructed.
        var ok = ScriptItemFactory.TryCreate(typeof(Key), "Hue 5", AccessLevel.GameMaster, out var item, out var error);
        Assert.True(ok, error);
        Track(item);
        Assert.Equal(5, item.Hue);

        var failed = ScriptItemFactory.TryCreate(typeof(Key), "Link.Hue 5", AccessLevel.GameMaster, out var none, out error);
        Assert.False(failed);
        Assert.Null(none);
        Assert.NotNull(error);
        Assert.Equal(before + 1, World.Items.Count);
    }

    [Fact]
    public void ItemFactory_DenyListedProp_Fails()
    {
        // R14 through the shared write path: a props name the deny-list refuses fails before any item exists.
        var before = World.Items.Count;

        Assert.False(ScriptItemFactory.TryCreate(typeof(Key), "Name x Player true", AccessLevel.Owner, out var item, out var error));
        Assert.Null(item);
        Assert.Contains("access denied", error);

        Assert.False(ScriptItemFactory.TryCreate(typeof(Key), "Hue 1 Deleted true", AccessLevel.Owner, out _, out error));
        Assert.Contains("access denied", error);

        Assert.Equal(before, World.Items.Count);
    }

    [Fact]
    public void ItemFactory_CachedProps_AllocatesOnlyTheItem()
    {
        // After warm-up, a cached props string adds nothing to what constructing the item allocates on its own.
        const string props = "Name \"Warm Key\" Hue 0x21";
        for (var i = 0; i < 3; i++)
        {
            Assert.True(ScriptItemFactory.TryCreate(typeof(Key), props, AccessLevel.GameMaster, out var warm, out _));
            warm.Delete();
            new Key { Name = "Warm Key", Hue = 0x21 }.Delete();
        }

        var start = GC.GetAllocatedBytesForCurrentThread();
        var direct = new Key { Name = "Warm Key", Hue = 0x21 };
        var directBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        direct.Delete();

        start = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(ScriptItemFactory.TryCreate(typeof(Key), props, AccessLevel.GameMaster, out var created, out var error), error);
        var factoryBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        created.Delete();

        Assert.Equal(directBytes, factoryBytes);
    }

    [Fact]
    public void Add_IntoContainerHeldByAdministrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);
        var bag = new Bag();
        admin.Backpack.DropItem(bag);

        var error = ExecuteFailing("add(target, \"Gold\")", null, bag);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, error.Reason);
        Assert.Empty(bag.Items);
        Assert.Contains(ScriptAccessGuard.OutranksMessage, ExecuteFailing("add(trigMob, \"Gold\")", admin).Reason);
    }

    [Fact]
    public void Equip_OnAdministrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);

        var error = ExecuteFailing("equip(trigMob, \"Cloak\")", admin);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, error.Reason);
        Assert.Null(admin.FindItemOnLayer(Layer.Cloak));
    }

    [Fact]
    public void Equip_EquipsItem_AndReturnsIt()
    {
        var player = NewPlayer();

        Run("local c = equip(trigMob, \"Cloak\")\nsetOn(c, \"Hue\", 3)", player);

        var cloak = Assert.IsType<Cloak>(player.FindItemOnLayer(Layer.Cloak));
        Assert.Equal(3, cloak.Hue);
    }

    [Fact]
    public void Equip_LayerTaken_Fails_AndDeletesItem()
    {
        var player = NewPlayer();
        Run("equip(trigMob, \"Cloak\")", player);
        var first = player.FindItemOnLayer(Layer.Cloak);
        var before = World.Items.Count;

        var error = ExecuteFailing("equip(trigMob, \"Cloak\", \"Name Second\")", player);

        Assert.Contains("cannot be equipped", error.Reason);
        Assert.Same(first, player.FindItemOnLayer(Layer.Cloak));
        Assert.Equal(before, World.Items.Count);
    }

    // ---------- take ----------

    [Fact]
    public void Take_ReturnsCount_AndRemoves()
    {
        var player = NewPlayer();
        var pack = player.Backpack;
        pack.DropItem(new Key { Name = "Brass" });
        pack.DropItem(new Key { Name = "Brass" });
        pack.DropItem(new Key { Name = "Brass" });
        pack.DropItem(new Key { Name = "Iron" });
        pack.DropItem(new Gold(100));

        Run("spawner.Notes = take(trigMob, \"Key\", \"Brass\", 2)", player);
        Assert.Equal("2", _spawner.Notes);
        Assert.Equal(2, PackItems<Key>(player).Count);

        Run("spawner.Notes = take(trigMob, \"Key\", \"Brass\", 5)", player);
        Assert.Equal("1", _spawner.Notes);
        var iron = Assert.Single(PackItems<Key>(player));
        Assert.Equal("Iron", iron.Name);

        Run("spawner.Notes = take(trigMob, \"Gold\", nil, 30)", player);
        Assert.Equal("30", _spawner.Notes);
        Assert.Equal(70, Assert.Single(PackItems<Gold>(player)).Amount);

        Run("spawner.Notes = take(trigMob, \"Key\")", player);
        Assert.Equal("1", _spawner.Notes);
        Assert.Empty(PackItems<Key>(player));
    }

    [Fact]
    public void Take_FromAdministrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);
        admin.Backpack.DropItem(new Key());

        var error = ExecuteFailing("take(trigMob, \"Key\")", admin);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, error.Reason);
        Assert.Single(PackItems<Key>(admin));
    }

    [Fact]
    public void Take_UnknownLiteralType_IsCompileError()
    {
        Assert.Contains("unknown item type 'NoSuchItem'", CompileError("take(trigMob, \"NoSuchItem\")").Message);
    }

    // ---------- freeze ----------

    [Fact]
    public void Freeze_Unfreezes_AfterAdvanceClock()
    {
        var player = NewPlayer();
        using var wheel = new TimerWheelScope();

        Run("freeze(trigMob, 5)", player);
        Assert.True(player.Frozen);

        TimerWheelScope.Advance(TimeSpan.FromSeconds(4));
        Assert.True(player.Frozen);

        TimerWheelScope.Advance(TimeSpan.FromSeconds(2));
        Assert.False(player.Frozen);
    }

    [Fact]
    public void Freeze_DeletedBeforeThaw_DoesNotFail()
    {
        var rabbit = Track(new Rabbit());
        rabbit.MoveToWorld(Home, Map.Felucca);
        using var wheel = new TimerWheelScope();

        Run("freeze(target, 5)", null, rabbit);
        Assert.True(rabbit.Frozen);
        rabbit.Delete();

        TimerWheelScope.Advance(TimeSpan.FromSeconds(6));
        Assert.True(rabbit.Deleted);
    }

    [Fact]
    public void Freeze_Administrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);

        var error = ExecuteFailing("freeze(trigMob, 5)", admin);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, error.Reason);
        Assert.False(admin.Frozen);
    }

    [Fact]
    public void Freeze_OverTheCap_Fails()
    {
        var player = NewPlayer();

        var error = ExecuteFailing("freeze(trigMob, 3601)", player);

        Assert.Contains("freeze capped at 3600 seconds", error.Reason);
        Assert.False(player.Frozen);

        Execute("freeze(trigMob, 3600)", player);
        Assert.True(player.Frozen);
    }

    [Theory]
    [InlineData("playersNearby")]
    [InlineData("mobilesNearby")]
    public void Nearby_Range_IsClampedTo64(string function)
    {
        var far = NewPlayer();
        far.Player = true;
        far.MoveToWorld(new Point3D(Home.X + 70, Home.Y, Home.Z), Map.Felucca);
        var near = NewPlayer();
        near.Player = true;
        near.MoveToWorld(new Point3D(Home.X + 60, Home.Y, Home.Z), Map.Felucca);

        var script = CompileValid(
            $"{function}(1000) == 1 and {function}(1000000000000000) == 1 and {function}(64) == 1",
            ScriptKind.TriggerWhen
        );

        Assert.True(ScriptRunner.EvaluateCondition(script, _spawner, null, null));
    }

    [Fact]
    public void Freeze_BadSeconds_Fails()
    {
        var player = NewPlayer();

        Assert.Contains("seconds", ExecuteFailing("freeze(trigMob, 0)", player).Reason);
        Assert.False(player.Frozen);
    }

    // ---------- delete ----------

    [Fact]
    public void Delete_Player_Fails()
    {
        var player = NewPlayer();

        var error = ExecuteFailing("delete(trigMob)", player);

        Assert.Contains("players cannot be deleted", error.Reason);
        Assert.False(player.Deleted);
    }

    [Fact]
    public void Delete_NonPlayerMobileWithPlayerFlag_Fails()
    {
        var mobile = Track(new Mobile { Player = true });

        var error = ExecuteFailing("delete(target)", null, mobile);

        Assert.Contains("players cannot be deleted", error.Reason);
        Assert.False(mobile.Deleted);
    }

    [Fact]
    public void Delete_CreatureAndItem_Works()
    {
        var rabbit = Track(new Rabbit());
        var player = NewPlayer();
        var key = new Key();
        player.Backpack.DropItem(key);

        Run("delete(target)", null, rabbit);
        Run("local k = give(trigMob, \"Key\")\ndelete(k)", player);

        Assert.True(rabbit.Deleted);
        Assert.Single(PackItems<Key>(player));
        Assert.Same(key, PackItems<Key>(player)[0]);
    }

    [Fact]
    public void Delete_ItemHeldByAdministrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);
        var key = new Key();
        admin.Backpack.DropItem(key);

        var error = ExecuteFailing("delete(target)", null, key);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, error.Reason);
        Assert.False(key.Deleted);
    }

    [Fact]
    public void Delete_Target_ThenWrite_FailsCleanly()
    {
        // Review Focus 3: a deleted entity counts as nil, so the write after the delete fails the script cleanly.
        var rabbit = Track(new Rabbit { Hue = 1 });

        var error = ExecuteFailing("delete(target)\ntarget.Hue = 5", null, rabbit);
        Assert.Equal(2, error.Line);
        Assert.True(rabbit.Deleted);
        Assert.Equal(1, rabbit.Hue);

        var second = Track(new Rabbit { Hue = 1 });
        Assert.Equal(ScriptResult.Failed, Run("delete(target)\ntarget.Hue = 5", null, second));
        Assert.True(second.Deleted);
        Assert.Equal(1, second.Hue);
    }

    // ---------- msg / say / broadcast / sound / effect ----------

    [Fact]
    public void Messaging_And_Effects_Run()
    {
        var player = NewPlayer();

        Assert.Equal(
            ScriptResult.Completed,
            Run(
                "msg(\"hello\") msg(trigMob, \"again\") say(trigMob, \"hi\") broadcast(\"all\", 5, 33) broadcast(\"all\") " +
                "sound(0x1E5) sound(0x1E5, 4) effect(0x3728) effect(0x3728, 10, 20)",
                player
            )
        );
    }

    [Theory]
    [InlineData("sound()")]
    [InlineData("setOn(trigMob)")]
    [InlineData("nosuchaction(1)")]
    public void BadActionCalls_AreCompileErrors(string source)
    {
        Assert.False(ScriptCompiler.Compile(source, ScriptKind.AfterSpawn).IsValid);
    }

    [Theory]
    [InlineData("sound(\"notanumber\")")]
    [InlineData("effect(\"notanumber\")")]
    public void NonNumericIds_FailAtTheCall(string source)
    {
        Assert.NotEmpty(ExecuteFailing(source, NewPlayer()).Reason);
    }

    [Fact]
    public void Msg_WithoutTrigMob_Fails()
    {
        Assert.Contains("mobile expected, got nil", ExecuteFailing("msg(\"hello\")", null).Reason);
    }

    [Fact]
    public void Say_Administrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, ExecuteFailing("say(trigMob, \"hi\")", admin).Reason);
    }

    // ---------- setOn ----------

    [Fact]
    public void SetOn_LiteralPath_Writes()
    {
        var player = NewPlayer();

        Run("setOn(trigMob, \"Hue\", 0x21)\nsetOn(spawner, \"Notes\", \"set\")", player);

        Assert.Equal(0x21, player.Hue);
        Assert.Equal("set", _spawner.Notes);
    }

    [Fact]
    public void SetOn_LiteralPath_IsCheckedAtCompileTime()
    {
        Assert.Contains("access denied", CompileError("setOn(trigMob, \"AccessLevel\", 4)").Message);
        Assert.Contains("access denied", CompileError("setOn(trigMob, \"Combatant.Player\", true)").Message);
        Assert.Contains("malformed", CompileError("setOn(trigMob, \"Hue.\", 1)").Message);
        Assert.Contains("read-only", CompileError("setOn(spawner, \"HomeRange\", 3)").Message);
        Assert.Contains("not script-visible", CompileError("setOn(spawner, \"MinDelay\", 3)").Message);
    }

    [Fact]
    public void SetOn_RuntimePath_IsChecked()
    {
        var player = NewPlayer();

        var denied = ExecuteFailing("local p = \"Access\" .. \"Level\"\nsetOn(trigMob, p, 4)", player);
        Assert.Contains("access denied", denied.Reason);
        Assert.Equal(2, denied.Line);
        Assert.Equal(AccessLevel.Player, player.AccessLevel);

        Run("local p = \"H\" .. \"ue\"\nsetOn(trigMob, p, 9)", player);
        Assert.Equal(9, player.Hue);
    }

    [Fact]
    public void SetOn_Administrator_Fails()
    {
        var admin = NewPlayer(AccessLevel.Administrator);

        var error = ExecuteFailing("setOn(trigMob, \"Hue\", 5)", admin);

        Assert.Contains(ScriptAccessGuard.OutranksMessage, error.Reason);
        Assert.NotEqual(5, admin.Hue);
    }

    [Fact]
    public void SetOn_Nil_Fails()
    {
        Assert.Contains("object expected, got nil", ExecuteFailing("setOn(trigMob, \"Hue\", 5)", null).Reason);
    }

    [Fact]
    public void SetOn_NonEntitySubject_Fails_AndLeavesSkillUnchanged()
    {
        // C1: Skills is not an entity, so no outrank check could reach the administrator through it.
        var admin = NewPlayer(AccessLevel.Administrator);
        admin.Skills.Magery.Base = 50;

        var error = ExecuteFailing("\n setOn(trigMob.Skills, \"Magery.Base\", 0)", admin);

        Assert.Contains("entity expected", error.Reason);
        Assert.Equal(2, error.Line);
        Assert.Equal(50, admin.Skills.Magery.Base);
    }

    [Theory]
    [InlineData("setOn(5, \"Hue\", 1)")]
    [InlineData("setOn(\"x\", \"Hue\", 1)")]
    [InlineData("setOn(true, \"Hue\", 1)")]
    [InlineData("setOn(nil, \"Hue\", 1)")]
    [InlineData("setOn(entry, \"Notes\", \"x\")")]
    public void SetOn_LiteralNonEntitySubject_IsCompileError(string source)
    {
        Assert.Contains("entity", CompileError(source).Message);
    }

    [Fact]
    public void SetOn_InlineCache_SwitchingToAFailingType_Fails()
    {
        // One non-literal path, one call site: a Key passes the gate for Amount, a Rabbit has no such property.
        var key = Track(new Key());
        var rabbit = Track(new Rabbit());
        var script = CompileValid("setOn(target, \"Am\" .. \"ount\", 3)");

        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(script, _spawner, null, key, null));
        Assert.Equal(3, key.Amount);

        var frame = new ScriptFrame();
        frame.Initialize(script, _spawner, null, rabbit, null);
        var error = Assert.Throws<ScriptRuntimeError>(() => script.Body.Execute(frame));
        Assert.Contains("Amount", error.Reason);

        key.Amount = 1;
        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(script, _spawner, null, key, null));
        Assert.Equal(3, key.Amount);
    }

    [Fact]
    public void SetOn_InlineCache_SwitchingToAnOutrankingSubject_Fails()
    {
        var player = NewPlayer();
        var admin = NewPlayer(AccessLevel.Administrator);
        var script = CompileValid("setOn(trigMob, \"Hue\", 7)");

        Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(script, _spawner, null, null, player));
        Assert.Equal(ScriptResult.Failed, ScriptRunner.Run(script, _spawner, null, null, admin));
        Assert.NotEqual(7, admin.Hue);
        Assert.Equal(7, player.Hue);
    }

    private static Item FindItemNamed(string name)
    {
        foreach (var item in Map.Felucca.GetItemsInRange(Home, 0))
        {
            if (item.Name == name)
            {
                return item;
            }
        }

        return null;
    }
}
