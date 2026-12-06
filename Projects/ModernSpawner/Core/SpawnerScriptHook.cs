namespace Server.Engines.ModernSpawner;

/// <summary>The four spawner-level script hooks (spec §6.3).</summary>
public enum SpawnerScriptHook : byte
{
    /// <summary>Runs when the spawner starts.</summary>
    Activate,

    /// <summary>Runs when the spawner stops.</summary>
    Deactivate,

    /// <summary>Runs before a spawn cycle; cancelling or failing vetoes the cycle.</summary>
    BeforeSpawn,

    /// <summary>Runs after an attempted spawn cycle.</summary>
    AfterSpawn
}
