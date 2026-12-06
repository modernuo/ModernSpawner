using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Gumps;
using Server.Mobiles;
using Server.Engines.ModernSpawner.Preview;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// Compiles every ModernSpawner gump against a live spawner and checks the decoded layout for what a
/// client would show wrong: elements past the frame, colliding reply ids, dead page buttons, empty
/// pages. The scenarios are <see cref="GumpPreviewScenarios" />, the same ones <c>[GumpPreview</c> opens
/// for screenshots. Set <c>MODERNSPAWNER_GUMP_DUMP</c> to a directory to also write each layout as text.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class ModernSpawnerGumpLayoutTests
{
    private static readonly Point3D Location = new(1500, 1500, 0);

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var (gump, scenario) in GumpPreviewScenarios.Cases())
        {
            data.Add(gump, scenario);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Gump_LayoutFitsAndIsWellFormed(string gumpName, string scenario)
    {
        var spawner = GumpPreviewScenarios.CreateSpawner(scenario, Location, Map.Felucca);
        try
        {
            var gump = GumpPreviewScenarios.CreateGump(gumpName, spawner, scenario);
            Assert.NotNull(gump);

            var layout = GumpLayout.Compile(gump);
            DumpIfRequested(layout, scenario);

            var problems = layout.FindProblems();
            Assert.True(
                problems.Count == 0,
                $"{gumpName} ({scenario}): {problems.Count} problem(s)\n  {string.Join("\n  ", problems)}\n\n{layout.Dump()}"
            );
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Theory]
    [InlineData(false, "Name:")]
    [InlineData(true, "Smart Positioning (avoid obstacles)")]
    public void SettingsGump_OpensOnTheRequestedTab(bool openOnBehavior, string firstTabLabel)
    {
        var spawner = GumpPreviewScenarios.CreateMinimal(Location, Map.Felucca);
        try
        {
            // The client shows page 1 first, so the requested tab's content must be on page 1.
            var layout = GumpLayout.Compile(new SpawnerSettingsGump(spawner, openOnBehavior));
            var label = Assert.Single(layout.Elements, e => e.Text == firstTabLabel);
            Assert.Equal(1, label.Page);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void SettingsGump_WithoutViewer_HidesExportButton()
    {
        var spawner = GumpPreviewScenarios.CreateMinimal(Location, Map.Felucca);
        try
        {
            // Built without a viewer, the gump fails closed: the export button needs an explicit opt-in.
            var hidden = GumpLayout.Compile(new SpawnerSettingsGump(spawner));
            Assert.DoesNotContain(hidden.Elements, e => e.Text == "Export to File...");

            var shown = GumpLayout.Compile(new SpawnerSettingsGump(spawner) { ShowImportExport = true });
            Assert.Contains(shown.Elements, e => e.Text == "Export to File...");
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void TriggerGump_DescribesEveryTriggerType()
    {
        var spawner = GumpPreviewScenarios.CreateFull(Location, Map.Felucca);
        try
        {
            // The full scenario's first page: proximity, kill, speech, proximity, kill.
            var layout = GumpLayout.Compile(new TriggerConfigGump(spawner));
            var rows = layout.Elements.Where(e => e.Name == "htmlgump" && e.Text?.Contains("#F4F4F4") == true).ToList();

            Assert.Collection(
                rows,
                r => Assert.Contains("Proximity: 8 tiles (players only)", r.Text),
                r => Assert.Contains("Kill: 1 kill", r.Text),
                r => Assert.Contains("Speech: \"hello\" within 10 tiles", r.Text),
                r => Assert.Contains("Proximity: 12 tiles", r.Text),
                r => Assert.Contains("Kill: 3 kills", r.Text)
            );
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Preview_UnknownGumpName_IsNull()
    {
        var spawner = GumpPreviewScenarios.CreateMinimal(Location, Map.Felucca);
        try
        {
            Assert.Null(GumpPreviewScenarios.CreateGump("NoSuchGump", spawner, GumpPreviewScenarios.Minimal));
        }
        finally
        {
            spawner.Delete();
        }
    }

    // --- Script fields save through the checked setters and report compile errors (D4 task 10) ---

    private const string GoodScript = "spawner.Notes = \"one\"";
    private const string BadScript = "spawner.Notes = ";

    private static ModernSpawner PlaceSpawner(string name = "Rabbit")
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, name);
        spawner.MoveToWorld(Location, Map.Felucca);
        return spawner;
    }

    private static PlayerMobile NewGameMaster() => new() { Name = "gm", AccessLevel = AccessLevel.GameMaster };

    internal static void WithRelay(IReadOnlyList<(int Id, string Text)> fields, Action<RelayInfo> run)
    {
        var ids = new ushort[fields.Count];
        var ranges = new Range[fields.Count];
        var block = new List<byte>();
        for (var i = 0; i < fields.Count; i++)
        {
            var bytes = Encoding.BigEndianUnicode.GetBytes(fields[i].Text);
            ids[i] = (ushort)fields[i].Id;
            ranges[i] = new Range(block.Count, block.Count + bytes.Length);
            block.AddRange(bytes);
        }

        run(new RelayInfo(0, ReadOnlySpan<int>.Empty, ids, ranges, block.ToArray()));
    }

    [Fact]
    public void ScriptsGump_InvalidScript_KeepsOldAndReports()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, GoodScript, gm, out _));

            var messages = new List<string>();
            var saved = true;
            // Fields: 0 Activate (bad), 6 Deactivate (good), 12 BeforeSpawn (unchanged empty), 18 AfterSpawn (bad).
            WithRelay(
                [
                    ..ScriptGumpRefusalTests.Field(0, BadScript), ..ScriptGumpRefusalTests.Field(6, GoodScript),
                    ..ScriptGumpRefusalTests.Field(12), ..ScriptGumpRefusalTests.Field(18, "if")
                ],
                info => saved = new ScriptsConfigGump(spawner).SaveScripts(gm, info, messages.Add)
            );

            Assert.False(saved);
            Assert.Equal(GoodScript, spawner.GetScriptSource(SpawnerScriptHook.Activate));
            Assert.Equal(GoodScript, spawner.GetScriptSource(SpawnerScriptHook.Deactivate));
            Assert.Null(spawner.GetScriptSource(SpawnerScriptHook.AfterSpawn));
            Assert.Equal(2, messages.Count);
            Assert.StartsWith("OnActivate: ", messages[0]);
            Assert.Matches(@"\(line \d+, column \d+\)$", messages[0]);
            Assert.StartsWith("OnAfterSpawn: ", messages[1]);
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void ScriptsGump_ValidScripts_SaveWithoutReports()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            var messages = new List<string>();
            var saved = false;
            WithRelay(
                ScriptGumpRefusalTests.Field(0, GoodScript),
                info => saved = new ScriptsConfigGump(spawner).SaveScripts(gm, info, messages.Add)
            );

            Assert.True(saved);
            Assert.Empty(messages);
            Assert.Equal(GoodScript, spawner.GetScriptSource(SpawnerScriptHook.Activate));
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void ScriptsGump_UnchangedField_IsNotResaved()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        var lines = new List<string>();
        SpawnerAudit.TestSink = lines.Add;
        try
        {
            Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, GoodScript, gm, out _));
            lines.Clear();

            WithRelay(
                ScriptGumpRefusalTests.Field(0, $"  {GoodScript}  "),
                info => new ScriptsConfigGump(spawner).SaveScripts(gm, info)
            );

            Assert.Empty(lines);
        }
        finally
        {
            SpawnerAudit.TestSink = null;
            gm.Delete();
            spawner.Delete();
        }
    }

    public static TheoryData<string> UnrepresentableSources() =>
    [
        // Seven lines: one more than the field holds.
        "spawner.Notes = \"one\"\nspawner.Notes = \"two\"\nspawner.Notes = \"two\"\nspawner.Notes = \"two\"\n"
        + "spawner.Notes = \"two\"\nspawner.Notes = \"two\"\nspawner.Notes = \"two\"",
        "spawner.Notes = \"one\"\r\nspawner.Notes = \"" + new string('x', 240) + "\"",
        "spawner.Notes = \"" + new string('x', 240) + "\""
    ];

    [Theory]
    [MemberData(nameof(UnrepresentableSources))]
    public void ScriptsGump_TooLongImportedSource_IsReadOnly_AndSurvivesOk(string imported)
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        var lines = new List<string>();
        SpawnerAudit.TestSink = lines.Add;
        try
        {
            spawner.SetScriptFromImport(SpawnerScriptHook.Activate, imported, "file/0x1");
            lines.Clear();

            var layout = GumpLayout.Compile(new ScriptsConfigGump(spawner));
            Assert.DoesNotContain(layout.Strings, s => s.Contains("spawner.Notes = \"two\"") || s.Length > 239);
            Assert.Contains(layout.Strings, s => s.Contains("edit via import"));
            Assert.Empty(layout.FindProblems());

            // Whatever a client sends for the field, an OK leaves the imported source alone.
            WithRelay(
                [(0, imported.Split('\n')[0].TrimEnd('\r')), (1, ""), (2, ""), (3, ""), (4, ""), (5, ""), (6, ""), (12, ""), (18, "")],
                info => Assert.True(new ScriptsConfigGump(spawner).SaveScripts(gm, info))
            );

            Assert.Empty(lines);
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
    public void ScriptsGump_ImportedTrailingWhitespace_UneditedField_IsNotResaved()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        var lines = new List<string>();
        SpawnerAudit.TestSink = lines.Add;
        try
        {
            var imported = $"{GoodScript}   ";
            spawner.SetScriptFromImport(SpawnerScriptHook.Activate, imported, "file/0x1");
            lines.Clear();

            // The client sends back exactly what the field was rendered with.
            WithRelay(ScriptGumpRefusalTests.Field(0, imported), info => new ScriptsConfigGump(spawner).SaveScripts(gm, info));

            Assert.Empty(lines);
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
    public void EntryGumps_MultiLineImportedSource_SurvivesOk()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        var lines = new List<string>();
        SpawnerAudit.TestSink = lines.Add;
        try
        {
            const string imported = "target.Name = \"a\"\ntarget.Hue = 5";
            var entry = spawner.ModernEntries[0];
            entry.SetScriptFromImport(EntryScriptHook.Spawn, imported, "file/0x1");
            entry.SetScriptFromImport(EntryScriptHook.Death, imported, "file/0x1");
            lines.Clear();

            // The grid's one-line field cannot hold it and points at the wizard; the wizard's six-line fields can.
            var main = GumpLayout.Compile(new ModernSpawnerGump(spawner, entry));
            var wizard = GumpLayout.Compile(new SpawnerEntryWizardGump(spawner, entry));
            Assert.Contains(main.Strings, s => s.Contains("too long for this row: see the entry wizard"));
            Assert.DoesNotContain(wizard.Strings, s => s.Contains("edit via import"));
            Assert.Contains(
                wizard.Elements,
                e => e.Name == "textentrylimited" && e.Args[5] == SpawnerEntryWizardGump.OnSpawnFirstTextId + 1
                    && e.Text == "target.Hue = 5"
            );
            Assert.Empty(main.FindProblems());
            Assert.Empty(wizard.FindProblems());

            // Even a one-line field sent for it does not cut the stored source down to one line.
            WithRelay(
                [(0, "rabbit"), (1, "1"), (2, "100"), (3, ""), (4, ""), (5, "target.Name = \"a\"")],
                info => new ModernSpawnerGump(spawner).CreateArray(info, gm)
            );

            // The wizard's fields come back as rendered.
            var rendered = wizard.Elements
                .Where(e => e.Name is "textentry" or "textentrylimited")
                .Select(e => (e.Args[5], e.Text ?? ""))
                .ToList();
            WithRelay(rendered, info => new SpawnerEntryWizardGump(spawner, entry).SaveEntry(info, gm));

            Assert.Empty(lines);
            Assert.Equal(imported, entry.GetScriptSource(EntryScriptHook.Spawn));
            Assert.Equal(imported, entry.GetScriptSource(EntryScriptHook.Death));
            Assert.Equal("import:file/0x1", entry.GetScriptEditor(EntryScriptHook.Spawn));
        }
        finally
        {
            SpawnerAudit.TestSink = null;
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void EntryGump_InvalidSpawnScript_KeepsOldAndReports()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            var entry = spawner.ModernEntries[0];
            Assert.True(entry.TrySetScript(EntryScriptHook.Spawn, "target.Name = \"old\"", gm, out _));

            var messages = new List<string>();
            // Row 0: name, max count, probability, params, props, OnSpawn.
            WithRelay(
                [(0, "rabbit"), (1, "1"), (2, "100"), (3, ""), (4, ""), (5, "target.Name = ")],
                info => new ModernSpawnerGump(spawner).CreateArray(info, gm, messages.Add)
            );

            Assert.Equal("target.Name = \"old\"", entry.GetScriptSource(EntryScriptHook.Spawn));
            var message = Assert.Single(messages);
            Assert.StartsWith("OnSpawn: ", message);
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void EntryGump_NewEntryWithInvalidScript_IsNotCreated()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            var before = spawner.ModernEntries.Count;
            var messages = new List<string>();
            // Row 1 is past the existing entry, so it would create one.
            WithRelay(
                [(8, "rabbit"), (9, "1"), (10, "100"), (11, ""), (12, ""), (13, "target.Name = ")],
                info => new ModernSpawnerGump(spawner).CreateArray(info, gm, messages.Add)
            );

            Assert.Equal(before, spawner.ModernEntries.Count);
            Assert.StartsWith("OnSpawn: ", Assert.Single(messages));
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    [Fact]
    public void EntryWizard_InvalidDespawnScript_KeepsOldAndReports()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        var spawner = PlaceSpawner();
        var gm = NewGameMaster();
        try
        {
            var entry = spawner.ModernEntries[0];
            Assert.True(entry.TrySetScript(EntryScriptHook.Death, "target.Name = \"old\"", gm, out _));

            var messages = new List<string>();
            var saved = true;
            // The wizard's OnSpawn and OnDespawn fields.
            WithRelay(
                [
                    ..ScriptGumpRefusalTests.Field(SpawnerEntryWizardGump.OnSpawnFirstTextId, "target.Name = \"new\""),
                    ..ScriptGumpRefusalTests.Field(SpawnerEntryWizardGump.OnDespawnFirstTextId, "target.Name = ")
                ],
                info => saved = new SpawnerEntryWizardGump(spawner, entry).SaveEntry(info, gm, messages.Add)
            );

            Assert.False(saved);
            Assert.Equal("target.Name = \"new\"", entry.GetScriptSource(EntryScriptHook.Spawn));
            Assert.Equal("target.Name = \"old\"", entry.GetScriptSource(EntryScriptHook.Death));
            Assert.StartsWith("OnDespawn: ", Assert.Single(messages));
        }
        finally
        {
            gm.Delete();
            spawner.Delete();
        }
    }

    private static void DumpIfRequested(GumpLayout layout, string scenario)
    {
        var dir = Environment.GetEnvironmentVariable("MODERNSPAWNER_GUMP_DUMP");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        var lines = new List<string> { layout.Dump(), "Problems:" };
        lines.AddRange(layout.FindProblems());
        lines.Add("");
        lines.Add("Raw layout:");
        lines.Add(layout.RawLayout);
        File.WriteAllLines(Path.Combine(dir, $"{layout.TypeName}.{scenario}.txt"), lines);
    }
}
