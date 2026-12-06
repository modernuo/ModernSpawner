namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// The hook a script runs in. It decides which roots are bound and whether actions are allowed.
/// </summary>
public enum ScriptKind : byte
{
    Activate,
    Deactivate,
    BeforeSpawn,
    AfterSpawn,
    EntrySpawn,
    EntryDeath,
    EntryCondition,
    TriggerWhen
}
