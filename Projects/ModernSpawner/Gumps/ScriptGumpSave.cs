using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Positioning;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Gumps;
using Server.Text;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// The render and save path every script text field in a gump shares. A field is <see cref="FieldLines" /> limited
/// text entries of at most <see cref="MaxFieldLength" /> characters each, with the source's compile status under
/// them. An unchanged field is left alone, a changed one goes through the checked setter, and a refused one keeps
/// the old source and reports its first error to the editor. A stored source the field cannot hold as it is (more
/// lines, or a longer line, which arrive only by import) is shown read-only and never saved, so an OK cannot
/// rewrite it.
/// </summary>
internal static class ScriptGumpSave
{
    /// <summary>The longest text a client may send back for one gump text field.</summary>
    public const int MaxFieldLength = 239;

    /// <summary>The number of one-line text entries a script field has.</summary>
    public const int FieldLines = 6;

    /// <summary>The height of one line of a script field.</summary>
    public const int LineHeight = 18;

    /// <summary>The height of the boxed lines of a script field, without its status line.</summary>
    public const int BoxHeight = FieldLines * LineHeight + 4;

    /// <summary>The full height of a script field: the boxed lines and the status line under them.</summary>
    public const int FieldHeight = BoxHeight + 2 + LineHeight;

    private const int ReadOnlyPrefixLength = 24;
    private const string ReadOnlyNote = "(more than 6 lines or a line over 239 characters - edit via import)";

    /// <summary>
    /// Whether the six-line gump field can show <paramref name="source" /> as it is stored: null, or, with CRLF read
    /// as LF and trailing blank lines ignored, at most <see cref="FieldLines" /> lines of at most
    /// <see cref="MaxFieldLength" /> characters each.
    /// </summary>
    public static bool IsEditable(string source)
    {
        if (source == null)
        {
            return true;
        }

        var rest = source.AsSpan();
        var lines = 0;
        var usedLines = 0;
        while (true)
        {
            var line = NextLine(ref rest, out var more);
            lines++;
            if (line.Length > MaxFieldLength || line.Contains('\r'))
            {
                return false;
            }

            if (!line.IsWhiteSpace())
            {
                usedLines = lines;
            }

            if (!more)
            {
                return usedLines <= FieldLines;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="source" /> fits one single-line text entry: null, or one line of at most
    /// <see cref="MaxFieldLength" /> characters.
    /// </summary>
    public static bool IsSingleLine(string source) =>
        source == null || source.Length <= MaxFieldLength && source.AsSpan().IndexOfAny('\r', '\n') < 0;

    /// <summary>
    /// Adds a script field at (<paramref name="x" />, <paramref name="y" />): <see cref="FieldLines" /> limited text
    /// entries at ids <paramref name="firstTextId" /> onwards holding the stored source's lines, or, for a source the
    /// field cannot hold, a read-only label with its first line and a note on where to edit it; then the source's
    /// compile status as <paramref name="kind" /> with <paramref name="behaviorName" />'s functions in scope.
    /// </summary>
    /// <returns>The y just below the field.</returns>
    public static int AddScriptField(
        ref DynamicGumpBuilder builder, int x, int y, int width, int firstTextId, string source, ScriptKind kind,
        string behaviorName
    )
    {
        builder.AddImageTiled(x, y, width, BoxHeight, 0xA40);
        builder.AddImageTiled(x + 1, y + 1, width - 2, BoxHeight - 2, 0xBBC);

        if (IsEditable(source))
        {
            var rest = (source ?? "").AsSpan();
            var more = true;
            for (var i = 0; i < FieldLines; i++)
            {
                var line = more ? NextLine(ref rest, out more) : ReadOnlySpan<char>.Empty;
                builder.AddTextEntryLimited(
                    x + 4, y + 2 + i * LineHeight, width - 8, LineHeight, 0, firstTextId + i, line, MaxFieldLength
                );
            }
        }
        else
        {
            builder.AddHtml(x + 4, y + 2, width - 8, BoxHeight - 4, ReadOnlyText(source), "#A0A0A0");
        }

        AddStatus(ref builder, x, y + BoxHeight + 2, width, source, kind, behaviorName);
        return y + FieldHeight;
    }

    /// <summary>The compile status of a source: <c>(none)</c>, <c>OK</c>, or its first error and where it is.</summary>
    private static void AddStatus(
        ref DynamicGumpBuilder builder, int x, int y, int width, string source, ScriptKind kind, string behaviorName
    )
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            builder.AddHtml(x, y, width, LineHeight, "(none)", "#A0A0A0");
            return;
        }

        var compiled = ScriptCompiler.Compile(source, kind, behaviorName);
        if (compiled.IsValid)
        {
            builder.AddHtml(x, y, width, LineHeight, "OK", "#00FF00");
            return;
        }

        var e = compiled.Errors[0];
        builder.AddHtml(x, y, width, LineHeight, $"line {e.Line}, col {e.Column}: {e.Message.FixHtml()}", "#FF4040");
    }

    /// <summary>
    /// Reads a script field back: its lines joined with <c>\n</c>, each without trailing whitespace, and without
    /// trailing empty lines. Empty when every line is blank; null, so the stored source is left alone, unless all
    /// <see cref="FieldLines" /> lines came back.
    /// </summary>
    public static string ReadField(in RelayInfo info, int firstTextId)
    {
        for (var i = 0; i < FieldLines; i++)
        {
            if (info.GetTextEntry(firstTextId + i) == null)
            {
                return null;
            }
        }

        var end = 0;
        var sb = ValueStringBuilder.Create();
        for (var i = 0; i < FieldLines; i++)
        {
            AppendLine(ref sb, info.GetTextEntry(firstTextId + i), i == 0, ref end);
        }

        var text = sb.RawChars[..end].ToString();
        sb.Dispose();
        return text;
    }

    /// <summary>
    /// A source as <see cref="ReadField" /> would read it back from a field rendered with it: CRLF as LF, no trailing
    /// whitespace on any line, no trailing empty lines. Null is empty.
    /// </summary>
    internal static string NormalizeLines(string source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return "";
        }

        var end = 0;
        var rest = source.AsSpan();
        var first = true;
        var more = true;
        var sb = ValueStringBuilder.Create(source.Length);
        while (more)
        {
            AppendLine(ref sb, NextLine(ref rest, out more), first, ref end);
            first = false;
        }

        var text = sb.RawChars[..end].ToString();
        sb.Dispose();
        return text;
    }

    private static void AppendLine(ref ValueStringBuilder sb, scoped ReadOnlySpan<char> line, bool first, ref int end)
    {
        if (!first)
        {
            sb.Append('\n', 1);
        }

        line = line.TrimEnd();
        sb.Append(line);
        if (!line.IsEmpty)
        {
            end = sb.Length;
        }
    }

    /// <summary>
    /// Takes the next line off <paramref name="rest" />, without its line break (LF, or CRLF).
    /// <paramref name="more" /> is false when it was the last line.
    /// </summary>
    private static ReadOnlySpan<char> NextLine(scoped ref ReadOnlySpan<char> rest, out bool more)
    {
        ReadOnlySpan<char> line;
        var lineEnd = rest.IndexOf('\n');
        if (lineEnd < 0)
        {
            line = rest;
            rest = ReadOnlySpan<char>.Empty;
            more = false;
        }
        else
        {
            line = rest[..lineEnd];
            rest = rest[(lineEnd + 1)..];
            more = true;
        }

        return line.Length > 0 && line[^1] == '\r' ? line[..^1] : line;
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
    /// behind. Returns false, after reporting, when <see cref="ModernSpawnerEntry.TrySetScript" /> would refuse it;
    /// <paramref name="behaviorName" /> is the spawner's, whose functions the script may call.
    /// </summary>
    public static bool CanCreateEntryWith(
        EntryScriptHook hook, string hookName, string text, Mobile from, Action<string> report = null,
        string behaviorName = null
    )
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

        var compiled = ScriptCompiler.Compile(source, ModernSpawnerEntry.KindOf(hook), behaviorName);
        if (compiled.IsValid)
        {
            return true;
        }

        Report(from, Describe(hookName, compiled.Errors), report);
        return false;
    }

    /// <summary>
    /// True when the field leaves the stored source alone: no field came back, the stored source was shown
    /// read-only (<see cref="IsEditable" />), or the text is the stored source as the field reads it back
    /// (<see cref="NormalizeLines" />), or differs from it only in leading whitespace. Otherwise
    /// <paramref name="source" /> is the normalised text to save.
    /// </summary>
    private static bool IsUnchanged(string text, string stored, out string source)
    {
        source = null;
        if (text == null || !IsEditable(stored))
        {
            return true;
        }

        var normalStored = NormalizeLines(stored);
        source = NormalizeLines(text);
        return source == normalStored || source.AsSpan().Trim().SequenceEqual(normalStored.AsSpan().Trim());
    }

    /// <summary>
    /// Saves an entry's positioning rule field: blank clears the rule, text the rule registry cannot parse is not
    /// stored and is reported, and text equal to the stored rule is left alone so an imported rule that does not parse
    /// survives an unrelated save. Returns false when the text was refused.
    /// </summary>
    public static bool SavePositioningRule(ModernSpawnerEntry entry, string text, Mobile from, Action<string> report = null)
    {
        if (text == null)
        {
            return true;
        }

        var rule = text.Trim();
        if (rule.Length == 0)
        {
            entry.PositioningRule = null;
            return true;
        }

        if (rule == entry.PositioningRule?.Trim())
        {
            return true;
        }

        if (!PositioningRules.TryParse(rule, out _, out var error))
        {
            Report(from, $"Positioning rule not saved: {error}", report);
            return false;
        }

        entry.PositioningRule = rule;
        return true;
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
