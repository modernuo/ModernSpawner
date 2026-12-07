namespace Server.Engines.ModernSpawner.Behaviors;

/// <summary>
/// A developer-written behaviour a spawner attaches by name (Tier 2). Declare one with
/// <see cref="SpawnerBehaviorAttribute" /> and a public parameterless constructor; each attached spawner gets its
/// own instance. Public instance methods marked <see cref="ScriptFunctionAttribute" /> become script functions
/// that scripts compiled for this behaviour can call. Every callback is empty by default.
/// </summary>
public abstract class SpawnerBehavior
{
    /// <summary>The spawner this instance is attached to.</summary>
    public ModernSpawner Spawner { get; internal set; }

    /// <summary>
    /// Reads the behaviour's settings when it is attached or its settings are edited. False with an
    /// <paramref name="error" /> refuses them.
    /// </summary>
    public virtual bool TryConfigure(BehaviorSettings settings, out string error)
    {
        error = null;
        return true;
    }

    public virtual void OnAttached()
    {
    }

    public virtual void OnDetached()
    {
    }

    public virtual void OnStarted()
    {
    }

    public virtual void OnStopped()
    {
    }

    public virtual void OnDeleted()
    {
    }

    public virtual void OnSpawned(ModernSpawnerEntry entry, ISpawnable spawned)
    {
    }

    public virtual void OnSpawnedDeath(ModernSpawnerEntry entry, ISpawnable spawned, Mobile killer)
    {
    }

    public virtual void OnTriggered(Mobile trigMob)
    {
    }
}
