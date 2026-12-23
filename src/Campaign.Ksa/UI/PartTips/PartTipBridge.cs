using Brutal.ImGuiApi;
using KSA;

namespace Campaign.Ksa.UI.PartTips;

/// <summary>
/// The part tip for screens that are not the campaign's (the editor mod's part list). Such a screen finds
/// <see cref="PartTip.Show"/> in the application domain's data under "KsaPartTip.Show" and asks for a tip as the
/// campaign's screens do; it is drawn here, over everything, once the game's interface is drawn. No reference
/// between the mods: either works without the other.
/// </summary>
internal static class PartTipBridge
{
    internal static void Install() => AppDomain.CurrentDomain.SetData("KsaPartTip.Show", (Action<string, string>)PartTip.Show);

    internal static void Draw()
    {
        if (!PartTip.Asked) return;
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        PartTip.Draw(new Paint(ImGui.GetForegroundDrawList(), view.WorkPos, unit, Sheet.FontRatio()), view.WorkSize.X / unit, view.WorkSize.Y / unit);
    }
}
