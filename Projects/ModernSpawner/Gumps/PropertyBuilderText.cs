using System;
using System.Collections.Generic;
using Server.Text;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// One row of the property builder: a fixed <c>Name Value</c> pair for the entry's <c>Properties</c>, or a random
/// range written as a line of the entry's OnSpawn script.
/// </summary>
internal readonly record struct PropertyRow(string Name, bool IsRandom, string Value, int Min, int Max);

/// <summary>
/// The text the property builder reads and writes. Fixed rows are ModernUO's <c>Name Value</c> pairs, the syntax
/// <c>BaseSpawner.Spawn</c> reads through <see cref="CommandSystem.Split" />. Random rows are OnSpawn lines of the
/// exact form <c>target.Name = random(min, max)</c>; the builder owns those lines and leaves every other line of
/// the script alone.
/// </summary>
internal static class PropertyBuilderText
{
    private const string RangeRoot = "target";
    private const string RangeFunction = "random";

    /// <summary>
    /// The rows held by an entry: fixed rows from <paramref name="properties" /> in pair order (an odd trailing
    /// name gets an empty value), then one random row per range line of <paramref name="spawnScript" />.
    /// </summary>
    public static List<PropertyRow> Parse(string properties, string spawnScript)
    {
        var rows = new List<PropertyRow>();

        if (!string.IsNullOrWhiteSpace(properties))
        {
            var args = CommandSystem.Split(properties.Trim());
            for (var i = 0; i < args.Length; i += 2)
            {
                rows.Add(new PropertyRow(args[i], false, i + 1 < args.Length ? args[i + 1] : "", 0, 0));
            }
        }

        if (spawnScript != null)
        {
            var rest = spawnScript.AsSpan();
            while (NextLine(ref rest, out var line))
            {
                if (TryParseRangeLine(line, out var name, out var min, out var max))
                {
                    rows.Add(new PropertyRow(name, true, null, min, max));
                }
            }
        }

        return rows;
    }

    /// <summary>
    /// Whether <paramref name="line" /> is a builder line, <c>target.Name = random(min, max)</c>, with any spacing
    /// between its tokens and nothing else on the line.
    /// </summary>
    public static bool TryParseRangeLine(ReadOnlySpan<char> line, out string name, out int min, out int max)
    {
        name = null;
        min = 0;
        max = 0;

        var rest = line.Trim();
        if (!rest.StartsWith(RangeRoot, StringComparison.Ordinal))
        {
            return false;
        }

        rest = rest[RangeRoot.Length..].TrimStart();
        if (!Expect(ref rest, '.'))
        {
            return false;
        }

        var nameLength = IdentifierLength(rest);
        if (nameLength == 0)
        {
            return false;
        }

        var nameSpan = rest[..nameLength];
        rest = rest[nameLength..].TrimStart();

        if (!Expect(ref rest, '=') || rest.Length > 0 && rest[0] == '=')
        {
            return false;
        }

        rest = rest.TrimStart();
        if (!rest.StartsWith(RangeFunction, StringComparison.Ordinal))
        {
            return false;
        }

        rest = rest[RangeFunction.Length..].TrimStart();
        if (!Expect(ref rest, '(') || !TryReadInt(ref rest, out min) || !Expect(ref rest, ',') ||
            !TryReadInt(ref rest, out max) || !Expect(ref rest, ')') || !rest.IsEmpty)
        {
            return false;
        }

        name = nameSpan.ToString();
        return true;
    }

    /// <summary>
    /// The fixed rows with a name as <c>Name Value</c> pairs, a value that is empty or holds a space in quotes;
    /// null when there are none.
    /// </summary>
    public static string FormatProperties(List<PropertyRow> rows)
    {
        using var sb = ValueStringBuilder.Create();
        foreach (var row in rows)
        {
            if (row.IsRandom || string.IsNullOrEmpty(row.Name))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(row.Name);
            sb.Append(' ');

            var value = row.Value ?? "";
            if (value.Length == 0 || value.AsSpan().Contains(' '))
            {
                sb.Append('"');
                sb.Append(value);
                sb.Append('"');
            }
            else
            {
                sb.Append(value);
            }
        }

        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>
    /// The OnSpawn script with the builder's lines replaced: one range line per random row first, so hand-written
    /// lines that read those properties see the rolled values, then every other line of
    /// <paramref name="spawnScript" /> in order. Trailing blank lines are dropped; null when nothing is left.
    /// </summary>
    public static string MergeSpawnScript(string spawnScript, List<PropertyRow> rows)
    {
        using var sb = ValueStringBuilder.Create();
        foreach (var row in rows)
        {
            if (!row.IsRandom || string.IsNullOrEmpty(row.Name))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append($"{RangeRoot}.{row.Name} = {RangeFunction}({row.Min}, {row.Max})");
        }

        // Blank lines are held back until a non-blank line follows, so trailing ones are dropped.
        var pendingBlank = 0;
        var rest = spawnScript.AsSpan();
        while (spawnScript != null && NextLine(ref rest, out var line))
        {
            if (TryParseRangeLine(line, out _, out _, out _))
            {
                continue;
            }

            if (line.IsWhiteSpace())
            {
                pendingBlank++;
                continue;
            }

            for (var i = 0; i < pendingBlank; i++)
            {
                sb.Append('\n');
            }

            pendingBlank = 0;
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(line);
        }

        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>
    /// Whether applying <paramref name="rows" /> would change the builder lines of <paramref name="spawnScript" />:
    /// false when its range lines already are the named random rows, in order. An unchanged script is left as it
    /// is, so applying fixed rows never needs script access or rewrites hand-written formatting.
    /// </summary>
    public static bool ChangesSpawnScript(string spawnScript, List<PropertyRow> rows)
    {
        var index = 0;
        var rest = spawnScript.AsSpan();
        while (NextLine(ref rest, out var line))
        {
            if (!TryParseRangeLine(line, out var name, out var min, out var max))
            {
                continue;
            }

            if (!NextRandomRow(rows, ref index, out var row) || row.Name != name || row.Min != min || row.Max != max)
            {
                return true;
            }
        }

        return NextRandomRow(rows, ref index, out _);
    }

    // The next random row with a name at or after index, moving index past it.
    private static bool NextRandomRow(List<PropertyRow> rows, ref int index, out PropertyRow row)
    {
        while (index < rows.Count)
        {
            row = rows[index++];
            if (row.IsRandom && !string.IsNullOrEmpty(row.Name))
            {
                return true;
            }
        }

        row = default;
        return false;
    }

    /// <summary>
    /// Whether every named row can be written and read back: an identifier name, no two names equal ignoring case
    /// (as <c>BaseSpawner</c> matches them), a non-empty fixed value <see cref="CommandSystem.Split" /> can quote, and a
    /// random range whose minimum is not above its maximum. Rows without a name are skipped, as on write.
    /// </summary>
    public static bool TryValidate(List<PropertyRow> rows, out string error)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (string.IsNullOrEmpty(row.Name))
            {
                continue;
            }

            if (IdentifierLength(row.Name) != row.Name.Length)
            {
                error = $"Row {i + 1}: '{row.Name}' is not a property name.";
                return false;
            }

            for (var j = 0; j < i; j++)
            {
                if (row.Name.InsensitiveEquals(rows[j].Name))
                {
                    error = $"Row {i + 1}: {row.Name} is already set by row {j + 1}.";
                    return false;
                }
            }

            if (row.IsRandom)
            {
                if (row.Min > row.Max)
                {
                    error = $"Row {i + 1}: the minimum {row.Min} is above the maximum {row.Max}.";
                    return false;
                }
            }
            else if (string.IsNullOrEmpty(row.Value))
            {
                // BaseSpawner drops an odd trailing name, but would apply Name "" as a pair and fail the entry.
                error = $"Row {i + 1}: {row.Name} has no value.";
                return false;
            }
            else if (row.Value.AsSpan().Contains('"') || row.Value[^1] == '\\')
            {
                error = $"Row {i + 1}: a value cannot contain a quote or end with a backslash.";
                return false;
            }
        }

        error = null;
        return true;
    }

    // A line without its line break, CRLF read as LF; false once the text is used up.
    private static bool NextLine(ref ReadOnlySpan<char> rest, out ReadOnlySpan<char> line)
    {
        if (rest.IsEmpty)
        {
            line = default;
            return false;
        }

        var end = rest.IndexOf('\n');
        if (end < 0)
        {
            line = rest;
            rest = default;
        }
        else
        {
            line = rest[..end];
            rest = rest[(end + 1)..];
        }

        if (line.Length > 0 && line[^1] == '\r')
        {
            line = line[..^1];
        }

        return true;
    }

    private static bool Expect(ref ReadOnlySpan<char> rest, char c)
    {
        if (rest.IsEmpty || rest[0] != c)
        {
            return false;
        }

        rest = rest[1..].TrimStart();
        return true;
    }

    private static bool TryReadInt(ref ReadOnlySpan<char> rest, out int value)
    {
        var length = rest.Length > 0 && rest[0] == '-' ? 1 : 0;
        while (length < rest.Length && char.IsAsciiDigit(rest[length]))
        {
            length++;
        }

        if (!int.TryParse(rest[..length], out value))
        {
            return false;
        }

        rest = rest[length..].TrimStart();
        return true;
    }

    // The length of the identifier at the start of the text, [A-Za-z_][A-Za-z0-9_]*; 0 when there is none.
    private static int IdentifierLength(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || !(char.IsAsciiLetter(text[0]) || text[0] == '_'))
        {
            return 0;
        }

        var length = 1;
        while (length < text.Length && (char.IsAsciiLetterOrDigit(text[length]) || text[length] == '_'))
        {
            length++;
        }

        return length;
    }
}
