using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Server.Engines.Spawners;
using Server.Json;

namespace Server.Engines.ModernSpawner.Serialization;

/// <summary>
/// Spawner files for the ModernSpawner commands and gumps. A file is a JSON array of ModernUO
/// <see cref="SpawnerDto" />, written and read exactly as [ExportSpawners and [ImportSpawners do, so files move
/// freely between them. File names typed by staff resolve inside <see cref="ExportRoot" /> only.
/// </summary>
public static class SpawnerDtoFiles
{
    /// <summary>
    /// The export directory. A relative value is resolved against <see cref="Core.BaseDirectory" />, never against
    /// the process working directory.
    /// </summary>
    public static string ExportDirectory { get; set; } = Path.Combine("Exports", "Spawners");

    /// <summary>The absolute export directory every file name is resolved inside.</summary>
    public static string ExportRoot => Path.GetFullPath(ExportDirectory, Core.BaseDirectory);

    /// <summary>
    /// Resolves a bare file name inside <see cref="ExportRoot" />. Rooted paths, directory separators of either
    /// platform, drive or stream colons, and the <c>.</c>/<c>..</c> names are refused, so a name typed into a gump
    /// can never reach outside the root.
    /// </summary>
    public static bool TryResolvePath(string fileName, out string fullPath)
    {
        fullPath = null;

        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." ||
            fileName.AsSpan().IndexOfAny('/', '\\', ':') >= 0 || Path.IsPathRooted(fileName))
        {
            return false;
        }

        var root = ExportRoot;
        var candidate = Path.GetFullPath(Path.Join(root, fileName));

        // Belt and braces: the resolved file must sit directly in the root.
        if (!string.Equals(
                Path.GetDirectoryName(candidate),
                Path.TrimEndingDirectorySeparator(root),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
            ))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    /// <summary>
    /// Writes the spawners to <paramref name="fileName" /> in the export root, adding <c>.json</c> when the name has
    /// no extension, and returns the full path.
    /// </summary>
    /// <exception cref="ArgumentException">The name is refused by <see cref="TryResolvePath" />.</exception>
    public static string Write(IReadOnlyList<ModernSpawner> spawners, string fileName)
    {
        // The name is checked as typed: appending the extension first would turn ".." into the legal "...json".
        if (!TryResolvePath(fileName, out var fullPath))
        {
            throw new ArgumentException($"'{fileName}' is not a plain file name in the export folder.", nameof(fileName));
        }

        if (!Path.HasExtension(fullPath))
        {
            fullPath = $"{fullPath}.json";
        }

        var dtos = new List<SpawnerDto>(spawners.Count);
        for (var i = 0; i < spawners.Count; i++)
        {
            dtos.Add(spawners[i].ToDto());
        }

        Directory.CreateDirectory(ExportRoot);
        File.WriteAllText(fullPath, SpawnerJsonSerializer.SerializeCompact(dtos));
        return fullPath;
    }

    /// <summary>
    /// Reads a spawner file. False, with the reason, when the file is missing, is not a spawner array, holds a
    /// spawner type this server does not know, or is in the retired ModernSpawner-only format.
    /// </summary>
    public static bool TryRead(string fullPath, out List<SpawnerDto> dtos, out string error)
    {
        dtos = null;
        error = null;

        if (!File.Exists(fullPath))
        {
            error = $"File not found: {Path.GetFileName(fullPath)}";
            return false;
        }

        try
        {
            var text = File.ReadAllText(fullPath);
            var trimmed = text.AsSpan().TrimStart();
            if (trimmed.Length > 0 && trimmed[0] == '{')
            {
                error = "This file is in the old ModernSpawner-only format, which is no longer read. Re-export it.";
                return false;
            }

            var read = JsonSerializer.Deserialize<List<SpawnerDto>>(text, SpawnerJsonSerializer.Options);
            if (read == null || read.Contains(null))
            {
                error = "The file is not a list of spawners.";
                return false;
            }

            dtos = read;
            return true;
        }
        // Everything: a converter's own exceptions (a map name it cannot parse, a map index out of range) are not
        // wrapped in JsonException, and a bad file must be refused, never thrown out of a gump or command.
        catch (Exception e)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>The <c>.json</c> files in the export root, by name.</summary>
    public static IEnumerable<string> ListFiles()
    {
        Directory.CreateDirectory(ExportRoot);
        foreach (var path in Directory.EnumerateFiles(ExportRoot, "*.json"))
        {
            yield return Path.GetFileName(path);
        }
    }

    /// <summary>A preview of a file in the export root, or null when the name is refused or the file is missing.</summary>
    public static SpawnerDtoFileInfo GetFileInfo(string fileName)
    {
        if (!TryResolvePath(fileName, out var fullPath) || !File.Exists(fullPath))
        {
            return null;
        }

        var file = new FileInfo(fullPath);
        var info = new SpawnerDtoFileInfo
        {
            FileName = file.Name,
            FilePath = fullPath,
            FileSize = file.Length,
            LastModified = file.LastWriteTime
        };

        if (!TryRead(fullPath, out var dtos, out var error))
        {
            info.ValidationError = error;
            return info;
        }

        info.IsValid = true;
        info.SpawnerCount = dtos.Count;
        if (dtos.Count > 0)
        {
            info.FirstSpawnerName = dtos[0].Name;
            info.FirstSpawnerKind = KindOf(dtos[0]);
            info.FirstSpawnerEntries = dtos[0].EntryView?.Count ?? 0;
        }

        return info;
    }

    /// <summary>The spawner type a DTO builds, as staff know it: its file discriminator ("Spawner", "ModernSpawner").</summary>
    public static string KindOf(SpawnerDto dto) =>
        dto.GetType().GetCustomAttribute<JsonDiscoverableTypeAttribute>()?.Discriminator ?? dto.GetType().Name;
}

/// <summary>A preview of one spawner file.</summary>
public sealed class SpawnerDtoFileInfo
{
    public string FileName { get; init; }
    public string FilePath { get; init; }
    public long FileSize { get; init; }
    public DateTime LastModified { get; init; }
    public bool IsValid { get; set; }
    public string ValidationError { get; set; }
    public int SpawnerCount { get; set; }
    public string FirstSpawnerName { get; set; }
    public string FirstSpawnerKind { get; set; }
    public int FirstSpawnerEntries { get; set; }
}
