using System;
using System.Globalization;

namespace Server.Engines.ModernSpawner.Migration;

/// <summary>
/// Translates an XmlSpawner carried-item trigger test (<c>name[,type][,EQUIPPED][,objectives]</c> terms joined
/// with <c>&amp;</c>/<c>|</c>) into <c>carries(trigMob, "type", "name")</c> calls for a trigger's <c>when:</c>.
/// Names match exactly, as XmlSpawner's own name check does; a name of <c>*</c> matches any name. The type must
/// resolve to an <see cref="Item" /> type at import: <c>carries()</c> is always false for a type it cannot find, so an
/// unknown type would import a trigger that never fires.
/// </summary>
public static class XmlCarriedExpression
{
    /// <summary>
    /// Attempts to translate <paramref name="carriedTest" />. <paramref name="notCarried" /> (XmlSpawner's
    /// not-carried trigger name, which applies De Morgan) wraps the whole translation in <c>not (...)</c>.
    /// </summary>
    public static bool TryTranslate(string carriedTest, bool notCarried, out string expression, out string reason)
    {
        if (string.IsNullOrWhiteSpace(carriedTest))
        {
            expression = null;
            reason = "empty carried test";
            return false;
        }

        if (!TryTranslateConjunction(carriedTest, out var translated, out reason))
        {
            expression = null;
            return false;
        }

        expression = notCarried ? $"not ({translated})" : translated;
        return true;
    }

    // A&B|C nests right-recursively, A and (B or C), as XmlSpawner's own parse combines the first operator.
    private static bool TryTranslateConjunction(string test, out string expression, out string reason)
    {
        var split = test.AsSpan().IndexOfAny('&', '|');
        if (split < 0)
        {
            return TryTranslateTerm(test, out expression, out reason);
        }

        var op = test[split] == '&' ? "and" : "or";
        if (!TryTranslateTerm(test[..split], out var left, out reason) ||
            !TryTranslateConjunction(test[(split + 1)..], out var right, out reason))
        {
            expression = null;
            return false;
        }

        expression = $"({left} {op} {right})";
        return true;
    }

    private static bool TryTranslateTerm(string term, out string expression, out string reason)
    {
        expression = null;
        var parts = term.Split(',');
        var name = parts[0].Trim();

        if (name.Equals("ATTACHMENT", StringComparison.OrdinalIgnoreCase))
        {
            reason = "ATTACHMENT not translated";
            return false;
        }

        if (name.Length == 0)
        {
            reason = "empty item name not translated";
            return false;
        }

        var type = "Item";
        for (var i = 1; i < parts.Length; i++)
        {
            var part = parts[i].Trim();
            if (part.Equals("EQUIPPED", StringComparison.OrdinalIgnoreCase))
            {
                reason = "EQUIPPED not translated";
                return false;
            }

            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                reason = "quest objective numbers not translated";
                return false;
            }

            if (i == 1 && part.Length > 0)
            {
                type = part;
            }
        }

        var itemType = AssemblyHandler.FindTypeByName(type);
        if (itemType == null || !typeof(Item).IsAssignableFrom(itemType))
        {
            reason = $"unknown item type {type}";
            return false;
        }

        reason = null;
        expression = name == "*"
            ? $"carries(trigMob, {Quote(type)})"
            : $"carries(trigMob, {Quote(type)}, {Quote(name)})";
        return true;
    }

    private static string Quote(string value) =>
        $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
}
