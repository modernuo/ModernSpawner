using System;
using System.Globalization;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Items;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scripting.Language;

/// <summary>
/// <see cref="ScriptConvert" />: the assignment conversion table of spec §5.5, one row per cell. A failed
/// conversion is a typed failure with a message, never an exception and never a silent default.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ScriptConvertTests
{
    // Expected texts that depend on the test entity.
    private const string EntityLocation = "$location";
    private const string EntityMap = "$map";
    private const string EntitySerial = "$serial";
    private const string TheEntity = "$entity";

    // Source kinds: "number", "bool", "string", "entity", "nil", "enum".
    [Theory]
    // numeric types
    [InlineData("number", "5", typeof(int), "5")]
    [InlineData("number", "-7", typeof(short), "-7")]
    [InlineData("number", "2.5", typeof(double), "2.5")]
    [InlineData("number", "2.5", typeof(float), "2.5")]
    [InlineData("number", "2.5", typeof(int), null)]
    [InlineData("number", "3e10", typeof(int), null)]
    [InlineData("number", "300", typeof(byte), null)]
    [InlineData("number", "-1", typeof(uint), null)]
    [InlineData("bool", "true", typeof(int), "1")]
    [InlineData("bool", "false", typeof(long), "0")]
    [InlineData("string", "0x497", typeof(int), "1175")]
    [InlineData("string", "42", typeof(int), "42")]
    [InlineData("string", "-3", typeof(int), "-3")]
    [InlineData("string", "2.25", typeof(double), "2.25")]
    [InlineData("string", "0x1FF", typeof(byte), null)]
    [InlineData("string", "lots", typeof(int), null)]
    [InlineData("entity", "", typeof(int), null)]
    [InlineData("nil", "", typeof(int), null)]
    // bool
    [InlineData("number", "0", typeof(bool), "False")]
    [InlineData("number", "2", typeof(bool), "True")]
    [InlineData("bool", "true", typeof(bool), "True")]
    [InlineData("string", "true", typeof(bool), "True")]
    [InlineData("string", "False", typeof(bool), "False")]
    [InlineData("string", "yes", typeof(bool), null)]
    [InlineData("entity", "", typeof(bool), null)]
    [InlineData("nil", "", typeof(bool), null)]
    // string
    [InlineData("number", "1.5", typeof(string), "1.5")]
    [InlineData("number", "3", typeof(string), "3")]
    [InlineData("bool", "true", typeof(string), "true")]
    [InlineData("string", "hello", typeof(string), "hello")]
    [InlineData("entity", "", typeof(string), null)]
    [InlineData("nil", "", typeof(string), "")]
    // enum
    [InlineData("number", "2", typeof(AccessLevel), "GameMaster")]
    [InlineData("number", "99", typeof(AccessLevel), null)]
    [InlineData("number", "1.5", typeof(AccessLevel), null)]
    [InlineData("bool", "true", typeof(AccessLevel), null)]
    [InlineData("string", "gamemaster", typeof(AccessLevel), "GameMaster")]
    [InlineData("string", "Seer", typeof(AccessLevel), "Seer")]
    [InlineData("string", "2", typeof(AccessLevel), "GameMaster")]
    [InlineData("string", "nobody", typeof(AccessLevel), null)]
    [InlineData("string", "42", typeof(AccessLevel), null)]
    [InlineData("entity", "", typeof(AccessLevel), null)]
    [InlineData("nil", "", typeof(AccessLevel), null)]
    [InlineData("enum", "Seer", typeof(AccessLevel), "Seer")]
    [InlineData("enum", "Seer", typeof(Direction), null)]
    // TimeSpan
    [InlineData("number", "90", typeof(TimeSpan), "00:01:30")]
    [InlineData("bool", "true", typeof(TimeSpan), null)]
    [InlineData("string", "00:05:00", typeof(TimeSpan), "00:05:00")]
    [InlineData("string", "soon", typeof(TimeSpan), null)]
    [InlineData("entity", "", typeof(TimeSpan), null)]
    [InlineData("nil", "", typeof(TimeSpan), null)]
    // Point3D
    [InlineData("number", "1", typeof(Point3D), null)]
    [InlineData("bool", "true", typeof(Point3D), null)]
    [InlineData("string", "1,2,3", typeof(Point3D), "(1, 2, 3)")]
    [InlineData("string", "(4, 5, -6)", typeof(Point3D), "(4, 5, -6)")]
    [InlineData("string", "1,2", typeof(Point3D), null)]
    [InlineData("entity", "", typeof(Point3D), EntityLocation)]
    [InlineData("nil", "", typeof(Point3D), null)]
    // Map
    [InlineData("number", "1", typeof(Map), null)]
    [InlineData("bool", "true", typeof(Map), null)]
    [InlineData("string", "Felucca", typeof(Map), "Felucca")]
    [InlineData("string", "Nowhere", typeof(Map), null)]
    [InlineData("entity", "", typeof(Map), EntityMap)]
    [InlineData("nil", "", typeof(Map), "")]
    // entity types
    [InlineData("number", "1", typeof(Mobile), null)]
    [InlineData("bool", "true", typeof(Mobile), null)]
    [InlineData("string", "0x1000", typeof(Mobile), null)]
    [InlineData("entity", "", typeof(Mobile), TheEntity)]
    [InlineData("entity", "", typeof(IEntity), TheEntity)]
    [InlineData("entity", "", typeof(Item), null)]
    [InlineData("nil", "", typeof(Mobile), "")]
    // Serial
    [InlineData("number", "4096", typeof(Serial), "0x00001000")]
    [InlineData("number", "-1", typeof(Serial), null)]
    [InlineData("bool", "true", typeof(Serial), null)]
    [InlineData("string", "0x1000", typeof(Serial), "0x00001000")]
    [InlineData("string", "4096", typeof(Serial), "0x00001000")]
    [InlineData("string", "serial", typeof(Serial), null)]
    [InlineData("entity", "", typeof(Serial), EntitySerial)]
    [InlineData("nil", "", typeof(Serial), null)]
    public void Convert_FollowsTable(string kind, string text, Type target, string expected)
    {
        var mobile = new Mobile();
        mobile.MoveToWorld(new Point3D(10, 20, 5), Map.Felucca);
        try
        {
            var value = MakeValue(kind, text, mobile);

            var ok = ScriptConvert.TryConvert(value, target, out var result, out var error);

            if (expected == null)
            {
                Assert.False(ok, $"{kind} '{text}' converted to {target.Name}: {result}");
                Assert.False(string.IsNullOrEmpty(error));
                return;
            }

            Assert.True(ok, error);
            Assert.Null(error);

            switch (expected)
            {
                case "":
                    {
                        Assert.Null(result);
                        break;
                    }
                case TheEntity:
                    {
                        Assert.Same(mobile, result);
                        break;
                    }
                default:
                    {
                        Assert.IsAssignableFrom(target, result);
                        var wanted = expected switch
                        {
                            EntityLocation => mobile.Location.ToString(),
                            EntityMap      => mobile.Map.ToString(),
                            EntitySerial   => mobile.Serial.ToString(),
                            _              => expected
                        };
                        Assert.Equal(wanted, Convert.ToString(result, CultureInfo.InvariantCulture));
                        break;
                    }
            }
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    public void Convert_OtherValue_OfTargetType_PassesThrough()
    {
        var value = ScriptValue.FromObject(TimeSpan.FromMinutes(2));

        Assert.True(ScriptConvert.TryConvert(value, typeof(TimeSpan), out var result, out _));
        Assert.Equal(TimeSpan.FromMinutes(2), result);
        Assert.False(ScriptConvert.TryConvert(value, typeof(int), out _, out _));
    }

    [Fact]
    public void Convert_DeletedEntity_IsNil()
    {
        var mobile = new Mobile();
        var value = ScriptValue.FromObject(mobile);
        mobile.Delete();

        Assert.True(ScriptConvert.TryConvert(value.Current(), typeof(Mobile), out var result, out _));
        Assert.Null(result);
    }

    private static ScriptValue MakeValue(string kind, string text, Mobile mobile) =>
        kind switch
        {
            "number" => ScriptValue.From(double.Parse(text, CultureInfo.InvariantCulture)),
            "bool"   => ScriptValue.From(bool.Parse(text)),
            "string" => ScriptValue.From(text),
            "entity" => ScriptValue.FromObject(mobile),
            "enum"   => ScriptValue.FromObject(Enum.Parse<AccessLevel>(text)),
            _        => ScriptValue.Nil
        };
}
