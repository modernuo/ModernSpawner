namespace Server.Engines.ModernSpawner.Scripting.Expressions;

/// <summary>
/// Token types for the expression lexer.
/// </summary>
public enum TokenType
{
    // Literals
    Number,
    String,
    Boolean,
    Identifier,

    // Operators
    Plus,           // +
    Minus,          // -
    Star,           // *
    Slash,          // /
    Less,           // <
    LessEqual,      // <=
    Greater,        // >
    GreaterEqual,   // >=
    Equal,          // ==
    NotEqual,       // ~= or !=
    Assign,         // =
    Concat,         // ..

    // Keywords (word-based boolean operators)
    And,
    Or,
    Not,
    If,
    Then,
    Else,
    True,
    False,
    Nil,
    Local,
    Elseif,
    End,
    Return,

    // Delimiters
    LeftParen,      // (
    RightParen,     // )
    Comma,          // ,
    Dot,            // .
    Semicolon,      // ;

    // End of input
    EndOfInput,

    // Error
    Error
}

/// <summary>
/// Represents a token from the expression lexer.
/// </summary>
public readonly struct Token
{
    public TokenType Type { get; }
    public string Lexeme { get; }
    public object Value { get; }
    public int Position { get; }
    public int Line { get; }
    public int Column { get; }

    public Token(TokenType type, string lexeme, object value, int position, int line, int column)
    {
        Type = type;
        Lexeme = lexeme;
        Value = value;
        Position = position;
        Line = line;
        Column = column;
    }

    public override string ToString() => $"{Type}({Lexeme})";
}
