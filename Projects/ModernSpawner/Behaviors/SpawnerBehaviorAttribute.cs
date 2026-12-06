using System;

namespace Server.Engines.ModernSpawner.Behaviors;

/// <summary>
/// Declares a <see cref="SpawnerBehavior" /> to the startup scan. <see cref="Name" /> is what spawners attach it
/// by, matched case-insensitively; <see cref="Summary" /> is the one line staff see when choosing one.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class SpawnerBehaviorAttribute(string name, string summary) : Attribute
{
    public string Name { get; } = name;

    public string Summary { get; } = summary;
}
