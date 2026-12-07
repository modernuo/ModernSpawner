namespace Server.Engines.ModernSpawner.Positioning;

/// <summary>
/// What a parsed positioning rule sees for one spawn. A struct passed by reference, so asking a rule for a
/// position allocates nothing.
/// </summary>
public readonly struct PositioningContext
{
    /// <summary>How many random tries a rule makes before it gives up.</summary>
    public const int MaxAttempts = 20;

    public PositioningContext(
        ModernSpawner spawner, ModernSpawnerEntry entry, ISpawnable spawned, Map map, Mobile triggeringMobile
    )
    {
        Spawner = spawner;
        Entry = entry;
        Spawned = spawned;
        Map = map;
        TriggeringMobile = triggeringMobile;
    }

    /// <summary>The spawner asking for a position.</summary>
    public ModernSpawner Spawner { get; }

    /// <summary>The entry being spawned from.</summary>
    public ModernSpawnerEntry Entry { get; }

    /// <summary>The entity being placed.</summary>
    public ISpawnable Spawned { get; }

    /// <summary>The map to place it on.</summary>
    public Map Map { get; }

    /// <summary>The mobile whose event started the cycle in flight, or null.</summary>
    public Mobile TriggeringMobile { get; }
}
