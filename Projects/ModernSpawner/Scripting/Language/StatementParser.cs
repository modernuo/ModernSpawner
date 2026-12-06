using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Expressions;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// Parses the statement layer of the script language (spec §5.1) over the lexer's tokens, delegating
/// expressions to <see cref="ExpressionParser" />. It binds every name it meets: a declared local becomes a
/// slot in <see cref="ScriptFrame.Locals" />, a root stays a root, and anything else is a compile error.
/// Parsing stops at the first error, which is recorded in <see cref="ExpressionParser.ScriptErrors" />.
/// </summary>
internal sealed class StatementParser : ExpressionParser
{
    // Locals in scope, innermost last; a block truncates both lists back to its start when it closes.
    private readonly List<string> _localNames = [];
    private readonly List<int> _localSlots = [];
    private int _scopeStart;
    private int _nextSlot;

    public StatementParser(List<Token> tokens) : base(tokens)
    {
    }

    /// <summary>How many local slots the parsed script uses.</summary>
    public int LocalCount => _nextSlot;

    /// <summary>Parses a whole script as a block. Returns null on a parse error.</summary>
    public Statement ParseScript()
    {
        try
        {
            var block = ParseBlock();
            if (!IsAtEnd())
            {
                throw Error($"unexpected '{Current().Lexeme}'");
            }

            return block;
        }
        catch (ParseException)
        {
            return null;
        }
    }

    /// <summary>Parses a whole source as a single expression. Returns null on a parse error.</summary>
    public ExpressionNode ParseCondition()
    {
        try
        {
            var expr = ParseExpression();
            if (!IsAtEnd())
            {
                throw Error($"unexpected '{Current().Lexeme}'");
            }

            return expr;
        }
        catch (ParseException)
        {
            return null;
        }
    }

    /// <summary>
    /// block := { statement [';'] }. A block ends at 'end', 'else', 'elseif' or the end of input, and the
    /// locals it declares go out of scope with it.
    /// </summary>
    private BlockStatement ParseBlock()
    {
        EnterNesting();

        var start = Current();
        var outerScopeStart = _scopeStart;
        _scopeStart = _localNames.Count;

        var statements = new List<Statement>();
        while (!IsAtEnd() && !Check(TokenType.End) && !Check(TokenType.Else) && !Check(TokenType.Elseif))
        {
            statements.Add(ParseStatement());
            Match(TokenType.Semicolon);
        }

        _localNames.RemoveRange(_scopeStart, _localNames.Count - _scopeStart);
        _localSlots.RemoveRange(_scopeStart, _localSlots.Count - _scopeStart);
        _scopeStart = outerScopeStart;

        ExitNesting();

        return Place(new BlockStatement(statements.ToArray()), start);
    }

    /// <summary>
    /// statement := assignment | localdecl | call | ifstat | 'return'
    /// </summary>
    private Statement ParseStatement()
    {
        var start = Current();

        if (Match(TokenType.Local))
        {
            return ParseLocal(start);
        }

        if (Match(TokenType.If))
        {
            return ParseIf(start);
        }

        if (Match(TokenType.Return))
        {
            return ParseReturn(start);
        }

        if (Check(TokenType.Identifier))
        {
            return ParseAssignmentOrCall(start);
        }

        throw Error($"unexpected '{start.Lexeme}'");
    }

    /// <summary>
    /// retstat := 'return' [';'], and, as in Lua, it must be the last statement of its block: what follows it
    /// is 'end', 'else', 'elseif' or the end of input.
    /// </summary>
    private Statement ParseReturn(Token start)
    {
        Match(TokenType.Semicolon);
        if (!IsAtEnd() && !Check(TokenType.End) && !Check(TokenType.Else) && !Check(TokenType.Elseif))
        {
            throw Error("'return' must be the last statement in its block");
        }

        return Place(new ReturnStatement(), start);
    }

    /// <summary>
    /// localdecl := 'local' NAME [ '=' expr ]. The name is declared after its value is parsed, so
    /// <c>local x = x</c> does not see itself, as in Lua.
    /// </summary>
    private Statement ParseLocal(Token start)
    {
        var name = Consume(TokenType.Identifier, "name expected after 'local'");

        ExpressionNode value = null;
        if (Match(TokenType.Assign))
        {
            value = ParseExpression();
        }

        var slot = Declare(name);
        return Place(new LocalAssignStatement(slot, value), start);
    }

    /// <summary>
    /// ifstat := 'if' expr 'then' block { 'elseif' expr 'then' block } [ 'else' block ] 'end'
    /// </summary>
    private Statement ParseIf(Token start)
    {
        var conditions = new List<ExpressionNode>();
        var blocks = new List<Statement>();

        do
        {
            conditions.Add(ParseExpression());
            Consume(TokenType.Then, "'then' expected");
            blocks.Add(ParseBlock());
        } while (Match(TokenType.Elseif));

        Statement elseBlock = null;
        if (Match(TokenType.Else))
        {
            elseBlock = ParseBlock();
        }

        Consume(TokenType.End, $"'end' expected (to close 'if' at line {start.Line})");

        return Place(new IfStatement(conditions.ToArray(), blocks.ToArray(), elseBlock), start);
    }

    /// <summary>
    /// call | assignment, where lvalue := NAME (a declared local) | root { '.' NAME }+
    /// </summary>
    private Statement ParseAssignmentOrCall(Token start)
    {
        var target = ParseCall();

        switch (target)
        {
            case FunctionCallExpression call:
                {
                    return Place(new CallStatement(call), start);
                }
            case LocalExpression local:
                {
                    Consume(TokenType.Assign, "'=' expected");
                    return Place(new LocalAssignStatement(local.Slot, ParseExpression()), start);
                }
            case PropertyAccessExpression { PropertyPath.Count: > 0 } property:
                {
                    Consume(TokenType.Assign, "'=' expected");
                    return Place(new PropertyAssignStatement(property, ParseExpression()), start);
                }
            case PropertyAccessExpression root:
                {
                    throw Error(start, $"cannot assign to root '{root.ObjectName}'");
                }
            default:
                {
                    throw Error(start, "statement expected");
                }
        }
    }

    /// <summary>
    /// A name that is not called: the innermost declared local of that name, or a root. Locals have no
    /// properties; only roots are read through.
    /// </summary>
    private protected override ExpressionNode ResolveName(Token name, List<string> path)
    {
        if (TryFindLocal(name.Lexeme, out var slot))
        {
            if (path.Count > 0)
            {
                throw Error(name, $"cannot read a property of local '{name.Lexeme}'; only roots have properties");
            }

            return new LocalExpression(slot, name.Lexeme);
        }

        if (PropertyAccessExpression.IsRootName(name.Lexeme))
        {
            return new PropertyAccessExpression(name.Lexeme, path);
        }

        throw Error(name, $"unknown name '{name.Lexeme}'");
    }

    private bool TryFindLocal(string name, out int slot)
    {
        for (var i = _localNames.Count - 1; i >= 0; i--)
        {
            if (_localNames[i] == name)
            {
                slot = _localSlots[i];
                return true;
            }
        }

        slot = -1;
        return false;
    }

    /// <summary>Declares a local in the current block and gives it a fresh slot.</summary>
    private int Declare(Token name)
    {
        if (PropertyAccessExpression.IsRootName(name.Lexeme))
        {
            throw Error(name, $"'{name.Lexeme}' is a root and cannot be declared as a local");
        }

        for (var i = _scopeStart; i < _localNames.Count; i++)
        {
            if (_localNames[i] == name.Lexeme)
            {
                throw Error(name, $"local '{name.Lexeme}' is already declared in this block");
            }
        }

        if (_nextSlot >= ScriptFrame.MaxLocals)
        {
            throw Error(name, $"too many locals (limit {ScriptFrame.MaxLocals})");
        }

        var slot = _nextSlot++;
        _localNames.Add(name.Lexeme);
        _localSlots.Add(slot);
        return slot;
    }

    private static T Place<T>(T statement, Token token) where T : Statement
    {
        statement.Line = token.Line;
        statement.Column = token.Column;
        return statement;
    }
}
