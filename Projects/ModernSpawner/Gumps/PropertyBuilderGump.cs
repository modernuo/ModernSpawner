using System.Collections.Generic;
using Server.Gumps;
using Server.Network;
using Server.Text;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// Wizard-style gump for building an entry's properties without knowing the syntax. Fixed rows are written to the
/// entry's <c>Properties</c> as ModernUO <c>Name Value</c> pairs; random rows become
/// <c>target.Name = random(min, max)</c> lines at the top of its OnSpawn script (<see cref="PropertyBuilderText" />).
/// </summary>
public class PropertyBuilderGump : DynamicGump
{
    private readonly ModernSpawner _spawner;
    private readonly ModernSpawnerEntry _entry;
    private readonly List<PropertyRow> _rows;

    // Layout constants
    private const int Width = 500;
    private const int Height = 530;
    private const int PropertiesPerPage = 6;

    // Text entry IDs
    private const int TextId_PropNameBase = 0;
    private const int TextId_PropValueBase = 20;
    private const int TextId_PropMinBase = 40;
    private const int TextId_PropMaxBase = 60;

    // Button IDs
    private const int ButtonId_Cancel = 0;
    private const int ButtonId_Apply = 1;
    private const int ButtonId_Back = 2;
    private const int ButtonId_AddProperty = 3;
    private const int ButtonId_DeleteBase = 100;
    private const int ButtonId_ToggleTypeBase = 200;

    // Common property presets
    private const int ButtonId_PresetHue = 300;
    private const int ButtonId_PresetName = 301;
    private const int ButtonId_PresetStr = 302;
    private const int ButtonId_PresetDex = 303;
    private const int ButtonId_PresetInt = 304;
    private const int ButtonId_PresetHits = 305;

    public override bool Singleton => true;

    public PropertyBuilderGump(ModernSpawner spawner, ModernSpawnerEntry entry)
        : this(
            spawner,
            entry,
            PropertyBuilderText.Parse(entry.Properties, entry.GetScriptSource(EntryScriptHook.Spawn))
        )
    {
    }

    private PropertyBuilderGump(ModernSpawner spawner, ModernSpawnerEntry entry, List<PropertyRow> rows) : base(50, 50)
    {
        _spawner = spawner;
        _entry = entry;
        _rows = rows;
    }

    protected override void BuildLayout(ref DynamicGumpBuilder builder)
    {
        builder.AddPage();

        // Background
        builder.AddBackground(0, 0, Width, Height, 5054);
        builder.AddAlphaRegion(0, 0, Width, Height);

        // Title
        builder.AddHtml(0, 10, Width, 20, "Property Builder", "#FFEA00", align: TextAlignment.Center);

        var y = 40;

        // Info text
        builder.AddHtml(20, y, Width - 40, 30,
            "Fixed rows go to Properties. Random rows become lines at the top of the OnSpawn script.",
            "#C0C0C0");
        y += 40;

        // --- Preview Section ---
        var properties = PropertyBuilderText.FormatProperties(_rows);
        y = AddPreview(ref builder, y, "Properties", properties ?? "(none)");

        using var lines = ValueStringBuilder.Create();
        foreach (var row in _rows)
        {
            if (!row.IsRandom || string.IsNullOrEmpty(row.Name))
            {
                continue;
            }

            if (lines.Length > 0)
            {
                lines.Append("; ");
            }

            lines.Append($"target.{row.Name} = random({row.Min}, {row.Max})");
        }

        y = AddPreview(ref builder, y, "OnSpawn lines", lines.Length == 0 ? "(none)" : lines.ToString());

        // --- Properties List ---
        builder.AddHtml(20, y, 200, 20, "Rows", "#00BFFF");
        y += 25;

        // Header
        builder.AddLabel(55, y, 0x384, "Name");
        builder.AddLabel(160, y, 0x384, "Type");
        builder.AddLabel(250, y, 0x384, "Value / Min");
        builder.AddLabel(360, y, 0x384, "Max");
        y += 22;

        for (var i = 0; i < _rows.Count && i < PropertiesPerPage; i++)
        {
            var prop = _rows[i];

            // Delete button
            builder.AddButton(20, y, 0xFA2, 0xFA4, ButtonId_DeleteBase + i);

            // Property Name
            builder.AddImageTiled(55, y - 2, 90, 22, 0xA40);
            builder.AddImageTiled(56, y - 1, 88, 20, 0xBBC);
            builder.AddTextEntry(59, y - 1, 83, 20, 0, TextId_PropNameBase + i, prop.Name);

            // Type toggle (Fixed/Random)
            builder.AddButton(155, y - 2, prop.IsRandom ? 0xD3 : 0xD2, prop.IsRandom ? 0xD2 : 0xD3, ButtonId_ToggleTypeBase + i);
            builder.AddLabel(180, y, 0x384, prop.IsRandom ? "Rnd" : "Fix");

            if (prop.IsRandom)
            {
                // Min value
                builder.AddImageTiled(220, y - 2, 60, 22, 0xA40);
                builder.AddImageTiled(221, y - 1, 58, 20, 0xBBC);
                builder.AddTextEntry(224, y - 1, 53, 20, 0, TextId_PropMinBase + i, $"{prop.Min}");

                // Max value
                builder.AddImageTiled(290, y - 2, 60, 22, 0xA40);
                builder.AddImageTiled(291, y - 1, 58, 20, 0xBBC);
                builder.AddTextEntry(294, y - 1, 53, 20, 0, TextId_PropMaxBase + i, $"{prop.Max}");
            }
            else
            {
                // Fixed value
                builder.AddImageTiled(220, y - 2, 130, 22, 0xA40);
                builder.AddImageTiled(221, y - 1, 128, 20, 0xBBC);
                builder.AddTextEntry(224, y - 1, 123, 20, 0, TextId_PropValueBase + i, prop.Value ?? "");
            }

            y += 28;
        }

        // Add Property button
        y += 5;
        builder.AddButton(20, y, 0xFA5, 0xFA7, ButtonId_AddProperty);
        builder.AddLabel(55, y + 3, 0x384, "Add Property");
        y += 35;

        // --- Quick Presets ---
        builder.AddHtml(20, y, 200, 20, "Quick Presets", "#00BFFF");
        y += 25;

        builder.AddButton(20, y, 0xFA5, 0xFA7, ButtonId_PresetHue);
        builder.AddLabel(55, y + 3, 0x384, "Hue");

        builder.AddButton(100, y, 0xFA5, 0xFA7, ButtonId_PresetName);
        builder.AddLabel(135, y + 3, 0x384, "Name");

        builder.AddButton(190, y, 0xFA5, 0xFA7, ButtonId_PresetStr);
        builder.AddLabel(225, y + 3, 0x384, "Str");

        builder.AddButton(270, y, 0xFA5, 0xFA7, ButtonId_PresetDex);
        builder.AddLabel(305, y + 3, 0x384, "Dex");

        builder.AddButton(350, y, 0xFA5, 0xFA7, ButtonId_PresetInt);
        builder.AddLabel(385, y + 3, 0x384, "Int");

        builder.AddButton(420, y, 0xFA5, 0xFA7, ButtonId_PresetHits);
        builder.AddLabel(455, y + 3, 0x384, "Hits");

        // --- Footer Buttons ---
        builder.AddButton(20, Height - 35, 0xFAE, 0xFAF, ButtonId_Back);
        builder.AddLabel(55, Height - 32, 0x384, "Back");

        builder.AddButton(Width - 160, Height - 35, 0xFB7, 0xFB9, ButtonId_Apply);
        builder.AddLabel(Width - 125, Height - 32, 0x384, "Apply");

        builder.AddButton(Width - 80, Height - 35, 0xFB1, 0xFB3, ButtonId_Cancel);
        builder.AddLabel(Width - 45, Height - 32, 0x384, "Cancel");
    }

    private static int AddPreview(ref DynamicGumpBuilder builder, int y, string label, string text)
    {
        builder.AddHtml(20, y, 200, 20, label, "#00BFFF");
        y += 22;
        builder.AddImageTiled(20, y, Width - 40, 26, 0xA40);
        builder.AddImageTiled(21, y + 1, Width - 42, 24, 0xE14);
        builder.AddHtml(24, y + 3, Width - 48, 22, text.FixHtml(), "#00FF00");
        return y + 32;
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

        // Read current property values from text entries
        ReadPropertyValues(info);

        switch (info.ButtonID)
        {
            case ButtonId_Cancel:
                {
                    from.SendGump(new SpawnerEntryWizardGump(_spawner, _entry));
                    return;
                }

            case ButtonId_Apply:
                {
                    if (!TryApply(from))
                    {
                        break;
                    }

                    from.SendMessage("Properties applied.");
                    from.SendGump(new SpawnerEntryWizardGump(_spawner, _entry));
                    return;
                }

            case ButtonId_Back:
                {
                    from.SendGump(new SpawnerEntryWizardGump(_spawner, _entry));
                    return;
                }

            case ButtonId_AddProperty:
                {
                    _rows.Add(new PropertyRow("", false, "", 0, 0));
                    break;
                }

            case ButtonId_PresetHue:
                {
                    _rows.Add(new PropertyRow("Hue", false, "0x8000", 0, 0));
                    break;
                }

            case ButtonId_PresetName:
                {
                    _rows.Add(new PropertyRow("Name", false, "Custom Name", 0, 0));
                    break;
                }

            case ButtonId_PresetStr:
                {
                    _rows.Add(new PropertyRow("Str", true, null, 80, 120));
                    break;
                }

            case ButtonId_PresetDex:
                {
                    _rows.Add(new PropertyRow("Dex", true, null, 80, 120));
                    break;
                }

            case ButtonId_PresetInt:
                {
                    _rows.Add(new PropertyRow("Int", true, null, 80, 120));
                    break;
                }

            case ButtonId_PresetHits:
                {
                    _rows.Add(new PropertyRow("Hits", true, null, 100, 200));
                    break;
                }

            default:
                {
                    // Check for delete button
                    if (info.ButtonID is >= ButtonId_DeleteBase and < ButtonId_ToggleTypeBase)
                    {
                        var deleteIndex = info.ButtonID - ButtonId_DeleteBase;
                        if (deleteIndex >= 0 && deleteIndex < _rows.Count)
                        {
                            _rows.RemoveAt(deleteIndex);
                        }
                    }
                    // Check for toggle type button
                    else if (info.ButtonID is >= ButtonId_ToggleTypeBase and < ButtonId_PresetHue)
                    {
                        var toggleIndex = info.ButtonID - ButtonId_ToggleTypeBase;
                        if (toggleIndex >= 0 && toggleIndex < _rows.Count)
                        {
                            var prop = _rows[toggleIndex];
                            _rows[toggleIndex] = prop with { IsRandom = !prop.IsRandom };
                        }
                    }
                    break;
                }
        }

        from.SendGump(new PropertyBuilderGump(_spawner, _entry, _rows));
    }

    /// <summary>
    /// Writes the rows to the entry: the OnSpawn script first, through the checked setter, then <c>Properties</c>,
    /// so a refusal leaves both as they were. Returns false, after telling the editor why, when it refuses.
    /// </summary>
    private bool TryApply(Mobile from)
    {
        if (!PropertyBuilderText.TryValidate(_rows, out var error))
        {
            from.SendMessage(0x22, $"Not applied: {error}");
            return false;
        }

        var script = _entry.GetScriptSource(EntryScriptHook.Spawn);
        if (PropertyBuilderText.ChangesSpawnScript(script, _rows))
        {
            var merged = PropertyBuilderText.MergeSpawnScript(script, _rows);
            if (!ScriptGumpSave.IsEditable(merged))
            {
                from.SendMessage(0x22, "Not applied: the OnSpawn script would need more than 6 lines.");
                return false;
            }

            if (!_entry.TrySetScript(EntryScriptHook.Spawn, merged, from, out var errors))
            {
                from.SendMessage(0x22, $"Not applied: {ScriptGumpSave.Describe("OnSpawn", errors)}");
                return false;
            }
        }

        _entry.Properties = PropertyBuilderText.FormatProperties(_rows);
        return true;
    }

    private void ReadPropertyValues(RelayInfo info)
    {
        for (var i = 0; i < _rows.Count && i < PropertiesPerPage; i++)
        {
            var prop = _rows[i];

            // Read name
            var nameEntry = info.GetTextEntry(TextId_PropNameBase + i);
            var name = nameEntry?.Trim() ?? prop.Name;

            if (prop.IsRandom)
            {
                // Read min/max
                var minEntry = info.GetTextEntry(TextId_PropMinBase + i);
                var maxEntry = info.GetTextEntry(TextId_PropMaxBase + i);
                var min = prop.Min;
                var max = prop.Max;

                if (minEntry != null && int.TryParse(minEntry.Trim(), out var parsedMin))
                {
                    min = parsedMin;
                }
                if (maxEntry != null && int.TryParse(maxEntry.Trim(), out var parsedMax))
                {
                    max = parsedMax;
                }

                _rows[i] = new PropertyRow(name, true, null, min, max);
            }
            else
            {
                // Read value
                var valueEntry = info.GetTextEntry(TextId_PropValueBase + i);
                var value = valueEntry?.Trim() ?? prop.Value;

                _rows[i] = new PropertyRow(name, false, value, 0, 0);
            }
        }
    }
}
