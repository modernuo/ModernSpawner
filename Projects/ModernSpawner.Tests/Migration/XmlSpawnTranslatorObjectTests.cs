using System;
using Server.Engines.ModernSpawner.Migration;
using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Migration;

/// <summary>
/// XmlSpawner object entries (<c>Type[,args]/Prop/Value…</c>) translated to an entry's type, parameters, literal
/// properties and Tier-1 spawn script. World-backed: type resolution and the compile check need the content
/// assemblies loaded.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class XmlSpawnTranslatorObjectTests : IDisposable
{
    public XmlSpawnTranslatorObjectTests()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    public void Dispose()
    {
        ModernSpawnerAccess.SetForTests();
        ScriptCompiler.ClearCache();
    }

    private static XmlEntryTranslation Translate(string spawnString)
    {
        var t = XmlSpawnTranslator.Translate(spawnString);
        if (t.SpawnScript != null)
        {
            var compiled = ScriptCompiler.Compile(t.SpawnScript, ScriptKind.EntrySpawn);
            Assert.True(compiled.IsValid, compiled.IsValid ? "" : compiled.Errors[0].Message);
        }

        return t;
    }

    [Fact]
    public void Literal_properties_go_to_properties()
    {
        var t = Translate("Orc/Hue/33/Name/@Big Orc");

        Assert.Equal("Orc", t.TypeName);
        Assert.Equal("Hue 33 Name \"Big Orc\"", t.Properties);
        Assert.Null(t.SpawnScript);
        Assert.Null(t.Parameters);
        Assert.Empty(t.Untranslated);
        Assert.Empty(t.Approximations);
    }

    [Fact]
    public void Hex_literal_is_kept_and_trailing_slash_ignored()
    {
        var t = Translate("Orc/Hue/0x21/");

        Assert.Equal("Hue 0x21", t.Properties);
        Assert.Empty(t.Untranslated);
    }

    [Theory]
    [InlineData("Orc/Hue/RND,1,10", "target.Hue = random(1, 10)")]
    [InlineData("Orc/Name/RNDLIST,Bob,Al", "target.Name = randomFrom(\"Bob\", \"Al\")")]
    [InlineData("Orc/Hue/RNDLIST,1,2,3", "target.Hue = randomFrom(1, 2, 3)")]
    [InlineData("Orc/Name/RNDSTRLIST,1,2", "target.Name = randomFrom(\"1\", \"2\")")]
    [InlineData("Orc/Female/RNDBOOL", "target.Female = chance(0.5)")]
    [InlineData("Orc/Fame/INC,5,10", "target.Fame = target.Fame + random(5, 10)")]
    [InlineData("Orc/Fame/INC,5", "target.Fame = target.Fame + 5")]
    [InlineData("Orc/FocusMob/TRIGMOB", "target.FocusMob = trigMob")]
    [InlineData("Orc/Name/RANDNAME,orc", "target.Name = randomName(\"orc\")")]
    [InlineData("Orc/Fame/PLAYERSINRANGE,5", "target.Fame = playersNearby(5)")]
    [InlineData("Orc/Hue/{RND,1,5}", "target.Hue = random(1, 5)")]
    [InlineData("Orc/Name/Sir {RND,1,5}", "target.Name = \"Sir \" .. random(1, 5)")]
    [InlineData(
        "Orc/Name/{RANDNAME,orc} the {RNDLIST,Big,Small}",
        "target.Name = randomName(\"orc\") .. \" the \" .. randomFrom(\"Big\", \"Small\")"
    )]
    [InlineData("Orc/ADD,0.1/<Katana/Hue/33>", "if chance(0.1) then\nlocal i1 = add(target, \"Katana\", \"Hue 33\")\nend")]
    [InlineData("Orc/ADD/<Katana/Hue/RND,1,5>", "local i1 = add(target, \"Katana\")\nsetOn(i1, \"Hue\", random(1, 5))")]
    [InlineData(
        "Orc/ADD/Katana/ADD/<Dagger/Name/@A Blade>",
        "local i1 = add(target, \"Katana\")\nlocal i2 = add(target, \"Dagger\", \"Name \\\"A Blade\\\"\")"
    )]
    [InlineData("Orc/SENDMSG/Hi", "msg(target, \"Hi\")")]
    [InlineData("Orc/MSG/@a\"b\\c", "say(target, \"a\\\"b\\\\c\")")]
    [InlineData("Orc/EFFECT,14201,15", "effect(14201, 10, 15)")]
    [InlineData("Orc/DELETE", "delete(target)")]
    [InlineData("Orc/ATTACH/xmlfreeze,10", "freeze(target, 10)")]
    [InlineData("Orc/ATTACH,0.5/xmlfreeze,10", "if chance(0.5) then\nfreeze(target, 10)\nend")]
    public void Keyword_values_and_actions_become_the_spawn_script(string spawnString, string script)
    {
        var t = Translate(spawnString);

        Assert.Equal("Orc", t.TypeName);
        Assert.Empty(t.Untranslated);
        Assert.Equal(script, t.SpawnScript);
    }

    [Fact]
    public void Literals_and_scripted_values_split()
    {
        var t = Translate("Orc/Hue/33/Fame/RND,1,5/Name/@Grim");

        Assert.Equal("Hue 33 Name Grim", t.Properties);
        Assert.Equal("target.Fame = random(1, 5)", t.SpawnScript);
    }

    [Fact]
    public void Msg_with_hue_drops_the_hue_as_an_approximation()
    {
        var t = Translate("Orc/MSG,1.0,33/Grr");

        Assert.Equal("say(target, \"Grr\")", t.SpawnScript);
        Assert.Equal(["MSG,1.0,33/Grr (hue dropped)"], t.Approximations);
    }

    [Fact]
    public void Equip_is_an_approximation()
    {
        var t = Translate("Orc/EQUIP/Katana");

        Assert.Equal("local i1 = equip(target, \"Katana\")", t.SpawnScript);
        Assert.Single(t.Approximations);
        Assert.StartsWith("EQUIP/Katana (", t.Approximations[0]);
    }

    [Fact]
    public void Sound_plays_at_the_spawner_as_an_approximation()
    {
        var t = Translate("Orc/SOUND,42");

        Assert.Equal("sound(42)", t.SpawnScript);
        Assert.Equal(["SOUND,42 (plays at the spawner, not the object)"], t.Approximations);
    }

    [Theory]
    [InlineData("Orc/ADD/LOOTPACK,rich", "ADD/LOOTPACK,rich", "LOOTPACK not translated")]
    [InlineData("Orc/BCAST/hi", "BCAST/hi", "BCAST not translated")]
    [InlineData("Orc/KILL", "KILL", "KILL not translated")]
    [InlineData("Orc/ADD/Katana,5", "ADD/Katana,5", "item constructor arguments not translated")]
    [InlineData("Orc/EFFECT,14201,15,1,2,3", "EFFECT,14201,15,1,2,3", "EFFECT at a location not translated")]
    [InlineData("Orc/ATTACH/xmlfreeze,5000", "ATTACH/xmlfreeze,5000", "ATTACH xmlfreeze seconds must be between 0 and 3600")]
    [InlineData("Orc/ATTACH/XmlDialog,x", "ATTACH/XmlDialog,x", "ATTACH XmlDialog not translated")]
    [InlineData("Orc/Hue/[a]", "Hue/[a]", "[...] value group not translated")]
    [InlineData("Orc/Name/MOB,bob", "Name/MOB,bob", "MOB not translated")]
    [InlineData("Orc/Name/{GETONTHIS,Name}", "Name/{GETONTHIS,Name}", "GETONTHIS not translated")]
    [InlineData("#XY,10,10;Orc", "#XY,10,10", "positioning prefix not translated yet")]
    [InlineData("*Orc", "*", "positioning prefix not translated yet")]
    public void Untranslated_modifiers_keep_the_entry(string spawnString, string original, string reason)
    {
        var t = Translate(spawnString);

        Assert.Equal("Orc", t.TypeName);
        Assert.Equal([new XmlUntranslated(original, reason)], t.Untranslated);
        Assert.Null(t.SpawnScript);
    }

    [Fact]
    public void Add_nested_in_an_add_group_is_untranslated()
    {
        var t = Translate("Orc/ADD/<Katana/ADD/Dagger>");

        Assert.Equal("local i1 = add(target, \"Katana\")", t.SpawnScript);
        Assert.Equal([new XmlUntranslated("ADD/Dagger", "ADD inside an ADD group not translated")], t.Untranslated);
    }

    [Fact]
    public void Inc_inside_an_item_group_is_untranslated_and_siblings_survive()
    {
        // A local's properties cannot be read, so INC has nothing to add to.
        var t = Translate("Orc/Hue/RND,1,3/ADD/<Katana/Hue/INC,5/Name/RNDLIST,a,b>/DELETE");

        Assert.Equal(
            "target.Hue = random(1, 3)\nlocal i1 = add(target, \"Katana\")\n" +
            "setOn(i1, \"Name\", randomFrom(\"a\", \"b\"))\ndelete(target)",
            t.SpawnScript
        );
        Assert.Equal([new XmlUntranslated("Hue/INC,5", "INC inside an item group not translated")], t.Untranslated);
    }

    [Fact]
    public void Literal_ending_in_a_backslash_is_untranslated()
    {
        var t = Translate("Orc/Hue/3/Name/@a b\\");

        Assert.Equal("Hue 3", t.Properties);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("Name/@a b\\", piece.Original);
    }

    [Fact]
    public void Substitution_in_constructor_arguments_is_untranslated()
    {
        var t = Translate("Orc,{RND,4,8},{RND,1,5}/Hue/3");

        Assert.Equal("Orc", t.TypeName);
        Assert.Null(t.Parameters);
        Assert.Equal("Hue 3", t.Properties);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("Orc,{RND,4,8},{RND,1,5}", piece.Original);
        Assert.Equal("{...} substitution in constructor arguments not translated", piece.Reason);
    }

    [Fact]
    public void Phantom_with_substituted_arguments_is_untranslated()
    {
        // The distributed-file example; ModernUO has no Phantom type, so the whole string is the piece.
        var t = Translate("Phantom,{RND,4,8}");

        Assert.Null(t.TypeName);
        Assert.Equal([new XmlUntranslated("Phantom,{RND,4,8}", "unknown type")], t.Untranslated);
    }

    [Fact]
    public void At_literal_is_never_a_keyword()
    {
        var t = Translate("Orc/Name/@RND,1,5");

        Assert.Equal("Name RND,1,5", t.Properties);
        Assert.Null(t.SpawnScript);
    }

    [Fact]
    public void Constructor_arguments_are_space_separated_and_quoted()
    {
        var t = Translate("Orc,a b,c");

        Assert.Equal("\"a b\" c", t.Parameters);
    }

    [Fact]
    public void Property_gate_rejects_what_scripts_cannot_write()
    {
        var t = Translate("Orc/AccessLevel/Owner/Hue/3");

        Assert.Equal("Orc", t.TypeName);
        Assert.Equal("Hue 3", t.Properties);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("AccessLevel/Owner", piece.Original);
        Assert.False(string.IsNullOrEmpty(piece.Reason));
    }

    [Fact]
    public void Property_gate_applies_to_scripted_values()
    {
        var t = Translate("Orc/NoSuchProperty/RND,1,5");

        Assert.Null(t.SpawnScript);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("NoSuchProperty/RND,1,5", piece.Original);
    }

    [Fact]
    public void Unknown_type_adds_no_entry()
    {
        var t = Translate("Nonexistent/Hue/3");

        Assert.Null(t.TypeName);
        Assert.Equal([new XmlUntranslated("Nonexistent/Hue/3", "unknown type")], t.Untranslated);
    }

    [Fact]
    public void Script_that_does_not_compile_becomes_one_untranslated_piece()
    {
        var t = Translate("Orc/Hue/5/ADD/<Katana/Hue/abc>/DELETE");

        Assert.Equal("Hue 5", t.Properties);
        Assert.Null(t.SpawnScript);
        var piece = Assert.Single(t.Untranslated);
        Assert.Equal("ADD/<Katana/Hue/abc>/DELETE", piece.Original);
        Assert.StartsWith("does not compile: ", piece.Reason);
    }
}
