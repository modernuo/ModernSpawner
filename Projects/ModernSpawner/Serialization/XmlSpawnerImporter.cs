using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using Server.Engines.Events;
using Server.Engines.ModernSpawner.Migration;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Logging;

namespace Server.Engines.ModernSpawner.Serialization;

/// <summary>
/// Imports XmlSpawner configurations from XML format (both ServUO and Sno's export format).
/// </summary>
public static class XmlSpawnerImporter
{
    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(XmlSpawnerImporter));

    /// <summary>
    /// Range used for a speech or property trigger when the point carries no <c>ProximityRange</c> of
    /// its own.
    /// </summary>
    private const int DefaultTriggerRange = 10;

    /// <summary>The <c>Objects2</c> entry keys; a spawn string ends at the first <c>:KEY=</c>.</summary>
    private static readonly string[] _objects2Keys = ["MX", "SB", "RT", "TO", "KL", "RK", "CA", "DN", "DX", "SP", "PR"];

    /// <summary>
    /// Import results from an XML file. <paramref name="Notes"/> carries one advisory line per spawner
    /// for anything the import approximated or dropped (a TOD window that no longer despawns on close, a
    /// <c>Duration</c> with no despawn timer to carry it, an untranslated spawn string or trigger test,
    /// ...), the same mechanism <see cref="Errors"/> already uses rather than a second report type.
    /// <paramref name="Stopped"/> counts spawners imported with <c>Running == false</c> because of
    /// untranslated content; those are never respawned on import.
    /// </summary>
    public record ImportResult(int Imported, int Failed, int Stopped, List<string> Errors, List<string> Notes);

    /// <summary>
    /// Imports XmlSpawners from an XML file and creates ModernSpawner instances.
    /// Supports both ServUO XmlSpawner format (Points with Objects2) and Sno's export format.
    /// </summary>
    public static ImportResult ImportFromFile(string filePath, bool respawn = true)
    {
        if (!File.Exists(filePath))
        {
            return new ImportResult(0, 0, 0, [$"File not found: {filePath}"], []);
        }

        var doc = new XmlDocument();
        try
        {
            doc.Load(filePath);
        }
        catch (Exception ex)
        {
            return new ImportResult(0, 0, 0, [$"Failed to load XML: {ex.Message}"], []);
        }

        var errors = new List<string>();
        var notes = new List<string>();
        var imported = 0;
        var failed = 0;
        var stopped = 0;

        // Try ServUO XmlSpawner format first (Spawns/Points)
        var spawnsRoot = doc["Spawns"];
        if (spawnsRoot != null)
        {
            var points = spawnsRoot.GetElementsByTagName("Points");
            foreach (XmlElement point in points)
            {
                try
                {
                    var pointNotes = new List<string>();
                    var spawner = ImportXmlSpawnerPoint(point, pointNotes, out var untranslated);
                    if (spawner != null)
                    {
                        // A spawner stopped for untranslated content stays empty until an operator reviews it, and
                        // one the file marked IsRunning=False stays empty because the operator had disabled it.
                        if (untranslated)
                        {
                            stopped++;
                        }
                        else if (respawn && spawner.Running)
                        {
                            spawner.Respawn();
                        }

                        imported++;
                        foreach (var note in pointNotes)
                        {
                            notes.Add($"{spawner.Name}: {note}");
                        }
                    }
                    else
                    {
                        failed++;
                        errors.Add($"Failed to create spawner from point: {GetText(point["Name"], "unknown")}");
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"Error importing point: {ex.Message}");
                }
            }

            return new ImportResult(imported, failed, stopped, errors, notes);
        }

        // Try Sno's export format (spawners/spawner)
        var spawnersRoot = doc["spawners"];
        if (spawnersRoot != null)
        {
            var spawners = spawnersRoot.GetElementsByTagName("spawner");
            foreach (XmlElement spawnerNode in spawners)
            {
                try
                {
                    var spawner = ImportSnoSpawner(spawnerNode);
                    if (spawner != null)
                    {
                        if (respawn)
                        {
                            spawner.Respawn();
                        }
                        imported++;
                    }
                    else
                    {
                        failed++;
                        errors.Add($"Failed to create spawner: {GetText(spawnerNode["name"], "unknown")}");
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"Error importing spawner: {ex.Message}");
                }
            }

            return new ImportResult(imported, failed, 0, errors, notes);
        }

        return new ImportResult(0, 0, 0, ["Unrecognized XML format. Expected <Spawns> or <spawners> root element."], []);
    }

    /// <summary>
    /// Imports a ServUO XmlSpawner Point element.
    /// </summary>
    /// <param name="point">The Point element.</param>
    /// <param name="notes">Receives one advisory line per approximated or dropped attribute.</param>
    internal static ModernSpawner ImportXmlSpawnerPoint(XmlElement point, List<string> notes) =>
        ImportXmlSpawnerPoint(point, notes, out _);

    /// <summary>
    /// Imports a ServUO XmlSpawner Point element. Every spawn string goes through
    /// <see cref="XmlSpawnTranslator" />; anything left untranslated (a spawn-string piece, the
    /// <c>PlayerPropertyName</c> or a carried-item test) is written to the spawner's <c>Notes</c> and to
    /// <paramref name="notes" />, and the spawner lands stopped (ruling Q2).
    /// </summary>
    /// <param name="point">The Point element.</param>
    /// <param name="notes">
    /// Receives one line per approximated, dropped or untranslated piece; the caller prefixes the spawner name.
    /// </param>
    /// <param name="untranslated">True when any piece was untranslated and the spawner was stopped for it.</param>
    internal static ModernSpawner ImportXmlSpawnerPoint(XmlElement point, List<string> notes, out bool untranslated)
    {
        untranslated = false;

        // Parse location
        var centreX = ParseInt(GetText(point["CentreX"], "0"));
        var centreY = ParseInt(GetText(point["CentreY"], "0"));
        var centreZ = ParseInt(GetText(point["CentreZ"], "0"));
        var location = new Point3D(centreX, centreY, centreZ);

        // Parse map
        var mapName = GetText(point["Map"], "Felucca");
        var map = Map.Parse(mapName);
        if (map == null || map == Map.Internal)
        {
            Logger.Warning("Invalid map '{MapName}' for spawner, skipping", mapName);
            return null;
        }

        // Parse spawn area
        var x = ParseInt(GetText(point["X"], centreX.ToString()));
        var y = ParseInt(GetText(point["Y"], centreY.ToString()));
        var width = ParseInt(GetText(point["Width"], "0"));
        var height = ParseInt(GetText(point["Height"], "0"));
        var range = ParseInt(GetText(point["Range"], "4"));

        // Parse timing
        var minDelayMins = ParseDouble(GetText(point["MinDelay"], "5"));
        var maxDelayMins = ParseDouble(GetText(point["MaxDelay"], "10"));
        var delayInSec = bool.Parse(GetText(point["DelayInSec"], "False"));

        TimeSpan minDelay, maxDelay;
        if (delayInSec)
        {
            minDelay = TimeSpan.FromSeconds(minDelayMins);
            maxDelay = TimeSpan.FromSeconds(maxDelayMins);
        }
        else
        {
            minDelay = TimeSpan.FromMinutes(minDelayMins);
            maxDelay = TimeSpan.FromMinutes(maxDelayMins);
        }

        // Parse other properties
        var name = GetText(point["Name"], "XmlSpawner Import");
        var maxCount = ParseInt(GetText(point["MaxCount"], "1"));
        var team = ParseInt(GetText(point["Team"], "0"));
        var isGroup = bool.Parse(GetText(point["IsGroup"], "False"));
        var isRunning = bool.Parse(GetText(point["IsRunning"], "True"));
        var sequentialSpawn = ParseInt(GetText(point["SequentialSpawning"], "-1"));
        var isHomeRangeRelative = bool.Parse(GetText(point["IsHomeRangeRelative"], "False"));
        var regionName = GetText(point["RegionName"], null);

        // Parse proximity/speech/property triggers
        var proximityRange = ParseInt(GetText(point["ProximityRange"], "-1"));
        var speechTrigger = GetText(point["SpeechTrigger"], null);
        var playerPropertyName = GetText(point["PlayerPropertyName"], null);
        var itemTriggerName = GetText(point["ItemTriggerName"], null);
        var noItemTriggerName = GetText(point["NoItemTriggerName"], null);
        var proximitySound = GetText(point["ProximityTriggerSound"], null);
        var proximityMessage = GetText(point["ProximityTriggerMessage"], null);

        // Refractory lockout: MinRefractory/MaxRefractory are minutes (dev-docs §2/§3).
        var minRefractory = ParseDouble(GetText(point["MinRefractory"], "0"));
        var maxRefractory = ParseDouble(GetText(point["MaxRefractory"], "0"));

        // SpawnOnTrigger=False defers the accepted event to the next tick (mode:tick) behind a one-slot
        // queue; SpawnOnTrigger=True or absent reproduces XmlSpawner's own run-now-or-drop semantics
        // (ruling §13.2).
        var spawnOnTrigger = bool.Parse(GetText(point["SpawnOnTrigger"], "True"));

        // Parse time of day. TODStart/TODEnd are TotalMinutes; TODMode 0 = Realtime (wall clock), 1 =
        // Gametime (dev-docs §2/§3).
        var todStart = ParseDouble(GetText(point["TODStart"], "-1"));
        var todEnd = ParseDouble(GetText(point["TODEnd"], "-1"));
        var todMode = ParseInt(GetText(point["TODMode"], "0"));

        var duration = ParseDouble(GetText(point["Duration"], "-1"));

        // IsGroup maps to base Group only, never to the AllEntries cycle mode (design §7); only
        // SequentialSpawn drives the cycle mode now.
        var cycleMode = MapLegacyCycleMode(sequentialSpawn);

        // Create spawner
        var spawner = new ModernSpawner
        {
            Name = name,
            Count = maxCount,
            MinDelay = minDelay,
            MaxDelay = maxDelay,
            Team = team,
            Group = isGroup,
            CycleMode = cycleMode,
            CurrentSubgroup = sequentialSpawn > 0 ? sequentialSpawn : 0,
            MaxPendingCycles = spawnOnTrigger ? 0 : 1,
            SpawnLocationIsHome = isHomeRangeRelative
        };

        if (minRefractory > 0 || maxRefractory > 0)
        {
            spawner.RefractoryMin = TimeSpan.FromMinutes(minRefractory);
            spawner.RefractoryMax = TimeSpan.FromMinutes(Math.Max(maxRefractory, minRefractory));

            if (maxRefractory < minRefractory)
            {
                // An inverted range is a configuration mistake in the source file, not a shape this
                // model has an answer for, so the lockout becomes the fixed minimum and the operator
                // is told which spawner had it.
                notes?.Add(
                    $"Refractory max ({maxRefractory}m) was below min ({minRefractory}m); the lockout was clamped to a fixed {minRefractory}m."
                );
            }
        }

        spawner.MoveToWorld(location, map);

        // Set spawn bounds
        if (width > 0 && height > 0)
        {
            spawner.SpawnBounds = new Rectangle3D(x, y, -128, width, height, 256);
        }
        else
        {
            spawner.HomeRange = range;
        }

        // After MoveToWorld: a region name is looked up on the spawner's map.
        if (!string.IsNullOrWhiteSpace(regionName))
        {
            spawner.SpawnRegionName = regionName;
            if (spawner.SpawnRegion == null)
            {
                notes?.Add($"Spawn region '{spawner.SpawnRegionName}' was not found on {map}; the spawner spawns in its bounds until it exists.");
            }
        }

        var pieces = new List<XmlUntranslated>();
        var approximations = new List<string>();

        // Objects2 is the current layout; Objects (type=count:...) is the legacy one, read when Objects2 is absent.
        var objects2 = GetText(point["Objects2"], "");
        if (!string.IsNullOrEmpty(objects2))
        {
            foreach (var (spawnString, keys) in SplitObjects2(objects2))
            {
                AddTranslatedEntry(spawner, spawnString, keys, -1, maxCount, pieces, approximations);
            }
        }
        else
        {
            foreach (var (spawnString, count) in SplitLegacyObjects(GetText(point["Objects"], "")))
            {
                AddTranslatedEntry(spawner, spawnString, null, count, maxCount, pieces, approximations);
            }
        }

        // XmlSpawner tests proximity, speech, the player property and the carried items conjunctively (dev-docs
        // §8), so they all fold into one trigger's when: rather than independent (effectively OR'd) triggers.
        var when = BuildWhen(playerPropertyName, itemTriggerName, noItemTriggerName, pieces);

        if (!string.IsNullOrEmpty(speechTrigger))
        {
            var trigRange = proximityRange >= 0 ? proximityRange : DefaultTriggerRange;
            var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(speechTrigger));
            var positional = $"speech:{encoded}:true:false:{trigRange}:true:5";

            spawner.AddTriggerDefinition(BuildEventDefinition(positional, spawnOnTrigger, when));
            spawner.TriggerActivated = true;
        }
        else if (proximityRange >= 0)
        {
            var positional = $"proximity:{proximityRange}:true:false:5:0";

            spawner.AddTriggerDefinition(BuildEventDefinition(positional, spawnOnTrigger, when));
            spawner.TriggerActivated = true;
        }
        else if (!string.IsNullOrEmpty(playerPropertyName) || !string.IsNullOrEmpty(itemTriggerName) ||
                 !string.IsNullOrEmpty(noItemTriggerName))
        {
            var positional = $"proximity:{DefaultTriggerRange}:true:false:5:0";

            spawner.AddTriggerDefinition(BuildEventDefinition(positional, spawnOnTrigger, when));
            spawner.TriggerActivated = true;
        }

        // The feedback ran on an accepted trigger; there is no trigger feedback hook to carry it yet.
        if (!string.IsNullOrWhiteSpace(proximitySound) &&
            !(int.TryParse(proximitySound, NumberStyles.Integer, CultureInfo.InvariantCulture, out var soundId) && soundId <= 0))
        {
            approximations.Add($"ProximityTriggerSound={proximitySound} (dropped (no trigger feedback hook yet))");
        }

        if (!string.IsNullOrWhiteSpace(proximityMessage))
        {
            approximations.Add($"ProximityTriggerMessage={proximityMessage} (dropped (no trigger feedback hook yet))");
        }

        var skillTrigger = GetText(point["SkillTrigger"], null);
        if (!string.IsNullOrWhiteSpace(skillTrigger))
        {
            var positional = MapSkillTrigger(skillTrigger, proximityRange < 0 ? DefaultTriggerRange : proximityRange);
            if (positional != null)
            {
                spawner.AddTriggerDefinition(BuildEventDefinition(positional, spawnOnTrigger, null));
                spawner.TriggerActivated = true;
            }
        }

        // Time-of-day gate. XmlSpawner despawned live spawns when the window closed; D2 keeps them
        // running, since per-spawn lifetimes are tracked separately under D10.
        if (todStart >= 0 || todEnd >= 0)
        {
            AddTimeOfDayGate(spawner, todMode, Math.Max(todStart, 0), Math.Max(todEnd, 0));
            notes?.Add("XmlSpawner despawned live spawns when the window closed; D2 keeps them (lifetimes are D10).");
        }

        // Duration is a per-spawn lifetime XmlSpawner enforced; ModernSpawner has no entry despawn timer
        // yet (D10), so the value is reported and dropped rather than approximated.
        if (duration > 0)
        {
            notes?.Add($"Duration ({duration} min) is a per-spawn lifetime; ModernSpawner has no entry despawn timer yet (D10) and the value was dropped.");
        }

        foreach (var approximation in approximations)
        {
            notes?.Add($"approximated: {approximation}");
        }

        foreach (var piece in pieces)
        {
            var line = $"XmlSpawner not imported: {piece.Original} ({piece.Reason})";
            spawner.Notes = string.IsNullOrEmpty(spawner.Notes) ? line : $"{spawner.Notes}\n{line}";
            notes?.Add($"not imported: {piece.Original} ({piece.Reason}); imported stopped");
        }

        untranslated = pieces.Count > 0;

        // The spawner is constructed running, so a file that says IsRunning=False, or a spawner with
        // untranslated content, has to stop it explicitly; Start()/Stop() only reach OnStarted/OnStopped when
        // Running flips, so register (or unregister) the definitions explicitly afterwards.
        if (!isRunning || untranslated)
        {
            spawner.Stop();
        }

        spawner.EnsureTriggersActive();

        return spawner;
    }

    /// <summary>
    /// Maps the legacy <c>SequentialSpawn</c> flag onto a <see cref="SpawnCycleMode"/>. Public so it can
    /// be used by other importers and exercised directly by unit tests.
    /// </summary>
    /// <remarks>
    /// <c>IsGroup</c> used to force <see cref="SpawnCycleMode.AllEntries"/> here, but XmlSpawner's
    /// "group" is respawn-all-when-all-dead - base <see cref="ModernSpawner.Group"/> - not the
    /// per-cycle-per-entry <c>AllEntries</c> mode (design §7); it is mapped there instead, and no longer
    /// affects the cycle mode at all.
    /// </remarks>
    public static SpawnCycleMode MapLegacyCycleMode(int sequentialSpawn) =>
        sequentialSpawn >= 0 ? SpawnCycleMode.Sequential : SpawnCycleMode.Random;

    /// <summary>
    /// Splits <c>Objects2</c> into its entries: <c>spawnString:KEY=value:...:OBJ=spawnString:...</c>. Entries are
    /// separated by <c>:OBJ=</c>, and a spawn string ends at the first <c>:</c> that begins <c>:KEY=</c> for one of
    /// the entry keys, so a <c>:</c> inside the spawn string itself is kept.
    /// </summary>
    internal static List<(string SpawnString, string Keys)> SplitObjects2(string objects2)
    {
        var result = new List<(string, string)>();
        if (objects2.StartsWith("OBJ=", StringComparison.Ordinal))
        {
            objects2 = objects2[4..];
        }

        foreach (var chunk in objects2.Split(":OBJ="))
        {
            var end = FindEntryKeys(chunk);
            var spawnString = chunk[..end].Trim();
            if (spawnString.Length > 0)
            {
                result.Add((spawnString, chunk[end..]));
            }
        }

        return result;
    }

    private static int FindEntryKeys(string chunk)
    {
        for (var i = 0; i < chunk.Length; i++)
        {
            if (chunk[i] != ':')
            {
                continue;
            }

            foreach (var key in _objects2Keys)
            {
                var keyEnd = i + 1 + key.Length;
                if (keyEnd < chunk.Length && chunk[keyEnd] == '=' &&
                    string.CompareOrdinal(chunk, i + 1, key, 0, key.Length) == 0)
                {
                    return i;
                }
            }
        }

        return chunk.Length;
    }

    /// <summary>
    /// Splits the legacy <c>Objects</c> layout, <c>spawnString=count:spawnString=count</c>. A missing or
    /// unparseable count is -1 (the spawner's <c>MaxCount</c>).
    /// </summary>
    internal static List<(string SpawnString, int Count)> SplitLegacyObjects(string objects)
    {
        var result = new List<(string, int)>();
        foreach (var part in objects.Split(':'))
        {
            var spawnString = part;
            var count = -1;
            var eq = part.AsSpan().LastIndexOf('=');
            if (eq >= 0 && int.TryParse(part.AsSpan(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                spawnString = part[..eq];
                count = parsed;
            }

            spawnString = spawnString.Trim();
            if (spawnString.Length > 0)
            {
                result.Add((spawnString, count));
            }
        }

        return result;
    }

    /// <summary>
    /// Translates one spawn string and adds its entry, if it has one, with the <c>Objects2</c> keys applied.
    /// Untranslated pieces and approximation lines go to <paramref name="pieces" /> and
    /// <paramref name="approximations" />.
    /// </summary>
    /// <param name="spawner">The spawner to add to.</param>
    /// <param name="spawnString">The XmlSpawner spawn string.</param>
    /// <param name="keys">The <c>:KEY=value</c> tail from <c>Objects2</c>, or null.</param>
    /// <param name="count">The legacy count, or -1 to use <c>MX</c> or <paramref name="defaultMaxCount" />.</param>
    /// <param name="defaultMaxCount">The spawner's <c>MaxCount</c>.</param>
    /// <param name="pieces">Receives the untranslated pieces.</param>
    /// <param name="approximations">Receives the approximation lines.</param>
    private static void AddTranslatedEntry(
        ModernSpawner spawner, string spawnString, string keys, int count, int defaultMaxCount,
        List<XmlUntranslated> pieces, List<string> approximations
    )
    {
        var translation = XmlSpawnTranslator.Translate(spawnString);
        pieces.AddRange(translation.Untranslated);
        approximations.AddRange(translation.Approximations);

        if (translation.TypeName == null)
        {
            return;
        }

        var maxCount = count >= 0 ? count : defaultMaxCount;
        var probability = 100;
        var subgroup = 0;
        var minDelay = TimeSpan.Zero;
        var maxDelay = TimeSpan.Zero;

        foreach (var part in (keys ?? "").Split(':'))
        {
            var eqIndex = part.IndexOf('=', StringComparison.Ordinal);
            if (eqIndex <= 0)
            {
                continue;
            }

            var value = part[(eqIndex + 1)..];

            // RT, TO, KL, RK, CA and PR have no ModernSpawner counterpart yet and are read past.
            switch (part[..eqIndex].ToUpperInvariant())
            {
                case "MX":
                    {
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mx))
                        {
                            maxCount = mx;
                        }

                        break;
                    }
                case "SB":
                    {
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sb))
                        {
                            subgroup = sb;
                        }

                        break;
                    }
                case "SP": // Spawn probability (1 = 100%)
                    {
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sp))
                        {
                            probability = (int)(sp * 100);
                            if (probability <= 0)
                            {
                                probability = 100;
                            }
                        }

                        break;
                    }
                case "DN": // Min delay, minutes
                    {
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dn) && dn > 0)
                        {
                            minDelay = TimeSpan.FromMinutes(dn);
                        }

                        break;
                    }
                case "DX": // Max delay, minutes
                    {
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dx) && dx > 0)
                        {
                            maxDelay = TimeSpan.FromMinutes(dx);
                        }

                        break;
                    }
            }
        }

        var entry = spawner.AddModernEntry(
            creatureName: translation.TypeName,
            probability: probability,
            maxCount: maxCount,
            properties: translation.Properties,
            parameters: translation.Parameters,
            minDelay: minDelay,
            maxDelay: maxDelay,
            dotimer: false
        );
        entry.Subgroup = subgroup;
        entry.SetScriptFromImport(EntryScriptHook.Spawn, translation.SpawnScript, null);
        entry.SetScriptFromImport(EntryScriptHook.Condition, translation.ConditionScript, null);
    }

    /// <summary>
    /// Imports a spawner from Sno's export format.
    /// </summary>
    private static ModernSpawner ImportSnoSpawner(XmlElement node)
    {
        var count = ParseInt(GetText(node["count"], "1"));
        var homeRange = ParseInt(GetText(node["homerange"], "4"));
        var walkingRange = ParseInt(GetText(node["walkingrange"], "-1"));
        var team = ParseInt(GetText(node["team"], "0"));
        var group = bool.Parse(GetText(node["group"], "False"));

        var maxDelay = TimeSpan.Parse(GetText(node["maxdelay"], "10:00"));
        var minDelay = TimeSpan.Parse(GetText(node["mindelay"], "05:00"));

        var name = GetText(node["name"], "Spawner Import");
        var locationStr = GetText(node["location"], "");
        var mapName = GetText(node["map"], "Felucca");

        if (string.IsNullOrEmpty(locationStr))
        {
            Logger.Warning("No location specified for spawner '{Name}', skipping", name);
            return null;
        }

        var location = Point3D.Parse(locationStr);
        var map = Map.Parse(mapName);
        if (map == null || map == Map.Internal)
        {
            Logger.Warning("Invalid map '{MapName}' for spawner '{Name}', skipping", mapName, name);
            return null;
        }

        var spawner = new ModernSpawner
        {
            Name = name,
            MinDelay = minDelay,
            MaxDelay = maxDelay,
            Team = team,
            Group = group,
            HomeRange = homeRange
        };

        if (walkingRange >= 0)
        {
            spawner.WalkingRange = walkingRange;
        }

        spawner.MoveToWorld(location, map);

        // Parse creature names
        var creaturesNode = node["creaturesname"];
        if (creaturesNode != null)
        {
            foreach (XmlElement ele in creaturesNode.GetElementsByTagName("creaturename"))
            {
                var creatureName = ele?.InnerText?.Trim();
                if (!string.IsNullOrEmpty(creatureName))
                {
                    spawner.AddModernEntry(
                        creatureName: creatureName,
                        probability: 100,
                        maxCount: count,
                        dotimer: false
                    );
                }
            }
        }

        return spawner;
    }

    /// <summary>
    /// XmlSpawner <c>SkillTrigger</c> is <c>SkillName[+|-][,min[,max]]</c>; the modern grammar keeps the
    /// suffix and folds min/max into the value window. An absent or unparseable bound is dropped rather
    /// than rejected, so <c>"Mining,,90"</c> is min 0 / max 90 - the same reading XmlSpawner gave it.
    /// Returns null, after a warning, when the skill name is unknown or the window is inverted
    /// (<c>max &lt; min</c>); the caller then adds no definition at all.
    /// </summary>
    internal static string MapSkillTrigger(string xml, int range)
    {
        var parts = xml.Split(',');
        var name = parts[0].Trim();
        var suffix = "";
        if (name.EndsWith('+', StringComparison.Ordinal) || name.EndsWith('-', StringComparison.Ordinal))
        {
            suffix = name[^1..];
            name = name[..^1];
        }

        // TryParse accepts any numeric string ("99") as a SkillName, so the value has to be checked
        // against the enum as well.
        if (!name.Equals("Any", StringComparison.OrdinalIgnoreCase) &&
            (!Enum.TryParse<SkillName>(name, true, out var parsedSkill) || !Enum.IsDefined(parsedSkill)))
        {
            Logger.Warning("Skipping SkillTrigger with unknown skill name: {SkillName}", name);
            return null;
        }

        var min = parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedMin) && parsedMin > 0 ? parsedMin : 0;
        var max = parts.Length > 2 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedMax) && parsedMax > 0 ? parsedMax : -1;

        // An inverted window can never match, and SkillTrigger.Parse rejects it too; drop the whole
        // trigger down the same path as an unknown name rather than emitting a definition that dies later.
        if (max >= 0 && max < min)
        {
            Logger.Warning("Skipping SkillTrigger with inverted value window: {SkillTrigger}", xml);
            return null;
        }

        var window = max < 0 ? $"{min}" : $"{min}-{max}";
        return $"skill:{name}{suffix}:{range}:{window}:False:5";
    }

    private static int ParseInt(string value) => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static double ParseDouble(string value) =>
        double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static string GetText(XmlElement node, string defaultValue)
    {
        return node?.InnerText ?? defaultValue;
    }

    /// <summary>
    /// Builds the final trigger definition text from <paramref name="positional" />: the shared
    /// <c>mode:tick</c> token first, then <c>when:</c> last - <see cref="Triggers.TriggerTokens" />
    /// documents <c>when:</c> as consuming everything after it, so a token appended past it would be
    /// swallowed into the expression source and never parsed, leaving the trigger permanently inert. The
    /// single writer for every event trigger definition this importer emits, so the ordering cannot drift
    /// between call sites.
    /// </summary>
    /// <param name="positional">The trigger's positional argument list, with no tokens yet.</param>
    /// <param name="spawnOnTrigger">XmlSpawner's <c>SpawnOnTrigger</c>; false appends <c>mode:tick</c>.</param>
    /// <param name="when">The translated <c>when:</c> expression, or null for none.</param>
    private static string BuildEventDefinition(string positional, bool spawnOnTrigger, string when)
    {
        var definition = spawnOnTrigger ? positional : positional + ":mode:tick";
        return string.IsNullOrEmpty(when) ? definition : $"{definition}:when:{when}";
    }

    /// <summary>
    /// Joins the translated <c>PlayerPropertyName</c>, <c>ItemTriggerName</c> and <c>NoItemTriggerName</c> tests
    /// with <c>and</c>. A test that does not translate is left out of the expression and added to
    /// <paramref name="pieces" /> (ruling Q2); the trigger is still migrated without it. The joined expression is
    /// compiled as <see cref="ScriptKind.TriggerWhen" />: when it does not compile, the tests that made it up become
    /// one untranslated piece and the trigger is migrated with no <c>when:</c>.
    /// </summary>
    /// <returns>The <c>when:</c> expression, or null when no test translated or the expression does not compile.</returns>
    private static string BuildWhen(
        string playerPropertyName, string itemTriggerName, string noItemTriggerName, List<XmlUntranslated> pieces
    )
    {
        var terms = new List<string>();
        var originals = new List<string>();

        if (!string.IsNullOrEmpty(playerPropertyName))
        {
            var original = $"PlayerPropertyName={playerPropertyName}";
            if (XmlSpawnerPropertyExpression.TryTranslate(playerPropertyName, out var expression, out var reason))
            {
                terms.Add(expression);
                originals.Add(original);
            }
            else
            {
                pieces.Add(new XmlUntranslated(original, reason));
            }
        }

        AddCarriedTerm("ItemTriggerName", itemTriggerName, false, terms, originals, pieces);
        AddCarriedTerm("NoItemTriggerName", noItemTriggerName, true, terms, originals, pieces);

        if (terms.Count == 0)
        {
            return null;
        }

        var when = string.Join(" and ", terms);
        var compiled = ScriptCompiler.Compile(when, ScriptKind.TriggerWhen);
        if (compiled.IsValid)
        {
            return when;
        }

        pieces.Add(new XmlUntranslated(string.Join("; ", originals), $"does not compile: {compiled.Errors[0].Message}"));
        return null;
    }

    private static void AddCarriedTerm(
        string column, string test, bool notCarried, List<string> terms, List<string> originals,
        List<XmlUntranslated> pieces
    )
    {
        if (string.IsNullOrEmpty(test))
        {
            return;
        }

        if (XmlCarriedExpression.TryTranslate(test, notCarried, out var expression, out var reason))
        {
            terms.Add(expression);
            originals.Add($"{column}={test}");
        }
        else
        {
            pieces.Add(new XmlUntranslated($"{column}={test}", reason));
        }
    }

    /// <summary>
    /// Adds the time-of-day gate matching <paramref name="todMode" />: 0 (Realtime) is a wall-clock
    /// window, 1 (Gametime) is an in-game-hour window (dev-docs §2/§3). <paramref name="todStartMinutes" />
    /// and <paramref name="todEndMinutes" /> are <c>TotalMinutes</c>, as XmlSpawner wrote them.
    /// </summary>
    private static void AddTimeOfDayGate(ModernSpawner spawner, int todMode, double todStartMinutes, double todEndMinutes)
    {
        var startHour = (int)(todStartMinutes / 60) % 24;
        var startMinute = (int)(todStartMinutes % 60);
        var endHour = (int)(todEndMinutes / 60) % 24;
        var endMinute = (int)(todEndMinutes % 60);

        if (todMode == 1)
        {
            // GameTimeWindowTrigger only carries whole hours; the minute component is dropped.
            spawner.AddTriggerDefinition($"game_time_window:{startHour}:{endHour}:false:false");
        }
        else
        {
            spawner.AddTriggerDefinition(
                $"wall_time_window:{startHour}:{startMinute}:{endHour}:{endMinute}:{(int)AllowedDays.All}:{(int)AllowedMonths.All}:{TimeZoneInfo.Utc.Id}"
            );
        }

        spawner.TriggerActivated = true;
    }
}
