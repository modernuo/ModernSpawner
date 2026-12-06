namespace Server.Engines.ModernSpawner;

/// <summary>
/// The shard's ModernSpawner access settings (spec §5.7), read from <c>modernuo.json</c> through
/// <see cref="ServerConfiguration" />. The fields start at their defaults, so code that runs before
/// <see cref="Configure" /> sees the same levels a fresh configuration file would write.
/// </summary>
public static class ModernSpawnerAccess
{
    public const string OpenKey = "modernSpawner.access.open";
    public const string EditScriptsKey = "modernSpawner.access.editScripts";
    public const string ScriptLevelKey = "modernSpawner.access.scriptLevel";
    public const string AttachBehaviorKey = "modernSpawner.access.attachBehavior";
    public const string ImportExportKey = "modernSpawner.access.importExport";
    public const string LogAllActionsKey = "modernSpawner.audit.logAllActions";
    public const string BroadcastFailuresKey = "modernSpawner.audit.broadcastFailures";

    public const AccessLevel DefaultOpen = AccessLevel.GameMaster;
    public const AccessLevel DefaultEditScripts = AccessLevel.GameMaster;
    public const AccessLevel DefaultScriptLevel = AccessLevel.GameMaster;
    public const AccessLevel DefaultAttachBehavior = AccessLevel.GameMaster;
    public const AccessLevel DefaultImportExport = AccessLevel.Developer;
    public const bool DefaultLogAllActions = false;
    public const bool DefaultBroadcastFailures = true;

    /// <summary>Opening the gumps, the <c>[ModernSpawner</c> command and the context menu.</summary>
    public static AccessLevel Open { get; private set; } = DefaultOpen;

    /// <summary>Saving any Tier-1 script or condition.</summary>
    public static AccessLevel EditScripts { get; private set; } = DefaultEditScripts;

    /// <summary>What scripts may read, write and create (spec §5.6).</summary>
    public static AccessLevel ScriptLevel { get; private set; } = DefaultScriptLevel;

    /// <summary>Setting or clearing a spawner's behaviour.</summary>
    public static AccessLevel AttachBehavior { get; private set; } = DefaultAttachBehavior;

    /// <summary>The import and export commands and gump.</summary>
    public static AccessLevel ImportExport { get; private set; } = DefaultImportExport;

    /// <summary>Whether every script action is audit-logged, not only those that touch players.</summary>
    public static bool LogAllActions { get; private set; } = DefaultLogAllActions;

    /// <summary>Whether a script failure is also broadcast to online staff who can open spawners.</summary>
    public static bool BroadcastFailures { get; private set; } = DefaultBroadcastFailures;

    /// <summary>True when <paramref name="m" /> may open a spawner's gumps (and keep using them).</summary>
    public static bool CanOpen(Mobile m) => m != null && m.AccessLevel >= Open;

    /// <summary>True when <paramref name="m" /> may import or export spawner files.</summary>
    public static bool CanImportExport(Mobile m) => m != null && m.AccessLevel >= ImportExport;

    /// <summary>Reads every setting, writing any that is missing with its default.</summary>
    public static void Configure()
    {
        Open = ServerConfiguration.GetOrUpdateSetting(OpenKey, DefaultOpen);
        EditScripts = ServerConfiguration.GetOrUpdateSetting(EditScriptsKey, DefaultEditScripts);
        ScriptLevel = ServerConfiguration.GetOrUpdateSetting(ScriptLevelKey, DefaultScriptLevel);
        AttachBehavior = ServerConfiguration.GetOrUpdateSetting(AttachBehaviorKey, DefaultAttachBehavior);
        ImportExport = ServerConfiguration.GetOrUpdateSetting(ImportExportKey, DefaultImportExport);
        LogAllActions = ServerConfiguration.GetOrUpdateSetting(LogAllActionsKey, DefaultLogAllActions);
        BroadcastFailures = ServerConfiguration.GetOrUpdateSetting(BroadcastFailuresKey, DefaultBroadcastFailures);
    }

    /// <summary>Sets every level for a test; arguments left out return to their defaults.</summary>
    internal static void SetForTests(
        AccessLevel open = DefaultOpen,
        AccessLevel editScripts = DefaultEditScripts,
        AccessLevel scriptLevel = DefaultScriptLevel,
        AccessLevel attachBehavior = DefaultAttachBehavior,
        AccessLevel importExport = DefaultImportExport,
        bool logAllActions = DefaultLogAllActions,
        bool broadcastFailures = DefaultBroadcastFailures
    )
    {
        Open = open;
        EditScripts = editScripts;
        ScriptLevel = scriptLevel;
        AttachBehavior = attachBehavior;
        ImportExport = importExport;
        LogAllActions = logAllActions;
        BroadcastFailures = broadcastFailures;
    }
}
