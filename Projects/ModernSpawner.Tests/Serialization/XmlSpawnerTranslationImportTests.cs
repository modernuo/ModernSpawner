using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.ModernSpawner.Triggers;
using Server.Engines.Spawners;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Serialization;

/// <summary>
/// End to end: <see cref="XmlSpawnerImporter" /> runs every <c>Objects2</c> spawn string through the translator,
/// against the synthetic golden fixture <c>Fixtures/XmlSpawner/translation.xml</c> (one <c>Points</c> per case).
/// Anything untranslated imports the spawner stopped, with the original in its Notes and the report.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class XmlSpawnerTranslationImportTests : IDisposable
{
    private const string NamePrefix = "XmlTranslation ";

    private static readonly string FixturePath =
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "XmlSpawner", "translation.xml");

    public XmlSpawnerTranslationImportTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();

        foreach (var spawner in FindAllImported())
        {
            foreach (var spawned in new List<ISpawnable>(spawner.Spawned.Keys))
            {
                spawned.Delete();
            }

            spawner.Delete();
        }
    }

    private static List<ModernSpawner> FindAllImported()
    {
        var found = new List<ModernSpawner>();
        foreach (var item in World.Items.Values)
        {
            if (item is ModernSpawner spawner && spawner.Name?.StartsWith(NamePrefix, StringComparison.Ordinal) == true)
            {
                found.Add(spawner);
            }
        }

        return found;
    }

    private static ModernSpawner FindByName(string name)
    {
        foreach (var spawner in FindAllImported())
        {
            if (spawner.Name == name)
            {
                return spawner;
            }
        }

        Assert.Fail($"No imported ModernSpawner named '{name}' was found in the world.");
        return null;
    }

    /// <summary>Imports one case of the fixture on its own, so the result counts only that spawner.</summary>
    private static (ModernSpawner Spawner, XmlSpawnerImporter.ImportResult Result) ImportCase(string caseName)
    {
        var name = NamePrefix + caseName;
        var doc = new XmlDocument();
        doc.Load(FixturePath);

        XmlElement point = null;
        foreach (XmlElement candidate in doc.GetElementsByTagName("Points"))
        {
            if (candidate["Name"]?.InnerText == name)
            {
                point = candidate;
                break;
            }
        }

        Assert.NotNull(point);

        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, $"<Spawns>{point.OuterXml}</Spawns>");
            var result = XmlSpawnerImporter.ImportFromFile(tempFile, respawn: true);
            Assert.Equal(1, result.Imported);
            Assert.Empty(result.Errors);
            return (FindByName(name), result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void Plain_ImportsRunning_WithScript()
    {
        var (spawner, result) = ImportCase("plain");

        Assert.True(spawner.Running);
        Assert.Equal(0, result.Stopped);
        Assert.Empty(result.Notes);

        // MaxCount is the spawner's Count; the entry's MX=2 still caps the entry, so the respawn fills two.
        Assert.Equal(5, spawner.Count);
        Assert.Equal(2, spawner.Spawned.Count);

        var entry = Assert.Single(spawner.ModernEntries);
        Assert.Equal("Orc", entry.SpawnedName);
        Assert.Equal(2, entry.SpawnedMaxCount);
        Assert.Equal("target.Hue = random(1, 10)", entry.GetScriptSource(EntryScriptHook.Spawn));
        Assert.True(entry.GetScript(EntryScriptHook.Spawn).IsValid);
    }

    [Fact]
    public void Actions_ActionEntriesAndCarriedWhen()
    {
        var (spawner, result) = ImportCase("actions");

        Assert.True(spawner.Running);
        Assert.Equal(0, result.Stopped);
        Assert.Equal(3, spawner.ModernEntries.Count);

        var actions = new List<ModernSpawnerEntry>(spawner.ModernEntries).FindAll(e => e.SpawnedName == "");
        Assert.Equal(2, actions.Count);
        Assert.All(actions, a => Assert.True(a.IsActionEntry));
        Assert.All(actions, a => Assert.False(string.IsNullOrEmpty(a.GetScriptSource(EntryScriptHook.Spawn))));

        var proximity = Assert.Single(
            spawner.TriggerDefinitions,
            d => d.Text.StartsWith("proximity:5:", StringComparison.Ordinal)
        );
        Assert.Contains(":when:", proximity.Text);
        Assert.Contains("carries(trigMob, \"Item\", \"Quest Token\")", proximity.Text);

        var trigger = TriggerSystem.Instance.ParseTrigger(proximity.Text);
        Assert.NotNull(trigger.When);
        Assert.True(trigger.When.IsValid);
    }

    [Fact]
    public void CrossSpawner_ImportsStopped_NotesHaveOriginal()
    {
        var (spawner, result) = ImportCase("crossSpawner");

        Assert.False(spawner.Running);
        Assert.Contains("XmlSpawner not imported: SPAWN,Other,1", spawner.Notes);

        var line = Assert.Single(result.Notes);
        Assert.StartsWith($"{spawner.Name}: not imported: SPAWN,Other,1 (", line);
        Assert.EndsWith("); imported stopped", line);
        Assert.Equal(1, result.Stopped);

        var entry = Assert.Single(spawner.ModernEntries);
        Assert.Equal("Orc", entry.SpawnedName);

        // A stopped spawner is not respawned on import.
        Assert.Empty(spawner.Spawned);
    }

    [Fact]
    public void OnlyUntranslated_StoppedWithNoEntries()
    {
        var (spawner, result) = ImportCase("onlyUntranslated");

        Assert.False(spawner.Running);
        Assert.Empty(spawner.ModernEntries);
        Assert.Equal(1, result.Stopped);
        Assert.Contains("XmlSpawner not imported: GUMP,x/y (", spawner.Notes);
        Assert.Contains(result.Notes, n => n.StartsWith($"{spawner.Name}: not imported: GUMP,x/y (", StringComparison.Ordinal));

        // Review Focus 5: a later Respawn() on the empty spawner does not throw.
        Assert.Null(Record.Exception(spawner.Respawn));
    }

    [Fact]
    public void Condition_SetsEntryCondition()
    {
        var (spawner, result) = ImportCase("condition");

        Assert.True(spawner.Running);
        Assert.Equal(0, result.Stopped);

        var entry = Assert.Single(spawner.ModernEntries);
        Assert.Equal("Orc", entry.SpawnedName);
        Assert.Equal("trigMob ~= nil and (trigMob.Karma < 0)", entry.GetScriptSource(EntryScriptHook.Condition));
        Assert.True(entry.GetScript(EntryScriptHook.Condition).IsValid);
    }

    [Fact]
    public void Braces_NameScript()
    {
        var (spawner, result) = ImportCase("braces");

        Assert.True(spawner.Running);
        Assert.Equal(0, result.Stopped);

        var entry = Assert.Single(spawner.ModernEntries);
        Assert.Equal("Orc", entry.SpawnedName);
        Assert.Equal(1, entry.SpawnedMaxCount);
        Assert.Equal("target.Name = \"Orc \" .. random(1, 9)", entry.GetScriptSource(EntryScriptHook.Spawn));
    }

    [Fact]
    public void IsRunningFalse_ImportsStopped_NotRespawned()
    {
        var (spawner, result) = ImportCase("disabled");

        Assert.False(spawner.Running);
        Assert.Equal(3, spawner.Count);
        Assert.Empty(spawner.Spawned);

        // Disabled in the file is not untranslated content: no Notes, no report line, not counted as stopped.
        Assert.Equal(0, result.Stopped);
        Assert.Empty(result.Notes);
        Assert.True(string.IsNullOrEmpty(spawner.Notes));
    }

    [Fact]
    public void UnknownCarriedType_ImportsStopped_TriggerWithoutWhen()
    {
        var (spawner, result) = ImportCase("unknownCarried");

        Assert.False(spawner.Running);
        Assert.Equal(1, result.Stopped);
        Assert.Empty(spawner.Spawned);

        const string original = "ItemTriggerName=Token,NoSuchItemType";
        const string reason = "unknown item type NoSuchItemType";
        Assert.Equal($"XmlSpawner not imported: {original} ({reason})", spawner.Notes);
        Assert.Equal($"{spawner.Name}: not imported: {original} ({reason}); imported stopped", Assert.Single(result.Notes));

        var proximity = Assert.Single(spawner.TriggerDefinitions);
        Assert.Equal("proximity:5:true:false:5:0", proximity.Text);
    }

    [Fact]
    public void WhenThatDoesNotCompile_ImportsStopped_TriggerWithoutWhen()
    {
        var (spawner, result) = ImportCase("whenNoCompile");

        Assert.False(spawner.Running);
        Assert.Equal(1, result.Stopped);
        Assert.Empty(spawner.Spawned);

        // Both tests translated, but their joined when: does not compile, so they are one piece together.
        const string original = "PlayerPropertyName=TRIGMOB.Karma)<0; ItemTriggerName=Quest Token";
        var line = Assert.Single(result.Notes);
        Assert.StartsWith($"{spawner.Name}: not imported: {original} (does not compile: ", line);
        Assert.EndsWith("); imported stopped", line);
        Assert.StartsWith($"XmlSpawner not imported: {original} (does not compile: ", spawner.Notes);

        var proximity = Assert.Single(spawner.TriggerDefinitions);
        Assert.Equal("proximity:5:true:false:5:0", proximity.Text);
    }

    [Fact]
    public void AllStoredScriptsCompile()
    {
        var result = XmlSpawnerImporter.ImportFromFile(FixturePath, respawn: true);

        Assert.Equal(9, result.Imported);
        Assert.Equal(0, result.Failed);
        Assert.Equal(4, result.Stopped);

        var spawners = FindAllImported();
        Assert.Equal(9, spawners.Count);

        foreach (var spawner in spawners)
        {
            foreach (var entry in spawner.ModernEntries)
            {
                foreach (var hook in (ReadOnlySpan<EntryScriptHook>)[EntryScriptHook.Spawn, EntryScriptHook.Condition])
                {
                    if (!string.IsNullOrEmpty(entry.GetScriptSource(hook)))
                    {
                        Assert.True(entry.GetScript(hook).IsValid, $"{spawner.Name} {entry.SpawnedName} {hook}");
                    }
                }
            }

            foreach (var definition in spawner.TriggerDefinitions)
            {
                var when = TriggerSystem.Instance.ParseTrigger(definition.Text)?.When;
                Assert.True(when == null || when.IsValid, $"{spawner.Name} {definition.Text}");
            }
        }
    }

    [Fact]
    public void LegacyObjects_AreTranslatedToo()
    {
        var name = NamePrefix + "legacy";
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(
                tempFile,
                $"<Spawns><Points><Name>{name}</Name><Map>Felucca</Map><CentreX>1530</CentreX><CentreY>1500</CentreY>" +
                "<CentreZ>0</CentreZ><MaxCount>5</MaxCount><IsRunning>True</IsRunning>" +
                "<Objects>Orc/Hue/RND,1,10=3:GUMP,x/y=1</Objects></Points></Spawns>"
            );

            var result = XmlSpawnerImporter.ImportFromFile(tempFile, respawn: false);

            Assert.Equal(1, result.Imported);
            Assert.Equal(1, result.Stopped);

            var spawner = FindByName(name);
            var entry = Assert.Single(spawner.ModernEntries);
            Assert.Equal("Orc", entry.SpawnedName);
            Assert.Equal(3, entry.SpawnedMaxCount);
            Assert.Equal("target.Hue = random(1, 10)", entry.GetScriptSource(EntryScriptHook.Spawn));
            Assert.Contains("XmlSpawner not imported: GUMP,x/y (", spawner.Notes);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
