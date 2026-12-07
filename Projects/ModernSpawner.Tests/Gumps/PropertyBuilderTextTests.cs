using System.Collections.Generic;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

public sealed class PropertyBuilderTextTests
{
    private static PropertyRow Fixed(string name, string value) => new(name, false, value, 0, 0);

    private static PropertyRow Random(string name, int min, int max) => new(name, true, null, min, max);

    [Fact]
    public void Parse_ReadsNameValuePairs()
    {
        var rows = PropertyBuilderText.Parse("Hue 1150 Name \"a gate rabbit\"", null);

        Assert.Equal([Fixed("Hue", "1150"), Fixed("Name", "a gate rabbit")], rows);
    }

    [Fact]
    public void Parse_OddTrailingToken_GivesRowWithEmptyValue()
    {
        var rows = PropertyBuilderText.Parse("Hue 5 Blessed", null);

        Assert.Equal([Fixed("Hue", "5"), Fixed("Blessed", "")], rows);
    }

    [Fact]
    public void Parse_NullOrBlank_GivesNoRows()
    {
        Assert.Empty(PropertyBuilderText.Parse(null, null));
        Assert.Empty(PropertyBuilderText.Parse("   ", " \n "));
    }

    [Fact]
    public void Parse_RoundTripsQuotedValue()
    {
        List<PropertyRow> rows = [Fixed("Name", "Custom Name"), Fixed("Hue", "0x8000")];

        Assert.Equal(rows, PropertyBuilderText.Parse(PropertyBuilderText.FormatProperties(rows), null));
    }

    [Fact]
    public void Parse_ReadsRangeLinesFromScript()
    {
        var rows = PropertyBuilderText.Parse(
            "Hue 5",
            "target.Str = random(80, 120)\nsound(5)\ntarget.Dex=random(-1,3)"
        );

        Assert.Equal([Fixed("Hue", "5"), Random("Str", 80, 120), Random("Dex", -1, 3)], rows);
    }

    [Theory]
    [InlineData("target.Str = random(80, 120) + 1")]
    [InlineData("trigMob.Str = random(1, 2)")]
    [InlineData("target.A.B = random(1, 2)")]
    [InlineData("target.Str = random(x, 2)")]
    [InlineData("target.Str = random(1)")]
    [InlineData("target.Str == random(1, 2)")]
    [InlineData("local target.Str = random(1, 2)")]
    public void TryParseRangeLine_RejectsNearMisses(string line)
    {
        Assert.False(PropertyBuilderText.TryParseRangeLine(line, out _, out _, out _));
    }

    [Fact]
    public void TryParseRangeLine_AllowsSpacing()
    {
        Assert.True(PropertyBuilderText.TryParseRangeLine("  target . Hits =random( 100 ,200 )  ", out var name, out var min, out var max));
        Assert.Equal("Hits", name);
        Assert.Equal(100, min);
        Assert.Equal(200, max);
    }

    [Fact]
    public void Format_QuotesValuesWithSpaces()
    {
        List<PropertyRow> rows = [Fixed("Hue", "1150"), Fixed("Name", "Custom Name"), Random("Str", 1, 2)];

        Assert.Equal("Hue 1150 Name \"Custom Name\"", PropertyBuilderText.FormatProperties(rows));
    }

    [Fact]
    public void Format_QuotesEmptyValue()
    {
        Assert.Equal("Name \"\"", PropertyBuilderText.FormatProperties([Fixed("Name", "")]));
    }

    [Fact]
    public void Format_NoFixedRows_ReturnsNull()
    {
        Assert.Null(PropertyBuilderText.FormatProperties([Random("Str", 1, 2), Fixed("", "x")]));
        Assert.Null(PropertyBuilderText.FormatProperties([]));
    }

    [Fact]
    public void Merge_KeepsOtherLinesAfterBuilderLines()
    {
        var merged = PropertyBuilderText.MergeSpawnScript(
            "sound(5)\ntarget.Str = random(1, 2)\nsay(\"hi\")",
            [Random("Str", 80, 120)]
        );

        Assert.Equal("target.Str = random(80, 120)\nsound(5)\nsay(\"hi\")", merged);
    }

    [Fact]
    public void Merge_ReadsCrlfAndDropsTrailingBlankLines()
    {
        var merged = PropertyBuilderText.MergeSpawnScript("sound(5)\r\n\r\n", [Random("Dex", 1, 2), Fixed("Hue", "5")]);

        Assert.Equal("target.Dex = random(1, 2)\nsound(5)", merged);
    }

    [Fact]
    public void Merge_NoRandomRows_RemovesBuilderLines()
    {
        Assert.Null(PropertyBuilderText.MergeSpawnScript("target.Str = random(1, 2)", [Fixed("Hue", "5")]));
        Assert.Null(PropertyBuilderText.MergeSpawnScript(null, []));
    }

    [Fact]
    public void ChangesSpawnScript_OnlyWhenRandomRowsDiffer()
    {
        const string script = "sound(5)\r\ntarget.Str = random(1, 2)\n\n";

        Assert.False(PropertyBuilderText.ChangesSpawnScript(script, [Fixed("Hue", "5"), Random("Str", 1, 2), Random("", 3, 4)]));
        Assert.False(PropertyBuilderText.ChangesSpawnScript(null, [Fixed("Hue", "5")]));
        Assert.True(PropertyBuilderText.ChangesSpawnScript(script, [Random("Str", 1, 3)]));
        Assert.True(PropertyBuilderText.ChangesSpawnScript(script, [Random("Dex", 1, 2)]));
        Assert.True(PropertyBuilderText.ChangesSpawnScript(script, []));
        Assert.True(PropertyBuilderText.ChangesSpawnScript(script, [Random("Str", 1, 2), Random("Dex", 1, 2)]));
    }

    [Fact]
    public void Validate_AcceptsGoodRows()
    {
        Assert.True(PropertyBuilderText.TryValidate([Fixed("Hue", "5"), Random("Str", 2, 2)], out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("a \"b\"")]
    [InlineData("C:\\dir\\")]
    public void Validate_RefusesQuoteInValue(string value)
    {
        Assert.False(PropertyBuilderText.TryValidate([Fixed("Name", value)], out var error));
        Assert.Contains("Row 1", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Validate_RefusesFixedRowWithoutValue(string value)
    {
        // BaseSpawner drops an odd trailing name, but writes Name "" as a pair, which a bool or number refuses.
        Assert.False(PropertyBuilderText.TryValidate([Fixed("Hue", "5"), Fixed("Blessed", value)], out var error));
        Assert.Contains("Row 2", error);
    }

    [Fact]
    public void Validate_RefusesMinAboveMax()
    {
        Assert.False(PropertyBuilderText.TryValidate([Fixed("Hue", "5"), Random("Str", 9, 3)], out var error));
        Assert.Contains("Row 2", error);
    }

    [Fact]
    public void Validate_RefusesDuplicateNameIgnoringCase()
    {
        Assert.False(PropertyBuilderText.TryValidate([Fixed("Str", "5"), Random("str", 1, 2)], out var error));
        Assert.Contains("Row 2", error);
    }

    [Theory]
    [InlineData("Hue=5/Str={1-2}")]
    [InlineData("1Hue")]
    [InlineData("Hue Two")]
    public void Validate_RefusesNonIdentifierName(string name)
    {
        Assert.False(PropertyBuilderText.TryValidate([Fixed(name, "")], out var error));
        Assert.Contains("Row 1", error);
    }

    [Fact]
    public void Validate_SkipsEmptyNameRows()
    {
        Assert.True(PropertyBuilderText.TryValidate([Fixed("", "\""), Random("", 9, 1), Fixed("Hue", "5")], out _));
    }
}
