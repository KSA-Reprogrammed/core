using System.Text;
using Brutal.TextureApi;
using HarmonyLib;

namespace Campaign.Ksa;

/// <summary>
/// Textures from a folder whose path has more than plain letters, such as a user name with an accent. The game's reader
/// of .dds files opens none there: no planet, no part and no building of a mod loads. It is given what they hold instead.
/// </summary>
internal static class TexturePaths
{
    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(TextureLoader), nameof(TextureLoader.LoadFromFile)), prefix: new HarmonyMethod(typeof(TexturePaths), nameof(Read)));

    private static bool Read(string filePath, TextureLoadSettings?[] settings, ref ITexture __result)
    {
        if (Ascii.IsValid(filePath) || !filePath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) return true;
        __result = TextureLoader.LoadFromMemory(File.ReadAllBytes(filePath), TextureLoader.FormatType.Dds, settings);
        return false;
    }
}
