using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// The four spawner hook scripts (spec §6.3): plain source strings with their last editor, saved in place.
/// Staff set them through <see cref="TrySetScript" />, which refuses invalid sources; imports store what they
/// carry through <see cref="SetScriptFromImport" />, so an invalid source arrives inert and never runs.
/// </summary>
public partial class ModernSpawner
{
    // Runtime only: the compiled program for each stored source, recompiled when the source changes.
    private ScriptSlot _activateSlot;
    private ScriptSlot _deactivateSlot;
    private ScriptSlot _beforeSpawnSlot;
    private ScriptSlot _afterSpawnSlot;

    /// <summary>The script kind a hook compiles as.</summary>
    public static ScriptKind KindOf(SpawnerScriptHook hook) =>
        hook switch
        {
            SpawnerScriptHook.Activate    => ScriptKind.Activate,
            SpawnerScriptHook.Deactivate  => ScriptKind.Deactivate,
            SpawnerScriptHook.BeforeSpawn => ScriptKind.BeforeSpawn,
            SpawnerScriptHook.AfterSpawn  => ScriptKind.AfterSpawn,
            _                             => throw new ArgumentOutOfRangeException(nameof(hook))
        };

    /// <summary>The stored source of a hook, or null when it has none.</summary>
    public string GetScriptSource(SpawnerScriptHook hook) =>
        hook switch
        {
            SpawnerScriptHook.Activate    => _onActivateScript,
            SpawnerScriptHook.Deactivate  => _onDeactivateScript,
            SpawnerScriptHook.BeforeSpawn => _onBeforeSpawnScript,
            SpawnerScriptHook.AfterSpawn  => _onAfterSpawnScript,
            _                             => throw new ArgumentOutOfRangeException(nameof(hook))
        };

    /// <summary>The last editor of a hook's script: <c>account/serial</c>, <c>import</c>, or null.</summary>
    internal string GetScriptEditor(SpawnerScriptHook hook) =>
        hook switch
        {
            SpawnerScriptHook.Activate    => _onActivateScriptEditor,
            SpawnerScriptHook.Deactivate  => _onDeactivateScriptEditor,
            SpawnerScriptHook.BeforeSpawn => _onBeforeSpawnScriptEditor,
            SpawnerScriptHook.AfterSpawn  => _onAfterSpawnScriptEditor,
            _                             => throw new ArgumentOutOfRangeException(nameof(hook))
        };

    /// <summary>
    /// The compiled program for a hook, compiled on first use and shared with every spawner that holds the
    /// same source. A hook with no source gives the empty script; one that does not compile gives an invalid
    /// script, which never runs.
    /// </summary>
    public CompiledScript GetScript(SpawnerScriptHook hook) =>
        SlotOf(hook).Get(GetScriptSource(hook), KindOf(hook), ScriptBehaviorName, this);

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
    public bool TrySetScript(
        SpawnerScriptHook hook, string source, Mobile editor, out IReadOnlyList<ScriptError> errors
    )
    {
        if (!ScriptEditing.CanEdit(editor))
        {
            errors = ScriptEditing.AccessDenied;
            return false;
        }

        source = ScriptEditing.Normalize(source);
        var compiled = ScriptCompiler.Compile(source, KindOf(hook), ScriptBehaviorName);
        if (!compiled.IsValid)
        {
            errors = compiled.Errors;
            return false;
        }

        var oldSource = GetScriptSource(hook);
        StoreScript(hook, source, ScriptEditing.EditorText(editor));
        SpawnerAudit.ScriptChanged(editor, this, HookName(hook), oldSource, source);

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
    internal void SetScriptFromImport(SpawnerScriptHook hook, string source, string editor)
    {
        source = ScriptEditing.Normalize(source);
        StoreScript(hook, source, source == null ? null : ScriptEditing.ImportedEditor(editor));

        // Compiles now, so an invalid source is reported while the import is still in view.
        GetScript(hook);
    }

    /// <summary>Copies the four hook scripts and their editors from <paramref name="source" /> (dupe).</summary>
    private void CopyScriptsFrom(ModernSpawner source)
    {
        OnActivateScript = source._onActivateScript;
        OnDeactivateScript = source._onDeactivateScript;
        OnBeforeSpawnScript = source._onBeforeSpawnScript;
        OnAfterSpawnScript = source._onAfterSpawnScript;
        OnActivateScriptEditor = source._onActivateScriptEditor;
        OnDeactivateScriptEditor = source._onDeactivateScriptEditor;
        OnBeforeSpawnScriptEditor = source._onBeforeSpawnScriptEditor;
        OnAfterSpawnScriptEditor = source._onAfterSpawnScriptEditor;
    }

    /// <summary>
    /// Runs the before-spawn script for the cycle in flight. A cancel, a runtime failure or a stored source that
    /// does not compile vetoes the cycle, so the gate fails closed (spec §6.2, ruling R20). An empty source is
    /// valid and never vetoes.
    /// </summary>
    /// <returns>True when the cycle must not run.</returns>
    private bool BeforeSpawnVetoes()
    {
        var script = GetScript(SpawnerScriptHook.BeforeSpawn);
        return !script.IsValid ||
               ScriptRunner.Run(script, this, null, null, _cycleTriggeringMobile)
                   is ScriptResult.Cancelled or ScriptResult.Failed;
    }

    /// <summary>Runs the after-spawn script for the cycle in flight.</summary>
    private void RunAfterSpawn() =>
        ScriptRunner.Run(GetScript(SpawnerScriptHook.AfterSpawn), this, null, null, _cycleTriggeringMobile);

    private void StoreScript(SpawnerScriptHook hook, string source, string editor)
    {
        switch (hook)
        {
            case SpawnerScriptHook.Activate:
                {
                    OnActivateScript = source;
                    OnActivateScriptEditor = editor;
                    break;
                }
            case SpawnerScriptHook.Deactivate:
                {
                    OnDeactivateScript = source;
                    OnDeactivateScriptEditor = editor;
                    break;
                }
            case SpawnerScriptHook.BeforeSpawn:
                {
                    OnBeforeSpawnScript = source;
                    OnBeforeSpawnScriptEditor = editor;
                    break;
                }
            case SpawnerScriptHook.AfterSpawn:
                {
                    OnAfterSpawnScript = source;
                    OnAfterSpawnScriptEditor = editor;
                    break;
                }
            default:
                {
                    throw new ArgumentOutOfRangeException(nameof(hook));
                }
        }
    }

    private ref ScriptSlot SlotOf(SpawnerScriptHook hook)
    {
        switch (hook)
        {
            case SpawnerScriptHook.Activate:
                {
                    return ref _activateSlot;
                }
            case SpawnerScriptHook.Deactivate:
                {
                    return ref _deactivateSlot;
                }
            case SpawnerScriptHook.BeforeSpawn:
                {
                    return ref _beforeSpawnSlot;
                }
            case SpawnerScriptHook.AfterSpawn:
                {
                    return ref _afterSpawnSlot;
                }
            default:
                {
                    throw new ArgumentOutOfRangeException(nameof(hook));
                }
        }
    }

    private static string HookName(SpawnerScriptHook hook) =>
        hook switch
        {
            SpawnerScriptHook.Activate    => nameof(SpawnerScriptHook.Activate),
            SpawnerScriptHook.Deactivate  => nameof(SpawnerScriptHook.Deactivate),
            SpawnerScriptHook.BeforeSpawn => nameof(SpawnerScriptHook.BeforeSpawn),
            SpawnerScriptHook.AfterSpawn  => nameof(SpawnerScriptHook.AfterSpawn),
            _                             => throw new ArgumentOutOfRangeException(nameof(hook))
        };
}
