using Server.Engines.ModernSpawner.Migration;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Migration;

public class XmlSpawnStringTests
{
    [Theory]
    [InlineData("Hue/33", "Hue", new string[0], "33", null)]
    [InlineData("ADD,0.1/<Katana/Hue/33>", "ADD", new[] { "0.1" }, null, "Katana/Hue/33")]
    [InlineData("ADD/Katana", "ADD", new string[0], "Katana", null)]
    [InlineData("DELETE", "DELETE", new string[0], null, null)]
    [InlineData("Name/@A/B c", "Name", new string[0], "A/B c", null)]
    [InlineData("Hue/{RND,1,5}", "Hue", new string[0], "{RND,1,5}", null)]
    [InlineData("ADD/<Katana/ADD/<Dagger/Hue/1>>", "ADD", new string[0], null, "Katana/ADD/<Dagger/Hue/1>")]
    [InlineData("ADD/<Katana/Hue/33", "ADD", new string[0], null, "Katana/Hue/33")]
    [InlineData("Name/[a/b]", "Name", new string[0], "[a/b]", null)]
    public void Modifier_forms(string text, string name, string[] nameArgs, string value, string group)
    {
        Assert.True(XmlSpawnParser.TryParseModifiers(Split(text), 0, out var mods, out var error), error);
        var m = mods[0];
        Assert.Equal(name, m.Name);
        Assert.Equal(nameArgs, m.NameArgs);
        Assert.Equal(value, m.Value);
        Assert.Equal(group, m.Group);
    }

    // Reuse the parser's own splitting through a type head so the segments are the real ones.
    private static string[] Split(string modifiers)
    {
        Assert.True(XmlSpawnParser.TryParse($"Orc/{modifiers}", out var parsed, out var error), error);
        return parsed.Segments;
    }

    [Fact]
    public void Prefixes_peel_and_condition_keeps_rest()
    {
        Assert.True(XmlSpawnParser.TryParse("#CONDITION,Amount>1,x;#XY,10,10;Orc/Hue/33", out var p, out var error), error);
        Assert.Equal(2, p.Prefixes.Length);
        Assert.Equal("#CONDITION", p.Prefixes[0].Name);
        Assert.Equal(new[] { "Amount>1,x" }, p.Prefixes[0].Args);
        Assert.Equal("#XY", p.Prefixes[1].Name);
        Assert.Equal(new[] { "10", "10" }, p.Prefixes[1].Args);
        Assert.Equal("Orc", p.TypeName);
        Assert.Equal(new[] { "Hue", "33" }, p.Segments);
    }

    [Fact]
    public void Head_args_respect_braces()
    {
        Assert.True(XmlSpawnParser.TryParse("Phantom,{RND,4,8},{RND,1,5}", out var p, out var error), error);
        Assert.Equal("Phantom", p.TypeName);
        Assert.Equal(new[] { "{RND,4,8}", "{RND,1,5}" }, p.HeadArgs);
    }

    [Fact]
    public void Slash_inside_group_and_literal_does_not_split()
    {
        Assert.True(XmlSpawnParser.TryParse("Orc/ADD/<Katana/Hue/33>/Name/@A/B", out var p, out var error), error);
        Assert.Equal(new[] { "ADD", "<Katana/Hue/33>", "Name", "@A/B" }, p.Segments);
        Assert.True(XmlSpawnParser.TryParseModifiers(p.Segments, 0, out var mods, out error), error);
        Assert.Equal(2, mods.Length);
        Assert.Equal("Katana/Hue/33", mods[0].Group);
        Assert.Equal("A/B", mods[1].Value);
    }

    [Fact]
    public void Leading_star_sets_no_surface()
    {
        Assert.True(XmlSpawnParser.TryParse("*Orc", out var p, out var error), error);
        Assert.True(p.NoSurface);
        Assert.Equal("Orc", p.TypeName);
    }

    [Fact]
    public void Item_group_parses_type_ctor_and_modifiers()
    {
        Assert.True(XmlSpawnParser.TryParse("GIVE,0.5/<Gold,10/Hue/5>", out var p, out var error), error);
        Assert.Equal("GIVE", p.TypeName);
        Assert.Equal(new[] { "0.5" }, p.HeadArgs);
        Assert.Equal(new[] { "<Gold,10/Hue/5>" }, p.Segments);

        Assert.True(XmlSpawnParser.TryParseItem(p.Segments[0], out var item, out error), error);
        Assert.Equal("Gold", item.TypeName);
        Assert.Equal(new[] { "10" }, item.CtorArgs);
        Assert.Single(item.Modifiers);
        Assert.Equal("Hue", item.Modifiers[0].Name);
        Assert.Equal("5", item.Modifiers[0].Value);

        Assert.True(XmlSpawnParser.TryParseItem("Katana", out item, out error), error);
        Assert.Equal("Katana", item.TypeName);
    }

    [Fact]
    public void Trailing_slash_is_ignored()
    {
        // XmlSpawner2 writes a trailing '/' after the last modifier.
        Assert.True(XmlSpawnParser.TryParse("Orc/Hue/33/", out var p, out var error), error);
        Assert.True(XmlSpawnParser.TryParseModifiers(p.Segments, 0, out var mods, out error), error);
        var m = Assert.Single(mods);
        Assert.Equal("Hue", m.Name);
        Assert.Equal("33", m.Value);

        Assert.True(XmlSpawnParser.TryParseItem("<Katana/Hue/5/>", out var item, out error), error);
        Assert.Single(item.Modifiers);
    }

    [Fact]
    public void Empty_modifier_name_before_the_end_is_an_error()
    {
        Assert.False(XmlSpawnParser.TryParse("Orc//Hue/33", out _, out var error));
        Assert.Equal("empty modifier name", error);
    }

    [Fact]
    public void Dangling_property_is_an_error()
    {
        Assert.False(XmlSpawnParser.TryParse("Orc/Hue", out _, out var error));
        Assert.Equal("property Hue has no value", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_input_is_an_error(string text)
    {
        Assert.False(XmlSpawnParser.TryParse(text, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }
}
