using System;
using System.Linq;
using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>Every script the gumps offer, as a help example or a Condition Builder piece, compiles where it is offered.</summary>
[Collection("Sequential ModernSpawner Tests")]
public class ScriptExampleTests
{
    private static void AssertCompiles(string source, ScriptKind kind)
    {
        var compiled = ScriptCompiler.Compile(source, kind);
        Assert.True(compiled.IsValid, $"{kind}: {source}: {(compiled.IsValid ? "" : compiled.Errors[0].ToString())}");
    }

    [Fact]
    public void HelpExamples_CompileAsTheirHooks()
    {
        AssertCompiles(ScriptsConfigGump.ActivateExample, ScriptKind.Activate);
        AssertCompiles(ScriptsConfigGump.DeactivateExample, ScriptKind.Deactivate);
        AssertCompiles(ScriptsConfigGump.BeforeSpawnExample, ScriptKind.BeforeSpawn);
        AssertCompiles(ScriptsConfigGump.AfterSpawnExample, ScriptKind.AfterSpawn);
        AssertCompiles(SpawnerEntryWizardGump.ConditionExample, ScriptKind.EntryCondition);
    }

    [Fact]
    public void ConditionBuilder_EntryPieces_CompileAsEntryConditions()
    {
        var pieces = ConditionBuilderGump.Pieces(ConditionBuilderTarget.Entry);

        Assert.NotEmpty(pieces);
        foreach (var (expression, isAction) in pieces)
        {
            Assert.False(isAction, $"{expression} is an action, which an entry condition cannot call");
            AssertCompiles(expression, ScriptKind.EntryCondition);
        }
    }

    [Theory]
    [InlineData(ConditionBuilderTarget.Spawner, true)]
    [InlineData(ConditionBuilderTarget.Entry, false)]
    public void ConditionBuilder_ShowsCancelOnlyForSpawnerScripts(ConditionBuilderTarget target, bool shown)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        try
        {
            var layout = GumpLayout.Compile(new ConditionBuilderGump(spawner, spawner.ModernEntries[0], target));

            Assert.Equal(shown, layout.Elements.Any(e => e.Text == "Cancel Spawn"));
            Assert.Empty(layout.FindProblems());
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void ConditionBuilder_SpawnerPieces_CompileInOnBeforeSpawn()
    {
        var pieces = ConditionBuilderGump.Pieces(ConditionBuilderTarget.Spawner);

        Assert.Contains(pieces, p => p.IsAction);
        foreach (var (expression, isAction) in pieces)
        {
            // A condition piece guards an action; an action piece is a statement on its own.
            AssertCompiles(isAction ? expression : $"if {expression} then cancel() end", ScriptKind.BeforeSpawn);
        }
    }
}
