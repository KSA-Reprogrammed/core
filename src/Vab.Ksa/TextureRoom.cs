using HarmonyLib;
using KSA;
using RenderCore.Systems;

namespace Vab.Ksa;

/// <summary>
/// A net under the game's texture table. The game gives every declared texture a place in one table the shaders
/// index, made once at start for a fixed number of them, and stops while loading at one texture too many
/// ("FreeListIndexPool is full"). The science mod asks for a larger table (Campaign.Ksa, TextureBudget). Should
/// the table fill up all the same (without that mod, on a graphics card that allows few places, with yet more
/// content), the textures that find no place show white and the log says so: the game starts. The log also says,
/// each start, how full the table is.
/// <para>
/// Places cost nothing by themselves (the shaders take any length, places not used hold nothing). What more
/// content does cost is graphics memory, which the game's own "vessel texture cap" setting cuts.
/// </para>
/// </summary>
internal static class TextureRoom
{
    private static int spilled;
    private static bool told;

    internal static void Install(Harmony harmony)
    {
        if (AccessTools.Method(typeof(BindlessTextureLibrary), nameof(BindlessTextureLibrary.AddTexture)) is not { } add
            || AccessTools.Method(typeof(BindlessTextureLibrary), nameof(BindlessTextureLibrary.FreeTexture)) is not { } free) return;
        harmony.Patch(add, finalizer: new HarmonyMethod(typeof(TextureRoom), nameof(Full)));
        harmony.Patch(free, prefix: new HarmonyMethod(typeof(TextureRoom), nameof(Keep)));
    }

    /// <summary>No place left: the texture takes the table's first place, the white one the game puts there itself.</summary>
    private static Exception? Full(Exception? __exception, ref int __result)
    {
        if (__exception is null || !__exception.Message.Contains("FreeListIndexPool is full")) return __exception;
        __result = 0;
        if (Interlocked.Increment(ref spilled) == 1) Log.Error("textures: the table is full, further textures show white. Fewer mods, or a larger table (Campaign.Ksa, TextureBudget).");
        return null;
    }

    /// <summary>The white texture stays where it is, whoever gives back a place that was only lent.</summary>
    private static bool Keep(int handle) => handle != 0 || spilled == 0;

    /// <summary>Once the game is up: how full the table is, for the log.</summary>
    internal static void Tell()
    {
        if (told || Program.Instance?.BindlessTextures is not { } table) return;
        told = true;
        Log.Info($"textures: {table.TextureCount} of {table.MaxTextures} places taken{(spilled > 0 ? $", {spilled} left without one" : "")}.");
    }
}
