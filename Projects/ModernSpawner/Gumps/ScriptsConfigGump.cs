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
    private const int HookCount = 4;

    private readonly ModernSpawner _spawner;

    // Per hook (indexed by SpawnerScriptHook): text to show instead of the stored source, or null for the stored one.
    private readonly string[] _pending;

    // The page of hooks the client opens on: 1 (OnActivate, OnDeactivate) or 2 (OnBeforeSpawn, OnAfterSpawn).
    private readonly int _firstPage;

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

    // Help examples; each compiles as its hook's script.
    internal const string ActivateExample = "broadcast(\"The dungeon awakens!\", 30)";
    internal const string DeactivateExample = "broadcast(\"The dungeon grows quiet.\", 30)";
    internal const string BeforeSpawnExample = "if playersNearby(20) < 1 then cancel() end";
    internal const string AfterSpawnExample = "sound(0x1F5)";

    public override bool Singleton => true;

    public ScriptsConfigGump(ModernSpawner spawner) : this(spawner, null, 1)
    {
    }

    /// <param name="spawner">The spawner to edit.</param>
    /// <param name="pending">
    /// Per hook, indexed by <see cref="SpawnerScriptHook" />: text to show in place of the stored source (a refused
    /// save, or fields typed before a help button), or null for the stored source.
    /// </param>
    /// <param name="firstPage">The page of hooks to open on: 1 or 2.</param>
    internal ScriptsConfigGump(ModernSpawner spawner, string[] pending, int firstPage) : base(50, 50)
    {
        _spawner = spawner;
        _pending = pending;
        _firstPage = firstPage == 2 ? 2 : 1;
    }

    /// <summary>The text id of the first line of a hook's field; its six lines follow it.</summary>
    internal static int FirstTextId(SpawnerScriptHook hook) => (int)hook * ScriptGumpSave.FieldLines;

    /// <summary>The page of hooks a hook's field is on: 1 or 2.</summary>
    internal static int PageOf(SpawnerScriptHook hook) => hook <= SpawnerScriptHook.Deactivate ? 1 : 2;

    // The client opens on gump page 1, so the page to open on is emitted as page 1 and the other as page 2.
    private int GumpPage(int page) => page == _firstPage ? 1 : 2;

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
        AddHookPage(ref builder, _firstPage);
        AddHookPage(ref builder, 3 - _firstPage);
    }

    private void AddHookPage(ref DynamicGumpBuilder builder, int page)
    {
        builder.AddPage(GumpPage(page));
        if (page == 1)
        {
            var y = AddHookField(
                ref builder, 125, "OnActivate Script", "When the spawner becomes active", ButtonId_HelpActivate,
                SpawnerScriptHook.Activate
            );
            AddHookField(
                ref builder, y, "OnDeactivate Script", "When the spawner becomes inactive", ButtonId_HelpDeactivate,
                SpawnerScriptHook.Deactivate
            );
            builder.AddLabel(200, Height - 32, 0x384, "Page 1 of 2");
            builder.AddButton(280, Height - 34, 0x15E1, 0x15E5, 0, GumpButtonType.Page, GumpPage(2));
        }
        else
        {
            var y = AddHookField(
                ref builder, 125, "OnBeforeSpawn Script", "Before each spawn attempt; can cancel it", ButtonId_HelpBeforeSpawn,
                SpawnerScriptHook.BeforeSpawn
            );
            AddHookField(
                ref builder, y, "OnAfterSpawn Script", "After each successful spawn", ButtonId_HelpAfterSpawn,
                SpawnerScriptHook.AfterSpawn
            );
            builder.AddButton(180, Height - 34, 0x15E3, 0x15E7, 0, GumpButtonType.Page, GumpPage(1));
            builder.AddLabel(200, Height - 32, 0x384, "Page 2 of 2");
        }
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
            ref builder, FieldX, y, FieldWidth, FirstTextId(hook),
            _pending?[(int)hook] ?? _spawner.GetScriptSource(hook), ModernSpawner.KindOf(hook),
            _spawner.ScriptBehaviorName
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
        int page;

        switch (info.ButtonID)
        {
            case ButtonId_Cancel:
                return;

            case ButtonId_Save:
                {
                    var refused = new string[HookCount];
                    if (!SaveScripts(from, info, refused, null))
                    {
                        // Refused: the errors are reported; show the typed text again, on the first refused field's page.
                        from.SendGump(new ScriptsConfigGump(_spawner, refused, FirstRefusedPage(refused)));
                        return;
                    }

                    from.SendMessage("Script configuration saved.");
                    from.SendGump(new SpawnerSettingsGump(_spawner));
                    return;
                }

            case ButtonId_Back:
                from.SendGump(new SpawnerSettingsGump(_spawner));
                return;

            case ButtonId_ConditionBuilder:
                SaveScripts(from, info);
                from.SendGump(new ConditionBuilderGump(_spawner, null, ConditionBuilderTarget.Spawner));
                return;

            case ButtonId_HelpActivate:
                from.SendMessage($"OnActivate: Runs when the spawner starts. Example: {ActivateExample}");
                page = 1;
                break;

            case ButtonId_HelpDeactivate:
                from.SendMessage($"OnDeactivate: Runs when the spawner stops. Example: {DeactivateExample}");
                page = 1;
                break;

            case ButtonId_HelpBeforeSpawn:
                from.SendMessage($"OnBeforeSpawn: Runs before spawning. Use cancel() to prevent spawn. Example: {BeforeSpawnExample}");
                page = 2;
                break;

            case ButtonId_HelpAfterSpawn:
                from.SendMessage($"OnAfterSpawn: Runs after a successful spawn. Example: {AfterSpawnExample}");
                page = 2;
                break;

            default:
                page = _firstPage;
                break;
        }

        // Keep what was typed, unsaved, and stay on the page the button was on.
        from.SendGump(new ScriptsConfigGump(_spawner, ReadFields(info), page));
    }

    /// <summary>Each hook's field as it came back, indexed by <see cref="SpawnerScriptHook" />; null where it did not.</summary>
    private static string[] ReadFields(in RelayInfo info)
    {
        var fields = new string[HookCount];
        for (var hook = 0; hook < HookCount; hook++)
        {
            fields[hook] = ScriptGumpSave.ReadField(info, FirstTextId((SpawnerScriptHook)hook));
        }

        return fields;
    }

    private static int FirstRefusedPage(string[] refused)
    {
        for (var hook = 0; hook < HookCount; hook++)
        {
            if (refused[hook] != null)
            {
                return PageOf((SpawnerScriptHook)hook);
            }
        }

        return 1;
    }

    /// <summary>Saves each changed field; reports the first error of each refused hook. True when nothing was refused.</summary>
    internal bool SaveScripts(Mobile from, in RelayInfo info, Action<string> report = null) =>
        SaveScripts(from, info, null, report);

    /// <param name="from">The editor.</param>
    /// <param name="info">The response.</param>
    /// <param name="refused">When given, receives the text of each refused hook, indexed by <see cref="SpawnerScriptHook" />.</param>
    /// <param name="report">Receives the errors instead of <paramref name="from" /> when set.</param>
    private bool SaveScripts(Mobile from, in RelayInfo info, string[] refused, Action<string> report)
    {
        var saved = true;
        for (var i = 0; i < HookCount; i++)
        {
            var hook = (SpawnerScriptHook)i;
            var text = ScriptGumpSave.ReadField(info, FirstTextId(hook));
            if (!ScriptGumpSave.SaveSpawner(_spawner, hook, HookName(hook), text, from, report))
            {
                saved = false;
                if (refused != null)
                {
                    refused[i] = text;
                }
            }
        }

        return saved;
    }

    private static string HookName(SpawnerScriptHook hook) =>
        hook switch
        {
            SpawnerScriptHook.Activate    => "OnActivate",
            SpawnerScriptHook.Deactivate  => "OnDeactivate",
            SpawnerScriptHook.BeforeSpawn => "OnBeforeSpawn",
            _                             => "OnAfterSpawn"
        };
}
