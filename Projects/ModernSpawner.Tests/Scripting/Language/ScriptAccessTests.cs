using System;
using Server.Commands;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Items;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// Property paths (spec §5.6): reads and writes are gated by <c>[CommandProperty]</c> at the shard's script
/// level, a fixed deny-list applies at every level, and the script's own spawner and entry are reached only
/// through the curated script-visible list.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ScriptAccessTests : IDisposable
{
    private readonly ModernSpawner _spawner;

    public ScriptAccessTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        _spawner = new ModernSpawner();
    }

    public void Dispose()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        _spawner.Delete();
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

    private void Execute(CompiledScript script, Mobile trigMob, ModernSpawnerEntry entry = null, IEntity target = null)
    {
        var frame = new ScriptFrame();
        frame.Initialize(script, _spawner, entry, target, trigMob);
        script.Body.Execute(frame);
    }

    private ScriptRuntimeError ExecuteFailing(CompiledScript script, Mobile trigMob) =>
        Assert.Throws<ScriptRuntimeError>(() => Execute(script, trigMob));

    private bool When(string source, Mobile trigMob) =>
        ScriptRunner.EvaluateCondition(CompileValid(source, ScriptKind.TriggerWhen), _spawner, null, trigMob);

    [Fact]
    public void Read_AtScriptLevel_Works()
    {
        var mobile = new PlayerMobile { Karma = 25 };
        try
        {
            Assert.True(When("trigMob.Karma == 25", mobile));
            Assert.True(When("trigMob.karma > 0 and trigMob.Female == false", mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void Write_AtScriptLevel_Works()
    {
        var mobile = new PlayerMobile();
        try
        {
            Execute(CompileValid("trigMob.Karma = 40\ntrigMob.Title = \"the brave\""), mobile);

            Assert.Equal(40, mobile.Karma);
            Assert.Equal("the brave", mobile.Title);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void Write_AboveScriptLevel_IsDenied()
    {
        // Mobile.NextSkillTime is [CommandProperty(AccessLevel.Administrator)]: above the GameMaster default.
        var mobile = new PlayerMobile { NextSkillTime = 7 };
        try
        {
            var error = ExecuteFailing(CompileValid("\n  trigMob.NextSkillTime = 5"), mobile);

            Assert.Contains("access denied", error.Reason);
            Assert.Equal(2, error.Line);
            Assert.Equal(3, error.Column);
            Assert.Equal(7, mobile.NextSkillTime);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void Read_AboveScriptLevel_IsDenied()
    {
        var mobile = new PlayerMobile();
        try
        {
            var error = ExecuteFailing(CompileValid("local t = trigMob.NextSkillTime"), mobile);

            Assert.Contains("access denied", error.Reason);
            Assert.False(When("trigMob.NextSkillTime >= 0", mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void Write_AboveDefault_AllowedAtRaisedScriptLevel()
    {
        ModernSpawnerAccess.SetForTests(scriptLevel: AccessLevel.Administrator);
        var mobile = new PlayerMobile();
        try
        {
            Execute(CompileValid("trigMob.NextSkillTime = 5"), mobile);

            Assert.Equal(5, mobile.NextSkillTime);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Theory]
    [InlineData("trigMob.AccessLevel = 4")]
    [InlineData("trigMob.accesslevel = 4")]
    [InlineData("trigMob.Account = nil")]
    [InlineData("trigMob.Player = false")]
    [InlineData("target.Deleted = true")]
    [InlineData("trigMob.Serial = 5")]
    [InlineData("trigMob.Account.Banned = true")]
    [InlineData("trigMob.Combatant.AccessLevel = 4")]
    public void DenyList_AccessLevel_AtDeveloperLevel_IsDenied(string source)
    {
        // Rulings R4 and R14: a write path may not name any of the five deny-listed names, in any segment. The
        // check is on segment names at compile time, at every level.
        ModernSpawnerAccess.SetForTests(scriptLevel: AccessLevel.Developer);

        var error = CompileError(source);

        Assert.Contains("access denied", error.Message);
    }

    [Theory]
    [InlineData("local a = trigMob.Account", ScriptKind.EntrySpawn)]
    [InlineData("local n = trigMob.account.Username", ScriptKind.EntrySpawn)]
    [InlineData("trigMob.Account", ScriptKind.TriggerWhen)]
    [InlineData("trigMob.Account ~= nil", ScriptKind.TriggerWhen)]
    public void DenyList_AccountRead_IsCompileError(string source, ScriptKind kind)
    {
        // Ruling R14: of the deny-listed names, reads are denied only Account.
        ModernSpawnerAccess.SetForTests(scriptLevel: AccessLevel.Owner);

        Assert.Contains("access denied", CompileError(source, kind).Message);
    }

    [Fact]
    public void DenyList_AccessLevelRead_IsAllowed()
    {
        // Ruling R14: AccessLevel, Serial, Deleted and Player read through the normal [CommandProperty] gate.
        var mobile = new PlayerMobile { Player = true };
        try
        {
            Assert.Equal(AccessLevel.Player, mobile.AccessLevel);
            Assert.True(When("trigMob.AccessLevel < 1", mobile));
            Assert.True(When("trigMob.Player", mobile));
            Assert.True(When("trigMob.Player == true and trigMob.AccessLevel == \"Player\"", mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void DenyList_RuntimePath_IsDenied()
    {
        // A path that reaches the resolver without the binder (setOn with a non-literal path) is still denied.
        ModernSpawnerAccess.SetForTests(scriptLevel: AccessLevel.Owner);
        var mobile = new PlayerMobile();
        try
        {
            var path = ScriptPropertyPath.Create("trigMob", ["AccessLevel"], PropertyAccess.Write, 3, 4);

            var error = Assert.Throws<ScriptRuntimeError>(() => path.Write(mobile, ScriptValue.From(4)));

            Assert.Contains("access denied", error.Reason);
            Assert.Equal(3, error.Line);
            Assert.Equal(AccessLevel.Player, mobile.AccessLevel);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Theory]
    [InlineData(PropertyAccess.Write, new[] { "Account.Banned" })]
    [InlineData(PropertyAccess.Write, new[] { "Combatant.AccessLevel" })]
    [InlineData(PropertyAccess.Read, new[] { "Account.Username" })]
    [InlineData(PropertyAccess.Write, new[] { "", "Hue" })]
    [InlineData(PropertyAccess.Read, new[] { "Hue", "" })]
    [InlineData(PropertyAccess.Read, new[] { "Karma." })]
    public void RuntimePath_DottedOrEmptySegment_IsRejected(PropertyAccess access, string[] segments)
    {
        // A setOn path built from a non-literal string must not slip a deny-listed name past the check by
        // hiding it inside one segment: resolution splits on '.' again.
        ModernSpawnerAccess.SetForTests(scriptLevel: AccessLevel.Owner);
        var mobile = new PlayerMobile();
        try
        {
            var path = ScriptPropertyPath.Create("trigMob", segments, access, 2, 5);
            Assert.NotNull(path.CompileError);

            var error = Assert.Throws<ScriptRuntimeError>(
                () =>
                {
                    if ((access & PropertyAccess.Write) != 0)
                    {
                        path.Write(mobile, ScriptValue.From(1));
                    }
                    else
                    {
                        path.Read(mobile);
                    }
                }
            );

            Assert.Equal(2, error.Line);
            Assert.Equal(5, error.Column);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void Write_ToHigherPrivilegedMobile_IsDenied()
    {
        // Ruling R15: at the default GameMaster script level, an Administrator outranks the script.
        var admin = new PlayerMobile { AccessLevel = AccessLevel.Administrator };
        var player = new PlayerMobile();
        try
        {
            var script = CompileValid("trigMob.Hidden = true");

            var error = ExecuteFailing(script, admin);
            Assert.Equal(ScriptAccessGuard.OutranksMessage, error.Reason);
            Assert.False(admin.Hidden);

            Execute(script, player);
            Assert.True(player.Hidden);

            // A read is not a write: reading an Administrator is still allowed.
            Assert.True(When("trigMob.Hidden == false", admin));
        }
        finally
        {
            admin.Delete();
            player.Delete();
        }
    }

    [Fact]
    public void Write_ToItemHeldByHigherPrivilegedMobile_IsDenied()
    {
        var admin = new PlayerMobile { AccessLevel = AccessLevel.Administrator };
        var player = new PlayerMobile();
        var adminPack = new Backpack();
        var playerPack = new Backpack();
        var adminItem = new Item(0xEED) { Hue = 3 };
        var playerItem = new Item(0xEED) { Hue = 3 };
        try
        {
            admin.AddItem(adminPack);
            adminPack.DropItem(adminItem);
            player.AddItem(playerPack);
            playerPack.DropItem(playerItem);

            var script = CompileValid("target.Hue = 5");

            var error = Assert.Throws<ScriptRuntimeError>(() => Execute(script, null, null, adminItem));
            Assert.Equal(ScriptAccessGuard.OutranksMessage, error.Reason);
            Assert.Equal(3, adminItem.Hue);

            Execute(script, null, null, playerItem);
            Assert.Equal(5, playerItem.Hue);
        }
        finally
        {
            admin.Delete();
            player.Delete();
        }
    }

    [Fact]
    public void Write_ThroughIntermediate_ChecksLeafOwner()
    {
        // The object checked is the one that owns the leaf after the intermediate links resolve: here an
        // Administrator's backpack, an item whose root parent outranks the script level.
        var admin = new PlayerMobile { AccessLevel = AccessLevel.Administrator };
        var player = new PlayerMobile();
        var adminPack = new Backpack { Hue = 3 };
        var playerPack = new Backpack { Hue = 3 };
        try
        {
            admin.AddItem(adminPack);
            player.AddItem(playerPack);

            var script = CompileValid("trigMob.Backpack.Hue = 5");

            var error = ExecuteFailing(script, admin);
            Assert.Equal(ScriptAccessGuard.OutranksMessage, error.Reason);
            Assert.Equal(3, adminPack.Hue);

            Execute(script, player);
            Assert.Equal(5, playerPack.Hue);
        }
        finally
        {
            admin.Delete();
            player.Delete();
        }
    }

    [Fact]
    public void Write_ThroughHigherPrivilegedRoot_IsDenied()
    {
        // As ModernUO's Properties.WalkChain: the Administrator root outranks the script even though the leaf's
        // owner, a Player-level combatant the Administrator references but does not hold, would pass alone.
        var admin = new PlayerMobile { AccessLevel = AccessLevel.Administrator };
        var player = new PlayerMobile { Hue = 3 };
        try
        {
            admin.Combatant = player;
            Assert.Same(player, admin.Combatant);

            var error = ExecuteFailing(CompileValid("trigMob.Combatant.Hue = 5"), admin);

            Assert.Equal(ScriptAccessGuard.OutranksMessage, error.Reason);
            Assert.Equal(3, player.Hue);
        }
        finally
        {
            admin.Delete();
            player.Delete();
        }
    }

    [Fact]
    public void Write_ThroughHigherPrivilegedIntermediate_IsDenied()
    {
        // Player root, Administrator in the middle, Player-level leaf owner: the intermediate fails the write.
        var player = new PlayerMobile();
        var admin = new PlayerMobile { AccessLevel = AccessLevel.Administrator };
        var other = new PlayerMobile { Hue = 3 };
        try
        {
            player.Combatant = admin;
            admin.Combatant = other;

            var error = ExecuteFailing(CompileValid("trigMob.Combatant.Combatant.Hue = 5"), player);

            Assert.Equal(ScriptAccessGuard.OutranksMessage, error.Reason);
            Assert.Equal(3, other.Hue);

            // Reads through the same chain are unaffected.
            Assert.True(When("trigMob.Combatant.Combatant.Hue == 3", player));
        }
        finally
        {
            player.Delete();
            admin.Delete();
            other.Delete();
        }
    }

    [Fact]
    public void NoCommandProperty_IsUnreachable()
    {
        // Mobile.NextCombatTime is public but has no [CommandProperty].
        var mobile = new PlayerMobile();
        try
        {
            Assert.Contains("not a script-visible property", ExecuteFailing(CompileValid("local t = trigMob.NextCombatTime"), mobile).Reason);
            Assert.Contains("not a script-visible property", ExecuteFailing(CompileValid("trigMob.NextCombatTime = 1"), mobile).Reason);
            Assert.False(When("trigMob.NextCombatTime >= 0", mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void MissingProperty_IsRuntimeError()
    {
        var mobile = new PlayerMobile();
        try
        {
            Assert.Contains("NoSuchThing", ExecuteFailing(CompileValid("local t = trigMob.NoSuchThing"), mobile).Reason);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void NilIntermediate_IsRuntimeError()
    {
        var mobile = new PlayerMobile();
        try
        {
            // Combatant is null: reads and writes through it fail; truthiness reads perform the read too.
            Assert.Contains("nil", ExecuteFailing(CompileValid("local h = trigMob.Combatant.Hits"), mobile).Reason);
            Assert.Contains("nil", ExecuteFailing(CompileValid("trigMob.Combatant.Hits = 1"), mobile).Reason);
            Assert.False(When("trigMob.Combatant.Hits", mobile));
            Assert.False(When("trigMob.Combatant.Female or true", mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void ConversionFailure_IsRuntimeErrorAtStatement()
    {
        var mobile = new PlayerMobile { Karma = 3 };
        try
        {
            var error = ExecuteFailing(CompileValid("local x = 1\n trigMob.Karma = \"lots\""), mobile);

            Assert.Equal(2, error.Line);
            Assert.Equal(2, error.Column);
            Assert.Contains("Karma", error.Reason);
            Assert.Equal(3, mobile.Karma);

            Assert.Contains("Karma", ExecuteFailing(CompileValid("trigMob.Karma = nil"), mobile).Reason);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void Spawner_AllowList_ReadWrite()
    {
        Execute(CompileValid("spawner.Notes = \"x\"\nspawner.HoldSequence = true"), null);

        Assert.Equal("x", _spawner.Notes);
        Assert.True(_spawner.HoldSequence);

        Assert.True(When("spawner.Notes == \"x\" and spawner.Running ~= nil and spawner.HomeRange >= 0", null));

        var readOnly = CompileError("spawner.HomeRange = 3");
        Assert.Contains("read-only", readOnly.Message);
        Assert.Equal(1, readOnly.Line);
        Assert.Equal(1, readOnly.Column);
    }

    [Fact]
    public void Spawner_NotInAllowList_IsCompileError()
    {
        Assert.Contains("not script-visible", CompileError("local x = spawner.MinDelay").Message);
        Assert.Contains("not script-visible", CompileError("spawner.Notes.Length > 0", ScriptKind.TriggerWhen).Message);
    }

    [Fact]
    public void Entry_AllowList_Reads()
    {
        var entry = (ModernSpawnerEntry)_spawner.AddEntry("Rat", 100, 3, false);
        entry.Subgroup = 2;

        var script = CompileValid("if entry.Subgroup == 2 and entry.SpawnedName == \"Rat\" then spawner.Notes = entry.SpawnedMaxCount end");
        Execute(script, null, entry);

        Assert.Equal("3", _spawner.Notes);
    }

    [Fact]
    public void Entry_NotInAllowList_IsCompileError()
    {
        Assert.Contains("not script-visible", CompileError("local x = entry.Spawned").Message);
        Assert.Contains("read-only", CompileError("entry.Subgroup = 1").Message);
    }

    [Fact]
    public void InlineCache_SecondTypeStillCorrect()
    {
        var script = CompileValid("trigMob.Karma = trigMob.Karma + 1", ScriptKind.EntrySpawn);
        var condition = CompileValid("trigMob.Karma > 10 and trigMob.Fame >= 100", ScriptKind.TriggerWhen);

        var player = new PlayerMobile { Karma = 10, Fame = 100 };
        var rat = new Rat { Karma = 20, Fame = 50 };
        try
        {
            for (var i = 0; i < 3; i++)
            {
                Execute(script, player);
                Execute(script, rat);
            }

            Assert.Equal(13, player.Karma);
            Assert.Equal(23, rat.Karma);

            Assert.True(ScriptRunner.EvaluateCondition(condition, _spawner, null, player));
            Assert.False(ScriptRunner.EvaluateCondition(condition, _spawner, null, rat));
            Assert.True(ScriptRunner.EvaluateCondition(condition, _spawner, null, player));
        }
        finally
        {
            player.Delete();
            rat.Delete();
        }
    }

    [Fact]
    public void ScriptLevelChange_IsSeenByCachedPath()
    {
        var mobile = new PlayerMobile { NextSkillTime = 1 };
        try
        {
            var script = CompileValid("trigMob.NextSkillTime = 9");
            ExecuteFailing(script, mobile);

            ModernSpawnerAccess.SetForTests(scriptLevel: AccessLevel.Administrator);
            Execute(script, mobile);

            Assert.Equal(9, mobile.NextSkillTime);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void EnumRead_ComparesByName()
    {
        var rat = new Rat();
        try
        {
            Assert.True(When("trigMob.Direction == \"North\" or trigMob.Direction ~= \"North\"", rat));
        }
        finally
        {
            rat.Delete();
        }
    }
    [Fact]
    public void TypedWrite_FractionIntoIntegerLeaf_FailsAtThePath()
    {
        var item = new Key { Hue = 7 };
        try
        {
            var error = Assert.Throws<ScriptRuntimeError>(
                () => Execute(CompileValid("local a = 1\n  target.Hue = 3.5"), null, null, item)
            );

            Assert.Equal(2, error.Line);
            Assert.Equal(3, error.Column);
            Assert.Contains("Hue", error.Reason);
            Assert.Equal(7, item.Hue);
        }
        finally
        {
            item.Delete();
        }
    }

    [Fact]
    public void TypedWrite_OutOfRangeIntoShortLeaf_FailsAtThePath()
    {
        var item = new ShortTestItem { Small = 4 };
        try
        {
            var error = Assert.Throws<ScriptRuntimeError>(
                () => Execute(CompileValid("local a = 1\n  target.Small = 100000000000000000000"), null, null, item)
            );

            Assert.Equal(2, error.Line);
            Assert.Equal(3, error.Column);
            Assert.Contains("Small", error.Reason);
            Assert.Equal(4, item.Small);

            Execute(CompileValid("target.Small = -32768"), null, null, item);
            Assert.Equal(short.MinValue, item.Small);
        }
        finally
        {
            item.Delete();
        }
    }

    [Fact]
    public void ChainCache_IsCapped_ForPathsBuiltAtRunTime()
    {
        // Non-literal setOn paths are built per run, so each distinct one would otherwise add a cached chain.
        for (var i = 0; i < ScriptPropertyPath.MaxCachedChains + 100; i++)
        {
            var path = ScriptPropertyPath.Create("object", [$"NoSuchProperty{i}"], PropertyAccess.Write, 1, 1);
            Assert.Null(path.ResolveLeafType(typeof(Key), AccessLevel.GameMaster, out _));
        }

        Assert.True(
            ScriptPropertyPath.CachedChainCount <= ScriptPropertyPath.MaxCachedChains,
            $"{ScriptPropertyPath.CachedChainCount} cached chains"
        );
    }

    [Fact]
    public void IndexerPath_IsRejected_NotThrown()
    {
        var item = new IndexedTestItem();
        try
        {
            var read = Assert.Throws<ScriptRuntimeError>(
                () => Execute(CompileValid("local v = target.Item"), null, null, item)
            );
            Assert.Contains("cannot be used by scripts", read.Reason);

            var write = Assert.Throws<ScriptRuntimeError>(() => Execute(CompileValid("target.Item = 1"), null, null, item));
            Assert.Contains("cannot be used by scripts", write.Reason);
        }
        finally
        {
            item.Delete();
        }
    }

    [Fact]
    public void OpenGenericItemType_IsNotCreatable()
    {
        var error = ScriptItemFactory.CheckCreatable(typeof(GenericTestItem<>), AccessLevel.Owner);

        Assert.Contains("is not an item type", error);
    }

    [Fact]
    public void UnconstructibleItemType_IsRefused_BeforeAnyCompile()
    {
        Assert.Contains("not constructible", ScriptItemFactory.CheckCreatable(typeof(UnmarkedTestItem), AccessLevel.Owner));
    }
}

/// <summary>An item whose only script-visible member is an indexer (final review I2).</summary>
public class IndexedTestItem : Item
{
    [CommandProperty(AccessLevel.GameMaster)]
    public int this[int index]
    {
        get => index;
        set { }
    }
}

/// <summary>An open generic item type (final review I2).</summary>
public class GenericTestItem<T> : Item
{
    [Constructible]
    public GenericTestItem()
    {
    }
}

/// <summary>An item whose constructor carries no [Constructible].</summary>
public class UnmarkedTestItem : Item
{
}

/// <summary>An item with a short leaf, for range-checked typed writes (final review M6).</summary>
public class ShortTestItem : Item
{
    [CommandProperty(AccessLevel.GameMaster)]
    public short Small { get; set; }
}
