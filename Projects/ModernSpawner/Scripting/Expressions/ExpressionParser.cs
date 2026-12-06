using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;

namespace Server.Engines.ModernSpawner.Scripting.Expressions;

/// <summary>
/// Recursive descent parser for expressions.
/// Operator precedence follows Lua (lowest to highest):
///   1. or
///   2. and
///   3. comparison (==, ~=, &lt;, &gt;, &lt;=, &gt;=)
///   4. concatenation (..), right-associative
///   5. addition (+, -)
///   6. multiplication (*, /)
///   7. unary (not, -)
///   8. call/property access
///   9. primary (literals, identifiers, parentheses)
/// Lua has no inline <c>if</c> expression; <c>a and b or c</c> replaces it.
/// Nesting deeper than <see cref="MaxNestingDepth" /> is a parse error rather than a stack overflow.
/// </summary>
public class ExpressionParser
{
    /// <summary>The deepest nesting of expressions (and, in a script, blocks) the parser accepts.</summary>
    public const int MaxNestingDepth = 64;

    private readonly List<Token> _tokens;
    private int _current;
    private int _depth;

    public List<string> Errors { get; } = [];

    /// <summary>The parse errors with their source positions and without the legacy position prefix.</summary>
    internal List<ScriptError> ScriptErrors { get; } = [];

    public ExpressionParser(List<Token> tokens)
    {
        _tokens = tokens;
    }

    public ExpressionNode Parse()
    {
        try
        {
            var expr = ParseExpression();

            if (!IsAtEnd())
            {
                Errors.Add($"Unexpected token at position {Current().Position}: '{Current().Lexeme}'");
                ScriptErrors.Add(new ScriptError($"unexpected '{Current().Lexeme}'", Current().Line, Current().Column));
            }

            return expr;
        }
        catch (ParseException ex)
        {
            Errors.Add(ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Parses one expression starting at the current token, leaving the parser on the token after it.
    /// </summary>
    private protected ExpressionNode ParseExpression()
    {
        EnterNesting();
        var expr = ParseOr();
        ExitNesting();
        return expr;
    }

    /// <summary>
    /// expr or expr
    /// </summary>
    private ExpressionNode ParseOr()
    {
        var left = ParseAnd();

        while (Match(TokenType.Or))
        {
            var op = Previous();
            var right = ParseAnd();
            left = At(new BinaryExpression(left, TokenType.Or, right), op);
        }

        return left;
    }

    /// <summary>
    /// expr and expr
    /// </summary>
    private ExpressionNode ParseAnd()
    {
        var left = ParseComparison();

        while (Match(TokenType.And))
        {
            var op = Previous();
            var right = ParseComparison();
            left = At(new BinaryExpression(left, TokenType.And, right), op);
        }

        return left;
    }

    /// <summary>
    /// expr (==|~=|<|>|<=|>=) expr
    /// </summary>
    private ExpressionNode ParseComparison()
    {
        var left = ParseConcat();

        while (MatchAny(TokenType.Equal, TokenType.NotEqual,
                        TokenType.Less, TokenType.LessEqual,
                        TokenType.Greater, TokenType.GreaterEqual))
        {
            var op = Previous();
            var right = ParseConcat();
            left = At(new BinaryExpression(left, op.Type, right), op);
        }

        return left;
    }

    /// <summary>
    /// expr .. expr (right-associative, as in Lua)
    /// </summary>
    private ExpressionNode ParseConcat()
    {
        var left = ParseAddition();

        if (Match(TokenType.Concat))
        {
            var op = Previous();
            EnterNesting();
            var right = ParseConcat();
            ExitNesting();
            return At(new BinaryExpression(left, TokenType.Concat, right), op);
        }

        return left;
    }

    /// <summary>
    /// expr (+|-) expr
    /// </summary>
    private ExpressionNode ParseAddition()
    {
        var left = ParseMultiplication();

        while (MatchAny(TokenType.Plus, TokenType.Minus))
        {
            var op = Previous();
            var right = ParseMultiplication();

            if (op.Type == TokenType.Plus && left is StringLiteralExpression && right is StringLiteralExpression)
            {
                throw Error(op, "'+' does not join strings; use '..'");
            }

            left = At(new BinaryExpression(left, op.Type, right), op);
        }

        return left;
    }

    /// <summary>
    /// expr (*|/) expr
    /// </summary>
    private ExpressionNode ParseMultiplication()
    {
        var left = ParseUnary();

        while (MatchAny(TokenType.Star, TokenType.Slash))
        {
            var op = Previous();
            var right = ParseUnary();
            left = At(new BinaryExpression(left, op.Type, right), op);
        }

        return left;
    }

    /// <summary>
    /// (not|-) expr
    /// </summary>
    private ExpressionNode ParseUnary()
    {
        if (Match(TokenType.Not))
        {
            var op = Previous();
            EnterNesting();
            var operand = ParseUnary();
            ExitNesting();
            return At(new UnaryExpression(TokenType.Not, operand), op);
        }

        if (Match(TokenType.Minus))
        {
            var op = Previous();
            EnterNesting();
            var operand = ParseUnary();
            ExitNesting();
            return At(new UnaryExpression(TokenType.Minus, operand), op);
        }

        return ParseCall();
    }

    /// <summary>
    /// primary ((...) | .property)*
    /// </summary>
    private protected ExpressionNode ParseCall()
    {
        var expr = ParsePrimary();

        while (true)
        {
            if (Match(TokenType.LeftParen))
            {
                // Function call
                if (expr is not PropertyAccessExpression propExpr)
                {
                    throw Error("Can only call functions");
                }

                var funcName = propExpr.ObjectName;
                if (propExpr.PropertyPath.Count > 0)
                {
                    funcName = string.Join(".", propExpr.PropertyPath);
                }

                var args = ParseArguments();
                Consume(TokenType.RightParen, "Expected ')' after function arguments");
                expr = new FunctionCallExpression(funcName, args) { Line = propExpr.Line, Column = propExpr.Column };
            }
            else if (Match(TokenType.Dot))
            {
                // Property access continuation
                var name = Consume(TokenType.Identifier, "Expected property name after '.'");
                if (expr is PropertyAccessExpression propAccess)
                {
                    propAccess.PropertyPath.Add(name.Lexeme);
                }
                else
                {
                    // Can't access properties on non-property expressions
                    throw Error($"Cannot access property '{name.Lexeme}' on expression");
                }
            }
            else
            {
                break;
            }
        }

        return expr;
    }

    private List<ExpressionNode> ParseArguments()
    {
        var args = new List<ExpressionNode>();

        if (!Check(TokenType.RightParen))
        {
            do
            {
                args.Add(ParseExpression());
            } while (Match(TokenType.Comma));
        }

        return args;
    }

    /// <summary>
    /// Parses primary expressions: literals, identifiers, grouped expressions.
    /// </summary>
    private ExpressionNode ParsePrimary()
    {
        // Lua has no inline if; 'a and b or c' replaces it.
        if (Check(TokenType.If))
        {
            throw Error("'if' is a statement, not an expression; use 'a and b or c'");
        }

        if (Match(TokenType.True))
        {
            return At(new BooleanLiteralExpression(true), Previous());
        }

        if (Match(TokenType.False))
        {
            return At(new BooleanLiteralExpression(false), Previous());
        }

        if (Match(TokenType.Nil))
        {
            return At(new NilLiteralExpression(), Previous());
        }

        if (Match(TokenType.Number))
        {
            return At(new DoubleLiteralExpression((double)Previous().Value), Previous());
        }

        if (Match(TokenType.String))
        {
            return At(new StringLiteralExpression(Previous().Value as string), Previous());
        }

        // Identifier (root, property access, or function name)
        if (Match(TokenType.Identifier))
        {
            var nameToken = Previous();
            var name = nameToken.Lexeme;
            var path = new List<string>();

            // Check for property path (identifier.property.property...)
            while (Match(TokenType.Dot))
            {
                var prop = Consume(TokenType.Identifier, "Expected property name after '.'");
                path.Add(prop.Lexeme);
            }

            // A function name is returned as a property access too; ParseCall turns it into the call.
            if (Check(TokenType.LeftParen))
            {
                return At(new PropertyAccessExpression(name, path), nameToken);
            }

            return At(ResolveName(nameToken, path), nameToken);
        }

        // Grouped expression
        if (Match(TokenType.LeftParen))
        {
            var paren = Previous();
            var expr = ParseExpression();
            Consume(TokenType.RightParen, "Expected ')' after expression");
            return At(new GroupExpression(expr), paren);
        }

        throw Error($"Expected expression, got '{Current().Lexeme}'");
    }

    /// <summary>
    /// Resolves a name that is not called: a root, optionally followed by a property path. A script parser
    /// overrides this to bind locals and reject unknown names; on its own, an unknown name fails at run time.
    /// </summary>
    private protected virtual ExpressionNode ResolveName(Token name, List<string> path) =>
        new PropertyAccessExpression(name.Lexeme, path);

    /// <summary>Enters one nesting level; past <see cref="MaxNestingDepth" /> this is a parse error.</summary>
    private protected void EnterNesting()
    {
        if (++_depth > MaxNestingDepth)
        {
            throw Error("expression nested too deeply");
        }
    }

    private protected void ExitNesting() => _depth--;

    // Helper methods

    private protected bool Match(TokenType type)
    {
        if (Check(type))
        {
            Advance();
            return true;
        }
        return false;
    }

    private protected bool MatchAny(params TokenType[] types)
    {
        foreach (var type in types)
        {
            if (Check(type))
            {
                Advance();
                return true;
            }
        }
        return false;
    }

    private protected bool Check(TokenType type)
    {
        if (IsAtEnd()) return false;
        return Current().Type == type;
    }

    private protected Token Advance()
    {
        if (!IsAtEnd()) _current++;
        return Previous();
    }

    private protected Token Consume(TokenType type, string message)
    {
        if (Check(type)) return Advance();
        throw Error(message);
    }

    private protected Token Current() => _tokens[_current];
    private protected Token Previous() => _tokens[_current - 1];
    private protected bool IsAtEnd() => Current().Type == TokenType.EndOfInput;

    private protected static T At<T>(T node, Token token) where T : ExpressionNode
    {
        node.Line = token.Line;
        node.Column = token.Column;
        return node;
    }

    private protected ParseException Error(string message) => Error(Current(), message);

    private protected ParseException Error(Token token, string message)
    {
        var fullMessage = $"[Position {token.Position}] {message}";
        Errors.Add(fullMessage);
        ScriptErrors.Add(new ScriptError(message, token.Line, token.Column));
        return new ParseException(fullMessage);
    }

    private protected sealed class ParseException : Exception
    {
        public ParseException(string message) : base(message) { }
    }
}
