using Campaign.Core;
using Campaign.Core.Strategies;

namespace Campaign.Ksa.Strategies;

/// <summary>
/// The administration's strategies in the game: strategies.json in the mod's strategies folder, with their icons in
/// icons beside it (tools/port_ksp_strategies.py). Without the file there is no strategy system: nothing is
/// offered, and nothing changes what a transaction pays. The rules are Campaign.Core's; what is taken goes through
/// the campaign's command queue.
/// </summary>
internal static class StrategyRuntime
{
    private static StrategyCatalog installed = StrategyCatalog.Empty;

    /// <summary>Where the icons are: a strategy's <c>Icon</c> is a file name there.</summary>
    internal static string Icons { get; private set; } = "";

    /// <summary>The strategies folder: KSP's Administration pictures are in its ui, with ZTheme over them in ui-ztheme (tools/port_ksp_strategies_ui.py).</summary>
    internal static string Folder { get; private set; } = "";

    /// <summary>The rules are in play: a career, with a strategy file.</summary>
    internal static bool Active => CampaignRuntime.State is { Mode: CampaignMode.Campaign } && CampaignRuntime.Content.Strategies.Enabled;

    internal static void Install(string modDirectory)
    {
        string folder = Path.Combine(modDirectory, "strategies"), file = Path.Combine(folder, "strategies.json");
        Icons = Path.Combine(folder, "icons");
        Folder = folder;
        try
        {
            if (File.Exists(file)) installed = StrategyCatalog.Load(File.ReadAllText(file));
        }
        catch (InvalidDataException e) { Log.Error("[Strategies] " + e.Message); }
        Log.Info(installed.Enabled
            ? $"[Strategies] {installed.Strategies.Count} strategies in {installed.Departments.Count} departments."
            : "[Strategies] no file: the Administration has nothing to offer.");
    }

    internal static CampaignContent Attach(CampaignContent content) => content.WithStrategies(installed);

    internal static void Take(string id, double factor) =>
        CampaignRuntime.Enqueue(s => StrategyRules.Activate(s, CampaignRuntime.Content, id, factor));

    internal static void Leave(string id) => CampaignRuntime.Enqueue(s => StrategyRules.Deactivate(s, id));
}
