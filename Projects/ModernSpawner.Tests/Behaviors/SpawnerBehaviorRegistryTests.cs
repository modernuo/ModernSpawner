using System;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Behaviors;

/// <summary>
/// <see cref="SpawnerBehaviors" />: registration by attribute, case-insensitive lookup, and the refusals that keep
/// a bad behaviour or function out of the registry.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnerBehaviorRegistryTests : IDisposable
{
    public void Dispose()
    {
        SpawnerBehaviors.UnregisterForTests("TestWaves");
        SpawnerBehaviors.UnregisterForTests("TestNoConstructor");
    }

    [Fact]
    public void Register_ValidBehavior_IsFoundCaseInsensitively()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));

        Assert.True(SpawnerBehaviors.TryGet("testwaves", out var info));
        Assert.Equal("TestWaves", info.Name);
        Assert.Equal("Test summary", info.Summary);
        Assert.Equal(typeof(TestWaves), info.Type);

        var first = info.Create();
        var second = info.Create();
        Assert.IsType<TestWaves>(first);
        Assert.IsType<TestWaves>(second);
        Assert.NotSame(first, second);

        Assert.Contains(info, SpawnerBehaviors.All);
        Assert.True(info.TryGetFunction("bump", out var bump));
        Assert.Equal("bump", bump.Name);
        Assert.False(info.TryGetFunction("Bump", out _));
    }

    [Fact]
    public void Register_DuplicateName_IsRefused()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));

        Assert.False(SpawnerBehaviors.Register(typeof(OtherTestWaves)));

        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.Equal(typeof(TestWaves), info.Type);
    }

    [Fact]
    public void Register_FunctionShadowingBuiltIn_IsSkipped()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));

        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.False(info.TryGetFunction("random", out _));
        Assert.True(info.TryGetFunction("bump", out _));
    }

    [Fact]
    public void Register_FunctionShadowingAction_IsSkipped()
    {
        ScriptActions.Configure();
        Assert.True(ScriptFunctions.TryGet("msg", out _));

        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));

        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.False(info.TryGetFunction("msg", out _));
    }

    [Fact]
    public void Register_DuplicateFunctionName_RegistersOneAndKeepsTheBehavior()
    {
        // Reflection does not order methods, so which of the two wins is unspecified; one is kept, not both.
        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));

        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.True(info.TryGetFunction("twice", out var twice));
        Assert.Equal("twice", twice.Name);
        Assert.True(info.TryGetFunction("bump", out _));
    }

    [Fact]
    public void Register_MaxArgsBelowMinArgs_IsSkipped()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));

        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.False(info.TryGetFunction("backwards", out _));
    }

    [Fact]
    public void Register_WrongMethodShape_IsSkipped()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));

        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.False(info.TryGetFunction("bad", out _));
        Assert.False(info.TryGetFunction("badStatic", out _));
    }

    [Fact]
    public void Register_MissingParameterlessConstructor_IsRefused()
    {
        Assert.False(SpawnerBehaviors.Register(typeof(TestNoConstructor)));
        Assert.False(SpawnerBehaviors.TryGet("TestNoConstructor", out _));
    }

    [Fact]
    public void Register_WithoutAttribute_IsRefused()
    {
        Assert.False(SpawnerBehaviors.Register(typeof(TestUnattributed)));
    }

    [Fact]
    public void Register_NotABehavior_IsRefused()
    {
        Assert.False(SpawnerBehaviors.Register(typeof(string)));
    }

    [SpawnerBehavior("TestWaves", "Test summary")]
    public sealed class TestWaves : SpawnerBehavior
    {
        [ScriptFunction("bump")]
        public ScriptValue Bump(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;

        [ScriptFunction("random", MinArgs = 2, MaxArgs = 2)]
        public ScriptValue Random(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;

        [ScriptFunction("msg", MinArgs = 1, MaxArgs = 2)]
        public ScriptValue Msg(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;

        [ScriptFunction("twice")]
        public ScriptValue TwiceA(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;

        [ScriptFunction("twice", MinArgs = 1, MaxArgs = 1)]
        public ScriptValue TwiceB(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;

        [ScriptFunction("backwards", MinArgs = 2, MaxArgs = 1)]
        public ScriptValue Backwards(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;

        [ScriptFunction("bad")]
        public int Bad() => 0;

        [ScriptFunction("badStatic")]
        public static ScriptValue BadStatic(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;
    }

    [SpawnerBehavior("TestWaves", "Another behaviour with the same name")]
    public sealed class OtherTestWaves : SpawnerBehavior
    {
    }

    [SpawnerBehavior("TestNoConstructor", "Needs an argument")]
    public sealed class TestNoConstructor : SpawnerBehavior
    {
        public TestNoConstructor(int waves) => Waves = waves;

        public int Waves { get; }
    }

    public sealed class TestUnattributed : SpawnerBehavior
    {
    }
}
