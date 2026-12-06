using System;
using System.Collections.Generic;
using System.Reflection;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Items;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// The function table scripts bind against at compile time (spec §5.3, §5.4). Names are case-sensitive, as in
/// Lua. The pure built-ins register themselves when the table is first used, so compiling needs no
/// <c>Configure</c>; <see cref="Register" /> adds further functions, such as the actions, from <c>Configure</c>.
/// </summary>
public static class ScriptFunctions
{
    private const int DefaultNearbyRange = 20;

    private static readonly Dictionary<string, ScriptFunction> _functions = CreateBuiltIns();

    // Item type names resolved by hasItem and carries, misses included, so a lookup searches assemblies once.
    private static readonly Dictionary<string, Type> _typeCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Finds a function by its exact name. For compile time only; run time holds bound functions.</summary>
    public static bool TryGet(string name, out ScriptFunction fn) => _functions.TryGetValue(name, out fn);

    /// <summary>Adds a function. Registering a name that is already taken throws.</summary>
    public static void Register(ScriptFunction fn)
    {
        ArgumentNullException.ThrowIfNull(fn);

        if (!_functions.TryAdd(fn.Name, fn))
        {
            throw new InvalidOperationException($"A script function named '{fn.Name}' is already registered.");
        }
    }

    /// <summary>Removes a function a test registered. Scripts already compiled keep their binding.</summary>
    internal static void UnregisterForTests(string name) => _functions.Remove(name);

    private static Dictionary<string, ScriptFunction> CreateBuiltIns()
    {
        var functions = new Dictionary<string, ScriptFunction>(StringComparer.Ordinal);

        // Numbers
        AddPure(functions, "random", 2, 2, ScriptValueKind.Number, Random);
        AddPure(functions, "gameHour", 0, 0, ScriptValueKind.Number, GameHour);
        AddPure(functions, "gameMinute", 0, 0, ScriptValueKind.Number, GameMinute);
        AddPure(functions, "playersNearby", 0, 1, ScriptValueKind.Number, PlayersNearby);
        AddPure(functions, "mobilesNearby", 0, 1, ScriptValueKind.Number, MobilesNearby);
        AddPure(functions, "min", 2, ScriptFunction.Variadic, ScriptValueKind.Number, Min);
        AddPure(functions, "max", 2, ScriptFunction.Variadic, ScriptValueKind.Number, Max);
        AddPure(functions, "abs", 1, 1, ScriptValueKind.Number, Abs);
        AddPure(functions, "floor", 1, 1, ScriptValueKind.Number, Floor);
        AddPure(functions, "ceiling", 1, 1, ScriptValueKind.Number, Ceiling);
        AddPure(functions, "round", 1, 1, ScriptValueKind.Number, Round);
        AddPure(functions, "length", 1, 1, ScriptValueKind.Number, Length);

        // Booleans
        AddPure(functions, "isNight", 0, 0, ScriptValueKind.Boolean, IsNight);
        AddPure(functions, "isDay", 0, 0, ScriptValueKind.Boolean, IsDay);
        AddPure(functions, "hasItem", 2, 2, ScriptValueKind.Boolean, HasItem);
        AddPure(functions, "hasSkill", 3, 3, ScriptValueKind.Boolean, HasSkill);
        AddPure(functions, "inRegion", 1, 1, ScriptValueKind.Boolean, InRegion);
        AddPure(functions, "chance", 1, 1, ScriptValueKind.Boolean, Chance);
        AddPure(functions, "carries", 2, 3, ScriptValueKind.Boolean, Carries);

        // Strings
        AddPure(functions, "lower", 1, 1, ScriptValueKind.String, Lower);
        AddPure(functions, "upper", 1, 1, ScriptValueKind.String, Upper);
        AddPure(functions, "randomName", 1, 1, ScriptValueKind.String, RandomName);

        // Other values
        AddPure(functions, "randomFrom", 1, ScriptFunction.Variadic, ScriptValueKind.Nil, RandomFrom);
        AddPure(functions, "minutes", 1, 1, ScriptValueKind.Other, Minutes);
        AddPure(functions, "seconds", 1, 1, ScriptValueKind.Other, Seconds);

        return functions;
    }

    private static void AddPure(
        Dictionary<string, ScriptFunction> functions, string name, int minArgs, int maxArgs, ScriptValueKind resultKind,
        Func<ScriptFrame, ExpressionNode[], ScriptValue> invoke
    ) => functions.Add(name, new ScriptFunction(name, minArgs, maxArgs, true, ScriptKindMask.All, resultKind, invoke));

    /// <summary>random(min, max): a random integer from min to max, inclusive.</summary>
    private static ScriptValue Random(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(Utility.RandomMinMax((int)args[0].EvaluateNumber(frame), (int)args[1].EvaluateNumber(frame)));

    /// <summary>randomFrom(a, b, ...): one of its arguments, picked at random; only that one is evaluated.</summary>
    private static ScriptValue RandomFrom(ScriptFrame frame, ExpressionNode[] args) =>
        args[Utility.Random(args.Length)].Evaluate(frame);

    /// <summary>chance(p): true with probability p, so chance(0) is never true and chance(1) always is.</summary>
    private static ScriptValue Chance(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(Utility.RandomDouble() < args[0].EvaluateNumber(frame));

    /// <summary>isNight(): whether the game hour at the spawner is from 20:00 to before 06:00.</summary>
    private static ScriptValue IsNight(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(GetGameHour(frame) is >= 20 or < 6);

    /// <summary>isDay(): whether the game hour at the spawner is from 06:00 to before 20:00.</summary>
    private static ScriptValue IsDay(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(GetGameHour(frame) is >= 6 and < 20);

    /// <summary>gameHour(): the game hour at the spawner, 0-23.</summary>
    private static ScriptValue GameHour(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.From(GetGameHour(frame));

    /// <summary>gameMinute(): the game minute at the spawner, 0-59.</summary>
    private static ScriptValue GameMinute(ScriptFrame frame, ExpressionNode[] args)
    {
        var spawner = frame.Spawner;
        Clock.GetTime(spawner?.Map ?? Map.Felucca, spawner?.X ?? 0, spawner?.Y ?? 0, out int _, out int minute);
        return ScriptValue.From(minute);
    }

    private static int GetGameHour(ScriptFrame frame)
    {
        var spawner = frame.Spawner;
        Clock.GetTime(spawner?.Map ?? Map.Felucca, spawner?.X ?? 0, spawner?.Y ?? 0, out int hour, out int _);
        return hour;
    }

    /// <summary>playersNearby([range]): living, visible players within range of the spawner (default 20).</summary>
    private static ScriptValue PlayersNearby(ScriptFrame frame, ExpressionNode[] args)
    {
        var range = args.Length > 0 ? (int)args[0].EvaluateNumber(frame) : DefaultNearbyRange;
        var spawner = frame.Spawner;

        if (spawner?.Map == null || spawner.Map == Map.Internal)
        {
            return ScriptValue.From(0);
        }

        var count = 0;
        foreach (var mob in spawner.Map.GetMobilesInRange(spawner.Location, range))
        {
            if (mob.Player && mob.Alive && !mob.Hidden)
            {
                count++;
            }
        }

        return ScriptValue.From(count);
    }

    /// <summary>mobilesNearby([range]): living mobiles within range of the spawner (default 20).</summary>
    private static ScriptValue MobilesNearby(ScriptFrame frame, ExpressionNode[] args)
    {
        var range = args.Length > 0 ? (int)args[0].EvaluateNumber(frame) : DefaultNearbyRange;
        var spawner = frame.Spawner;

        if (spawner?.Map == null || spawner.Map == Map.Internal)
        {
            return ScriptValue.From(0);
        }

        var count = 0;
        foreach (var mob in spawner.Map.GetMobilesInRange(spawner.Location, range))
        {
            if (mob.Alive)
            {
                count++;
            }
        }

        return ScriptValue.From(count);
    }

    /// <summary>hasItem(mobile, itemType): whether the mobile's backpack holds an item of the type.</summary>
    private static ScriptValue HasItem(ScriptFrame frame, ExpressionNode[] args)
    {
        var mobileRef = args[0].Evaluate(frame).Object;
        var itemTypeName = args[1].EvaluateString(frame);

        if (mobileRef is not Mobile mobile || string.IsNullOrEmpty(itemTypeName))
        {
            return ScriptValue.False;
        }

        var itemType = FindType(itemTypeName);
        return ScriptValue.From(itemType != null && mobile.Backpack?.FindItemByType(itemType) != null);
    }

    /// <summary>
    /// carries(mobile, itemType [, name]): whether the mobile wears, or has anywhere in its backpack, an item of
    /// the type and, when given, of exactly that name. The XmlSpawner carried-item test (spec §5.3).
    /// </summary>
    private static ScriptValue Carries(ScriptFrame frame, ExpressionNode[] args)
    {
        var mobileRef = args[0].Evaluate(frame).Object;
        var itemTypeName = args[1].EvaluateString(frame);
        var name = args.Length > 2 ? args[2].EvaluateString(frame) : null;

        if (mobileRef is not Mobile mobile || string.IsNullOrEmpty(itemTypeName))
        {
            return ScriptValue.False;
        }

        var itemType = FindType(itemTypeName);
        if (itemType == null)
        {
            return ScriptValue.False;
        }

        var equipped = mobile.Items;
        for (var i = 0; i < equipped.Count; i++)
        {
            if (IsCarriedMatch(equipped[i], itemType, name))
            {
                return ScriptValue.True;
            }
        }

        var pack = mobile.Backpack;
        if (pack == null)
        {
            return ScriptValue.False;
        }

        foreach (var item in pack.FindItems())
        {
            if (IsCarriedMatch(item, itemType, name))
            {
                return ScriptValue.True;
            }
        }

        return ScriptValue.False;
    }

    private static bool IsCarriedMatch(Item item, Type itemType, string name) =>
        itemType.IsInstanceOfType(item) && (name == null || item.Name == name);

    /// <summary>hasSkill(mobile, skillName, minValue): whether the mobile's skill is at least the value.</summary>
    private static ScriptValue HasSkill(ScriptFrame frame, ExpressionNode[] args)
    {
        var mobileRef = args[0].Evaluate(frame).Object;
        var skillName = args[1].EvaluateString(frame);
        var minValue = args[2].EvaluateNumber(frame);

        if (mobileRef is not Mobile mobile || string.IsNullOrEmpty(skillName)
            || !Enum.TryParse<SkillName>(skillName, true, out var skill))
        {
            return ScriptValue.False;
        }

        return ScriptValue.From(mobile.Skills[skill].Value >= minValue);
    }

    /// <summary>inRegion(regionName): whether the spawner is in a region, or a parent region, whose name contains it.</summary>
    private static ScriptValue InRegion(ScriptFrame frame, ExpressionNode[] args)
    {
        var regionName = args[0].EvaluateString(frame);
        var spawner = frame.Spawner;

        if (spawner?.Map == null || string.IsNullOrEmpty(regionName))
        {
            return ScriptValue.False;
        }

        for (var region = Region.Find(spawner.Location, spawner.Map); region != null; region = region.Parent)
        {
            if (region.Name?.Contains(regionName, StringComparison.OrdinalIgnoreCase) == true)
            {
                return ScriptValue.True;
            }
        }

        return ScriptValue.False;
    }

    private static ScriptValue Min(ScriptFrame frame, ExpressionNode[] args)
    {
        var result = args[0].EvaluateNumber(frame);
        for (var i = 1; i < args.Length; i++)
        {
            result = Math.Min(result, args[i].EvaluateNumber(frame));
        }

        return ScriptValue.From(result);
    }

    private static ScriptValue Max(ScriptFrame frame, ExpressionNode[] args)
    {
        var result = args[0].EvaluateNumber(frame);
        for (var i = 1; i < args.Length; i++)
        {
            result = Math.Max(result, args[i].EvaluateNumber(frame));
        }

        return ScriptValue.From(result);
    }

    private static ScriptValue Abs(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(Math.Abs(args[0].EvaluateNumber(frame)));

    private static ScriptValue Floor(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(Math.Floor(args[0].EvaluateNumber(frame)));

    private static ScriptValue Ceiling(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(Math.Ceiling(args[0].EvaluateNumber(frame)));

    private static ScriptValue Round(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(Math.Round(args[0].EvaluateNumber(frame)));

    private static ScriptValue Length(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(args[0].EvaluateString(frame).Length);

    private static ScriptValue Lower(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(args[0].EvaluateString(frame).ToLowerInvariant());

    private static ScriptValue Upper(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(args[0].EvaluateString(frame).ToUpperInvariant());

    /// <summary>randomName(type): a random name from the named name list, or "" when there is no such list.</summary>
    private static ScriptValue RandomName(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(NameList.RandomName(args[0].EvaluateString(frame)));

    /// <summary>minutes(n): a TimeSpan of n minutes.</summary>
    private static ScriptValue Minutes(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.FromObject(TimeSpan.FromMinutes(args[0].EvaluateNumber(frame)));

    /// <summary>seconds(n): a TimeSpan of n seconds.</summary>
    private static ScriptValue Seconds(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.FromObject(TimeSpan.FromSeconds(args[0].EvaluateNumber(frame)));

    /// <summary>
    /// Finds an item or mobile type by name, trying the Server, Server.Items and Server.Mobiles namespaces and
    /// then every loaded assembly. Results, misses included, are cached.
    /// </summary>
    private static Type FindType(string typeName)
    {
        if (_typeCache.TryGetValue(typeName, out var cached))
        {
            return cached;
        }

        var type = FindTypeIn(null, typeName);
        if (type == null)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = FindTypeIn(assembly, typeName);
                if (type != null)
                {
                    break;
                }
            }
        }

        _typeCache[typeName] = type;
        return type;
    }

    private static Type FindTypeIn(Assembly assembly, string typeName) =>
        GetType(assembly, $"Server.{typeName}") ??
        GetType(assembly, $"Server.Items.{typeName}") ??
        GetType(assembly, $"Server.Mobiles.{typeName}") ??
        GetType(assembly, typeName);

    private static Type GetType(Assembly assembly, string fullName) =>
        assembly == null ? Type.GetType(fullName) : assembly.GetType(fullName);
}
