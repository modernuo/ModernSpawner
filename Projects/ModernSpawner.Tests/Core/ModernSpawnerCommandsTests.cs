using System;
using System.Collections.Generic;
using System.IO;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.Spawners;
using Server.Mobiles;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests;

/// <summary>
/// [ImportModernSpawners and [ExportModernSpawner read and write ModernUO <see cref="SpawnerDto" /> arrays, the same
/// files [ImportSpawners and [ExportSpawners use.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ModernSpawnerCommandsTests : IDisposable
{
    private readonly List<Item> _items = [];
    private readonly List<Mobile> _mobiles = [];
    private readonly List<string> _files = [];
    private readonly List<string> _audit = [];

    public ModernSpawnerCommandsTests()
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

    private Mobile Developer()
    {
        var mobile = new PlayerMobile { Name = "importer", AccessLevel = AccessLevel.Developer };
        _mobiles.Add(mobile);
        return mobile;
    }

    // A target checks range, so the exporter stands beside the spawner.
    private Mobile DeveloperBeside(Item item)
    {
        var mobile = Developer();
        mobile.MoveToWorld(item.Location, item.Map);
        return mobile;
    }

    private T Place<T>(T spawner, int x) where T : Item
    {
        spawner.MoveToWorld(new Point3D(x, 1500, 0), Map.Felucca);
        _items.Add(spawner);
        return spawner;
    }

    [Fact]
    public void Import_MixedKinds_CreatesEachAsItsOwnType_AuditsTheFile()
    {
        var first = Place(new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit"), 1500);
        first.Name = "first";
        var second = Place(new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Bird"), 1510);
        second.Name = "second";
        var stock = Place(new Spawner("Rabbit") { Name = "stock" }, 1520);

        var relative = $"import-dto-{Guid.NewGuid():N}.json";
        var path = Path.Combine(Core.BaseDirectory, relative);
        _files.Add(path);
        File.WriteAllText(path, SpawnerJsonSerializer.SerializeCompact(new List<SpawnerDto> { first.ToDto(), second.ToDto(), stock.ToDto() }));
        _audit.Clear();

        var before = new HashSet<Item>(World.Items.Values);
        ModernSpawnerCommands.ImportModernSpawners_OnCommand(
            new CommandEventArgs(Developer(), "ImportModernSpawners", relative, [relative])
        );

        var created = new List<Item>();
        foreach (var item in new List<Item>(World.Items.Values))
        {
            if (item is BaseSpawner && !before.Contains(item))
            {
                created.Add(item);
                _items.Add(item);
            }
        }

        Assert.Equal(3, created.Count);
        Assert.Contains(created, i => i is ModernSpawner { Name: "first" });
        Assert.Contains(created, i => i is ModernSpawner { Name: "second" });
        Assert.Contains(created, i => i.GetType() == typeof(Spawner) && i.Name == "stock");
        Assert.Single(_audit, l => l.Contains("imported 3 spawner(s) from") && l.Contains(relative));
    }

    [Fact]
    public void Import_OldOwnJsonFile_CreatesNothing()
    {
        var relative = $"import-old-{Guid.NewGuid():N}.json";
        var path = Path.Combine(Core.BaseDirectory, relative);
        _files.Add(path);
        File.WriteAllText(path, """{ "$schema": "modernspawner/v1/spawner.json", "name": "Old" }""");

        var before = World.Items.Count;
        ModernSpawnerCommands.ImportModernSpawners_OnCommand(
            new CommandEventArgs(Developer(), "ImportModernSpawners", relative, [relative])
        );

        Assert.Equal(before, World.Items.Count);
    }

    [Fact]
    public void Export_WritesDtoFileInExportRoot()
    {
        var spawner = Place(new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit"), 1500);
        spawner.Name = "exported";
        var name = $"export-dto-{Guid.NewGuid():N}";
        _files.Add(Path.Combine(SpawnerDtoFiles.ExportRoot, $"{name}.json"));

        ModernSpawnerCommands.CreateExportTarget(name).Invoke(DeveloperBeside(spawner), spawner);

        Assert.True(SpawnerDtoFiles.TryRead(Path.Combine(SpawnerDtoFiles.ExportRoot, $"{name}.json"), out var dtos, out var error), error);
        Assert.Equal("exported", Assert.IsType<ModernSpawnerDto>(Assert.Single(dtos)).Name);
    }

    [Fact]
    public void Export_TraversalName_Refused_WritesNothing()
    {
        var spawner = Place(new ModernSpawner(1, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, "Rabbit"), 1500);
        var name = $"escape-{Guid.NewGuid():N}";
        // Every folder "../name" could land in, whichever directory it was resolved against.
        string[] candidates =
        [
            Path.Combine(SpawnerDtoFiles.ExportRoot, $"{name}.json"),
            Path.Combine(Path.GetDirectoryName(SpawnerDtoFiles.ExportRoot)!, $"{name}.json"),
            Path.Combine(Core.BaseDirectory, $"{name}.json"),
            Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Core.BaseDirectory))!, $"{name}.json")
        ];
        _files.AddRange(candidates);

        ModernSpawnerCommands.CreateExportTarget($"../{name}").Invoke(DeveloperBeside(spawner), spawner);

        foreach (var candidate in candidates)
        {
            Assert.False(File.Exists(candidate), candidate);
        }
    }
}
