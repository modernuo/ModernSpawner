using System;
using Server.Engines.ModernSpawner.Scripting.Expressions;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// A function scripts can call (spec §5.3, §5.4). Calls bind to one at compile time, which checks the arity,
/// purity and hook, so run time does no name lookup. <see cref="Invoke" /> receives the call's argument
/// nodes and evaluates them itself, through the typed paths, so number and boolean arguments never box.
/// </summary>
public sealed class ScriptFunction
{
    /// <summary>The <see cref="MaxArgs" /> of a function that takes any number of arguments from its minimum.</summary>
    public const int Variadic = int.MaxValue;

    public ScriptFunction(
        string name, int minArgs, int maxArgs, bool pure, ScriptKindMask allowedKinds, ScriptValueKind resultKind,
        Func<ScriptFrame, ExpressionNode[], ScriptValue> invoke,
        Func<ExpressionNode[], ScriptKind, string> validate = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(minArgs);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxArgs, minArgs);
        ArgumentNullException.ThrowIfNull(invoke);

        Name = name;
        MinArgs = minArgs;
        MaxArgs = maxArgs;
        Pure = pure;
        AllowedKinds = allowedKinds;
        ResultKind = resultKind;
        Invoke = invoke;
        Validate = validate;
    }

    /// <summary>The name scripts call it by; case-sensitive.</summary>
    public string Name { get; }

    public int MinArgs { get; }

    /// <summary>The most arguments it takes, or <see cref="Variadic" />.</summary>
    public int MaxArgs { get; }

    /// <summary>Whether it is free of side effects, so <c>when:</c> and entry conditions may call it.</summary>
    public bool Pure { get; }

    /// <summary>The hooks that may call it.</summary>
    public ScriptKindMask AllowedKinds { get; }

    /// <summary>
    /// The kind every call returns, when it is fixed: <see cref="ScriptValueKind.Number" />,
    /// <see cref="ScriptValueKind.Boolean" /> or <see cref="ScriptValueKind.String" /> let a call take the typed
    /// evaluation paths. <see cref="ScriptValueKind.Nil" /> means the kind varies from call to call.
    /// </summary>
    public ScriptValueKind ResultKind { get; }

    /// <summary>Runs the function on a frame with the call's argument nodes.</summary>
    public Func<ScriptFrame, ExpressionNode[], ScriptValue> Invoke { get; }

    /// <summary>
    /// Optional compile-time check of a call's arguments in a hook, run by the binder once arity, purity and hook
    /// have passed: the error message, reported at the call's line and column, or null when the call is valid.
    /// It sees argument nodes only, so it checks what is known before a run, such as literal strings.
    /// </summary>
    public Func<ExpressionNode[], ScriptKind, string> Validate { get; }
}
