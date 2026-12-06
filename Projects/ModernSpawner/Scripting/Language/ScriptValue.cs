using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>The kind of a <see cref="ScriptValue" />.</summary>
public enum ScriptValueKind : byte
{
    Nil,
    Boolean,
    Number,
    String,
    Entity,
    Other
}

/// <summary>
/// A script runtime value. Numbers and booleans live in <see cref="Number" /> so they never box; strings,
/// entities and every other CLR value (TimeSpan, Point3D, enums, ...) live in <see cref="Object" />.
/// </summary>
public readonly struct ScriptValue
{
    public ScriptValueKind Kind { get; }

    /// <summary>The number, or 1/0 for a boolean. Zero for every other kind.</summary>
    public double Number { get; }

    /// <summary>The string, entity or other CLR value. Null for nil, numbers and booleans.</summary>
    public object Object { get; }

    private ScriptValue(ScriptValueKind kind, double number, object obj)
    {
        Kind = kind;
        Number = number;
        Object = obj;
    }

    public static ScriptValue Nil => default;

    public static ScriptValue True { get; } = new(ScriptValueKind.Boolean, 1, null);

    public static ScriptValue False { get; } = new(ScriptValueKind.Boolean, 0, null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ScriptValue From(bool value) => value ? True : False;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ScriptValue From(double value) => new(ScriptValueKind.Number, value, null);

    /// <summary>A string value; a null string is nil.</summary>
    public static ScriptValue From(string value) =>
        value == null ? Nil : new ScriptValue(ScriptValueKind.String, 0, value);

    /// <summary>
    /// Classifies a CLR value: null is nil, CLR numerics are numbers, <see cref="IEntity" /> is an entity,
    /// and anything else is carried as <see cref="ScriptValueKind.Other" />.
    /// </summary>
    public static ScriptValue FromObject(object value) =>
        value switch
        {
            null           => Nil,
            bool b         => From(b),
            double d       => From(d),
            int i          => From(i),
            long l         => From(l),
            float f        => From(f),
            short s        => From(s),
            byte b         => From(b),
            uint u         => From(u),
            ulong u        => From(u),
            ushort u       => From(u),
            sbyte s        => From(s),
            decimal m      => From((double)m),
            string s       => new ScriptValue(ScriptValueKind.String, 0, s),
            IEntity e      => new ScriptValue(ScriptValueKind.Entity, 0, e),
            _              => new ScriptValue(ScriptValueKind.Other, 0, value)
        };

    public bool IsNil => Kind == ScriptValueKind.Nil;

    /// <summary>Lua truthiness: only nil and false are false.</summary>
    public bool IsTruthy => Kind switch
    {
        ScriptValueKind.Nil     => false,
        ScriptValueKind.Boolean => Number != 0,
        _                       => true
    };

    /// <summary>The Lua-style type name, for error messages.</summary>
    public string TypeName => KindName(Kind);

    public static string KindName(ScriptValueKind kind) =>
        kind switch
        {
            ScriptValueKind.Nil     => "nil",
            ScriptValueKind.Boolean => "boolean",
            ScriptValueKind.Number  => "number",
            ScriptValueKind.String  => "string",
            ScriptValueKind.Entity  => "entity",
            _                       => "value"
        };

    /// <summary>
    /// Lua <c>==</c>: never fails. Values of different kinds are unequal, entities compare by reference,
    /// strings ordinally, and other CLR values by <see cref="object.Equals(object, object)" />.
    /// </summary>
    public static bool RawEquals(in ScriptValue left, in ScriptValue right)
    {
        if (left.Kind != right.Kind)
        {
            return false;
        }

        return left.Kind switch
        {
            ScriptValueKind.Nil     => true,
            ScriptValueKind.Boolean => left.Number == right.Number,
            ScriptValueKind.Number  => left.Number == right.Number,
            ScriptValueKind.String  => string.Equals((string)left.Object, (string)right.Object, StringComparison.Ordinal),
            ScriptValueKind.Entity  => ReferenceEquals(left.Object, right.Object),
            _                       => Equals(left.Object, right.Object)
        };
    }

    /// <summary>
    /// Formats a number the way Lua's <c>tostring</c> does: integral values print without a decimal part,
    /// others with up to 14 significant digits.
    /// </summary>
    public static string FormatNumber(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "inf" : "-inf";
        }

        if (value == Math.Floor(value) && Math.Abs(value) < 1e15)
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("G14", CultureInfo.InvariantCulture);
    }

    /// <summary>The value as a boxed CLR object: null for nil, bool, double, or the carried object.</summary>
    public object ToObject() =>
        Kind switch
        {
            ScriptValueKind.Nil     => null,
            ScriptValueKind.Boolean => Number != 0,
            ScriptValueKind.Number  => Number,
            _                       => Object
        };

    public override string ToString() =>
        Kind switch
        {
            ScriptValueKind.Nil     => "nil",
            ScriptValueKind.Boolean => Number != 0 ? "true" : "false",
            ScriptValueKind.Number  => FormatNumber(Number),
            _                       => Object.ToString()
        };
}
