using System;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Gumps;
using Server.Network;
using Server.Text;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// Wizard-style gump for configuring ModernSpawner basic settings.
/// Provides a user-friendly interface for timing, range, and behavior options.
/// </summary>
public class SpawnerSettingsGump : DynamicGump
{
    private readonly ModernSpawner _spawner;

    // Layout constants
    private const int Width = 400;
    private const int Height = 540;
    private const int TabY = 35;
    private const int ContentY = TabY + 35;
    private const int LabelX = 20;
    private const int InputX = 150;
    private const int RowHeight = 25;

    // Text entry IDs
    private const int TextId_Name = 0;
    private const int TextId_MinDelayMins = 1;
    private const int TextId_MaxDelayMins = 2;
    private const int TextId_HomeRange = 3;
    private const int TextId_WalkingRange = 4;
    private const int TextId_Team = 6;
    private const int TextId_Notes = 7;
    internal const int TextId_BehaviorName = 8;
    internal const int TextId_BehaviorSettings = 9;
    internal const int TextId_SpawnRegion = 10;

    private const string BehaviorSettingsReadOnlyNote = "(over 239 characters - edit via import)";

    // Button IDs
    private const int ButtonId_Save = 1;
    private const int ButtonId_Cancel = 0;
    private const int ButtonId_ToggleRunning = 2;
    internal const int ButtonId_ToggleSpiralScan = 3;
    private const int ButtonId_ToggleReturnIdle = 4;
    private const int ButtonId_ToggleGroup = 5;
    private const int ButtonId_ToggleReturnDeactivate = 6;
    private const int ButtonId_Triggers = 7;
    private const int ButtonId_Scripts = 8;
    private const int ButtonId_Export = 9;

    public override bool Singleton => true;

    private readonly bool _openOnBehavior;
    private readonly string _pendingBehaviorName;
    private readonly string _pendingBehaviorSettings;
    private readonly string _pendingRegionName;
    private bool _canImportExport;

    // Whether the settings field was drawn as an entry; one over the client's limit is read-only.
    private bool _behaviorSettingsEditable;

    // A refused behaviour edit, carried into the re-sent gump so the typed text is not lost.
    private string _refusedBehaviorName;
    private string _refusedBehaviorSettings;
    private string _refusedRegionName;

    /// <param name="spawner">The spawner to edit.</param>
    /// <param name="openOnBehavior">Open on the Behavior tab, so a toggle there re-opens where it was pressed.</param>
    /// <param name="pendingBehaviorName">Text to show in the behaviour name field instead of the stored name.</param>
    /// <param name="pendingBehaviorSettings">Text to show in the settings field instead of the stored settings.</param>
    /// <param name="pendingRegionName">Text to show in the spawn region field instead of the stored name.</param>
    public SpawnerSettingsGump(
        ModernSpawner spawner,
        bool openOnBehavior = false,
        string pendingBehaviorName = null,
        string pendingBehaviorSettings = null,
        string pendingRegionName = null
    ) : base(50, 50)
    {
        _spawner = spawner;
        _openOnBehavior = openOnBehavior;
        _pendingBehaviorName = pendingBehaviorName;
        _pendingBehaviorSettings = pendingBehaviorSettings;
        _pendingRegionName = pendingRegionName;
    }

    /// <summary>
    /// Whether the export button shows. Sending the gump sets it from the viewer's access; a gump built without a
    /// viewer (a layout check) hides it unless this opts in.
    /// </summary>
    internal bool ShowImportExport
    {
        get => _canImportExport;
        init => _canImportExport = value;
    }

    public override void SendTo(NetState ns)
    {
        _canImportExport = ModernSpawnerAccess.CanImportExport(ns.Mobile);
        base.SendTo(ns);
    }

    protected override void BuildLayout(ref DynamicGumpBuilder builder)
    {
        builder.AddPage();

        // Background
        builder.AddBackground(0, 0, Width, Height, 5054);
        builder.AddAlphaRegion(0, 0, Width, Height);

        // Title
        builder.AddHtml(0, 10, Width, 20, "Spawner Settings", "#FFEA00", align: TextAlignment.Center);

        // --- Footer Buttons (page 0: shown on both tabs) ---
        builder.AddButton(Width - 160, Height - 35, 0xFB7, 0xFB9, ButtonId_Save);
        builder.AddLabel(Width - 125, Height - 32, 0x384, "Save");

        builder.AddButton(Width - 80, Height - 35, 0xFB1, 0xFB3, ButtonId_Cancel);
        builder.AddLabel(Width - 45, Height - 32, 0x384, "Cancel");

        // The client opens on page 1, so the tab to open on is emitted as page 1.
        var generalPage = _openOnBehavior ? 2 : 1;
        var behaviorPage = _openOnBehavior ? 1 : 2;

        if (_openOnBehavior)
        {
            builder.AddPage(behaviorPage);
            AddTabs(ref builder, generalPage, behaviorPage, false);
            BuildBehaviorTab(ref builder);

            builder.AddPage(generalPage);
            AddTabs(ref builder, generalPage, behaviorPage, true);
            BuildGeneralTab(ref builder);
        }
        else
        {
            builder.AddPage(generalPage);
            AddTabs(ref builder, generalPage, behaviorPage, true);
            BuildGeneralTab(ref builder);

            builder.AddPage(behaviorPage);
            AddTabs(ref builder, generalPage, behaviorPage, false);
            BuildBehaviorTab(ref builder);
        }
    }

    // Drawn on each page so the current tab's label is highlighted; switching tabs is client-side.
    private static void AddTabs(ref DynamicGumpBuilder builder, int generalPage, int behaviorPage, bool generalActive)
    {
        builder.AddButton(LabelX, TabY, 0xFA5, 0xFA7, 0, GumpButtonType.Page, generalPage);
        builder.AddLabel(LabelX + 35, TabY + 3, generalActive ? 0x35 : 0x384, "General");

        builder.AddButton(LabelX + 130, TabY, 0xFA5, 0xFA7, 0, GumpButtonType.Page, behaviorPage);
        builder.AddLabel(LabelX + 165, TabY + 3, generalActive ? 0x384 : 0x35, "Behavior & Actions");

        builder.AddImageTiled(LabelX, TabY + 26, Width - LabelX * 2, 2, 0xA40);
    }

    private void BuildGeneralTab(ref DynamicGumpBuilder builder)
    {
        var y = ContentY;

        // --- Basic Info Section ---
        builder.AddHtml(LabelX, y, 200, 20, "Basic Information", "#00BFFF");
        y += RowHeight;

        // Name
        builder.AddLabel(LabelX, y, 0x384, "Name:");
        builder.AddImageTiled(InputX, y - 2, 220, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 218, 20, 0xBBC);
        builder.AddTextEntry(InputX + 4, y - 1, 213, 20, 0, TextId_Name, _spawner.Name ?? "");
        y += RowHeight;

        // Running status with toggle button
        builder.AddLabel(LabelX, y, 0x384, "Status:");
        if (_spawner.Running)
        {
            builder.AddButton(InputX, y - 3, 0x2A4E, 0x2A3A, ButtonId_ToggleRunning);
            builder.AddLabel(InputX + 35, y, 0x55, "Running");
        }
        else
        {
            builder.AddButton(InputX, y - 3, 0x2A62, 0x2A3A, ButtonId_ToggleRunning);
            builder.AddLabel(InputX + 35, y, 0x20, "Stopped");
        }
        y += RowHeight + 5;

        // --- Timing Section ---
        builder.AddHtml(LabelX, y, 200, 20, "Spawn Timing", "#00BFFF");
        y += RowHeight;

        // Min Delay
        builder.AddLabel(LabelX, y, 0x384, "Min Delay (mins):");
        builder.AddImageTiled(InputX, y - 2, 80, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 78, 20, 0xBBC);
        builder.AddTextEntry(InputX + 4, y - 1, 73, 20, 0, TextId_MinDelayMins, _spawner.MinDelay.TotalMinutes.ToString("0.##"));
        y += RowHeight;

        // Max Delay
        builder.AddLabel(LabelX, y, 0x384, "Max Delay (mins):");
        builder.AddImageTiled(InputX, y - 2, 80, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 78, 20, 0xBBC);
        builder.AddTextEntry(InputX + 4, y - 1, 73, 20, 0, TextId_MaxDelayMins, _spawner.MaxDelay.TotalMinutes.ToString("0.##"));
        y += RowHeight;

        // Group Spawn toggle
        builder.AddLabel(LabelX, y, 0x384, "Group Spawn:");
        builder.AddButton(InputX, y - 3, _spawner.Group ? 0xD3 : 0xD2, _spawner.Group ? 0xD2 : 0xD3, ButtonId_ToggleGroup);
        builder.AddLabel(InputX + 25, y, 0x384, _spawner.Group ? "All at once" : "One at a time");
        y += RowHeight + 5;

        // --- Range Section ---
        builder.AddHtml(LabelX, y, 200, 20, "Spawn Range", "#00BFFF");
        y += RowHeight;

        // Home Range
        builder.AddLabel(LabelX, y, 0x384, "Home Range:");
        builder.AddImageTiled(InputX, y - 2, 60, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 58, 20, 0xBBC);
        builder.AddTextEntry(InputX + 4, y - 1, 53, 20, 0, TextId_HomeRange, $"{_spawner.HomeRange}");
        builder.AddLabel(InputX + 70, y, 0x384, "tiles");
        y += RowHeight;

        // Walking Range
        builder.AddLabel(LabelX, y, 0x384, "Walking Range:");
        builder.AddImageTiled(InputX, y - 2, 60, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 58, 20, 0xBBC);
        builder.AddTextEntry(
            InputX + 4,
            y - 1,
            53,
            20,
            0,
            TextId_WalkingRange,
            $"{(_spawner.WalkingRange < 0 ? -1 : _spawner.WalkingRange)}"
        );
        builder.AddLabel(InputX + 70, y, 0x384, "(-1 = same as home)");
        y += RowHeight;

        // Spawn region: replaces the home range as the area random spawns land in
        builder.AddLabel(LabelX, y, 0x384, "Spawn Region:");
        builder.AddImageTiled(InputX, y - 2, 220, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 218, 20, 0xBBC);
        builder.AddTextEntryLimited(
            InputX + 4, y - 1, 213, 20, 0, TextId_SpawnRegion, _pendingRegionName ?? _spawner.SpawnRegionName ?? "", 64
        );
        y += RowHeight;

        if (_spawner.SpawnRegion != null)
        {
            builder.AddHtml(LabelX, y, Width - LabelX * 2, 20, "Spawns land in the region; home range sets wander range.", "#A0A0A0");
        }
        else if (_spawner.SpawnRegionName != null)
        {
            builder.AddHtml(LabelX, y, Width - LabelX * 2, 20, "Region not found on this map: spawning in the home range.", "#FF4040");
        }
    }

    private void BuildBehaviorTab(ref DynamicGumpBuilder builder)
    {
        var y = ContentY;

        // --- Behavior Section ---
        builder.AddHtml(LabelX, y, 200, 20, "Behavior Options", "#00BFFF");
        y += RowHeight;

        // Spiral scan: ModernUO's base positioning scans outward for spawn spots and caches them (Automatic and Enabled modes)
        builder.AddButton(LabelX, y - 3, _spawner.UseSpiralScan ? 0xD3 : 0xD2,
            _spawner.UseSpiralScan ? 0xD2 : 0xD3, ButtonId_ToggleSpiralScan);
        builder.AddLabel(LabelX + 25, y, 0x384, "Spiral scan for spawn spots");
        y += RowHeight;

        // Return to Spawn on Idle toggle
        builder.AddButton(LabelX, y - 3, _spawner.ReturnToSpawnOnIdle ? 0xD3 : 0xD2,
            _spawner.ReturnToSpawnOnIdle ? 0xD2 : 0xD3, ButtonId_ToggleReturnIdle);
        builder.AddLabel(LabelX + 25, y, 0x384, "Return to spawn point when idle");
        y += RowHeight;

        // Return on Deactivate toggle
        builder.AddButton(LabelX, y - 3, _spawner.ReturnOnDeactivate ? 0xD3 : 0xD2,
            _spawner.ReturnOnDeactivate ? 0xD2 : 0xD3, ButtonId_ToggleReturnDeactivate);
        builder.AddLabel(LabelX + 25, y, 0x384, "Return spawns when deactivated");
        y += RowHeight + 5;

        // --- Team Section ---
        builder.AddHtml(LabelX, y, 200, 20, "Team Assignment", "#00BFFF");
        y += RowHeight;

        builder.AddLabel(LabelX, y, 0x384, "Team ID:");
        builder.AddImageTiled(InputX, y - 2, 60, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 58, 20, 0xBBC);
        builder.AddTextEntry(InputX + 4, y - 1, 53, 20, 0, TextId_Team, $"{_spawner.Team}");
        y += RowHeight + 5;

        y = BuildBehaviorSection(ref builder, y);

        // --- Notes Section ---
        builder.AddHtml(LabelX, y, 200, 20, "Notes", "#00BFFF");
        y += RowHeight;

        builder.AddImageTiled(LabelX, y - 2, Width - 40, 50, 0xA40);
        builder.AddImageTiled(LabelX + 1, y - 1, Width - 42, 48, 0xBBC);
        builder.AddTextEntry(LabelX + 4, y - 1, Width - 48, 46, 0, TextId_Notes, _spawner.Notes ?? "");
        y += 55;

        // --- Quick Actions ---
        builder.AddHtml(LabelX, y, 200, 20, "Quick Actions", "#00BFFF");
        y += RowHeight;

        // Configure Triggers button
        builder.AddButton(LabelX, y, 0xFA5, 0xFA7, ButtonId_Triggers);
        builder.AddLabel(LabelX + 35, y + 3, 0x384, "Configure Triggers...");

        // Configure Scripts button
        builder.AddButton(InputX + 70, y, 0xFA5, 0xFA7, ButtonId_Scripts);
        builder.AddLabel(InputX + 105, y + 3, 0x384, "Configure Scripts...");
        y += RowHeight;

        // Export button: hidden from staff below modernSpawner.access.importExport
        if (_canImportExport)
        {
            builder.AddButton(LabelX, y, 0xFA5, 0xFA7, ButtonId_Export);
            builder.AddLabel(LabelX + 35, y + 3, 0x384, "Export to File...");
        }
    }

    /// <summary>
    /// The attached behaviour: its name, the registered summary (or why there is none), and its settings. Settings
    /// longer than a client text entry holds can only arrive by import; they show read-only so a save cannot cut
    /// them.
    /// </summary>
    private int BuildBehaviorSection(ref DynamicGumpBuilder builder, int y)
    {
        builder.AddHtml(LabelX, y, 200, 20, "Behaviour", "#00BFFF");
        y += RowHeight;

        var name = _pendingBehaviorName ?? _spawner.BehaviorName ?? "";
        var settings = _pendingBehaviorSettings ?? _spawner.BehaviorSettings ?? "";
        _behaviorSettingsEditable = settings.Length <= ScriptGumpSave.MaxFieldLength;

        builder.AddLabel(LabelX, y, 0x384, "Behaviour name:");
        builder.AddImageTiled(InputX, y - 2, 160, 22, 0xA40);
        builder.AddImageTiled(InputX + 1, y - 1, 158, 20, 0xBBC);
        builder.AddTextEntryLimited(InputX + 4, y - 1, 153, 20, 0, TextId_BehaviorName, name, 64);
        y += RowHeight;

        if (_spawner.Behavior != null && SpawnerBehaviors.TryGet(_spawner.BehaviorName, out var info))
        {
            builder.AddHtml(LabelX, y, Width - LabelX * 2, 20, info.Summary.FixHtml(), "#A0A0A0");
        }
        else if (_spawner.BehaviorName != null && SpawnerBehaviors.TryGet(_spawner.BehaviorName, out _))
        {
            builder.AddHtml(
                LabelX, y, Width - LabelX * 2, 20, "(not attached: settings refused, see log)", "#FF4040"
            );
        }
        else if (_spawner.BehaviorName != null)
        {
            builder.AddHtml(LabelX, y, Width - LabelX * 2, 20, "(missing)", "#FF4040");
        }
        else
        {
            builder.AddHtml(LabelX, y, Width - LabelX * 2, 20, "(none)", "#A0A0A0");
        }

        y += RowHeight;

        builder.AddLabel(LabelX, y, 0x384, "Settings:");
        builder.AddImageTiled(InputX - 60, y - 2, Width - InputX + 40, 22, 0xA40);
        builder.AddImageTiled(InputX - 59, y - 1, Width - InputX + 38, 20, 0xBBC);
        if (_behaviorSettingsEditable)
        {
            builder.AddTextEntryLimited(
                InputX - 56, y - 1, Width - InputX + 33, 20, 0, TextId_BehaviorSettings, settings,
                ScriptGumpSave.MaxFieldLength
            );
        }
        else
        {
            builder.AddHtml(
                InputX - 56, y, Width - InputX + 33, 20, $"{settings[..24].FixHtml()}... {BehaviorSettingsReadOnlyNote}",
                "#A0A0A0"
            );
        }

        return y + RowHeight + 5;
    }

    /// <summary>
    /// Applies the behaviour fields when the editor changed either one. A refused change is reported and kept for the
    /// re-sent gump.
    /// </summary>
    /// <returns>False when the change was refused.</returns>
    private bool SaveBehavior(Mobile from, RelayInfo info)
    {
        var name = info.GetTextEntry(TextId_BehaviorName)?.Trim();

        // Judged against what is stored, not what was drawn: re-saving refused text tries it again, and typing the
        // stored values back changes nothing. A read-only settings field keeps the stored settings.
        var storedName = _spawner.BehaviorName?.Trim() ?? "";
        var storedSettings = _spawner.BehaviorSettings?.Trim() ?? "";
        var settings = _behaviorSettingsEditable ? info.GetTextEntry(TextId_BehaviorSettings)?.Trim() : storedSettings;

        if (name == null || settings == null
            || string.Equals(name, storedName, StringComparison.OrdinalIgnoreCase) && settings == storedSettings)
        {
            return true;
        }

        if (_spawner.TrySetBehavior(name, settings, from, out var error))
        {
            return true;
        }

        from.SendMessage(0x22, $"Behaviour not changed: {error}");
        _refusedBehaviorName = name;
        _refusedBehaviorSettings = settings;
        return false;
    }

    public override void OnResponse(NetState state, in RelayInfo info)
    {
        if (!ModernSpawnerAccess.CanOpen(state.Mobile))
        {
            return;
        }

        if (_spawner.Deleted)
        {
            return;
        }

        var from = state.Mobile;
        var openOnBehavior = false;

        switch (info.ButtonID)
        {
            case ButtonId_Cancel:
                return;

            case ButtonId_Save:
                if (SaveSettings(from, info))
                {
                    from.SendMessage("Spawner settings saved.");
                    return;
                }

                break;

            // A toggle applies at once and re-sends the gump; the text fields are applied with it,
            // otherwise the re-sent gump would show their old values and discard what was typed.
            case ButtonId_ToggleRunning:
                SaveSettings(from, info);
                _spawner.Running = !_spawner.Running;
                break;

            case ButtonId_ToggleSpiralScan:
                SaveSettings(from, info);
                _spawner.UseSpiralScan = !_spawner.UseSpiralScan;
                openOnBehavior = true;
                break;

            case ButtonId_ToggleReturnIdle:
                SaveSettings(from, info);
                _spawner.ReturnToSpawnOnIdle = !_spawner.ReturnToSpawnOnIdle;
                openOnBehavior = true;
                break;

            case ButtonId_ToggleGroup:
                SaveSettings(from, info);
                _spawner.Group = !_spawner.Group;
                break;

            case ButtonId_ToggleReturnDeactivate:
                SaveSettings(from, info);
                _spawner.ReturnOnDeactivate = !_spawner.ReturnOnDeactivate;
                openOnBehavior = true;
                break;

            case ButtonId_Triggers:
                SaveSettings(from, info);
                from.SendGump(new TriggerConfigGump(_spawner));
                return;

            case ButtonId_Scripts:
                SaveSettings(from, info);
                from.SendGump(new ScriptsConfigGump(_spawner));
                return;

            case ButtonId_Export:
                if (!ModernSpawnerAccess.CanImportExport(from))
                {
                    from.SendMessage(0x22, "You do not have access to export spawners.");
                    break;
                }

                SaveSettings(from, info);
                from.SendGump(new SpawnerExportGump(_spawner));
                return;
        }

        // Re-send the gump to show updated toggle states, and a refused behaviour edit where it was typed.
        var refused = _refusedBehaviorName != null;
        from.SendGump(
            new SpawnerSettingsGump(
                _spawner,
                openOnBehavior || refused,
                _refusedBehaviorName,
                _refusedBehaviorSettings,
                _refusedRegionName
            )
        );
    }

    /// <returns>False when the behaviour edit was refused; every other field is still applied.</returns>
    private bool SaveSettings(Mobile from, RelayInfo info)
    {
        // Name
        var nameEntry = info.GetTextEntry(TextId_Name);
        if (nameEntry != null)
        {
            var name = nameEntry.Trim();
            _spawner.Name = string.IsNullOrEmpty(name) ? null : name;
        }

        // Min Delay
        var minDelayEntry = info.GetTextEntry(TextId_MinDelayMins);
        if (minDelayEntry != null && double.TryParse(minDelayEntry.Trim(), out var minMins))
        {
            _spawner.MinDelay = TimeSpan.FromMinutes(Math.Max(0, minMins));
        }

        // Max Delay
        var maxDelayEntry = info.GetTextEntry(TextId_MaxDelayMins);
        if (maxDelayEntry != null && double.TryParse(maxDelayEntry.Trim(), out var maxMins))
        {
            _spawner.MaxDelay = TimeSpan.FromMinutes(Math.Max(0, maxMins));
        }

        // Home Range
        var homeRangeEntry = info.GetTextEntry(TextId_HomeRange);
        if (homeRangeEntry != null && int.TryParse(homeRangeEntry.Trim(), out var homeRange))
        {
            _spawner.HomeRange = Math.Max(0, homeRange);
        }

        // Walking Range
        var walkRangeEntry = info.GetTextEntry(TextId_WalkingRange);
        if (walkRangeEntry != null && int.TryParse(walkRangeEntry.Trim(), out var walkRange))
        {
            _spawner.WalkingRange = walkRange;
        }

        // Team
        var teamEntry = info.GetTextEntry(TextId_Team);
        if (teamEntry != null && int.TryParse(teamEntry.Trim(), out var team))
        {
            _spawner.Team = team;
        }

        // Notes
        var notesEntry = info.GetTextEntry(TextId_Notes);
        if (notesEntry != null)
        {
            var notes = notesEntry.Trim();
            _spawner.Notes = string.IsNullOrEmpty(notes) ? null : notes;
        }

        var regionSaved = SaveRegion(from, info);
        return SaveBehavior(from, info) && regionSaved;
    }

    /// <summary>
    /// Applies the spawn region field. Blank clears it; a name equal to the stored one is left alone, so a name imported
    /// for a region this shard lacks survives an unrelated save; any other name must resolve on the spawner's map.
    /// </summary>
    /// <returns>False when the name was refused.</returns>
    private bool SaveRegion(Mobile from, RelayInfo info)
    {
        var text = info.GetTextEntry(TextId_SpawnRegion)?.Trim();
        if (text == null || string.Equals(text, _spawner.SpawnRegionName ?? "", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (text.Length == 0)
        {
            _spawner.SpawnRegionName = null;
            return true;
        }

        if (!ModernSpawner.TryResolveRegion(text, _spawner.Map, out _, out var error))
        {
            from.SendMessage(0x22, $"Spawn region not saved: {error}");
            _refusedRegionName = text;
            return false;
        }

        _spawner.SpawnRegionName = text;
        return true;
    }
}
