using Server.Engines.ModernSpawner.Migration;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Migration;

/// <summary>
/// <see cref="XmlSpawnerPropertyExpression" /> translates the XmlSpawner <c>PlayerPropertyName</c> grammar
/// (dev-docs/xmlspawner-migration.md §5) into the ModernSpawner expression engine's syntax, for use as a
/// trigger's <c>when:</c> condition. Pure string translation - no world needed.
/// </summary>
public class XmlSpawnerPropertyExpressionTests
{
    [Theory]
    [InlineData("Karma>0", "trigMob.Karma > 0")]
    [InlineData("Karma=0", "trigMob.Karma == 0")]
    [InlineData("Karma!=0", "trigMob.Karma ~= 0")]
    [InlineData("Karma<0", "trigMob.Karma < 0")]
    [InlineData("Karma>=0", "trigMob.Karma >= 0")]
    [InlineData("Karma<=0", "trigMob.Karma <= 0")]
    [InlineData("TRIGMOB.Karma>0", "trigMob.Karma > 0")]
    [InlineData("Female=True", "trigMob.Female == true")]
    [InlineData("~Karma>0", "not (trigMob.Karma > 0)")]
    public void TryTranslate_SingleComparison_TranslatesOperatorAndOperands(string xml, string expected)
    {
        Assert.True(XmlSpawnerPropertyExpression.TryTranslate(xml, out var expression, out var reason));
        Assert.Equal(expected, expression);
        Assert.Null(reason);
    }

    [Theory]
    [InlineData("Count>1", "spawner.Count > 1")]
    [InlineData("TRIGMOB.Karma<0", "trigMob.Karma < 0")]
    [InlineData("Count!=0&TRIGMOB.Karma>0", "(spawner.Count ~= 0 and trigMob.Karma > 0)")]
    [InlineData("Running=true", "spawner.Running == true")]
    public void TryTranslate_WithRoot_BarePropertiesReadTheRoot(string xml, string expected)
    {
        Assert.True(XmlSpawnerPropertyExpression.TryTranslate(xml, "spawner", out var expression, out var reason));
        Assert.Equal(expected, expression);
        Assert.Null(reason);
    }

    [Fact]
    public void TryTranslate_Conjunction_NestsRightAssociatively()
    {
        // BaseXmlSpawner.CheckPropertyString nests A & B | C as A & (B | C).
        Assert.True(XmlSpawnerPropertyExpression.TryTranslate("Karma>0&Fame>0|Female=True", out var expression, out _));
        Assert.Equal("(trigMob.Karma > 0 and (trigMob.Fame > 0 or trigMob.Female == true))", expression);
    }

    [Fact]
    public void TryTranslate_StringValue_QuotesTheUnquotedXmlSpawnerLiteral()
    {
        // XmlSpawner property tests are never quoted; the value side falls back to a string literal
        // once it fails every other literal/property shape.
        Assert.True(XmlSpawnerPropertyExpression.TryTranslate("Name=SomePlayer", out var expression, out var reason));
        Assert.Equal("trigMob.Name == \"SomePlayer\"", expression);
        Assert.Null(reason);
    }

    [Theory]
    [InlineData("GETONTHIS,Karma>0")]
    [InlineData("PLAYERSINRANGE,5>0")]
    [InlineData("Karma>RND,1,100")]
    [InlineData("not an expression")]
    public void TryTranslate_UnsupportedConstruct_FailsWithReason(string xml)
    {
        Assert.False(XmlSpawnerPropertyExpression.TryTranslate(xml, out var expression, out var reason));
        Assert.Null(expression);
        Assert.NotNull(reason);
    }

    [Fact]
    public void TryTranslate_EmptyString_Fails()
    {
        Assert.False(XmlSpawnerPropertyExpression.TryTranslate("", out var expression, out var reason));
        Assert.Null(expression);
        Assert.NotNull(reason);
    }
}

/// <summary>
/// Translated conditions compiled and evaluated against a live mobile, so what the migrator emits is checked as
/// the script language reads it, not only as text.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class XmlSpawnerPropertyExpressionEvaluationTests
{
    private static bool Evaluate(string xml, Mobile trigMob)
    {
        Assert.True(XmlSpawnerPropertyExpression.TryTranslate(xml, out var expression, out var reason), reason);
        var script = ScriptCompiler.Compile(expression, ScriptKind.TriggerWhen);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? $"{expression}: {script.Errors[0]}" : expression);
        return ScriptRunner.EvaluateCondition(script, null, null, trigMob);
    }

    [Theory]
    [InlineData(@"Name=a\b", @"a\b")]
    [InlineData(@"Name=back\", @"back\")]
    [InlineData(@"Name=say\""hi", @"say\""hi")]
    [InlineData(@"Name=\n", @"\n")]
    public void StringOperand_WithBackslash_CompilesAndMatchesItsValue(string xml, string name)
    {
        var mobile = new PlayerMobile { Name = name };
        try
        {
            Assert.True(Evaluate(xml, mobile));

            mobile.Name = "other";
            Assert.False(Evaluate(xml, mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void NotEqual_CompilesAndEvaluates()
    {
        var mobile = new PlayerMobile { Karma = 5 };
        try
        {
            Assert.True(Evaluate("Karma!=0", mobile));

            mobile.Karma = 0;
            Assert.False(Evaluate("Karma!=0", mobile));
        }
        finally
        {
            mobile.Delete();
        }
    }
}
