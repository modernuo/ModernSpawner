using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Gumps;
using Server.Mobiles;
using Server.Network;
using Server.Tests.Network;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests;

/// <summary>
/// The <c>modernSpawner.access.*</c> settings gate opening a spawner, answering any of its gumps, and
/// the import/export gumps.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class ModernSpawnerAccessTests : IDisposable
{
    private const string GoodScript = "spawner.Notes = \"one\"";

    private readonly List<Mobile> _mobiles = [];
    private readonly List<ModernSpawner> _spawners = [];

    public void Dispose()
    {
        ModernSpawnerAccess.SetForTests();
        SpawnerAudit.TestSink = null;
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }

        foreach (var mobile in _mobiles)
        {
            mobile.Delete();
        }
    }

    private ModernSpawner Place()
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit");
        spawner.MoveToWorld(new Point3D(1500, 1500, 0), Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private PlayerMobile NewMobile(AccessLevel level)
    {
        var mobile = new PlayerMobile { Name = "staff", AccessLevel = level };
        _mobiles.Add(mobile);
        return mobile;
    }

    private PlayerMobile NewConnected(AccessLevel level)
    {
        var mobile = NewMobile(level);
        // CreateTestNetState sets the engine clock to the wall clock; put back the suite's seeded clock, which
        // the wall-time window tests rely on.
        var now = Core._now;
        var state = PacketTestUtilities.CreateTestNetState();
        Core._now = now;
        mobile.NetState = state;
        state.Mobile = mobile;
        return mobile;
    }

    private static void Respond(BaseGump gump, Mobile from, int buttonId, params (int Id, string Text)[] fields)
    {
        var ids = new ushort[fields.Length];
        var ranges = new Range[fields.Length];
        var block = new List<byte>();
        for (var i = 0; i < fields.Length; i++)
        {
            var bytes = Encoding.BigEndianUnicode.GetBytes(fields[i].Text);
            ids[i] = (ushort)fields[i].Id;
            ranges[i] = new Range(block.Count, block.Count + bytes.Length);
            block.AddRange(bytes);
        }

        var info = new RelayInfo(buttonId, ReadOnlySpan<int>.Empty, ids, ranges, block.ToArray());
        gump.OnResponse(from.NetState, info);
    }

    [Fact]
    public void CanOpen_FollowsSetting()
    {
        ModernSpawnerAccess.SetForTests(open: AccessLevel.Seer);

        Assert.True(ModernSpawnerAccess.CanOpen(NewMobile(AccessLevel.Seer)));
        Assert.False(ModernSpawnerAccess.CanOpen(NewMobile(AccessLevel.Counselor)));
        Assert.False(ModernSpawnerAccess.CanOpen(null));
    }

    [Fact]
    public void CanImportExport_FollowsSetting()
    {
        ModernSpawnerAccess.SetForTests();

        Assert.False(ModernSpawnerAccess.CanImportExport(NewMobile(AccessLevel.GameMaster)));
        Assert.True(ModernSpawnerAccess.CanImportExport(NewMobile(AccessLevel.Developer)));
        Assert.False(ModernSpawnerAccess.CanImportExport(null));
    }

    [Fact]
    public void BroadcastFailures_DefaultsToTrue_AndFollowsSetForTests()
    {
        ModernSpawnerAccess.SetForTests();
        Assert.True(ModernSpawnerAccess.BroadcastFailures);

        ModernSpawnerAccess.SetForTests(broadcastFailures: false);
        Assert.False(ModernSpawnerAccess.BroadcastFailures);
    }

    [Fact]
    public void DoubleClick_AtOpen_SendsGump_BelowOpen_DoesNot()
    {
        var spawner = Place();
        var gm = NewConnected(AccessLevel.GameMaster);

        ModernSpawnerAccess.SetForTests(open: AccessLevel.Administrator);
        spawner.OnDoubleClick(gm);
        Assert.False(gm.HasGump<ModernSpawnerGump>());

        ModernSpawnerAccess.SetForTests();
        spawner.OnDoubleClick(gm);
        Assert.True(gm.HasGump<ModernSpawnerGump>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScriptsGump_ResponseAfterDemotion_SavesNothing_WithoutDemotionSaves(bool demoted)
    {
        ModernSpawnerAccess.SetForTests();
        var spawner = Place();
        var gm = NewConnected(AccessLevel.GameMaster);
        var lines = new List<string>();
        SpawnerAudit.TestSink = lines.Add;

        var gump = new ScriptsConfigGump(spawner);
        gm.SendGump(gump);

        if (demoted)
        {
            ModernSpawnerAccess.SetForTests(open: AccessLevel.Administrator);
        }

        // Save, with the whole OnActivate field.
        Respond(gump, gm, 1, (0, GoodScript), (1, ""), (2, ""), (3, ""), (4, ""), (5, ""));

        // The control: the identical relay from a GM who still has access does save.
        if (demoted)
        {
            Assert.Null(spawner.GetScriptSource(SpawnerScriptHook.Activate));
            Assert.Empty(lines);
        }
        else
        {
            Assert.Equal(GoodScript, spawner.GetScriptSource(SpawnerScriptHook.Activate));
            Assert.Single(lines);
        }
    }

    [Theory]
    [InlineData(2)] // Back
    [InlineData(4)] // List files
    [InlineData(6)] // Open folder
    public void ExportGump_BelowImportExport_AnswersNoButton(int buttonId)
    {
        ModernSpawnerAccess.SetForTests();
        var spawner = Place();
        var gm = NewConnected(AccessLevel.GameMaster);
        var dev = NewConnected(AccessLevel.Developer);

        Respond(new SpawnerExportGump(spawner), gm, buttonId);
        Assert.False(gm.HasGump<SpawnerExportGump>());
        Assert.False(gm.HasGump<SpawnerSettingsGump>());

        // The control: the same button at the import/export level is answered.
        Respond(new SpawnerExportGump(spawner), dev, buttonId);
        Assert.True(dev.HasGump<SpawnerExportGump>() || dev.HasGump<SpawnerSettingsGump>());
    }

    [Theory]
    [InlineData(1)] // Back
    [InlineData(2)] // Previous page
    [InlineData(3)] // Next page
    public void ImportGump_BelowImportExport_AnswersNoButton(int buttonId)
    {
        ModernSpawnerAccess.SetForTests();
        var spawner = Place();
        var gm = NewConnected(AccessLevel.GameMaster);
        var dev = NewConnected(AccessLevel.Developer);

        Respond(new SpawnerImportGump(spawner), gm, buttonId);
        Assert.False(gm.HasGump<SpawnerImportGump>());
        Assert.False(gm.HasGump<SpawnerExportGump>());

        Respond(new SpawnerImportGump(spawner), dev, buttonId);
        Assert.True(dev.HasGump<SpawnerImportGump>() || dev.HasGump<SpawnerExportGump>());
    }

    [Fact]
    public void ImportExportGump_BelowSetting_DoesNotExport()
    {
        ModernSpawnerAccess.SetForTests();
        var spawner = Place();
        var gm = NewConnected(AccessLevel.GameMaster);
        var fileName = $"access-test-{Guid.NewGuid():N}.json";
        var path = Path.Combine(SpawnerFileManager.ExportRoot, fileName);

        try
        {
            Respond(new SpawnerExportGump(spawner), gm, 1, (0, fileName));
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportExportGump_AtSetting_Exports()
    {
        ModernSpawnerAccess.SetForTests();
        var spawner = Place();
        var dev = NewConnected(AccessLevel.Developer);
        var fileName = $"access-test-{Guid.NewGuid():N}.json";
        var path = Path.Combine(SpawnerFileManager.ExportRoot, fileName);

        try
        {
            Respond(new SpawnerExportGump(spawner), dev, 1, (0, fileName));
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
