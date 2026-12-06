using System;
using Server.Engines.ModernSpawner.Scripting.Language;

namespace Server.Engines.ModernSpawner.Behaviors;

/// <summary>
/// Exposes a <see cref="SpawnerBehavior" /> method to scripts compiled for that behaviour. The method must be a
/// public instance method shaped <c>ScriptValue Name(ScriptFrame frame, ExpressionNode[] args)</c>. The name is
/// case-sensitive, like the built-ins', and may not be a built-in's or an action's.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ScriptFunctionAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    public int MinArgs { get; set; }

    /// <summary>The most arguments it takes, or <see cref="ScriptFunction.Variadic" />.</summary>
    public int MaxArgs { get; set; }

    /// <summary>Whether it is free of side effects, so <c>when:</c> and entry conditions may call it.</summary>
    public bool Pure { get; set; }

    /// <summary>
    /// The kind every call returns, when it is fixed; <see cref="ScriptValueKind.Nil" /> (the default) when it
    /// varies or the function returns nothing.
    /// </summary>
    public ScriptValueKind Result { get; set; }
}
