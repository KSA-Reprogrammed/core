using Brutal.ImGuiApi;
using Campaign.Core;
using Campaign.Core.Strategies;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Strategies;

/// <summary>What the Administration shows. Sizes are in interface units, the whole screen.</summary>
internal sealed record AdminView(CampaignState State, CampaignContent Content, float Width, float Height);

/// <summary>
/// The Administration: the strategies on offer by department, the ones in force, the one picked up, how far to
/// commit to it, taking and cancelling. The space center opens it by setting <see cref="Visible"/>, which it finds by
/// name. <see cref="AdminKspSkin"/> draws it.
/// </summary>
internal static class Administration
{
    internal static bool Visible;

    private static readonly KspLooks<AdminKspSkin> Looks = new(new AdminKspSkin(KspTheme.Stock), new AdminKspSkin(KspTheme.ZTheme));
    private static double shownAt = -1;
    private static readonly Dictionary<string, double> Factors = new(StringComparer.Ordinal);

    /// <summary>The strategy picked up; empty when none.</summary>
    internal static string Chosen { get; set; } = "";

    /// <summary>How far the player means to commit to a strategy not yet taken.</summary>
    internal static double Factor(string id) => Factors.TryGetValue(id, out double factor) ? factor : StrategyCatalog.Step;
    internal static void SetFactor(string id, double factor) => Factors[id] = factor;

    internal static void Close() => Visible = false;
    internal static void Take(string id) => StrategyRuntime.Take(id, Factor(id));
    internal static void Leave(string id) => StrategyRuntime.Leave(id);

    /// <summary>The look after this one that can be shown, or none when this is the only one.</summary>
    internal static string? OtherSkin => Looks.Other;
    internal static void TurnSkin() => Looks.Turn();

    internal static void Draw()
    {
        if (!Visible || !Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        VesselPanel.Tick();
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale, width = view.Size.X / unit, height = view.Size.Y / unit;
        Sheet.ToFront(ref shownAt);
        using var sheet = new Sheet("##Administration", view.Pos, view.Size, unit);
        if (!sheet.Open) return;
        // The whole screen is the desk's, so nothing behind is clicked or dragged.
        ImGui.SetNextItemAllowOverlap();
        sheet.Paint.Hit("desk", 0, 0, width, height);
        Looks.Current.Draw(sheet.Paint, new AdminView(state, CampaignRuntime.Content, width, height));
    }
}
