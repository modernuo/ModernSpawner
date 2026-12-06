using System;
using System.Collections.Generic;

namespace Server.Engines.ModernSpawner.Migration;

/// <summary>A <c>#NAME,arg,...;</c> prefix peeled off the front of an XmlSpawner spawn string.</summary>
public readonly record struct XmlSpawnPrefix(string Name, string[] Args, string Raw);

/// <summary>
/// One <c>Name[,nameArgs]/value</c> or <c>Name[,nameArgs]/&lt;group&gt;</c> pair of a spawn string.
/// <see cref="Value" /> is null for a group or a value-less keyword; <see cref="Group" /> is null for a value.
/// </summary>
public sealed record XmlModifier(string Name, string[] NameArgs, string Value, string Group, string Raw);

/// <summary>An item description: <c>Type[,ctorArgs][/Prop/Value...]</c>, optionally wrapped in <c>&lt;&gt;</c>.</summary>
public sealed record XmlItemSpec(string TypeName, string[] CtorArgs, XmlModifier[] Modifiers);

/// <summary>A parsed XmlSpawner spawn string. <see cref="Segments" /> are the raw top-level <c>/</c> parts after the head.</summary>
public sealed record XmlSpawnString(
    string Raw, XmlSpawnPrefix[] Prefixes, bool NoSurface,
    string TypeName, string[] HeadArgs, string[] Segments
);

/// <summary>
/// Parses the XmlSpawner2 spawn-string grammar. Splitting happens only at top level: <c>&lt;...&gt;</c> nests,
/// <c>[...]</c> and <c>{...}</c> end at their first closer, and a segment starting with <c>@</c> is a literal
/// that consumes the rest of the string. A missing closing <c>&gt;</c> is tolerated.
/// </summary>
public static class XmlSpawnParser
{
    private static readonly HashSet<string> _valuelessModifiers =
    [
        "DELETE", "KILL", "SOUND", "EFFECT", "MEFFECT", "BOLTEFFECT", "PEFFECT", "MUSIC",
        "POISON", "DAMAGE", "ANIMATE", "OFFSET", "UNEQUIP"
    ];

    private static readonly HashSet<string> _valuedModifiers =
    [
        "ADD", "EQUIP", "ATTACH", "MSG", "*MSG", "BCAST", "ASCIIMSG", "SENDASCIIMSG", "SAY", "SPEECH", "GIVE", "TAKE"
    ];

    public static bool TryParse(string raw, out XmlSpawnString parsed, out string error)
    {
        parsed = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "spawn string is empty";
            return false;
        }

        var text = raw.Trim();
        var prefixes = new List<XmlSpawnPrefix>();

        while (text.Length > 0 && text[0] == '#')
        {
            var end = FindPrefixEnd(text);
            var prefixText = end < 0 ? text : text[..end];
            prefixes.Add(ParsePrefix(prefixText));
            text = end < 0 ? "" : text[(end + 1)..].TrimStart();
        }

        var noSurface = false;
        if (text.Length > 0 && text[0] == '*')
        {
            noSurface = true;
            text = text[1..];
        }

        var parts = SplitTopLevel(text, '/', true);
        var head = SplitTopLevel(parts[0], ',', false);
        var typeName = head[0].Trim();

        if (typeName.Length == 0)
        {
            error = "spawn string has no type name";
            return false;
        }

        var headArgs = head.GetRange(1, head.Count - 1).ToArray();
        var segments = parts.GetRange(1, parts.Count - 1).ToArray();

        // Keyword heads (GIVE, SETONTRIGMOB, ...) are all uppercase and own their segments' meaning; the
        // translator parses their chains itself. Only a type name has Prop/Value pairs we can check here.
        if (!IsKeywordHead(typeName) && !TryParseModifiers(segments, 0, out _, out error))
        {
            return false;
        }

        parsed = new XmlSpawnString(raw, prefixes.ToArray(), noSurface, typeName, headArgs, segments);
        return true;
    }

    public static bool TryParseModifiers(string[] segments, int start, out XmlModifier[] modifiers, out string error)
    {
        modifiers = null;
        error = null;

        var result = new List<XmlModifier>();
        var i = start;

        while (i < segments.Length)
        {
            var segment = segments[i++];
            var nameParts = SplitTopLevel(segment, ',', false);
            var name = nameParts[0].Trim();

            if (name.Length == 0)
            {
                // XmlSpawner2 writes a '/' after the last modifier, so one empty trailing segment is not an error.
                if (i == segments.Length)
                {
                    break;
                }

                error = "empty modifier name";
                return false;
            }

            var nameArgs = nameParts.GetRange(1, nameParts.Count - 1).ToArray();

            if (_valuelessModifiers.Contains(name))
            {
                result.Add(new XmlModifier(name, nameArgs, null, null, segment));
                continue;
            }

            var isKeyword = _valuedModifiers.Contains(name);

            if (i >= segments.Length)
            {
                error = isKeyword ? $"modifier {name} has no value" : $"property {name} has no value";
                return false;
            }

            var valueSegment = segments[i++];
            string value = null;
            string group = null;

            if (valueSegment.StartsWith('<', StringComparison.Ordinal))
            {
                var inner = valueSegment[1..];
                group = inner.EndsWith('>', StringComparison.Ordinal) ? inner[..^1] : inner;
            }
            else if (valueSegment.StartsWith('@', StringComparison.Ordinal))
            {
                value = valueSegment[1..];
            }
            else
            {
                value = valueSegment;
            }

            result.Add(new XmlModifier(name, nameArgs, value, group, $"{segment}/{valueSegment}"));
        }

        modifiers = result.ToArray();
        return true;
    }

    public static bool TryParseItem(string text, out XmlItemSpec item, out string error)
    {
        item = null;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "item description is empty";
            return false;
        }

        text = text.Trim();

        if (text[0] == '<')
        {
            text = text[1..];
            if (text.EndsWith('>', StringComparison.Ordinal))
            {
                text = text[..^1];
            }
        }

        var parts = SplitTopLevel(text, '/', true);
        var head = SplitTopLevel(parts[0], ',', false);
        var typeName = head[0].Trim();

        if (typeName.Length == 0)
        {
            error = "item description has no type name";
            return false;
        }

        if (!TryParseModifiers(parts.GetRange(1, parts.Count - 1).ToArray(), 0, out var modifiers, out error))
        {
            return false;
        }

        item = new XmlItemSpec(typeName, head.GetRange(1, head.Count - 1).ToArray(), modifiers);
        return true;
    }

    private static bool IsKeywordHead(string typeName)
    {
        if (typeName.Length < 2)
        {
            return false;
        }

        foreach (var c in typeName)
        {
            if (!char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    // Prefix text is scanned with only {...} awareness: a '<' there is a comparison in a #CONDITION test,
    // not a group opener.
    private static int FindPrefixEnd(string text)
    {
        var inBrace = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inBrace)
            {
                inBrace = c != '}';
            }
            else if (c == '{')
            {
                inBrace = true;
            }
            else if (c == ';')
            {
                return i;
            }
        }

        return -1;
    }

    private static XmlSpawnPrefix ParsePrefix(string prefixText)
    {
        var comma = prefixText.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return new XmlSpawnPrefix(prefixText.Trim(), [], prefixText);
        }

        var name = prefixText[..comma].Trim();
        var rest = prefixText[(comma + 1)..];

        if (name.Equals("#CONDITION", StringComparison.Ordinal))
        {
            return new XmlSpawnPrefix(name, [rest], prefixText);
        }

        var args = new List<string>();
        var inBrace = false;
        var from = 0;
        for (var i = 0; i < rest.Length; i++)
        {
            var c = rest[i];
            if (inBrace)
            {
                inBrace = c != '}';
            }
            else if (c == '{')
            {
                inBrace = true;
            }
            else if (c == ',')
            {
                args.Add(rest[from..i]);
                from = i + 1;
            }
        }

        args.Add(rest[from..]);
        return new XmlSpawnPrefix(name, args.ToArray(), prefixText);
    }

    /// <summary>
    /// Splits <paramref name="text" /> at <paramref name="separator" /> characters outside any bracket group. A
    /// stack of expected closers tracks nesting: <c>&lt;</c> nests, while <c>[</c> and <c>{</c> ignore everything
    /// up to their first closer. With <paramref name="literalAt" />, a segment starting with <c>@</c> takes the
    /// rest of the string unsplit.
    /// </summary>
    private static List<string> SplitTopLevel(string text, char separator, bool literalAt)
    {
        var parts = new List<string>();
        var closers = new Stack<char>();
        var from = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (closers.Count > 0)
            {
                var expected = closers.Peek();
                if (c == expected)
                {
                    closers.Pop();
                }
                else if (expected == '>')
                {
                    PushOpener(closers, c);
                }

                continue;
            }

            if (c == separator)
            {
                parts.Add(text[from..i]);
                from = i + 1;

                if (literalAt && from < text.Length && text[from] == '@')
                {
                    break;
                }
            }
            else
            {
                PushOpener(closers, c);
            }
        }

        parts.Add(text[from..]);
        return parts;
    }

    private static void PushOpener(Stack<char> closers, char c)
    {
        switch (c)
        {
            case '<':
                {
                    closers.Push('>');
                    break;
                }
            case '[':
                {
                    closers.Push(']');
                    break;
                }
            case '{':
                {
                    closers.Push('}');
                    break;
                }
        }
    }
}
