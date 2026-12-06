using System;
using System.Runtime.CompilerServices;
using Server.Commands;
using Server.Engines.ModernSpawner.Scripting.Expressions;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// The Tier-1 actions (spec §5.4): functions with side effects, so no pure hook may call them. Each is local by
/// design: it acts on this spawner, the script's roots, or an object the script already holds. Arguments are
/// evaluated first, left to right, as Lua does; then the action checks them and acts. Every failure, such as a nil
/// subject, an unknown or unconstructible type, bad props, a player passed to <c>delete</c> or a subject that
/// outranks the script level (ruling R15), is a <see cref="ScriptActionError" />, which the call reports as a
/// <see cref="ScriptRuntimeError" /> at its own line and column.
/// <para>
/// This file holds registration, the shared argument checks, the spawner actions, messaging and <c>setOn</c>;
/// the item actions are in <c>ScriptActions.Items.cs</c>.
/// </para>
/// </summary>
public static partial class ScriptActions
{
    private const int DefaultMessageHue = 0x3B2;
    private const int DefaultBroadcastRange = 10;
    internal const int DefaultEffectSpeed = 10;
    private const int DefaultEffectDuration = 30;

    // The write path of each setOn call whose path is a literal, bound by the validator when the script compiles.
    // Weak, so a compiled script dropped from the compile cache takes its paths with it.
    private static readonly ConditionalWeakTable<ExpressionNode, ScriptPropertyPath> _literalPaths = new();

    private static bool _configured;

    /// <summary>Registers every action with <see cref="ScriptFunctions" />. Safe to call more than once.</summary>
    public static void Configure()
    {
        if (_configured)
        {
            return;
        }

        _configured = true;

        // Spawner
        Register("cancel", 0, 0, ScriptKindMask.BeforeSpawn, ScriptValueKind.Nil, Cancel);
        Register("spawn", 0, 1, ScriptKindMask.All, ScriptValueKind.Nil, Spawn, ValidateSpawn);
        Register("despawn", 0, 1, ScriptKindMask.All, ScriptValueKind.Nil, Despawn);
        Register("goto", 1, 1, ScriptKindMask.All, ScriptValueKind.Nil, Goto);
        Register("activate", 0, 0, ScriptKindMask.All, ScriptValueKind.Nil, Activate);
        Register("deactivate", 0, 0, ScriptKindMask.All, ScriptValueKind.Nil, Deactivate);

        // Items
        Register("add", 2, 3, ScriptKindMask.All, ScriptValueKind.Entity, Add, ValidateCreate);
        Register("equip", 2, 3, ScriptKindMask.All, ScriptValueKind.Entity, Equip, ValidateCreate);
        Register("give", 2, 3, ScriptKindMask.All, ScriptValueKind.Entity, Give, ValidateCreate);
        Register("take", 2, 4, ScriptKindMask.All, ScriptValueKind.Number, Take, ValidateTake);
        Register("freeze", 2, 2, ScriptKindMask.All, ScriptValueKind.Nil, Freeze);
        Register("delete", 1, 1, ScriptKindMask.All, ScriptValueKind.Nil, Delete);

        // Messaging and effects
        Register("msg", 1, 2, ScriptKindMask.All, ScriptValueKind.Nil, Msg);
        Register("say", 2, 2, ScriptKindMask.All, ScriptValueKind.Nil, Say);
        Register("broadcast", 1, 3, ScriptKindMask.All, ScriptValueKind.Nil, Broadcast);
        Register("sound", 1, 2, ScriptKindMask.All, ScriptValueKind.Nil, Sound);
        Register("effect", 1, 3, ScriptKindMask.All, ScriptValueKind.Nil, Effect);

        // Properties
        Register("setOn", 3, 3, ScriptKindMask.All, ScriptValueKind.Nil, SetOn, ValidateSetOn);
    }

    private static void Register(
        string name, int minArgs, int maxArgs, ScriptKindMask allowedKinds, ScriptValueKind resultKind,
        Func<ScriptFrame, ExpressionNode[], ScriptValue> invoke,
        Func<ExpressionNode[], ScriptKind, string> validate = null
    )
    {
        Func<ExpressionNode[], ScriptKind, string> namedValidate = null;
        if (validate != null)
        {
            namedValidate = (args, kind) => validate(args, kind) is { } error ? $"'{name}': {error}" : null;
        }

        ScriptFunctions.Register(
            new ScriptFunction(name, minArgs, maxArgs, false, allowedKinds, resultKind, invoke, namedValidate)
        );
    }

    // ---------- Spawner ----------

    /// <summary>cancel(): vetoes this spawn cycle. Before-spawn only.</summary>
    private static ScriptValue Cancel(ScriptFrame frame, ExpressionNode[] args)
    {
        frame.Cancelled = true;
        if (SpawnerAudit.ShouldLog("cancel", frame.Spawner))
        {
            SpawnerAudit.Action(frame, "cancel", frame.Spawner, "");
        }

        return ScriptValue.Nil;
    }

    /// <summary>
    /// spawn([subgroup]): this spawner spawns once now, as a manual spawn does, or spawns one entry from the
    /// subgroup. The runner's depth guard bounds any recursion through spawn scripts.
    /// </summary>
    private static ScriptValue Spawn(ScriptFrame frame, ExpressionNode[] args)
    {
        var hasSubgroup = args.Length > 0;
        var subgroup = hasSubgroup ? RequireSubgroup("spawn", args[0].EvaluateNumber(frame)) : 0;
        var spawner = RequireSpawner("spawn", frame);

        if (hasSubgroup)
        {
            spawner.SpawnSubgroup(subgroup);
        }
        else
        {
            spawner.Spawn();
        }

        if (SpawnerAudit.ShouldLog("spawn", spawner))
        {
            SpawnerAudit.Action(frame, "spawn", spawner, hasSubgroup ? $"subgroup {subgroup}" : "");
        }

        return ScriptValue.Nil;
    }

    /// <summary>spawn() with no subgroup would run this spawner's own cycle from inside its cycle scripts.</summary>
    private static string ValidateSpawn(ExpressionNode[] args, ScriptKind kind) =>
        args.Length == 0 && kind is ScriptKind.BeforeSpawn or ScriptKind.AfterSpawn
            ? $"spawn() without a subgroup is not allowed in {kind}, where it would spawn this spawner from its own spawn"
            : null;

    /// <summary>despawn([subgroup]): removes this spawner's spawns, all of them or one subgroup's.</summary>
    private static ScriptValue Despawn(ScriptFrame frame, ExpressionNode[] args)
    {
        var hasSubgroup = args.Length > 0;
        var subgroup = hasSubgroup ? RequireSubgroup("despawn", args[0].EvaluateNumber(frame)) : 0;
        var spawner = RequireSpawner("despawn", frame);

        if (!hasSubgroup)
        {
            spawner.RemoveSpawns();
            if (SpawnerAudit.ShouldLog("despawn", spawner))
            {
                SpawnerAudit.Action(frame, "despawn", spawner, "all");
            }

            return ScriptValue.Nil;
        }

        var entries = spawner.ModernEntries;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].Subgroup == subgroup)
            {
                spawner.RemoveSpawn(entries[i]);
            }
        }

        spawner.InvalidateProperties();
        if (SpawnerAudit.ShouldLog("despawn", spawner))
        {
            SpawnerAudit.Action(frame, "despawn", spawner, $"subgroup {subgroup}");
        }

        return ScriptValue.Nil;
    }

    /// <summary>goto(subgroup): moves a sequential spawner to the subgroup; does nothing in other cycle modes.</summary>
    private static ScriptValue Goto(ScriptFrame frame, ExpressionNode[] args)
    {
        var subgroup = RequireSubgroup("goto", args[0].EvaluateNumber(frame));
        var spawner = RequireSpawner("goto", frame);
        spawner.GotoSubgroup(subgroup);
        if (SpawnerAudit.ShouldLog("goto", spawner))
        {
            SpawnerAudit.Action(frame, "goto", spawner, $"subgroup {subgroup}");
        }

        return ScriptValue.Nil;
    }

    /// <summary>activate(): <c>Running = true</c> on this spawner.</summary>
    private static ScriptValue Activate(ScriptFrame frame, ExpressionNode[] args)
    {
        var spawner = RequireSpawner("activate", frame);
        spawner.Running = true;
        if (SpawnerAudit.ShouldLog("activate", spawner))
        {
            SpawnerAudit.Action(frame, "activate", spawner, "");
        }

        return ScriptValue.Nil;
    }

    /// <summary>deactivate(): <c>Running = false</c> on this spawner.</summary>
    private static ScriptValue Deactivate(ScriptFrame frame, ExpressionNode[] args)
    {
        var spawner = RequireSpawner("deactivate", frame);
        spawner.Running = false;
        if (SpawnerAudit.ShouldLog("deactivate", spawner))
        {
            SpawnerAudit.Action(frame, "deactivate", spawner, "");
        }

        return ScriptValue.Nil;
    }

    // ---------- Messaging and effects ----------

    /// <summary>msg(text) / msg(mobile, text): a system message to the trigger mobile or to the given mobile.</summary>
    private static ScriptValue Msg(ScriptFrame frame, ExpressionNode[] args)
    {
        Mobile mobile;
        string text;
        if (args.Length == 1)
        {
            text = args[0].EvaluateString(frame);
            mobile = RequireMobile("msg", ScriptValue.FromObject(frame.TrigMob));
        }
        else
        {
            var subject = args[0].Evaluate(frame);
            text = args[1].EvaluateString(frame);
            mobile = RequireMobile("msg", subject);
        }

        mobile.SendMessage(DefaultMessageHue, text);
        if (SpawnerAudit.ShouldLog("msg", mobile))
        {
            SpawnerAudit.Action(frame, "msg", mobile, $"'{text}'");
        }

        return ScriptValue.Nil;
    }

    /// <summary>say(mobile, text): an overhead message from the mobile, seen by everyone near it.</summary>
    private static ScriptValue Say(ScriptFrame frame, ExpressionNode[] args)
    {
        var subject = args[0].Evaluate(frame);
        var text = args[1].EvaluateString(frame);
        var mobile = RequireMobile("say", subject);
        RequireNotOutranked("say", mobile);

        mobile.PublicOverheadMessage(MessageType.Regular, mobile.SpeechHue, false, text);
        if (SpawnerAudit.ShouldLog("say", mobile))
        {
            SpawnerAudit.Action(frame, "say", mobile, $"'{text}'");
        }

        return ScriptValue.Nil;
    }

    /// <summary>
    /// broadcast(text [, range [, hue]]): a message to every client within range of the spawner; the range is
    /// clamped to <see cref="ScriptFunctions.MaxRange" />.
    /// </summary>
    private static ScriptValue Broadcast(ScriptFrame frame, ExpressionNode[] args)
    {
        var text = args[0].EvaluateString(frame);
        var range = args.Length > 1
            ? ScriptFunctions.ClampRange(RequireInt("broadcast", "range", args[1].EvaluateNumber(frame), 0))
            : DefaultBroadcastRange;
        var hue = args.Length > 2 ? RequireInt("broadcast", "hue", args[2].EvaluateNumber(frame), 0) : DefaultMessageHue;
        var spawner = RequireSpawner("broadcast", frame);

        var map = spawner.Map;
        if (map == null || map == Map.Internal)
        {
            return ScriptValue.Nil;
        }

        foreach (var ns in map.GetClientsInRange(spawner.Location, range))
        {
            ns.Mobile?.SendMessage(hue, text);
        }

        if (SpawnerAudit.ShouldLog("broadcast", spawner))
        {
            SpawnerAudit.Action(frame, "broadcast", spawner, $"'{text}' range {range}");
        }

        return ScriptValue.Nil;
    }

    /// <summary>
    /// sound(id [, range]): plays a sound at the spawner, to the usual update range or to the given range, clamped
    /// to <see cref="ScriptFunctions.MaxRange" />.
    /// </summary>
    private static ScriptValue Sound(ScriptFrame frame, ExpressionNode[] args)
    {
        var id = RequireInt("sound", "id", args[0].EvaluateNumber(frame), 0);
        var hasRange = args.Length > 1;
        var range = hasRange
            ? ScriptFunctions.ClampRange(RequireInt("sound", "range", args[1].EvaluateNumber(frame), 0))
            : 0;
        var spawner = RequireSpawner("sound", frame);

        var map = spawner.Map;
        if (map == null || map == Map.Internal)
        {
            return ScriptValue.Nil;
        }

        if (!hasRange)
        {
            Effects.PlaySound(spawner.Location, map, id);
            if (SpawnerAudit.ShouldLog("sound", spawner))
            {
                SpawnerAudit.Action(frame, "sound", spawner, $"sound {id}");
            }

            return ScriptValue.Nil;
        }

        var location = spawner.Location;
        foreach (var ns in map.GetClientsInRange(location, range))
        {
            ns.Mobile?.SendSound(id, location);
        }

        if (SpawnerAudit.ShouldLog("sound", spawner))
        {
            SpawnerAudit.Action(frame, "sound", spawner, $"sound {id} range {range}");
        }

        return ScriptValue.Nil;
    }

    /// <summary>effect(id [, speed [, duration]]): a location effect at the target, or at the spawner without one.</summary>
    private static ScriptValue Effect(ScriptFrame frame, ExpressionNode[] args)
    {
        var id = RequireInt("effect", "id", args[0].EvaluateNumber(frame), 0);
        var speed = args.Length > 1 ? RequireInt("effect", "speed", args[1].EvaluateNumber(frame), 0) : DefaultEffectSpeed;
        var duration = args.Length > 2
            ? RequireInt("effect", "duration", args[2].EvaluateNumber(frame), 0)
            : DefaultEffectDuration;

        IEntity at = frame.Target is { Deleted: false } target ? target : RequireSpawner("effect", frame);

        var map = at.Map;
        if (map == null || map == Map.Internal)
        {
            return ScriptValue.Nil;
        }

        Effects.SendLocationEffect(at.Location, map, id, duration, speed);
        if (SpawnerAudit.ShouldLog("effect", at))
        {
            SpawnerAudit.Action(frame, "effect", at, $"effect {id}");
        }
        return ScriptValue.Nil;
    }

    // ---------- Properties ----------

    /// <summary>
    /// setOn(obj, "Prop.Path", value): writes a property of an object the script holds, with every check an
    /// assignment makes: the deny-list, the script-visible list for the spawner and entry, the [CommandProperty]
    /// write gate, conversion, and the outrank walk (ruling R15).
    /// </summary>
    private static ScriptValue SetOn(ScriptFrame frame, ExpressionNode[] args)
    {
        var subjectValue = args[0].Evaluate(frame);
        var pathText = args[1] is StringLiteralExpression ? null : args[1].EvaluateString(frame);
        var value = args[2].Evaluate(frame);

        // Checked after every argument, so a later argument that deletes the subject leaves nothing to write.
        var subject = subjectValue.Current();
        if (subject.IsNil)
        {
            throw Fail("setOn", "object expected, got nil");
        }

        // Only entities (spec §5.5): the outrank walk and the audit both start from an entity, so a value such as
        // a mobile's Skills would reach its owner's data with neither.
        if (subject.Kind != ScriptValueKind.Entity)
        {
            throw Fail("setOn", $"entity expected, got {subject.TypeName}");
        }

        var path = pathText == null
            ? GetLiteralPath(args)
            : ScriptPropertyPath.Create(SubjectName(args[0]), pathText.Split('.'), PropertyAccess.Write, 0, 0);

        try
        {
            path.Write(subject.Object, value, frame);
        }
        catch (ScriptRuntimeError e)
        {
            throw Fail("setOn", e.Reason);
        }

        return ScriptValue.Nil;
    }

    /// <summary>
    /// A literal path is split and checked when the script compiles: malformed segments and the deny-list
    /// always, and the script-visible list when the subject is the spawner or entry root.
    /// </summary>
    private static string ValidateSetOn(ExpressionNode[] args, ScriptKind kind)
    {
        if (NonEntitySubject(args[0]) is { } subjectError)
        {
            return subjectError;
        }

        if (args[1] is not StringLiteralExpression)
        {
            return null;
        }

        var path = CreateLiteralPath(args);
        _literalPaths.AddOrUpdate(args[1], path);
        return path.CompileError;
    }

    /// <summary>
    /// A subject the compiler can already see is not an entity: a literal, or the bare <c>entry</c> root, whose
    /// properties are written by assignment (<c>entry.Prop = value</c>).
    /// </summary>
    private static string NonEntitySubject(ExpressionNode subject) =>
        subject switch
        {
            NilLiteralExpression or DoubleLiteralExpression or BooleanLiteralExpression or StringLiteralExpression =>
                "the subject must be an entity, not a literal",
            PropertyAccessExpression { PropertyPath.Count: 0, ObjectName: "entry" } =>
                "the subject must be an entity; write entry properties by assignment (entry.Prop = value)",
            _ => null
        };

    private static ScriptPropertyPath GetLiteralPath(ExpressionNode[] args)
    {
        if (!_literalPaths.TryGetValue(args[1], out var path))
        {
            path = CreateLiteralPath(args);
            _literalPaths.AddOrUpdate(args[1], path);
        }

        return path;
    }

    private static ScriptPropertyPath CreateLiteralPath(ExpressionNode[] args)
    {
        var literal = (StringLiteralExpression)args[1];
        return ScriptPropertyPath.Create(
            SubjectName(args[0]),
            literal.Value.Split('.'),
            PropertyAccess.Write,
            literal.Line,
            literal.Column
        );
    }

    /// <summary>
    /// The name a setOn subject is shown by. A bare <c>spawner</c> or <c>entry</c> root keeps its name, so its
    /// path binds to the script-visible list; anything else resolves on its runtime type.
    /// </summary>
    private static string SubjectName(ExpressionNode subject) =>
        subject switch
        {
            PropertyAccessExpression { PropertyPath.Count: 0 } root => root.ObjectName,
            LocalExpression local                                    => local.Name,
            _                                                        => "object"
        };

    // ---------- Argument checks ----------

    private static ScriptActionError Fail(string name, string reason) => new($"'{name}': {reason}");

    private static ModernSpawner RequireSpawner(string name, ScriptFrame frame) =>
        frame.Spawner is { Deleted: false } spawner ? spawner : throw Fail(name, "no spawner");

    /// <summary>The value as a live mobile; nil, a deleted entity or any other value fails.</summary>
    private static Mobile RequireMobile(string name, in ScriptValue value)
    {
        var current = value.Current();
        return current.Object switch
        {
            Mobile mobile => mobile,
            _             => throw Fail(name, $"mobile expected, got {current.TypeName}")
        };
    }

    /// <summary>Ruling R15: the subject, or the mobile holding it, must not outrank the script level.</summary>
    private static void RequireNotOutranked(string name, object subject)
    {
        if (ScriptAccessGuard.Outranks(subject))
        {
            throw Fail(name, ScriptAccessGuard.OutranksMessage);
        }
    }

    private static int RequireSubgroup(string name, double value) => RequireInt(name, "subgroup", value, 0);

    /// <summary>A whole number from <paramref name="min" /> up to <see cref="int.MaxValue" />.</summary>
    private static int RequireInt(string name, string what, double value, int min)
    {
        if (double.IsNaN(value) || value != Math.Floor(value) || value < min || value > int.MaxValue)
        {
            throw Fail(name, $"{what} must be a whole number of at least {min}, got {ScriptValue.FormatNumber(value)}");
        }

        return (int)value;
    }
}
