using System;
using System.Collections.Generic;
using System.Linq.Expressions;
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

    // The root name props paths are shown by in errors (item.Hue).
    private const string PropsRootName = "item";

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

        error = CheckCreatable(type, level);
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
            return TrySplit(props, out _, out _, out error);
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
            created = creator.Create();
            error = prepared.Apply(created);
        }
        catch (Exception e)
        {
            // Content constructors and setters run arbitrary code; whatever they throw fails the action.
            error = $"creating '{type.Name}' failed: {e.Message}";
        }

        if (error != null)
        {
            created?.Delete();
            return false;
        }

        item = created;
        return true;
    }

    /// <summary>Null when <paramref name="level" /> may create <paramref name="type" />; else why not.</summary>
    internal static string CheckCreatable(Type type, AccessLevel level) => GetCreator(type).CheckLevel(level);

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
    /// Splits a props string into names and values, and makes each name a write path on an item. Fails on an odd
    /// count, or on a name that is malformed or deny-listed for writes (ruling R14), as the path itself decides.
    /// </summary>
    private static bool TrySplit(string props, out string[] parts, out ScriptPropertyPath[] paths, out string error)
    {
        parts = string.IsNullOrWhiteSpace(props) ? [] : CommandSystem.Split(props);
        paths = null;
        if (parts.Length % 2 != 0)
        {
            error = $"props '{props}' must be name/value pairs; '{parts[^1]}' has no value";
            return false;
        }

        paths = new ScriptPropertyPath[parts.Length / 2];
        for (var i = 0; i < paths.Length; i++)
        {
            var path = ScriptPropertyPath.Create(PropsRootName, parts[i * 2].Split('.'), PropertyAccess.Write, 0, 0);
            if (path.CompileError != null)
            {
                error = $"props: {path.CompileError}";
                return false;
            }

            paths[i] = path;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// The constructor that takes no arguments, compiled to a delegate with its parameters' default values, and
    /// the level its [Constructible] asks for, both read once per type.
    /// </summary>
    private sealed class Creator
    {
        /// <summary>Creates the item; null when the type can never be created.</summary>
        public Func<Item> Create { get; private init; }

        /// <summary>Why the type can never be created, whatever the level; null when it can.</summary>
        private string Error { get; init; }

        private Type Type { get; init; }

        /// <summary>Whether the constructor carries [Constructible]; without it nothing may construct it.</summary>
        private bool IsConstructible { get; init; }

        private AccessLevel ConstructibleLevel { get; init; }

        public static Creator Build(Type type)
        {
            if (!typeof(Item).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
            {
                return new Creator { Type = type, Error = $"'{type.Name}' is not an item type" };
            }

            var constructor = type.GetConstructor(null, null, out _);
            if (constructor == null)
            {
                return new Creator { Type = type, Error = $"'{type.Name}' has no constructor that takes no arguments" };
            }

            // The attribute Attributes.IsConstructible reads, read the same way but once rather than per creation.
            var attributes = constructor.GetCustomAttributes(typeof(ConstructibleAttribute), false);
            var attribute = attributes.Length > 0 ? (ConstructibleAttribute)attributes[0] : null;

            // Nothing may construct a type without [Constructible], so it is refused before anything is compiled.
            if (attribute == null)
            {
                return new Creator { Type = type };
            }

            var parameters = constructor.GetParameters();
            var arguments = new Expression[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                arguments[i] = DefaultArgument(parameters[i]);
            }

            var create = Expression.Lambda<Func<Item>>(
                Expression.Convert(Expression.New(constructor, arguments), typeof(Item))
            ).Compile();

            return new Creator
            {
                Type = type,
                Create = create,
                IsConstructible = true,
                ConstructibleLevel = attribute.AccessLevel
            };
        }

        /// <summary>Null when <paramref name="level" /> may create the type; else why not.</summary>
        public string CheckLevel(AccessLevel level)
        {
            if (Error != null)
            {
                return Error;
            }

            return IsConstructible && level >= ConstructibleLevel
                ? null
                : $"access denied: '{Type.Name}' is not constructible at {level}";
        }

        /// <summary>An optional parameter's default value, as the compiler would pass it.</summary>
        private static Expression DefaultArgument(ParameterInfo parameter)
        {
            var type = parameter.ParameterType;
            var value = parameter.DefaultValue;
            if (value == null || value == DBNull.Value || value == Type.Missing)
            {
                return Expression.Default(type);
            }

            var underlying = Nullable.GetUnderlyingType(type) ?? type;
            if (underlying.IsEnum && !underlying.IsInstanceOfType(value))
            {
                value = Enum.ToObject(underlying, value);
            }

            return Expression.Convert(Expression.Constant(value), type);
        }
    }

    /// <summary>
    /// A props string resolved on one type at one level: a write path per name and the value already converted to
    /// its property's type. Applying it runs each path's compiled write, with its walk and outrank checks.
    /// </summary>
    private sealed class PreparedProps
    {
        public static readonly PreparedProps None = new() { Paths = [], Values = [] };

        private ScriptPropertyPath[] Paths { get; init; }

        private object[] Values { get; init; }

        private AccessLevel Level { get; init; }

        /// <summary>Why the props string cannot be applied; null when it can.</summary>
        public string Error { get; private init; }

        public static PreparedProps Build(Type type, string props, AccessLevel level)
        {
            if (!TrySplit(props, out var parts, out var paths, out var error))
            {
                return new PreparedProps { Error = error };
            }

            var values = new object[paths.Length];
            for (var i = 0; i < paths.Length; i++)
            {
                var leafType = paths[i].ResolveLeafType(type, level, out error);
                if (leafType == null)
                {
                    return new PreparedProps { Error = $"props: {error}" };
                }

                if (!ScriptConvert.TryConvert(ScriptValue.From(parts[i * 2 + 1]), leafType, out values[i], out error))
                {
                    return new PreparedProps { Error = $"props '{parts[i * 2]}' on {type.Name}: {error}" };
                }
            }

            return new PreparedProps { Paths = paths, Values = values, Level = level };
        }

        /// <summary>Sets every property on <paramref name="item" />; the error, or null when all were set.</summary>
        public string Apply(Item item)
        {
            for (var i = 0; i < Paths.Length; i++)
            {
                try
                {
                    Paths[i].WriteConverted(item, Values[i], Level);
                }
                catch (ScriptRuntimeError e)
                {
                    return $"props: {e.Reason}";
                }
            }

            return null;
        }
    }
}
