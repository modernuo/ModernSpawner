using System;
using Server.Commands;
using Server.Engines.ModernSpawner.Scripting.Expressions;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// How a statement finished: run on, or end the script (a <c>return</c>).
/// </summary>
public enum StatementResult : byte
{
    Continue,
    Return
}

/// <summary>
/// Base class for statement nodes (spec §5.1). Statements run on a <see cref="ScriptFrame" />, report early exit
/// through <see cref="StatementResult" /> rather than exceptions, and throw <see cref="ScriptRuntimeError" />
/// carrying their source position when they fail.
/// </summary>
public abstract class Statement
{
    /// <summary>The 1-based source line of the token this statement starts at.</summary>
    public int Line { get; internal set; }

    /// <summary>The 1-based source column of the token this statement starts at.</summary>
    public int Column { get; internal set; }

    public abstract StatementResult Execute(ScriptFrame frame);

    /// <summary>A runtime error positioned at this statement.</summary>
    protected ScriptRuntimeError Error(string message) => new(message, Line, Column);
}

/// <summary>
/// A sequence of statements, run in order until one returns.
/// </summary>
public sealed class BlockStatement : Statement
{
    private readonly Statement[] _statements;

    /// <summary>A block with no statements.</summary>
    public static BlockStatement Empty { get; } = new([]);

    public BlockStatement(Statement[] statements) => _statements = statements;

    public ReadOnlySpan<Statement> Statements => _statements;

    public override StatementResult Execute(ScriptFrame frame)
    {
        for (var i = 0; i < _statements.Length; i++)
        {
            if (_statements[i].Execute(frame) == StatementResult.Return)
            {
                return StatementResult.Return;
            }
        }

        return StatementResult.Continue;
    }
}

/// <summary>
/// <c>local x [= expr]</c> or <c>x = expr</c>: stores a value in a local's slot. A declaration without a value
/// stores nil.
/// </summary>
public sealed class LocalAssignStatement : Statement
{
    public int Slot { get; }

    /// <summary>The assigned value, or null for a bare <c>local x</c>.</summary>
    public ExpressionNode Value { get; }

    public LocalAssignStatement(int slot, ExpressionNode value)
    {
        Slot = slot;
        Value = value;
    }

    public override StatementResult Execute(ScriptFrame frame)
    {
        frame.Locals[Slot] = Value == null ? ScriptValue.Nil : Value.Evaluate(frame);
        return StatementResult.Continue;
    }
}

/// <summary>
/// <c>root.Path = expr</c>: a property write through a root. The value is converted to the property's type
/// (spec §5.5) and written through a write-mode <see cref="ScriptPropertyPath" />, so the deny-list, the
/// script-visible list and the [CommandProperty] write gate all apply. Writing through a nil or deleted root, a
/// denied or missing property, and a failed conversion are runtime errors at this statement.
/// </summary>
public sealed class PropertyAssignStatement : Statement
{
    private ScriptPropertyPath _path;

    public PropertyAccessExpression Target { get; }

    public ExpressionNode Value { get; }

    public PropertyAssignStatement(PropertyAccessExpression target, ExpressionNode value)
    {
        Target = target;
        Value = value;
    }

    /// <summary>The write path, created at this statement's position the first time it is needed (normally by the binder).</summary>
    internal ScriptPropertyPath Path =>
        _path ??= ScriptPropertyPath.Create(Target.ObjectName, Target.PropertyPath, PropertyAccess.Write, Line, Column);

    public override StatementResult Execute(ScriptFrame frame)
    {
        var path = Path;

        // The value first, as Lua does, so a root deleted while it is computed is seen below.
        var value = Value.Evaluate(frame);
        var root = Target.ResolveObject(frame);
        if (root == null)
        {
            throw Error($"attempt to write '{path.Text}' through nil '{Target.ObjectName}'");
        }

        if (root is IEntity { Deleted: true })
        {
            throw Error($"attempt to write '{path.Text}' through deleted '{Target.ObjectName}'");
        }

        path.Write(root, value, frame);
        return StatementResult.Continue;
    }
}

/// <summary>
/// A function call run for its effect; its result is discarded.
/// </summary>
public sealed class CallStatement : Statement
{
    public FunctionCallExpression Call { get; }

    public CallStatement(FunctionCallExpression call) => Call = call;

    public override StatementResult Execute(ScriptFrame frame)
    {
        Call.Evaluate(frame);
        return StatementResult.Continue;
    }
}

/// <summary>
/// <c>if c then … {elseif c then …} [else …] end</c>: runs the block of the first truthy condition, or the
/// else block.
/// </summary>
public sealed class IfStatement : Statement
{
    private readonly ExpressionNode[] _conditions;
    private readonly Statement[] _blocks;

    /// <summary>The else block, or null when there is none.</summary>
    public Statement ElseBlock { get; }

    public IfStatement(ExpressionNode[] conditions, Statement[] blocks, Statement elseBlock)
    {
        _conditions = conditions;
        _blocks = blocks;
        ElseBlock = elseBlock;
    }

    public ReadOnlySpan<ExpressionNode> Conditions => _conditions;

    public ReadOnlySpan<Statement> Blocks => _blocks;

    public override StatementResult Execute(ScriptFrame frame)
    {
        for (var i = 0; i < _conditions.Length; i++)
        {
            if (_conditions[i].EvaluateBoolean(frame))
            {
                return _blocks[i].Execute(frame);
            }
        }

        return ElseBlock == null ? StatementResult.Continue : ElseBlock.Execute(frame);
    }
}

/// <summary>
/// <c>return</c>: ends the script.
/// </summary>
public sealed class ReturnStatement : Statement
{
    public override StatementResult Execute(ScriptFrame frame) => StatementResult.Return;
}
