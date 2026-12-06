using System;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// Compile-time binding (spec §5.2, §5.3): every call resolves to a <see cref="ScriptFunction" /> with its
/// arity checked, impure functions are rejected in the pure kinds, and each hook sees only its own roots.
/// </summary>
[Collection(ScriptCompilerCollection.Name)]
public sealed class BinderTests : IDisposable
{
    // Test-only functions: unique names, removed again in Dispose.
    private const string ImpureName = "binderTestAction";
    private const string BeforeSpawnOnlyName = "binderTestBeforeSpawnOnly";

    public BinderTests()
    {
        ScriptFunctions.Register(
            new ScriptFunction(
                ImpureName, 0, 0, false, ScriptKindMask.All, ScriptValueKind.Nil, static (_, _) => ScriptValue.Nil
            )
        );
        ScriptFunctions.Register(
            new ScriptFunction(
                BeforeSpawnOnlyName, 0, 0, false, ScriptKindMask.BeforeSpawn, ScriptValueKind.Nil,
                static (_, _) => ScriptValue.Nil
            )
        );
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
        ScriptFunctions.UnregisterForTests(ImpureName);
        ScriptFunctions.UnregisterForTests(BeforeSpawnOnlyName);
        ScriptCompiler.ClearCache();
    }

    private static ScriptError SingleError(string source, ScriptKind kind)
    {
        var script = ScriptCompiler.Compile(source, kind);
        Assert.False(script.IsValid);
        return Assert.Single(script.Errors);
    }

    private static void AssertValid(string source, ScriptKind kind)
    {
        var script = ScriptCompiler.Compile(source, kind);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? script.Errors[0].ToString() : "no errors");
    }

    [Fact]
    public void Unknown_Function_IsCompileError()
    {
        var error = SingleError("1 + noSuchFunction(1)", ScriptKind.TriggerWhen);

        Assert.Equal("unknown function 'noSuchFunction'", error.Message);
        Assert.Equal(1, error.Line);
        Assert.Equal(5, error.Column);
    }

    [Fact]
    public void Arity_TooMany_IsCompileError()
    {
        var error = SingleError("abs(1, 2)", ScriptKind.TriggerWhen);

        Assert.Equal("'abs' takes 1 argument, got 2", error.Message);
        Assert.Equal(1, error.Column);
    }

    [Theory]
    [InlineData("min(5)", "'min' takes at least 2 arguments, got 1")]
    [InlineData("abs()", "'abs' takes 1 argument, got 0")]
    [InlineData("playersNearby(1, 2)", "'playersNearby' takes 0 to 1 arguments, got 2")]
    [InlineData("carries(trigMob)", "'carries' takes 2 to 3 arguments, got 1")]
    public void Arity_Mismatch_IsCompileError(string source, string message)
    {
        Assert.Equal(message, SingleError(source, ScriptKind.TriggerWhen).Message);
    }

    [Fact]
    public void Target_In_BeforeSpawn_IsCompileError()
    {
        var error = SingleError("local x = 1\nx = target.Hits", ScriptKind.BeforeSpawn);

        Assert.Equal("'target' is not available in BeforeSpawn", error.Message);
        Assert.Equal(2, error.Line);
        Assert.Equal(5, error.Column);
    }

    [Fact]
    public void Target_Assignment_In_AfterSpawn_IsCompileError()
    {
        var error = SingleError("target.Hue = 5", ScriptKind.AfterSpawn);

        Assert.Equal("'target' is not available in AfterSpawn", error.Message);
    }

    [Theory]
    [InlineData("target", ScriptKind.EntrySpawn, true)]
    [InlineData("target", ScriptKind.EntryDeath, true)]
    [InlineData("target", ScriptKind.Activate, false)]
    [InlineData("target", ScriptKind.Deactivate, false)]
    [InlineData("target", ScriptKind.BeforeSpawn, false)]
    [InlineData("target", ScriptKind.AfterSpawn, false)]
    [InlineData("target", ScriptKind.EntryCondition, false)]
    [InlineData("target", ScriptKind.TriggerWhen, false)]
    [InlineData("entry", ScriptKind.EntrySpawn, true)]
    [InlineData("entry", ScriptKind.EntryDeath, true)]
    [InlineData("entry", ScriptKind.EntryCondition, true)]
    [InlineData("entry", ScriptKind.Activate, false)]
    [InlineData("entry", ScriptKind.BeforeSpawn, false)]
    [InlineData("entry", ScriptKind.AfterSpawn, false)]
    [InlineData("entry", ScriptKind.TriggerWhen, false)]
    [InlineData("trigMob", ScriptKind.Activate, true)]
    [InlineData("trigMob", ScriptKind.Deactivate, true)]
    [InlineData("trigMob", ScriptKind.BeforeSpawn, true)]
    [InlineData("trigMob", ScriptKind.TriggerWhen, true)]
    [InlineData("spawner", ScriptKind.Activate, true)]
    [InlineData("spawner", ScriptKind.EntryCondition, true)]
    [InlineData("spawner", ScriptKind.TriggerWhen, true)]
    public void Roots_FollowTheHookTable(string root, ScriptKind kind, bool allowed)
    {
        var source = CompiledScript.IsConditionKind(kind) ? $"{root} ~= nil" : $"local x = {root}";
        var script = ScriptCompiler.Compile(source, kind);

        Assert.Equal(allowed, script.IsValid);
        if (!allowed)
        {
            Assert.Equal($"'{root}' is not available in {kind}", Assert.Single(script.Errors).Message);
        }
    }

    [Theory]
    [InlineData(ScriptKind.TriggerWhen)]
    [InlineData(ScriptKind.EntryCondition)]
    public void Impure_In_When_IsCompileError(ScriptKind kind)
    {
        var error = SingleError($"{ImpureName}()", kind);

        Assert.Equal($"'{ImpureName}' has side effects and is not allowed in {kind}", error.Message);
        Assert.Equal(1, error.Column);
    }

    [Fact]
    public void Impure_In_StatementHook_Binds()
    {
        AssertValid($"{ImpureName}()", ScriptKind.EntrySpawn);
    }

    [Fact]
    public void Function_OutsideItsAllowedKinds_IsCompileError()
    {
        AssertValid($"{BeforeSpawnOnlyName}()", ScriptKind.BeforeSpawn);

        var error = SingleError($"{BeforeSpawnOnlyName}()", ScriptKind.AfterSpawn);
        Assert.Equal($"'{BeforeSpawnOnlyName}' is not available in AfterSpawn", error.Message);
    }

    [Theory]
    [InlineData("Random(1, 2)", "Random")]
    [InlineData("MIN(5, 10)", "MIN")]
    [InlineData("isnight()", "isnight")]
    public void FunctionNames_AreCaseSensitive(string source, string name)
    {
        Assert.Equal($"unknown function '{name}'", SingleError(source, ScriptKind.TriggerWhen).Message);
    }

    [Fact]
    public void Calls_AreBoundToTheirFunction()
    {
        var script = ScriptCompiler.Compile("abs(-1) > 0", ScriptKind.TriggerWhen);

        var comparison = Assert.IsType<BinaryExpression>(script.Condition);
        var call = Assert.IsType<FunctionCallExpression>(comparison.Left);
        Assert.True(ScriptFunctions.TryGet("abs", out var abs));
        Assert.Same(abs, call.Function);
    }

    [Fact]
    public void Calls_InsideIfBlocks_AreBound()
    {
        var error = SingleError("if true then local x = 1 else local y = nope() end", ScriptKind.EntrySpawn);

        Assert.Equal("unknown function 'nope'", error.Message);
    }

    [Fact]
    public void Property_Call_IsCompileError()
    {
        var script = ScriptCompiler.Compile("trigMob.abs(1)", ScriptKind.TriggerWhen);

        Assert.False(script.IsValid);
    }

    [Fact]
    public void Register_DuplicateName_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ScriptFunctions.Register(
                new ScriptFunction("abs", 1, 1, true, ScriptKindMask.All, ScriptValueKind.Number, static (_, _) => default)
            )
        );
    }

    [Fact]
    public void LegacyWhen_AppliesTriggerWhenRules()
    {
        var engine = new ExpressionEngine();

        Assert.True(engine.Compile("abs(-2) > 1").IsValid);
        Assert.False(engine.Compile("Abs(-2) > 1").IsValid);
        Assert.False(engine.Compile("target.Hits > 0").IsValid);
        Assert.False(engine.Compile("entry.Count > 0").IsValid);
        Assert.False(engine.Compile($"{ImpureName}()").IsValid);
    }
}
