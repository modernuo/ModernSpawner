using System;
using System.Collections.Generic;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>The rules every checked script setter shares (spec §5.7, §6.3).</summary>
internal static class ScriptEditing
{
    /// <summary>The editor recorded for a script that arrived by import without one.</summary>
    public const string ImportEditor = "import";

    private const string ImportPrefix = "import:";

    private static readonly ScriptError[] _accessDenied = [new("access denied", 0, 0)];

    /// <summary>The single error a refused editor gets.</summary>
    public static IReadOnlyList<ScriptError> AccessDenied => _accessDenied;

    /// <summary>Whether <paramref name="editor" /> may save scripts.</summary>
    public static bool CanEdit(Mobile editor) => editor != null && editor.AccessLevel >= ModernSpawnerAccess.EditScripts;

    /// <summary>The stored form of an editor: <c>account/serial</c>, with <c>none</c> for a mobile without an account.</summary>
    public static string EditorText(Mobile editor) => $"{editor.Account?.Username ?? "none"}/{editor.Serial}";

    /// <summary>The stored form of a source: null for an empty or blank one.</summary>
    public static string Normalize(string source) => string.IsNullOrWhiteSpace(source) ? null : source;

    /// <summary>
    /// The editor to store for an imported script: <c>import:</c> and the file's editor, or
    /// <see cref="ImportEditor" /> when the file names none, so an editor read from a file is never taken for one
    /// that saved the script here. An editor already marked as an import is kept, so round trips do not stack
    /// prefixes.
    /// </summary>
    public static string ImportedEditor(string editor) =>
        string.IsNullOrEmpty(editor) ? ImportEditor
        : editor == ImportEditor || editor.StartsWith(ImportPrefix, StringComparison.Ordinal) ? editor
        : $"{ImportPrefix}{editor}";
}
