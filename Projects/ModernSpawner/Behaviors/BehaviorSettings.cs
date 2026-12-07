using System;
using System.Collections.Generic;
using System.Globalization;

namespace Server.Engines.ModernSpawner.Behaviors;

/// <summary>
/// A behaviour's settings: <c>Name Value</c> pairs separated by spaces, with values quoted when they hold
/// spaces (<c>waves 3 waveDelay 10 title "The Dread Lord"</c>). Names are case-insensitive. Settings are parsed
/// when a behaviour is attached or its settings are edited, never per tick.
/// </summary>
public readonly struct BehaviorSettings
{
    /// <summary>The longest settings text accepted.</summary>
    public const int MaxLength = 512;

    private readonly Dictionary<string, string> _values;

    private BehaviorSettings(Dictionary<string, string> values) => _values = values;

    /// <summary>How many pairs there are.</summary>
    public int Count => _values?.Count ?? 0;

    /// <summary>
    /// Parses <paramref name="text" />. Null or blank text gives no pairs. Text over <see cref="MaxLength" />,
    /// a name with no value, or a name given twice is an error.
    /// </summary>
    public static bool TryParse(string text, out BehaviorSettings settings, out string error)
    {
        settings = default;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = null;
            return true;
        }

        if (text.Length > MaxLength)
        {
            error = $"settings are longer than {MaxLength} characters";
            return false;
        }

        var tokens = CommandSystem.Split(text);
        if (tokens.Length % 2 != 0)
        {
            error = $"'{tokens[^1]}' has no value";
            return false;
        }

        var values = new Dictionary<string, string>(tokens.Length / 2, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tokens.Length; i += 2)
        {
            if (!values.TryAdd(tokens[i], tokens[i + 1]))
            {
                error = $"'{tokens[i]}' is given more than once";
                return false;
            }
        }

        settings = new BehaviorSettings(values);
        error = null;
        return true;
    }

    public bool TryGetString(string name, out string value)
    {
        if (_values != null && name != null)
        {
            return _values.TryGetValue(name, out value);
        }

        value = null;
        return false;
    }

    /// <summary>Reads a decimal integer.</summary>
    public bool TryGetInt(string name, out int value)
    {
        if (TryGetString(name, out var text))
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        value = 0;
        return false;
    }

    /// <summary>Reads a non-negative number of seconds, whole or decimal.</summary>
    public bool TryGetSeconds(string name, out TimeSpan value)
    {
        if (TryGetString(name, out var text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && seconds is >= 0 and <= int.MaxValue)
        {
            value = TimeSpan.FromSeconds(seconds);
            return true;
        }

        value = TimeSpan.Zero;
        return false;
    }

    /// <summary>Reads a comma-separated list of serials, each <c>0x</c> hex or decimal.</summary>
    public bool TryGetSerials(string name, out Serial[] value)
    {
        value = null;
        if (!TryGetString(name, out var text))
        {
            return false;
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        var serials = new Serial[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!Serial.TryParse(parts[i], null, out serials[i]))
            {
                return false;
            }
        }

        value = serials;
        return true;
    }
}
