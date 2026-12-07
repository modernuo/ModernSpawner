using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Serialization;
using Server.Logging;
using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.FileSystemGlobbing.Abstractions;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// In-game commands for ModernSpawner management.
/// </summary>
public static class ModernSpawnerCommands
{
    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(ModernSpawnerCommands));

    // Initialize runs after every Configure, so ModernSpawnerAccess has read the shard settings.
    public static void Initialize()
    {
        CommandSystem.Register("ImportModernSpawners", ModernSpawnerAccess.ImportExport, ImportModernSpawners_OnCommand);
        CommandSystem.Register("ImportXmlSpawners", ModernSpawnerAccess.ImportExport, ImportXmlSpawners_OnCommand);
        CommandSystem.Register("ExportModernSpawner", ModernSpawnerAccess.ImportExport, ExportModernSpawner_OnCommand);
    }

    [Usage("ImportModernSpawners <file pattern>")]
    [Aliases("ImportModernSpawner")]
    [Description(
        "Imports spawner files written by [ExportModernSpawner or [ExportSpawners, as new spawners. Supports glob patterns (e.g., Data/Spawns/**/*.json)."
    )]
    internal static void ImportModernSpawners_OnCommand(CommandEventArgs e)
    {
        if (e.Arguments.Length == 0)
        {
            e.Mobile.SendMessage("Usage: [ImportModernSpawners <file pattern>");
            e.Mobile.SendMessage("Example: [ImportModernSpawners Data/Spawns/**/*.json");
            return;
        }

        var pattern = e.Arguments[0];
        var files = FindFiles(pattern);

        if (files.Count == 0)
        {
            e.Mobile.SendMessage($"No files found matching: {pattern}");
            return;
        }

        var watch = Stopwatch.StartNew();
        var totalImported = 0;
        var totalFailed = 0;

        foreach (var file in files)
        {
            e.Mobile.SendMessage($"Importing {file.Name}...");

            if (!SpawnerDtoFiles.TryRead(file.FullName, out var dtos, out var error))
            {
                e.Mobile.SendMessage($"Error reading {file.Name}: {error}");
                Logger.Warning("Failed to read spawner file {File}: {Error}", file.FullName, error);
                continue;
            }

            // Every DTO kind builds its own spawner type, as [ImportSpawners does; ToSpawner places it.
            var fileImported = 0;
            foreach (var dto in dtos)
            {
                try
                {
                    var spawner = dto.ToSpawner();
                    spawner.Respawn();
                    totalImported++;
                    fileImported++;
                }
                catch (Exception ex)
                {
                    totalFailed++;
                    Logger.Error(ex, "Failed to import spawner {Name}", dto.Name);
                }
            }

            SpawnerAudit.ImportRan(e.Mobile, file.FullName, fileImported);
        }

        watch.Stop();
        e.Mobile.SendMessage(
            $"Imported {totalImported} spawners from {files.Count} files ({watch.Elapsed.TotalSeconds:F2}s, {totalFailed} failures)");
        Logger.Information(
            "Imported {Count} ModernSpawners from {FileCount} files in {Duration:F2}s",
            totalImported, files.Count, watch.Elapsed.TotalSeconds);
    }

    [Usage("ImportXmlSpawners <file pattern>")]
    [Aliases("XmlToModern")]
    [Description("Imports XmlSpawner XML files as ModernSpawners. Supports both ServUO and Sno's export formats.")]
    private static void ImportXmlSpawners_OnCommand(CommandEventArgs e)
    {
        if (e.Arguments.Length == 0)
        {
            e.Mobile.SendMessage("Usage: [ImportXmlSpawners <file pattern>");
            e.Mobile.SendMessage("Example: [ImportXmlSpawners Spawns/*.xml");
            e.Mobile.SendMessage("Supports ServUO XmlSpawner format and Sno's export format.");
            return;
        }

        var pattern = e.Arguments[0];
        var files = FindFiles(pattern);

        if (files.Count == 0)
        {
            // Try as absolute path
            if (File.Exists(pattern))
            {
                files.Add(new FileInfo(pattern));
            }
            else
            {
                e.Mobile.SendMessage($"No files found matching: {pattern}");
                return;
            }
        }

        var watch = Stopwatch.StartNew();
        var totalImported = 0;
        var totalFailed = 0;
        var totalStopped = 0;
        var totalErrors = new List<string>();
        var totalNotes = new List<string>();

        foreach (var file in files)
        {
            e.Mobile.SendMessage($"Importing {file.Name}...");

            var result = XmlSpawnerImporter.ImportFromFile(file.FullName, respawn: true);
            totalImported += result.Imported;
            totalFailed += result.Failed;
            totalStopped += result.Stopped;
            totalNotes.AddRange(result.Notes);

            if (result.Errors.Count > 0)
            {
                foreach (var error in result.Errors)
                {
                    totalErrors.Add($"{file.Name}: {error}");
                    if (totalErrors.Count <= 10)
                    {
                        e.Mobile.SendMessage(33, error);
                    }
                }
            }

            e.Mobile.SendMessage(
                $"  {result.Imported} imported ({result.Stopped} stopped for untranslated content), {result.Failed} failed");
            SpawnerAudit.ImportRan(e.Mobile, file.FullName, result.Imported);
        }

        watch.Stop();

        e.Mobile.SendMessage(
            $"Total: {totalImported} spawners from {files.Count} files ({watch.Elapsed.TotalSeconds:F2}s, {totalStopped} stopped, {totalFailed} failures)");

        if (totalErrors.Count > 10)
        {
            e.Mobile.SendMessage(33, $"... and {totalErrors.Count - 10} more errors (see log)");
        }

        Logger.Information(
            "Imported {Count} XmlSpawners as ModernSpawners from {FileCount} files in {Duration:F2}s ({Stopped} stopped, {Failures} failures)",
            totalImported, files.Count, watch.Elapsed.TotalSeconds, totalStopped, totalFailed);

        // Notes flag approximated or dropped content: the first 20 go to the caller, all of them to the log.
        for (var i = 0; i < totalNotes.Count && i < 20; i++)
        {
            e.Mobile.SendMessage(totalNotes[i]);
        }

        if (totalNotes.Count > 20)
        {
            e.Mobile.SendMessage($"... and {totalNotes.Count - 20} more notes (see log)");
        }

        foreach (var note in totalNotes)
        {
            Logger.Information("Import note: {Note}", note);
        }

        foreach (var error in totalErrors)
        {
            Logger.Warning("Import error: {Error}", error);
        }
    }

    [Usage("ExportModernSpawner <filename>")]
    [Description("Exports the targeted ModernSpawner to a spawner file in Exports/Spawners, readable by [ImportSpawners.")]
    private static void ExportModernSpawner_OnCommand(CommandEventArgs e)
    {
        if (e.Arguments.Length == 0)
        {
            e.Mobile.SendMessage("Usage: [ExportModernSpawner <filename>");
            return;
        }

        e.Mobile.SendMessage("Target the ModernSpawner to export.");
        e.Mobile.Target = CreateExportTarget(e.Arguments[0]);
    }

    internal static Server.Targeting.Target CreateExportTarget(string fileName) => new ExportSpawnerTarget(fileName);

    private static List<FileInfo> FindFiles(string pattern)
    {
        var files = new List<FileInfo>();
        var baseDir = new DirectoryInfo(Core.BaseDirectory);

        try
        {
            var matches = new Matcher()
                .AddInclude(pattern)
                .Execute(new DirectoryInfoWrapper(baseDir))
                .Files;

            foreach (var match in matches)
            {
                files.Add(new FileInfo(Path.Combine(Core.BaseDirectory, match.Path)));
            }
        }
        catch
        {
            // Fall back to direct path
            var fullPath = Path.Combine(Core.BaseDirectory, pattern);
            if (File.Exists(fullPath))
            {
                files.Add(new FileInfo(fullPath));
            }
        }

        return files;
    }

    private class ExportSpawnerTarget : Server.Targeting.Target
    {
        private readonly string _filename;

        public ExportSpawnerTarget(string filename) : base(30, false, Server.Targeting.TargetFlags.None)
        {
            _filename = filename;
        }

        protected override void OnTarget(Mobile from, object targeted)
        {
            if (targeted is not ModernSpawner spawner)
            {
                from.SendMessage("That is not a ModernSpawner.");
                return;
            }

            try
            {
                var filePath = SpawnerDtoFiles.Write([spawner], _filename);
                from.SendMessage($"Exported to {filePath}");
            }
            catch (ArgumentException ex)
            {
                from.SendMessage($"Export refused: {ex.Message}");
            }
            catch (Exception ex)
            {
                from.SendMessage($"Export failed: {ex.Message}");
                Logger.Error(ex, "Failed to export spawner");
            }
        }
    }
}
