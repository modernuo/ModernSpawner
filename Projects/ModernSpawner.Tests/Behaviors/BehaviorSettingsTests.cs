using System;
using Server.Engines.ModernSpawner.Behaviors;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Behaviors;

/// <summary>
/// <see cref="BehaviorSettings" />: the <c>Name Value</c> reader a behaviour configures itself from.
/// </summary>
public class BehaviorSettingsTests
{
    [Fact]
    public void Settings_Pairs_ParseAndReadTyped()
    {
        Assert.True(
            BehaviorSettings.TryParse("waves 3 waveDelay 10 bosses 0x40000001,1073741826", out var settings, out var error)
        );
        Assert.Null(error);
        Assert.Equal(3, settings.Count);

        Assert.True(settings.TryGetInt("WAVES", out var waves));
        Assert.Equal(3, waves);

        Assert.True(settings.TryGetSeconds("waveDelay", out var delay));
        Assert.Equal(TimeSpan.FromSeconds(10), delay);

        Assert.True(settings.TryGetSerials("bosses", out var bosses));
        Assert.Equal([(Serial)0x40000001, (Serial)0x40000002], bosses);

        Assert.True(settings.TryGetString("Waves", out var text));
        Assert.Equal("3", text);
    }

    [Fact]
    public void Settings_QuotedValue_KeepsSpaces()
    {
        Assert.True(BehaviorSettings.TryParse("title \"The Dread Lord\"", out var settings, out _));
        Assert.True(settings.TryGetString("title", out var title));
        Assert.Equal("The Dread Lord", title);
    }

    [Fact]
    public void Settings_MissingOrMistypedValue_IsFalse()
    {
        Assert.True(BehaviorSettings.TryParse("waves three bosses 0x4000000z", out var settings, out _));

        Assert.False(settings.TryGetInt("missing", out _));
        Assert.False(settings.TryGetInt("waves", out _));
        Assert.False(settings.TryGetSeconds("waves", out _));
        Assert.False(settings.TryGetSerials("bosses", out _));
    }

    [Fact]
    public void Settings_NullName_IsFalse()
    {
        Assert.True(BehaviorSettings.TryParse("waves 3 waveDelay 10 bosses 1", out var settings, out _));

        Assert.False(settings.TryGetString(null, out _));
        Assert.False(settings.TryGetInt(null, out _));
        Assert.False(settings.TryGetSeconds(null, out _));
        Assert.False(settings.TryGetSerials(null, out _));
    }

    [Fact]
    public void Settings_OddTokenCount_FailsNamingTheToken()
    {
        Assert.False(BehaviorSettings.TryParse("waves", out _, out var error));
        Assert.Contains("'waves'", error);
    }

    [Fact]
    public void Settings_RepeatedName_Fails()
    {
        Assert.False(BehaviorSettings.TryParse("waves 1 waves 2", out _, out var error));
        Assert.Contains("'waves'", error);
    }

    [Fact]
    public void Settings_RepeatedNameInOtherCase_Fails()
    {
        Assert.False(BehaviorSettings.TryParse("waves 1 WAVES 2", out _, out _));
    }

    [Fact]
    public void Settings_OverMaxLength_Fails()
    {
        var text = "a " + new string('b', BehaviorSettings.MaxLength - 1);
        Assert.Equal(513, text.Length);

        Assert.False(BehaviorSettings.TryParse(text, out _, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("   ")]
    public void Settings_EmptyOrNull_HasNoPairs(string text)
    {
        Assert.True(BehaviorSettings.TryParse(text, out var settings, out var error));
        Assert.Null(error);
        Assert.Equal(0, settings.Count);
        Assert.False(settings.TryGetString("waves", out _));
    }

    [Fact]
    public void Settings_Default_HasNoPairs()
    {
        var settings = default(BehaviorSettings);

        Assert.Equal(0, settings.Count);
        Assert.False(settings.TryGetInt("waves", out _));
    }
}
