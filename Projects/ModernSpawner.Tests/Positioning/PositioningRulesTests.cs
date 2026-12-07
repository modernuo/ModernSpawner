using Server.Engines.ModernSpawner.Positioning;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Positioning;

public class PositioningRulesTests
{
    #region ParseRuleString Tests

    [Fact]
    public void ParseRuleString_SimpleRuleName_ReturnsRuleNameOnly()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString("centered");

        Assert.Equal("centered", ruleName);
        Assert.Null(parameters);
    }

    [Fact]
    public void ParseRuleString_RuleWithParameters_SplitsCorrectly()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString("relative:5,10");

        Assert.Equal("relative", ruleName);
        Assert.Equal("5,10", parameters);
    }

    [Fact]
    public void ParseRuleString_RuleWithMultipleColons_FirstColonIsSeparator()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString("waypoint:0x12345:extra");

        Assert.Equal("waypoint", ruleName);
        Assert.Equal("0x12345:extra", parameters);
    }

    [Fact]
    public void ParseRuleString_NullInput_ReturnsNulls()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString(null);

        Assert.Null(ruleName);
        Assert.Null(parameters);
    }

    [Fact]
    public void ParseRuleString_EmptyInput_ReturnsNulls()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString("");

        Assert.Null(ruleName);
        Assert.Null(parameters);
    }

    [Fact]
    public void ParseRuleString_WhitespaceAroundRuleName_TrimsWhitespace()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString("  centered  ");

        Assert.Equal("centered", ruleName);
        Assert.Null(parameters);
    }

    [Fact]
    public void ParseRuleString_WhitespaceAroundParameters_TrimsWhitespace()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString("relative:  5,10  ");

        Assert.Equal("relative", ruleName);
        Assert.Equal("5,10", parameters);
    }

    [Fact]
    public void ParseRuleString_ColonAtEnd_EmptyParameters()
    {
        var (ruleName, parameters) = PositioningRules.ParseRuleString("test:");

        Assert.Equal("test", ruleName);
        Assert.Equal("", parameters);
    }

    #endregion

    #region GetRule Tests

    [Fact]
    public void GetRule_RegisteredRule_ReturnsRule()
    {
        var rule = PositioningRules.GetRule("centered");

        Assert.NotNull(rule);
        Assert.Equal("centered", rule.RuleName);
    }

    [Fact]
    public void GetRule_CaseInsensitive_ReturnsRule()
    {
        var rule1 = PositioningRules.GetRule("CENTERED");
        var rule2 = PositioningRules.GetRule("Centered");
        var rule3 = PositioningRules.GetRule("centered");

        Assert.NotNull(rule1);
        Assert.NotNull(rule2);
        Assert.NotNull(rule3);
    }

    [Fact]
    public void GetRule_UnregisteredRule_ReturnsNull()
    {
        var rule = PositioningRules.GetRule("nonexistent_rule");

        Assert.Null(rule);
    }

    [Fact]
    public void GetRule_NullOrEmpty_ReturnsNull()
    {
        Assert.Null(PositioningRules.GetRule(null));
        Assert.Null(PositioningRules.GetRule(""));
    }

    #endregion

    #region Built-in Rule Registration Tests

    [Theory]
    [InlineData("near_water")]
    [InlineData("avoid_water")]
    [InlineData("centered")]
    [InlineData("perimeter")]
    [InlineData("waypoint")]
    [InlineData("relative")]
    [InlineData("player_relative")]
    [InlineData("absolute")]
    [InlineData("row_fill")]
    [InlineData("column_fill")]
    [InlineData("tiles")]
    [InlineData("notiles")]
    [InlineData("water")]
    [InlineData("at_item")]
    public void BuiltInRules_AreRegistered(string ruleName)
    {
        var rule = PositioningRules.GetRule(ruleName);

        Assert.NotNull(rule);
        Assert.Equal(ruleName, rule.RuleName);
    }

    [Fact]
    public void GetRuleNames_ReturnsAllRegisteredRules()
    {
        var ruleNames = PositioningRules.GetRuleNames();

        Assert.Contains("centered", ruleNames);
        Assert.Contains("perimeter", ruleNames);
        Assert.Contains("near_water", ruleNames);
        Assert.Contains("avoid_water", ruleNames);
    }

    [Theory]
    [InlineData("near_water")]
    [InlineData("avoid_water")]
    [InlineData("centered")]
    [InlineData("perimeter")]
    [InlineData("waypoint")]
    [InlineData("relative")]
    [InlineData("player_relative")]
    [InlineData("absolute")]
    [InlineData("row_fill")]
    [InlineData("column_fill")]
    [InlineData("tiles")]
    [InlineData("notiles")]
    [InlineData("water")]
    [InlineData("at_item")]
    public void BuiltInRules_HaveNonEmptyDescription(string ruleName)
    {
        var rule = PositioningRules.GetRule(ruleName);

        Assert.NotNull(rule);
        Assert.False(string.IsNullOrWhiteSpace(rule.Description),
            $"Rule '{ruleName}' must expose a non-empty Description so gumps and docs can show something.");
    }

    [Fact]
    public void BuiltInRules_RuleNameMatchesRegistryKey()
    {
        foreach (var ruleName in PositioningRules.GetRuleNames())
        {
            var rule = PositioningRules.GetRule(ruleName);
            Assert.NotNull(rule);
            Assert.Equal(ruleName, rule.RuleName);
        }
    }

    [Fact]
    public void Register_SameName_OverwritesPrevious()
    {
        var original = PositioningRules.GetRule("centered");
        var replacement = new FakeRule("centered", "replaced");

        PositioningRules.Register(replacement);
        try
        {
            Assert.Same(replacement, PositioningRules.GetRule("centered"));
        }
        finally
        {
            // Restore the real rule so later tests see the canonical registry.
            PositioningRules.Register(original);
        }
    }

    private sealed class FakeRule : IPositioningRule
    {
        public FakeRule(string name, string description)
        {
            RuleName = name;
            Description = description;
        }

        public string RuleName { get; }
        public string Description { get; }

        public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
        {
            rule = null;
            error = "fake";
            return false;
        }
    }

    #endregion

    #region TryParse Tests

    [Theory]
    [InlineData("near_water")]
    [InlineData("centered")]
    [InlineData("perimeter")]
    [InlineData("avoid_water")]
    [InlineData("water")]
    [InlineData("waypoint")]
    [InlineData("waypoint:gate")]
    [InlineData("relative:2,-3")]
    [InlineData("Relative: 2 , -3 , 5")]
    [InlineData("player_relative:0,4")]
    [InlineData("absolute:1500,1500,0")]
    [InlineData("row_fill")]
    [InlineData("ROW_FILL:3")]
    [InlineData("column_fill:1")]
    [InlineData("tiles:0x3,17")]
    [InlineData("notiles:3")]
    [InlineData("at_item:Gold")]
    [InlineData("at_item:0x4000001")]
    [InlineData("tiles:0x3-0x6,17")]
    [InlineData("items:0x1B72-0x1B7F")]
    [InlineData("NOITEMS: 0x1363 , 5")]
    [InlineData("items:0x4000")]
    [InlineData("  centered  ")]
    public void Parse_AcceptsEachRule(string text)
    {
        Assert.True(PositioningRules.TryParse(text, out var rule, out var error), error);
        Assert.NotNull(rule);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("nosuchrule")]
    [InlineData("relative:2")]
    [InlineData("relative:a,b")]
    [InlineData("relative:")]
    [InlineData("player_relative:1,2,3,4")]
    [InlineData("absolute:1,2,3,4")]
    [InlineData("row_fill:0")]
    [InlineData("row_fill:x")]
    [InlineData("column_fill:-1")]
    [InlineData("tiles:")]
    [InlineData("tiles:zz")]
    [InlineData("tiles:3,,4")]
    [InlineData("notiles:")]
    [InlineData("at_item:")]
    [InlineData("centered:5")]
    [InlineData("relative:2,3,")]
    [InlineData("absolute:0,0")]
    [InlineData("absolute:0,0,0")]
    [InlineData("items:")]
    [InlineData("items:5-3")]
    [InlineData("items:0x10000")]
    [InlineData("tiles:0x4000")]
    [InlineData("items:3,")]
    [InlineData("items:-")]
    [InlineData("items:3-")]
    [InlineData("noitems:")]
    [InlineData("")]
    [InlineData(null)]
    public void Parse_RefusesBadParameters(string text)
    {
        Assert.False(PositioningRules.TryParse(text, out var rule, out var error));
        Assert.Null(rule);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(10, true)]
    [InlineData(0, false)]
    [InlineData(6, false)]
    [InlineData(11, false)]
    public void IdRanges_Contains(int id, bool expected)
    {
        Assert.True(PositioningParameters.TryParseIdRanges("items", "1-3,10,2-5", PositioningParameters.MaxItemId, out var ranges, out var error), error);
        Assert.Equal(expected, ranges.Contains(id));
    }

    [Fact]
    public void Tiles_ExistingValues_StillParseAndMatchLand()
    {
        Assert.True(PositioningRules.TryParse("tiles:0x3,17", out _, out var error), error);
        Assert.True(PositioningParameters.TryParseIdRanges("tiles", "0x3,17", PositioningParameters.MaxLandId, out var ranges, out error), error);
        Assert.True(ranges.Contains(3));
        Assert.True(ranges.Contains(17));
        Assert.False(ranges.Contains(4));
    }

    [Fact]
    public void Parse_UnknownRule_NamesIt()
    {
        Assert.False(PositioningRules.TryParse("nosuchrule:1", out _, out var error));
        Assert.Contains("nosuchrule", error);
    }

    [Fact]
    public void Parse_ReturnsSameInstanceForParameterlessRule()
    {
        Assert.True(PositioningRules.TryParse("centered", out var first, out _));
        Assert.True(PositioningRules.TryParse("CENTERED", out var second, out _));
        Assert.Same(first, second);
    }

    #endregion
}
