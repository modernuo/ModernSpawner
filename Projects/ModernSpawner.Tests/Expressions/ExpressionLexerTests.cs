using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Expressions;

public class ExpressionLexerTests
{
    [Theory]
    [InlineData("42", TokenType.Number, 42.0)]
    [InlineData("3.14", TokenType.Number, 3.14)]
    [InlineData("0x8000", TokenType.Number, 32768.0)]
    [InlineData("0xFF", TokenType.Number, 255.0)]
    public void Tokenize_Numbers_ReturnsCorrectTokens(string input, TokenType expectedType, double expectedValue)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(2, tokens.Count); // Token + EndOfInput
        Assert.Equal(expectedType, tokens[0].Type);
        Assert.Equal(expectedValue, tokens[0].Value);
    }

    [Theory]
    [InlineData("\"hello\"", TokenType.String, "hello")]
    [InlineData("'world'", TokenType.String, "world")]
    [InlineData("\"test\\nline\"", TokenType.String, "test\nline")]
    public void Tokenize_Strings_ReturnsCorrectTokens(string input, TokenType expectedType, string expectedValue)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(2, tokens.Count);
        Assert.Equal(expectedType, tokens[0].Type);
        Assert.Equal(expectedValue, tokens[0].Value);
    }

    [Theory]
    [InlineData("true", TokenType.True, true)]
    [InlineData("false", TokenType.False, false)]
    public void Tokenize_Booleans_ReturnsCorrectTokens(string input, TokenType expectedType, bool expectedValue)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(2, tokens.Count);
        Assert.Equal(expectedType, tokens[0].Type);
        Assert.Equal(expectedValue, tokens[0].Value);
    }

    [Theory]
    [InlineData("and", TokenType.And)]
    [InlineData("or", TokenType.Or)]
    [InlineData("not", TokenType.Not)]
    [InlineData("if", TokenType.If)]
    [InlineData("then", TokenType.Then)]
    [InlineData("else", TokenType.Else)]
    [InlineData("elseif", TokenType.Elseif)]
    [InlineData("end", TokenType.End)]
    [InlineData("local", TokenType.Local)]
    [InlineData("return", TokenType.Return)]
    [InlineData("nil", TokenType.Nil)]
    public void Tokenize_Keywords_ReturnsCorrectTokens(string input, TokenType expectedType)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(2, tokens.Count);
        Assert.Equal(expectedType, tokens[0].Type);
    }

    [Theory]
    [InlineData("identifier", TokenType.Identifier)]
    [InlineData("trigMob", TokenType.Identifier)]
    [InlineData("_private", TokenType.Identifier)]
    [InlineData("my_var123", TokenType.Identifier)]
    public void Tokenize_Identifiers_ReturnsCorrectTokens(string input, TokenType expectedType)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(2, tokens.Count);
        Assert.Equal(expectedType, tokens[0].Type);
        Assert.Equal(input, tokens[0].Lexeme);
    }

    [Theory]
    [InlineData("+", TokenType.Plus)]
    [InlineData("-", TokenType.Minus)]
    [InlineData("*", TokenType.Star)]
    [InlineData("/", TokenType.Slash)]
    [InlineData("<", TokenType.Less)]
    [InlineData("<=", TokenType.LessEqual)]
    [InlineData(">", TokenType.Greater)]
    [InlineData(">=", TokenType.GreaterEqual)]
    [InlineData("==", TokenType.Equal)]
    [InlineData("!=", TokenType.NotEqual)]
    [InlineData("~=", TokenType.NotEqual)]
    [InlineData("=", TokenType.Assign)]
    [InlineData("..", TokenType.Concat)]
    public void Tokenize_Operators_ReturnsCorrectTokens(string input, TokenType expectedType)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(2, tokens.Count);
        Assert.Equal(expectedType, tokens[0].Type);
    }

    [Theory]
    [InlineData("(", TokenType.LeftParen)]
    [InlineData(")", TokenType.RightParen)]
    [InlineData(",", TokenType.Comma)]
    [InlineData(".", TokenType.Dot)]
    [InlineData(";", TokenType.Semicolon)]
    public void Tokenize_Delimiters_ReturnsCorrectTokens(string input, TokenType expectedType)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(2, tokens.Count);
        Assert.Equal(expectedType, tokens[0].Type);
    }

    [Fact]
    public void Tokenize_ComplexExpression_ReturnsCorrectTokens()
    {
        var input = "trigMob.Karma < 0 and trigMob.Fame > 5000";
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);

        var expectedTypes = new[]
        {
            TokenType.Identifier, // trigMob
            TokenType.Dot,        // .
            TokenType.Identifier, // Karma
            TokenType.Less,       // <
            TokenType.Number,     // 0
            TokenType.And,        // and
            TokenType.Identifier, // trigMob
            TokenType.Dot,        // .
            TokenType.Identifier, // Fame
            TokenType.Greater,    // >
            TokenType.Number,     // 5000
            TokenType.EndOfInput
        };

        Assert.Equal(expectedTypes.Length, tokens.Count);
        for (var i = 0; i < expectedTypes.Length; i++)
        {
            Assert.Equal(expectedTypes[i], tokens[i].Type);
        }
    }

    [Fact]
    public void Tokenize_FunctionCall_ReturnsCorrectTokens()
    {
        var input = "random(50, 100)";
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);

        var expectedTypes = new[]
        {
            TokenType.Identifier,  // random
            TokenType.LeftParen,   // (
            TokenType.Number,      // 50
            TokenType.Comma,       // ,
            TokenType.Number,      // 100
            TokenType.RightParen,  // )
            TokenType.EndOfInput
        };

        Assert.Equal(expectedTypes.Length, tokens.Count);
        for (var i = 0; i < expectedTypes.Length; i++)
        {
            Assert.Equal(expectedTypes[i], tokens[i].Type);
        }
    }

    [Fact]
    public void Tokenize_SkipsWhitespace()
    {
        var input = "   42   +   3   ";
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();

        Assert.Empty(lexer.Errors);
        Assert.Equal(4, tokens.Count); // 42, +, 3, EndOfInput
    }

    [Fact]
    public void Tokenize_UnterminatedString_ReturnsError()
    {
        var input = "\"unterminated";
        var lexer = new ExpressionLexer(input);
        lexer.Tokenize();

        Assert.NotEmpty(lexer.Errors);
        Assert.Contains("Unterminated string", lexer.Errors[0]);
    }

    private static List<Token> Lex(string input)
    {
        var lexer = new ExpressionLexer(input);
        var tokens = lexer.Tokenize();
        Assert.Empty(lexer.Errors);
        return tokens;
    }

    private static void AssertTypes(List<Token> tokens, params TokenType[] expected)
    {
        Assert.Equal(expected.Length, tokens.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], tokens[i].Type);
        }
    }

    [Theory]
    [InlineData("a ~= b")]
    [InlineData("a != b")]
    public void Lexes_LuaNotEqual_BothSpellings(string input) =>
        AssertTypes(Lex(input), TokenType.Identifier, TokenType.NotEqual, TokenType.Identifier, TokenType.EndOfInput);

    [Fact]
    public void Lexes_KeywordsCaseSensitive()
    {
        AssertTypes(Lex("nil"), TokenType.Nil, TokenType.EndOfInput);
        AssertTypes(Lex("Nil"), TokenType.Identifier, TokenType.EndOfInput);
        AssertTypes(Lex("local elseif end return"), TokenType.Local, TokenType.Elseif, TokenType.End, TokenType.Return, TokenType.EndOfInput);
        AssertTypes(Lex("AND"), TokenType.Identifier, TokenType.EndOfInput);
    }

    [Fact]
    public void Lexes_Concat_And_Assign_And_Semicolon() =>
        AssertTypes(
            Lex("x = a .. b;"),
            TokenType.Identifier, TokenType.Assign, TokenType.Identifier, TokenType.Concat,
            TokenType.Identifier, TokenType.Semicolon, TokenType.EndOfInput
        );

    [Fact]
    public void Skips_LineComments()
    {
        var tokens = Lex("a -- note\nb");
        AssertTypes(tokens, TokenType.Identifier, TokenType.Identifier, TokenType.EndOfInput);
        Assert.Equal("a", tokens[0].Lexeme);
        Assert.Equal("b", tokens[1].Lexeme);
    }

    [Fact]
    public void Tracks_LineAndColumn_CrLf()
    {
        var tokens = Lex("a\r\n  b");
        Assert.Equal(1, tokens[0].Line);
        Assert.Equal(1, tokens[0].Column);
        Assert.Equal(2, tokens[1].Line);
        Assert.Equal(3, tokens[1].Column);
    }

    [Fact]
    public void Minus_Still_Lexes_WhenNotComment() =>
        AssertTypes(Lex("a - b"), TokenType.Identifier, TokenType.Minus, TokenType.Identifier, TokenType.EndOfInput);

    [Fact]
    public void Skips_LongComments()
    {
        var tokens = Lex("a --[[ x\ny ]] b --[==[ ]] ]==] c");
        AssertTypes(tokens, TokenType.Identifier, TokenType.Identifier, TokenType.Identifier, TokenType.EndOfInput);
        Assert.Equal("c", tokens[2].Lexeme);
    }

    [Fact]
    public void OpenBracketAfterDashes_WithoutSecondBracket_IsALineComment() =>
        AssertTypes(Lex("a --[ x\nb"), TokenType.Identifier, TokenType.Identifier, TokenType.EndOfInput);

    [Fact]
    public void UnterminatedLongComment_IsAnError()
    {
        var lexer = new ExpressionLexer("a --[[ never closed");
        lexer.Tokenize();
        Assert.NotEmpty(lexer.Errors);
    }

    [Theory]
    [InlineData("'a\\\\nb'", "a\\nb")]
    [InlineData("'a\\nb'", "a\nb")]
    [InlineData("'\\65\\066x'", "ABx")]
    [InlineData("'q\\\"q'", "q\"q")]
    public void StringEscapes_ResolveInOnePass(string source, string expected)
    {
        var tokens = Lex(source);
        Assert.Equal(TokenType.String, tokens[0].Type);
        Assert.Equal(expected, tokens[0].Value);
    }

    [Theory]
    [InlineData("'\\q'")]
    [InlineData("'\\256'")]
    public void InvalidStringEscape_IsAnError(string source)
    {
        var lexer = new ExpressionLexer(source);
        lexer.Tokenize();
        Assert.NotEmpty(lexer.Errors);
    }

    [Fact]
    public void Hex_AcceptsValuesAboveInt32()
    {
        var tokens = Lex("0xFFFFFFFF");
        Assert.Equal(4294967295.0, tokens[0].Value);
    }
}
