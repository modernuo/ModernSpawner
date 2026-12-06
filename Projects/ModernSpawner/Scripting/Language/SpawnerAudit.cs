using System;
using System.Globalization;
using System.IO;
using Server.Commands;
using Server.Text;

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
            $"{Describe(editor)} changed script '{Escape(hook)}' of spawner {SerialText(spawner)}: old='{Escape(oldSource)}' new='{Escape(newSource)}'"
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
            "give" or "add" or "equip" or "take" or "set" or "say" or "freeze" => TouchesPlayer(subject),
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
            $"script {action}: spawner {SerialText(frame.Spawner)} hook {frame.Kind} editor {LastEditor(frame)} subject {SubjectText(subject)}: {Escape(detail)}"
        );
    }

    /// <summary>Whether an object the compiled write walk passes through is an entity touching a player.</summary>
    internal static bool IsPlayerLink(object link) => link is IEntity entity && TouchesPlayer(entity);

    /// <summary>
    /// The subject of a property-write line: the leaf owner, the root or the first object the walk passed through
    /// that touches a player (<paramref name="linkPlayer" />, from the walk itself), whichever touches a player in
    /// that order; otherwise the root. The caller picks it before the leaf setter runs, so nothing a setter does,
    /// such as a nested script run, can change it.
    /// </summary>
    internal static IEntity PickWriteSubject(object root, object owner, object linkPlayer)
    {
        if (owner is IEntity ownerEntity && TouchesPlayer(ownerEntity))
        {
            return ownerEntity;
        }

        var rootEntity = root as IEntity;
        if (rootEntity != null && TouchesPlayer(rootEntity))
        {
            return rootEntity;
        }

        return linkPlayer as IEntity ?? rootEntity;
    }

    /// <summary>A player, or an item held (at any depth) by a player.</summary>
    internal static bool TouchesPlayer(IEntity subject) =>
        subject switch
        {
            Mobile m  => m.Player,
            Item item => item.RootParent is Mobile { Player: true },
            _         => false
        };

    /// <summary>
    /// The stored last editor of the hook the frame runs: the spawner's field for a spawner hook, the entry's for
    /// an entry hook. Any other hook, or no recorded editor, is <c>unknown</c>.
    /// </summary>
    private static string LastEditor(ScriptFrame frame)
    {
        var editor = frame.Kind switch
        {
            ScriptKind.Activate       => frame.Spawner?.GetScriptEditor(SpawnerScriptHook.Activate),
            ScriptKind.Deactivate     => frame.Spawner?.GetScriptEditor(SpawnerScriptHook.Deactivate),
            ScriptKind.BeforeSpawn    => frame.Spawner?.GetScriptEditor(SpawnerScriptHook.BeforeSpawn),
            ScriptKind.AfterSpawn     => frame.Spawner?.GetScriptEditor(SpawnerScriptHook.AfterSpawn),
            ScriptKind.EntrySpawn     => frame.Entry?.GetScriptEditor(EntryScriptHook.Spawn),
            ScriptKind.EntryDeath     => frame.Entry?.GetScriptEditor(EntryScriptHook.Death),
            ScriptKind.EntryCondition => frame.Entry?.GetScriptEditor(EntryScriptHook.Condition),
            _                         => null
        };

        // An imported editor is free text from a file, so it is escaped like any other value.
        return string.IsNullOrEmpty(editor) ? UnknownEditor : Escape(editor);
    }

    private static string SerialText(IEntity entity) => entity == null ? "none" : entity.Serial.ToString();

    private static string SubjectText(IEntity subject) =>
        subject switch
        {
            null      => "none",
            Mobile m  => $"{m.Serial} ({Escape(m.Name)})",
            _         => $"{subject.Serial} ({subject.GetType().Name})"
        };

    private static string Describe(Mobile editor) =>
        editor == null ? UnknownEditor : $"{CommandLogging.Format(editor)}";

    /// <summary>
    /// Makes script-controlled text safe inside one log line: backslash, the single quote and every control
    /// character are escaped, so a value can neither end the line nor fake a delimiter. Applied centrally to every
    /// free-text value, so no caller can forget it.
    /// </summary>
    internal static string Escape(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var needs = false;
        foreach (var c in text)
        {
            if (NeedsEscape(c))
            {
                needs = true;
                break;
            }
        }

        if (!needs)
        {
            return text;
        }

        using var sb = ValueStringBuilder.Create(text.Length + 16);
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': { sb.Append("\\\\"); break; }
                case '\'': { sb.Append("\\'"); break; }
                case '\n': { sb.Append("\\n"); break; }
                case '\r': { sb.Append("\\r"); break; }
                case '\t': { sb.Append("\\t"); break; }
                default:
                    {
                        if (NeedsEscape(c))
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                    }
            }
        }

        return sb.ToString();
    }

    private static bool NeedsEscape(char c) =>
        c < ' ' || c is '\\' or '\'' or '\u007f' or '\u0085' or '\u2028' or '\u2029';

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
