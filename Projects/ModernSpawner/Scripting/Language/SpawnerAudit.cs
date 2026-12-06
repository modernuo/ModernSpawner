using System;
using System.IO;
using Server.Commands;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// Audit logging (spec §5.7), written through ModernUO's <see cref="CommandLogging" /> so lines land in
/// <c>Logs/Commands</c> beside <c>[props</c> changes. Authoring events have an editor and go through
/// <see cref="CommandLogging.WriteLine" />; runtime lines have no acting mobile, so they go to the shared command
/// log writer in the same format. Every event is one line.
/// </summary>
public static class SpawnerAudit
{
    private const string UnknownEditor = "unknown";

    /// <summary>Tests set this to capture lines; it receives each line's text without the timestamp prefix.</summary>
    internal static Action<string> TestSink { get; set; }

    /// <summary>Records a script or condition save: the editor, the spawner, the hook and both sources in full.</summary>
    public static void ScriptChanged(Mobile editor, ModernSpawner spawner, string hook, string oldSource, string newSource)
    {
        WriteAuthoring(
            editor,
            $"{Describe(editor)} changed script '{hook}' of spawner {SerialText(spawner)}: old='{Escape(oldSource)}' new='{Escape(newSource)}'"
        );
    }

    /// <summary>Records a change of a spawner's behavior name.</summary>
    public static void BehaviorChanged(Mobile editor, ModernSpawner spawner, string oldName, string newName)
    {
        WriteAuthoring(
            editor,
            $"{Describe(editor)} changed behavior of spawner {SerialText(spawner)}: old='{Escape(oldName)}' new='{Escape(newName)}'"
        );
    }

    /// <summary>Records an import run.</summary>
    public static void ImportRan(Mobile from, string file, int count)
    {
        WriteAuthoring(from, $"{Describe(from)} imported {count} spawner(s) from '{Escape(file)}'");
    }

    /// <summary>
    /// True when a script action must be logged: every <c>delete</c>; give, add, equip and take that touch a
    /// player; any property write on a player; and everything while
    /// <see cref="ModernSpawnerAccess.LogAllActions" /> is set. Callers check this before building a detail string.
    /// </summary>
    public static bool ShouldLog(string action, IEntity subject) =>
        ModernSpawnerAccess.LogAllActions ||
        action switch
        {
            "delete"                                      => true,
            "give" or "add" or "equip" or "take" or "set" => TouchesPlayer(subject),
            _                                             => false
        };

    /// <summary>Records one script action, if <see cref="ShouldLog" /> says it must be.</summary>
    public static void Action(ScriptFrame frame, string action, IEntity subject, string detail)
    {
        if (!ShouldLog(action, subject))
        {
            return;
        }

        WriteRuntime(
            $"script {action}: spawner {SerialText(frame.Spawner)} hook {frame.Kind} editor {LastEditor(frame)} subject {SubjectText(subject)}: {detail}"
        );
    }

    /// <summary>A player, or an item held (at any depth) by a player.</summary>
    internal static bool TouchesPlayer(IEntity subject) =>
        subject switch
        {
            Mobile m  => m.Player,
            Item item => item.RootParent is Mobile { Player: true },
            _         => false
        };

    /// <summary>The last editor of the frame's script. Task 9 reads it from the hook's editor field.</summary>
    private static string LastEditor(ScriptFrame frame) => UnknownEditor;

    private static string SerialText(IEntity entity) => entity == null ? "none" : entity.Serial.ToString();

    private static string SubjectText(IEntity subject) =>
        subject switch
        {
            null      => "none",
            Mobile m  => $"{m.Serial} ({m.Name})",
            _         => $"{subject.Serial} ({subject.GetType().Name})"
        };

    private static string Describe(Mobile editor) =>
        editor == null ? UnknownEditor : $"{CommandLogging.Format(editor)}";

    private static string Escape(string text) =>
        text == null ? "" : text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static void WriteAuthoring(Mobile editor, string text)
    {
        TestSink?.Invoke(text);

        if (editor != null)
        {
            CommandLogging.WriteLine(editor, text);
        }
        else
        {
            WriteRuntimeOutput(text);
        }
    }

    private static void WriteRuntime(string text)
    {
        TestSink?.Invoke(text);
        WriteRuntimeOutput(text);
    }

    private static void WriteRuntimeOutput(string text)
    {
        var output = CommandLogging.Output;
        if (!CommandLogging.Enabled || output == null)
        {
            return;
        }

        try
        {
            output.WriteLine("{0}: {1}: {2}", Core.Now, "script", text);
        }
        catch (IOException)
        {
            // Logging must never break a script run.
        }
    }
}
