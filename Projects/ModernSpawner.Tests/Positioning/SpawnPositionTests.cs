using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Positioning;
using Server.Engines.Spawners;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Positioning;

/// <summary>
/// An entry's rule is parsed once and kept; without a rule, or when the rule finds nothing, the spawner uses
/// ModernUO's base positioning; fill rules keep their place on the spawner.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnPositionTests : IDisposable
{
    private static readonly Point3D Home = new(1500, 1500, 0);

    private readonly List<ModernSpawner> _spawners = [];

    public SpawnPositionTests() => CountingRule.Reset();

    public void Dispose()
    {
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }
    }

    private ModernSpawner Place(Point3D location, int count = 1, string rule = null)
    {
        var spawner = new ModernSpawner(count, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(location, Map.Felucca);
        spawner.HomeRange = 5;
        spawner.ModernEntries[0].PositioningRule = rule;
        _spawners.Add(spawner);
        return spawner;
    }

    private static Point3D SpawnOne(ModernSpawner spawner)
    {
        spawner.RemoveSpawns();
        spawner.Spawn();
        var spawned = Assert.Single(spawner.Spawned).Key;
        return spawned.Location;
    }

    [Fact]
    public void Spawn_NoRule_UsesBasePositioning()
    {
        // Abandoned is a base-positioning mode: it places every spawn on the spawner itself.
        var spawner = Place(Home);
        spawner.SpawnPositionMode = SpawnPositionMode.Abandoned;

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(Home, SpawnOne(spawner));
        }
    }

    [Fact]
    public void Spawn_RuleFindsNothing_UsesBasePositioning()
    {
        var spawner = Place(Home, rule: CountingRule.Name);
        spawner.SpawnPositionMode = SpawnPositionMode.Abandoned;

        Assert.Equal(Home, SpawnOne(spawner));
        Assert.Equal(1, CountingRule.Runs);
    }

    [Fact]
    public void Spawn_InvalidRule_UsesBasePositioning()
    {
        var spawner = Place(Home, rule: "relative:2");
        spawner.SpawnPositionMode = SpawnPositionMode.Abandoned;

        Assert.Equal(Home, SpawnOne(spawner));
    }

    [Fact]
    public void Slot_ParsesOnce()
    {
        var spawner = Place(Home, rule: CountingRule.Name);

        SpawnOne(spawner);
        SpawnOne(spawner);
        SpawnOne(spawner);

        Assert.Equal(1, CountingRule.Parses);
        Assert.Equal(3, CountingRule.Runs);
    }

    [Fact]
    public void Slot_ReparsesOnlyWhenTextChanges()
    {
        var spawner = Place(Home, rule: CountingRule.Name);
        var entry = spawner.ModernEntries[0];

        SpawnOne(spawner);
        entry.PositioningRule = entry.PositioningRule;
        SpawnOne(spawner);
        Assert.Equal(1, CountingRule.Parses);

        // The generated setter stores only a different value, so an equal string never reaches the slot.
        entry.PositioningRule = new string(CountingRule.Name.AsSpan());
        SpawnOne(spawner);
        Assert.Equal(1, CountingRule.Parses);

        entry.PositioningRule = $"{CountingRule.Name} ";
        SpawnOne(spawner);
        Assert.Equal(2, CountingRule.Parses);
    }

    [Fact]
    public void RowFill_IndexIsPerSpawner_AndResets()
    {
        var first = Place(Home, rule: "row_fill");
        var otherHome = new Point3D(1600, 1500, 0);
        var second = Place(otherHome, rule: "row_fill");

        var cell0 = SpawnOne(first);
        var cell1 = SpawnOne(first);
        Assert.NotEqual(cell0, cell1);

        // A second spawner starts its own grid at cell 0, at the same offset from its own home.
        var otherCell0 = SpawnOne(second);
        Assert.Equal(cell0.X - Home.X, otherCell0.X - otherHome.X);
        Assert.Equal(cell0.Y - Home.Y, otherCell0.Y - otherHome.Y);

        first.Reset();
        Assert.Equal(cell0, SpawnOne(first));
    }

    [Fact]
    public void AreaRules_SampleNonSquareSpawnBounds()
    {
        var spawner = Place(Home, rule: "tiles:0");
        spawner.SpawnBounds = new Rectangle3D(Home.X + 10, Home.Y, Home.Z - 10, 8, 2, 20);

        for (var i = 0; i < 20; i++)
        {
            var location = SpawnOne(spawner);
            Assert.True(spawner.SpawnBounds.Contains(location), $"{location} is outside {spawner.SpawnBounds}");
        }
    }

    [Theory]
    [InlineData("row_fill")]
    [InlineData("column_fill:1")]
    public void Fill_HugeHomeRange_DoesNotThrow(string text)
    {
        var spawner = Place(Home, rule: text);
        spawner.HomeRange = 65535;
        Assert.True(PositioningRules.TryParse(text, out var rule, out _));
        var entry = spawner.ModernEntries[0];

        for (var i = 0; i < 3; i++)
        {
            rule.GetPosition(new PositioningContext(spawner, entry, null, Map.Felucca, null));
        }
    }

    /// <summary>A rule that counts how often it is parsed and run, and never finds a spot.</summary>
    private sealed class CountingRule : SimplePositioningRule
    {
        public static readonly string Name = "test_counting_rule";

        static CountingRule() => PositioningRules.Register(new CountingParser());

        public static int Parses { get; private set; }

        public static int Runs { get; private set; }

        public static void Reset()
        {
            Parses = 0;
            Runs = 0;
        }

        public override string RuleName => Name;

        public override string Description => "Test probe: counts parses and runs.";

        public override Point3D GetPosition(in PositioningContext context)
        {
            Runs++;
            return Point3D.Zero;
        }

        private sealed class CountingParser : IPositioningRule
        {
            private static readonly CountingRule _rule = new();

            public string RuleName => Name;

            public string Description => "Test probe: counts parses and runs.";

            public bool TryParse(string parameters, out ParsedPositioningRule rule, out string error)
            {
                Parses++;
                return _rule.TryParse(parameters, out rule, out error);
            }
        }
    }
}
