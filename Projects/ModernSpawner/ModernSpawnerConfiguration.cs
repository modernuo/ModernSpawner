using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Triggers;
using Server.Engines.Spawners;
using Server.Mobiles;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// ModernSpawner configuration and initialization.
/// </summary>
public static class ModernSpawnerConfiguration
{
    /// <summary>
    /// Called during server startup to initialize ModernSpawner systems.
    /// Subscribes the trigger bridge to engine events, then pre-warms the property accessor cache
    /// for common types.
    /// </summary>
    public static void Configure()
    {
        // Shard access settings (modernSpawner.access.*, modernSpawner.audit.*).
        ModernSpawnerAccess.Configure();

        // Skill triggers listen on SkillEvents.SkillUsed; nothing else subscribes for them.
        ModernSpawnerEvents.Configure();

        // Script actions (spec §5.4); the pure built-ins register themselves.
        ScriptActions.Configure();

        // Behaviours register after the actions, so a behaviour function cannot take an action's name.
        SpawnerBehaviors.Configure();

        // Pre-warm the property accessor cache for common types.
        // This eliminates the first-access compilation cost during gameplay.
        // Based on benchmarks, each property compilation takes ~196μs.
        PropertyAccessorCache.PrewarmCache(
            // Core game types - most commonly accessed in scripts
            typeof(Mobile),
            typeof(PlayerMobile),
            typeof(BaseCreature),
            typeof(Item),

            // Spawner types - accessed via spawner/entry references
            typeof(ModernSpawner),
            typeof(ModernSpawnerEntry),

            // Common sub-objects accessed via chained properties
            typeof(Point3D),
            typeof(Skills),
            typeof(Skill)
        );
    }
}
