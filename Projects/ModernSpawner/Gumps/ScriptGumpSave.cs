using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Gumps;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// The render and save path every script text field in a gump shares: an unchanged field is left alone, a changed
/// one goes through the checked setter, and a refused one keeps the old source and reports its first error to the
/// editor. A stored source the single-line field cannot hold as it is (a line break, or more than
/// <see cref="MaxFieldLength" /> characters, which arrive only by import) is shown read-only and never saved, so an
/// OK cannot rewrite it; multi-line fields are PR 2.
/// </summary>
internal static class ScriptGumpSave
{
    /// <summary>The longest text a client may send back for one gump text field.</summary>
    public const int MaxFieldLength = 239;

    private const int ReadOnlyPrefixLength = 24;
    private const string ReadOnlyNote = "(multi-line or long script - edit via import; PR 2 adds multi-line fields)";

    /// <summary>Whether the single-line gump field can show <paramref name="source" /> exactly as it is stored.</summary>
    public static bool IsEditable(string source) =>
        source == null || source.Length <= MaxFieldLength && source.AsSpan().IndexOfAny('\r', '\n') < 0;

    /// <summary>
    /// Adds a script field: a text entry holding the stored source, or, for a source the field cannot hold, a
    /// read-only label with its first line and a note on where to edit it.
    /// </summary>
    public static void AddScriptField(
        ref DynamicGumpBuilder builder, int x, int y, int width, int height, int textId, string source
    )
    {
        if (IsEditable(source))
        {
            builder.AddTextEntry(x, y, width, height, 0, textId, source ?? "");
        }
        else
        {
            builder.AddHtml(x, y, width, height, ReadOnlyText(source), "#A0A0A0");
        }
    }

    /// <summary>The read-only label of a source the field cannot hold: its first line, shortened, and the note.</summary>
    internal static string ReadOnlyText(string source)
    {
        var firstLine = source.AsSpan();
        var lineEnd = firstLine.IndexOfAny('\r', '\n');
        if (lineEnd >= 0)
        {
            firstLine = firstLine[..lineEnd];
        }

        var prefix = firstLine.Length > ReadOnlyPrefixLength
            ? $"{firstLine[..ReadOnlyPrefixLength]}..."
            : $"{firstLine}...";

        return $"{prefix.FixHtml()} {ReadOnlyNote}";
    }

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
        if (IsUnchanged(text, spawner.GetScriptSource(hook), out var source))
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
        if (IsUnchanged(text, entry.GetScriptSource(hook), out var source))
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

    /// <summary>
    /// True when the field leaves the stored source alone: no field came back, the stored source was shown
    /// read-only (<see cref="IsEditable" />), or the text is exactly what the field was rendered with, or the same
    /// source once trimmed. Otherwise <paramref name="source" /> is the trimmed text to save.
    /// </summary>
    private static bool IsUnchanged(string text, string stored, out string source)
    {
        source = null;
        if (text == null || !IsEditable(stored))
        {
            return true;
        }

        stored ??= "";
        if (text == stored)
        {
            return true;
        }

        source = text.Trim();
        return source == stored;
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
