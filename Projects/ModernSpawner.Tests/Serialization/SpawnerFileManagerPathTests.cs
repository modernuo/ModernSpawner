using System;
using System.IO;
using Server.Engines.ModernSpawner.Serialization;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Serialization;

/// <summary>
/// Export/import file names are bare names inside the export root, which is rooted under
/// <see cref="Core.BaseDirectory" />. Rooted names and names that climb out with <c>..</c>
/// are refused before any file is read or written.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class SpawnerFileManagerPathTests
{
    private const string ValidJson = """{ "name": "Path Test" }""";

    private static string ExpectedRoot => Path.GetFullPath(Path.Combine(Core.BaseDirectory, "Exports", "Spawners"));

    [Fact]
    public void ExportRoot_IsUnderBaseDirectory()
    {
        Assert.Equal(ExpectedRoot, SpawnerFileManager.ExportRoot);
    }

    [Theory]
    [InlineData("spawner.json")]
    [InlineData("my spawner.yaml")]
    public void TryResolvePath_BareName_ResolvesInsideRoot(string name)
    {
        Assert.True(SpawnerFileManager.TryResolvePath(name, out var fullPath));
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
    public void TryResolvePath_RejectsRootedAndTraversingNames(string name)
    {
        Assert.False(SpawnerFileManager.TryResolvePath(name, out _));
    }

    [Fact]
    public void ValidateFile_RootedPathOutsideRoot_IsRejectedEvenWhenFileExists()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"ms-outside-{Guid.NewGuid():N}.json");
        File.WriteAllText(outside, ValidJson);

        try
        {
            Assert.False(SpawnerFileManager.ValidateFile(outside, out var error));
            Assert.NotNull(error);
            Assert.Null(SpawnerFileManager.GetFileInfo(outside));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void ValidateFile_DotDotNameOutsideRoot_IsRejectedEvenWhenFileExists()
    {
        var parent = Path.GetDirectoryName(ExpectedRoot)!;
        Directory.CreateDirectory(parent);
        var name = $"ms-escape-{Guid.NewGuid():N}.json";
        var outside = Path.Combine(parent, name);
        File.WriteAllText(outside, ValidJson);

        try
        {
            Assert.False(SpawnerFileManager.ValidateFile($"../{name}", out _));
            Assert.Null(SpawnerFileManager.GetFileInfo($"../{name}"));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void ValidateFile_BareNameInsideRoot_IsAccepted()
    {
        Directory.CreateDirectory(ExpectedRoot);
        var name = $"ms-inside-{Guid.NewGuid():N}.json";
        var inside = Path.Combine(ExpectedRoot, name);
        File.WriteAllText(inside, ValidJson);

        try
        {
            Assert.True(SpawnerFileManager.ValidateFile(name, out var error), error);
        }
        finally
        {
            File.Delete(inside);
        }
    }

    [Fact]
    public void Import_And_ApplyConfiguration_RejectTraversingNames()
    {
        Assert.Throws<ArgumentException>(() => SpawnerFileManager.Import("../escape.json"));
        Assert.Throws<ArgumentException>(() => SpawnerFileManager.ImportMultiple("/abs/escape.json"));

        var spawner = new ModernSpawner();
        try
        {
            Assert.Throws<ArgumentException>(() => SpawnerFileManager.ApplyConfiguration(spawner, "../escape.json"));
        }
        finally
        {
            spawner.Delete();
        }
    }

    [Fact]
    public void Export_RejectsTraversingNames_WithoutWriting()
    {
        var spawner = new ModernSpawner();
        var parent = Path.GetDirectoryName(ExpectedRoot)!;
        var name = $"ms-export-escape-{Guid.NewGuid():N}.json";

        try
        {
            Assert.Throws<ArgumentException>(() => SpawnerFileManager.Export(spawner, $"../{name}"));
            Assert.Throws<ArgumentException>(() => SpawnerFileManager.ExportMultiple([spawner], $"../{name}"));
            Assert.False(File.Exists(Path.Combine(parent, name)));
        }
        finally
        {
            spawner.Delete();
        }
    }
}
