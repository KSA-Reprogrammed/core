using Brutal.ImGuiApi;
using Campaign.Core;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa;

/// <summary>What the flag pole shows: the flags on the rack (ids, in their groups) and the campaign, its agency's flag
/// and the flags planted. Sizes are in interface units, the whole screen.</summary>
internal sealed record FlagView(CampaignState State, IReadOnlyList<string> Rack, float Width, float Height)
{
    internal string Current => State.Options.Flag;
}

/// <summary>
/// The flag pole of the space center, as KSP's: the agency's flag changed for another of the rack, for nothing, in a
/// career or a sandbox. The rack is the main menu's (its Flags folder, a sub-folder a group); flags already planted
/// keep theirs. The space center opens it by setting <see cref="Visible"/>, which it finds by name.
/// <see cref="FlagKspSkin"/> draws it.
/// </summary>
internal static class FlagPole
{
    internal static bool Visible;

    private static readonly KspLooks<FlagKspSkin> Skins = new(new FlagKspSkin(KspTheme.Stock), new FlagKspSkin(KspTheme.ZTheme));
    private static double shownAt = -1;
    private static List<string>? rack;
    // Flag pictures are put on the GPU as they come into sight, a few a frame, so the rack opens without a hitch.
    private const int LoadsPerFrame = 4;
    private static int loadsLeft, loadFrame = -1;
    private static readonly Dictionary<string, ImageTexture?> Pictures = new(StringComparer.Ordinal);

    /// <summary>The flag picked on the rack, not yet raised; empty when none.</summary>
    internal static string Chosen { get; set; } = "";

    internal static void Close() => (Visible, Chosen) = (false, "");

    /// <summary>Raises a flag of the rack as the agency's, through the campaign's command queue.</summary>
    internal static void Raise(string flag)
    {
        CampaignRuntime.Enqueue(s =>
        {
            var outcome = CampaignRules.SetFlag(s, flag);
            if (outcome.Ok) Log.Info($"agency flag: {flag}");
            return outcome;
        });
        Chosen = "";
    }

    /// <summary>The name a flag goes by: its file's, without the group.</summary>
    internal static string Title(string flag) => flag[(flag.LastIndexOf('/') + 1)..];

    /// <summary>A rack group's heading: its folder's name, the folder's own flags "General" as KSP calls those.</summary>
    internal static string Heading(string group) => group.Length == 0 ? "General" : group;

    /// <summary>The look after this one that can be shown, or none when this is the only one.</summary>
    internal static string? OtherSkin => Skins.Other;
    internal static void TurnSkin() => Skins.Turn();

    /// <summary>A flag's picture, loaded the first time it is asked for while this frame's loads last; null until then, or when it has none.</summary>
    internal static ImageTexture? Picture(string flag)
    {
        if (Pictures.TryGetValue(flag, out var picture)) return picture;
        int frame = ImGui.GetFrameCount();
        if (frame != loadFrame) (loadFrame, loadsLeft) = (frame, LoadsPerFrame);
        if (loadsLeft-- <= 0) return null;
        return Pictures[flag] = ImageTexture.Load(Path.Combine(Flags.Pictures, flag.Replace('/', Path.DirectorySeparatorChar) + ".png"));
    }

    internal static void Draw()
    {
        if (!Visible || !Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        VesselPanel.Tick();
        rack ??= FlagModel.Rack(Flags.Pictures);
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale, width = view.Size.X / unit, height = view.Size.Y / unit;
        Sheet.ToFront(ref shownAt);
        using var sheet = new Sheet("##FlagPole", view.Pos, view.Size, unit);
        if (!sheet.Open) return;
        // The whole screen is the flag pole's, so nothing behind is clicked or dragged.
        ImGui.SetNextItemAllowOverlap();
        sheet.Paint.Hit("pole", 0, 0, width, height);
        Skins.Current.Draw(sheet.Paint, new FlagView(state, rack, width, height));
    }
}
