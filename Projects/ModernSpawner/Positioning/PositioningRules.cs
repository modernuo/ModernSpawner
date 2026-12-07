using System;
using System.Collections.Generic;
using System.Globalization;

namespace Server.Engines.ModernSpawner.Positioning;

/// <summary>
/// Registry for named positioning rules. An entry's rule text is <c>name</c> or <c>name:parameters</c>;
/// <see cref="TryParse" /> turns it into a <see cref="ParsedPositioningRule" /> once, and the entry keeps that.
/// </summary>
public static class PositioningRules
{
    private static readonly Dictionary<string, IPositioningRule> _rules =
        new(StringComparer.OrdinalIgnoreCase);

    static PositioningRules()
    {
        Register(new NearWaterRule());
        Register(new AvoidWaterRule());
        Register(new CenteredRule());
        Register(new PerimeterRule());

        Register(new WaypointPositioner());
        Register(new RelativePositioner());
        Register(new PlayerRelativePositioner());
        Register(new AbsolutePositioner());
        Register(new FillPositioner("row_fill", FillAxis.Row));
        Register(new FillPositioner("column_fill", FillAxis.Column));
        Register(new TileFilterPositioner("tiles", true));
        Register(new TileFilterPositioner("notiles", false));
        Register(new ItemFilterPositioner("items", true));
        Register(new ItemFilterPositioner("noitems", false));
        Register(new WaterOnlyPositioner());
        Register(new ItemLocationPositioner());
    }

    /// <summary>
    /// Registers a positioning rule.
    /// </summary>
    public static void Register(IPositioningRule rule)
    {
        _rules[rule.RuleName] = rule;
    }

    /// <summary>
    /// Gets a positioning rule by name.
    /// </summary>
    public static IPositioningRule GetRule(string ruleName)
    {
        if (string.IsNullOrEmpty(ruleName))
        {
            return null;
        }

        return _rules.TryGetValue(ruleName, out var rule) ? rule : null;
    }

    /// <summary>
    /// Gets all registered rule names.
    /// </summary>
    public static IEnumerable<string> GetRuleNames() => _rules.Keys;

    /// <summary>
    /// Parses a rule string into rule name and parameters.
    /// Format: "ruleName" or "ruleName:param1,param2"
    /// </summary>
    public static (string ruleName, string parameters) ParseRuleString(string ruleString)
    {
        if (string.IsNullOrEmpty(ruleString))
        {
            return (null, null);
        }

        var colonIndex = ruleString.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex < 0)
        {
            return (ruleString.Trim(), null);
        }

        var ruleName = ruleString[..colonIndex].Trim();
        var parameters = ruleString[(colonIndex + 1)..].Trim();

        return (ruleName, parameters);
    }

    /// <summary>
    /// Parses an entry's rule text. Returns false, with a message for staff, for blank text, an unknown rule name
    /// or parameters the rule refuses.
    /// </summary>
    public static bool TryParse(string ruleText, out ParsedPositioningRule rule, out string error)
    {
        var (ruleName, parameters) = ParseRuleString(ruleText);
        if (string.IsNullOrEmpty(ruleName))
        {
            rule = null;
            error = "No positioning rule name given.";
            return false;
        }

        var named = GetRule(ruleName);
        if (named == null)
        {
            rule = null;
            error = $"Unknown positioning rule '{ruleName}'.";
            return false;
        }

        if (named.TryParse(parameters, out rule, out error) && rule != null)
        {
            return true;
        }

        rule = null;
        error ??= $"The {named.RuleName} rule refused its parameters.";
        return false;
    }
}

/// <summary>Parameter parsing shared by the built-in rules; runs only when a rule is parsed.</summary>
internal static class PositioningParameters
{
    // Fixed by the protocol, not read from TileData: rules are parsed before (and without) client data loading.
    public const int MaxLandId = 0x3FFF;
    public const int MaxItemId = 0xFFFF;

    /// <summary>Reads <c>x,y</c> or <c>x,y,z</c>; a missing z is 0.</summary>
    public static bool TryParsePoint(string ruleName, string parameters, out Point3D point, out string error)
    {
        point = Point3D.Zero;
        Span<int> values = stackalloc int[3];
        var count = 0;
        var rest = parameters.AsSpan();

        while (true)
        {
            var comma = rest.IndexOf(',');
            var part = (comma < 0 ? rest : rest[..comma]).Trim();
            rest = comma < 0 ? default : rest[(comma + 1)..];

            if (count == 3 || !int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out values[count]))
            {
                error = $"The {ruleName} rule takes x,y or x,y,z whole numbers.";
                return false;
            }

            count++;
            if (comma < 0)
            {
                break;
            }
        }

        if (count < 2)
        {
            error = $"The {ruleName} rule takes x,y or x,y,z whole numbers.";
            return false;
        }

        point = new Point3D(values[0], values[1], values[2]);
        error = null;
        return true;
    }

    /// <summary>
    /// Reads a comma-separated list of ids and <c>lo-hi</c> ranges, decimal or 0x hex, each from 0 to
    /// <paramref name="maxId" />.
    /// </summary>
    public static bool TryParseIdRanges(string ruleName, string parameters, int maxId, out IdRanges ranges, out string error)
    {
        ranges = null;
        var rest = parameters.AsSpan();
        var count = rest.Count(',') + 1;
        var pairs = new (int Lo, int Hi)[count];

        for (var i = 0; i < count; i++)
        {
            var comma = rest.IndexOf(',');
            var part = (comma < 0 ? rest : rest[..comma]).Trim();
            rest = comma < 0 ? default : rest[(comma + 1)..];

            // Ids are never negative, so a dash always separates a range.
            var dash = part.IndexOf('-');
            int lo;
            int hi;
            bool ok;
            if (dash < 0)
            {
                ok = TryParseId(part, maxId, out lo);
                hi = lo;
            }
            else
            {
                ok = TryParseId(part[..dash].Trim(), maxId, out lo);
                ok = TryParseId(part[(dash + 1)..].Trim(), maxId, out hi) && ok && lo <= hi;
            }

            if (!ok)
            {
                error = $"The {ruleName} rule takes ids or lo-hi ranges from 0 to 0x{maxId:X}, such as {ruleName}:0x3-0x6,17.";
                return false;
            }

            pairs[i] = (lo, hi);
        }

        ranges = IdRanges.FromPairs(pairs);
        error = null;
        return true;
    }

    private static bool TryParseId(ReadOnlySpan<char> text, int maxId, out int id)
    {
        var ok = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id)
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);

        return ok && id <= maxId;
    }
}

/// <summary>
/// Positioning rule that tries to spawn near water.
/// </summary>
public class NearWaterRule : SimplePositioningRule
{
    public override string RuleName => "near_water";
    public override string Description => "Spawns entities near water tiles";

    public override Point3D GetPosition(in PositioningContext context)
    {
        var spawner = context.Spawner;
        var map = context.Map;

        if (spawner == null || map == null || map == Map.Internal)
        {
            return Point3D.Zero;
        }

        for (var i = 0; i < PositioningContext.MaxAttempts; i++)
        {
            var point = spawner.RandomAreaPoint();
            var x = point.X;
            var y = point.Y;
            var z = map.GetAverageZ(x, y);

            // Check if this position is near water (within 3 tiles)
            if (IsNearWater(map, x, y, 3))
            {
                if (map.CanSpawnMobile(x, y, z))
                {
                    return new Point3D(x, y, z);
                }
            }
        }

        return Point3D.Zero;
    }

    private static bool IsNearWater(Map map, int x, int y, int range)
    {
        for (var dx = -range; dx <= range; dx++)
        {
            for (var dy = -range; dy <= range; dy++)
            {
                var checkX = x + dx;
                var checkY = y + dy;

                var landTile = map.Tiles.GetLandTile(checkX, checkY);
                if ((TileData.LandTable[landTile.ID & TileData.MaxLandValue].Flags & TileFlag.Wet) != 0)
                {
                    return true;
                }

                foreach (var staticTile in map.Tiles.GetStaticAndMultiTiles(checkX, checkY))
                {
                    if (TileData.ItemTable[staticTile.ID & TileData.MaxItemValue].Wet)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }
}

/// <summary>
/// Positioning rule that avoids spawning in or near water.
/// </summary>
public class AvoidWaterRule : SimplePositioningRule
{
    public override string RuleName => "avoid_water";
    public override string Description => "Spawns entities away from water tiles";

    public override Point3D GetPosition(in PositioningContext context)
    {
        var spawner = context.Spawner;
        var map = context.Map;

        if (spawner == null || map == null || map == Map.Internal)
        {
            return Point3D.Zero;
        }

        for (var i = 0; i < PositioningContext.MaxAttempts; i++)
        {
            var point = spawner.RandomAreaPoint();
            var x = point.X;
            var y = point.Y;
            var z = map.GetAverageZ(x, y);

            // Check if position and surrounding area are not water
            if (!HasNearbyWater(map, x, y, 2) && map.CanSpawnMobile(x, y, z))
            {
                return new Point3D(x, y, z);
            }
        }

        return Point3D.Zero;
    }

    private static bool HasNearbyWater(Map map, int x, int y, int range)
    {
        for (var dx = -range; dx <= range; dx++)
        {
            for (var dy = -range; dy <= range; dy++)
            {
                var checkX = x + dx;
                var checkY = y + dy;

                var landTile = map.Tiles.GetLandTile(checkX, checkY);
                if ((TileData.LandTable[landTile.ID & TileData.MaxLandValue].Flags & TileFlag.Wet) != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>
/// Positioning rule that spawns at or very close to the spawner's location.
/// </summary>
public class CenteredRule : SimplePositioningRule
{
    public override string RuleName => "centered";
    public override string Description => "Spawns entities at or very close to spawner location";

    public override Point3D GetPosition(in PositioningContext context)
    {
        var spawner = context.Spawner;
        var map = context.Map;

        if (spawner == null || map == null || map == Map.Internal)
        {
            return Point3D.Zero;
        }

        var spawnerLoc = spawner.Location;

        // Try spawner location first
        if (map.CanSpawnMobile(spawnerLoc.X, spawnerLoc.Y, spawnerLoc.Z))
        {
            return spawnerLoc;
        }

        // Try within 2 tiles
        for (var i = 0; i < 10; i++)
        {
            var x = spawnerLoc.X + Utility.RandomMinMax(-2, 2);
            var y = spawnerLoc.Y + Utility.RandomMinMax(-2, 2);
            var z = map.GetAverageZ(x, y);

            if (map.CanSpawnMobile(x, y, z))
            {
                return new Point3D(x, y, z);
            }
        }

        return Point3D.Zero;
    }
}

/// <summary>
/// Positioning rule that spawns entities around the perimeter of the home range.
/// </summary>
public class PerimeterRule : SimplePositioningRule
{
    public override string RuleName => "perimeter";
    public override string Description => "Spawns entities around the edge of home range";

    public override Point3D GetPosition(in PositioningContext context)
    {
        var spawner = context.Spawner;
        var map = context.Map;

        if (spawner == null || map == null || map == Map.Internal)
        {
            return Point3D.Zero;
        }

        var homeRange = spawner.HomeRange;
        var spawnerLoc = spawner.Location;

        for (var i = 0; i < PositioningContext.MaxAttempts; i++)
        {
            int x, y;

            // Pick a random side of the perimeter
            switch (Utility.Random(4))
            {
                case 0: // Top
                    {
                        x = spawnerLoc.X + Utility.RandomMinMax(-homeRange, homeRange);
                        y = spawnerLoc.Y - homeRange;
                        break;
                    }
                case 1: // Bottom
                    {
                        x = spawnerLoc.X + Utility.RandomMinMax(-homeRange, homeRange);
                        y = spawnerLoc.Y + homeRange;
                        break;
                    }
                case 2:  // Left
                    {
                        x = spawnerLoc.X - homeRange;
                        y = spawnerLoc.Y + Utility.RandomMinMax(-homeRange, homeRange);
                        break;
                    }
                default: // Right
                    {
                        x = spawnerLoc.X + homeRange;
                        y = spawnerLoc.Y + Utility.RandomMinMax(-homeRange, homeRange);
                        break;
                    }
            }

            var z = map.GetAverageZ(x, y);

            if (map.CanSpawnMobile(x, y, z))
            {
                return new Point3D(x, y, z);
            }
        }

        return Point3D.Zero;
    }
}
