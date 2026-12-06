using System.Linq;
using System.Text;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// The statement layer of the script language (spec §5.1): blocks, locals and their scopes, <c>if</c> chains,
/// assignment, calls, <c>return</c>, and line:column compile errors.
/// </summary>
[Collection(ScriptCompilerCollection.Name)]
public class StatementParserTests
{
    private static CompiledScript Compile(string source) => ScriptCompiler.Compile(source, ScriptKind.EntrySpawn);

    private static CompiledScript CompileValid(string source)
    {
        var script = Compile(source);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? script.Errors[0].ToString() : "no errors");
        return script;
    }

    private static ScriptError SingleError(string source)
    {
        var script = Compile(source);
        Assert.False(script.IsValid);
        return Assert.Single(script.Errors);
    }

    /// <summary>Runs a valid script on a frame with no roots and returns the frame for its locals.</summary>
    private static ScriptFrame Run(CompiledScript script, out StatementResult result)
    {
        var frame = new ScriptFrame();
        frame.Initialize(script, null, null, null, null);
        result = script.Body.Execute(frame);
        return frame;
    }

    [Theory]
    [InlineData("true", "false", 1.0)]
    [InlineData("false", "true", 2.0)]
    [InlineData("false", "false", 3.0)]
    public void Parses_OneLine_IfElseifElseEnd(string a, string b, double expected)
    {
        var script = CompileValid(
            $"local a = {a} local b = {b} local x if a then x = 1 elseif b then x = 2 else x = 3 end"
        );

        Assert.Equal(3, script.LocalCount);

        var frame = Run(script, out var result);
        Assert.Equal(StatementResult.Continue, result);
        Assert.Equal(expected, frame.Locals[2].Number);
    }

    [Fact]
    public void Undeclared_Name_IsError_WithPosition()
    {
        var error = SingleError("y = 1");

        Assert.Equal("unknown name 'y'", error.Message);
        Assert.Equal(1, error.Line);
        Assert.Equal(1, error.Column);
    }

    [Fact]
    public void Undeclared_Name_InExpression_IsError_WithPosition()
    {
        var error = SingleError("local x = 1\nx = x + yy");

        Assert.Equal("unknown name 'yy'", error.Message);
        Assert.Equal(2, error.Line);
        Assert.Equal(9, error.Column);
    }

    [Fact]
    public void Missing_End_IsError()
    {
        var error = SingleError("local x if true then x = 1");

        Assert.Contains("'end' expected", error.Message);
        Assert.Equal(1, error.Line);
        Assert.Equal(27, error.Column);
    }

    [Fact]
    public void Stray_End_IsError()
    {
        var error = SingleError("local x end");

        Assert.Contains("'end'", error.Message);
        Assert.Equal(9, error.Column);
    }

    [Fact]
    public void Expression_Assign_IsError()
    {
        var error = SingleError("local a local b local x = a = b");

        // The error is at the second '='.
        Assert.Equal(1, error.Line);
        Assert.Equal(29, error.Column);
    }

    [Fact]
    public void Local_IsScopedToItsIfBlock()
    {
        CompileValid("if true then local y = 1 y = 2 end");

        var error = SingleError("if true then local y = 1 end y = 2");
        Assert.Equal("unknown name 'y'", error.Message);
        Assert.Equal(30, error.Column);
    }

    [Fact]
    public void Local_RedeclaredInSameScope_IsError()
    {
        var error = SingleError("local x = 1 local x = 2");

        Assert.Contains("'x'", error.Message);
        Assert.Equal(19, error.Column);
    }

    [Fact]
    public void Local_ShadowingInInnerBlock_IsAllowed()
    {
        var script = CompileValid("local x = 1 if true then local x = 2 end");
        var frame = Run(script, out _);

        Assert.Equal(1.0, frame.Locals[0].Number);
    }

    [Fact]
    public void Local_IsNotVisibleInItsOwnInitializer()
    {
        var error = SingleError("local x = x");

        Assert.Equal("unknown name 'x'", error.Message);
        Assert.Equal(11, error.Column);
    }

    [Fact]
    public void Local_CannotNameARoot()
    {
        var error = SingleError("local target = 1");

        Assert.Contains("'target'", error.Message);
    }

    [Fact]
    public void Locals_BeyondFrameCap_AreError()
    {
        var source = new StringBuilder();
        for (var i = 0; i <= ScriptFrame.MaxLocals; i++)
        {
            source.Append("local v").Append(i).Append(' ');
        }

        var error = SingleError(source.ToString());
        Assert.Contains("too many locals", error.Message);

        source.Clear();
        for (var i = 0; i < ScriptFrame.MaxLocals; i++)
        {
            source.Append("local v").Append(i).Append(' ');
        }

        Assert.Equal(ScriptFrame.MaxLocals, CompileValid(source.ToString()).LocalCount);
    }

    [Fact]
    public void Return_EndsScriptEarly()
    {
        var script = CompileValid("local x = 1 if x == 1 then return end x = 2");

        var frame = Run(script, out var result);
        Assert.Equal(StatementResult.Return, result);
        Assert.Equal(1.0, frame.Locals[0].Number);
    }

    [Theory]
    [InlineData("return\nlocal x = 1", 2, 1)]
    [InlineData("local x = 1 return; x = 2", 1, 21)]
    [InlineData("if true then return local y = 1 end", 1, 21)]
    [InlineData("local x return x = 1", 1, 16)]
    public void Return_FollowedByAStatement_IsError(string source, int line, int column)
    {
        var error = SingleError(source);

        Assert.Equal("'return' must be the last statement in its block", error.Message);
        Assert.Equal(line, error.Line);
        Assert.Equal(column, error.Column);
    }

    [Theory]
    [InlineData("return")]
    [InlineData("return;")]
    [InlineData("if true then return else return end")]
    [InlineData("if true then return; elseif false then return end")]
    public void Return_AsLastStatement_Parses(string source)
    {
        CompileValid(source);
    }

    [Fact]
    public void Statements_AcceptSemicolonsAndNewlines()
    {
        var script = CompileValid("local x = 1;\nlocal y = x .. \"a\";\r\nx = 2;");

        var frame = Run(script, out _);
        Assert.Equal(2.0, frame.Locals[0].Number);
        Assert.Equal("1a", frame.Locals[1].Object);
    }

    [Fact]
    public void Comments_AreSkipped()
    {
        CompileValid("local x = 1 -- set x\n-- whole-line comment\nx = 2");
    }

    [Fact]
    public void Call_IsAStatement()
    {
        CompileValid("abs(1)");
    }

    [Fact]
    public void Expression_AsStatement_IsError()
    {
        var error = SingleError("local x = 1 x + 1");

        Assert.Equal(15, error.Column);
    }

    [Fact]
    public void Root_WithoutPath_IsNotAssignable()
    {
        var error = SingleError("target = 1");

        Assert.Contains("'target'", error.Message);
        Assert.Equal(1, error.Column);
    }

    [Fact]
    public void Root_PathAssignment_Parses()
    {
        CompileValid("target.Hue = 5 trigMob.Hidden = true spawner.Notes = \"a\" .. \"b\"");
    }

    [Fact]
    public void Root_Names_AreCaseSensitive()
    {
        var error = SingleError("Target.Hue = 5");

        Assert.Equal("unknown name 'Target'", error.Message);
        Assert.Equal(1, error.Column);
    }

    [Fact]
    public void Keywords_AreCaseSensitive()
    {
        var error = SingleError("local x IF x then end");

        Assert.Equal("unknown name 'IF'", error.Message);
    }

    [Fact]
    public void Nesting_TooDeep_IsCompileError()
    {
        var error = SingleError("local x = " + new string('(', 200) + "1" + new string(')', 200));

        Assert.Equal("expression nested too deeply", error.Message);
    }

    [Fact]
    public void Nesting_TooDeep_CountsBlocks()
    {
        var source = new StringBuilder();
        for (var i = 0; i < 100; i++)
        {
            source.Append("if true then ");
        }

        for (var i = 0; i < 100; i++)
        {
            source.Append("end ");
        }

        Assert.Equal("expression nested too deeply", SingleError(source.ToString()).Message);
    }

    [Fact]
    public void Nesting_TooDeep_CountsUnaryChains()
    {
        Assert.Equal(
            "expression nested too deeply",
            SingleError("local x = " + string.Concat(Enumerable.Repeat("- ", 500)) + "1").Message
        );
    }

    [Fact]
    public void Nesting_WithinLimit_Compiles()
    {
        CompileValid("local x = " + new string('(', 30) + "1" + new string(')', 30));
    }

    [Fact]
    public void Lexer_Error_HasPosition()
    {
        var error = SingleError("local x = 1\nx = \"open");

        Assert.Contains("Unterminated string", error.Message);
        Assert.Equal(2, error.Line);
        Assert.Equal(5, error.Column);
    }
}
