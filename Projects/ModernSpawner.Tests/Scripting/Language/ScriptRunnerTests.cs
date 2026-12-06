using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;
using LanguageScript = Server.Engines.ModernSpawner.Scripting.Language.CompiledScript;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// <see cref="ScriptRunner" />: stop-on-failure without rollback, fail-closed conditions, deleted roots
/// reading as nil, the frame pool's depth guard, and engine bugs that never escape a run (spec §6.2).
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ScriptRunnerTests : IDisposable
{
    // Test-only functions: unique names, removed again in Dispose.
    private const string RecordName = "runnerTestRecord";
    private const string CancelName = "runnerTestCancel";
    private const string RecurseName = "runnerTestRecurse";
    private const string ThrowName = "runnerTestThrow";
    private const string CaptureName = "runnerTestCapture";
    private const string DeleteTrigMobName = "runnerTestDeleteTrigMob";

    private static readonly List<string> _records = [];
    private static readonly List<int> _recurseDepths = [];
    private static readonly List<ScriptResult> _recurseResults = [];
    private static LanguageScript _recurseScript;
    private static ScriptFrame _captured;

    private readonly ModernSpawner _spawner;

    public ScriptRunnerTests()
    {
        Register(RecordName, 1, 1, Record);
        Register(CancelName, 0, 0, Cancel);
        Register(RecurseName, 0, 0, Recurse);
        Register(ThrowName, 0, 0, static (_, _) => throw new InvalidOperationException("test engine bug"));
        Register(CaptureName, 0, 0, Capture);
        Register(DeleteTrigMobName, 0, 0, DeleteTrigMob);
        ScriptCompiler.ClearCache();

        _records.Clear();
        _recurseDepths.Clear();
        _recurseResults.Clear();
        _recurseScript = null;
        _captured = null;

        _spawner = new ModernSpawner();
    }

    public void Dispose()
    {
        ScriptFunctions.UnregisterForTests(RecordName);
        ScriptFunctions.UnregisterForTests(CancelName);
        ScriptFunctions.UnregisterForTests(RecurseName);
        ScriptFunctions.UnregisterForTests(ThrowName);
        ScriptFunctions.UnregisterForTests(CaptureName);
        ScriptFunctions.UnregisterForTests(DeleteTrigMobName);
        ScriptCompiler.ClearCache();

        _spawner.Delete();
    }

    private static void Register(
        string name, int minArgs, int maxArgs, Func<ScriptFrame, ExpressionNode[], ScriptValue> invoke
    ) =>
        ScriptFunctions.Register(
            new ScriptFunction(name, minArgs, maxArgs, false, ScriptKindMask.All, ScriptValueKind.Nil, invoke)
        );

    private static ScriptValue Record(ScriptFrame frame, ExpressionNode[] args)
    {
        _records.Add(args[0].Evaluate(frame).ToString());
        return ScriptValue.Nil;
    }

    private static ScriptValue Cancel(ScriptFrame frame, ExpressionNode[] args)
    {
        frame.Cancelled = true;
        return ScriptValue.Nil;
    }

    private static ScriptValue Recurse(ScriptFrame frame, ExpressionNode[] args)
    {
        _recurseDepths.Add(ScriptRunner.Depth);
        _recurseResults.Add(ScriptRunner.Run(_recurseScript, frame.Spawner, frame.Entry, frame.Target, frame.TrigMob));
        return ScriptValue.Nil;
    }

    private static ScriptValue Capture(ScriptFrame frame, ExpressionNode[] args)
    {
        _captured = frame;
        return ScriptValue.Nil;
    }

    private static ScriptValue DeleteTrigMob(ScriptFrame frame, ExpressionNode[] args)
    {
        frame.TrigMob.Delete();
        return ScriptValue.Nil;
    }

    private static LanguageScript CompileValid(string source, ScriptKind kind)
    {
        var script = ScriptCompiler.Compile(source, kind);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? script.Errors[0].ToString() : "no errors");
        return script;
    }

    private ScriptResult Run(string source, Mobile trigMob = null, IEntity target = null) =>
        ScriptRunner.Run(CompileValid(source, ScriptKind.EntrySpawn), _spawner, null, target, trigMob);

    private bool When(string source, Mobile trigMob = null) =>
        ScriptRunner.EvaluateCondition(CompileValid(source, ScriptKind.TriggerWhen), _spawner, null, trigMob);

    private static Mobile DeletedMobile()
    {
        var mobile = new Mobile();
        mobile.Delete();
        return mobile;
    }

    [Fact]
    public void Failure_StopsScript_KeepsEarlierEffects()
    {
        var result = Run($"{RecordName}(\"a\")\nlocal x = nil < 1\n{RecordName}(\"b\")");

        Assert.Equal(ScriptResult.Failed, result);
        Assert.Equal(["a"], _records);
        Assert.Equal(0, ScriptRunner.Depth);
    }

    [Fact]
    public void Run_Completes()
    {
        Assert.Equal(ScriptResult.Completed, Run($"{RecordName}(1)\nreturn\n{RecordName}(2)"));
        Assert.Equal(["1"], _records);
    }

    [Fact]
    public void Run_CancelledFrame_ReturnsCancelled()
    {
        Assert.Equal(ScriptResult.Cancelled, Run($"{CancelName}()\n{RecordName}(1)"));
        Assert.Equal(["1"], _records);
    }

    [Fact]
    public void Run_EmptyOrInvalidOrNull_IsSkipped()
    {
        Assert.Equal(
            ScriptResult.Skipped,
            ScriptRunner.Run(ScriptCompiler.Compile("", ScriptKind.EntrySpawn), _spawner, null, null, null)
        );
        Assert.Equal(
            ScriptResult.Skipped,
            ScriptRunner.Run(LanguageScript.Empty(ScriptKind.Activate), _spawner, null, null, null)
        );

        var invalid = ScriptCompiler.Compile("local = ", ScriptKind.EntrySpawn);
        Assert.False(invalid.IsValid);
        Assert.Equal(ScriptResult.Skipped, ScriptRunner.Run(invalid, _spawner, null, null, null));
        Assert.Equal(ScriptResult.Skipped, ScriptRunner.Run(null, _spawner, null, null, null));
    }

    [Fact]
    public void Condition_Failure_IsFalse()
    {
        Assert.False(When("nil < 1"));
        Assert.Equal(0, ScriptRunner.Depth);
    }

    [Fact]
    public void Condition_True_IsTrue()
    {
        Assert.True(When("1 < 2"));
        Assert.False(When("1 > 2"));
    }

    [Fact]
    public void Condition_Empty_IsTrue()
    {
        var compiledEmpty = ScriptCompiler.Compile("", ScriptKind.TriggerWhen);
        Assert.True(ScriptRunner.EvaluateCondition(compiledEmpty, _spawner, null, null));

        var empty = LanguageScript.Empty(ScriptKind.EntryCondition);
        Assert.True(ScriptRunner.EvaluateCondition(empty, _spawner, null, null));
        Assert.True(ScriptRunner.EvaluateCondition(null, _spawner, null, null));
    }

    [Fact]
    public void Condition_Invalid_IsFalse()
    {
        var invalid = ScriptCompiler.Compile("1 +", ScriptKind.TriggerWhen);
        Assert.False(invalid.IsValid);
        Assert.False(ScriptRunner.EvaluateCondition(invalid, _spawner, null, null));
    }

    [Fact]
    public void NilTrigMob_Read_FailsCondition()
    {
        Assert.False(When("trigMob.Karma < 0"));
        Assert.False(When("not (trigMob.Karma < 0)"));
    }

    [Fact]
    public void NilTrigMob_Guarded_IsFalse()
    {
        Assert.False(When("trigMob and trigMob.Karma < 0"));
        Assert.True(When("not trigMob"));
    }

    [Fact]
    public void DeletedTrigMob_Read_FailsCondition()
    {
        var mobile = DeletedMobile();

        // Unguarded: the read through the deleted root fails, and a failing condition is false either way.
        Assert.False(When("trigMob.Karma < 0", mobile));
        Assert.False(When("not (trigMob.Karma < 0)", mobile));
    }

    [Fact]
    public void DeletedTrigMob_Guarded_IsFalse()
    {
        var mobile = DeletedMobile();

        Assert.False(When("trigMob and trigMob.Karma < 0", mobile));
        Assert.True(When("not trigMob", mobile));
        Assert.True(When("trigMob == nil", mobile));
    }

    [Fact]
    public void DeletedRoots_GuardInBody_CompletesAndUnguardedFails()
    {
        var mobile = DeletedMobile();
        var target = DeletedMobile();

        Assert.Equal(
            ScriptResult.Completed,
            Run(
                $"if trigMob then {RecordName}(\"mob\") end\nif target then {RecordName}(\"target\") end\n{RecordName}(\"after\")",
                mobile,
                target
            )
        );
        Assert.Equal(["after"], _records);

        Assert.Equal(ScriptResult.Failed, Run("local k = trigMob.Karma", mobile));
        Assert.Equal(ScriptResult.Failed, Run("local h = target.Hits", null, target));
    }

    [Fact]
    public void DeletedEntityInLocal_ReadsAsNil()
    {
        var mobile = new Mobile();

        var result = Run(
            $"local m = trigMob\n{DeleteTrigMobName}()\nif m then {RecordName}(\"alive\") else {RecordName}(\"gone\") end",
            mobile
        );

        Assert.Equal(ScriptResult.Completed, result);
        Assert.Equal(["gone"], _records);
    }

    [Fact]
    public void LiveTrigMob_Guarded_ReadsThrough()
    {
        var mobile = new Mobile { Karma = -10 };
        try
        {
            Assert.True(When("trigMob and trigMob.Karma < 0", mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void DepthGuard_At11_Fails()
    {
        _recurseScript = CompileValid($"{RecurseName}()", ScriptKind.EntrySpawn);

        var result = ScriptRunner.Run(_recurseScript, _spawner, null, null, null);

        // The outer run plus ten nested runs use all 11 frames; the 12th nested call is refused.
        Assert.Equal(ScriptResult.Completed, result);
        Assert.Equal(11, _recurseDepths.Count);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11], _recurseDepths);
        // Results arrive innermost first: the refused 12th run, then the ten nested runs that completed.
        Assert.Equal(11, _recurseResults.Count);
        Assert.Equal(ScriptResult.Failed, _recurseResults[0]);
        for (var i = 1; i < _recurseResults.Count; i++)
        {
            Assert.Equal(ScriptResult.Completed, _recurseResults[i]);
        }

        Assert.Equal(0, ScriptRunner.Depth);
    }

    [Fact]
    public void Run_DoesNotThrow_OnEngineBug()
    {
        var result = Run($"{RecordName}(1)\n{ThrowName}()\n{RecordName}(2)");

        Assert.Equal(ScriptResult.Failed, result);
        Assert.Equal(["1"], _records);
        Assert.Equal(0, ScriptRunner.Depth);
    }

    [Fact]
    public void Run_ReturnsFrame_WithNoReferencesLeft()
    {
        var mobile = new Mobile();
        try
        {
            var result = Run($"local m = trigMob\n{CaptureName}()\n{CancelName}()", mobile, mobile);
            Assert.Equal(ScriptResult.Cancelled, result);

            Assert.NotNull(_captured);
            Assert.Null(_captured.Spawner);
            Assert.Null(_captured.TrigMob);
            Assert.Null(_captured.Target);
            Assert.Null(_captured.Script);
            Assert.True(_captured.Locals[0].IsNil);
            Assert.False(_captured.Cancelled);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void FailureLog_IsRateLimitedPerScriptAndLine()
    {
        var script = CompileValid($"{RecordName}(\"rate-limit\")", ScriptKind.EntrySpawn);

        Assert.True(ScriptRunner.ShouldLog(script, 3));
        Assert.False(ScriptRunner.ShouldLog(script, 3));
        Assert.True(ScriptRunner.ShouldLog(script, 4));
    }
}
