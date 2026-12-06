using System.Collections.Generic;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Expressions;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// Binds a parsed script to its hook (spec §5.2, §5.3), after parsing and before it is shared. Every call is
/// resolved to a <see cref="ScriptFunction" /> by its exact name (a built-in or action first, then a function of
/// the script's behaviour when it is compiled for one), and its arity, purity and allowed hooks are
/// checked; every root is checked against the roots the hook provides. Each failure is recorded as a
/// <see cref="ScriptError" /> at the call's or name's line and column, and binding goes on to report the rest.
/// </summary>
internal static class Binder
{
    private const ScriptKindMask TargetKinds = ScriptKindMask.EntrySpawn | ScriptKindMask.EntryDeath;

    private const ScriptKindMask EntryKinds =
        ScriptKindMask.EntrySpawn | ScriptKindMask.EntryDeath | ScriptKindMask.EntryCondition;

    public static void Bind(Statement statement, ScriptKind kind, string behaviorName, List<ScriptError> errors)
    {
        switch (statement)
        {
            case BlockStatement block:
                {
                    foreach (var inner in block.Statements)
                    {
                        Bind(inner, kind, behaviorName, errors);
                    }

                    break;
                }
            case LocalAssignStatement local:
                {
                    if (local.Value != null)
                    {
                        Bind(local.Value, kind, behaviorName, errors);
                    }

                    break;
                }
            case PropertyAssignStatement assign:
                {
                    if (BindRoot(assign.Target, kind, errors))
                    {
                        BindPath(assign.Path, assign.Line, assign.Column, errors);
                    }

                    Bind(assign.Value, kind, behaviorName, errors);
                    break;
                }
            case CallStatement call:
                {
                    Bind(call.Call, kind, behaviorName, errors);
                    break;
                }
            case IfStatement ifStatement:
                {
                    var conditions = ifStatement.Conditions;
                    var blocks = ifStatement.Blocks;
                    for (var i = 0; i < conditions.Length; i++)
                    {
                        Bind(conditions[i], kind, behaviorName, errors);
                        Bind(blocks[i], kind, behaviorName, errors);
                    }

                    if (ifStatement.ElseBlock != null)
                    {
                        Bind(ifStatement.ElseBlock, kind, behaviorName, errors);
                    }

                    break;
                }
        }
    }

    public static void Bind(ExpressionNode expression, ScriptKind kind, string behaviorName, List<ScriptError> errors)
    {
        switch (expression)
        {
            case FunctionCallExpression call:
                {
                    BindCall(call, kind, behaviorName, errors);
                    foreach (var argument in call.Arguments)
                    {
                        Bind(argument, kind, behaviorName, errors);
                    }

                    break;
                }
            case PropertyAccessExpression access:
                {
                    if (BindRoot(access, kind, errors) && access.Path != null)
                    {
                        BindPath(access.Path, access.Line, access.Column, errors);
                    }

                    break;
                }
            case BinaryExpression binary:
                {
                    Bind(binary.Left, kind, behaviorName, errors);
                    Bind(binary.Right, kind, behaviorName, errors);
                    break;
                }
            case UnaryExpression unary:
                {
                    Bind(unary.Operand, kind, behaviorName, errors);
                    break;
                }
            case GroupExpression group:
                {
                    Bind(group.Inner, kind, behaviorName, errors);
                    break;
                }
        }
    }

    /// <summary>Checks that the hook provides the root; false (with an error recorded) when it does not.</summary>
    private static bool BindRoot(PropertyAccessExpression access, ScriptKind kind, List<ScriptError> errors)
    {
        if (RootKinds(access.ObjectName).Includes(kind))
        {
            return true;
        }

        errors.Add(Error(access, $"'{access.ObjectName}' is not available in {kind}"));
        return false;
    }

    /// <summary>
    /// Binds a property path (spec §5.6): the deny-list, and for <c>spawner</c> and <c>entry</c> the
    /// script-visible list. Paths through a name that is not a root are left to the parser, which reports it.
    /// </summary>
    private static void BindPath(ScriptPropertyPath path, int line, int column, List<ScriptError> errors)
    {
        if (path.CompileError != null && PropertyAccessExpression.IsRootName(path.RootName))
        {
            errors.Add(new ScriptError(path.CompileError, line, column));
        }
    }

    /// <summary>
    /// Resolves a call to a built-in or action, then to a function of the script's behaviour, and checks it.
    /// </summary>
    private static void BindCall(
        FunctionCallExpression call, ScriptKind kind, string behaviorName, List<ScriptError> errors
    )
    {
        var name = call.FunctionName;
        if (!ScriptFunctions.TryGet(name, out var fn)
            && !(SpawnerBehaviors.TryGet(behaviorName, out var behavior) && behavior.TryGetFunction(name, out fn)))
        {
            errors.Add(Error(call, $"unknown function '{name}'"));
            return;
        }

        var count = call.Arguments.Length;
        if (count < fn.MinArgs || count > fn.MaxArgs)
        {
            errors.Add(Error(call, $"'{name}' takes {DescribeArity(fn)}, got {count}"));
        }
        else if (!fn.Pure && kind.IsPure())
        {
            errors.Add(Error(call, $"'{name}' has side effects and is not allowed in {kind}"));
        }
        else if (!fn.AllowedKinds.Includes(kind))
        {
            errors.Add(Error(call, $"'{name}' is not available in {kind}"));
        }
        else
        {
            var error = fn.Validate?.Invoke(call.Arguments, kind);
            if (error != null)
            {
                errors.Add(Error(call, error));
            }
            else
            {
                call.Bind(fn);
            }
        }
    }

    /// <summary>
    /// The hooks that provide a root (spec §5.2). <c>trigMob</c> is provided everywhere, though it is nil at run
    /// time in Activate and Deactivate. A name that is not a root is left to the parser, which reports it.
    /// </summary>
    private static ScriptKindMask RootKinds(string name) =>
        name switch
        {
            "target" => TargetKinds,
            "entry"  => EntryKinds,
            _        => ScriptKindMask.All
        };

    private static string DescribeArity(ScriptFunction fn)
    {
        if (fn.MaxArgs == ScriptFunction.Variadic)
        {
            return $"at least {fn.MinArgs} {Arguments(fn.MinArgs)}";
        }

        return fn.MinArgs == fn.MaxArgs
            ? $"{fn.MinArgs} {Arguments(fn.MinArgs)}"
            : $"{fn.MinArgs} to {fn.MaxArgs} arguments";
    }

    private static string Arguments(int count) => count == 1 ? "argument" : "arguments";

    private static ScriptError Error(ExpressionNode node, string message) => new(message, node.Line, node.Column);
}
