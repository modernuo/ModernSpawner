using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// The save path every script text field in a gump shares: an unchanged field is left alone, a changed one goes
/// through the checked setter, and a refused one keeps the old source and reports its first error to the editor.
/// </summary>
internal static class ScriptGumpSave
{
    /// <summary>The message shown for a refused script: the hook, the first error and its position.</summary>
    public static string Describe(string hookName, IReadOnlyList<ScriptError> errors)
    {
        var e = errors[0];
        return $"{hookName}: {e.Message} (line {e.Line}, column {e.Column})";
    }

    /// <summary>Saves a spawner script field. Returns false when the save was refused.</summary>
    public static bool SaveSpawner(
        ModernSpawner spawner, SpawnerScriptHook hook, string hookName, string text, Mobile from, Action<string> report = null
    )
    {
        if (text == null)
        {
            return true;
        }

        var source = text.Trim();
        if (source == (spawner.GetScriptSource(hook) ?? ""))
        {
            return true;
        }

        if (spawner.TrySetScript(hook, source, from, out var errors))
        {
            return true;
        }

        Report(from, Describe(hookName, errors), report);
        return false;
    }

    /// <summary>Saves an entry script field. Returns false when the save was refused.</summary>
    public static bool SaveEntry(
        ModernSpawnerEntry entry, EntryScriptHook hook, string hookName, string text, Mobile from, Action<string> report = null
    )
    {
        if (text == null)
        {
            return true;
        }

        var source = text.Trim();
        if (source == (entry.GetScriptSource(hook) ?? ""))
        {
            return true;
        }

        if (entry.TrySetScript(hook, source, from, out var errors))
        {
            return true;
        }

        Report(from, Describe(hookName, errors), report);
        return false;
    }

    /// <summary>
    /// Checks a script for an entry that does not exist yet, so a refused one never leaves a half-configured entry
    /// behind. Returns false, after reporting, when <see cref="ModernSpawnerEntry.TrySetScript" /> would refuse it.
    /// </summary>
    public static bool CanCreateEntryWith(string hookName, string text, Mobile from, Action<string> report = null)
    {
        var source = text?.Trim();
        if (string.IsNullOrEmpty(source))
        {
            return true;
        }

        if (!ScriptEditing.CanEdit(from))
        {
            Report(from, Describe(hookName, ScriptEditing.AccessDenied), report);
            return false;
        }

        var compiled = ScriptCompiler.Compile(source, ScriptKind.EntrySpawn);
        if (compiled.IsValid)
        {
            return true;
        }

        Report(from, Describe(hookName, compiled.Errors), report);
        return false;
    }

    private static void Report(Mobile from, string message, Action<string> report)
    {
        if (report != null)
        {
            report(message);
        }
        else
        {
            from.SendMessage(0x22, message);
        }
    }
}
