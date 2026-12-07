using System;
using Server.Engines.Spawners;
using Server.Gumps;
using Server.Network;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// Wizard-style gump for configuring individual spawn entries with property builder.
/// Provides a user-friendly interface for entry type, properties, and scripts.
/// </summary>
public class SpawnerEntryWizardGump : DynamicGump
{
    private const int ScriptCount = 3;

    private readonly ModernSpawner _spawner;
    private readonly ModernSpawnerEntry _entry;

    // Per script (indexed by EntryScriptHook): text to show instead of the stored source, or null for the stored one.
    private readonly string[] _pending;

    // The page the client opens on: 1 (basic) or 2 (scripts).
    private readonly int _firstPage;

    // Layout constants
    private const int Width = 480;
    private const int Height = 600;

    // Text entry IDs
    private const int TextId_TypeName = 0;
    private const int TextId_MaxCount = 1;
    private const int TextId_Probability = 2;
    private const int TextId_Properties = 3;
    private const int TextId_Parameters = 4;
    private const int TextId_PositioningRule = 7;
    private const int TextId_SpawnGroup = 8;
    private const int TextId_MinDelayMins = 9;
    private const int TextId_MaxDelayMins = 10;

    // Script fields: six lines each, starting here.
    internal const int ConditionFirstTextId = 20;
    internal const int OnSpawnFirstTextId = 30;
    internal const int OnDespawnFirstTextId = 40;

    // Button IDs
    private const int ButtonId_Cancel = 0;
    private const int ButtonId_Save = 1;
    private const int ButtonId_Delete = 2;
    private const int ButtonId_PropertyBuilder = 3;
    private const int ButtonId_ConditionBuilder = 4;
    private const int ButtonId_HelpType = 10;
    private const int ButtonId_HelpProps = 11;
    private const int ButtonId_HelpParams = 12;
    private const int ButtonId_HelpOnSpawn = 13;
    private const int ButtonId_HelpPosRule = 14;
    private const int ButtonId_HelpCondition = 15;
    private const int ButtonId_HelpOnDespawn = 16;

    // Help example; compiles as an entry condition.
    internal const string ConditionExample = "playersNearby(30) < 5";

    public override bool Singleton => true;

    public SpawnerEntryWizardGump(ModernSpawner spawner, ModernSpawnerEntry entry) : this(spawner, entry, null, 1)
    {
    }

    /// <param name="spawner">The spawner the entry belongs to.</param>
    /// <param name="entry">The entry to edit.</param>
    /// <param name="pending">
    /// Per script, indexed by <see cref="EntryScriptHook" />: text to show in place of the stored source (a refused
    /// save, or fields typed before a help button), or null for the stored source.
    /// </param>
    /// <param name="firstPage">The page to open on: 1 (basic) or 2 (scripts).</param>
    internal SpawnerEntryWizardGump(ModernSpawner spawner, ModernSpawnerEntry entry, string[] pending, int firstPage)
        : base(50, 50)
    {
        _spawner = spawner;
        _entry = entry;
        _pending = pending;
        _firstPage = firstPage == 2 ? 2 : 1;
    }

    // The client opens on gump page 1, so the page to open on is emitted as page 1 and the other as page 2.
    private int GumpPage(int page) => page == _firstPage ? 1 : 2;

    protected override void BuildLayout(ref DynamicGumpBuilder builder)
    {
        builder.AddPage();

        // Background
        builder.AddBackground(0, 0, Width, Height, 5054);
        builder.AddAlphaRegion(0, 0, Width, Height);

        // Title
        builder.AddHtml(0, 10, Width, 20, "Spawn Entry Configuration", "#FFEA00", align: TextAlignment.Center);

        // --- Footer Buttons ---
        builder.AddButton(20, Height - 35, 0xFA2, 0xFA4, ButtonId_Delete);
        builder.AddLabel(55, Height - 32, 0x20, "Delete Entry");

        builder.AddButton(Width - 160, Height - 35, 0xFB7, 0xFB9, ButtonId_Save);
        builder.AddLabel(Width - 125, Height - 32, 0x384, "Save");

        builder.AddButton(Width - 80, Height - 35, 0xFB1, 0xFB3, ButtonId_Cancel);
        builder.AddLabel(Width - 45, Height - 32, 0x384, "Cancel");

        // The client returns both pages' fields together.
        if (_firstPage == 1)
        {
            AddBasicPage(ref builder);
            AddScriptsPage(ref builder);
        }
        else
        {
            AddScriptsPage(ref builder);
            AddBasicPage(ref builder);
        }
    }

    /// <summary>Page 1: what spawns and where.</summary>
    private void AddBasicPage(ref DynamicGumpBuilder builder)
    {
        builder.AddPage(GumpPage(1));
        var y = 40;

        // --- Basic Info Section ---
        builder.AddHtml(20, y, 200, 20, "Basic Information", "#00BFFF");
        y += 25;

        // Type Name
        builder.AddLabel(20, y, 0x384, "Type:");
        builder.AddImageTiled(80, y - 2, 280, 22, 0xA40);
        builder.AddImageTiled(81, y - 1, 278, 20, 0xBBC);
        builder.AddTextEntry(84, y - 1, 273, 20,
            (_entry.Valid & EntryFlags.InvalidType) != 0 ? 33 : 0,
            TextId_TypeName, _entry.SpawnedName ?? "");
        builder.AddButton(370, y - 2, 0x15E1, 0x15E5, ButtonId_HelpType);
        builder.AddLabel(388, y, 0x384, "?");
        y += 28;

        // Max Count and Probability
        builder.AddLabel(20, y, 0x384, "Max Count:");
        builder.AddImageTiled(90, y - 2, 50, 22, 0xA40);
        builder.AddImageTiled(91, y - 1, 48, 20, 0xBBC);
        builder.AddTextEntry(94, y - 1, 43, 20, 0, TextId_MaxCount, $"{_entry.SpawnedMaxCount}");

        builder.AddLabel(160, y, 0x384, "Probability:");
        builder.AddImageTiled(240, y - 2, 50, 22, 0xA40);
        builder.AddImageTiled(241, y - 1, 48, 20, 0xBBC);
        builder.AddTextEntry(244, y - 1, 43, 20, 0, TextId_Probability, $"{_entry.SpawnedProbability}");
        builder.AddLabel(295, y, 0x384, "%");
        y += 35;

        // --- Timing Section ---
        builder.AddHtml(20, y, Width - 40, 20, "Entry-Specific Timing (blank = use the spawner's)", "#00BFFF");
        y += 25;

        // Min/Max Delay
        builder.AddLabel(20, y, 0x384, "Min Delay (mins):");
        builder.AddImageTiled(130, y - 2, 60, 22, 0xA40);
        builder.AddImageTiled(131, y - 1, 58, 20, 0xBBC);
        var minDelay = _entry.MinDelay == TimeSpan.Zero ? "" : _entry.MinDelay.TotalMinutes.ToString("0.##");
        builder.AddTextEntry(134, y - 1, 53, 20, 0, TextId_MinDelayMins, minDelay);

        builder.AddLabel(210, y, 0x384, "Max Delay:");
        builder.AddImageTiled(290, y - 2, 60, 22, 0xA40);
        builder.AddImageTiled(291, y - 1, 58, 20, 0xBBC);
        var maxDelay = _entry.MaxDelay == TimeSpan.Zero ? "" : _entry.MaxDelay.TotalMinutes.ToString("0.##");
        builder.AddTextEntry(294, y - 1, 53, 20, 0, TextId_MaxDelayMins, maxDelay);
        y += 35;

        // --- Properties Section ---
        builder.AddHtml(20, y, 200, 20, "Properties", "#00BFFF");
        builder.AddButton(Width - 180, y - 2, 0xFA5, 0xFA7, ButtonId_PropertyBuilder);
        builder.AddLabel(Width - 145, y, 0x55, "Property Builder...");
        y += 25;

        // Properties field
        builder.AddLabel(20, y, 0x384, "Props:");
        builder.AddButton(65, y - 2, 0x15E1, 0x15E5, ButtonId_HelpProps);
        builder.AddLabel(82, y, 0x384, "?");
        builder.AddImageTiled(100, y - 2, Width - 120, 22, 0xA40);
        builder.AddImageTiled(101, y - 1, Width - 122, 20, 0xBBC);
        builder.AddTextEntry(104, y - 1, Width - 128, 20,
            (_entry.Valid & EntryFlags.InvalidProps) != 0 ? 33 : 0,
            TextId_Properties, _entry.Properties ?? "");
        y += 28;

        // Parameters field
        builder.AddLabel(20, y, 0x384, "Params:");
        builder.AddButton(75, y - 2, 0x15E1, 0x15E5, ButtonId_HelpParams);
        builder.AddLabel(92, y, 0x384, "?");
        builder.AddImageTiled(115, y - 2, Width - 135, 22, 0xA40);
        builder.AddImageTiled(116, y - 1, Width - 137, 20, 0xBBC);
        builder.AddTextEntry(119, y - 1, Width - 143, 20,
            (_entry.Valid & EntryFlags.InvalidParams) != 0 ? 33 : 0,
            TextId_Parameters, _entry.Parameters ?? "");
        y += 35;

        // --- Positioning Section ---
        builder.AddHtml(20, y, 200, 20, "Positioning", "#00BFFF");
        y += 25;

        // Positioning Rule
        builder.AddLabel(20, y, 0x384, "Rule:");
        builder.AddButton(55, y - 2, 0x15E1, 0x15E5, ButtonId_HelpPosRule);
        builder.AddLabel(72, y, 0x384, "?");
        builder.AddImageTiled(95, y - 2, 200, 22, 0xA40);
        builder.AddImageTiled(96, y - 1, 198, 20, 0xBBC);
        builder.AddTextEntry(99, y - 1, 193, 20, 0, TextId_PositioningRule, _entry.PositioningRule ?? "");

        // Spawn Group
        builder.AddLabel(310, y, 0x384, "Group:");
        builder.AddImageTiled(360, y - 2, 100, 22, 0xA40);
        builder.AddImageTiled(361, y - 1, 98, 20, 0xBBC);
        builder.AddTextEntry(364, y - 1, 93, 20, 0, TextId_SpawnGroup, _entry.SpawnGroup ?? "");

        builder.AddLabel(170, Height - 32, 0x384, "Scripts");
        builder.AddButton(225, Height - 34, 0x15E1, 0x15E5, 0, GumpButtonType.Page, GumpPage(2));
    }

    /// <summary>Page 2: the entry's scripts.</summary>
    private void AddScriptsPage(ref DynamicGumpBuilder builder)
    {
        builder.AddPage(GumpPage(2));
        var y = 40;
        builder.AddHtml(20, y, 200, 20, "Scripts", "#00BFFF");
        builder.AddButton(Width - 180, y - 2, 0xFA5, 0xFA7, ButtonId_ConditionBuilder);
        builder.AddLabel(Width - 145, y, 0x55, "Condition Builder...");
        y += 25;

        y = AddScript(ref builder, y, "Condition (spawns only while true):", ButtonId_HelpCondition, ConditionFirstTextId, EntryScriptHook.Condition);
        y = AddScript(ref builder, y, "OnSpawn (runs on each spawned entity):", ButtonId_HelpOnSpawn, OnSpawnFirstTextId, EntryScriptHook.Spawn);
        AddScript(ref builder, y, "OnDespawn (runs when a spawned creature dies):", ButtonId_HelpOnDespawn, OnDespawnFirstTextId, EntryScriptHook.Death);

        builder.AddButton(170, Height - 34, 0x15E3, 0x15E7, 0, GumpButtonType.Page, GumpPage(1));
        builder.AddLabel(190, Height - 32, 0x384, "Basic");
    }

    /// <summary>Adds one script's label, help button and six-line field. Returns the y for the next one.</summary>
    private int AddScript(ref DynamicGumpBuilder builder, int y, string label, int helpButton, int firstTextId, EntryScriptHook hook)
    {
        builder.AddLabel(20, y, 0x384, label);
        builder.AddButton(Width - 50, y - 2, 0x15E1, 0x15E5, helpButton);
        builder.AddLabel(Width - 33, y, 0x384, "?");
        y += 20;

        y = ScriptGumpSave.AddScriptField(
            ref builder, 20, y, Width - 40, firstTextId, _pending?[(int)hook] ?? _entry.GetScriptSource(hook),
            ModernSpawnerEntry.KindOf(hook), _spawner.ScriptBehaviorName
        );
        return y + 6;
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
        var page = 1;

        switch (info.ButtonID)
        {
            case ButtonId_Cancel:
                from.SendGump(new ModernSpawnerGump(_spawner));
                return;

            case ButtonId_Save:
                {
                    var refused = new string[ScriptCount];
                    if (!SaveEntry(info, from, refused, null))
                    {
                        // Refused: the error is reported; show the typed text again, on the Scripts page.
                        from.SendGump(new SpawnerEntryWizardGump(_spawner, _entry, refused, 2));
                        return;
                    }

                    from.SendMessage("Entry saved.");
                    from.SendGump(new ModernSpawnerGump(_spawner, _entry));
                    return;
                }

            case ButtonId_Delete:
                _spawner.RemoveEntry(_entry);
                from.SendMessage("Entry deleted.");
                from.SendGump(new ModernSpawnerGump(_spawner));
                return;

            case ButtonId_PropertyBuilder:
                SaveEntry(info, from);
                from.SendGump(new PropertyBuilderGump(_spawner, _entry));
                return;

            case ButtonId_ConditionBuilder:
                SaveEntry(info, from);
                from.SendGump(new ConditionBuilderGump(_spawner, _entry, ConditionBuilderTarget.Entry));
                return;

            case ButtonId_HelpType:
                from.SendMessage("Type: The type name of the creature/item to spawn. Examples: Orc, Dragon, Gold");
                break;

            case ButtonId_HelpProps:
                from.SendMessage("Props: Name Value pairs, quoted when the value has spaces. Example: Hue 0x8000 Name \"an orc\". Random ranges go in OnSpawn: target.Str = random(80, 120)");
                break;

            case ButtonId_HelpParams:
                from.SendMessage("Params: Constructor parameters. Format: param1/param2. Example: 100/500 for Gold(100, 500)");
                break;

            case ButtonId_HelpOnSpawn:
                from.SendMessage("OnSpawn: Script executed when this entity spawns. Use 'target' to reference the spawned entity.");
                page = 2;
                break;

            case ButtonId_HelpCondition:
                from.SendMessage(
                    $"Condition: An expression checked before each spawn of this entry; it spawns only while true. Example: {ConditionExample}"
                );
                page = 2;
                break;

            case ButtonId_HelpOnDespawn:
                from.SendMessage("OnDespawn: Script executed when a spawned creature dies. Use 'target' to reference the creature.");
                page = 2;
                break;

            case ButtonId_HelpPosRule:
                from.SendMessage("Positioning Rule: Special positioning. Examples: nearwater, avoidplayers, atspawner");
                break;
        }

        // Keep the typed scripts, unsaved, and stay on the page the button was on.
        from.SendGump(new SpawnerEntryWizardGump(_spawner, _entry, ReadScripts(info), page));
    }

    /// <summary>Each script field as it came back, indexed by <see cref="EntryScriptHook" />; null where it did not.</summary>
    private static string[] ReadScripts(in RelayInfo info)
    {
        var scripts = new string[ScriptCount];
        scripts[(int)EntryScriptHook.Condition] = ScriptGumpSave.ReadField(info, ConditionFirstTextId);
        scripts[(int)EntryScriptHook.Spawn] = ScriptGumpSave.ReadField(info, OnSpawnFirstTextId);
        scripts[(int)EntryScriptHook.Death] = ScriptGumpSave.ReadField(info, OnDespawnFirstTextId);
        return scripts;
    }

    /// <summary>Saves the fields; false when a script was refused (its error was reported).</summary>
    internal bool SaveEntry(RelayInfo info, Mobile from, Action<string> report = null) => SaveEntry(info, from, null, report);

    /// <param name="info">The response.</param>
    /// <param name="from">The editor.</param>
    /// <param name="refused">When given, receives the text of each refused script, indexed by <see cref="EntryScriptHook" />.</param>
    /// <param name="report">Receives the errors instead of <paramref name="from" /> when set.</param>
    private bool SaveEntry(RelayInfo info, Mobile from, string[] refused, Action<string> report)
    {
        var saved = true;

        // Type Name
        var typeEntry = info.GetTextEntry(TextId_TypeName);
        if (typeEntry != null)
        {
            _entry.SpawnedName = typeEntry.Trim();
        }

        // Max Count
        var maxCountEntry = info.GetTextEntry(TextId_MaxCount);
        if (maxCountEntry != null && int.TryParse(maxCountEntry.Trim(), out var maxCount))
        {
            _entry.SpawnedMaxCount = Math.Max(1, maxCount);
        }

        // Probability
        var probEntry = info.GetTextEntry(TextId_Probability);
        if (probEntry != null && int.TryParse(probEntry.Trim(), out var prob))
        {
            _entry.SpawnedProbability = Math.Clamp(prob, 0, 100);
        }

        // Properties
        var propsEntry = info.GetTextEntry(TextId_Properties);
        if (propsEntry != null)
        {
            var props = propsEntry.Trim();
            _entry.Properties = string.IsNullOrEmpty(props) ? null : props;
        }

        // Parameters
        var paramsEntry = info.GetTextEntry(TextId_Parameters);
        if (paramsEntry != null)
        {
            var parms = paramsEntry.Trim();
            _entry.Parameters = string.IsNullOrEmpty(parms) ? null : parms;
        }

        // Scripts: saved through the checked setter; a refused one keeps the old source and is reported.
        saved &= SaveScript(info, from, EntryScriptHook.Condition, "Condition", ConditionFirstTextId, refused, report);
        saved &= SaveScript(info, from, EntryScriptHook.Spawn, "OnSpawn", OnSpawnFirstTextId, refused, report);
        saved &= SaveScript(info, from, EntryScriptHook.Death, "OnDespawn", OnDespawnFirstTextId, refused, report);

        // Positioning Rule
        var posRuleEntry = info.GetTextEntry(TextId_PositioningRule);
        if (posRuleEntry != null)
        {
            var rule = posRuleEntry.Trim();
            _entry.PositioningRule = string.IsNullOrEmpty(rule) ? null : rule;
        }

        // Spawn Group
        var groupEntry = info.GetTextEntry(TextId_SpawnGroup);
        if (groupEntry != null)
        {
            var group = groupEntry.Trim();
            _entry.SpawnGroup = string.IsNullOrEmpty(group) ? null : group;
        }

        // Min Delay
        var minDelayEntry = info.GetTextEntry(TextId_MinDelayMins);
        if (minDelayEntry != null)
        {
            var minDelayText = minDelayEntry.Trim();
            if (string.IsNullOrEmpty(minDelayText))
            {
                _entry.MinDelay = TimeSpan.Zero;
            }
            else if (double.TryParse(minDelayText, out var minMins))
            {
                _entry.MinDelay = TimeSpan.FromMinutes(Math.Max(0, minMins));
            }
        }

        // Max Delay
        var maxDelayEntry = info.GetTextEntry(TextId_MaxDelayMins);
        if (maxDelayEntry != null)
        {
            var maxDelayText = maxDelayEntry.Trim();
            if (string.IsNullOrEmpty(maxDelayText))
            {
                _entry.MaxDelay = TimeSpan.Zero;
            }
            else if (double.TryParse(maxDelayText, out var maxMins))
            {
                _entry.MaxDelay = TimeSpan.FromMinutes(Math.Max(0, maxMins));
            }
        }

        return saved;
    }

    private bool SaveScript(
        RelayInfo info, Mobile from, EntryScriptHook hook, string hookName, int firstTextId, string[] refused,
        Action<string> report
    )
    {
        var text = ScriptGumpSave.ReadField(info, firstTextId);
        if (ScriptGumpSave.SaveEntry(_entry, hook, hookName, text, from, report))
        {
            return true;
        }

        if (refused != null)
        {
            refused[(int)hook] = text;
        }

        return false;
    }
}
