using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.Spawners;
using Server.Gumps;
using Server.Mobiles;
using Server.Network;
using Server.Tests.Network;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Gumps;

/// <summary>
/// The import gump applies a spawner file onto the spawner it was opened from, and only a file holding exactly one
/// ModernSpawner: anything else is refused and changes nothing.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnerImportGumpTests : IDisposable
{
    private const int ImportButtonBase = 100;

    private readonly List<Item> _items = [];
    private readonly List<Mobile> _mobiles = [];
    private readonly List<string> _files = [];
    private readonly List<string> _audit = [];

    public SpawnerImportGumpTests()
    {
        ModernSpawnerAccess.SetForTests();
        SpawnerAudit.TestSink = _audit.Add;
    }

    public void Dispose()
    {
        SpawnerAudit.TestSink = null;
        foreach (var item in _items)
        {
            item.Delete();
        }

        foreach (var mobile in _mobiles)
        {
            mobile.Delete();
        }

        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }

    private ModernSpawner Place(string creature, int x)
    {
        var spawner = new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, creature);
        spawner.MoveToWorld(new Point3D(x, 1500, 0), Map.Felucca);
        _items.Add(spawner);
        return spawner;
    }

    private PlayerMobile NewConnectedDeveloper()
    {
        var mobile = new PlayerMobile { Name = "dev", AccessLevel = AccessLevel.Developer };
        _mobiles.Add(mobile);
        // CreateTestNetState sets the engine clock to the wall clock; put back the suite's seeded clock.
        var now = Core._now;
        var state = PacketTestUtilities.CreateTestNetState();
        Core._now = now;
        mobile.NetState = state;
        state.Mobile = mobile;
        return mobile;
    }

    private string WriteFile(List<SpawnerDto> dtos)
    {
        var name = $"import-gump-{Guid.NewGuid():N}.json";
        var path = Path.Combine(SpawnerDtoFiles.ExportRoot, name);
        Directory.CreateDirectory(SpawnerDtoFiles.ExportRoot);
        File.WriteAllText(path, SpawnerJsonSerializer.SerializeCompact(dtos));
        _files.Add(path);
        return name;
    }

    private static void PressImport(ModernSpawner spawner, Mobile from, string fileName)
    {
        var gump = new SpawnerImportGump(spawner);
        var index = SpawnerDtoFiles.ListFiles().ToList().IndexOf(fileName);
        Assert.True(index >= 0);
        gump.OnResponse(
            from.NetState,
            new RelayInfo(ImportButtonBase + index, ReadOnlySpan<int>.Empty, [], [], [])
        );
    }

    [Fact]
    public void Import_OneModernSpawner_AppliesInPlace_Audited()
    {
        var source = Place("Rabbit", 1500);
        source.Name = "Source";
        var name = WriteFile([source.ToDto()]);
        var target = Place("Bird", 1510);
        var serial = target.Serial;
        var gm = NewConnectedDeveloper();
        _audit.Clear();

        PressImport(target, gm, name);

        Assert.Equal(serial, target.Serial);
        Assert.Equal("Source", target.Name);
        Assert.Equal("Rabbit", Assert.Single(target.ModernEntries).SpawnedName);
        Assert.Contains(_audit, l => l.Contains(name));
        Assert.NotNull(gm.FindGump<SpawnerSettingsGump>());
    }

    [Fact]
    public void Import_OntoStoppedSpawner_StaysStoppedAndSpawnsNothing()
    {
        var name = WriteFile([Place("Rabbit", 1500).ToDto()]);
        var target = Place("Bird", 1510);
        target.Stop();
        var gm = NewConnectedDeveloper();

        PressImport(target, gm, name);

        Assert.Equal("Rabbit", Assert.Single(target.ModernEntries).SpawnedName);
        Assert.False(target.Running);
        Assert.Empty(target.Spawned);
    }

    [Fact]
    public void Import_TwoSpawners_Refused_NothingChanges()
    {
        var name = WriteFile([Place("Rabbit", 1500).ToDto(), Place("Bird", 1510).ToDto()]);
        var target = Place("Horse", 1520);
        target.Name = "Untouched";
        var gm = NewConnectedDeveloper();

        PressImport(target, gm, name);

        Assert.Equal("Untouched", target.Name);
        Assert.Equal("Horse", Assert.Single(target.ModernEntries).SpawnedName);
        Assert.NotNull(gm.FindGump<SpawnerImportGump>());
    }

    [Fact]
    public void Import_StockSpawner_Refused_NothingChanges()
    {
        var stock = new Spawner("Rabbit") { Name = "stock" };
        stock.MoveToWorld(new Point3D(1530, 1500, 0), Map.Felucca);
        _items.Add(stock);
        var name = WriteFile([stock.ToDto()]);
        var target = Place("Horse", 1520);
        target.Name = "Untouched";
        var gm = NewConnectedDeveloper();

        PressImport(target, gm, name);

        Assert.Equal("Untouched", target.Name);
        Assert.NotNull(gm.FindGump<SpawnerImportGump>());
    }
}
