using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Commands;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Text;

namespace Server.Engines.ModernSpawner.Migration;

/// <summary>
/// Where <see cref="XmlSpawnTranslator.MapModifiers" /> sends a modifier chain. <see cref="Root" /> is the script
/// expression the modifiers act on (<c>target</c>, an item local, <c>trigMob</c>); <see cref="RootType" />, when
/// known, gates every property through <see cref="ScriptPropertyPath.ResolveLeafType" />. Property writes are
/// <c>Root.Prop = v</c>, or <c>setOn(Root, "Prop", v)</c> with <see cref="AssignWithSetOn" />. Literal values
/// collect into <see cref="LiteralProps" /> as <c>Name Value</c> pairs, or become writes when it is null.
/// <see cref="Group" /> names the <c>ADD</c>/<c>EQUIP</c>/<c>GIVE</c> group the chain sits in, if any.
/// </summary>
internal readonly record struct XmlModifierTarget(
    string Root, Type RootType, bool AssignWithSetOn, List<string> LiteralProps, string Group
);

/// <summary>What a translation collects while it maps one spawn string.</summary>
internal sealed class XmlTranslationState
{
    public List<XmlUntranslated> Untranslated { get; } = [];

    public List<string> Approximations { get; } = [];

    /// <summary>Top-level originals with statements in the script, reported together if it does not compile.</summary>
    public List<string> ScriptedOriginals { get; } = [];

    /// <summary>Item locals emitted so far: the next one is <c>i{ItemCount + 1}</c>.</summary>
    public int ItemCount { get; set; }

    public void Untranslate(string original, string reason) => Untranslated.Add(new XmlUntranslated(original, reason));
}

/// <summary>
/// Translates XmlSpawner2 spawn strings to ModernSpawner entries: literal properties, constructor arguments and a
/// Tier-1 spawn script for the keyword values (<c>RND</c>, <c>RNDLIST</c>, <c>INC</c>, …) and object modifiers
/// (<c>ADD</c>, <c>MSG</c>, <c>DELETE</c>, …), keyword entries as action entries and <c>#CONDITION</c> as the entry
/// condition (<c>XmlSpawnTranslator.Keywords.cs</c>). What has no faithful translation is listed as untranslated
/// (<c>dev-docs/xmlspawner-migration.md</c> §4–§5); every emitted script is compiled, and one that does not compile
/// is dropped as a single untranslated piece.
/// </summary>
public static partial class XmlSpawnTranslator
{
    internal const string PositioningPrefixReason = "positioning prefix not translated yet";

    private const string TargetRoot = "target";

    private static readonly HashSet<string> _itemSpecialTypes =
    [
        "ARMOR", "WEAPON", "JARMOR", "JWEAPON", "SHIELD", "SARMOR", "LOOT", "JEWELRY", "POTION", "SCROLL",
        "NECROSCROLL", "LOOTPACK", "TAKEN", "GIVEN", "ITEM", "MULTIADDON"
    ];

    private static readonly HashSet<string> _untranslatedModifiers =
    [
        "BCAST", "KILL", "POISON", "DAMAGE", "UNEQUIP", "MUSIC", "MEFFECT", "BOLTEFFECT", "PEFFECT", "ANIMATE",
        "OFFSET", "ASCIIMSG", "SENDASCIIMSG", "SAY", "SPEECH", "GIVE", "TAKE"
    ];

    private static readonly HashSet<string> _untranslatedValueKeywords =
    [
        "MOB", "MUL", "AMOUNTCARRIED", "TRIGSKILL", "MY"
    ];

    /// <summary>Translates one XmlSpawner spawn string. Malformed input is untranslated, never thrown.</summary>
    public static XmlEntryTranslation Translate(string spawnString)
    {
        var state = new XmlTranslationState();

        if (!XmlSpawnParser.TryParse(spawnString, out var parsed, out var parseError))
        {
            state.Untranslate(spawnString ?? "", parseError);
            return Build(state, null, null, null, null, null);
        }

        var raw = parsed.Raw.Trim();

        if (TryTranslateKeywordEntry(parsed, raw, state, out var keywordEntry))
        {
            return keywordEntry;
        }

        if (parsed.TypeName.Contains('{', StringComparison.Ordinal))
        {
            state.Untranslate(raw, "{...} substitution in the type name not translated");
            return Build(state, null, null, null, null, null);
        }

        var type = AssemblyHandler.FindTypeByName(parsed.TypeName);
        if (type == null)
        {
            // An all-uppercase head is an XmlSpawner keyword this translator does not know.
            state.Untranslate(raw, IsKeywordName(parsed.TypeName) ? $"{parsed.TypeName} not translated" : "unknown type");
            return Build(state, null, null, null, null, null);
        }

        var condition = TranslatePrefixes(parsed, state);
        var parameters = TranslateParameters(parsed, state);

        if (!XmlSpawnParser.TryParseModifiers(parsed.Segments, 0, out var modifiers, out var modifierError))
        {
            state.Untranslate(raw, modifierError);
            return Build(state, parsed.TypeName, parameters, null, null, condition);
        }

        var props = new List<string>();
        var lines = new List<string>();
        MapModifiers(modifiers, new XmlModifierTarget(TargetRoot, type, false, props, null), state, lines);

        var script = CompileOrUntranslate(lines, ScriptKind.EntrySpawn, state);
        var properties = props.Count > 0 ? string.Join(" ", props) : null;
        return Build(state, parsed.TypeName, parameters, properties, script, condition);
    }

    /// <summary>
    /// Joins <paramref name="lines" /> into a script of <paramref name="kind" /> and compiles it. A script that does
    /// not compile is dropped (null) and its originals become one untranslated piece.
    /// </summary>
    internal static string CompileOrUntranslate(List<string> lines, ScriptKind kind, XmlTranslationState state)
    {
        if (lines.Count == 0)
        {
            return null;
        }

        // The originals belong to this script only; the next script starts its own list.
        var originals = string.Join("/", state.ScriptedOriginals);
        state.ScriptedOriginals.Clear();

        var script = string.Join("\n", lines);
        var compiled = ScriptCompiler.Compile(script, kind);
        if (compiled.IsValid)
        {
            return script;
        }

        state.Untranslate(originals, $"does not compile: {compiled.Errors[0].Message}");
        return null;
    }

    /// <summary>
    /// Maps a modifier chain onto <paramref name="target" />: script statements go to <paramref name="lines" />,
    /// literal properties to <see cref="XmlModifierTarget.LiteralProps" />, everything else to
    /// <paramref name="state" />.
    /// </summary>
    internal static void MapModifiers(
        XmlModifier[] modifiers, in XmlModifierTarget target, XmlTranslationState state, List<string> lines
    )
    {
        foreach (var modifier in modifiers)
        {
            var count = lines.Count;
            MapModifier(modifier, target, state, lines);

            if (target.Group == null && lines.Count > count)
            {
                state.ScriptedOriginals.Add(modifier.Raw);
            }
        }
    }

    private static void MapModifier(
        XmlModifier m, in XmlModifierTarget target, XmlTranslationState state, List<string> lines
    )
    {
        switch (m.Name)
        {
            case "ADD" or "EQUIP":
                {
                    MapItem(m, target, state, lines);
                    break;
                }
            case "MSG" or "SENDMSG":
                {
                    MapMessage(m, target, state, lines);
                    break;
                }
            case "SOUND":
                {
                    MapSound(m, target, state, lines);
                    break;
                }
            case "EFFECT":
                {
                    MapEffect(m, target, state, lines);
                    break;
                }
            case "DELETE":
                {
                    lines.Add($"delete({target.Root})");
                    break;
                }
            case "ATTACH":
                {
                    MapAttach(m, target, state, lines);
                    break;
                }
            default:
                {
                    if (_untranslatedModifiers.Contains(m.Name))
                    {
                        state.Untranslate(m.Raw, $"{m.Name} not translated");
                    }
                    else
                    {
                        MapProperty(m, target, state, lines);
                    }

                    break;
                }
        }
    }

    // ---------- Head ----------

    private static string TranslateParameters(XmlSpawnString parsed, XmlTranslationState state)
    {
        if (parsed.HeadArgs.Length == 0)
        {
            return null;
        }

        var args = new List<string>(parsed.HeadArgs.Length);
        foreach (var arg in parsed.HeadArgs)
        {
            if (arg.Contains('{', StringComparison.Ordinal))
            {
                // No per-spawn parameters expression exists to evaluate a substitution with.
                state.Untranslate(
                    $"{parsed.TypeName},{string.Join(",", parsed.HeadArgs)}",
                    "{...} substitution in constructor arguments not translated"
                );
                return null;
            }

            args.Add(QuoteCommandArgument(arg.Trim()));
        }

        return string.Join(" ", args);
    }

    // ---------- Object modifiers ----------

    private static void MapItem(XmlModifier m, in XmlModifierTarget target, XmlTranslationState state, List<string> lines)
    {
        if (target.Group != null)
        {
            var article = target.Group == "GIVE" ? "a" : "an";
            state.Untranslate(m.Raw, $"{m.Name} inside {article} {target.Group} group not translated");
            return;
        }

        if (!TryProbability(m, 0, state, out var probability))
        {
            return;
        }

        if (!XmlSpawnParser.TryParseItem(m.Group ?? m.Value, out var item, out var itemError))
        {
            state.Untranslate(m.Raw, itemError);
            return;
        }

        if (_itemSpecialTypes.Contains(item.TypeName))
        {
            state.Untranslate(m.Raw, $"{item.TypeName} not translated");
            return;
        }

        if (item.TypeName.Contains('{', StringComparison.Ordinal))
        {
            state.Untranslate(m.Raw, "{...} substitution in the item type not translated");
            return;
        }

        if (item.CtorArgs.Length > 0)
        {
            // add/equip construct through a parameterless constructor only.
            state.Untranslate(m.Raw, "item constructor arguments not translated");
            return;
        }

        var level = ModernSpawnerAccess.ScriptLevel;
        if (!ScriptItemFactory.TryResolveType(item.TypeName, level, out var itemType, out var typeError))
        {
            state.Untranslate(m.Raw, typeError);
            return;
        }

        var local = $"i{++state.ItemCount}";
        var props = new List<string>();
        var inner = new List<string>();
        MapModifiers(item.Modifiers, new XmlModifierTarget(local, itemType, true, props, m.Name), state, inner);

        var action = m.Name switch
        {
            "EQUIP" => "equip",
            "GIVE"  => "give",
            _       => "add"
        };

        // give() returns nil when the item stacked onto one already in the pack: nothing is left to set.
        if (m.Name == "GIVE" && inner.Count > 0)
        {
            inner.Insert(0, $"if {local} then");
            inner.Add("end");
        }

        var create = props.Count > 0
            ? $"local {local} = {action}({target.Root}, {Quote(item.TypeName)}, {Quote(string.Join(" ", props))})"
            : $"local {local} = {action}({target.Root}, {Quote(item.TypeName)})";

        inner.Insert(0, create);
        AddGuarded(lines, probability, inner);

        if (m.Name == "EQUIP")
        {
            state.Approximations.Add(
                $"{m.Raw} (equip fails and stops the script where XmlSpawner put the item in the pack)"
            );
        }
    }

    private static void MapMessage(XmlModifier m, in XmlModifierTarget target, XmlTranslationState state, List<string> lines)
    {
        if (m.Value == null)
        {
            state.Untranslate(m.Raw, $"{m.Name} without text not translated");
            return;
        }

        if (!TryProbability(m, 0, state, out var probability))
        {
            return;
        }

        if (!TryTextExpression(m.Value, false, null, out var text, out var reason))
        {
            state.Untranslate(m.Raw, reason);
            return;
        }

        var action = m.Name == "MSG" ? "say" : "msg";
        AddGuarded(lines, probability, [$"{action}({target.Root}, {text})"]);

        if (m.NameArgs.Length > 1 && m.NameArgs[1].Trim().Length > 0)
        {
            state.Approximations.Add($"{m.Raw} (hue dropped)");
        }
    }

    private static void MapSound(XmlModifier m, in XmlModifierTarget target, XmlTranslationState state, List<string> lines)
    {
        if (m.NameArgs.Length != 1 || !TryNumber(m.NameArgs[0], out var id))
        {
            state.Untranslate(m.Raw, "SOUND arguments not translated");
            return;
        }

        lines.Add($"sound({id})");
        state.Approximations.Add($"{m.Raw} (plays at the spawner, not the object)");
    }

    private static void MapEffect(XmlModifier m, in XmlModifierTarget target, XmlTranslationState state, List<string> lines)
    {
        var args = m.NameArgs;
        if (args.Length > 2)
        {
            state.Untranslate(m.Raw, "EFFECT at a location not translated");
            return;
        }

        if (args.Length == 0 || !TryNumber(args[0], out var id))
        {
            state.Untranslate(m.Raw, "EFFECT arguments not translated");
            return;
        }

        string duration = null;
        if (args.Length == 2 && !TryNumber(args[1], out duration))
        {
            state.Untranslate(m.Raw, "EFFECT arguments not translated");
            return;
        }

        lines.Add(
            duration == null
                ? $"effect({id})"
                : $"effect({id}, {ScriptActions.DefaultEffectSpeed.ToString(CultureInfo.InvariantCulture)}, {duration})"
        );

        // effect() plays at the spawned object, or the spawner without one; never at an item or trigMob.
        if (target.Root != TargetRoot)
        {
            state.Approximations.Add($"{m.Raw} (plays at the spawner, not the object)");
        }
    }

    private static void MapAttach(XmlModifier m, in XmlModifierTarget target, XmlTranslationState state, List<string> lines)
    {
        if (m.Value == null)
        {
            state.Untranslate(m.Raw, "ATTACH not translated");
            return;
        }

        var parts = m.Value.Split(',');
        var attachment = parts[0].Trim();
        if (!attachment.Equals("xmlfreeze", StringComparison.OrdinalIgnoreCase))
        {
            state.Untranslate(m.Raw, $"ATTACH {attachment} not translated");
            return;
        }

        if (parts.Length != 2 || !TryNumber(parts[1], out var seconds) ||
            !double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            value <= 0 || value > 3600)
        {
            state.Untranslate(m.Raw, "ATTACH xmlfreeze seconds must be between 0 and 3600");
            return;
        }

        if (TryProbability(m, 0, state, out var probability))
        {
            AddGuarded(lines, probability, [$"freeze({target.Root}, {seconds})"]);
        }
    }

    // ---------- Properties ----------

    private static void MapProperty(
        XmlModifier m, in XmlModifierTarget target, XmlTranslationState state, List<string> lines
    )
    {
        Type leafType = null;
        if (target.RootType != null)
        {
            var path = ScriptPropertyPath.Create(target.Root, m.Name.Split('.'), PropertyAccess.Write, 0, 0);
            leafType = path.ResolveLeafType(target.RootType, ModernSpawnerAccess.ScriptLevel, out var gateError);
            if (leafType == null)
            {
                state.Untranslate(m.Raw, gateError);
                return;
            }
        }

        if (m.Value == null)
        {
            state.Untranslate(m.Raw, $"group value for {m.Name} not translated");
            return;
        }

        var value = m.Value;
        string expression;

        if (IsAtLiteral(m))
        {
            expression = null;
            if (value.Contains('{', StringComparison.Ordinal) &&
                !TryTextExpression(value, false, null, out expression, out var literalReason))
            {
                state.Untranslate(m.Raw, literalReason);
                return;
            }
        }
        else if (value.StartsWith('[', StringComparison.Ordinal))
        {
            state.Untranslate(m.Raw, "[...] value group not translated");
            return;
        }
        else
        {
            // A local's properties cannot be read (only roots have properties), so setOn chains get no read.
            var read = target.AssignWithSetOn ? null : $"{target.Root}.{m.Name}";
            if (!TryTextExpression(value, true, read, out expression, out var reason))
            {
                state.Untranslate(m.Raw, reason);
                return;
            }
        }

        // A plain literal: the entry's props string, or a write when the chain has none.
        if (expression == null)
        {
            if (target.LiteralProps != null)
            {
                if (value.Contains('"', StringComparison.Ordinal))
                {
                    state.Untranslate(m.Raw, "value with a double quote not translated");
                    return;
                }

                // CommandSystem.Split reads a backslash before the closing quote as an escaped quote.
                if (value.EndsWith('\\', StringComparison.Ordinal) &&value.Contains(' ', StringComparison.Ordinal))
                {
                    state.Untranslate(m.Raw, "quoted value ending in a backslash not translated");
                    return;
                }

                target.LiteralProps.Add($"{m.Name} {QuoteCommandArgument(value)}");
                return;
            }

            expression = LiteralExpression(value, leafType);
        }

        lines.Add(
            target.AssignWithSetOn
                ? $"setOn({target.Root}, {Quote(m.Name)}, {expression})"
                : $"{target.Root}.{m.Name} = {expression}"
        );
    }

    // The parser strips the '@' of a literal value; Raw still ends with it.
    private static bool IsAtLiteral(XmlModifier m) =>
        m.Value != null && m.Raw.Length > m.Value.Length && m.Raw[m.Raw.Length - m.Value.Length - 1] == '@';

    /// <summary>
    /// The expression for a value's text. A plain literal gives a null <paramref name="expression" /> when
    /// <paramref name="keywords" /> is set (the caller decides how to store it), or a string literal otherwise.
    /// With <paramref name="keywords" />, a whole-value keyword (<c>RND,1,5</c>) translates on its own. Text with
    /// <c>{…}</c> substitutions concatenates. False with <paramref name="reason" /> when part is untranslatable.
    /// </summary>
    private static bool TryTextExpression(string text, bool keywords, string read, out string expression, out string reason)
    {
        expression = null;
        reason = null;

        if (keywords)
        {
            var kind = TryValueKeyword(text, read, out expression, out reason);
            if (kind != KeywordResult.NotKeyword)
            {
                return kind == KeywordResult.Translated;
            }
        }

        if (!text.Contains('{', StringComparison.Ordinal))
        {
            expression = keywords ? null : Quote(text);
            return true;
        }

        var parts = new List<string>();
        var from = 0;
        while (from < text.Length)
        {
            var open = text.IndexOf('{', from, StringComparison.Ordinal);
            var close = open < 0 ? -1 : text.IndexOf('}', open + 1, StringComparison.Ordinal);
            if (close < 0)
            {
                parts.Add(Quote(text[from..]));
                break;
            }

            if (open > from)
            {
                parts.Add(Quote(text[from..open]));
            }

            var inner = text[(open + 1)..close];
            var kind = TryValueKeyword(inner, read, out var part, out reason);
            if (kind != KeywordResult.Translated)
            {
                reason ??= $"{{{inner}}} not translated";
                return false;
            }

            parts.Add(part);
            from = close + 1;
        }

        expression = string.Join(" .. ", parts);
        return true;
    }

    private enum KeywordResult
    {
        NotKeyword,
        Translated,
        Untranslated
    }

    private static KeywordResult TryValueKeyword(string text, string read, out string expression, out string reason)
    {
        expression = null;
        reason = null;

        var args = text.Split(',');
        var keyword = args[0].Trim();

        switch (keyword)
        {
            case "RND":
                {
                    if (args.Length == 3 && TryNumber(args[1], out var a) && TryNumber(args[2], out var b))
                    {
                        expression = $"random({a}, {b})";
                        return KeywordResult.Translated;
                    }

                    break;
                }
            case "RNDLIST" or "RNDSTRLIST":
                {
                    if (args.Length < 2)
                    {
                        break;
                    }

                    var values = new string[args.Length - 1];
                    var numeric = keyword == "RNDLIST";
                    for (var i = 1; i < args.Length && numeric; i++)
                    {
                        numeric = TryNumber(args[i], out values[i - 1]);
                    }

                    if (!numeric)
                    {
                        for (var i = 1; i < args.Length; i++)
                        {
                            values[i - 1] = Quote(args[i].Trim());
                        }
                    }

                    expression = $"randomFrom({string.Join(", ", values)})";
                    return KeywordResult.Translated;
                }
            case "RNDBOOL":
                {
                    if (args.Length == 1)
                    {
                        expression = "chance(0.5)";
                        return KeywordResult.Translated;
                    }

                    break;
                }
            case "INC":
                {
                    if (read == null)
                    {
                        reason = "INC inside an item group not translated";
                        return KeywordResult.Untranslated;
                    }

                    if (args.Length == 2 && TryNumber(args[1], out var step))
                    {
                        expression = $"{read} + {step}";
                        return KeywordResult.Translated;
                    }

                    if (args.Length == 3 && TryNumber(args[1], out var a) && TryNumber(args[2], out var b))
                    {
                        expression = $"{read} + random({a}, {b})";
                        return KeywordResult.Translated;
                    }

                    break;
                }
            case "TRIGMOB":
                {
                    if (args.Length == 1)
                    {
                        expression = "trigMob";
                        return KeywordResult.Translated;
                    }

                    break;
                }
            case "RANDNAME":
                {
                    if (args.Length == 2)
                    {
                        expression = $"randomName({Quote(args[1].Trim())})";
                        return KeywordResult.Translated;
                    }

                    break;
                }
            case "PLAYERSINRANGE":
                {
                    if (args.Length == 2 && TryNumber(args[1], out var range))
                    {
                        expression = $"playersNearby({range})";
                        return KeywordResult.Translated;
                    }

                    break;
                }
            default:
                {
                    if (_untranslatedValueKeywords.Contains(keyword) || IsGetKeyword(keyword))
                    {
                        reason = $"{keyword} not translated";
                        return KeywordResult.Untranslated;
                    }

                    return KeywordResult.NotKeyword;
                }
        }

        reason = $"{keyword} arguments not translated";
        return KeywordResult.Untranslated;
    }

    private static bool IsGetKeyword(string keyword)
    {
        if (!keyword.StartsWith("GET", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in keyword)
        {
            if (!char.IsAsciiLetterUpper(c))
            {
                return false;
            }
        }

        return true;
    }

    // ---------- Literals ----------

    /// <summary>A literal for a write without a props string: a number or boolean when the leaf takes one.</summary>
    private static string LiteralExpression(string value, Type leafType)
    {
        if (leafType == typeof(bool) && bool.TryParse(value, out var flag))
        {
            return flag ? "true" : "false";
        }

        if (leafType != null && (leafType.IsPrimitive || leafType == typeof(decimal)) && TryNumber(value, out var number))
        {
            return number;
        }

        return Quote(value);
    }

    /// <summary>A Tier-1 number literal: decimal (invariant culture) normalised, or <c>0x</c> hex kept.</summary>
    private static bool TryNumber(string text, out string literal)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            var ok = trimmed.Length > 2 &&
                     ulong.TryParse(trimmed.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);
            literal = ok ? trimmed : null;
            return ok;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
            double.IsFinite(value))
        {
            literal = value.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        literal = null;
        return false;
    }

    private static bool TryProbability(XmlModifier m, int index, XmlTranslationState state, out double probability)
    {
        probability = 1;
        if (m.NameArgs.Length <= index || m.NameArgs[index].Trim().Length == 0)
        {
            return true;
        }

        if (double.TryParse(m.NameArgs[index].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out probability) &&
            double.IsFinite(probability))
        {
            return true;
        }

        state.Untranslate(m.Raw, $"{m.Name} probability is not a number");
        return false;
    }

    /// <summary>Adds <paramref name="statements" />, inside <c>if chance(p) then … end</c> when p is below 1.</summary>
    private static void AddGuarded(List<string> lines, double probability, List<string> statements)
    {
        if (probability >= 1)
        {
            lines.AddRange(statements);
            return;
        }

        lines.Add($"if chance({probability.ToString(CultureInfo.InvariantCulture)}) then");
        lines.AddRange(statements);
        lines.Add("end");
    }

    /// <summary>A Tier-1 string literal.</summary>
    internal static string Quote(string text)
    {
        var builder = ValueStringBuilder.Create(text.Length + 2);
        builder.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"':
                    {
                        builder.Append("\\\"");
                        break;
                    }
                case '\\':
                    {
                        builder.Append("\\\\");
                        break;
                    }
                case '\n':
                    {
                        builder.Append("\\n");
                        break;
                    }
                case '\r':
                    {
                        builder.Append("\\r");
                        break;
                    }
                case '\t':
                    {
                        builder.Append("\\t");
                        break;
                    }
                default:
                    {
                        if (c < ' ')
                        {
                            builder.Append($"\\{(int)c:D3}");
                        }
                        else
                        {
                            builder.Append(c);
                        }

                        break;
                    }
            }
        }

        builder.Append('"');
        var quoted = builder.ToString();
        builder.Dispose();
        return quoted;
    }

    /// <summary>A value as <c>CommandSystem.Split</c> reads it back: quoted when it holds a space or is empty.</summary>
    private static string QuoteCommandArgument(string value) =>
        value.Length == 0 || value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;

    private static XmlEntryTranslation Build(
        XmlTranslationState state, string typeName, string parameters, string properties, string spawnScript,
        string conditionScript
    )
    {
        var translation = new XmlEntryTranslation
        {
            TypeName = typeName,
            Parameters = parameters,
            Properties = properties,
            SpawnScript = spawnScript,
            ConditionScript = conditionScript
        };

        translation.Untranslated.AddRange(state.Untranslated);
        translation.Approximations.AddRange(state.Approximations);
        return translation;
    }
}
