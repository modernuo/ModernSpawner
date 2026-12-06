using System;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Items;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// <c>carries(mobile, itemType [, name])</c> (spec §5.3) against a live mobile: equipped items and the whole
/// backpack, nested containers included, matched by type and, when given, by exact name.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class CarriesFunctionTests
{
    /// <summary>
    /// Type names match in any casing, and the casing evaluated first must not change the answer for the
    /// other (a miss once cached under a case-insensitive key made "Katana" fail after "katana"). Type
    /// lookups are process-wide, so each lowercase-first row names a type no other test names.
    /// </summary>
    [Theory]
    [InlineData("carries", typeof(Katana), "katana", "Katana")]
    [InlineData("hasItem", typeof(Longsword), "longsword", "Longsword")]
    [InlineData("carries", typeof(Dagger), "Dagger", "dagger")]
    [InlineData("hasItem", typeof(Broadsword), "Broadsword", "broadsword")]
    public void TypeNames_MatchInAnyCasing_InEitherOrder(string function, Type itemType, string first, string second)
    {
        var mobile = new Mobile();
        try
        {
            mobile.AddItem(new Backpack());
            mobile.Backpack.DropItem((Item)Activator.CreateInstance(itemType));

            var frame = new ScriptFrame();
            frame.Initialize(ScriptKind.TriggerWhen, null, null, null, mobile);

            foreach (var typeName in (string[])[first, second])
            {
                var source = $"{function}(trigMob, \"{typeName}\")";
                var script = ScriptCompiler.Compile(source, ScriptKind.TriggerWhen);
                Assert.True(script.IsValid);
                Assert.True(script.Condition.EvaluateBoolean(frame), source);
            }
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Theory]
    [InlineData("carries(trigMob, \"Gold\")", true)]
    [InlineData("carries(trigMob, \"Gold\", \"quest gold\")", true)]
    [InlineData("carries(trigMob, \"Gold\", \"Quest Gold\")", false)]
    [InlineData("carries(trigMob, \"Robe\")", true)]
    [InlineData("carries(trigMob, \"Robe\", \"a pilgrim's robe\")", true)]
    [InlineData("carries(trigMob, \"Robe\", \"another robe\")", false)]
    [InlineData("carries(trigMob, \"Longsword\")", false)]
    [InlineData("carries(trigMob, \"NoSuchItemType\")", false)]
    public void Carries_MatchesEquippedAndNestedPackItems(string source, bool expected)
    {
        var script = ScriptCompiler.Compile(source, ScriptKind.TriggerWhen);
        Assert.True(script.IsValid, script.Errors.Count > 0 ? script.Errors[0].ToString() : "no errors");

        var mobile = new Mobile();
        try
        {
            mobile.AddItem(new Backpack());
            mobile.AddItem(new Robe { Name = "a pilgrim's robe" });

            var pouch = new Pouch();
            mobile.Backpack.DropItem(pouch);
            pouch.DropItem(new Gold(5) { Name = "quest gold" });

            var frame = new ScriptFrame();
            frame.Initialize(ScriptKind.TriggerWhen, null, null, null, mobile);

            Assert.Equal(expected, script.Condition.EvaluateBoolean(frame));
        }
        finally
        {
            mobile.Delete();
        }
    }
}
