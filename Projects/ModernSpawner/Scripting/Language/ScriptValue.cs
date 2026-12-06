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
    /// and anything else is carried as <see cref="ScriptValueKind.Other" />. A deleted entity is nil, so
    /// <c>trigMob and trigMob.Karma &lt; 0</c> guards a deleted mobile as it guards a missing one.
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
            IEntity e      => e.Deleted ? Nil : new ScriptValue(ScriptValueKind.Entity, 0, e),
            _              => new ScriptValue(ScriptValueKind.Other, 0, value)
        };

    public bool IsNil => Kind == ScriptValueKind.Nil;

    /// <summary>
    /// This value as it reads now: an entity deleted since the value was taken reads as nil (spec §5.2).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ScriptValue Current() => Kind == ScriptValueKind.Entity && ((IEntity)Object).Deleted ? Nil : this;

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

    /// <summary>True when this is an enum value (carried as <see cref="ScriptValueKind.Other" />).</summary>
    public bool IsEnum => Kind == ScriptValueKind.Other && Object is Enum;

    /// <summary>
    /// Lua <c>==</c>: never fails. Values of different kinds are unequal, entities compare by reference,
    /// strings ordinally, and other CLR values by <see cref="object.Equals(object, object)" />. Enums are
    /// the exception: an enum equals a number with its underlying value, a string naming it
    /// (case-insensitive), or an enum of the same type with the same value.
    /// </summary>
    public static bool RawEquals(in ScriptValue left, in ScriptValue right)
    {
        if (left.IsEnum)
        {
            return EnumEquals((Enum)left.Object, right);
        }

        if (right.IsEnum)
        {
            return EnumEquals((Enum)right.Object, left);
        }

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

    private static bool EnumEquals(Enum value, in ScriptValue other)
    {
        return other.Kind switch
        {
            ScriptValueKind.Number => EnumToNumber(value) == other.Number,
            ScriptValueKind.String => string.Equals(EnumName(value), (string)other.Object, StringComparison.OrdinalIgnoreCase),
            ScriptValueKind.Other  => other.Object is Enum e && e.GetType() == value.GetType() &&
                                      EnumToNumber(value) == EnumToNumber(e),
            _                      => false
        };
    }

    /// <summary>
    /// The operands of an ordering comparison as numbers, when both are numbers or enums and any enums
    /// share a type. False for every other pairing, which the caller reports as a runtime error.
    /// </summary>
    public static bool TryGetOrderingNumbers(in ScriptValue left, in ScriptValue right, out double l, out double r)
    {
        l = 0;
        r = 0;

        if (left.IsEnum && right.IsEnum && left.Object.GetType() != right.Object.GetType())
        {
            return false;
        }

        return TryGetOrderingNumber(left, out l) && TryGetOrderingNumber(right, out r);
    }

    private static bool TryGetOrderingNumber(in ScriptValue value, out double number)
    {
        if (value.Kind == ScriptValueKind.Number)
        {
            number = value.Number;
            return true;
        }

        if (value.IsEnum)
        {
            number = EnumToNumber((Enum)value.Object);
            return true;
        }

        number = 0;
        return false;
    }

    /// <summary>
    /// An enum's name, or its formatted value when it has no single name (a flags combination).
    /// </summary>
    public static string EnumName(Enum value) => Enum.GetName(value.GetType(), value) ?? value.ToString();

    /// <summary>
    /// An enum's underlying integral value, read straight out of the box without allocating.
    /// </summary>
    public static double EnumToNumber(Enum value)
    {
        ref var data = ref Unsafe.As<RawData>(value).Data;
        return Type.GetTypeCode(value.GetType()) switch
        {
            TypeCode.SByte  => Unsafe.As<byte, sbyte>(ref data),
            TypeCode.Byte   => data,
            TypeCode.Int16  => Unsafe.As<byte, short>(ref data),
            TypeCode.UInt16 => Unsafe.As<byte, ushort>(ref data),
            TypeCode.Int32  => Unsafe.As<byte, int>(ref data),
            TypeCode.UInt32 => Unsafe.As<byte, uint>(ref data),
            TypeCode.Int64  => Unsafe.As<byte, long>(ref data),
            TypeCode.UInt64 => Unsafe.As<byte, ulong>(ref data),
            _               => Convert.ToDouble(value, CultureInfo.InvariantCulture)
        };
    }

    /// <summary>Overlays a boxed value so its payload can be read by reference.</summary>
    private sealed class RawData
    {
        public byte Data;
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
