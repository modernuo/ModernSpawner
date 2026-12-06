using System;
using Server.Gumps;

namespace Server.Engines.ModernSpawner.Preview;

/// <summary>
/// <c>[GumpPreview &lt;gump&gt; [scenario] [x y]</c> opens a ModernSpawner gump in a named scenario on a throwaway
/// spawner, so a scripted client can screenshot every gump without clicking through them.
/// <c>x y</c> place the gump on screen (a screenshot run puts it on a flat background, away from the world).
/// <c>[GumpPreview list</c> names the cases; <c>[GumpPreview clear</c> closes the gumps and deletes the spawner.
/// </summary>
public static class GumpPreviewCommand
{
    // The preview spawner lives on the internal map, stopped: it is never in anyone's way and never spawns.
    // Only the most recent one is kept; each preview replaces it.
    private static ModernSpawner _spawner;

    public static void Configure()
    {
        CommandSystem.Register("GumpPreview", AccessLevel.Developer, GumpPreview_OnCommand);
    }

    [Usage("GumpPreview <gump>|list|clear [scenario] [x y]")]
    [Description("Opens a ModernSpawner gump in a named scenario on a throwaway spawner (test shards only).")]
    private static void GumpPreview_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        if (e.Arguments.Length == 0 || e.Arguments[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            from.SendMessage("Usage: [GumpPreview <gump>|list|clear [scenario] [x y]");
            foreach (var (gump, scenario) in GumpPreviewScenarios.Cases())
            {
                from.SendMessage($"  {gump} {scenario}");
            }

            return;
        }

        CloseAll(from);
        _spawner?.Delete();
        _spawner = null;

        if (e.Arguments[0].Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            from.SendMessage("Gump preview cleared.");
            return;
        }

        var gumpName = e.Arguments[0];
        var scenarioName = e.Arguments.Length > 1 ? e.Arguments[1] : GumpPreviewScenarios.Minimal;

        if (!IsKnownCase(gumpName, scenarioName))
        {
            from.SendMessage($"Unknown case '{gumpName} {scenarioName}'. [GumpPreview list names them.");
            return;
        }

        _spawner = GumpPreviewScenarios.CreateSpawner(scenarioName, new Point3D(0, 0, 0), Map.Internal);
        _spawner.Running = false;

        var preview = GumpPreviewScenarios.CreateGump(gumpName, _spawner, scenarioName);
        if (e.Arguments.Length > 3)
        {
            preview.X = e.GetInt32(2);
            preview.Y = e.GetInt32(3);
        }

        from.SendGump(preview);
        from.SendMessage($"Gump preview: {gumpName} {scenarioName}");
    }

    private static bool IsKnownCase(string gumpName, string scenarioName)
    {
        foreach (var (gump, scenario) in GumpPreviewScenarios.Cases())
        {
            if (gump == gumpName && scenario == scenarioName)
            {
                return true;
            }
        }

        return false;
    }

    private static void CloseAll(Mobile from)
    {
        from.CloseGump<ModernSpawnerGump>();
        from.CloseGump<SpawnerSettingsGump>();
        from.CloseGump<SpawnerEntryWizardGump>();
        from.CloseGump<TriggerConfigGump>();
        from.CloseGump<ScriptsConfigGump>();
        from.CloseGump<ConditionBuilderGump>();
        from.CloseGump<PropertyBuilderGump>();
        from.CloseGump<SpawnerExportGump>();
        from.CloseGump<SpawnerImportGump>();
    }
}
