using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Migration;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.Spawners;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Migration;

/// <summary>
/// XmlSpawner keyword entries (<c>SETONTRIGMOB</c>, <c>GIVE</c>, <c>TAKE</c>, <c>SPAWN</c>, …) translated to action
/// entries, and the <c>#CONDITION</c> prefix translated to an entry condition. World-backed: type resolution and
/// the compile check need the content assemblies loaded.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class XmlSpawnTranslatorKeywordTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);

    private readonly List<ModernSpawner> _spawners = [];

    public XmlSpawnTranslatorKeywordTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
        ScriptFailureBroadcast.ResetForTests();

        foreach (var spawner in _spawners)
        {
            foreach (var spawned in new List<ISpawnable>(spawner.Spawned.Keys))
            {
                spawned.Delete();
            }

            spawner.Delete();
        }
    }

    private static XmlEntryTranslation Translate(string spawnString)
    {
        var t = XmlSpawnTranslator.Translate(spawnString);
        AssertCompiles(t.SpawnScript, ScriptKind.EntrySpawn);
        AssertCompiles(t.ConditionScript, ScriptKind.EntryCondition);
        return t;
    }

    private static void AssertCompiles(string source, ScriptKind kind)
    {
        if (source == null)
        {
            return;
        }

        var compiled = ScriptCompiler.Compile(source, kind);
        Assert.True(compiled.IsValid, compiled.IsValid ? "" : compiled.Errors[0].Message);
    }

    private static void AssertAction(XmlEntryTranslation t, string script)
    {
        Assert.Equal("", t.TypeName);
        Assert.Equal(script, t.SpawnScript);
        Assert.Null(t.Properties);
        Assert.Null(t.Parameters);
        Assert.Empty(t.Untranslated);
    }

    // ---------- Keyword entries ----------

    [Fact]
    public void SetOnTrigMob_is_guarded_by_trigMob()
    {
        var t = Translate("SETONTRIGMOB/Hidden/false");

        AssertAction(t, "if trigMob then\ntrigMob.Hidden = false\nend");
        Assert.Empty(t.Approximations);
    }

    [Fact]
    public void SetOnTrigMob_maps_keyword_values_and_modifiers()
    {
        var t = Translate("SETONTRIGMOB/Hue/RND,1,5/MSG/Hello");

        AssertAction(t, "if trigMob then\ntrigMob.Hue = random(1, 5)\nsay(trigMob, \"Hello\")\nend");
    }

    [Fact]
    public void SetOnTrigMob_delete_is_an_approximation()
    {
        var t = Translate("SETONTRIGMOB/DELETE");

        AssertAction(t, "if trigMob then\ndelete(trigMob)\nend");
        var line = Assert.Single(t.Approximations);
        Assert.StartsWith("DELETE (", line);
    }

    [Fact]
    public void SetOnTrigMob_property_gate_applies()
    {
        var t = Translate("SETONTRIGMOB/NoSuchProperty/5");

        Assert.Null(t.TypeName);
        Assert.Null(t.SpawnScript);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("NoSuchProperty/5", piece.Original);
    }

    [Fact]
    public void SetOnThis_writes_a_visible_spawner_property()
    {
        var t = Translate("SETONTHIS/HoldSequence/true");

        AssertAction(t, "spawner.HoldSequence = true");
    }

    [Fact]
    public void SetOnThis_on_a_property_outside_the_visible_list_is_untranslated()
    {
        var t = Translate("SETONTHIS/Hue/5");

        Assert.Null(t.TypeName);
        Assert.Null(t.SpawnScript);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("Hue/5", piece.Original);
    }

    [Fact]
    public void Give_group_with_probability()
    {
        var t = Translate("GIVE,0.5/<Gold/Amount/5>");

        AssertAction(
            t,
            "if trigMob then\nif chance(0.5) then\nlocal i1 = give(trigMob, \"Gold\", \"Amount 5\")\nend\nend"
        );
    }

    [Fact]
    public void Give_bare_type()
    {
        var t = Translate("GIVE/Katana");

        AssertAction(t, "if trigMob then\nlocal i1 = give(trigMob, \"Katana\")\nend");
    }

    [Fact]
    public void Give_scripted_property_is_skipped_when_the_item_stacked()
    {
        // give() returns nil when the item stacked onto one already in the pack.
        var t = Translate("GIVE/<Katana/Hue/RND,1,5>");

        AssertAction(
            t,
            "if trigMob then\nlocal i1 = give(trigMob, \"Katana\")\nif i1 then\nsetOn(i1, \"Hue\", random(1, 5))\nend\nend"
        );
    }

    [Fact]
    public void Give_of_an_unknown_item_is_untranslated()
    {
        var t = Translate("GIVE/NoSuchItemType");

        Assert.Null(t.TypeName);
        Assert.Single(t.Untranslated);
    }

    [Fact]
    public void Take_by_name_with_quantity()
    {
        var t = Translate("TAKE,1,3/Quest Token");

        AssertAction(t, "if trigMob then\ntake(trigMob, \"Item\", \"Quest Token\", 3)\nend");
        Assert.Equal(
            [
                "TAKE,1,3/Quest Token (takes up to 3 matching items; XmlSpawner removed the first matching item whole, " +
                "or 3 from a stack)"
            ],
            t.Approximations
        );
    }

    [Fact]
    public void Take_with_a_type_argument_and_probability()
    {
        var t = Translate("TAKE,0.5,2,false,Gold/Coins");

        AssertAction(t, "if trigMob then\nif chance(0.5) then\ntake(trigMob, \"Gold\", \"Coins\", 2)\nend\nend");
    }

    [Fact]
    public void Take_with_a_bank_flag_is_untranslated()
    {
        var t = Translate("TAKE,1,1,true/Quest Token");

        Assert.Null(t.TypeName);
        Assert.Null(t.SpawnScript);
        Assert.Equal(
            [new XmlUntranslated("TAKE,1,1,true/Quest Token", "TAKE with a bank flag not translated")],
            t.Untranslated
        );
    }

    [Fact]
    public void TakeByType_passes_nil_name()
    {
        var t = Translate("TAKEBYTYPE,1,2/Gold");

        AssertAction(t, "if trigMob then\ntake(trigMob, \"Gold\", nil, 2)\nend");
        var line = Assert.Single(t.Approximations);
        Assert.StartsWith("TAKEBYTYPE,1,2/Gold (takes up to 2 matching items;", line);
    }

    [Fact]
    public void TakeByType_without_quantity()
    {
        var t = Translate("TAKEBYTYPE/Gold");

        AssertAction(t, "if trigMob then\ntake(trigMob, \"Gold\")\nend");
        Assert.Equal(
            ["TAKEBYTYPE/Gold (takes 1 matching item; XmlSpawner removed the first matching item whole)"],
            t.Approximations
        );
    }

    [Fact]
    public void Goto_is_an_approximation()
    {
        var t = Translate("GOTO/3");

        AssertAction(t, "goto(3)\nspawner.HoldSequence = true");
        Assert.Equal(
            [
                "GOTO/3 (takes effect only on a sequential spawner; XmlSpawner also switched the spawner to sequential)"
            ],
            t.Approximations
        );
    }

    [Theory]
    [InlineData("SPAWN,2", "spawn(2)")]
    [InlineData("DESPAWN,2", "despawn(2)")]
    [InlineData("EFFECT,14201,15", "effect(14201, 10, 15)")]
    [InlineData("EFFECT,14201", "effect(14201)")]
    [InlineData("SOUND,500", "sound(500)")]
    [InlineData("SOUND,0x1F5", "sound(0x1F5)")]
    public void Spawner_keywords(string spawnString, string script)
    {
        var t = Translate(spawnString);

        AssertAction(t, script);
        Assert.Empty(t.Approximations);
    }

    [Theory]
    [InlineData("SPAWN,Other Spawner,2")]
    [InlineData("DESPAWN,Other Spawner,2")]
    [InlineData("COMMAND/kill")]
    [InlineData("WAITUNTIL,5")]
    [InlineData("SETONMOB,bob/Hue/5")]
    [InlineData("BCAST/hello")]
    [InlineData("LOOTPACK,Rich")]
    [InlineData("EFFECT,14201,15,1,2,3")]
    public void Untranslated_keyword_entries_add_no_entry(string spawnString)
    {
        var t = Translate(spawnString);

        Assert.Null(t.TypeName);
        Assert.Null(t.SpawnScript);
        var piece = Assert.Single(t.Untranslated);
        Assert.False(string.IsNullOrEmpty(piece.Reason));
    }

    [Fact]
    public void Named_spawn_reason_names_the_construct()
    {
        var t = Translate("SPAWN,Other Spawner,2");

        Assert.Equal(
            [new XmlUntranslated("SPAWN,Other Spawner,2", "SPAWN on another spawner not translated")],
            t.Untranslated
        );
    }

    [Fact]
    public void Other_type_keyword_reason_names_the_keyword()
    {
        var t = Translate("WAITUNTIL,5");

        Assert.Equal([new XmlUntranslated("WAITUNTIL,5", "WAITUNTIL not translated")], t.Untranslated);
    }

    // ---------- #CONDITION ----------

    [Fact]
    public void Condition_on_trigMob_is_nil_guarded()
    {
        var t = Translate("#CONDITION,TRIGMOB.Karma<0;Orc");

        Assert.Equal("Orc", t.TypeName);
        Assert.Equal("trigMob ~= nil and (trigMob.Karma < 0)", t.ConditionScript);
        Assert.Empty(t.Untranslated);
    }

    [Fact]
    public void Condition_bare_property_reads_the_spawner()
    {
        var t = Translate("#CONDITION,Count>1;Orc");

        Assert.Equal("Orc", t.TypeName);
        Assert.Equal("spawner.Count > 1", t.ConditionScript);
        Assert.Empty(t.Untranslated);
    }

    [Fact]
    public void Condition_on_a_property_outside_the_visible_list_is_untranslated()
    {
        var t = Translate("#CONDITION,Hue>1;Orc/Hue/3");

        Assert.Equal("Orc", t.TypeName);
        Assert.Equal("Hue 3", t.Properties);
        Assert.Null(t.ConditionScript);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("#CONDITION,Hue>1", piece.Original);
        Assert.StartsWith("does not compile: ", piece.Reason);
    }

    [Fact]
    public void Condition_that_does_not_parse_is_untranslated()
    {
        var t = Translate("#CONDITION,GETONTHIS,Name=x;Orc");

        Assert.Equal("Orc", t.TypeName);
        Assert.Null(t.ConditionScript);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("#CONDITION,GETONTHIS,Name=x", piece.Original);
    }

    [Fact]
    public void Condition_on_a_keyword_entry()
    {
        var t = Translate("#CONDITION,TRIGMOB.Karma<0;SETONTRIGMOB/Hidden/true");

        Assert.Equal("", t.TypeName);
        Assert.Equal("trigMob ~= nil and (trigMob.Karma < 0)", t.ConditionScript);
        Assert.Equal("if trigMob then\ntrigMob.Hidden = true\nend", t.SpawnScript);
        Assert.Empty(t.Untranslated);
    }

    [Fact]
    public void Positioning_prefix_keeps_the_entry()
    {
        var t = Translate("#XY,1,2;Orc");

        Assert.Equal("Orc", t.TypeName);
        Assert.Equal([new XmlUntranslated("#XY,1,2", "positioning prefix not translated yet")], t.Untranslated);
    }

    // ---------- Runtime (Review Focus 2) ----------

    private ModernSpawner Place(string typeName, XmlEntryTranslation t)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, [typeName]);
        spawner.MoveToWorld(Home, Map.Felucca);
        _spawners.Add(spawner);

        var entry = spawner.ModernEntries[0];
        entry.SetScriptFromImport(EntryScriptHook.Spawn, t.SpawnScript, null);
        entry.SetScriptFromImport(EntryScriptHook.Condition, t.ConditionScript, null);
        return spawner;
    }

    [Theory]
    [InlineData("SETONTRIGMOB/Hidden/true/Hue/RND,1,5/DELETE")]
    [InlineData("GIVE/<Katana/Hue/RND,1,5>")]
    [InlineData("TAKE,1,3/Quest Token")]
    [InlineData("#CONDITION,TRIGMOB.Karma<0;SETONTRIGMOB/Hidden/true")]
    public void Timed_cycle_without_a_trigger_mobile_does_nothing_and_does_not_fail(string spawnString)
    {
        var t = Translate(spawnString);
        Assert.Equal("", t.TypeName);

        var broadcast = new List<string>();
        ScriptFailureBroadcast.ResetForTests();
        ScriptFailureBroadcast.TestSink = broadcast.Add;
        ScriptFailureBroadcast.Clock = static () => 1_000_000;

        var spawner = Place("", t);
        spawner.Notes = "before";

        var exception = Record.Exception(() => spawner.Spawn());

        Assert.Null(exception);
        Assert.Empty(broadcast);
        Assert.Empty(spawner.Spawned);
        Assert.Equal("before", spawner.Notes);
        Assert.Equal(EntryFlags.None, spawner.ModernEntries[0].Valid);
    }

    [Fact]
    public void Timed_cycle_with_a_trigMob_condition_skips_the_entry_without_failing()
    {
        var t = Translate("#CONDITION,TRIGMOB.Karma<0;Orc");

        var broadcast = new List<string>();
        ScriptFailureBroadcast.ResetForTests();
        ScriptFailureBroadcast.TestSink = broadcast.Add;
        ScriptFailureBroadcast.Clock = static () => 1_000_000;

        var spawner = Place(t.TypeName, t);

        var exception = Record.Exception(() => spawner.Spawn());

        Assert.Null(exception);
        Assert.Empty(broadcast);
        Assert.Empty(spawner.Spawned);
    }
}
