using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Gumps;
using Server.Mobiles;
using Server.Network;
using Server.Tests.Network;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// A refused save, or a help button, re-sends the script gump with the typed text still in its field, the
/// text's compile status under it, and the client opening on that field's page.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ScriptGumpRefusalTests : IDisposable
{
    private const int ScriptsSave = 1;
    private const int ScriptsHelpAfterSpawn = 13;
    private const int WizardSave = 1;
    private const int WizardHelpCondition = 15;

    private readonly List<Mobile> _mobiles = [];
    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<string> _audit = [];

    public ScriptGumpRefusalTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        SpawnerAudit.TestSink = _audit.Add;
    }

    public void Dispose()
    {
        SpawnerAudit.TestSink = null;
        ModernSpawnerAccess.SetForTests();
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }

        foreach (var mobile in _mobiles)
        {
            mobile.Delete();
        }
    }

    private ModernSpawner Place()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private PlayerMobile NewConnectedGameMaster()
    {
        var mobile = new PlayerMobile { Name = "gm", AccessLevel = AccessLevel.GameMaster };
        _mobiles.Add(mobile);
        // CreateTestNetState sets the engine clock to the wall clock; put back the suite's seeded clock, which
        // the wall-time window tests rely on.
        var now = Core._now;
        var state = PacketTestUtilities.CreateTestNetState();
        Core._now = now;
        mobile.NetState = state;
        state.Mobile = mobile;
        return mobile;
    }

    /// <summary>All six lines of a field, as a client sends them back.</summary>
    internal static (int Id, string Text)[] Field(int firstId, params string[] lines)
    {
        var field = new (int, string)[ScriptGumpSave.FieldLines];
        for (var i = 0; i < field.Length; i++)
        {
            field[i] = (firstId + i, i < lines.Length ? lines[i] : "");
        }

        return field;
    }

    private static void Respond(BaseGump gump, Mobile from, int buttonId, IReadOnlyList<(int Id, string Text)> fields)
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

        gump.OnResponse(from.NetState, new RelayInfo(buttonId, ReadOnlySpan<int>.Empty, ids, ranges, block.ToArray()));
    }

    private static GumpElement Line(GumpLayout layout, int textId) =>
        Assert.Single(layout.Elements, e => e.Name == "textentrylimited" && e.Args[5] == textId);

    [Fact]
    public void ScriptsGump_RefusedSave_ShowsTypedTextAndError_OnItsPage()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        var first = ScriptsConfigGump.FirstTextId(SpawnerScriptHook.AfterSpawn);

        // OnAfterSpawn is on the second page; its second line does not compile.
        Respond(new ScriptsConfigGump(spawner), gm, ScriptsSave, Field(first, "sound(0x1F5)", "spawner.Notes = "));

        Assert.Null(spawner.GetScriptSource(SpawnerScriptHook.AfterSpawn));
        var resent = gm.FindGump<ScriptsConfigGump>();
        Assert.NotNull(resent);

        var layout = GumpLayout.Compile(resent);
        Assert.Equal("sound(0x1F5)", Line(layout, first).Text);
        Assert.Equal("spawner.Notes =", Line(layout, first + 1).Text);
        Assert.Contains(layout.Strings, s => s.Contains("line 2, col "));
        Assert.Equal(1, Line(layout, first).Page);
        Assert.Equal(2, Line(layout, ScriptsConfigGump.FirstTextId(SpawnerScriptHook.Activate)).Page);
        Assert.Empty(layout.FindProblems());

        // Correcting the text in the re-sent gump saves it.
        Respond(resent, gm, ScriptsSave, Field(first, "sound(0x1F5)", "spawner.Notes = \"done\""));

        Assert.Equal("sound(0x1F5)\nspawner.Notes = \"done\"", spawner.GetScriptSource(SpawnerScriptHook.AfterSpawn));
        Assert.Single(_audit);
    }

    [Fact]
    public void ScriptsGump_HelpOnSecondPage_KeepsPageAndTypedText()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        var first = ScriptsConfigGump.FirstTextId(SpawnerScriptHook.AfterSpawn);

        Respond(new ScriptsConfigGump(spawner), gm, ScriptsHelpAfterSpawn, Field(first, "sound(0x1F5)"));

        var layout = GumpLayout.Compile(gm.FindGump<ScriptsConfigGump>());
        Assert.Equal(1, Line(layout, first).Page);
        Assert.Equal("sound(0x1F5)", Line(layout, first).Text);
        Assert.Null(spawner.GetScriptSource(SpawnerScriptHook.AfterSpawn));
        Assert.Empty(_audit);
    }

    [Fact]
    public void Wizard_RefusedSave_ShowsTypedTextAndError_OnScriptsPage()
    {
        var spawner = Place();
        var entry = spawner.ModernEntries[0];
        var gm = NewConnectedGameMaster();
        const int first = SpawnerEntryWizardGump.ConditionFirstTextId;

        Respond(new SpawnerEntryWizardGump(spawner, entry), gm, WizardSave, Field(first, "playersNearby(30) <"));

        Assert.Null(entry.GetScriptSource(EntryScriptHook.Condition));
        var resent = gm.FindGump<SpawnerEntryWizardGump>();
        Assert.NotNull(resent);

        var layout = GumpLayout.Compile(resent);
        Assert.Equal("playersNearby(30) <", Line(layout, first).Text);
        Assert.Contains(layout.Strings, s => s.Contains("line 1, col "));
        Assert.Equal(1, Line(layout, first).Page);
        Assert.Equal(2, Assert.Single(layout.Elements, e => e.Name == "textentry" && e.Args[5] == 0).Page);
        Assert.Empty(layout.FindProblems());

        Respond(resent, gm, WizardSave, Field(first, "playersNearby(30) < 5"));

        Assert.Equal("playersNearby(30) < 5", entry.GetScriptSource(EntryScriptHook.Condition));
    }

    [Fact]
    public void Wizard_HelpOnScriptsPage_KeepsPageAndTypedText()
    {
        var spawner = Place();
        var entry = spawner.ModernEntries[0];
        var gm = NewConnectedGameMaster();
        const int first = SpawnerEntryWizardGump.ConditionFirstTextId;

        Respond(new SpawnerEntryWizardGump(spawner, entry), gm, WizardHelpCondition, Field(first, "isNight()"));

        var layout = GumpLayout.Compile(gm.FindGump<SpawnerEntryWizardGump>());
        Assert.Equal(1, Line(layout, first).Page);
        Assert.Equal("isNight()", Line(layout, first).Text);
        Assert.Null(entry.GetScriptSource(EntryScriptHook.Condition));
    }

    [Fact]
    public void PartialField_LeavesStoredSourceUnchanged()
    {
        var spawner = Place();
        var gm = NewConnectedGameMaster();
        Assert.True(spawner.TrySetScript(SpawnerScriptHook.Activate, "spawner.Notes = \"a\"\nspawner.Notes = \"b\"", gm, out _));
        _audit.Clear();

        // Only the first three of the field's six lines come back.
        var partial = Field(0, "spawner.Notes = \"c\"").Take(3).ToArray();
        var saved = false;
        ModernSpawnerGumpLayoutTests.WithRelay(partial, info => saved = new ScriptsConfigGump(spawner).SaveScripts(gm, info));

        Assert.True(saved);
        Assert.Equal("spawner.Notes = \"a\"\nspawner.Notes = \"b\"", spawner.GetScriptSource(SpawnerScriptHook.Activate));
        Assert.Empty(_audit);
    }
}
