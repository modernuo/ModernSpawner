using System;
using System.Globalization;

namespace Server.Engines.ModernSpawner.Migration;

/// <summary>
/// Translates the XmlSpawner property-test grammar (<c>dev-docs/xmlspawner-migration.md</c> §5:
/// <c>prop op value</c>, <c>~</c> for negation, <c>&amp;</c>/<c>|</c> for conjunction/disjunction) into a
/// Tier-1 condition: a trigger's <c>when:</c> (<see cref="Scripting.Language.ScriptKind.TriggerWhen" />, tested
/// against the triggering mobile) or an entry's <c>#CONDITION</c>
/// (<see cref="Scripting.Language.ScriptKind.EntryCondition" />, tested against the spawner). Used by
/// <see cref="Serialization.XmlSpawnerImporter" /> and <see cref="XmlSpawnTranslator" />.
/// </summary>
/// <remarks>
/// Only the subset needed to carry a simple property test survives: the property side of <c>prop op
/// value</c> accepts a bare property name, which reads the given root (<c>trigMob</c> or <c>spawner</c>), or
/// <c>TRIGMOB.Prop</c>, which always reads the triggering mobile (<c>trigMob.Prop</c>); the value side
/// additionally accepts number, hex, boolean and unquoted-string literals (XmlSpawner property tests are never
/// quoted). Not-equal is emitted as <c>~=</c>. Constructs the target grammar has no equivalent
/// for - <c>GETONTHIS</c>, <c>GETONMOB</c>, <c>PLAYERSINRANGE</c>, <c>RND</c>, anything else with a comma -
/// are reported as unsupported rather than guessed at, per the migration requirements ("if a given property
/// test cannot be represented, emit the trigger without <c>when:</c> and add a report line").
/// </remarks>
public static class XmlSpawnerPropertyExpression
{
    /// <summary>
    /// Attempts to translate <paramref name="propertyTest" /> into a <c>when:</c> expression on the triggering
    /// mobile.
    /// </summary>
    /// <param name="propertyTest">The raw XmlSpawner property-test string (e.g. <c>PlayerPropertyName</c>).</param>
    /// <param name="expression">Receives the translated expression on success.</param>
    /// <param name="reason">Receives a human-readable reason on failure.</param>
    /// <returns>True when the whole test string was translated.</returns>
    public static bool TryTranslate(string propertyTest, out string expression, out string reason) =>
        TryTranslate(propertyTest, "trigMob", out expression, out reason);

    /// <summary>
    /// Attempts to translate <paramref name="propertyTest" />, reading bare properties through
    /// <paramref name="root" /> (<c>"trigMob"</c> or <c>"spawner"</c>). <c>TRIGMOB.X</c> always reads
    /// <c>trigMob.X</c>.
    /// </summary>
    public static bool TryTranslate(string propertyTest, string root, out string expression, out string reason)
    {
        if (string.IsNullOrWhiteSpace(propertyTest))
        {
            expression = null;
            reason = "empty property test";
            return false;
        }

        return TryTranslateConjunction(propertyTest.Trim(), root, out expression, out reason);
    }

    // A & B | C nests right-recursively - A & (B | C) - matching BaseXmlSpawner.CheckPropertyString's own
    // parse, which combines the first operator it finds with the recursively-translated remainder.
    private static bool TryTranslateConjunction(string test, string root, out string expression, out string reason)
    {
        var splitIndex = -1;
        var isAnd = false;

        for (var i = 0; i < test.Length; i++)
        {
            if (test[i] is '&' or '|')
            {
                splitIndex = i;
                isAnd = test[i] == '&';
                break;
            }
        }

        if (splitIndex < 0)
        {
            return TryTranslateSingle(test, root, out expression, out reason);
        }

        if (!TryTranslateSingle(test[..splitIndex], root, out var left, out reason))
        {
            expression = null;
            return false;
        }

        if (!TryTranslateConjunction(test[(splitIndex + 1)..], root, out var right, out reason))
        {
            expression = null;
            return false;
        }

        expression = $"({left} {(isAnd ? "and" : "or")} {right})";
        return true;
    }

    private static bool TryTranslateSingle(string test, string root, out string expression, out string reason)
    {
        test = test.Trim();

        var negate = false;
        if (test.StartsWith('~', StringComparison.Ordinal))
        {
            negate = true;
            test = test[1..].Trim();
        }

        if (!TryFindOperator(test, out var opIndex, out var opLength, out var opText))
        {
            expression = null;
            reason = $"unrecognized property test '{test}'";
            return false;
        }

        var left = test[..opIndex].Trim();
        var right = test[(opIndex + opLength)..].Trim();

        // The left side of "prop op value" is always the property under test; the right side is the
        // value being compared against, literal or another property when TRIGMOB.-qualified.
        if (!TryTranslateOperand(left, root, isProperty: true, out var leftExpr, out reason))
        {
            expression = null;
            return false;
        }

        if (!TryTranslateOperand(right, root, isProperty: false, out var rightExpr, out reason))
        {
            expression = null;
            return false;
        }

        var comparison = $"{leftExpr} {opText} {rightExpr}";
        expression = negate ? $"not ({comparison})" : comparison;
        reason = null;
        return true;
    }

    private static bool TryFindOperator(string test, out int index, out int length, out string opText)
    {
        for (var i = 0; i < test.Length; i++)
        {
            var c = test[i];
            if (c is not ('=' or '!' or '<' or '>'))
            {
                continue;
            }

            var hasEquals = i + 1 < test.Length && test[i + 1] == '=';
            index = i;
            length = hasEquals ? 2 : 1;
            opText = c switch
            {
                '=' => "==",
                '!' => "~=",
                '<' => hasEquals ? "<=" : "<",
                '>' => hasEquals ? ">=" : ">",
                _ => null
            };
            return opText != null;
        }

        index = -1;
        length = 0;
        opText = null;
        return false;
    }

    /// <summary>
    /// Translates one side of a comparison. The property side of <c>prop op value</c> only accepts a
    /// property reference: bare, read through <paramref name="root" />, or <c>TRIGMOB.</c>-qualified, read
    /// through <c>trigMob</c>. The value side also accepts literals, including an unquoted string (XmlSpawner
    /// property tests are never quoted).
    /// </summary>
    private static bool TryTranslateOperand(
        string operand, string root, bool isProperty, out string expression, out string reason
    )
    {
        reason = null;

        if (string.IsNullOrEmpty(operand))
        {
            expression = null;
            reason = "empty operand";
            return false;
        }

        if (operand.StartsWith("TRIGMOB.", StringComparison.OrdinalIgnoreCase))
        {
            expression = $"trigMob.{operand[8..]}";
            return true;
        }

        if (bool.TryParse(operand, out var boolValue))
        {
            expression = boolValue ? "true" : "false";
            return true;
        }

        if (operand.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && operand.Length > 2)
        {
            expression = operand;
            return true;
        }

        if (double.TryParse(operand, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            expression = operand;
            return true;
        }

        if (isProperty)
        {
            if (IsSimplePropertyPath(operand))
            {
                expression = $"{root}.{operand}";
                return true;
            }

            expression = null;
            reason = $"unsupported property reference '{operand}'";
            return false;
        }

        // Not a recognised literal and not the property side: a bare word compares as a string, since
        // XmlSpawner property tests are never quoted - unless it looks like one of the keyword
        // constructs (GETONTHIS, GETONMOB, PLAYERSINRANGE, RND) this translator does not evaluate.
        if (operand.Contains(',', StringComparison.Ordinal))
        {
            expression = null;
            reason = $"unsupported construct '{operand}'";
            return false;
        }

        expression = QuoteString(operand);
        return true;
    }

    /// <summary>
    /// A string literal holding exactly <paramref name="value" />: the backslash is escaped first, so the escapes
    /// added after it for the quote and line breaks are not themselves doubled.
    /// </summary>
    private static string QuoteString(string value)
    {
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal);

        return $"\"{escaped}\"";
    }

    private static bool IsSimplePropertyPath(string value)
    {
        if (value.Length == 0 || !(char.IsLetter(value[0]) || value[0] == '_'))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '.'))
            {
                return false;
            }
        }

        return true;
    }
}
