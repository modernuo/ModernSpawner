using System;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// The state of one script run: the roots it reads, its locals, and whether it cancelled the spawn.
/// Frames are pooled and reused, so a run allocates nothing for its frame; only the runner constructs them.
/// </summary>
public sealed class ScriptFrame
{
    /// <summary>The most locals one script may declare.</summary>
    public const int MaxLocals = 32;

    public ModernSpawner Spawner { get; private set; }

    public ModernSpawnerEntry Entry { get; private set; }

    public IEntity Target { get; private set; }

    public Mobile TrigMob { get; private set; }

    public ScriptKind Kind { get; private set; }

    /// <summary>The script this frame runs, or null when it evaluates a bare expression.</summary>
    public CompiledScript Script { get; private set; }

    /// <summary>Local slots, preallocated at <see cref="MaxLocals" />; the first <see cref="LocalCount" /> are live.</summary>
    public ScriptValue[] Locals { get; } = new ScriptValue[MaxLocals];

    /// <summary>How many local slots the running script uses.</summary>
    public int LocalCount { get; private set; }

    /// <summary>Set by a script to cancel the spawn it runs for.</summary>
    public bool Cancelled { get; set; }

    internal ScriptFrame()
    {
    }

    /// <summary>Binds the frame to a run of <paramref name="script" />. Locals the script uses start as nil.</summary>
    internal void Initialize(CompiledScript script, ModernSpawner spawner, ModernSpawnerEntry entry, IEntity target, Mobile trigMob)
    {
        Initialize(script.Kind, spawner, entry, target, trigMob, script.LocalCount);
        Script = script;
    }

    /// <summary>Binds the frame to a run. Locals the script uses start as nil.</summary>
    internal void Initialize(
        ScriptKind kind, ModernSpawner spawner, ModernSpawnerEntry entry, IEntity target, Mobile trigMob,
        int localCount = 0
    )
    {
        if ((uint)localCount > MaxLocals)
        {
            throw new ArgumentOutOfRangeException(nameof(localCount));
        }

        Kind = kind;
        Script = null;
        Spawner = spawner;
        Entry = entry;
        Target = target;
        TrigMob = trigMob;
        LocalCount = localCount;
        Cancelled = false;
        Array.Clear(Locals, 0, localCount);
    }

    /// <summary>Releases every reference the run held, so a pooled frame keeps nothing alive.</summary>
    internal void Reset()
    {
        Script = null;
        Spawner = null;
        Entry = null;
        Target = null;
        TrigMob = null;
        Array.Clear(Locals, 0, LocalCount);
        LocalCount = 0;
        Cancelled = false;
    }
}
