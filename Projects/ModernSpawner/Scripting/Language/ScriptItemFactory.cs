using System;
using System.Collections.Generic;
using System.Reflection;
using Server.Commands;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// Creates the items <c>add</c>, <c>equip</c> and <c>give</c> hand out (spec §5.4, §5.6). The type must be an
/// item constructible at the given level through a constructor that takes no arguments, and the props string, in
/// ModernUO's <c>Name Value</c> syntax split as <see cref="CommandSystem.Split" /> splits it, may set only what
/// <c>[CommandProperty]</c> lets that level write, never a deny-listed name. Types and props strings are resolved
/// and converted once per level and reused, so a script that gives the same item every run parses nothing after
/// its first. Every failure is an error message, never an exception, and a half-built item is deleted.
/// </summary>
public static class ScriptItemFactory
{
    // Non-literal props strings can be built per run, so the prepared-props cache stops growing here.
    private const int MaxCachedProps = 1024;

    private static readonly Dictionary<Type, Creator> _creators = new();
    private static readonly Dictionary<(Type, string, AccessLevel), PreparedProps> _props = new();

    /// <summary>
    /// Finds an item type by name, ignoring case, and checks that <paramref name="level" /> may construct it.
    /// </summary>
    public static bool TryResolveType(string typeName, AccessLevel level, out Type type, out string error)
    {
        type = string.IsNullOrWhiteSpace(typeName) ? null : AssemblyHandler.FindTypeByName(typeName);
        if (type == null)
        {
            error = $"unknown item type '{typeName}'";
            return false;
        }

        error = GetCreator(type).CheckLevel(level);
        if (error != null)
        {
            type = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Checks a props string before any item exists: that it splits into name/value pairs, and that no name is
    /// malformed or deny-listed. With a <paramref name="type" />, every property must also be writable at
    /// <paramref name="level" /> and every value must convert to its property's type.
    /// </summary>
    public static bool TryValidateProps(Type type, string props, AccessLevel level, out string error)
    {
        if (type == null)
        {
            return TrySplit(props, out _, out error);
        }

        error = Prepare(type, props, level).Error;
        return error == null;
    }

    /// <summary>
    /// Creates an item of <paramref name="type" /> at <paramref name="level" /> and applies <paramref name="props" />
    /// (null or empty for none). On failure <paramref name="item" /> is null, any item built is deleted, and
    /// <paramref name="error" /> says why.
    /// </summary>
    public static bool TryCreate(Type type, string props, AccessLevel level, out Item item, out string error)
    {
        item = null;

        if (type == null)
        {
            error = "no item type";
            return false;
        }

        var creator = GetCreator(type);
        error = creator.CheckLevel(level);
        if (error != null)
        {
            return false;
        }

        var prepared = Prepare(type, props, level);
        if (prepared.Error != null)
        {
            error = prepared.Error;
            return false;
        }

        Item created = null;
        try
        {
            created = creator.Constructor.Invoke(creator.Arguments) as Item;
            if (created == null)
            {
                error = $"'{type.Name}' could not be created";
                return false;
            }

            error = prepared.Apply(created);
        }
        catch (Exception e)
        {
            // Content constructors and setters run arbitrary code; whatever they throw fails the action.
            var inner = e is TargetInvocationException { InnerException: { } ie } ? ie : e;
            error = $"creating '{type.Name}' failed: {inner.Message}";
        }

        if (error != null)
        {
            created?.Delete();
            return false;
        }

        item = created;
        return true;
    }

    private static Creator GetCreator(Type type)
    {
        if (!_creators.TryGetValue(type, out var creator))
        {
            creator = Creator.Build(type);
            _creators[type] = creator;
        }

        return creator;
    }

    private static PreparedProps Prepare(Type type, string props, AccessLevel level)
    {
        if (string.IsNullOrWhiteSpace(props))
        {
            return PreparedProps.None;
        }

        var key = (type, props, level);
        if (_props.TryGetValue(key, out var prepared))
        {
            return prepared;
        }

        prepared = PreparedProps.Build(type, props, level);
        if (_props.Count < MaxCachedProps)
        {
            _props[key] = prepared;
        }

        return prepared;
    }

    /// <summary>
    /// Splits a props string into names and values. Fails on an odd count, or on a name that is malformed or
    /// deny-listed for writes (ruling R14).
    /// </summary>
    private static bool TrySplit(string props, out string[] parts, out string error)
    {
        parts = string.IsNullOrWhiteSpace(props) ? [] : CommandSystem.Split(props);
        if (parts.Length % 2 != 0)
        {
            error = $"props '{props}' must be name/value pairs; '{parts[^1]}' has no value";
            return false;
        }

        for (var i = 0; i < parts.Length; i += 2)
        {
            foreach (var segment in parts[i].Split('.'))
            {
                if (segment.Length == 0)
                {
                    error = $"malformed property name '{parts[i]}' in props";
                    return false;
                }

                if (ScriptPropertyPath.IsDenied(segment, PropertyAccess.Write))
                {
                    error = $"access denied: props may not set '{segment}'";
                    return false;
                }
            }
        }

        error = null;
        return true;
    }

    /// <summary>The constructor that takes no arguments, and the level its [Constructible] asks for.</summary>
    private sealed class Creator
    {
        public ConstructorInfo Constructor { get; private init; }

        /// <summary>Type.Missing for each optional parameter, so the constructor runs with its defaults.</summary>
        public object[] Arguments { get; private init; }

        /// <summary>Why the type can never be created, whatever the level; null when it can.</summary>
        private string Error { get; init; }

        private Type Type { get; init; }

        public static Creator Build(Type type)
        {
            if (!typeof(Item).IsAssignableFrom(type) || type.IsAbstract)
            {
                return new Creator { Type = type, Error = $"'{type.Name}' is not an item type" };
            }

            var constructor = type.GetConstructor(null, null, out var parameterCount);
            if (constructor == null)
            {
                return new Creator { Type = type, Error = $"'{type.Name}' has no constructor that takes no arguments" };
            }

            var arguments = parameterCount == 0 ? [] : new object[parameterCount];
            Array.Fill(arguments, Type.Missing);

            return new Creator { Type = type, Constructor = constructor, Arguments = arguments };
        }

        /// <summary>Null when <paramref name="level" /> may create the type; else why not.</summary>
        public string CheckLevel(AccessLevel level)
        {
            if (Error != null)
            {
                return Error;
            }

            return Attributes.IsConstructible(Constructor, level)
                ? null
                : $"access denied: '{Type.Name}' is not constructible at {level}";
        }
    }

    /// <summary>A props string resolved on one type at one level: each property chain and its converted value.</summary>
    private sealed class PreparedProps
    {
        public static readonly PreparedProps None = new() { Chains = [], Values = [] };

        private PropertyInfo[][] Chains { get; init; }

        private object[] Values { get; init; }

        /// <summary>Why the props string cannot be applied; null when it can.</summary>
        public string Error { get; private init; }

        public static PreparedProps Build(Type type, string props, AccessLevel level)
        {
            if (!TrySplit(props, out var parts, out var error))
            {
                return new PreparedProps { Error = error };
            }

            var count = parts.Length / 2;
            var chains = new PropertyInfo[count][];
            var values = new object[count];

            for (var i = 0; i < count; i++)
            {
                var name = parts[i * 2];
                var text = parts[i * 2 + 1];

                var chain = Properties.GetPropertyInfoChain(level, type, name, PropertyAccess.Write, out var failReason);
                if (chain == null)
                {
                    return new PreparedProps { Error = $"props '{name}' on {type.Name}: {failReason}" };
                }

                for (var j = 0; j < chain.Length - 1; j++)
                {
                    if (chain[j].PropertyType.IsValueType)
                    {
                        return new PreparedProps
                        {
                            Error = $"props '{name}' on {type.Name}: cannot write through '{chain[j].Name}', which is a value"
                        };
                    }
                }

                var leaf = chain[^1];
                if (!ScriptConvert.TryConvert(ScriptValue.From(text), leaf.PropertyType, out var value, out var conversionError))
                {
                    return new PreparedProps { Error = $"props '{name}' on {type.Name}: {conversionError}" };
                }

                chains[i] = chain;
                values[i] = value;
            }

            return new PreparedProps { Chains = chains, Values = values };
        }

        /// <summary>Sets every property on <paramref name="item" />; the error, or null when all were set.</summary>
        public string Apply(Item item)
        {
            for (var i = 0; i < Chains.Length; i++)
            {
                var chain = Chains[i];
                object owner = item;

                // As a script write (ruling R15): every object passed through must not outrank the script level.
                for (var j = 0; j < chain.Length - 1; j++)
                {
                    owner = chain[j].GetValue(owner);
                    if (owner == null)
                    {
                        return $"props '{chain[j].Name}' is nil on {item.GetType().Name}";
                    }

                    if (ScriptAccessGuard.Outranks(owner))
                    {
                        return ScriptAccessGuard.OutranksMessage;
                    }
                }

                chain[^1].SetValue(owner, Values[i]);
            }

            return null;
        }
    }
}
