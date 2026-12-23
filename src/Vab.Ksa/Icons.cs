using Brutal.ImGuiApi;

namespace Vab.Ksa;

/// <summary>
/// Category logos: one picture per category, read from this mod's "icons" folder as "&lt;category&gt;.png" (white on
/// clear, drawn in whatever colour the button calls for). A category without a file shows its first letters.
/// Loaded the first time each is drawn, on the main thread, and kept until the game closes.
/// </summary>
internal static class Icons
{
    private static readonly Dictionary<string, ImTextureRef?> Loaded = new(StringComparer.OrdinalIgnoreCase);
    private static string folder = "";

    internal static void Load(string iconsFolder) => folder = iconsFolder;

    internal static ImTextureRef? Of(string category)
    {
        if (!Loaded.TryGetValue(category, out var icon)) Loaded[category] = icon = Read(category);
        return icon;
    }

    private static ImTextureRef? Read(string category)
    {
        if (category.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        return ImageTexture.Of(Path.Combine(folder, category + ".png"))?.Handle;
    }
}
