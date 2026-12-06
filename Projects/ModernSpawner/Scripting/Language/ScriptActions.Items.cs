using System;
using Server.Collections;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Items;
using Server.Mobiles;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// The item and mobile actions: <c>add</c>, <c>equip</c>, <c>give</c>, <c>take</c>, <c>freeze</c> and
/// <c>delete</c>. Items are created through <see cref="ScriptItemFactory" /> at
/// <see cref="ModernSpawnerAccess.ScriptLevel" />, and an item that cannot be placed is deleted again.
/// </summary>
public static partial class ScriptActions
{
    /// <summary>The longest freeze a script may apply, in seconds.</summary>
    public const int MaxFreezeSeconds = 3600;

    /// <summary>
    /// add(container, type [, props]): creates the item, applies props, and puts it in the mobile's backpack or
    /// in the container. Returns the item.
    /// </summary>
    private static ScriptValue Add(ScriptFrame frame, ExpressionNode[] args)
    {
        var destinationValue = args[0].Evaluate(frame);
        ReadCreateArguments(frame, args, out var typeName, out var props);

        // Checked after every argument, so a later argument that deletes the destination leaves no orphan item.
        var destination = destinationValue.Current();

        var container = destination.Object switch
        {
            Mobile mobile => mobile.Backpack ?? throw Fail("add", "the mobile has no backpack"),
            Container c   => c,
            _             => throw Fail("add", $"mobile or container expected, got {destination.TypeName}")
        };

        RequireNotOutranked("add", destination.Object);

        var item = CreateItem("add", typeName, props);
        Place("add", item, container, null);
        var addSubject = (IEntity)destination.Object;
        if (SpawnerAudit.ShouldLog("add", addSubject))
        {
            SpawnerAudit.Action(frame, "add", addSubject, DescribeCreated(item, typeName, props));
        }

        return ScriptValue.FromObject(item);
    }

    /// <summary>equip(mobile, type [, props]): creates the item, applies props, and equips it. Returns the item.</summary>
    private static ScriptValue Equip(ScriptFrame frame, ExpressionNode[] args)
    {
        var subject = args[0].Evaluate(frame);
        ReadCreateArguments(frame, args, out var typeName, out var props);

        var mobile = RequireMobile("equip", subject);
        RequireNotOutranked("equip", mobile);

        var item = CreateItem("equip", typeName, props);
        bool equipped;
        try
        {
            equipped = mobile.EquipItem(item);
        }
        catch (Exception e)
        {
            item.Delete();
            throw Fail("equip", $"equipping '{item.GetType().Name}' failed: {e.Message}");
        }

        if (!equipped)
        {
            item.Delete();
            throw Fail("equip", $"'{item.GetType().Name}' cannot be equipped on this mobile");
        }

        if (SpawnerAudit.ShouldLog("equip", mobile))
        {
            SpawnerAudit.Action(frame, "equip", mobile, DescribeCreated(item, typeName, props));
        }

        return ScriptValue.FromObject(item);
    }

    /// <summary>
    /// give(mobile, type [, props]): creates the item, applies props, and puts it in the mobile's backpack, or at
    /// its feet when there is no room. Returns the item, or nil when it stacked onto one already in the pack.
    /// </summary>
    private static ScriptValue Give(ScriptFrame frame, ExpressionNode[] args)
    {
        var subject = args[0].Evaluate(frame);
        ReadCreateArguments(frame, args, out var typeName, out var props);

        var mobile = RequireMobile("give", subject);
        RequireNotOutranked("give", mobile);

        var item = CreateItem("give", typeName, props);
        Place("give", item, null, mobile);
        if (SpawnerAudit.ShouldLog("give", mobile))
        {
            SpawnerAudit.Action(frame, "give", mobile, DescribeCreated(item, typeName, props));
        }

        return ScriptValue.FromObject(item);
    }

    private static void GiveTo(Mobile mobile, Item item)
    {
        var pack = mobile.Backpack;
        if (pack?.TryDropItem(mobile, item, false) == true)
        {
            return;
        }

        var map = mobile.Map;
        if (map == null || map == Map.Internal)
        {
            throw Fail("give", "the backpack is full and the mobile is not in the world");
        }

        item.MoveToWorld(mobile.Location, map);
    }

    /// <summary>
    /// take(mobile, itemType [, name [, amount]]): consumes up to <c>amount</c> (default 1) of the matching items in
    /// the mobile's backpack, by type and, when given, by exact name. Returns how many were taken.
    /// </summary>
    private static ScriptValue Take(ScriptFrame frame, ExpressionNode[] args)
    {
        var subject = args[0].Evaluate(frame);
        var typeName = args[1].EvaluateString(frame);
        var nameValue = args.Length > 2 ? args[2].Evaluate(frame) : ScriptValue.Nil;
        var amount = args.Length > 3 ? RequireInt("take", "amount", args[3].EvaluateNumber(frame), 1) : 1;

        var mobile = RequireMobile("take", subject);
        var type = ResolveItemType(typeName) ?? throw Fail("take", $"unknown item type '{typeName}'");

        string name = null;
        if (!nameValue.IsNil)
        {
            name = nameValue.Kind == ScriptValueKind.String
                ? (string)nameValue.Object
                : throw Fail("take", $"name must be a string or nil, got {nameValue.TypeName}");
        }

        RequireNotOutranked("take", mobile);

        var pack = mobile.Backpack;
        if (pack == null)
        {
            if (SpawnerAudit.ShouldLog("take", mobile))
            {
                SpawnerAudit.Action(frame, "take", mobile, $"{typeName} name {name ?? "any"} amount {amount}: took 0");
            }

            return ScriptValue.From(0);
        }

        // Collected first: consuming an item changes the containers being searched.
        using var matches = PooledRefList<Item>.Create();
        foreach (var item in pack.FindItems())
        {
            if (type.IsInstanceOfType(item) && (name == null || item.Name == name))
            {
                matches.Add(item);
            }
        }

        var taken = 0;
        for (var i = 0; i < matches.Count && taken < amount; i++)
        {
            var item = matches[i];
            if (item.Deleted)
            {
                continue;
            }

            var count = Math.Min(item.Amount, amount - taken);
            item.Consume(count);
            taken += count;
        }

        if (SpawnerAudit.ShouldLog("take", mobile))
        {
            SpawnerAudit.Action(frame, "take", mobile, $"{typeName} name {name ?? "any"} amount {amount}: took {taken}");
        }

        return ScriptValue.From(taken);
    }

    /// <summary>A literal item type in take() must name an item type.</summary>
    private static string ValidateTake(ExpressionNode[] args, ScriptKind kind) =>
        args[1] is StringLiteralExpression literal && ResolveItemType(literal.Value) == null
            ? $"unknown item type '{literal.Value}'"
            : null;

    private static Type ResolveItemType(string typeName)
    {
        var type = string.IsNullOrWhiteSpace(typeName) ? null : AssemblyHandler.FindTypeByName(typeName);
        return type != null && typeof(Item).IsAssignableFrom(type) ? type : null;
    }

    /// <summary>
    /// freeze(mobile, seconds): freezes the mobile and thaws it after the time, through ModernUO's
    /// <see cref="Mobile.Freeze" />, whose <c>Timer.StartTimer</c> token is cancelled when the mobile is deleted,
    /// so the thaw never runs on a deleted mobile. A mobile already frozen, by staff or an earlier freeze, is left
    /// as it is and keeps its own thaw. More than <see cref="MaxFreezeSeconds" /> fails.
    /// </summary>
    private static ScriptValue Freeze(ScriptFrame frame, ExpressionNode[] args)
    {
        var subject = args[0].Evaluate(frame);
        var seconds = args[1].EvaluateNumber(frame);

        var mobile = RequireMobile("freeze", subject);
        if (double.IsNaN(seconds) || seconds <= 0)
        {
            throw Fail("freeze", $"seconds must be more than 0, got {ScriptValue.FormatNumber(seconds)}");
        }

        if (seconds > MaxFreezeSeconds)
        {
            throw Fail("freeze", $"freeze capped at {MaxFreezeSeconds} seconds, got {ScriptValue.FormatNumber(seconds)}");
        }

        RequireNotOutranked("freeze", mobile);

        mobile.Freeze(TimeSpan.FromSeconds(seconds));
        if (SpawnerAudit.ShouldLog("freeze", mobile))
        {
            SpawnerAudit.Action(frame, "freeze", mobile, $"{ScriptValue.FormatNumber(seconds)} seconds");
        }

        return ScriptValue.Nil;
    }

    /// <summary>delete(obj): deletes an item or a non-player mobile. A player, and the running spawner, fail.</summary>
    private static ScriptValue Delete(ScriptFrame frame, ExpressionNode[] args)
    {
        var subject = args[0].Evaluate(frame).Current();

        switch (subject.Object)
        {
            case Mobile mobile:
                {
                    if (mobile is PlayerMobile || mobile.Player)
                    {
                        throw Fail("delete", "players cannot be deleted");
                    }

                    RequireNotOutranked("delete", mobile);
                    mobile.Delete();
                    SpawnerAudit.Action(frame, "delete", mobile, "mobile deleted");
                    break;
                }
            case Item item:
                {
                    if (item == frame.Spawner)
                    {
                        throw Fail("delete", "a spawner cannot delete itself from its own script");
                    }

                    RequireNotOutranked("delete", item);
                    item.Delete();
                    SpawnerAudit.Action(frame, "delete", item, "item deleted");
                    break;
                }
            default:
                {
                    throw Fail("delete", $"item or mobile expected, got {subject.TypeName}");
                }
        }

        return ScriptValue.Nil;
    }

    /// <summary>
    /// A literal type in add/equip/give must be an item constructible at the script level, and a literal props
    /// string must split into pairs that pass the deny-list and, when the type is literal too, resolve and convert.
    /// </summary>
    private static string ValidateCreate(ExpressionNode[] args, ScriptKind kind)
    {
        var level = ModernSpawnerAccess.ScriptLevel;
        Type type = null;

        if (args[1] is StringLiteralExpression typeLiteral &&
            !ScriptItemFactory.TryResolveType(typeLiteral.Value, level, out type, out var typeError))
        {
            return typeError;
        }

        if (args.Length > 2 && args[2] is StringLiteralExpression propsLiteral &&
            !ScriptItemFactory.TryValidateProps(type, propsLiteral.Value, level, out var propsError))
        {
            return propsError;
        }

        return null;
    }

    private static string DescribeCreated(Item item, string typeName, string props) =>
        props == null ? $"{typeName} -> {item.Serial}" : $"{typeName} '{props}' -> {item.Serial}";

    private static void ReadCreateArguments(ScriptFrame frame, ExpressionNode[] args, out string typeName, out string props)
    {
        typeName = args[1].EvaluateString(frame);
        props = args.Length > 2 ? args[2].EvaluateString(frame) : null;
    }

    private static Item CreateItem(string name, string typeName, string props)
    {
        var level = ModernSpawnerAccess.ScriptLevel;
        if (!ScriptItemFactory.TryResolveType(typeName, level, out var type, out var error) ||
            !ScriptItemFactory.TryCreate(type, props, level, out var item, out error))
        {
            throw Fail(name, error);
        }

        return item;
    }

    /// <summary>
    /// Places a new item in <paramref name="container" />, or gives it to <paramref name="recipient" />. If placing
    /// it fails, the item is deleted and the action fails.
    /// </summary>
    private static void Place(string name, Item item, Container container, Mobile recipient)
    {
        try
        {
            if (container != null)
            {
                container.DropItem(item);
            }
            else
            {
                GiveTo(recipient, item);
            }
        }
        catch (ScriptActionError)
        {
            item.Delete();
            throw;
        }
        catch (Exception e)
        {
            item.Delete();
            throw Fail(name, $"placing '{item.GetType().Name}' failed: {e.Message}");
        }
    }
}
