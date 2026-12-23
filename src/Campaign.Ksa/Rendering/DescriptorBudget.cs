using System.Reflection.Emit;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Room in the game's two fixed descriptor pools.
/// <para>Renderer: descriptors come from one pool of 512 of each kind, sized in its constructor, and every clutter
/// ecotype of every body of the system takes 24 storage buffers of it at start-up: about twenty ecotypes for the
/// whole system, where the game's own Sol uses ten, then "DescriptorPoolOutOfMemory". A system of seventeen bodies
/// with rocks, grass and trees needs several times that, so the pool is made eight times larger.</para>
/// <para>Interface: every image the interface shows (each part thumbnail once drawn, icons, font pages) keeps one
/// set of a pool of 1000. The editor's part list with every part unlocked draws more thumbnails than that and
/// the game stopped with "no sets remaining", so the pool is made eight times larger too.</para>
/// Descriptors cost the graphics card next to nothing.
/// <para>Must be installed before the game creates its renderer (StarMap's before-main hook).</para>
/// </summary>
internal static class DescriptorBudget
{
    private const int Stock = 512, Descriptors = 4096, InterfaceSets = 8192;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.FirstConstructor(typeof(ImGuiBackendVulkanImpl), c => c.GetParameters().Length == 1),
            prefix: new HarmonyMethod(typeof(DescriptorBudget), nameof(WidenInterface)));

        // Looked up by name: the type lives in the renderer's assembly, which this mod does not reference.
        var globals = AccessTools.TypeByName("RenderCore.Systems.RenderGlobals");
        var constructor = globals is null ? null : AccessTools.FirstConstructor(globals, c => c.GetParameters().Length == 1);
        if (constructor is null)
        {
            Log.Error("descriptor pool not found: a star system keeps the game's limit of about twenty kinds of ground clutter.");
            return;
        }
        harmony.Patch(constructor, transpiler: new HarmonyMethod(typeof(DescriptorBudget), nameof(Enlarge)));
    }

    private static void WidenInterface(ref ImGuiBackendVulkanImpl.CreateInfo info) =>
        info.DescriptorPoolSize = Math.Max(info.DescriptorPoolSize, InterfaceSets);

    /// <summary>The pool's size is a constant of the constructor, loaded once and used for every kind and for the set count.</summary>
    private static IEnumerable<CodeInstruction> Enlarge(IEnumerable<CodeInstruction> instructions)
    {
        int found = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldc_I4 && instruction.operand is int size && size == Stock)
            {
                instruction.operand = Descriptors;
                found++;
            }
            yield return instruction;
        }
        if (found != 1) Log.Error($"descriptor pool: its size was expected once in the renderer's constructor, found {found} time(s).");
    }
}
