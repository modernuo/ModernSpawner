using System;
using System.Globalization;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// Converts a script value to a property's CLR type for assignment, cell by cell as the table in spec §5.5
/// gives it. A pair the table rules out is a typed failure with a message, never an exception and never a
/// silent default. No number or string converts to an entity: entities come only from roots, properties and
/// actions.
/// </summary>
public static class ScriptConvert
{
    // 2^63 and 2^64, the exclusive upper bounds of long and ulong as doubles.
    private const double TwoPow63 = 9223372036854775808.0;
    private const double TwoPow64 = 18446744073709551616.0;

    /// <summary>
    /// Converts <paramref name="value" /> to <paramref name="target" />. On success <paramref name="result" />
    /// holds the converted value (null for a nil assigned to a reference type) and <paramref name="error" /> is
    /// null; on failure <paramref name="error" /> says why.
    /// </summary>
    public static bool TryConvert(in ScriptValue value, Type target, out object result, out string error)
    {
        result = null;
        error = null;

        // A value already of the target type (a TimeSpan, Point3D, enum or Map read from a property) passes.
        if (value.Kind == ScriptValueKind.Other && target.IsInstanceOfType(value.Object))
        {
            result = value.Object;
            return true;
        }

        var ok = target switch
        {
            _ when target == typeof(string)             => ToText(value, out result),
            _ when target == typeof(bool)               => ToBoolean(value, out result),
            _ when target.IsEnum                        => ToEnum(value, target, out result),
            _ when IsNumericType(target)                => ToNumeric(value, target, out result),
            _ when target == typeof(TimeSpan)           => ToTimeSpan(value, out result),
            _ when target == typeof(Point3D)            => ToPoint3D(value, out result),
            _ when target == typeof(Map)                => ToMap(value, out result),
            _ when target == typeof(Serial)             => ToSerial(value, out result),
            _ when typeof(IEntity).IsAssignableFrom(target) => ToEntity(value, target, out result),
            _                                           => false
        };

        if (!ok)
        {
            result = null;
            error = Describe(value, target);
        }

        return ok;
    }

    private static bool ToText(in ScriptValue value, out object result)
    {
        result = value.Kind switch
        {
            ScriptValueKind.Number  => ScriptValue.FormatNumber(value.Number),
            ScriptValueKind.Boolean => value.Number != 0 ? "true" : "false",
            ScriptValueKind.String  => value.Object,
            _                       => null
        };

        return result != null || value.IsNil;
    }

    private static bool ToBoolean(in ScriptValue value, out object result)
    {
        result = null;
        switch (value.Kind)
        {
            case ScriptValueKind.Number:
            case ScriptValueKind.Boolean:
                {
                    result = value.Number != 0;
                    return true;
                }
            case ScriptValueKind.String:
                {
                    var text = ((string)value.Object).Trim();
                    if (text.Equals("true", StringComparison.OrdinalIgnoreCase))
                    {
                        result = true;
                        return true;
                    }

                    if (text.Equals("false", StringComparison.OrdinalIgnoreCase))
                    {
                        result = false;
                        return true;
                    }

                    return false;
                }
            default:
                {
                    return false;
                }
        }
    }

    private static bool ToNumeric(in ScriptValue value, Type target, out object result)
    {
        result = null;
        switch (value.Kind)
        {
            case ScriptValueKind.Number:
            case ScriptValueKind.Boolean:
                {
                    return TryNumberTo(value.Number, target, out result);
                }
            case ScriptValueKind.String:
                {
                    return TryParseNumber((string)value.Object, out var number) && TryNumberTo(number, target, out result);
                }
            default:
                {
                    return false;
                }
        }
    }

    private static bool ToEnum(in ScriptValue value, Type target, out object result)
    {
        result = null;
        switch (value.Kind)
        {
            case ScriptValueKind.Number:
                {
                    return TryEnumFromNumber(value.Number, target, out result);
                }
            case ScriptValueKind.String:
                {
                    var text = ((string)value.Object).Trim();
                    if (text.Length == 0)
                    {
                        return false;
                    }

                    if (TryParseNumber(text, out var number))
                    {
                        return TryEnumFromNumber(number, target, out result);
                    }

                    return Enum.TryParse(target, text, true, out result) && IsDefinedValue(target, result);
                }
            default:
                {
                    return false;
                }
        }
    }

    private static bool ToTimeSpan(in ScriptValue value, out object result)
    {
        result = null;
        switch (value.Kind)
        {
            case ScriptValueKind.Number:
                {
                    var seconds = value.Number;
                    if (double.IsNaN(seconds) || Math.Abs(seconds) > TimeSpan.MaxValue.TotalSeconds)
                    {
                        return false;
                    }

                    result = TimeSpan.FromSeconds(seconds);
                    return true;
                }
            case ScriptValueKind.String:
                {
                    if (!TimeSpan.TryParse((string)value.Object, CultureInfo.InvariantCulture, out var span))
                    {
                        return false;
                    }

                    result = span;
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    private static bool ToPoint3D(in ScriptValue value, out object result)
    {
        result = null;
        switch (value.Kind)
        {
            case ScriptValueKind.String:
                {
                    // Point3D.TryParse wants "(x, y, z)"; a bare "x,y,z" is accepted too.
                    var text = ((string)value.Object).Trim();
                    if (text.Length == 0 || text[0] != '(')
                    {
                        text = $"({text})";
                    }

                    if (!Point3D.TryParse(text, CultureInfo.InvariantCulture, out var point))
                    {
                        return false;
                    }

                    result = point;
                    return true;
                }
            case ScriptValueKind.Entity:
                {
                    result = ((IEntity)value.Object).Location;
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    private static bool ToMap(in ScriptValue value, out object result)
    {
        result = null;
        switch (value.Kind)
        {
            case ScriptValueKind.Nil:
                {
                    return true;
                }
            case ScriptValueKind.String:
                {
                    if (!Map.TryParse((string)value.Object, CultureInfo.InvariantCulture, out var map))
                    {
                        return false;
                    }

                    result = map;
                    return true;
                }
            case ScriptValueKind.Entity:
                {
                    result = ((IEntity)value.Object).Map;
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    private static bool ToSerial(in ScriptValue value, out object result)
    {
        result = null;
        double number;
        switch (value.Kind)
        {
            case ScriptValueKind.Number:
                {
                    number = value.Number;
                    break;
                }
            case ScriptValueKind.String:
                {
                    if (!TryParseNumber((string)value.Object, out number))
                    {
                        return false;
                    }

                    break;
                }
            case ScriptValueKind.Entity:
                {
                    result = ((IEntity)value.Object).Serial;
                    return true;
                }
            default:
                {
                    return false;
                }
        }

        if (!TryNumberTo(number, typeof(uint), out var raw))
        {
            return false;
        }

        result = (Serial)(uint)raw;
        return true;
    }

    private static bool ToEntity(in ScriptValue value, Type target, out object result)
    {
        result = null;
        if (value.IsNil)
        {
            return true;
        }

        if (value.Kind != ScriptValueKind.Entity || !target.IsInstanceOfType(value.Object))
        {
            return false;
        }

        result = value.Object;
        return true;
    }

    /// <summary>
    /// A number in a string: decimal (invariant culture) or <c>0x</c> hex, optionally negative.
    /// </summary>
    private static bool TryParseNumber(string text, out double number)
    {
        var span = text.AsSpan().Trim();
        var negative = false;
        if (span.StartsWith("-"))
        {
            negative = true;
            span = span[1..];
        }

        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(span[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
            {
                number = 0;
                return false;
            }

            number = negative ? -(double)hex : hex;
            return true;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>
    /// A range-checked conversion of a number to a CLR numeric type. Integral types need an integral number.
    /// </summary>
    private static bool TryNumberTo(double number, Type target, out object result)
    {
        var typeCode = Type.GetTypeCode(target);
        if (!NumberFits(number, typeCode))
        {
            result = null;
            return false;
        }

        result = typeCode switch
        {
            TypeCode.Double  => number,
            TypeCode.Single  => (float)number,
            TypeCode.Decimal => (decimal)number,
            TypeCode.SByte   => (sbyte)number,
            TypeCode.Byte    => (byte)number,
            TypeCode.Int16   => (short)number,
            TypeCode.UInt16  => (ushort)number,
            TypeCode.Int32   => (int)number,
            TypeCode.UInt32  => (uint)number,
            TypeCode.Int64   => (long)number,
            _                => (ulong)number
        };

        return true;
    }

    /// <summary>
    /// True when <paramref name="number" /> converts to the numeric type with <paramref name="typeCode" /> under
    /// spec §5.5: in range, and integral for an integral type. Does not allocate.
    /// </summary>
    internal static bool NumberFits(double number, TypeCode typeCode)
    {
        if (double.IsNaN(number))
        {
            return false;
        }

        switch (typeCode)
        {
            case TypeCode.Double:
                {
                    return true;
                }
            case TypeCode.Single:
                {
                    return !(Math.Abs(number) > float.MaxValue) || double.IsInfinity(number);
                }
            case TypeCode.Decimal:
                {
                    return !double.IsInfinity(number) && !(Math.Abs(number) >= 7.9e28);
                }
        }

        if (number != Math.Floor(number))
        {
            return false;
        }

        return typeCode switch
        {
            TypeCode.SByte  => number is >= sbyte.MinValue and <= sbyte.MaxValue,
            TypeCode.Byte   => number is >= byte.MinValue and <= byte.MaxValue,
            TypeCode.Int16  => number is >= short.MinValue and <= short.MaxValue,
            TypeCode.UInt16 => number is >= ushort.MinValue and <= ushort.MaxValue,
            TypeCode.Int32  => number is >= int.MinValue and <= int.MaxValue,
            TypeCode.UInt32 => number is >= uint.MinValue and <= uint.MaxValue,
            TypeCode.Int64  => number >= -TwoPow63 && number < TwoPow63,
            TypeCode.UInt64 => number >= 0 && number < TwoPow64,
            _               => false
        };
    }

    private static bool TryEnumFromNumber(double number, Type target, out object result)
    {
        result = null;
        var underlying = Enum.GetUnderlyingType(target);
        if (!TryNumberTo(number, underlying, out var raw))
        {
            return false;
        }

        result = Enum.ToObject(target, raw);
        return IsDefinedValue(target, result);
    }

    /// <summary>
    /// A named value of the enum, or for a <see cref="FlagsAttribute" /> enum a combination of named bits.
    /// </summary>
    private static bool IsDefinedValue(Type target, object value)
    {
        if (Enum.IsDefined(target, value))
        {
            return true;
        }

        if (!target.IsDefined(typeof(FlagsAttribute), false))
        {
            return false;
        }

        var bits = ToBits(value);
        ulong named = 0;
        foreach (var defined in Enum.GetValuesAsUnderlyingType(target))
        {
            named |= ToBits(defined);
        }

        return (bits & ~named) == 0;
    }

    private static ulong ToBits(object value) =>
        Type.GetTypeCode(value.GetType().IsEnum ? Enum.GetUnderlyingType(value.GetType()) : value.GetType()) switch
        {
            TypeCode.Int64  => unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture)),
            TypeCode.UInt64 => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
            _               => unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture))
        };

    private static bool IsNumericType(Type type) =>
        !type.IsEnum && Type.GetTypeCode(type) is TypeCode.SByte or TypeCode.Byte or TypeCode.Int16
            or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64
            or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;

    private static string Describe(in ScriptValue value, Type target)
    {
        var source = value.Kind switch
        {
            ScriptValueKind.Number => $"number {ScriptValue.FormatNumber(value.Number)}",
            ScriptValueKind.String => $"string \"{value.Object}\"",
            ScriptValueKind.Other  => value.Object.GetType().Name,
            _                      => value.TypeName
        };

        return $"cannot convert {source} to {target.Name}";
    }
}
