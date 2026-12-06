using System;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Xunit;
using LanguageScript = Server.Engines.ModernSpawner.Scripting.Language.CompiledScript;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// The pure built-in functions (spec §5.3), compiled through <see cref="ScriptCompiler" /> as a
/// <c>when:</c> condition and evaluated on a frame whose roots are null.
/// </summary>
[Collection(ScriptCompilerCollection.Name)]
public class PureFunctionTests
{
    private static LanguageScript CompileValid(string source)
    {
        var script = ScriptCompiler.Compile(source, ScriptKind.TriggerWhen);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? script.Errors[0].ToString() : "no errors");
        return script;
    }

    private static double Number(string source) => CompileValid(source).Condition.EvaluateNumber(new ScriptFrame());

    private static ScriptValue Value(string source) => CompileValid(source).Condition.Evaluate(new ScriptFrame());

    private static bool Truthy(string source) => CompileValid(source).Condition.EvaluateBoolean(new ScriptFrame());

    #region Math Function Tests

    [Theory]
    [InlineData("min(5, 10)", 5.0)]
    [InlineData("min(10, 5)", 5.0)]
    [InlineData("min(-5, 5)", -5.0)]
    [InlineData("min(0, 0)", 0.0)]
    [InlineData("min(1, 2, 3)", 1.0)]
    [InlineData("min(3, 1, 2)", 1.0)]
    public void Min_ReturnsSmallestValue(string expression, double expected)
    {
        Assert.Equal(expected, Number(expression));
    }

    [Theory]
    [InlineData("max(5, 10)", 10.0)]
    [InlineData("max(10, 5)", 10.0)]
    [InlineData("max(-5, 5)", 5.0)]
    [InlineData("max(0, 0)", 0.0)]
    [InlineData("max(1, 2, 3)", 3.0)]
    [InlineData("max(3, 1, 2)", 3.0)]
    public void Max_ReturnsLargestValue(string expression, double expected)
    {
        Assert.Equal(expected, Number(expression));
    }

    [Theory]
    [InlineData("abs(5)", 5.0)]
    [InlineData("abs(-5)", 5.0)]
    [InlineData("abs(0)", 0.0)]
    [InlineData("abs(-3.14)", 3.14)]
    public void Abs_ReturnsAbsoluteValue(string expression, double expected)
    {
        Assert.Equal(expected, Number(expression));
    }

    [Theory]
    [InlineData("floor(3.7)", 3.0)]
    [InlineData("floor(3.2)", 3.0)]
    [InlineData("floor(3.0)", 3.0)]
    [InlineData("floor(-3.7)", -4.0)]
    [InlineData("floor(-3.2)", -4.0)]
    public void Floor_ReturnsFloorValue(string expression, double expected)
    {
        Assert.Equal(expected, Number(expression));
    }

    [Theory]
    [InlineData("ceiling(3.7)", 4.0)]
    [InlineData("ceiling(3.2)", 4.0)]
    [InlineData("ceiling(3.0)", 3.0)]
    [InlineData("ceiling(-3.7)", -3.0)]
    [InlineData("ceiling(-3.2)", -3.0)]
    public void Ceiling_ReturnsCeilingValue(string expression, double expected)
    {
        Assert.Equal(expected, Number(expression));
    }

    [Theory]
    [InlineData("round(3.7)", 4.0)]
    [InlineData("round(3.2)", 3.0)]
    [InlineData("round(3.5)", 4.0)]
    [InlineData("round(-3.7)", -4.0)]
    [InlineData("round(-3.2)", -3.0)]
    public void Round_ReturnsRoundedValue(string expression, double expected)
    {
        Assert.Equal(expected, Number(expression));
    }

    [Fact]
    public void Min_WithExpressions_EvaluatesArguments()
    {
        Assert.Equal(5.0, Number("min(2 + 3, 10 - 5)"));
    }

    [Fact]
    public void Max_WithConditional_EvaluatesArguments()
    {
        Assert.Equal(5.0, Number("max(true and 5 or 0, 3)"));
    }

    #endregion

    #region String Function Tests

    [Theory]
    [InlineData("lower(\"HELLO\")", "hello")]
    [InlineData("lower(\"Hello World\")", "hello world")]
    [InlineData("lower(\"already lower\")", "already lower")]
    [InlineData("lower(\"\")", "")]
    public void Lower_ConvertsToLowercase(string expression, string expected)
    {
        Assert.Equal(expected, Value(expression).Object);
    }

    [Theory]
    [InlineData("upper(\"hello\")", "HELLO")]
    [InlineData("upper(\"Hello World\")", "HELLO WORLD")]
    [InlineData("upper(\"ALREADY UPPER\")", "ALREADY UPPER")]
    [InlineData("upper(\"\")", "")]
    public void Upper_ConvertsToUppercase(string expression, string expected)
    {
        Assert.Equal(expected, Value(expression).Object);
    }

    [Theory]
    [InlineData("length(\"hello\")", 5)]
    [InlineData("length(\"\")", 0)]
    [InlineData("length(\"hello world\")", 11)]
    public void Length_ReturnsStringLength(string expression, int expected)
    {
        Assert.Equal(expected, Number(expression));
    }

    [Fact]
    public void Lower_WithConcatenation_Works()
    {
        Assert.Equal("hello world", Value("lower(\"HELLO\" .. \" \" .. \"WORLD\")").Object);
    }

    #endregion

    #region Random Function Tests

    [Fact]
    public void Random_ReturnsValueInRange()
    {
        var condition = CompileValid("random(1, 10)").Condition;
        var frame = new ScriptFrame();

        for (var i = 0; i < 100; i++)
        {
            Assert.InRange(condition.EvaluateNumber(frame), 1, 10);
        }
    }

    [Fact]
    public void Random_SameMinMax_ReturnsThatValue()
    {
        Assert.Equal(5.0, Number("random(5, 5)"));
    }

    [Fact]
    public void RandomFrom_ReturnsOneOfTheValues()
    {
        var condition = CompileValid("randomFrom(10, 20, 30)").Condition;
        var frame = new ScriptFrame();
        var validResults = new[] { 10.0, 20.0, 30.0 };

        for (var i = 0; i < 100; i++)
        {
            Assert.Contains(condition.EvaluateNumber(frame), validResults);
        }
    }

    [Fact]
    public void RandomFrom_SingleValue_ReturnsThatValue()
    {
        Assert.Equal(42.0, Number("randomFrom(42)"));
    }

    [Fact]
    public void RandomFrom_WithStrings_ReturnsOneOfTheStrings()
    {
        var condition = CompileValid("randomFrom(\"apple\", \"banana\", \"cherry\")").Condition;
        var frame = new ScriptFrame();
        var validResults = new[] { "apple", "banana", "cherry" };

        for (var i = 0; i < 100; i++)
        {
            Assert.Contains(condition.Evaluate(frame).Object as string, validResults);
        }
    }

    [Fact]
    public void Chance_Zero_IsFalse_One_IsTrue()
    {
        var never = CompileValid("chance(0)").Condition;
        var always = CompileValid("chance(1)").Condition;
        var frame = new ScriptFrame();

        for (var i = 0; i < 100; i++)
        {
            Assert.False(never.EvaluateBoolean(frame));
            Assert.True(always.EvaluateBoolean(frame));
        }

        Assert.Equal(ScriptValueKind.Boolean, Value("chance(1)").Kind);
    }

    [Fact]
    public void RandomName_UnknownList_IsEmptyString()
    {
        Assert.Equal("", Value("randomName(\"no such name list\")").Object);
    }

    #endregion

    #region Time Function Tests

    [Fact]
    public void Minutes_ReturnsTimeSpan()
    {
        Assert.Equal(TimeSpan.FromMinutes(2.5), Value("minutes(2.5)").Object);
    }

    [Fact]
    public void Seconds_ReturnsTimeSpan()
    {
        Assert.Equal(TimeSpan.FromSeconds(90), Value("seconds(90)").Object);
    }

    #endregion

    #region Entity Function Tests

    [Theory]
    [InlineData("hasItem(trigMob, \"Gold\")")]
    [InlineData("hasSkill(trigMob, \"Magery\", 50)")]
    [InlineData("carries(trigMob, \"Gold\")")]
    [InlineData("carries(trigMob, \"Gold\", \"a pile of gold\")")]
    public void MobileTests_NilMobile_AreFalse(string expression)
    {
        Assert.False(Truthy(expression));
    }

    #endregion

    #region Nested Function Calls

    [Fact]
    public void NestedFunctionCalls_Work()
    {
        // abs(min(-5, -10)) = abs(-10) = 10
        Assert.Equal(10.0, Number("abs(min(-5, -10))"));
    }

    [Fact]
    public void MultipleNestedCalls_Work()
    {
        // max(abs(-3), abs(-5)) = max(3, 5) = 5
        Assert.Equal(5.0, Number("max(abs(-3), abs(-5))"));
    }

    [Fact]
    public void FunctionInConditional_Works()
    {
        // max(1, 2) > 1 and 100 or 200
        Assert.Equal(100.0, Number("max(1, 2) > 1 and 100 or 200"));
    }

    #endregion
}
