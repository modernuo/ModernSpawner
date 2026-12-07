using System;
using System.Globalization;

namespace Server.Engines.ModernSpawner.Positioning;

/// <summary>The direction a fill rule walks its grid first.</summary>
public enum FillAxis : byte
{
    Row,
    Column
}

/// <summary>
/// Spawns entities at a waypoint item's location.
/// Usage: "waypoint" or "waypoint:WaypointName"
/// </summary>
public class WaypointPositioner : IPositioningRule
{
    public string RuleName => "waypoint";
    public string Description => "Spawns entities at waypoint item locations";

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        rule = new Parsed(string.IsNullOrEmpty(parameters) ? null : parameters);
        error = null;
        return true;
    }

    private sealed class Parsed : ParsedPositioningRule
    {
        private readonly string _waypointName;

        public Parsed(string waypointName) => _waypointName = waypointName;

        public override Point3D GetPosition(in PositioningContext context)
        {
            var spawner = context.Spawner;
            var map = context.Map;

            if (spawner == null || map == null || map == Map.Internal)
            {
                return Point3D.Zero;
            }

            // One pass picks a match uniformly at random (reservoir sampling), so no list is built per spawn.
            Item waypoint = null;
            var matches = 0;
            var searchRange = Math.Max(spawner.HomeRange * 2, 20);

            foreach (var item in map.GetItemsInRange(spawner.Location, searchRange))
            {
                if (IsWaypoint(item, _waypointName) && Utility.Random(++matches) == 0)
                {
                    waypoint = item;
                }
            }

            if (waypoint == null)
            {
                return Point3D.Zero;
            }

            var loc = waypoint.Location;

            // Try to find a spawnable location near the waypoint
            for (var i = 0; i < PositioningContext.MaxAttempts; i++)
            {
                var x = loc.X + Utility.RandomMinMax(-2, 2);
                var y = loc.Y + Utility.RandomMinMax(-2, 2);
                var z = map.GetAverageZ(x, y);

                if (map.CanSpawnMobile(x, y, z))
                {
                    return new Point3D(x, y, z);
                }
            }

            // Fall back to waypoint's exact location
            if (map.CanSpawnMobile(loc.X, loc.Y, loc.Z))
            {
                return loc;
            }

            return Point3D.Zero;
        }

        private static bool IsWaypoint(Item item, string name)
        {
            if (item.Deleted)
            {
                return false;
            }

            // Check by type name
            var typeName = item.GetType().Name;
            if (typeName.Contains("waypoint", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(name))
                {
                    return true;
                }

                return item.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true;
            }

            // Check by item name
            return !string.IsNullOrEmpty(name) && item.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true;
        }
    }
}

/// <summary>
/// Spawns entities at a fixed offset from the spawner.
/// Usage: "relative:x,y" or "relative:x,y,z"
/// </summary>
public class RelativePositioner : IPositioningRule
{
    public string RuleName => "relative";
    public string Description => "Spawns entities at fixed offset from spawner (relative:x,y or relative:x,y,z)";

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        if (!PositioningParameters.TryParsePoint(RuleName, parameters, out var offset, out error))
        {
            rule = null;
            return false;
        }

        rule = new Parsed(offset);
        return true;
    }

    private sealed class Parsed : ParsedPositioningRule
    {
        private readonly Point3D _offset;

        public Parsed(Point3D offset) => _offset = offset;

        public override Point3D GetPosition(in PositioningContext context)
        {
            var spawner = context.Spawner;
            var map = context.Map;

            if (spawner == null || map == null || map == Map.Internal)
            {
                return Point3D.Zero;
            }

            var targetX = spawner.Location.X + _offset.X;
            var targetY = spawner.Location.Y + _offset.Y;
            var targetZ = _offset.Z != 0 ? spawner.Location.Z + _offset.Z : map.GetAverageZ(targetX, targetY);

            // Try exact location first
            if (map.CanSpawnMobile(targetX, targetY, targetZ))
            {
                return new Point3D(targetX, targetY, targetZ);
            }

            // Try nearby locations
            for (var i = 0; i < PositioningContext.MaxAttempts; i++)
            {
                var x = targetX + Utility.RandomMinMax(-1, 1);
                var y = targetY + Utility.RandomMinMax(-1, 1);
                var z = map.GetAverageZ(x, y);

                if (map.CanSpawnMobile(x, y, z))
                {
                    return new Point3D(x, y, z);
                }
            }

            return Point3D.Zero;
        }
    }
}

/// <summary>
/// Spawns entities relative to the triggering mobile's location.
/// Usage: "player_relative:x,y" or "player_relative:x,y,z"
/// </summary>
public class PlayerRelativePositioner : IPositioningRule
{
    public string RuleName => "player_relative";
    public string Description => "Spawns entities relative to triggering player (player_relative:x,y)";

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        if (!PositioningParameters.TryParsePoint(RuleName, parameters, out var offset, out error))
        {
            rule = null;
            return false;
        }

        rule = new Parsed(offset);
        return true;
    }

    private sealed class Parsed : ParsedPositioningRule
    {
        private readonly Point3D _offset;

        public Parsed(Point3D offset) => _offset = offset;

        public override Point3D GetPosition(in PositioningContext context)
        {
            var spawner = context.Spawner;
            var map = context.Map;

            if (spawner == null || map == null || map == Map.Internal)
            {
                return Point3D.Zero;
            }

            // If no triggering mobile, fall back to spawner location
            var baseLoc = context.TriggeringMobile?.Location ?? spawner.Location;

            var targetX = baseLoc.X + _offset.X;
            var targetY = baseLoc.Y + _offset.Y;
            var targetZ = _offset.Z != 0 ? baseLoc.Z + _offset.Z : map.GetAverageZ(targetX, targetY);

            // Validate position is within spawner's allowed range
            var distFromSpawner = Math.Max(
                Math.Abs(targetX - spawner.Location.X),
                Math.Abs(targetY - spawner.Location.Y)
            );

            if (distFromSpawner > spawner.HomeRange * 2)
            {
                return Point3D.Zero;
            }

            if (map.CanSpawnMobile(targetX, targetY, targetZ))
            {
                return new Point3D(targetX, targetY, targetZ);
            }

            // Try nearby locations
            for (var i = 0; i < PositioningContext.MaxAttempts; i++)
            {
                var x = targetX + Utility.RandomMinMax(-2, 2);
                var y = targetY + Utility.RandomMinMax(-2, 2);
                var z = map.GetAverageZ(x, y);

                if (map.CanSpawnMobile(x, y, z))
                {
                    return new Point3D(x, y, z);
                }
            }

            return Point3D.Zero;
        }
    }
}

/// <summary>
/// Spawns entities at absolute world coordinates.
/// Usage: "absolute:x,y,z" or "absolute:x,y"
/// </summary>
public class AbsolutePositioner : IPositioningRule
{
    public string RuleName => "absolute";
    public string Description => "Spawns entities at absolute world coordinates (absolute:x,y,z)";

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        if (!PositioningParameters.TryParsePoint(RuleName, parameters, out var coords, out error))
        {
            rule = null;
            return false;
        }

        // Zero is the "no spot" result, so a rule aimed at it could never place anything.
        if (coords == Point3D.Zero)
        {
            rule = null;
            error = $"The {RuleName} rule cannot target 0,0,0.";
            return false;
        }

        rule = new Parsed(coords);
        return true;
    }

    private sealed class Parsed : ParsedPositioningRule
    {
        private readonly Point3D _coords;

        public Parsed(Point3D coords) => _coords = coords;

        public override Point3D GetPosition(in PositioningContext context)
        {
            var map = context.Map;

            if (map == null || map == Map.Internal)
            {
                return Point3D.Zero;
            }

            var targetX = _coords.X;
            var targetY = _coords.Y;
            var targetZ = _coords.Z != 0 ? _coords.Z : map.GetAverageZ(targetX, targetY);

            if (map.CanSpawnMobile(targetX, targetY, targetZ))
            {
                return new Point3D(targetX, targetY, targetZ);
            }

            // Try nearby locations
            for (var i = 0; i < PositioningContext.MaxAttempts; i++)
            {
                var x = targetX + Utility.RandomMinMax(-2, 2);
                var y = targetY + Utility.RandomMinMax(-2, 2);
                var z = map.GetAverageZ(x, y);

                if (map.CanSpawnMobile(x, y, z))
                {
                    return new Point3D(x, y, z);
                }
            }

            return Point3D.Zero;
        }
    }
}

/// <summary>
/// Spawns entities on a grid across the home range, one cell after another: along rows for
/// <c>row_fill[:spacing]</c>, down columns for <c>column_fill[:spacing]</c>. The next cell is the spawner's own
/// counter for that axis (<see cref="ModernSpawner.NextFillIndex" />), so spawners fill independently and a reset
/// starts over.
/// </summary>
public class FillPositioner : IPositioningRule
{
    private const int DefaultSpacing = 2;

    private readonly FillAxis _axis;

    public FillPositioner(string ruleName, FillAxis axis)
    {
        RuleName = ruleName;
        _axis = axis;
    }

    public string RuleName { get; }

    public string Description => _axis == FillAxis.Row
        ? "Spawns entities in a horizontal row pattern (row_fill or row_fill:spacing)"
        : "Spawns entities in a vertical column pattern (column_fill or column_fill:spacing)";

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        var spacing = DefaultSpacing;
        if (!string.IsNullOrEmpty(parameters) && (!int.TryParse(parameters, NumberStyles.Integer, CultureInfo.InvariantCulture, out spacing) || spacing < 1))
        {
            rule = null;
            error = $"The {RuleName} rule takes a spacing of 1 or more.";
            return false;
        }

        rule = new Parsed(_axis, spacing);
        error = null;
        return true;
    }

    private sealed class Parsed : ParsedPositioningRule
    {
        private readonly FillAxis _axis;
        private readonly int _spacing;

        public Parsed(FillAxis axis, int spacing)
        {
            _axis = axis;
            _spacing = spacing;
        }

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

            var perLine = homeRange * 2 / _spacing + 1;
            // long: a staff-set HomeRange near ushort.MaxValue squares past int and would wrap to zero.
            var cell = (int)(spawner.NextFillIndex(_axis) % ((long)perLine * perLine));
            var along = cell % perLine * _spacing - homeRange;
            var across = cell / perLine * _spacing - homeRange;

            var targetX = spawnerLoc.X + (_axis == FillAxis.Row ? along : across);
            var targetY = spawnerLoc.Y + (_axis == FillAxis.Row ? across : along);
            var targetZ = map.GetAverageZ(targetX, targetY);

            if (map.CanSpawnMobile(targetX, targetY, targetZ))
            {
                return new Point3D(targetX, targetY, targetZ);
            }

            // Try nearby if exact spot is blocked
            for (var i = 0; i < 5; i++)
            {
                var x = targetX + Utility.RandomMinMax(-1, 1);
                var y = targetY + Utility.RandomMinMax(-1, 1);
                var z = map.GetAverageZ(x, y);

                if (map.CanSpawnMobile(x, y, z))
                {
                    return new Point3D(x, y, z);
                }
            }

            return Point3D.Zero;
        }
    }
}

/// <summary>
/// Spawns only on (<c>tiles:id,id</c>) or never on (<c>notiles:id,id</c>) the listed land tile ids, decimal or 0x hex.
/// </summary>
public class TileFilterPositioner : IPositioningRule
{
    private readonly bool _include;

    public TileFilterPositioner(string ruleName, bool include)
    {
        RuleName = ruleName;
        _include = include;
    }

    public string RuleName { get; }

    public string Description => _include
        ? "Spawns only on specific land tile IDs (tiles:id1,id2,id3)"
        : "Avoids spawning on specific land tile IDs (notiles:id1,id2,id3)";

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        if (!PositioningParameters.TryParseTileIds(RuleName, parameters, out var ids, out error))
        {
            rule = null;
            return false;
        }

        rule = new Parsed(ids, _include);
        return true;
    }

    private sealed class Parsed : ParsedPositioningRule
    {
        private readonly int[] _tileIds;
        private readonly bool _include;

        public Parsed(int[] tileIds, bool include)
        {
            _tileIds = tileIds;
            _include = include;
        }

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

            // Keeping to a few tile ids rejects more tries than avoiding a few, so it gets twice as many.
            var attempts = _include ? PositioningContext.MaxAttempts * 2 : PositioningContext.MaxAttempts;
            for (var i = 0; i < attempts; i++)
            {
                var x = spawnerLoc.X + (Utility.Random(homeRange * 2 + 1) - homeRange);
                var y = spawnerLoc.Y + (Utility.Random(homeRange * 2 + 1) - homeRange);

                var tileId = map.Tiles.GetLandTile(x, y).ID & TileData.MaxLandValue;

                if (_tileIds.AsSpan().Contains(tileId) == _include)
                {
                    var z = map.GetAverageZ(x, y);
                    if (map.CanSpawnMobile(x, y, z))
                    {
                        return new Point3D(x, y, z);
                    }
                }
            }

            return Point3D.Zero;
        }
    }
}

/// <summary>
/// Spawns entities only on water tiles.
/// Usage: "water"
/// </summary>
public class WaterOnlyPositioner : SimplePositioningRule
{
    public override string RuleName => "water";
    public override string Description => "Spawns entities only on water tiles";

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

        for (var i = 0; i < PositioningContext.MaxAttempts * 2; i++)
        {
            var x = spawnerLoc.X + (Utility.Random(homeRange * 2 + 1) - homeRange);
            var y = spawnerLoc.Y + (Utility.Random(homeRange * 2 + 1) - homeRange);
            var z = spawnerLoc.Z;

            if (IsWaterTile(map, x, y, ref z))
            {
                if (map.CanFit(x, y, z, 16, false, true, false))
                {
                    return new Point3D(x, y, z);
                }
            }
        }

        return Point3D.Zero;
    }

    private static bool IsWaterTile(Map map, int x, int y, ref int z)
    {
        var landTile = map.Tiles.GetLandTile(x, y);

        if ((TileData.LandTable[landTile.ID & TileData.MaxLandValue].Flags & TileFlag.Wet) != 0)
        {
            z = landTile.Z;
            return true;
        }

        foreach (var staticTile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            if (TileData.ItemTable[staticTile.ID & TileData.MaxItemValue].Wet)
            {
                z = staticTile.Z;
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Spawns entities at the location of a specific item by serial, or by type or item name nearby.
/// Usage: "at_item:serial" or "at_item:TypeName"
/// </summary>
public class ItemLocationPositioner : IPositioningRule
{
    public string RuleName => "at_item";
    public string Description => "Spawns at location of specific item (at_item:serial or at_item:TypeName)";

    public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
    {
        if (string.IsNullOrEmpty(parameters))
        {
            rule = null;
            error = "The at_item rule takes an item serial or a type name, such as at_item:Gold.";
            return false;
        }

        rule = Serial.TryParse(parameters, null, out var serial) ? new Parsed(serial, null) : new Parsed(default, parameters);
        error = null;
        return true;
    }

    private sealed class Parsed : ParsedPositioningRule
    {
        private readonly Serial _serial;
        private readonly string _name;

        public Parsed(Serial serial, string name)
        {
            _serial = serial;
            _name = name;
        }

        public override Point3D GetPosition(in PositioningContext context)
        {
            var spawner = context.Spawner;
            var map = context.Map;

            if (spawner == null || map == null || map == Map.Internal)
            {
                return Point3D.Zero;
            }

            Item targetItem = null;

            if (_name == null)
            {
                targetItem = World.FindItem(_serial);
            }
            else
            {
                var searchRange = Math.Max(spawner.HomeRange * 2, 20);

                foreach (var item in map.GetItemsInRange(spawner.Location, searchRange))
                {
                    if (item.GetType().Name.Equals(_name, StringComparison.OrdinalIgnoreCase) ||
                        item.Name?.Contains(_name, StringComparison.OrdinalIgnoreCase) == true)
                    {
                        targetItem = item;
                        break;
                    }
                }
            }

            if (targetItem == null || targetItem.Deleted || targetItem.Map != map)
            {
                return Point3D.Zero;
            }

            var loc = targetItem.Location;

            // Try at item location
            if (map.CanSpawnMobile(loc.X, loc.Y, loc.Z))
            {
                return loc;
            }

            // Try nearby
            for (var i = 0; i < PositioningContext.MaxAttempts; i++)
            {
                var x = loc.X + Utility.RandomMinMax(-2, 2);
                var y = loc.Y + Utility.RandomMinMax(-2, 2);
                var z = map.GetAverageZ(x, y);

                if (map.CanSpawnMobile(x, y, z))
                {
                    return new Point3D(x, y, z);
                }
            }

            return Point3D.Zero;
        }
    }
}
