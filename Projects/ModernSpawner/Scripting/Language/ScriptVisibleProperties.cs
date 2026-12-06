using System;
using System.Collections.Generic;
using System.Reflection;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>The roots whose properties scripts reach through <see cref="ScriptVisibleProperties" />.</summary>
public enum ScriptVisibleRoot : byte
{
    Spawner,
    Entry
}

/// <summary>
/// The curated properties a script may reach on its own <c>spawner</c> and <c>entry</c> (spec §5.6). The list
/// stands apart from the <c>[CommandProperty]</c> levels, which are Developer on the spawner and absent on
/// entries, so scripts written at GameMaster can still read their own spawner. Each property is direct (one
/// path segment), and most are read-only. Properties resolve once, here, so binding a path costs a lookup.
/// </summary>
public static class ScriptVisibleProperties
{
    private static readonly Dictionary<string, Visible> _spawner = Build(
        typeof(ModernSpawner),
        ("Notes", true),
        ("Running", true),
        ("CurrentSubgroup", false),
        ("HoldSequence", true),
        ("Count", false),
        ("HomeRange", false),
        ("Name", false)
    );

    private static readonly Dictionary<string, Visible> _entry = Build(
        typeof(ModernSpawnerEntry),
        ("Subgroup", false),
        ("SpawnedName", false),
        ("SpawnedMaxCount", false),
        ("MinDelay", false),
        ("MaxDelay", false)
    );

    /// <summary>The CLR type a root's properties are declared on.</summary>
    public static Type RootType(ScriptVisibleRoot root) =>
        root == ScriptVisibleRoot.Spawner ? typeof(ModernSpawner) : typeof(ModernSpawnerEntry);

    /// <summary>
    /// Looks up a script-visible property by name, ignoring case. False when the root does not list it.
    /// </summary>
    public static bool TryGet(ScriptVisibleRoot root, string name, out PropertyInfo property, out bool writable)
    {
        var table = root == ScriptVisibleRoot.Spawner ? _spawner : _entry;
        if (table.TryGetValue(name, out var visible))
        {
            property = visible.Property;
            writable = visible.Writable;
            return true;
        }

        property = null;
        writable = false;
        return false;
    }

    private static Dictionary<string, Visible> Build(Type type, params (string Name, bool Writable)[] entries)
    {
        var table = new Dictionary<string, Visible>(entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, writable) in entries)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance, null, null, Type.EmptyTypes, null) ??
                           throw new InvalidOperationException($"{type.Name}.{name} is listed as script-visible but does not exist");

            if (writable && property.GetSetMethod() == null)
            {
                throw new InvalidOperationException($"{type.Name}.{name} is listed as writable but has no public setter");
            }

            table[name] = new Visible(property, writable);
        }

        return table;
    }

    private readonly record struct Visible(PropertyInfo Property, bool Writable);
}
