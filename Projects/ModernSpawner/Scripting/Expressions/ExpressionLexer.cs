using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Text;

namespace Server.Engines.ModernSpawner.Scripting.Expressions;

/// <summary>
/// Tokenizes expression strings into a sequence of tokens.
/// </summary>
public class ExpressionLexer
{
    private readonly string _source;
    private int _position;
    private int _start;
    private int _line = 1;
    private int _lineStart;
    private int _startLine = 1;
    private int _startColumn = 1;

    public List<string> Errors { get; } = [];

    /// <summary>The lexing errors with their source positions and without the legacy position prefix.</summary>
    internal List<ScriptError> ScriptErrors { get; } = [];

    public ExpressionLexer(string source)
    {
        _source = source ?? string.Empty;
    }

    public List<Token> Tokenize()
    {
        var tokens = new List<Token>();
        _position = 0;
        _line = 1;
        _lineStart = 0;

        while (!IsAtEnd())
        {
            _start = _position;
            var token = ScanToken();

            // Don't add duplicate EndOfInput tokens
            if (token.Type == TokenType.EndOfInput)
            {
                break;
            }

            if (token.Type != TokenType.Error || Errors.Count == 0)
            {
                tokens.Add(token);
            }
        }

        tokens.Add(new Token(TokenType.EndOfInput, string.Empty, null, _position, _line, _position - _lineStart + 1));
        return tokens;
    }

    private Token ScanToken()
    {
        SkipWhitespace();

        if (IsAtEnd())
        {
            return new Token(TokenType.EndOfInput, string.Empty, null, _position, _line, _position - _lineStart + 1);
        }

        _start = _position;
        _startLine = _line;
        _startColumn = _position - _lineStart + 1;
        var c = Advance();

        // Single-character tokens
        switch (c)
        {
            case '(':
                {
                    return MakeToken(TokenType.LeftParen);
                }
            case ')':
                {
                    return MakeToken(TokenType.RightParen);
                }
            case ',':
                {
                    return MakeToken(TokenType.Comma);
                }
            case '.':
                {
                    return Match('.') ? MakeToken(TokenType.Concat) : MakeToken(TokenType.Dot);
                }
            case ';':
                {
                    return MakeToken(TokenType.Semicolon);
                }
            case '+':
                {
                    return MakeToken(TokenType.Plus);
                }
            case '-':
                {
                    return MakeToken(TokenType.Minus);
                }
            case '*':
                {
                    return MakeToken(TokenType.Star);
                }
            case '/':
                {
                    return MakeToken(TokenType.Slash);
                }
        }

        // Two-character operators
        if (c == '<')
        {
            return Match('=')
                ? MakeToken(TokenType.LessEqual)
                : MakeToken(TokenType.Less);
        }

        if (c == '>')
        {
            return Match('=')
                ? MakeToken(TokenType.GreaterEqual)
                : MakeToken(TokenType.Greater);
        }

        if (c == '=')
        {
            if (Match('='))
            {
                return MakeToken(TokenType.Equal);
            }
            return MakeToken(TokenType.Assign);
        }

        if (c == '!')
        {
            if (Match('='))
            {
                return MakeToken(TokenType.NotEqual);
            }
            return ErrorToken("Expected '!=' for inequality comparison");
        }

        if (c == '~')
        {
            if (Match('='))
            {
                return MakeToken(TokenType.NotEqual);
            }
            return ErrorToken("Expected '~=' for inequality comparison");
        }

        // String literals
        if (c is '"' or '\'')
        {
            return ScanString(c);
        }

        // Numbers (including hex 0x...)
        if (char.IsDigit(c))
        {
            // Check for hex number (0x...)
            if (c == '0' && (Peek() == 'x' || Peek() == 'X'))
            {
                Advance(); // consume 'x'
                return ScanHexNumber();
            }
            return ScanNumber();
        }

        // Identifiers and keywords
        if (IsIdentifierStart(c))
        {
            return ScanIdentifier();
        }

        return ErrorToken($"Unexpected character: '{c}'");
    }

    private Token ScanString(char quote)
    {
        while (!IsAtEnd() && Peek() != quote)
        {
            if (Peek() == '\\')
            {
                Advance(); // skip escape character
            }
            Advance();
        }

        if (IsAtEnd())
        {
            return ErrorToken("Unterminated string");
        }

        Advance(); // closing quote

        // Extract string value without quotes
        var value = UnescapeString(_source[(_start + 1)..(_position - 1)], out var badEscape);
        if (badEscape != null)
        {
            return ErrorToken(badEscape);
        }

        return new Token(TokenType.String, _source[_start.._position], value, _start, _startLine, _startColumn);
    }

    /// <summary>
    /// Resolves Lua escapes in one pass: <c>\a \b \f \n \r \t \v \\ \" \'</c>, an escaped newline, and <c>\ddd</c>
    /// (decimal, up to three digits, at most 255). Anything else is an error, as in Lua.
    /// </summary>
    private static string UnescapeString(string raw, out string error)
    {
        error = null;
        if (!raw.Contains('\\', StringComparison.Ordinal))
        {
            return raw;
        }

        using var sb = ValueStringBuilder.Create(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            i++;
            var e = raw[i];
            if (e is >= '0' and <= '9')
            {
                var n = 0;
                var digits = 0;
                while (digits < 3 && i < raw.Length && raw[i] is >= '0' and <= '9')
                {
                    n = n * 10 + (raw[i] - '0');
                    i++;
                    digits++;
                }

                i--;
                if (n > 255)
                {
                    error = "Decimal escape too large";
                    return null;
                }

                sb.Append((char)n);
                continue;
            }

            switch (e)
            {
                case 'a': { sb.Append('\a'); break; }
                case 'b': { sb.Append('\b'); break; }
                case 'f': { sb.Append('\f'); break; }
                case 'n': { sb.Append('\n'); break; }
                case 'r': { sb.Append('\r'); break; }
                case 't': { sb.Append('\t'); break; }
                case 'v': { sb.Append('\v'); break; }
                case '\\': { sb.Append('\\'); break; }
                case '"': { sb.Append('"'); break; }
                case '\'': { sb.Append('\''); break; }
                case '\n': { sb.Append('\n'); break; }
                default:
                    {
                        error = $"Invalid escape sequence '\\{e}'";
                        return null;
                    }
            }
        }

        return sb.ToString();
    }

    private Token ScanNumber()
    {
        while (char.IsDigit(Peek()))
        {
            Advance();
        }

        // Check for decimal
        if (Peek() == '.' && char.IsDigit(PeekNext()))
        {
            Advance(); // consume '.'
            while (char.IsDigit(Peek()))
            {
                Advance();
            }
        }

        var lexeme = _source[_start.._position];
        if (double.TryParse(lexeme, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return new Token(TokenType.Number, lexeme, value, _start, _startLine, _startColumn);
        }

        return ErrorToken($"Invalid number: {lexeme}");
    }

    private Token ScanHexNumber()
    {
        var hexStart = _position;
        while (IsHexDigit(Peek()))
        {
            Advance();
        }

        if (_position == hexStart)
        {
            return ErrorToken("Expected hex digits after '0x'");
        }

        var lexeme = _source[_start.._position];
        var hexPart = _source[hexStart.._position];

        if (ulong.TryParse(hexPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return new Token(TokenType.Number, lexeme, (double)value, _start, _startLine, _startColumn);
        }

        return ErrorToken($"Invalid hex number: {lexeme}");
    }

    private Token ScanIdentifier()
    {
        while (IsIdentifierChar(Peek()))
        {
            Advance();
        }

        var lexeme = _source[_start.._position];
        var type = GetKeywordType(lexeme);
        object value = null;

        if (type == TokenType.True)
        {
            value = true;
        }
        else if (type == TokenType.False)
        {
            value = false;
        }

        return new Token(type, lexeme, value, _start, _startLine, _startColumn);
    }

    private static TokenType GetKeywordType(string lexeme)
    {
        return lexeme switch
        {
            "and" => TokenType.And,
            "or" => TokenType.Or,
            "not" => TokenType.Not,
            "if" => TokenType.If,
            "then" => TokenType.Then,
            "else" => TokenType.Else,
            "elseif" => TokenType.Elseif,
            "end" => TokenType.End,
            "local" => TokenType.Local,
            "return" => TokenType.Return,
            "nil" => TokenType.Nil,
            "true" => TokenType.True,
            "false" => TokenType.False,
            _ => TokenType.Identifier
        };
    }

    private void SkipWhitespace()
    {
        while (!IsAtEnd())
        {
            var c = Peek();
            if (char.IsWhiteSpace(c))
            {
                Advance();
            }
            else if (c == '-' && PeekNext() == '-')
            {
                _start = _position;
                _startLine = _line;
                _startColumn = _position - _lineStart + 1;
                Advance();
                Advance();

                var level = LongBracketLevel();
                if (level >= 0)
                {
                    SkipLongComment(level);
                    continue;
                }

                while (!IsAtEnd() && Peek() != '\n')
                {
                    Advance();
                }
            }
            else
            {
                break;
            }
        }
    }

    /// <summary>
    /// At the start of a possible long bracket (<c>[[</c>, <c>[=[</c>, ...): consumes its opening and returns the
    /// number of <c>=</c> signs, or returns -1 and consumes nothing when there is no long bracket here.
    /// </summary>
    private int LongBracketLevel()
    {
        if (Peek() != '[')
        {
            return -1;
        }

        var i = _position + 1;
        while (i < _source.Length && _source[i] == '=')
        {
            i++;
        }

        if (i >= _source.Length || _source[i] != '[')
        {
            return -1;
        }

        var level = i - _position - 1;
        while (_position <= i)
        {
            Advance();
        }

        return level;
    }

    /// <summary>Skips to the closing <c>]=*]</c> of a Lua long comment; an unterminated one is an error.</summary>
    private void SkipLongComment(int level)
    {
        while (!IsAtEnd())
        {
            if (Peek() == ']')
            {
                var i = _position + 1;
                while (i < _source.Length && _source[i] == '=' && i - _position - 1 < level)
                {
                    i++;
                }

                if (i - _position - 1 == level && i < _source.Length && _source[i] == ']')
                {
                    while (_position <= i)
                    {
                        Advance();
                    }

                    return;
                }
            }

            Advance();
        }

        ErrorToken("Unterminated long comment");
    }

    private char Advance()
    {
        var c = _source[_position++];
        if (c == '\n')
        {
            _line++;
            _lineStart = _position;
        }

        return c;
    }
    private char Peek() => IsAtEnd() ? '\0' : _source[_position];
    private char PeekNext() => _position + 1 >= _source.Length ? '\0' : _source[_position + 1];
    private bool IsAtEnd() => _position >= _source.Length;

    private bool Match(char expected)
    {
        if (IsAtEnd() || _source[_position] != expected)
        {
            return false;
        }
        Advance();
        return true;
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static bool IsHexDigit(char c) =>
        char.IsDigit(c) || c is >= 'a' and <= 'f' || c is >= 'A' and <= 'F';

    private Token MakeToken(TokenType type)
    {
        return new Token(type, _source[_start.._position], null, _start, _startLine, _startColumn);
    }

    private Token ErrorToken(string message)
    {
        Errors.Add($"[Position {_start}] {message}");
        ScriptErrors.Add(new ScriptError(message, _startLine, _startColumn));
        return new Token(TokenType.Error, _source[_start.._position], null, _start, _startLine, _startColumn);
    }
}
