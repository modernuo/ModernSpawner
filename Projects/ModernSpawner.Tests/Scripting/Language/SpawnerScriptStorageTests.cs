using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Server.Accounting;
using Server.Accounting.Security;
using Server.Commands;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.ModernSpawner.Triggers;
using Server.Engines.Spawners;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// Storage of spawner and entry scripts (spec §6.3): plain string fields with their last editor, set through
/// checked setters, shared compiled programs that carry no owner, and imports that keep invalid sources inert.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnerScriptStorageTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);

    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<Mobile> _mobiles = [];
    private readonly List<Account> _accounts = [];
    private readonly List<string> _lines = [];

    public SpawnerScriptStorageTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        SpawnerAudit.TestSink = _lines.Add;

        // The fixture does not configure account security; a cheap algorithm lets the tests build accounts.
        if (AccountSecurity.CurrentAlgorithm == PasswordProtectionAlgorithm.None)
        {
            AccountSecurity.CurrentAlgorithm = PasswordProtectionAlgorithm.SHA2;
        }
    }

    public void Dispose()
    {
        SpawnerAudit.TestSink = null;
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();

        foreach (var spawner in _spawners)
        {
            foreach (var spawned in new List<ISpawnable>(spawner.Spawned.Keys))
            {
                spawned.Delete();
            }

            spawner.Delete();
        }

        foreach (var mobile in _mobiles)
        {
            mobile.Delete();
        }

        foreach (var account in _accounts)
        {
            account.Delete();
        }
    }

    private ModernSpawner Place(params ReadOnlySpan<string> names)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, names);
        spawner.MoveToWorld(Home, Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private Mobile NewStaff(AccessLevel level, string username)
    {
        var account = new Account($"{username}-{Guid.NewGuid():N}", "hunter2");
        _accounts.Add(account);

        var mobile = new PlayerMobile { Name = username, AccessLevel = level };
        mobile.Account = account;
        _mobiles.Add(mobile);
        return mobile;
    }

    private static string Describe(IReadOnlyList<ScriptError> errors) => errors.Count > 0 ? errors[0].ToString() : "no errors";

    private static string EditorOf(Mobile mobile) => $"{mobile.Account.Username}/{mobile.Serial}";

    [Fact]
    public void TrySetScript_Invalid_KeepsOld_ReturnsErrors()
    {
        var spawner = Place("Rabbit");
        var gm = NewStaff(AccessLevel.GameMaster, "gm");

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, "spawner.Notes = \"one\"", gm, out var errors));
        Assert.Empty(errors);

        Assert.False(spawner.TrySetScript(SpawnerScriptHook.Activate, "spawner.Notes = ", gm, out errors));
        Assert.NotEmpty(errors);
        Assert.Equal("spawner.Notes = \"one\"", spawner.GetScriptSource(SpawnerScriptHook.Activate));
        Assert.True(spawner.GetScript(SpawnerScriptHook.Activate).IsValid);

        var entry = spawner.ModernEntries[0];
        Assert.False(entry.TrySetScript(EntryScriptHook.Spawn, "cancel()", gm, out errors));
        Assert.NotEmpty(errors);
        Assert.Null(entry.GetScriptSource(EntryScriptHook.Spawn));
    }

    [Fact]
    public void TrySetScript_BelowEditLevel_Denied()
    {
        var spawner = Place("Rabbit");
        var counselor = NewStaff(AccessLevel.Counselor, "counselor");

        Assert.False(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "spawner.Notes = \"x\"", counselor, out var errors));
        var error = Assert.Single(errors);
        Assert.Equal(new ScriptError("access denied", 0, 0), error);
        Assert.Null(spawner.GetScriptSource(SpawnerScriptHook.BeforeSpawn));

        Assert.False(
            spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Death, "target.Name = \"x\"", counselor, out errors)
        );
        Assert.Equal(new ScriptError("access denied", 0, 0), Assert.Single(errors));
        Assert.Null(spawner.ModernEntries[0].GetScriptSource(EntryScriptHook.Death));
        Assert.Empty(_lines);
    }

    [Fact]
    public void TrySetScript_Valid_RecordsEditor_AndAudits()
    {
        var spawner = Place("Rabbit");
        var gm = NewStaff(AccessLevel.GameMaster, "auditor");

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.AfterSpawn, "spawner.Notes = \"after\"", gm, out _));

        Assert.Equal("spawner.Notes = \"after\"", spawner.GetScriptSource(SpawnerScriptHook.AfterSpawn));
        Assert.Equal(EditorOf(gm), spawner.GetScriptEditor(SpawnerScriptHook.AfterSpawn));
        var line = Assert.Single(_lines);
        Assert.Contains("changed script 'AfterSpawn'", line);
        Assert.Contains(spawner.Serial.ToString(), line);
        Assert.Contains("new='spawner.Notes = \"after\"'", line);

        var entry = spawner.ModernEntries[0];
        Assert.True(entry.TrySetScript(EntryScriptHook.Spawn, "delete(target)", gm, out _));
        Assert.Equal(EditorOf(gm), entry.GetScriptEditor(EntryScriptHook.Spawn));
        Assert.Equal(2, _lines.Count);
        Assert.Contains("changed script 'EntrySpawn'", _lines[1]);

        // The runtime audit line names the stored editor of the script that acted.
        spawner.Spawn();
        Assert.Contains(_lines, l => l.Contains("script delete:") && l.Contains($"editor {EditorOf(gm)}"));
    }

    [Fact]
    public void TrySetScript_NoAccount_RecordsNone()
    {
        var spawner = Place("Rabbit");
        var gm = new PlayerMobile { Name = "no account", AccessLevel = AccessLevel.GameMaster };
        _mobiles.Add(gm);

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, "spawner.Notes = \"x\"", gm, out var errors), Describe(errors));
        Assert.Equal($"none/{gm.Serial}", spawner.GetScriptEditor(SpawnerScriptHook.Activate));
    }

    [Fact]
    public void SameSource_TwoSpawners_SharesProgram_NoOwnerFields()
    {
        var gm = NewStaff(AccessLevel.GameMaster, "sharer");
        var first = Place("Rabbit");
        var second = Place("Rabbit");

        // Two distinct string instances with the same text.
        var source = string.Concat("spawner.Notes = ", "\"shared\"");
        Assert.True(first.TrySetScript(SpawnerScriptHook.BeforeSpawn, source, gm, out _));
        Assert.True(second.TrySetScript(SpawnerScriptHook.BeforeSpawn, new string(source.AsSpan()), gm, out _));

        Assert.Same(first.GetScript(SpawnerScriptHook.BeforeSpawn), second.GetScript(SpawnerScriptHook.BeforeSpawn));

        // A shared program can carry nothing that belongs to one spawner.
        foreach (var field in typeof(CompiledScript).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            Assert.False(typeof(IEntity).IsAssignableFrom(field.FieldType), field.Name);
            Assert.NotEqual(typeof(Serial), field.FieldType);
            Assert.NotEqual(typeof(ModernSpawnerEntry), field.FieldType);
        }
    }

    [Fact]
    public void Delete_Spawner_LeavesNoRegistryState()
    {
        Assert.Null(typeof(ModernSpawner).Assembly.GetType("Server.Engines.ModernSpawner.Scripting.ScriptRegistry"));

        foreach (var field in typeof(ModernSpawner).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
        {
            if (field.Name.Contains("Script", StringComparison.Ordinal))
            {
                Assert.NotEqual(typeof(Serial), field.FieldType);
            }
        }

        var gm = NewStaff(AccessLevel.GameMaster, "deleter");
        var spawner = Place("Rabbit");
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Deactivate, "spawner.Notes = \"gone\"", gm, out _));
        var script = spawner.GetScript(SpawnerScriptHook.Deactivate);

        spawner.Delete();

        // Nothing outside the spawner held the script: its fields still give the same program, and an identical
        // source on a new spawner compiles to the same shared, ownerless program.
        Assert.Same(script, spawner.GetScript(SpawnerScriptHook.Deactivate));
        var other = Place("Rabbit");
        Assert.True(other.TrySetScript(SpawnerScriptHook.Deactivate, "spawner.Notes = \"gone\"", gm, out _));
        Assert.Same(script, other.GetScript(SpawnerScriptHook.Deactivate));
    }

    [Fact]
    public void BeforeSpawn_Failure_CancelsSpawn()
    {
        var gm = NewStaff(AccessLevel.GameMaster, "gate");
        var spawner = Place("Rabbit");

        // trigMob is nil on a manual spawn, so writing through it is a runtime failure: the gate fails closed.
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "trigMob.Name = \"x\"", gm, out _));
        spawner.Spawn();
        Assert.Empty(spawner.Spawned);

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "cancel()", gm, out _));
        spawner.Spawn();
        Assert.Empty(spawner.Spawned);

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "spawner.Notes = \"open\"", gm, out _));
        spawner.Spawn();
        Assert.Single(spawner.Spawned);
        Assert.Equal("open", spawner.Notes);
    }

    [Fact]
    public void BeforeSpawn_InvalidStoredScript_VetoesSpawn()
    {
        var spawner = Place("Rabbit");

        // Ruling R20: a gate that does not compile fails closed, like a runtime failure.
        spawner.SetScriptFromImport(SpawnerScriptHook.BeforeSpawn, "spawner.Notes = ", null);
        Assert.False(spawner.GetScript(SpawnerScriptHook.BeforeSpawn).IsValid);

        spawner.Spawn();
        Assert.Empty(spawner.Spawned);

        spawner.Respawn();
        Assert.Empty(spawner.Spawned);

        // An empty source is valid and never vetoes.
        spawner.SetScriptFromImport(SpawnerScriptHook.BeforeSpawn, null, null);
        spawner.Spawn();
        Assert.Single(spawner.Spawned);
    }

    [Fact]
    public void Binary_RoundTrip_CarriesSourcesAndEditors()
    {
        var gm = NewStaff(AccessLevel.GameMaster, "saver");
        var spawner = Place("Rabbit");
        var entry = spawner.ModernEntries[0];

        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, "spawner.Notes = \"a\"", gm, out _));
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Deactivate, "spawner.Notes = \"d\"", gm, out _));
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "spawner.Notes = \"b\"", gm, out _));
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.AfterSpawn, "spawner.Notes = \"f\"", gm, out _));
        Assert.True(entry.TrySetScript(EntryScriptHook.Spawn, "target.Name = \"s\"", gm, out _));
        Assert.True(entry.TrySetScript(EntryScriptHook.Death, "target.Name = \"k\"", gm, out _));

        var writer = new BufferWriter(true);
        spawner.Serialize(writer);
        var bytes = writer.Buffer.AsSpan(0, (int)writer.Position).ToArray();

        var loaded = new ModernSpawner((Serial)0x40004250u);
        _spawners.Add(loaded);
        loaded.Deserialize(new BufferReader(bytes));

        var editor = EditorOf(gm);
        foreach (var hook in (SpawnerScriptHook[])Enum.GetValues(typeof(SpawnerScriptHook)))
        {
            Assert.Equal(spawner.GetScriptSource(hook), loaded.GetScriptSource(hook));
            Assert.Equal(editor, loaded.GetScriptEditor(hook));
            Assert.True(loaded.GetScript(hook).IsValid);
        }

        var loadedEntry = loaded.ModernEntries[0];
        Assert.Equal("target.Name = \"s\"", loadedEntry.GetScriptSource(EntryScriptHook.Spawn));
        Assert.Equal("target.Name = \"k\"", loadedEntry.GetScriptSource(EntryScriptHook.Death));
        Assert.Equal(editor, loadedEntry.GetScriptEditor(EntryScriptHook.Spawn));
        Assert.Equal(editor, loadedEntry.GetScriptEditor(EntryScriptHook.Death));
    }

    [Fact]
    public void Dupe_CarriesSourcesAndEditors()
    {
        var gm = NewStaff(AccessLevel.GameMaster, "duper");
        var spawner = Place("Rabbit");
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.AfterSpawn, "spawner.Notes = \"f\"", gm, out _));
        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Death, "target.Name = \"k\"", gm, out _));

        var copy = new ModernSpawner();
        _spawners.Add(copy);
        spawner.Dupe(copy);

        Assert.Equal("spawner.Notes = \"f\"", copy.GetScriptSource(SpawnerScriptHook.AfterSpawn));
        Assert.Equal(EditorOf(gm), copy.GetScriptEditor(SpawnerScriptHook.AfterSpawn));
        Assert.Equal("target.Name = \"k\"", copy.ModernEntries[0].GetScriptSource(EntryScriptHook.Death));
        Assert.Equal(EditorOf(gm), copy.ModernEntries[0].GetScriptEditor(EntryScriptHook.Death));
    }

    [Fact]
    public void Dto_RoundTrip_CarriesSourcesAndEditors()
    {
        var gm = NewStaff(AccessLevel.GameMaster, "dto");
        var spawner = Place("Rabbit");
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, "spawner.Notes = \"a\"", gm, out _));
        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Spawn, "target.Name = \"s\"", gm, out _));

        var json = SpawnerJsonSerializer.SerializeCompact<List<SpawnerDto>>([spawner.ToDto()]);
        Assert.Contains("onActivateScriptEditor", json);
        Assert.Contains("onSpawnScriptEditor", json);
        var dtos = JsonSerializer.Deserialize<List<SpawnerDto>>(json, SpawnerJsonSerializer.Options);
        _lines.Clear();
        var restored = (ModernSpawner)dtos[0].ToSpawner();
        _spawners.Add(restored);

        Assert.Equal("spawner.Notes = \"a\"", restored.GetScriptSource(SpawnerScriptHook.Activate));
        Assert.Equal($"import:{EditorOf(gm)}", restored.GetScriptEditor(SpawnerScriptHook.Activate));
        Assert.Equal("target.Name = \"s\"", restored.ModernEntries[0].GetScriptSource(EntryScriptHook.Spawn));
        Assert.Equal($"import:{EditorOf(gm)}", restored.ModernEntries[0].GetScriptEditor(EntryScriptHook.Spawn));

        // [ImportSpawners reaches ApplyModernDto through ToSpawner, so the import is audited there.
        var line = Assert.Single(_lines);
        Assert.Contains("imported 1 spawner(s)", line);
        Assert.Contains(restored.Serial.ToString(), line);
    }

    [Fact]
    public void OwnJson_RoundTrip_CarriesSourcesAndEditors()
    {
        var gm = NewStaff(AccessLevel.GameMaster, "json");
        var spawner = Place("Rabbit");
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.BeforeSpawn, "spawner.Notes = \"b\"", gm, out _));
        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Spawn, "target.Name = \"s\"", gm, out _));
        Assert.True(spawner.ModernEntries[0].TrySetScript(EntryScriptHook.Death, "target.Name = \"k\"", gm, out _));

        var data = SpawnerJsonImporter.FromJson(SpawnerJsonExporter.ToJson(spawner));
        var restored = SpawnerJsonImporter.CreateSpawner(data, Map.Felucca);
        _spawners.Add(restored);

        Assert.Equal("spawner.Notes = \"b\"", restored.GetScriptSource(SpawnerScriptHook.BeforeSpawn));
        Assert.Equal($"import:{EditorOf(gm)}", restored.GetScriptEditor(SpawnerScriptHook.BeforeSpawn));
        var entry = restored.ModernEntries[0];
        Assert.Equal("target.Name = \"s\"", entry.GetScriptSource(EntryScriptHook.Spawn));
        Assert.Equal("target.Name = \"k\"", entry.GetScriptSource(EntryScriptHook.Death));
        Assert.Equal($"import:{EditorOf(gm)}", entry.GetScriptEditor(EntryScriptHook.Spawn));
        Assert.Equal($"import:{EditorOf(gm)}", entry.GetScriptEditor(EntryScriptHook.Death));
    }

    [Theory]
    [InlineData(null, "import")]
    [InlineData("", "import")]
    [InlineData("acct/0x1", "import:acct/0x1")]
    [InlineData("import", "import")]
    [InlineData("import:acct/0x1", "import:acct/0x1")]
    public void ImportedEditor_IsMarkedAsAnImport(string fileEditor, string stored)
    {
        Assert.Equal(stored, ScriptEditing.ImportedEditor(fileEditor));
    }

    [Fact]
    public void ApplyConfiguration_FromAFile_IsAudited()
    {
        var gm = NewStaff(AccessLevel.GameMaster, "applier");
        var spawner = Place("Rabbit");
        Directory.CreateDirectory(SpawnerFileManager.ExportRoot);
        var name = $"ms-audit-{Guid.NewGuid():N}.json";
        var path = Path.Combine(SpawnerFileManager.ExportRoot, name);
        File.WriteAllText(path, """{ "name": "Audited Import" }""");
        try
        {
            _lines.Clear();

            SpawnerFileManager.ApplyConfiguration(spawner, name, gm);

            var line = Assert.Single(_lines);
            Assert.Contains("imported 1 spawner(s)", line);
            Assert.Contains(name, line);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Import_InvalidScript_StoredInert_NotRun()
    {
        var entryData = new ModernSpawnerEntry("Rabbit") { OnSpawnScript = "target.Name = " };
        var dto = new ModernSpawnerDto
        {
            Guid = Guid.NewGuid(),
            Location = Home,
            Map = Map.Felucca,
            Count = 1,
            MinDelay = TimeSpan.FromMinutes(5),
            MaxDelay = TimeSpan.FromMinutes(10),
            HomeRange = 5,
            Entries = [entryData],
            OnAfterSpawnScript = "spawner.Notes = ",
            OnActivateScript = "spawner.Notes = \"ran\""
        };

        var spawner = (ModernSpawner)dto.ToSpawner();
        _spawners.Add(spawner);
        spawner.MoveToWorld(Home, Map.Felucca);

        // Stored as they came, with their errors, and marked as imported.
        Assert.Equal("spawner.Notes = ", spawner.GetScriptSource(SpawnerScriptHook.AfterSpawn));
        Assert.False(spawner.GetScript(SpawnerScriptHook.AfterSpawn).IsValid);
        Assert.Equal("import", spawner.GetScriptEditor(SpawnerScriptHook.AfterSpawn));
        var entry = spawner.ModernEntries[0];
        Assert.Equal("target.Name = ", entry.GetScriptSource(EntryScriptHook.Spawn));
        Assert.False(entry.GetScript(EntryScriptHook.Spawn).IsValid);
        Assert.Equal("import", entry.GetScriptEditor(EntryScriptHook.Spawn));

        // Never run: the spawn happens, and nothing an invalid script names is touched.
        spawner.Spawn();
        var spawned = Assert.Single(spawner.Spawned).Key;
        Assert.Null(spawner.Notes);
        Assert.NotEqual("", ((Mobile)spawned).Name);

        // Own JSON: an invalid script arrives inert too, with the editor the file recorded, marked as imported.
        var data = new SpawnerExportData
        {
            Name = "json inert",
            Location = new LocationData { X = Home.X, Y = Home.Y, Z = Home.Z, Map = Map.Felucca },
            Scripts = new ScriptsData { OnBeforeSpawn = "spawner.Notes = ", OnBeforeSpawnEditor = "someone/0x1" }
        };
        var fromJson = SpawnerJsonImporter.CreateSpawner(data, Map.Felucca);
        _spawners.Add(fromJson);
        Assert.Equal("spawner.Notes = ", fromJson.GetScriptSource(SpawnerScriptHook.BeforeSpawn));
        Assert.False(fromJson.GetScript(SpawnerScriptHook.BeforeSpawn).IsValid);
        Assert.Equal("import:someone/0x1", fromJson.GetScriptEditor(SpawnerScriptHook.BeforeSpawn));
    }

    [Fact]
    public void InvalidWhen_StoredInert_EvaluatesFalse()
    {
        var spawner = Place("Rabbit");
        var trigger = TriggerSystem.Instance.ParseTrigger("proximity:8:true:false:0:0:when:trigMob.Fame >");

        // Kept rather than dropped: the trigger must not fire unconditioned, and a save writes it back as it was.
        Assert.NotNull(trigger.When);
        Assert.False(trigger.When.IsValid);
        Assert.EndsWith(":when:trigMob.Fame >", trigger.Serialize());
        Assert.False(ScriptRunner.EvaluateCondition(trigger.When, spawner, null, null));
    }

    [Fact]
    public void ImportCommand_IsAudited()
    {
        var developer = NewStaff(AccessLevel.Developer, "importer");
        var source = Place("Rabbit");
        source.Name = "audited import";

        var relative = $"import-audit-{Guid.NewGuid():N}.json";
        var path = Path.Combine(Core.BaseDirectory, relative);
        File.WriteAllText(path, SpawnerJsonSerializer.SerializeCompact(new List<SpawnerDto> { source.ToDto() }));
        try
        {
            var before = new HashSet<Item>(World.Items.Values);
            ModernSpawnerCommands.ImportModernSpawners_OnCommand(
                new CommandEventArgs(developer, "ImportModernSpawners", relative, [relative])
            );

            foreach (var item in new List<Item>(World.Items.Values))
            {
                if (item is ModernSpawner imported && !before.Contains(item))
                {
                    _spawners.Add(imported);
                }
            }

            Assert.Contains(_lines, l => l.Contains("imported 1 spawner(s) from") && l.Contains(relative));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
