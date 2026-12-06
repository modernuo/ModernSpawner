namespace Server.Engines.ModernSpawner;

/// <summary>The two per-entry script hooks (spec §6.3).</summary>
public enum EntryScriptHook : byte
{
    /// <summary>Runs on the spawned entity right after it is placed.</summary>
    Spawn,

    /// <summary>Runs when a spawned creature dies.</summary>
    Death
}
