namespace Server.Engines.ModernSpawner;

/// <summary>The per-entry script hooks (spec §6.3).</summary>
public enum EntryScriptHook : byte
{
    /// <summary>Runs on the spawned entity right after it is placed.</summary>
    Spawn,

    /// <summary>Runs when a spawned creature dies.</summary>
    Death,

    /// <summary>
    /// A pure condition evaluated before every attempt to spawn from the entry; false, a failure or an invalid
    /// source skips the attempt.
    /// </summary>
    Condition
}
