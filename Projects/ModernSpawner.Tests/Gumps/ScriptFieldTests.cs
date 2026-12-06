using System;
using System.Collections.Generic;
using System.Linq;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// The six-line script field: how its lines are read back, which stored sources it can hold, that an unedited
/// field never rewrites the stored source, and the compile status it shows under the lines.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class ScriptFieldTests
{
    private static readonly Point3D Location = new(1500, 1500, 0);

    private const string GoodScript = "spawner.Notes = \"one\"";

    private static ModernSpawner PlaceSpawner()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(Location, Map.Felucca);
        return spawner;
    }

    private static PlayerMobile NewGameMaster() => new() { Name = "gm", AccessLevel = AccessLevel.GameMaster };

    private static (int Id, string Text)[] Lines(int firstId, params string[] lines) =>
        lines.Select((text, i) => (firstId + i, text)).ToArray();

    private static string ReadField(IReadOnlyList<(int Id, string Text)> fields, int firstId)
    {
        string text = null;
        ModernSpawnerGumpLayoutTests.WithRelay(fields, info => text = ScriptGumpSave.ReadField(info, firstId));
        return text;
    }

    [Fact]
    public void ReadField_JoinsLinesAndDropsTrailingEmpty()
    {
        Assert.Equal("a = 1\nb = 2", ReadField(Lines(0, "a = 1", "b = 2", "", "", "", ""), 0));
    }

    [Fact]
    public void ReadField_DropsTrailingWhitespacePerLine_KeepsInnerEmptyLines()
    {
        Assert.Equal("  a = 1\n\nb = 2", ReadField(Lines(6, "  a = 1  ", " ", "b = 2\t", "  ", "", ""), 6));
    }

    [Fact]
    public void ReadField_AllEmpty_IsEmptyString()
    {
        Assert.Equal("", ReadField(Lines(0, "", " ", "", "", "", ""), 0));
    }

    [Fact]
    public void ReadField_NoLineCameBack_IsNull()
    {
        Assert.Null(ReadField(Lines(6, "a = 1"), 0));
    }

    [Fact]
    public void IsEditable_SixLinesOk_SevenLinesOrLongLineReadOnly()
    {
        Assert.True(ScriptGumpSave.IsEditable(null));
        Assert.True(ScriptGumpSave.IsEditable("a = 1"));
        Assert.True(ScriptGumpSave.IsEditable("1\n2\n3\n4\n5\n6"));
        Assert.True(ScriptGumpSave.IsEditable("1\r\n2\r\n3\r\n4\r\n5\r\n6"));
        Assert.True(ScriptGumpSave.IsEditable(new string('x', ScriptGumpSave.MaxFieldLength)));

        Assert.False(ScriptGumpSave.IsEditable("1\n2\n3\n4\n5\n6\n7"));
        Assert.False(ScriptGumpSave.IsEditable(new string('x', ScriptGumpSave.MaxFieldLength + 1)));
        Assert.False(ScriptGumpSave.IsEditable($"a = 1\n{new string('x', ScriptGumpSave.MaxFieldLength + 1)}"));
    }

    [Fact]
    public void Field_RendersSixLimitedLines_WithTheStoredLines()
    {
        var spawner = PlaceSpawner();
        try
        {
            spawner.SetScriptFromImport(SpawnerScriptHook.Activate, "a = 1\r\nb = 2", null);

            var layout = GumpLayout.Compile(new ScriptsConfigGump(spawner));
            var activate = layout.Elements
                .Where(e => e.Name == "textentrylimited" && e.Args[5] < ScriptGumpSave.FieldLines)
                .OrderBy(e => e.Args[5])
                .ToList();

            Assert.Equal(ScriptGumpSave.FieldLines, activate.Count);
            Assert.All(activate, e => Assert.Equal(ScriptGumpSave.MaxFieldLength, e.Args[7]));
            Assert.Equal(["a = 1", "b = 2", "", "", "", ""], activate.Select(e => e.Text));
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Save_AllLinesCleared_ClearsScript()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, GoodScript, gm, out _));

            var saved = false;
            ModernSpawnerGumpLayoutTests.WithRelay(
                Lines(0, "", "", "", "", "", ""),
                info => saved = new ScriptsConfigGump(spawner).SaveScripts(gm, info)
            );

            Assert.True(saved);
            Assert.Null(spawner.GetScriptSource(SpawnerScriptHook.Activate));
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void Save_MultiLineField_SavesTheJoinedLines()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            var saved = false;
            ModernSpawnerGumpLayoutTests.WithRelay(
                Lines(6, "spawner.Notes = \"a\"", "spawner.Notes = \"b\"  ", "", "", "", ""),
                info => saved = new ScriptsConfigGump(spawner).SaveScripts(gm, info)
            );

            Assert.True(saved);
            Assert.Equal(
                "spawner.Notes = \"a\"\nspawner.Notes = \"b\"",
                spawner.GetScriptSource(SpawnerScriptHook.Deactivate)
            );
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void Unchanged_CrLfImportedSource_IsNotResaved()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        var audit = new List<string>();
        SpawnerAudit.TestSink = audit.Add;
        try
        {
            const string imported = "a = 1\r\nb = 2";
            spawner.SetScriptFromImport(SpawnerScriptHook.Activate, imported, "file/0x1");
            audit.Clear();

            // The client sends back every field exactly as it was rendered.
            var layout = GumpLayout.Compile(new ScriptsConfigGump(spawner));
            var fields = layout.Elements
                .Where(e => e.Name == "textentrylimited")
                .Select(e => (e.Args[5], e.Text ?? ""))
                .ToList();

            var saved = false;
            ModernSpawnerGumpLayoutTests.WithRelay(
                fields,
                info => saved = new ScriptsConfigGump(spawner).SaveScripts(gm, info)
            );

            Assert.True(saved);
            Assert.Empty(audit);
            Assert.Equal(imported, spawner.GetScriptSource(SpawnerScriptHook.Activate));
            Assert.Equal("import:file/0x1", spawner.GetScriptEditor(SpawnerScriptHook.Activate));
        }
        finally
        {
            SpawnerAudit.TestSink = null;
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void Status_ShowsFirstError()
    {
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        try
        {
            spawner.SetScriptFromImport(SpawnerScriptHook.Activate, "x =", null);
            spawner.SetScriptFromImport(SpawnerScriptHook.Deactivate, GoodScript, null);

            var layout = GumpLayout.Compile(new ScriptsConfigGump(spawner));

            Assert.Contains(layout.Strings, s => s.Contains("line 1, col "));
            Assert.Contains(layout.Strings, s => s.Contains(">OK<"));
            Assert.Contains(layout.Strings, s => s.Contains("(none)"));
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void WizardCondition_IsCheckedAsACondition()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            var entry = spawner.ModernEntries[0];
            var messages = new List<string>();
            var saved = false;
            ModernSpawnerGumpLayoutTests.WithRelay(
                Lines(SpawnerEntryWizardGump.ConditionFirstTextId, "spawner.Count == 1", "", "", "", "", ""),
                info => saved = new SpawnerEntryWizardGump(spawner, entry).SaveEntry(info, gm, messages.Add)
            );

            Assert.True(saved);
            Assert.Empty(messages);
            Assert.Equal("spawner.Count == 1", entry.GetScriptSource(EntryScriptHook.Condition));

            var layout = GumpLayout.Compile(new SpawnerEntryWizardGump(spawner, entry));
            Assert.Contains(layout.Strings, s => s.Contains(">OK<"));
            Assert.Contains(layout.Strings, s => s.Contains("runs when a spawned creature dies"));
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void CanCreateEntryWith_CompilesAsTheHooksKind()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var gm = NewGameMaster();
        try
        {
            var messages = new List<string>();
            Assert.True(
                ScriptGumpSave.CanCreateEntryWith(EntryScriptHook.Condition, "Condition", "spawner.Count == 1", gm, messages.Add)
            );
            Assert.Empty(messages);

            Assert.False(
                ScriptGumpSave.CanCreateEntryWith(EntryScriptHook.Condition, "Condition", GoodScript, gm, messages.Add)
            );
            Assert.StartsWith("Condition: ", Assert.Single(messages));
        }
        finally
        {
            gm.Delete();
        }
    }
}
