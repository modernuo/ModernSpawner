using System;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// <see cref="ScriptCompiler" />: per-kind parsing, the shared compile cache, and the empty script.
/// </summary>
[Collection(ScriptCompilerCollection.Name)]
public class ScriptCompilerTests
{
    [Fact]
    public void Condition_Kind_RejectsStatements()
    {
        var script = ScriptCompiler.Compile("x = 1", ScriptKind.TriggerWhen);

        Assert.False(script.IsValid);
        Assert.NotEmpty(script.Errors);
    }

    [Fact]
    public void Condition_Kind_RejectsLocals()
    {
        Assert.False(ScriptCompiler.Compile("local x = 1", ScriptKind.EntryCondition).IsValid);
    }

    [Fact]
    public void Condition_Kind_CompilesAnExpression()
    {
        var script = ScriptCompiler.Compile("trigMob and trigMob.Karma < 0", ScriptKind.TriggerWhen);

        Assert.True(script.IsValid);
        Assert.NotNull(script.Condition);
        Assert.Null(script.Body);
        Assert.Equal(0, script.LocalCount);
    }

    [Fact]
    public void Condition_TrailingTokens_AreError()
    {
        var script = ScriptCompiler.Compile("true false", ScriptKind.EntryCondition);

        Assert.False(script.IsValid);
        Assert.Equal(6, script.Errors[0].Column);
    }

    [Fact]
    public void Statement_Kind_CompilesABlock()
    {
        var script = ScriptCompiler.Compile("local x = 1", ScriptKind.AfterSpawn);

        Assert.True(script.IsValid);
        Assert.NotNull(script.Body);
        Assert.Null(script.Condition);
        Assert.Equal(ScriptKind.AfterSpawn, script.Kind);
        Assert.Equal("local x = 1", script.Source);
    }

    [Fact]
    public void Cache_SharesInstance_PerKindAndSource()
    {
        const string source = "local x = 1";

        var first = ScriptCompiler.Compile(source, ScriptKind.EntrySpawn);
        var second = ScriptCompiler.Compile(source, ScriptKind.EntrySpawn);
        var otherKind = ScriptCompiler.Compile(source, ScriptKind.EntryDeath);
        var otherBehavior = ScriptCompiler.Compile(source, ScriptKind.EntrySpawn, "guard");

        Assert.Same(first, second);
        Assert.NotSame(first, otherKind);
        Assert.NotSame(first, otherBehavior);
        Assert.Same(otherBehavior, ScriptCompiler.Compile(source, ScriptKind.EntrySpawn, "guard"));
        Assert.Equal("guard", otherBehavior.BehaviorName);
    }

    [Fact]
    public void Cache_SharesInvalidScripts_Too()
    {
        Assert.Same(
            ScriptCompiler.Compile("y = 1", ScriptKind.Activate),
            ScriptCompiler.Compile("y = 1", ScriptKind.Activate)
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n\t ")]
    public void Empty_Source_IsValidNoOp(string source)
    {
        var script = ScriptCompiler.Compile(source, ScriptKind.BeforeSpawn);

        Assert.True(script.IsValid);
        Assert.Empty(script.Errors);
        Assert.Same(CompiledScript.Empty(ScriptKind.BeforeSpawn), script);
        Assert.Equal(ScriptKind.BeforeSpawn, script.Kind);

        var frame = new ScriptFrame();
        frame.Initialize(script, null, null, null, null);
        Assert.Equal(StatementResult.Continue, script.Body.Execute(frame));
    }

    [Fact]
    public void Empty_Condition_IsValidNoOp()
    {
        var script = ScriptCompiler.Compile(" ", ScriptKind.TriggerWhen);

        Assert.True(script.IsValid);
        Assert.Same(CompiledScript.Empty(ScriptKind.TriggerWhen), script);
    }

    [Fact]
    public void Root_Names_AreCaseSensitive()
    {
        var script = ScriptCompiler.Compile("Target.Hits > 0", ScriptKind.TriggerWhen);

        Assert.False(script.IsValid);
        Assert.Equal("unknown name 'Target'", script.Errors[0].Message);
        Assert.Equal(1, script.Errors[0].Line);
        Assert.Equal(1, script.Errors[0].Column);
    }

    [Fact]
    public void Property_Names_AfterRoot_StayCaseInsensitive()
    {
        Assert.True(ScriptCompiler.Compile("trigMob.karma < 0", ScriptKind.TriggerWhen).IsValid);
    }

    [Fact]
    public void Frame_Initialize_BindsTheScript()
    {
        var script = ScriptCompiler.Compile("local a local b", ScriptKind.EntrySpawn);
        var frame = new ScriptFrame();

        frame.Initialize(script, null, null, null, null);
        Assert.Same(script, frame.Script);
        Assert.Equal(2, frame.LocalCount);
        Assert.Equal(ScriptKind.EntrySpawn, frame.Kind);

        frame.Reset();
        Assert.Null(frame.Script);
    }
    [Fact]
    public void CompilerException_BecomesAnInvalidScript()
    {
        ScriptFunctions.Register(
            new ScriptFunction(
                "throwingValidatorForTests", 0, 0, true, ScriptKindMask.All, ScriptValueKind.Nil,
                (_, _) => ScriptValue.Nil, (_, _) => throw new InvalidOperationException("boom")
            )
        );
        try
        {
            var script = ScriptCompiler.Compile("throwingValidatorForTests()", ScriptKind.EntrySpawn);

            Assert.False(script.IsValid);
            var error = Assert.Single(script.Errors);
            Assert.Equal("internal compiler error: InvalidOperationException: boom", error.Message);
            Assert.Equal(0, error.Line);
            Assert.Equal(0, error.Column);
            Assert.Same(script, ScriptCompiler.Compile("throwingValidatorForTests()", ScriptKind.EntrySpawn));
        }
        finally
        {
            ScriptFunctions.UnregisterForTests("throwingValidatorForTests");
            ScriptCompiler.ClearCache();
        }
    }
}
