using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// Expression behaviour through the public entry points: <see cref="ScriptCompiler.Compile" /> for
/// <see cref="ScriptKind.TriggerWhen" /> and <see cref="ScriptRunner.EvaluateCondition" />. Number and string
/// results are checked by comparing them to a literal inside the condition.
/// </summary>
public class ExpressionSemanticsTests
{
    private static bool Eval(string expression)
    {
        var script = ScriptCompiler.Compile(expression, ScriptKind.TriggerWhen);
        Assert.True(script.IsValid, expression);
        return ScriptRunner.EvaluateCondition(script, null, null, null);
    }

    [Theory]
    [InlineData("42 == 42")]
    [InlineData("3.14 == 3.14")]
    [InlineData("0 == 0")]
    [InlineData("-5 == -5")]
    [InlineData("\"hello\" == \"hello\"")]
    [InlineData("'world' == \"world\"")]
    [InlineData("\"\" == \"\"")]
    [InlineData("true")]
    [InlineData("not false")]
    public void Literals_EvaluateToThemselves(string expression) => Assert.True(Eval(expression));

    [Theory]
    [InlineData("TRUE")]
    [InlineData("False")]
    public void MiscasedBooleanKeyword_IsAnUnknownName(string expression)
    {
        // Keywords are case-sensitive: "TRUE" is an identifier, which the binder refuses.
        Assert.False(ScriptCompiler.Compile(expression, ScriptKind.TriggerWhen).IsValid);
    }

    [Theory]
    [InlineData("10 + 5 == 15", true)]
    [InlineData("10 - 5 == 5", true)]
    [InlineData("10 * 5 == 50", true)]
    [InlineData("10 / 5 == 2", true)]
    [InlineData("10 / 0 == 1 / 0", true)]
    [InlineData("1 + 2 * 3 == 7", true)]
    [InlineData("(1 + 2) * 3 == 9", true)]
    [InlineData("10 - 2 - 3 == 5", true)]
    [InlineData("10 / 2 / 2 == 2.5", true)]
    [InlineData("(10 + 5) * 2 - 3 == 27", true)]
    [InlineData("(10 + 5) * 2 - 3 == 28", false)]
    public void Arithmetic_AndPrecedence(string expression, bool expected) => Assert.Equal(expected, Eval(expression));

    [Fact]
    public void Concatenation_JoinsStrings() => Assert.True(Eval("\"hello\" .. \" \" .. \"world\" == \"hello world\""));

    [Fact]
    public void PlusOnStringLiterals_IsInvalid() =>
        Assert.False(ScriptCompiler.Compile("\"hello\" + \"world\"", ScriptKind.TriggerWhen).IsValid);

    [Theory]
    [InlineData("5 < 10", true)]
    [InlineData("10 < 5", false)]
    [InlineData("5 < 5", false)]
    [InlineData("5 <= 10", true)]
    [InlineData("5 <= 5", true)]
    [InlineData("10 <= 5", false)]
    [InlineData("10 > 5", true)]
    [InlineData("5 > 10", false)]
    [InlineData("5 > 5", false)]
    [InlineData("10 >= 5", true)]
    [InlineData("5 >= 5", true)]
    [InlineData("5 >= 10", false)]
    [InlineData("5 == 5", true)]
    [InlineData("5 == 10", false)]
    [InlineData("5 ~= 10", true)]
    [InlineData("5 ~= 5", false)]
    [InlineData("\"abc\" == \"abc\"", true)]
    [InlineData("\"abc\" == \"ABC\"", false)]
    [InlineData("\"abc\" ~= \"xyz\"", true)]
    public void Comparisons(string expression, bool expected) => Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("true and true", true)]
    [InlineData("true and false", false)]
    [InlineData("false and true", false)]
    [InlineData("false and false", false)]
    [InlineData("true or true", true)]
    [InlineData("true or false", true)]
    [InlineData("false or true", true)]
    [InlineData("false or false", false)]
    [InlineData("not true", false)]
    [InlineData("not false", true)]
    [InlineData("true or false and false", true)]
    [InlineData("false and true or true", true)]
    [InlineData("not true and false", false)]
    [InlineData("(10 > 5 and 3 < 7) or false", true)]
    public void BooleanOperators_AndPrecedence(string expression, bool expected) =>
        Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("(true and 1 or 0) == 1")]
    [InlineData("(false and 1 or 0) == 0")]
    [InlineData("(5 > 3 and 100 or 200) == 100")]
    [InlineData("(5 < 3 and 100 or 200) == 200")]
    [InlineData("(false and 1 or (true and 2 or 3)) == 2")]
    public void AndOr_ActAsConditional(string expression) => Assert.True(Eval(expression));

    [Fact]
    public void InlineIf_IsInvalid() =>
        Assert.False(ScriptCompiler.Compile("if true then 1 else 0", ScriptKind.TriggerWhen).IsValid);

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", true)]
    [InlineData("-1", true)]
    [InlineData("\"hello\"", true)]
    [InlineData("\"\"", true)]
    [InlineData("nil", false)]
    public void Truthiness_OnlyNilAndFalseAreFalse(string expression, bool expected) =>
        Assert.Equal(expected, Eval(expression));

    [Theory]
    [InlineData("10 + +")]
    [InlineData("invalid syntax +++")]
    public void InvalidSyntax_IsInvalidWithErrors(string expression)
    {
        var script = ScriptCompiler.Compile(expression, ScriptKind.TriggerWhen);

        Assert.False(script.IsValid);
        Assert.NotEmpty(script.Errors);
        Assert.False(ScriptRunner.EvaluateCondition(script, null, null, null));
    }

    [Fact]
    public void EmptyAndNullSource_CompileToTheEmptyScript()
    {
        Assert.Same(CompiledScript.Empty(ScriptKind.TriggerWhen), ScriptCompiler.Compile("", ScriptKind.TriggerWhen));
        Assert.Same(CompiledScript.Empty(ScriptKind.TriggerWhen), ScriptCompiler.Compile(null, ScriptKind.TriggerWhen));
    }

    [Theory]
    [InlineData("abs(-2) > 1", true)]
    [InlineData("Abs(-2) > 1", false)]
    [InlineData("target.Hits > 0", false)]
    [InlineData("entry.Count > 0", false)]
    public void TriggerWhen_AppliesItsBindingRules(string source, bool valid) =>
        Assert.Equal(valid, ScriptCompiler.Compile(source, ScriptKind.TriggerWhen).IsValid);
}
