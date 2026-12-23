using HarmonyLib;

namespace Campaign.Ksa;

/// <summary>
/// Room for the textures of ported parts. The game keeps every texture it loads in one table whose size it
/// fixes at start-up (1024 in this build), and stops with "FreeListIndexPool is full" once a mod list needs
/// more. This asks for a larger table instead; the game still trims the request to what the graphics card
/// allows, and its shaders index the table without a fixed length.
/// <para>Must be installed before the game creates its renderer (StarMap's before-main hook).</para>
/// </summary>
internal static class TextureBudget
{
    private const int Textures = 16384;

    internal static void Install(Harmony harmony)
    {
        // Looked up by name: the type lives in the renderer's assembly, which this mod does not reference.
        var library = AccessTools.TypeByName("RenderCore.Systems.BindlessTextureLibrary");
        var constructor = library is null ? null : AccessTools.FirstConstructor(library, c => c.GetParameters().Any(p => p.Name == "maxTextures"));
        if (constructor is null)
        {
            Log.Error("texture table not found: more than about a thousand textures will not load in this game version.");
            return;
        }
        harmony.Patch(constructor, prefix: new HarmonyMethod(typeof(TextureBudget), nameof(Widen)));
    }

    private static void Widen(ref int maxTextures) => maxTextures = Math.Max(maxTextures, Textures);
}
