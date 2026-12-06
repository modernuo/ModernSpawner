using Server.Engines.ModernSpawner.Migration;
using Server.Engines.ModernSpawner.Scripting.Language;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Migration;

/// <summary>
/// <see cref="XmlCarriedExpression" /> translates XmlSpawner's carried-item trigger test into <c>carries()</c>
/// calls on the triggering mobile. The item type is resolved at import, so the class runs on the shared test server.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class XmlCarriedExpressionTests
{
    [Theory]
    [InlineData("Quest Token", "carries(trigMob, \"Item\", \"Quest Token\")")]
    [InlineData("Key,Key", "carries(trigMob, \"Key\", \"Key\")")]
    [InlineData(
        "A&B|C",
        "(carries(trigMob, \"Item\", \"A\") and (carries(trigMob, \"Item\", \"B\") or carries(trigMob, \"Item\", \"C\")))"
    )]
    [InlineData("say\"hi\\", "carries(trigMob, \"Item\", \"say\\\"hi\\\\\")")]
    public void TryTranslate_Carried_Translates(string xml, string expected)
    {
        Assert.True(XmlCarriedExpression.TryTranslate(xml, false, out var expression, out var reason));
        Assert.Equal(expected, expression);
        Assert.Null(reason);
    }

    [Theory]
    [InlineData("*", "carries(trigMob, \"Item\")")]
    [InlineData("*,Key", "carries(trigMob, \"Key\")")]
    public void TryTranslate_StarName_MeansAnyName(string xml, string expected)
    {
        Assert.True(XmlCarriedExpression.TryTranslate(xml, false, out var expression, out _));
        Assert.Equal(expected, expression);
    }

    [Fact]
    public void TryTranslate_NotCarried_WrapsWholeTranslationInNot()
    {
        Assert.True(XmlCarriedExpression.TryTranslate("A|B", true, out var expression, out _));
        Assert.Equal(
            "not ((carries(trigMob, \"Item\", \"A\") or carries(trigMob, \"Item\", \"B\")))",
            expression
        );
    }

    [Theory]
    [InlineData("Sword,Katana,EQUIPPED", "EQUIPPED not translated")]
    [InlineData("Sword,equipped", "EQUIPPED not translated")]
    [InlineData("Token,Item,1,2", "quest objective numbers not translated")]
    [InlineData("ATTACHMENT,x,y", "ATTACHMENT not translated")]
    [InlineData("A&ATTACHMENT,x,y", "ATTACHMENT not translated")]
    [InlineData("", "empty carried test")]
    [InlineData("A&", "empty item name not translated")]
    [InlineData(",Key", "empty item name not translated")]
    [InlineData("Token,NoSuchItemType", "unknown item type NoSuchItemType")]
    [InlineData("*,Orc", "unknown item type Orc")]
    [InlineData("A&B,NoSuchItemType", "unknown item type NoSuchItemType")]
    public void TryTranslate_Unsupported_ReturnsFalseWithReason(string xml, string reason)
    {
        Assert.False(XmlCarriedExpression.TryTranslate(xml, false, out var expression, out var actual));
        Assert.Null(expression);
        Assert.Equal(reason, actual);
    }
}

[Collection("Sequential ModernSpawner Tests")]
public class XmlCarriedExpressionCompileTests
{
    [Theory]
    [InlineData("Quest Token", false)]
    [InlineData("Key,Key", false)]
    [InlineData("A&B|C", false)]
    [InlineData("A|B", true)]
    [InlineData("*,Key", false)]
    [InlineData("say\"hi\\,Key", false)]
    public void Output_CompilesAsTriggerWhen(string xml, bool notCarried)
    {
        Assert.True(XmlCarriedExpression.TryTranslate(xml, notCarried, out var expression, out var reason), reason);
        var script = ScriptCompiler.Compile(expression, ScriptKind.TriggerWhen);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? $"{expression}: {script.Errors[0]}" : expression);
    }
}
