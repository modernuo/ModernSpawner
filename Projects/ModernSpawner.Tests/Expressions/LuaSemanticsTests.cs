using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Expressions;

/// <summary>
/// Expression semantics follow Lua (spec §5.1): truthiness, value-returning <c>and</c>/<c>or</c>,
/// <c>..</c> formatting, comparison and equality rules. Every case runs on a frame whose roots are null.
/// </summary>
public class LuaSemanticsTests
{
    private static ExpressionNode Parse(string source)
    {
        var lexer = new ExpressionLexer(source);
        var tokens = lexer.Tokenize();
        Assert.Empty(lexer.Errors);

        var parser = new ExpressionParser(tokens);
        var node = parser.Parse();
        Assert.Empty(parser.Errors);

        return node;
    }

    private static ScriptValue Evaluate(string source) => Parse(source).Evaluate(new ScriptFrame());

    [Theory]
    [InlineData("0")]
    [InlineData("\"\"")]
    public void Zero_And_EmptyString_AreTruthy(string source)
    {
        Assert.True(Parse(source).EvaluateBoolean(new ScriptFrame()));
        Assert.True(Evaluate(source).IsTruthy);
    }

    [Fact]
    public void Nil_And_False_AreFalsy()
    {
        Assert.False(Evaluate("nil").IsTruthy);
        Assert.False(Evaluate("false").IsTruthy);
    }

    [Fact]
    public void AndOr_ReturnOperands()
    {
        var number = Evaluate("(false and 1) or 2");
        Assert.Equal(ScriptValueKind.Number, number.Kind);
        Assert.Equal(2.0, number.Number);

        var text = Evaluate("nil or \"x\"");
        Assert.Equal(ScriptValueKind.String, text.Kind);
        Assert.Equal("x", text.Object);

        Assert.Equal(2.0, Parse("(false and 1) or 2").EvaluateNumber(new ScriptFrame()));
        Assert.Equal("b", Evaluate("true and \"b\" or \"c\"").Object);
        Assert.Equal("c", Evaluate("false and \"b\" or \"c\"").Object);
    }

    [Fact]
    public void Concat_FormatsIntegralWithoutDecimal()
    {
        Assert.Equal("a3", Evaluate("\"a\" .. 3").Object);
        Assert.Equal("a1.5", Evaluate("\"a\" .. 1.5").Object);
        Assert.Equal("12", Evaluate("1 .. 2").Object);
        Assert.Equal("a3", Parse("\"a\" .. 3").EvaluateString(new ScriptFrame()));
    }

    [Fact]
    public void Concat_Nil_IsRuntimeError()
    {
        Assert.Throws<ScriptRuntimeError>(() => Evaluate("\"a\" .. nil"));
    }

    [Fact]
    public void Compare_NilLess_IsRuntimeError()
    {
        var error = Assert.Throws<ScriptRuntimeError>(() => Evaluate("nil < 1"));
        Assert.Equal(1, error.Line);
        Assert.Equal(5, error.Column);
        Assert.Throws<ScriptRuntimeError>(() => Parse("nil < 1").EvaluateBoolean(new ScriptFrame()));
    }

    [Fact]
    public void Compare_MixedKinds_IsRuntimeError()
    {
        Assert.Throws<ScriptRuntimeError>(() => Evaluate("1 < \"2\""));
    }

    [Fact]
    public void Compare_Strings_IsOrdinal()
    {
        Assert.True(Evaluate("\"B\" < \"a\"").IsTruthy);
        Assert.False(Evaluate("\"a\" < \"B\"").IsTruthy);
    }

    [Fact]
    public void Equality_MixedKinds_IsFalseNotError()
    {
        Assert.False(Evaluate("1 == \"1\"").IsTruthy);
        Assert.True(Evaluate("1 ~= \"1\"").IsTruthy);
        Assert.False(Evaluate("nil == false").IsTruthy);
        Assert.True(Evaluate("nil == nil").IsTruthy);
        Assert.False(Parse("1 == \"1\"").EvaluateBoolean(new ScriptFrame()));
    }

    [Fact]
    public void Equality_Strings_IsCaseSensitive()
    {
        Assert.False(Evaluate("\"abc\" == \"ABC\"").IsTruthy);
        Assert.True(Evaluate("\"abc\" == \"abc\"").IsTruthy);
    }

    [Fact]
    public void Arithmetic_OnStringLiterals_IsParseError()
    {
        var parser = new ExpressionParser(new ExpressionLexer("\"a\" + \"b\"").Tokenize());
        Assert.Null(parser.Parse());
        Assert.NotEmpty(parser.Errors);
    }

    [Fact]
    public void Arithmetic_OnString_IsRuntimeError()
    {
        Assert.Throws<ScriptRuntimeError>(() => Evaluate("\"a\" + 1"));
        Assert.Throws<ScriptRuntimeError>(() => Evaluate("nil + 1"));
    }

    [Fact]
    public void PropertyRead_ThroughNilRoot_IsRuntimeError()
    {
        Assert.Throws<ScriptRuntimeError>(() => Evaluate("trigMob.Karma"));
        Assert.Throws<ScriptRuntimeError>(() => Parse("trigMob.Karma < 0").EvaluateBoolean(new ScriptFrame()));
    }

    [Fact]
    public void GuardedPropertyRead_ThroughNilRoot_IsFalse()
    {
        Assert.False(Parse("trigMob and trigMob.Karma < 0").EvaluateBoolean(new ScriptFrame()));
    }

    [Fact]
    public void InlineIf_IsParseError()
    {
        var parser = new ExpressionParser(new ExpressionLexer("if true then 1 else 0").Tokenize());

        Assert.Null(parser.Parse());
        Assert.Contains(parser.Errors, e => e.Contains("use 'a and b or c'"));
    }
}
