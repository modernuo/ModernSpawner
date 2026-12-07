using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using ModernUO.Serialization;
using Server.Engines.ModernSpawner.Positioning;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.Spawners;
using Server.Json;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// Spawner entry with scripting, per-entry timing, positioning rule, loot template and subgroup.
/// The six stock fields (name, probability, max count, properties, parameters, spawned) and the
/// <c>Disabled</c> flag come from <see cref="SpawnerEntry"/>.
/// </summary>
[SerializationGenerator(0)]
public partial class ModernSpawnerEntry : SpawnerEntry
{
    /// <summary>
    /// True when the entry has no type name: it spawns nothing and only runs its condition and spawn script
    /// (ruling Q8).
    /// </summary>
    public bool IsActionEntry => string.IsNullOrEmpty(SpawnedName);

    // The generator resolves dirty tracking on the declared type only (SerializationGenerator #58).
    [DirtyTrackingEntity]
    private BaseSpawner Owner => Parent;

    /// <summary>
    /// Source of the script run on the spawned entity right after it is placed. Staff set it through
    /// <see cref="TrySetScript" />; the public setter exists for the JSON DTO.
    /// </summary>
    [SerializableField(0)]
    [SerializedJsonPropertyName("onSpawnScript")]
    private string _onSpawnScript;

    /// <summary>
    /// Source of the script run when a spawned creature dies. Staff set it through <see cref="TrySetScript" />;
    /// the public setter exists for the JSON DTO.
    /// </summary>
    [SerializableField(1)]
    [SerializedJsonPropertyName("onDespawnScript")]
    private string _onDespawnScript;

    /// <summary>Per-entry minimum delay; <see cref="TimeSpan.Zero"/> means use the spawner's.</summary>
    [SerializableField(2)]
    [SerializedJsonPropertyName("minDelay")]
    private TimeSpan _minDelay;

    /// <summary>Per-entry maximum delay; <see cref="TimeSpan.Zero"/> means use the spawner's.</summary>
    [SerializableField(3)]
    [SerializedJsonPropertyName("maxDelay")]
    private TimeSpan _maxDelay;

    /// <summary>Positioning rule name (see <c>PositioningRules</c>); null uses the spawner's positioning.</summary>
    [SerializableField(4)]
    [SerializedJsonPropertyName("positioningRule")]
    private string _positioningRule;

    /// <summary>Organisational group tag.</summary>
    [SerializableField(5)]
    [SerializedJsonPropertyName("spawnGroup")]
    private string _spawnGroup;

    /// <summary>Whether this entry requires line of sight to the spawn location.</summary>
    [SerializableField(6)]
    [SerializedJsonPropertyName("requireLOS")]
    private bool _requireLOS;

    /// <summary>Offset from the spawner location used when no positioning rule applies.</summary>
    [SerializableField(7)]
    [SerializedJsonPropertyName("spawnAreaOffset")]
    private Point3D _spawnAreaOffset;

    // Hand-written rather than [SerializableField(8)] so the JSON property can be always written: the spawner DTO
    // omits defaults, which would drop 0 (spawn on the spot) and read it back as -1 (the whole HomeRange). The
    // backing field is generated, so its -1 default is set in each constructor.
    /// <summary>Per-entry spawn range; -1 uses the spawner's <c>HomeRange</c>.</summary>
    [SerializableProperty(8)]
    [JsonPropertyName("spawnRange")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int SpawnRange
    {
        get => _spawnRange;
        set
        {
            if (value != _spawnRange)
            {
                _spawnRange = value;
                this.MarkDirty();
            }
        }
    }

    /// <summary>Loot template name applied on spawn; null or empty keeps default creature loot.</summary>
    [SerializableField(9)]
    [SerializedJsonPropertyName("lootTemplate")]
    private string _lootTemplate;

    /// <summary>
    /// Subgroup identifier. In <see cref="SpawnCycleMode.Sequential"/> mode this selects which entries are
    /// eligible in the current phase; otherwise it is an organisational tag used by inter-spawner commands.
    /// </summary>
    [SerializableField(10)]
    [SerializedJsonPropertyName("subgroup")]
    private int _subgroup;

    /// <summary>
    /// Absolute instant before which this entry is not selectable by a timer cycle. Trigger cycles in
    /// <c>mode:now</c> bypass it. World-save only: it is runtime state, so it never reaches the DTO.
    /// </summary>
    [SerializableField(11)]
    [SerializedJsonIgnore]
    [SaveFlag(nameof(ShouldSerializeNextEligible))]
    private DateTime _nextEligible;

    private bool ShouldSerializeNextEligible() => _nextEligible != default;

    /// <summary>The last editor of the spawn script: <c>account/serial</c>, <c>import</c>, or null.</summary>
    [SerializableField(12)]
    [SerializedJsonPropertyName("onSpawnScriptEditor")]
    private string _onSpawnScriptEditor;

    /// <summary>The last editor of the death script: <c>account/serial</c>, <c>import</c>, or null.</summary>
    [SerializableField(13)]
    [SerializedJsonPropertyName("onDeathScriptEditor")]
    private string _onDeathScriptEditor;

    /// <summary>
    /// Source of the pure condition evaluated before every attempt to spawn from this entry; null or empty
    /// always passes. Staff set it through <see cref="TrySetScript" />; the public setter exists for the JSON DTO.
    /// </summary>
    [SerializableField(14)]
    [SerializedJsonPropertyName("condition")]
    private string _conditionScript;

    /// <summary>The last editor of the condition: <c>account/serial</c>, <c>import</c>, or null.</summary>
    [SerializableField(15)]
    [SerializedJsonPropertyName("conditionEditor")]
    private string _conditionScriptEditor;

    // Runtime only: the compiled program for each stored source, recompiled when the source changes.
    private ScriptSlot _spawnSlot;
    private ScriptSlot _deathSlot;
    private ScriptSlot _conditionSlot;
    private PositioningSlot _positioningSlot;

    /// <summary>
    /// The parsed <see cref="PositioningRule" />, parsed when the text was last changed; null when there is none or
    /// it does not parse, and the spawner then uses base positioning.
    /// </summary>
    internal ParsedPositioningRule GetPositioningRule() => _positioningSlot.Get(_positioningRule, Parent as ModernSpawner);

    public ModernSpawnerEntry(BaseSpawner parent) : base(parent)
    {
        _spawnRange = -1;
    }

    [JsonConstructor]
    public ModernSpawnerEntry(
        string spawnedName,
        int spawnedProbability = 100,
        int spawnedMaxCount = 1,
        string properties = null,
        string parameters = null
    ) : base(spawnedName, spawnedProbability, spawnedMaxCount, properties, parameters)
    {
        _spawnRange = -1;
    }

    public ModernSpawnerEntry(
        BaseSpawner parent,
        string name,
        int probability = 100,
        int maxCount = 1,
        string properties = null,
        string parameters = null
    ) : base(parent, name, probability, maxCount, properties, parameters)
    {
        _spawnRange = -1;
    }

    /// <summary>Effective minimum delay: the entry's override, else the spawner's.</summary>
    [JsonIgnore]
    public TimeSpan EffectiveMinDelay =>
        _minDelay > TimeSpan.Zero ? _minDelay : Parent != null ? Parent.MinDelay : TimeSpan.FromMinutes(5);

    /// <summary>Effective maximum delay: the entry's override, else the spawner's.</summary>
    [JsonIgnore]
    public TimeSpan EffectiveMaxDelay =>
        _maxDelay > TimeSpan.Zero ? _maxDelay : Parent != null ? Parent.MaxDelay : TimeSpan.FromMinutes(10);

    /// <summary>Effective spawn range: the entry's override, else the spawner's home range.</summary>
    [JsonIgnore]
    public int EffectiveSpawnRange => _spawnRange >= 0 ? _spawnRange : Parent != null ? Parent.HomeRange : 4;

    /// <summary>
    /// Whether a timer cycle may select this entry at <paramref name="now"/>. An entry that has never
    /// spawned carries no deadline (the default) and is always due.
    /// </summary>
    /// <param name="now">The instant the cycle is running at.</param>
    /// <returns>True when the entry's own deadline has passed.</returns>
    public bool IsDue(DateTime now) => _nextEligible == default || _nextEligible <= now;

    /// <summary>The script kind a hook compiles as.</summary>
    public static ScriptKind KindOf(EntryScriptHook hook) =>
        hook switch
        {
            EntryScriptHook.Spawn     => ScriptKind.EntrySpawn,
            EntryScriptHook.Death     => ScriptKind.EntryDeath,
            EntryScriptHook.Condition => ScriptKind.EntryCondition,
            _                         => throw new ArgumentOutOfRangeException(nameof(hook))
        };

    /// <summary>The stored source of a hook, or null when it has none.</summary>
    public string GetScriptSource(EntryScriptHook hook) =>
        hook switch
        {
            EntryScriptHook.Spawn     => _onSpawnScript,
            EntryScriptHook.Death     => _onDespawnScript,
            EntryScriptHook.Condition => _conditionScript,
            _                         => throw new ArgumentOutOfRangeException(nameof(hook))
        };

    /// <summary>The last editor of a hook's script: <c>account/serial</c>, <c>import</c>, or null.</summary>
    internal string GetScriptEditor(EntryScriptHook hook) =>
        hook switch
        {
            EntryScriptHook.Spawn     => _onSpawnScriptEditor,
            EntryScriptHook.Death     => _onDeathScriptEditor,
            EntryScriptHook.Condition => _conditionScriptEditor,
            _                         => throw new ArgumentOutOfRangeException(nameof(hook))
        };

    /// <summary>
    /// The compiled program for a hook, compiled on first use and shared with every entry that holds the same
    /// source. A hook with no source gives the empty script; one that does not compile gives an invalid script,
    /// which never runs.
    /// </summary>
    public CompiledScript GetScript(EntryScriptHook hook)
    {
        var spawner = Parent as ModernSpawner;
        var behaviorName = spawner?.ScriptBehaviorName;

        return hook switch
        {
            EntryScriptHook.Spawn => _spawnSlot.Get(_onSpawnScript, ScriptKind.EntrySpawn, behaviorName, spawner),
            EntryScriptHook.Death => _deathSlot.Get(_onDespawnScript, ScriptKind.EntryDeath, behaviorName, spawner),
            EntryScriptHook.Condition =>
                _conditionSlot.Get(_conditionScript, ScriptKind.EntryCondition, behaviorName, spawner),
            _ => throw new ArgumentOutOfRangeException(nameof(hook))
        };
    }

    /// <summary>
    /// Saves a hook's script for <paramref name="editor" />. Refuses an editor below
    /// <see cref="ModernSpawnerAccess.EditScripts" /> and a source that does not compile, keeping the old one;
    /// on success stores the source and the editor and writes the audit line.
    /// </summary>
    /// <param name="hook">The hook to set.</param>
    /// <param name="source">The new source; null or blank clears the hook.</param>
    /// <param name="editor">The staff member saving it.</param>
    /// <param name="errors">Why the save was refused, or empty on success.</param>
    /// <returns>True when the source was saved.</returns>
    public bool TrySetScript(EntryScriptHook hook, string source, Mobile editor, out IReadOnlyList<ScriptError> errors)
    {
        if (!ScriptEditing.CanEdit(editor))
        {
            errors = ScriptEditing.AccessDenied;
            return false;
        }

        source = ScriptEditing.Normalize(source);
        var compiled = ScriptCompiler.Compile(source, KindOf(hook), (Parent as ModernSpawner)?.ScriptBehaviorName);
        if (!compiled.IsValid)
        {
            errors = compiled.Errors;
            return false;
        }

        var oldSource = GetScriptSource(hook);
        StoreScript(hook, source, ScriptEditing.EditorText(editor));
        SpawnerAudit.ScriptChanged(
            editor,
            Parent as ModernSpawner,
            AuditName(hook),
            oldSource,
            source
        );

        errors = [];
        return true;
    }

    /// <summary>
    /// Stores an imported hook script as it is, even when it does not compile: an invalid source is logged once
    /// and never runs (spec §6.3).
    /// </summary>
    /// <param name="hook">The hook to set.</param>
    /// <param name="source">The imported source; null or blank clears the hook.</param>
    /// <param name="editor">The editor the file recorded, or null for <c>import</c>.</param>
    internal void SetScriptFromImport(EntryScriptHook hook, string source, string editor)
    {
        source = ScriptEditing.Normalize(source);
        StoreScript(hook, source, source == null ? null : ScriptEditing.ImportedEditor(editor));

        // Compiles now, so an invalid source is reported while the import is still in view.
        GetScript(hook);
    }

    /// <summary>Copies every hook script and its editor from <paramref name="source" /> (dupe and clone).</summary>
    internal void CopyScriptsFrom(ModernSpawnerEntry source)
    {
        OnSpawnScript = source._onSpawnScript;
        OnDespawnScript = source._onDespawnScript;
        ConditionScript = source._conditionScript;
        OnSpawnScriptEditor = source._onSpawnScriptEditor;
        OnDeathScriptEditor = source._onDeathScriptEditor;
        ConditionScriptEditor = source._conditionScriptEditor;
    }

    // The script kind's name, as the audit log has always written it.
    private static string AuditName(EntryScriptHook hook) =>
        hook switch
        {
            EntryScriptHook.Spawn     => nameof(ScriptKind.EntrySpawn),
            EntryScriptHook.Death     => nameof(ScriptKind.EntryDeath),
            EntryScriptHook.Condition => nameof(ScriptKind.EntryCondition),
            _                         => throw new ArgumentOutOfRangeException(nameof(hook))
        };

    private void StoreScript(EntryScriptHook hook, string source, string editor)
    {
        switch (hook)
        {
            case EntryScriptHook.Spawn:
                {
                    OnSpawnScript = source;
                    OnSpawnScriptEditor = editor;
                    break;
                }
            case EntryScriptHook.Death:
                {
                    OnDespawnScript = source;
                    OnDeathScriptEditor = editor;
                    break;
                }
            case EntryScriptHook.Condition:
                {
                    ConditionScript = source;
                    ConditionScriptEditor = editor;
                    break;
                }
            default:
                {
                    throw new ArgumentOutOfRangeException(nameof(hook));
                }
        }
    }
}
