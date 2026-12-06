using System;
using Server.Gumps;
using Server.Network;

namespace Server.Engines.ModernSpawner;

/// <summary>
/// Wizard-style gump for configuring spawner-level scripts.
/// Allows users to set up OnActivate, OnDeactivate, OnBeforeSpawn, and OnAfterSpawn scripts.
/// </summary>
public class ScriptsConfigGump : DynamicGump
{
    private readonly ModernSpawner _spawner;

    // Layout constants
    private const int Width = 500;
    private const int Height = 500;
    private const int FieldX = 20;
    private const int FieldWidth = Width - 40;

    // Text entry ids: each hook's field is six lines starting at FirstTextId(hook).

    // Button IDs
    private const int ButtonId_Cancel = 0;
    private const int ButtonId_Save = 1;
    private const int ButtonId_Back = 2;
    private const int ButtonId_HelpActivate = 10;
    private const int ButtonId_HelpDeactivate = 11;
    private const int ButtonId_HelpBeforeSpawn = 12;
    private const int ButtonId_HelpAfterSpawn = 13;
    private const int ButtonId_ConditionBuilder = 20;

    public override bool Singleton => true;

    public ScriptsConfigGump(ModernSpawner spawner) : base(50, 50)
    {
        _spawner = spawner;
    }

    /// <summary>The text id of the first line of a hook's field; its six lines follow it.</summary>
    internal static int FirstTextId(SpawnerScriptHook hook) => (int)hook * ScriptGumpSave.FieldLines;

    protected override void BuildLayout(ref DynamicGumpBuilder builder)
    {
        builder.AddPage();

        // Background
        builder.AddBackground(0, 0, Width, Height, 5054);
        builder.AddAlphaRegion(0, 0, Width, Height);

        // Title
        builder.AddHtml(0, 10, Width, 20, "Script Configuration", "#FFEA00", align: TextAlignment.Center);

        // Info text
        builder.AddHtml(20, 40, Width - 40, 40,
            "Configure scripts that execute at different spawner lifecycle events. Use the expression syntax or the Condition Builder for complex logic.",
            "#C0C0C0");

        // Condition Builder button
        builder.AddButton(20, 90, 0xFA5, 0xFA7, ButtonId_ConditionBuilder);
        builder.AddLabel(55, 93, 0x55, "Open Condition Builder...");

        // --- Footer Buttons ---
        builder.AddButton(20, Height - 35, 0xFAE, 0xFAF, ButtonId_Back);
        builder.AddLabel(55, Height - 32, 0x384, "Back");

        builder.AddButton(Width - 160, Height - 35, 0xFB7, 0xFB9, ButtonId_Save);
        builder.AddLabel(Width - 125, Height - 32, 0x384, "Save");

        builder.AddButton(Width - 80, Height - 35, 0xFB1, 0xFB3, ButtonId_Cancel);
        builder.AddLabel(Width - 45, Height - 32, 0x384, "Cancel");

        // Two hooks per page; the client returns every page's fields together.
        builder.AddPage(1);
        var y = AddHookField(
            ref builder, 125, "OnActivate Script", "When the spawner becomes active", ButtonId_HelpActivate,
            SpawnerScriptHook.Activate
        );
        AddHookField(
            ref builder, y, "OnDeactivate Script", "When the spawner becomes inactive", ButtonId_HelpDeactivate,
            SpawnerScriptHook.Deactivate
        );
        builder.AddLabel(200, Height - 32, 0x384, "Page 1 of 2");
        builder.AddButton(280, Height - 34, 0x15E1, 0x15E5, 0, GumpButtonType.Page, 2);

        builder.AddPage(2);
        y = AddHookField(
            ref builder, 125, "OnBeforeSpawn Script", "Before each spawn attempt; can cancel it", ButtonId_HelpBeforeSpawn,
            SpawnerScriptHook.BeforeSpawn
        );
        AddHookField(
            ref builder, y, "OnAfterSpawn Script", "After each successful spawn", ButtonId_HelpAfterSpawn,
            SpawnerScriptHook.AfterSpawn
        );
        builder.AddButton(180, Height - 34, 0x15E3, 0x15E7, 0, GumpButtonType.Page, 1);
        builder.AddLabel(200, Height - 32, 0x384, "Page 2 of 2");
    }

    /// <summary>Adds one hook's heading, help button and six-line field. Returns the y for the next hook.</summary>
    private int AddHookField(
        ref DynamicGumpBuilder builder, int y, string title, string when, int helpButton, SpawnerScriptHook hook
    )
    {
        builder.AddHtml(20, y, 150, 20, title, "#00BFFF");
        builder.AddHtml(170, y + 2, Width - 230, 18, when, "#808080");
        builder.AddButton(Width - 50, y, 0x15E1, 0x15E5, helpButton);
        builder.AddLabel(Width - 35, y + 3, 0x384, "?");
        y += 22;

        y = ScriptGumpSave.AddScriptField(
            ref builder, FieldX, y, FieldWidth, FirstTextId(hook), _spawner.GetScriptSource(hook),
            ModernSpawner.KindOf(hook)
        );
        return y + 10;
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

        switch (info.ButtonID)
        {
            case ButtonId_Cancel:
                return;

            case ButtonId_Save:
                if (!SaveScripts(from, info))
                {
                    // Refused: the errors are reported; stay here so the editor can fix the field.
                    from.SendGump(new ScriptsConfigGump(_spawner));
                    return;
                }

                from.SendMessage("Script configuration saved.");
                from.SendGump(new SpawnerSettingsGump(_spawner));
                return;

            case ButtonId_Back:
                from.SendGump(new SpawnerSettingsGump(_spawner));
                return;

            case ButtonId_ConditionBuilder:
                SaveScripts(from, info);
                from.SendGump(new ConditionBuilderGump(_spawner, null, ConditionBuilderTarget.Spawner));
                return;

            case ButtonId_HelpActivate:
                from.SendMessage("OnActivate: Runs when the spawner starts. Example: broadcast(\"The dungeon awakens!\", 30)");
                break;

            case ButtonId_HelpDeactivate:
                from.SendMessage("OnDeactivate: Runs when the spawner stops. Example: broadcast(\"The dungeon grows quiet.\", 30)");
                break;

            case ButtonId_HelpBeforeSpawn:
                from.SendMessage("OnBeforeSpawn: Runs before spawning. Use cancel() to prevent spawn. Example: if playersNearby(20) < 1 then cancel()");
                break;

            case ButtonId_HelpAfterSpawn:
                from.SendMessage("OnAfterSpawn: Runs after a successful spawn. Example: sound(0x1F5)");
                break;
        }

        from.SendGump(new ScriptsConfigGump(_spawner));
    }

    /// <summary>Saves each changed field; reports the first error of each refused hook. True when nothing was refused.</summary>
    internal bool SaveScripts(Mobile from, in RelayInfo info, Action<string> report = null)
    {
        var saved = ScriptGumpSave.SaveSpawner(
            _spawner, SpawnerScriptHook.Activate, "OnActivate", ScriptGumpSave.ReadField(info, FirstTextId(SpawnerScriptHook.Activate)), from, report
        );
        saved &= ScriptGumpSave.SaveSpawner(
            _spawner, SpawnerScriptHook.Deactivate, "OnDeactivate", ScriptGumpSave.ReadField(info, FirstTextId(SpawnerScriptHook.Deactivate)), from, report
        );
        saved &= ScriptGumpSave.SaveSpawner(
            _spawner, SpawnerScriptHook.BeforeSpawn, "OnBeforeSpawn", ScriptGumpSave.ReadField(info, FirstTextId(SpawnerScriptHook.BeforeSpawn)), from, report
        );
        saved &= ScriptGumpSave.SaveSpawner(
            _spawner, SpawnerScriptHook.AfterSpawn, "OnAfterSpawn", ScriptGumpSave.ReadField(info, FirstTextId(SpawnerScriptHook.AfterSpawn)), from, report
        );
        return saved;
    }
}
