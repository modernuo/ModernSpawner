using System;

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

/// <summary>
/// A set of <see cref="ScriptKind" />s, one bit per kind.
/// </summary>
[Flags]
public enum ScriptKindMask : ushort
{
    None = 0,
    Activate = 1 << (int)ScriptKind.Activate,
    Deactivate = 1 << (int)ScriptKind.Deactivate,
    BeforeSpawn = 1 << (int)ScriptKind.BeforeSpawn,
    AfterSpawn = 1 << (int)ScriptKind.AfterSpawn,
    EntrySpawn = 1 << (int)ScriptKind.EntrySpawn,
    EntryDeath = 1 << (int)ScriptKind.EntryDeath,
    EntryCondition = 1 << (int)ScriptKind.EntryCondition,
    TriggerWhen = 1 << (int)ScriptKind.TriggerWhen,
    All = Activate | Deactivate | BeforeSpawn | AfterSpawn | EntrySpawn | EntryDeath | EntryCondition | TriggerWhen
}

public static class ScriptKindExtensions
{
    /// <summary>The mask holding only <paramref name="kind" />.</summary>
    public static ScriptKindMask ToMask(this ScriptKind kind) => (ScriptKindMask)(1 << (int)kind);

    /// <summary>Whether <paramref name="mask" /> includes <paramref name="kind" />.</summary>
    public static bool Includes(this ScriptKindMask mask, ScriptKind kind) => (mask & kind.ToMask()) != 0;

    /// <summary>Whether scripts of this kind must be pure: no actions, only pure functions (spec §5.2).</summary>
    public static bool IsPure(this ScriptKind kind) => kind is ScriptKind.EntryCondition or ScriptKind.TriggerWhen;
}
