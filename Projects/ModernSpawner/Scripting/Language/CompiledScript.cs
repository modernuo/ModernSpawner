using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Expressions;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// A compiled script (spec §6.1): immutable and owner-free, so every spawner with the same source, hook and
/// behavior shares one instance through <see cref="ScriptCompiler" />'s cache. A statement hook compiles to a
/// <see cref="Body" />; <see cref="ScriptKind.EntryCondition" /> and <see cref="ScriptKind.TriggerWhen" />
/// compile to a single <see cref="Condition" />.
/// </summary>
public sealed class CompiledScript
{
    private static readonly CompiledScript[] _empty = CreateEmpty();

    public string Source { get; }

    public ScriptKind Kind { get; }

    /// <summary>The behavior the script belongs to, or null for a spawner's or entry's own script.</summary>
    public string BehaviorName { get; }

    /// <summary>The compile errors, each with its line and column; empty when the script is valid.</summary>
    public IReadOnlyList<ScriptError> Errors { get; }

    public bool IsValid => Errors.Count == 0;

    /// <summary>The statements of a statement hook; null for a condition kind and for an invalid script.</summary>
    internal Statement Body { get; }

    /// <summary>The expression of a condition kind; null for a statement hook and for an invalid script.</summary>
    internal ExpressionNode Condition { get; }

    /// <summary>How many local slots a run needs; at most <see cref="ScriptFrame.MaxLocals" />.</summary>
    internal int LocalCount { get; }

    private CompiledScript(
        string source, ScriptKind kind, string behaviorName, ScriptError[] errors, Statement body,
        ExpressionNode condition, int localCount
    )
    {
        Source = source;
        Kind = kind;
        BehaviorName = behaviorName;
        Errors = errors;
        Body = body;
        Condition = condition;
        LocalCount = localCount;
    }

    /// <summary>
    /// The shared script for an empty source: valid, with an empty <see cref="Body" /> and no
    /// <see cref="Condition" />, whatever the kind.
    /// </summary>
    public static CompiledScript Empty(ScriptKind kind) => _empty[(int)kind];

    /// <summary>Whether scripts of this kind are a single expression rather than a block.</summary>
    public static bool IsConditionKind(ScriptKind kind) => kind is ScriptKind.EntryCondition or ScriptKind.TriggerWhen;

    internal static CompiledScript FromBody(
        string source, ScriptKind kind, string behaviorName, Statement body, int localCount
    ) => new(source, kind, behaviorName, [], body, null, localCount);

    internal static CompiledScript FromCondition(
        string source, ScriptKind kind, string behaviorName, ExpressionNode condition
    ) => new(source, kind, behaviorName, [], null, condition, 0);

    internal static CompiledScript Failed(string source, ScriptKind kind, string behaviorName, ScriptError[] errors) =>
        new(source, kind, behaviorName, errors, null, null, 0);

    private static CompiledScript[] CreateEmpty()
    {
        var kinds = new CompiledScript[(int)ScriptKind.TriggerWhen + 1];
        for (var i = 0; i < kinds.Length; i++)
        {
            kinds[i] = new CompiledScript(string.Empty, (ScriptKind)i, null, [], BlockStatement.Empty, null, 0);
        }

        return kinds;
    }
}
