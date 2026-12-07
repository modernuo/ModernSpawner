using System;
using Server.Logging;
using Server.Mobiles;
using Server.Regions;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// The spawn region: a named region that replaces <see cref="Spawner.SpawnBounds" /> as the area this spawner spawns
/// into, as XmlSpawner's <c>RegionName</c> does. Base positioning reads it through the bounds hooks, the area rules
/// through <see cref="RandomAreaPoint" /> and <see cref="AreaRectangles" />.
/// </summary>
public partial class ModernSpawner
{
    private static readonly ILogger RegionLogger = LogFactory.GetLogger(typeof(ModernSpawner));

    /// <summary>Tests set this to capture the unresolved-region warning; it receives the error text.</summary>
    internal static Action<string> RegionWarningTestSink { get; set; }

    // How long a spawn region name that does not resolve waits before it is looked up again: regions can be
    // registered after world load, and a lookup is a scan of every region.
    private const long RegionRetryMs = 60_000;

    private BaseRegion _spawnRegion;
    private long _regionRetryTick;

    /// <summary>The resolved spawn region, or null when none is set or the name does not resolve.</summary>
    public BaseRegion SpawnRegion => _spawnRegion;

    private bool ShouldSerializeSpawnRegionName() => _spawnRegionName != null;

    private bool NormalizeSpawnRegionName(ref string value)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return true;
    }

    private void OnSpawnRegionNameChanged(string oldValue, string newValue) => ResolveSpawnRegion(true);

    /// <summary>Finds a region that can be spawned into by name on a map.</summary>
    internal static bool TryResolveRegion(string name, Map map, out BaseRegion region, out string error)
    {
        region = null;

        if (map == null || map == Map.Internal)
        {
            error = $"The spawner is not on a map, so the region '{name}' cannot be found.";
            return false;
        }

        var found = Region.Find(name, map, true);
        if (found == null)
        {
            error = $"There is no region named '{name}' on {map}.";
            return false;
        }

        if (found is not BaseRegion baseRegion)
        {
            error = $"The region '{name}' cannot be spawned into.";
            return false;
        }

        baseRegion.InitRectangles();
        if (baseRegion.TotalWeight <= 0)
        {
            error = $"The region '{name}' has no area to spawn into.";
            return false;
        }

        region = baseRegion;
        error = null;
        return true;
    }

    private void ResolveSpawnRegion(bool logFailure)
    {
        // A DTO import or a dupe sets the name before the spawner is placed; the map change resolves it then, so
        // there is nothing to report yet.
        if (Map == null || Map == Map.Internal)
        {
            SetSpawnRegion(null);
            return;
        }

        BaseRegion region = null;
        if (_spawnRegionName != null && !TryResolveRegion(_spawnRegionName, Map, out region, out var error))
        {
            // Only a set name, a move or a load logs: the periodic retry would repeat the same line every minute.
            if (logFailure)
            {
                RegionWarningTestSink?.Invoke(error);
                RegionLogger.Warning("Spawner {Serial}: {Error} It spawns in its bounds until the region exists.", Serial, error);
            }

            _regionRetryTick = Core.TickCount;
        }

        SetSpawnRegion(region);
    }

    private void SetSpawnRegion(BaseRegion region)
    {
        if (region == _spawnRegion)
        {
            return;
        }

        _spawnRegion = region;

        // Base positioning caches spots it found in the old area.
        ResetSpawnPositionState();
    }

    /// <summary>
    /// Drops a region that was unregistered and retries a name that did not resolve. Called before each spawn
    /// position is chosen, so it costs a null check or a bool.
    /// </summary>
    private void RefreshSpawnRegion()
    {
        if (_spawnRegion != null)
        {
            if (!_spawnRegion.Registered)
            {
                SetSpawnRegion(null);
                _regionRetryTick = Core.TickCount;
            }

            return;
        }

        if (_spawnRegionName != null && Core.TickCount - _regionRetryTick >= RegionRetryMs)
        {
            ResolveSpawnRegion(false);
        }
    }

    private static Rectangle3D PickRegionRectangle(BaseRegion region)
    {
        var rand = Utility.Random(region.TotalWeight);
        var weights = region.RectangleWeights;

        for (var i = 0; i < weights.Length; i++)
        {
            if (rand < weights[i])
            {
                return region.Rectangles[i];
            }

            rand -= weights[i];
        }

        return region.Rectangles[^1];
    }

    // Disjoint rectangles defeat a spiral scan outward from the spawner, so base positioning skips it in a region.
    protected override bool SupportsSpiralScan => _spawnRegion == null && base.SupportsSpiralScan;

    protected override Rectangle3D GetBoundsForSpawnAttempt() =>
        _spawnRegion != null ? PickRegionRectangle(_spawnRegion) : base.GetBoundsForSpawnAttempt();

    protected override ReadOnlySpan<Rectangle3D> GetAllSpawnBounds() =>
        _spawnRegion != null ? _spawnRegion.Rectangles : base.GetAllSpawnBounds();

    // BaseAI sends a deactivated creature back when it is out of bounds; anywhere in the region is in bounds.
    public override bool IsInSpawnBounds(Point3D location) =>
        _spawnRegion != null ? _spawnRegion.Contains(location) : base.IsInSpawnBounds(location);

    /// <summary>
    /// A uniformly random x,y inside the area this spawner spawns into, for the rules that search it for a spot:
    /// the spawn region when set, else the bounds. With neither, the spawner's own tile.
    /// </summary>
    internal Point2D RandomAreaPoint()
    {
        var bounds = _spawnRegion != null ? PickRegionRectangle(_spawnRegion) : SpawnBounds;
        if (bounds == default)
        {
            return new Point2D(X, Y);
        }

        // End is exclusive, as in base positioning.
        return new Point2D(
            Utility.RandomMinMax(bounds.Start.X, bounds.End.X - 1),
            Utility.RandomMinMax(bounds.Start.Y, bounds.End.Y - 1)
        );
    }

    /// <summary>
    /// The rectangles of the area this spawner spawns into, for rules that list what is in it. With no region and no
    /// bounds, the spawner's own tile.
    /// </summary>
    internal ReadOnlySpan<Rectangle3D> AreaRectangles
    {
        get
        {
            if (_spawnRegion == null && SpawnBounds == default)
            {
                _ownTileBounds = new Rectangle3D(X, Y, Z, 1, 1, 1);
                return new ReadOnlySpan<Rectangle3D>(ref _ownTileBounds);
            }

            return GetAllSpawnBounds();
        }
    }

    // Backing store for AreaRectangles' one-tile span, so it allocates nothing.
    private Rectangle3D _ownTileBounds;

    /// <summary>A creature spawned into a region calls its own spawn point home: the spawner may be far away.</summary>
    private void ApplyRegionHome(ISpawnable spawned)
    {
        if (_spawnRegion != null && !SpawnLocationIsHome && spawned is BaseCreature creature)
        {
            creature.Home = creature.Location;
            creature.HomeMap = creature.Map;
        }
    }
}
