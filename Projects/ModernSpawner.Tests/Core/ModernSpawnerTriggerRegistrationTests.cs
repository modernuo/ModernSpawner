using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.ModernSpawner.Triggers;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests;

/// <summary>
/// Trigger registration follows every flag and list change: the <see cref="ModernSpawner.TriggerActivated" />
/// setter registers and unregisters immediately, and stopping or deleting a spawner tears the registration
/// down regardless of what the flag says at that moment.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class ModernSpawnerTriggerRegistrationTests
{
    private const string Proximity = "proximity:8:true";

    private static ModernSpawner Place()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        return spawner;
    }

    [Fact]
    public void TogglingTriggerActivated_RegistersAndUnregisters()
    {
        var spawner = Place();
        spawner.AddTriggerDefinition(Proximity);
        Assert.False(spawner.HandlesOnMovement);

        spawner.TriggerActivated = true;
        Assert.True(spawner.HandlesOnMovement);

        spawner.TriggerActivated = false;
        Assert.False(spawner.HandlesOnMovement);
        spawner.Delete();
    }

    [Fact]
    public void AddingDefinitionToActivatedRunningSpawner_RegistersImmediately()
    {
        var spawner = Place();
        spawner.TriggerActivated = true;
        Assert.False(spawner.HandlesOnMovement);

        spawner.AddTriggerDefinition(Proximity);
        spawner.EnsureTriggersActive();
        Assert.True(spawner.HandlesOnMovement);

        spawner.RemoveTriggerDefinitionAt(0);
        spawner.EnsureTriggersActive();
        Assert.False(spawner.HandlesOnMovement);
        spawner.Delete();
    }

    [Fact]
    public void DeletingAnActivatedSpawner_LeavesNothingRegistered()
    {
        var spawner = Place();
        spawner.AddTriggerDefinition(Proximity);
        spawner.TriggerActivated = true;
        Assert.True(spawner.HandlesOnMovement);

        spawner.TriggerActivated = false;
        spawner.TriggerActivated = true;
        spawner.Delete();

        Assert.False(TriggerSystem.Instance.IsRegistered(spawner));
    }

    [Fact]
    public void Stop_KeepsTheRegistrationAndDispatchAlive()
    {
        var spawner = Place();
        spawner.AddTriggerDefinition(Proximity);
        spawner.TriggerActivated = true;

        // A2: stopping stops the timer and nothing else. The registration, and with it movement
        // dispatch, has to survive - a wake trigger can only start a stopped spawner if it still
        // hears the event that would wake it.
        spawner.Stop();
        Assert.False(spawner.Running);
        Assert.True(TriggerSystem.Instance.IsRegistered(spawner));
        Assert.True(spawner.HandlesOnMovement);

        spawner.Start();
        Assert.True(TriggerSystem.Instance.IsRegistered(spawner));

        // Clearing the flag is what unregisters, whether the spawner is running or not.
        spawner.TriggerActivated = false;
        Assert.False(TriggerSystem.Instance.IsRegistered(spawner));

        spawner.TriggerActivated = true;
        Assert.True(TriggerSystem.Instance.IsRegistered(spawner));

        // ...and so does deletion, whatever the flag says at that moment.
        spawner.Delete();
        Assert.False(TriggerSystem.Instance.IsRegistered(spawner));
    }

    [Fact]
    public void GumpTimeTriggerDefinitions_ParseAndRegister()
    {
        // Built exactly as TriggerConfigGump builds them from its hour fields: the registered type
        // names, in the argument format each Parse accepts.
        const int startHour = 18;
        const int endHour = 6;
        var wallTime = $"wall_time_window:{startHour}:0:{endHour}:0";
        const string gameTime = "game_time_window:21:5:true";

        // ParseTrigger returns null for an unrecognised type (it only logs), so this pins the branch.
        Assert.NotNull(TriggerSystem.Instance.ParseTrigger(wallTime));
        Assert.NotNull(TriggerSystem.Instance.ParseTrigger(gameTime));

        var spawner = Place();
        spawner.AddTriggerDefinition(wallTime);
        spawner.AddTriggerDefinition(gameTime);
        spawner.TriggerActivated = true;

        Assert.True(TriggerSystem.Instance.IsRegistered(spawner));
        spawner.Delete();
    }

    [Fact]
    public void DeletingAStoppedSpawner_WithStaleRegistration_Unregisters()
    {
        var spawner = Place();
        spawner.AddTriggerDefinition(Proximity);
        spawner.Stop();                                   // Running false: OnStopped is out of the picture
        TriggerSystem.Instance.ActivateTriggers(spawner); // stale registration behind a false flag
        Assert.True(TriggerSystem.Instance.IsRegistered(spawner));

        spawner.Delete();                                 // only OnDelete can clean this up
        Assert.False(TriggerSystem.Instance.IsRegistered(spawner));
    }

    // The real <Spawns><Points> layout, one element per spawner. IsRunning defaults to False; every test
    // deletes its spawner.
    private static XmlElement Point(string extra, string isRunning)
    {
        var doc = new XmlDocument();
        doc.LoadXml(
            "<Points><Name>RegistrationTest</Name><Map>Felucca</Map><CentreX>1500</CentreX><CentreY>1500</CentreY>" +
            $"<CentreZ>0</CentreZ><IsRunning>{isRunning}</IsRunning>{extra}</Points>");
        return doc.DocumentElement;
    }

    private static ModernSpawner Import(string extra = "", List<string> notes = null, string isRunning = "False") =>
        XmlSpawnerImporter.ImportXmlSpawnerPoint(Point(extra, isRunning), notes ?? []);

    [Fact]
    public void Importer_IsRunningFalse_ProducesStoppedSpawnerThatStillListens()
    {
        var stopped = Import("<ProximityRange>8</ProximityRange>");
        Assert.False(stopped.Running);

        // A1/A2: registration follows TriggerActivated, not Running, so an imported spawner that
        // arrives stopped still listens - it just does not spawn on a timer until it is started.
        Assert.True(stopped.TriggerActivated);
        Assert.True(TriggerSystem.Instance.IsRegistered(stopped));
        stopped.Delete();

        // IsRunning=True must still register and run, so the stop path did not just stop everything.
        var running = Import("<ProximityRange>8</ProximityRange>", isRunning: "True");
        Assert.True(running.Running);
        Assert.True(TriggerSystem.Instance.IsRegistered(running));
        running.Delete();
    }

    [Theory]
    [InlineData("Mining", "skill:Mining:8:0:False:5")]
    [InlineData("Mining+", "skill:Mining+:8:0:False:5")]
    [InlineData("Magery-,50,90", "skill:Magery-:8:50-90:False:5")]
    // An absent min is 0, the reading XmlSpawner itself gave "SkillName,,max".
    [InlineData("Magery,,90", "skill:Magery:8:0-90:False:5")]
    public void Importer_MapsSkillTrigger(string xml, string expected)
    {
        var spawner = Import($"<ProximityRange>8</ProximityRange><SkillTrigger>{xml}</SkillTrigger>");
        try
        {
            Assert.Contains(spawner.TriggerDefinitions, d => d.Text == expected);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Theory]
    // An unknown skill name, and a window whose max is below its min: both are logged and dropped, so no
    // skill definition reaches the spawner. TriggerActivated still comes from ProximityRange, which
    // proves the rejected element neither set it nor cleared it.
    [InlineData("NotASkill")]
    [InlineData("99")]
    [InlineData("Magery,90,50")]
    public void Importer_RejectsMalformedSkillTrigger(string xml)
    {
        var spawner = Import($"<ProximityRange>8</ProximityRange><SkillTrigger>{xml}</SkillTrigger>");
        try
        {
            Assert.DoesNotContain(spawner.TriggerDefinitions, d => d.Text.StartsWith("skill:", StringComparison.Ordinal));
            Assert.Contains(spawner.TriggerDefinitions, d => d.Text == "proximity:8:true:false:5:0");
            Assert.True(spawner.TriggerActivated);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_MapsMinMaxRefractory_AsMinutes()
    {
        var spawner = Import("<MinRefractory>2</MinRefractory><MaxRefractory>5</MaxRefractory>");
        try
        {
            Assert.Equal(TimeSpan.FromMinutes(2), spawner.RefractoryMin);
            Assert.Equal(TimeSpan.FromMinutes(5), spawner.RefractoryMax);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_InvertedRefractoryRange_IsClampedAndNoted()
    {
        var notes = new List<string>();
        var spawner = Import("<MinRefractory>5</MinRefractory><MaxRefractory>2</MaxRefractory>", notes);
        try
        {
            Assert.Equal(TimeSpan.FromMinutes(5), spawner.RefractoryMin);
            Assert.Equal(TimeSpan.FromMinutes(5), spawner.RefractoryMax);
            Assert.Contains(notes, n => n.Contains("clamped", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_SpawnOnTriggerAbsent_IsRunNowOrDrop()
    {
        var spawner = Import("<ProximityRange>8</ProximityRange>");
        try
        {
            Assert.Equal(0, spawner.MaxPendingCycles);
            Assert.Contains(spawner.TriggerDefinitions, d => d.Text == "proximity:8:true:false:5:0");
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_SpawnOnTriggerFalse_DefersToNextTickWithOneSlot()
    {
        var spawner = Import("<ProximityRange>8</ProximityRange><SpawnOnTrigger>False</SpawnOnTrigger>");
        try
        {
            Assert.Equal(1, spawner.MaxPendingCycles);
            Assert.Contains(spawner.TriggerDefinitions, d => d.Text == "proximity:8:true:false:5:0:mode:tick");
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_ProximityAndSpeech_CollapseIntoOneConjunctiveSpeechTrigger()
    {
        var spawner = Import("<ProximityRange>12</ProximityRange><SpeechTrigger>open</SpeechTrigger>");
        try
        {
            Assert.DoesNotContain(spawner.TriggerDefinitions, d => d.Text.StartsWith("proximity:", StringComparison.Ordinal));
            var speech = Assert.Single(spawner.TriggerDefinitions, d => d.Text.StartsWith("speech:", StringComparison.Ordinal));
            var parsed = SpeechTrigger.Parse(speech.Text);
            Assert.Equal("open", parsed.Keyword);
            Assert.Equal(12, parsed.Range);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_ProximitySpeechAndPlayerProperty_AttachesWhenExpression()
    {
        var spawner = Import(
            "<ProximityRange>12</ProximityRange><SpeechTrigger>open</SpeechTrigger><PlayerPropertyName>Karma&gt;0</PlayerPropertyName>");
        try
        {
            var speech = Assert.Single(spawner.TriggerDefinitions, d => d.Text.StartsWith("speech:", StringComparison.Ordinal));
            Assert.EndsWith(":when:trigMob.Karma > 0", speech.Text);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_PlayerPropertyNameAlone_AttachesWhenToAProximityTrigger()
    {
        var spawner = Import("<PlayerPropertyName>Karma&gt;0</PlayerPropertyName>");
        try
        {
            var proximity = Assert.Single(spawner.TriggerDefinitions, d => d.Text.StartsWith("proximity:", StringComparison.Ordinal));
            Assert.EndsWith(":when:trigMob.Karma > 0", proximity.Text);
            Assert.True(spawner.TriggerActivated);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_UnrepresentablePlayerProperty_EmitsTriggerWithoutWhenAndAddsNote()
    {
        var notes = new List<string>();
        var spawner = Import(
            "<ProximityRange>8</ProximityRange><PlayerPropertyName>GETONTHIS,Karma&gt;0</PlayerPropertyName>", notes);
        try
        {
            var proximity = Assert.Single(spawner.TriggerDefinitions, d => d.Text.StartsWith("proximity:", StringComparison.Ordinal));
            Assert.DoesNotContain(":when:", proximity.Text);
            Assert.Contains(notes, n => n.Contains("PlayerPropertyName") && n.Contains("GETONTHIS,Karma>0"));
        }
        finally
        {
            spawner.Delete();
        }
    }

    // mode:tick must precede when: in the emitted definition text - TriggerTokens.Strip treats when: as
    // consuming everything after it, so a token appended past it is swallowed into the expression source.

    [Fact]
    public void Importer_SpawnOnTriggerFalseWithPlayerPropertyAndSpeech_ParsesModeTickWithACompilingWhen()
    {
        var spawner = Import(
            "<ProximityRange>12</ProximityRange><SpeechTrigger>open</SpeechTrigger>" +
            "<PlayerPropertyName>Karma&gt;0</PlayerPropertyName><SpawnOnTrigger>False</SpawnOnTrigger>");
        try
        {
            var speech = Assert.Single(spawner.TriggerDefinitions, d => d.Text.StartsWith("speech:", StringComparison.Ordinal));
            var trigger = TriggerSystem.Instance.ParseTrigger(speech.Text);
            Assert.Equal(CycleMode.Tick, trigger.Mode);
            Assert.NotNull(trigger.When);
            Assert.True(trigger.When.IsValid);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_SpawnOnTriggerFalseWithPlayerPropertyAlone_ParsesModeTickWithACompilingWhen()
    {
        var spawner = Import("<PlayerPropertyName>Karma&gt;0</PlayerPropertyName><SpawnOnTrigger>False</SpawnOnTrigger>");
        try
        {
            var proximity = Assert.Single(spawner.TriggerDefinitions, d => d.Text.StartsWith("proximity:", StringComparison.Ordinal));
            var trigger = TriggerSystem.Instance.ParseTrigger(proximity.Text);
            Assert.Equal(CycleMode.Tick, trigger.Mode);
            Assert.NotNull(trigger.When);
            Assert.True(trigger.When.IsValid);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_SpawnOnTriggerFalseWithUnrepresentablePlayerPropertyAndSpeech_ParsesModeTickWithNoWhen()
    {
        var notes = new List<string>();
        var spawner = Import(
            "<ProximityRange>8</ProximityRange><SpeechTrigger>open</SpeechTrigger>" +
            "<PlayerPropertyName>GETONTHIS,Karma&gt;0</PlayerPropertyName><SpawnOnTrigger>False</SpawnOnTrigger>",
            notes);
        try
        {
            var speech = Assert.Single(spawner.TriggerDefinitions, d => d.Text.StartsWith("speech:", StringComparison.Ordinal));
            Assert.DoesNotContain(":when:", speech.Text);
            Assert.EndsWith(":mode:tick", speech.Text);

            var trigger = TriggerSystem.Instance.ParseTrigger(speech.Text);
            Assert.Equal(CycleMode.Tick, trigger.Mode);
            Assert.Null(trigger.When);
            Assert.Contains(notes, n => n.Contains("PlayerPropertyName") && n.Contains("GETONTHIS,Karma>0"));
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_IsGroup_SetsBaseGroupOnly_NotAllEntriesCycleMode()
    {
        var spawner = Import("<IsGroup>True</IsGroup>");
        try
        {
            Assert.True(spawner.Group);
            Assert.NotEqual(SpawnCycleMode.AllEntries, spawner.CycleMode);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Theory]
    [InlineData("0", "wall_time_window:")] // Realtime
    [InlineData("1", "game_time_window:")] // Gametime
    public void Importer_MapsTodModeToTheMatchingGateAndAddsDespawnNote(string todMode, string expectedPrefix)
    {
        // TODStart/TODEnd are TotalMinutes (dev-docs §2): 480 = 8:00, 1020 = 17:00.
        var notes = new List<string>();
        var spawner = Import($"<TODStart>480</TODStart><TODEnd>1020</TODEnd><TODMode>{todMode}</TODMode>", notes);
        try
        {
            Assert.Contains(spawner.TriggerDefinitions, d => d.Text.StartsWith(expectedPrefix, StringComparison.Ordinal));
            Assert.Contains(notes, n => n.Contains("despawned live spawns") && n.Contains("D10"));
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Importer_Duration_AddsReportNoteOnly()
    {
        var notes = new List<string>();
        var spawner = Import("<Duration>30</Duration>", notes);
        try
        {
            Assert.Contains(notes, n => n.Contains("Duration") && n.Contains("D10"));
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void ImportXmlSpawnerPoint_SequentialSpawning_SetsSequentialAndStartSubgroup()
    {
        var spawner = Import("<SequentialSpawning>2</SequentialSpawning>");
        try
        {
            Assert.Equal(SpawnCycleMode.Sequential, spawner.CycleMode);
            Assert.Equal(2, spawner.CurrentSubgroup);
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void ImportXmlSpawnerPoint_ParsesInvariant()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var spawner = Import("<MinDelay>1.5</MinDelay><MaxDelay>2.5</MaxDelay>");
            try
            {
                Assert.Equal(TimeSpan.FromSeconds(90), spawner.MinDelay);
            }
            finally
            {
                spawner.Delete();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
