using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.Spawners;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Serialization;

/// <summary>
/// Spawner files are ModernUO <see cref="SpawnerDto" /> arrays, so they interchange with [ExportSpawners and
/// [ImportSpawners. Names resolve inside the export root, which is rooted under <see cref="Core.BaseDirectory" />.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class SpawnerDtoFilesTests : IDisposable
{
    private readonly List<ModernSpawner> _spawners = [];
    private readonly List<string> _files = [];

    private static string ExpectedRoot => Path.GetFullPath(Path.Combine(Core.BaseDirectory, "Exports", "Spawners"));

    public void Dispose()
    {
        foreach (var spawner in _spawners)
        {
            spawner.Delete();
        }

        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }

    private ModernSpawner Place(string creature, int x)
    {
        var spawner = new ModernSpawner(2, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), 0, default, creature);
        spawner.MoveToWorld(new Point3D(x, 1500, 0), Map.Felucca);
        _spawners.Add(spawner);
        return spawner;
    }

    private string UniqueName() => $"ms-dto-{Guid.NewGuid():N}.json";

    private string Track(string path)
    {
        _files.Add(path);
        return path;
    }

    private ModernSpawner Configured()
    {
        var spawner = Place("Rabbit", 1500);
        spawner.Name = "Source";
        spawner.SetScriptFromImport(SpawnerScriptHook.Activate, "spawner.Notes = \"on\"", null);
        spawner.SetBehaviorFromImport(KillWaveGauntlet.Name, "waves 1");
        return spawner;
    }

    [Fact]
    public void ExportRoot_IsUnderBaseDirectory()
    {
        Assert.Equal(ExpectedRoot, SpawnerDtoFiles.ExportRoot);
    }

    [Theory]
    [InlineData("spawner.json")]
    [InlineData("my spawner.json")]
    public void TryResolvePath_BareName_ResolvesInsideRoot(string name)
    {
        Assert.True(SpawnerDtoFiles.TryResolvePath(name, out var fullPath));
        Assert.Equal(Path.Combine(ExpectedRoot, name), fullPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../escape.json")]
    [InlineData("..\\escape.json")]
    [InlineData("sub/../../escape.json")]
    [InlineData("sub/file.json")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("\\\\server\\share\\x.json")]
    public void Write_RefusesTraversalAndRootedNames(string name)
    {
        Assert.False(SpawnerDtoFiles.TryResolvePath(name, out _));
        Assert.Throws<ArgumentException>(() => SpawnerDtoFiles.Write([Place("Rabbit", 1500)], name));
    }

    [Fact]
    public void Write_AppendsJsonExtension()
    {
        var name = Path.GetFileNameWithoutExtension(UniqueName());
        var path = Track(SpawnerDtoFiles.Write([Place("Rabbit", 1500)], name));

        Assert.Equal(".json", Path.GetExtension(path));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Write_ThenTryRead_RoundTripsModernSpawner()
    {
        var source = Configured();
        var path = Track(SpawnerDtoFiles.Write([source], UniqueName()));

        Assert.True(SpawnerDtoFiles.TryRead(path, out var dtos, out var error), error);
        var dto = Assert.IsType<ModernSpawnerDto>(Assert.Single(dtos));
        Assert.Equal("Source", dto.Name);
        Assert.Equal("Rabbit", Assert.Single(dto.Entries).SpawnedName);
        Assert.Equal("spawner.Notes = \"on\"", dto.OnActivateScript);
        Assert.Equal(KillWaveGauntlet.Name, dto.BehaviorName);
    }

    [Fact]
    public void TryRead_OldOwnJsonFile_RefusedWithReexportMessage()
    {
        var path = Track(Path.Combine(Path.GetTempPath(), UniqueName()));
        File.WriteAllText(path, """{ "$schema": "modernspawner/v1/spawner.json", "name": "Old" }""");

        Assert.False(SpawnerDtoFiles.TryRead(path, out var dtos, out var error));
        Assert.Null(dtos);
        Assert.Contains("no longer", error);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[ { \"type\": \"NoSuchSpawner\" } ]")]
    [InlineData("")]
    public void TryRead_Malformed_ReturnsErrorNoThrow(string content)
    {
        var path = Track(Path.Combine(Path.GetTempPath(), UniqueName()));
        File.WriteAllText(path, content);

        Assert.False(SpawnerDtoFiles.TryRead(path, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    // A converter's own exceptions (the map converter's FormatException or IndexOutOfRangeException) are not wrapped
    // in JsonException, and a hand-edited file must still be refused, never thrown out of a gump or command.
    [Theory]
    [InlineData("\"NoSuchMap\"")]
    [InlineData("300")]
    public void TryRead_BadMap_ReturnsErrorNoThrow(string map)
    {
        var path = Track(SpawnerDtoFiles.Write([Place("Rabbit", 1500)], UniqueName()));
        File.WriteAllText(path, Regex.Replace(File.ReadAllText(path), "\"map\":\\s*\"[^\"]*\"", $"\"map\": {map}"));

        Assert.False(SpawnerDtoFiles.TryRead(path, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.False(SpawnerDtoFiles.GetFileInfo(Path.GetFileName(path)).IsValid);
    }

    [Fact]
    public void KindOf_NamesTheSpawnerTypeStaffKnow()
    {
        var stock = new Spawner("Rabbit");
        try
        {
            Assert.Equal("Spawner", SpawnerDtoFiles.KindOf(stock.ToDto()));
            Assert.Equal("ModernSpawner", SpawnerDtoFiles.KindOf(Place("Rabbit", 1500).ToDto()));
        }
        finally
        {
            stock.Delete();
        }
    }

    [Fact]
    public void TryRead_MissingFile_ReturnsError()
    {
        Assert.False(SpawnerDtoFiles.TryRead(Path.Combine(ExpectedRoot, UniqueName()), out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void GetFileInfo_CountsSpawnersAndNamesFirstKind()
    {
        var name = UniqueName();
        Track(SpawnerDtoFiles.Write([Configured(), Place("Bird", 1510)], name));

        var info = SpawnerDtoFiles.GetFileInfo(name);

        Assert.True(info.IsValid, info.ValidationError);
        Assert.Equal(2, info.SpawnerCount);
        Assert.Equal("Source", info.FirstSpawnerName);
        Assert.Equal("ModernSpawner", info.FirstSpawnerKind);
        Assert.Contains(name, SpawnerDtoFiles.ListFiles());
    }

    [Fact]
    public void ApplyDtoInPlace_KeepsSerialLocationGuid_ReplacesConfig()
    {
        var dto = (ModernSpawnerDto)Configured().ToDto();
        var target = Place("Bird", 1520);
        var serial = target.Serial;
        var location = target.Location;
        var guid = target.Guid;

        target.ApplyDtoInPlace(dto);

        Assert.Equal(serial, target.Serial);
        Assert.Equal(location, target.Location);
        Assert.Equal(Map.Felucca, target.Map);
        Assert.Equal(guid, target.Guid);
        Assert.Equal("Source", target.Name);
        Assert.Equal("Rabbit", Assert.Single(target.ModernEntries).SpawnedName);
        Assert.Equal("spawner.Notes = \"on\"", target.GetScriptSource(SpawnerScriptHook.Activate));
        Assert.IsType<KillWaveGauntlet>(target.Behavior);
        Assert.True(target.Running);
    }

    [Fact]
    public void ApplyDtoInPlace_StoppedSpawner_StaysStoppedAndEmpty()
    {
        var dto = (ModernSpawnerDto)Configured().ToDto();
        var target = Place("Bird", 1520);
        target.Stop();

        target.ApplyDtoInPlace(dto);

        Assert.False(target.Running);
        Assert.Empty(target.Spawned);
    }

    [Fact]
    public void ApplyDtoInPlace_RunningSpawnerFilledToTheNewCount_KeepsItsTimer()
    {
        // The target's spawns already fill the file's count, which stops the timer; replacing the entries deletes
        // those spawns, so the timer has to come back.
        var source = Place("Rabbit", 1500);
        source.Count = 1;
        var target = Place("Bird", 1520);
        target.Count = 1;
        target.Respawn();

        target.ApplyDtoInPlace((ModernSpawnerDto)source.ToDto());

        Assert.True(target.Running);
        Assert.Empty(target.Spawned);
        Assert.True(target.NextSpawn > TimeSpan.Zero);
    }

    [Fact]
    public void ApplyDtoInPlace_RemovesSpawnOfReplacedEntries()
    {
        var dto = (ModernSpawnerDto)Configured().ToDto();
        var target = Place("Bird", 1520);
        target.Respawn();
        var spawned = new List<ISpawnable>(target.Spawned.Keys);
        Assert.NotEmpty(spawned);

        target.ApplyDtoInPlace(dto);

        foreach (var s in spawned)
        {
            Assert.True(((IEntity)s).Deleted);
        }
    }
}
