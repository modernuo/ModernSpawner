using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;

namespace Server.Engines.ModernSpawner.Migration;

/// <summary>
/// Keyword entries (<c>SETONTRIGMOB</c>, <c>GIVE</c>, <c>TAKE</c>, <c>SPAWN</c>, …) as action entries
/// (<c>TypeName = ""</c>), and the <c>#CONDITION</c> prefix as the entry condition. XmlSpawner skips
/// <c>SETONTRIGMOB</c>, <c>GIVE</c> and <c>TAKE</c> when nothing triggered the spawn, so their scripts run inside
/// <c>if trigMob then … end</c>, and a condition that reads <c>TRIGMOB.</c> is guarded with <c>trigMob ~= nil</c>.
/// </summary>
public static partial class XmlSpawnTranslator
{
    private const string TrigMobRoot = "trigMob";
    private const string SpawnerRoot = "spawner";

    /// <summary>XmlSpawner keyword heads with no translation (Q5); the reason names the keyword.</summary>
    private static readonly HashSet<string> _untranslatedKeywordHeads =
    [
        "SET", "SETONMOB", "SETONSPAWN", "SETONSPAWNENTRY", "SETONCARRIED", "SETONNEARBY", "SETONPETS",
        "SETONPARENT", "SETVAR", "SETACCOUNTTAG", "FOREACH", "GUMP", "BROWSER", "SENDMSG", "SENDASCIIMSG",
        "WAITUNTIL", "WHILE", "IF", "COMMAND", "CAST", "BSOUND", "MSG", "RESURRECT"
    ];

    /// <summary>
    /// Translates a keyword entry. False when <paramref name="parsed" /> has no keyword head and is an object
    /// entry. A keyword entry whose script comes out empty adds no entry (<c>TypeName = null</c>).
    /// </summary>
    private static bool TryTranslateKeywordEntry(
        XmlSpawnString parsed, string raw, XmlTranslationState state, out XmlEntryTranslation translation
    )
    {
        var head = parsed.TypeName;
        if (head is not ("SETONTRIGMOB" or "SETONTHIS" or "GIVE" or "TAKE" or "TAKEBYTYPE" or "SPAWN" or "DESPAWN"
            or "GOTO" or "EFFECT" or "SOUND"))
        {
            if (_untranslatedKeywordHeads.Contains(head) || _untranslatedModifiers.Contains(head) ||
                _itemSpecialTypes.Contains(head))
            {
                state.Untranslate(raw, $"{head} not translated");
                translation = Build(state, null, null, null, null, null);
                return true;
            }

            translation = null;
            return false;
        }

        // The condition compiles first: CompileOrUntranslate hands each script its own originals.
        var condition = TranslatePrefixes(parsed, state);

        var lines = new List<string>();
        switch (head)
        {
            case "SETONTRIGMOB" or "SETONTHIS":
                {
                    MapSetOn(parsed, raw, state, lines);
                    break;
                }
            case "GIVE":
                {
                    MapGive(parsed, raw, state, lines);
                    break;
                }
            case "TAKE" or "TAKEBYTYPE":
                {
                    MapTake(parsed, raw, state, lines);
                    break;
                }
            case "SPAWN" or "DESPAWN":
                {
                    MapSpawn(parsed, raw, state, lines);
                    break;
                }
            case "GOTO":
                {
                    MapGoto(parsed, raw, state, lines);
                    break;
                }
            case "EFFECT":
                {
                    // At an action entry effect() has no target and plays at the spawner, as XmlSpawner's does.
                    var effect = new XmlModifier(head, parsed.HeadArgs, null, null, raw);
                    MapEffect(effect, new XmlModifierTarget(TargetRoot, null, false, null, null), state, lines);
                    break;
                }
            default: // SOUND
                {
                    if (parsed.HeadArgs.Length == 1 && TryNumber(parsed.HeadArgs[0], out var id))
                    {
                        lines.Add($"sound({id})");
                    }
                    else
                    {
                        state.Untranslate(raw, "SOUND arguments not translated");
                    }

                    break;
                }
        }

        // A script that does not compile is the whole keyword entry.
        state.ScriptedOriginals.Clear();
        state.ScriptedOriginals.Add(raw);
        var script = CompileOrUntranslate(lines, ScriptKind.EntrySpawn, state);

        translation = script == null
            ? Build(state, null, null, null, null, null)
            : Build(state, "", null, null, script, condition);
        return true;
    }

    /// <summary>
    /// Translates the prefixes: <c>#CONDITION</c> becomes the returned condition script (null for none or when it
    /// does not translate); the positioning prefixes and a leading <c>*</c> are untranslated (Q3).
    /// </summary>
    private static string TranslatePrefixes(XmlSpawnString parsed, XmlTranslationState state)
    {
        string condition = null;
        var seenCondition = false;

        foreach (var prefix in parsed.Prefixes)
        {
            var raw = prefix.Raw.Trim();
            if (prefix.Name != "#CONDITION")
            {
                state.Untranslate(raw, PositioningPrefixReason);
            }
            else if (seenCondition)
            {
                state.Untranslate(raw, "a second #CONDITION not translated");
            }
            else
            {
                seenCondition = true;
                condition = TranslateCondition(prefix, raw, state);
            }
        }

        if (parsed.NoSurface)
        {
            state.Untranslate("*", PositioningPrefixReason);
        }

        return condition;
    }

    /// <summary>
    /// <c>#CONDITION,test</c>: XmlSpawner tests the spawner itself, so bare properties read <c>spawner</c>. A test
    /// that reads <c>TRIGMOB.</c> is false, not a failure, when nothing triggered the spawn (Q9).
    /// </summary>
    private static string TranslateCondition(XmlSpawnPrefix prefix, string raw, XmlTranslationState state)
    {
        var test = prefix.Args.Length > 0 ? prefix.Args[0] : "";
        if (!XmlSpawnerPropertyExpression.TryTranslate(test, SpawnerRoot, out var expression, out var reason))
        {
            state.Untranslate(raw, reason);
            return null;
        }

        if (test.Contains("TRIGMOB.", StringComparison.OrdinalIgnoreCase))
        {
            expression = $"trigMob ~= nil and ({expression})";
        }

        state.ScriptedOriginals.Clear();
        state.ScriptedOriginals.Add(raw);
        return CompileOrUntranslate([expression], ScriptKind.EntryCondition, state);
    }

    /// <summary>
    /// <c>SETONTRIGMOB/chain</c> applies the whole chain to the triggering mobile, inside the <c>trigMob</c> guard;
    /// <c>SETONTHIS/chain</c> applies it to the spawner, whose script-visible properties the gate checks.
    /// </summary>
    private static void MapSetOn(XmlSpawnString parsed, string raw, XmlTranslationState state, List<string> lines)
    {
        var head = parsed.TypeName;
        if (parsed.HeadArgs.Length > 0)
        {
            state.Untranslate(raw, $"{head} arguments not translated");
            return;
        }

        if (!XmlSpawnParser.TryParseModifiers(parsed.Segments, 0, out var modifiers, out var error))
        {
            state.Untranslate(raw, error);
            return;
        }

        if (head == "SETONTHIS")
        {
            var spawner = new XmlModifierTarget(SpawnerRoot, typeof(ModernSpawner), false, null, null);
            MapModifiers(modifiers, spawner, state, lines);
            return;
        }

        // The trigger mobile's runtime type is unknown; Mobile is what every trigger mobile is.
        var inner = new List<string>();
        MapModifiers(modifiers, new XmlModifierTarget(TrigMobRoot, typeof(Mobile), false, null, null), state, inner);
        AddTrigMobGuarded(lines, inner);

        foreach (var modifier in modifiers)
        {
            if (modifier.Name == "DELETE")
            {
                state.Approximations.Add(
                    $"{modifier.Raw} (fails on a player, where XmlSpawner skipped players silently)"
                );
            }
        }
    }

    /// <summary><c>GIVE[,p]/Type</c> or <c>GIVE[,p]/&lt;Type/Prop/Value…&gt;</c>: into the trigger mobile's pack.</summary>
    private static void MapGive(XmlSpawnString parsed, string raw, XmlTranslationState state, List<string> lines)
    {
        if (parsed.HeadArgs.Length > 1)
        {
            state.Untranslate(raw, "GIVE arguments not translated");
            return;
        }

        var item = JoinSegments(parsed);
        if (item.Length == 0)
        {
            state.Untranslate(raw, "GIVE without an item not translated");
            return;
        }

        var inner = new List<string>();
        var give = new XmlModifier("GIVE", parsed.HeadArgs, item, null, raw);
        MapItem(give, new XmlModifierTarget(TrigMobRoot, typeof(Mobile), false, null, null), state, inner);
        AddTrigMobGuarded(lines, inner);
    }

    /// <summary>
    /// <c>TAKE[,p[,quantity[,bankflag[,type]]]]/name</c> takes by name (of <c>Item</c>, or the given type);
    /// <c>TAKEBYTYPE[,p[,quantity[,bankflag]]]/type</c> takes by type. A bank flag is untranslated.
    /// </summary>
    private static void MapTake(XmlSpawnString parsed, string raw, XmlTranslationState state, List<string> lines)
    {
        var head = parsed.TypeName;
        var byType = head == "TAKEBYTYPE";
        var args = parsed.HeadArgs;

        if (args.Length > (byType ? 3 : 4))
        {
            state.Untranslate(raw, $"{head} arguments not translated");
            return;
        }

        var take = new XmlModifier(head, args, null, null, raw);
        if (!TryProbability(take, 0, state, out var probability))
        {
            return;
        }

        string quantity = null;
        if (args.Length > 1 && args[1].Trim().Length > 0 && !TryNumber(args[1], out quantity))
        {
            state.Untranslate(raw, $"{head} arguments not translated");
            return;
        }

        if (args.Length > 2 && args[2].Trim().Length > 0 && !(bool.TryParse(args[2].Trim(), out var bank) && !bank))
        {
            state.Untranslate(raw, $"{head} with a bank flag not translated");
            return;
        }

        var text = JoinSegments(parsed);
        if (text.Length == 0)
        {
            state.Untranslate(raw, $"{head} without an item not translated");
            return;
        }

        string type;
        string name;
        if (byType)
        {
            type = text.Trim();
            name = "nil";
        }
        else
        {
            type = args.Length > 3 && args[3].Trim().Length > 0 ? args[3].Trim() : "Item";
            name = Quote(text);
        }

        string statement;
        if (quantity != null)
        {
            statement = $"take({TrigMobRoot}, {Quote(type)}, {name}, {quantity})";
        }
        else
        {
            statement = byType
                ? $"take({TrigMobRoot}, {Quote(type)})"
                : $"take({TrigMobRoot}, {Quote(type)}, {name})";
        }

        var inner = new List<string>();
        AddGuarded(inner, probability, [statement]);
        AddTrigMobGuarded(lines, inner);

        // take() counts items one by one; XmlSpawner removed the first match whole, or the quantity from a stack.
        state.Approximations.Add(
            quantity != null
                ? $"{raw} (takes up to {quantity} matching items; XmlSpawner removed the first matching item whole, " +
                  $"or {quantity} from a stack)"
                : $"{raw} (takes 1 matching item; XmlSpawner removed the first matching item whole)"
        );
    }

    /// <summary>
    /// <c>SPAWN,sg</c>/<c>DESPAWN,sg</c> act on this spawner; the named three-argument form is untranslated.
    /// </summary>
    private static void MapSpawn(XmlSpawnString parsed, string raw, XmlTranslationState state, List<string> lines)
    {
        var head = parsed.TypeName;
        var args = parsed.HeadArgs;

        if (args.Length == 2)
        {
            state.Untranslate(raw, $"{head} on another spawner not translated");
            return;
        }

        if (args.Length != 1 || !TryNumber(args[0], out var subgroup) || JoinSegments(parsed).Length > 0)
        {
            state.Untranslate(raw, $"{head} arguments not translated");
            return;
        }

        lines.Add($"{(head == "SPAWN" ? "spawn" : "despawn")}({subgroup})");
    }

    /// <summary>
    /// <c>GOTO/sg</c>. XmlSpawner also sets <c>HoldSequence</c>; <c>goto()</c> only moves the sequence, so the
    /// hold is written after it.
    /// </summary>
    private static void MapGoto(XmlSpawnString parsed, string raw, XmlTranslationState state, List<string> lines)
    {
        if (parsed.HeadArgs.Length > 0 || !TryNumber(JoinSegments(parsed), out var subgroup))
        {
            state.Untranslate(raw, "GOTO arguments not translated");
            return;
        }

        lines.Add($"goto({subgroup})");
        lines.Add($"{SpawnerRoot}.HoldSequence = true");

        // goto() does nothing unless the spawner is already sequential; XmlSpawner's GOTO switched it on.
        state.Approximations.Add(
            $"{raw} (takes effect only on a sequential spawner; XmlSpawner also switched the spawner to sequential)"
        );
    }

    /// <summary>Wraps <paramref name="inner" /> in <c>if trigMob then … end</c> (Q9); nothing when it is empty.</summary>
    private static void AddTrigMobGuarded(List<string> lines, List<string> inner)
    {
        if (inner.Count == 0)
        {
            return;
        }

        lines.Add($"if {TrigMobRoot} then");
        lines.AddRange(inner);
        lines.Add("end");
    }

    /// <summary>The segments after a keyword head joined back with <c>/</c>, without XmlSpawner's trailing one.</summary>
    private static string JoinSegments(XmlSpawnString parsed)
    {
        var segments = parsed.Segments;
        var count = segments.Length;
        if (count > 0 && segments[count - 1].Trim().Length == 0)
        {
            count--;
        }

        return string.Join("/", segments, 0, count);
    }

    /// <summary>An all-uppercase name: an XmlSpawner keyword rather than a type name.</summary>
    private static bool IsKeywordName(string name)
    {
        if (name.Length < 2)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
