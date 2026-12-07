using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Behaviors;

/// <summary>
/// Behaviour functions at compile time and run time: a script sees them only when compiled with the behaviour's
/// name, the attribute's arity and purity are checked like a built-in's, and a function that throws fails the run.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class BehaviorFunctionBindingTests : IDisposable
{
    private readonly ModernSpawner _spawner;

    public BehaviorFunctionBindingTests()
    {
        Assert.True(SpawnerBehaviors.Register(typeof(TestWaves)));
        Assert.True(SpawnerBehaviors.Register(typeof(TestOther)));
        ScriptCompiler.ClearCache();

        _spawner = new ModernSpawner();
    }

    public void Dispose()
    {
        SpawnerBehaviors.UnregisterForTests("TestWaves");
        SpawnerBehaviors.UnregisterForTests("TestOther");
        ScriptCompiler.ClearCache();

        _spawner.Delete();
    }

    [Fact]
    public void Binding_BehaviorFunction_VisibleOnlyWithItsName()
    {
        Assert.True(ScriptCompiler.Compile("bump()", ScriptKind.Activate, "TestWaves").IsValid);

        var unnamed = ScriptCompiler.Compile("bump()", ScriptKind.Activate);
        Assert.False(unnamed.IsValid);
        Assert.Equal("unknown function 'bump'", unnamed.Errors[0].Message);

        Assert.False(ScriptCompiler.Compile("bump()", ScriptKind.Activate, "Other").IsValid);
        Assert.False(ScriptCompiler.Compile("bump()", ScriptKind.Activate, "TestOther").IsValid);
    }

    [Fact]
    public void Binding_BehaviorName_IsCaseInsensitive()
    {
        Assert.True(ScriptCompiler.Compile("bump()", ScriptKind.Activate, "testwaves").IsValid);
    }

    [Fact]
    public void Binding_ImpureBehaviorFunction_RefusedInCondition()
    {
        var impure = ScriptCompiler.Compile("bump()", ScriptKind.EntryCondition, "TestWaves");
        Assert.False(impure.IsValid);
        Assert.Equal("'bump' has side effects and is not allowed in EntryCondition", impure.Errors[0].Message);

        Assert.True(ScriptCompiler.Compile("ready()", ScriptKind.EntryCondition, "TestWaves").IsValid);
    }

    [Fact]
    public void Binding_Arity_FromAttribute()
    {
        var script = ScriptCompiler.Compile("take2()", ScriptKind.Activate, "TestWaves");

        Assert.False(script.IsValid);
        Assert.Equal("'take2' takes 1 argument, got 0", script.Errors[0].Message);
        Assert.True(ScriptCompiler.Compile("take2(1)", ScriptKind.Activate, "TestWaves").IsValid);
    }

    [Fact]
    public void Binding_PureFunctionResult_ReachesCondition()
    {
        _spawner.SetBehaviorFromImport("TestWaves", null);

        Assert.True(
            ScriptRunner.EvaluateCondition(
                ScriptCompiler.Compile("level() == 7", ScriptKind.EntryCondition, "TestWaves"), _spawner, null, null
            )
        );
        Assert.False(
            ScriptRunner.EvaluateCondition(
                ScriptCompiler.Compile("level() == 8", ScriptKind.EntryCondition, "TestWaves"), _spawner, null, null
            )
        );
    }

    [Fact]
    public void Binding_BehaviorFunction_RunsOnAttachedInstance()
    {
        _spawner.SetBehaviorFromImport("TestWaves", null);
        TestWaves.Calls = 0;

        var result = ScriptRunner.Run(
            ScriptCompiler.Compile("bump()", ScriptKind.Activate, "TestWaves"), _spawner, null, null, null
        );

        Assert.Equal(ScriptResult.Completed, result);
        Assert.Equal(1, TestWaves.Calls);
    }

    [Fact]
    public void Binding_FunctionThrows_ScriptFails()
    {
        _spawner.SetBehaviorFromImport("TestWaves", null);

        var result = ScriptRunner.Run(
            ScriptCompiler.Compile("boom()", ScriptKind.Activate, "TestWaves"), _spawner, null, null, null
        );

        Assert.Equal(ScriptResult.Failed, result);
    }

    [Fact]
    public void Binding_FunctionThrows_BecomesActionError()
    {
        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.True(info.TryGetFunction("boom", out var boom));
        _spawner.SetBehaviorFromImport("TestWaves", null);
        var frame = Frame();

        var error = Assert.Throws<ScriptActionError>(() => boom.Invoke(frame, []));
        Assert.Equal("'boom': boom", error.Message);
    }

    [Fact]
    public void Binding_FunctionThrows_NamesFunctionOnEveryCall()
    {
        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.True(info.TryGetFunction("boom", out var boom));
        _spawner.SetBehaviorFromImport("TestWaves", null);
        var frame = Frame();

        // The log is rate-limited but the failure is not: each call still carries the function's name.
        for (var i = 0; i < 3; i++)
        {
            var error = Assert.Throws<ScriptActionError>(() => boom.Invoke(frame, []));
            Assert.Equal("'boom': boom", error.Message);
        }
    }

    [Fact]
    public void Import_Dto_BehaviorFunctionInScript_NotReportedInvalid()
    {
        var broadcast = BeginBroadcastCapture();
        try
        {
            var dto = new ModernSpawnerDto
            {
                Guid = Guid.NewGuid(),
                Location = new Point3D(1500, 1500, 0),
                Map = Map.Felucca,
                Count = 1,
                MinDelay = TimeSpan.FromMinutes(5),
                MaxDelay = TimeSpan.FromMinutes(10),
                Entries = [],
                OnActivateScript = "bump()",
                BehaviorName = "testwaves"
            };

            var loaded = (ModernSpawner)dto.ToSpawner();
            try
            {
                Assert.Empty(broadcast);
                Assert.Equal("TestWaves", loaded.BehaviorName);
                Assert.IsType<TestWaves>(loaded.Behavior);
            }
            finally
            {
                loaded.Delete();
            }
        }
        finally
        {
            EndBroadcastCapture();
        }
    }

    [Fact]
    public void ApplyDtoInPlace_BehaviorFunctionInScripts_NotReportedInvalid()
    {
        var source = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        ModernSpawnerDto dto;
        try
        {
            source.SetBehaviorFromImport("TestWaves", null);
            source.SetScriptFromImport(SpawnerScriptHook.Activate, "bump()", null);
            source.ModernEntries[0].SetScriptFromImport(EntryScriptHook.Spawn, "bump()", null);
            source.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
            dto = (ModernSpawnerDto)source.ToDto();
        }
        finally
        {
            source.Delete();
        }

        var target = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Bird");
        target.MoveToWorld(new Point3D(1510, 1500, 0), Map.Felucca);
        var broadcast = BeginBroadcastCapture();
        try
        {
            target.ApplyDtoInPlace(dto);

            Assert.Empty(broadcast);
            Assert.IsType<TestWaves>(target.Behavior);
            Assert.True(target.GetScript(SpawnerScriptHook.Activate).IsValid);
            Assert.True(target.ModernEntries[0].GetScript(EntryScriptHook.Spawn).IsValid);
        }
        finally
        {
            EndBroadcastCapture();
            target.Delete();
        }
    }

    [Fact]
    public void SetBehaviorFromImport_KeepsRegisteredSpelling()
    {
        _spawner.SetBehaviorFromImport("  testwaves ", null);

        Assert.Equal("TestWaves", _spawner.BehaviorName);
        Assert.IsType<TestWaves>(_spawner.Behavior);
    }

    private static List<string> BeginBroadcastCapture()
    {
        var lines = new List<string>();
        ModernSpawnerAccess.SetForTests();
        ScriptFailureBroadcast.ResetForTests();
        ScriptFailureBroadcast.TestSink = lines.Add;
        ScriptFailureBroadcast.Clock = static () => 1_000_000;
        return lines;
    }

    private static void EndBroadcastCapture() => ScriptFailureBroadcast.ResetForTests();

    [Fact]
    public void Binding_BehaviorNotAttached_ScriptFails()
    {
        Assert.True(SpawnerBehaviors.TryGet("TestWaves", out var info));
        Assert.True(info.TryGetFunction("bump", out var bump));
        var frame = Frame();

        var error = Assert.Throws<ScriptActionError>(() => bump.Invoke(frame, []));
        Assert.Equal("'bump': behaviour 'TestWaves' is not attached", error.Message);

        _spawner.SetBehaviorFromImport("TestOther", null);
        Assert.Throws<ScriptActionError>(() => bump.Invoke(frame, []));

        Assert.Equal(
            ScriptResult.Failed,
            ScriptRunner.Run(ScriptCompiler.Compile("bump()", ScriptKind.Activate, "TestWaves"), _spawner, null, null, null)
        );
    }

    private ScriptFrame Frame()
    {
        var frame = new ScriptFrame();
        frame.Initialize(ScriptKind.Activate, _spawner, null, null, null);
        return frame;
    }

    [SpawnerBehavior("TestWaves", "Test summary")]
    public sealed class TestWaves : SpawnerBehavior
    {
        public static int Calls;

        [ScriptFunction("bump")]
        public ScriptValue Bump(ScriptFrame frame, ExpressionNode[] args)
        {
            Calls++;
            return ScriptValue.Nil;
        }

        [ScriptFunction("ready", Pure = true, Result = ScriptValueKind.Boolean)]
        public ScriptValue Ready(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.True;

        [ScriptFunction("level", Pure = true, Result = ScriptValueKind.Number)]
        public ScriptValue Level(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.From(7.0);

        [ScriptFunction("take2", MinArgs = 1, MaxArgs = 1)]
        public ScriptValue Take2(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.Nil;

        [ScriptFunction("boom")]
        public ScriptValue Boom(ScriptFrame frame, ExpressionNode[] args) =>
            throw new InvalidOperationException("boom");
    }

    [SpawnerBehavior("TestOther", "Another behaviour")]
    public sealed class TestOther : SpawnerBehavior
    {
    }
}
