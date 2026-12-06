using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;

namespace Server.Engines.ModernSpawner.Behaviors;

/// <summary>A registered <see cref="SpawnerBehavior" />: its name, its factory and its script functions.</summary>
public sealed class SpawnerBehaviorInfo
{
    private readonly Dictionary<string, ScriptFunction> _functions;

    internal SpawnerBehaviorInfo(
        string name, string summary, Type type, Func<SpawnerBehavior> create, Dictionary<string, ScriptFunction> functions
    )
    {
        Name = name;
        Summary = summary;
        Type = type;
        Create = create;
        _functions = functions;
    }

    /// <summary>The name as declared; lookups ignore case.</summary>
    public string Name { get; }

    public string Summary { get; }

    public Type Type { get; }

    /// <summary>Creates a new instance; compiled once at registration.</summary>
    internal Func<SpawnerBehavior> Create { get; }

    /// <summary>Finds one of the behaviour's script functions by its exact, case-sensitive name.</summary>
    internal bool TryGetFunction(string name, out ScriptFunction fn) => _functions.TryGetValue(name, out fn);
}
