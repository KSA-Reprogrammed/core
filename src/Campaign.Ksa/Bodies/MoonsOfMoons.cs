using System.Reflection.Emit;
using System.Runtime.InteropServices;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Terrain for a moon of a moon (Tal around Wal around Urlum). Each frame the game hands its shaders one list of
/// bodies: the planet the camera is near and that planet's own moons. A body further down is not in the list, its
/// terrain is drawn with the planet's place, size and spin, and nothing of it shows but a flat disc. The list is
/// filled from the planet's Children; here it is filled from everything below the planet, nearest levels first.
/// </summary>
internal static class MoonsOfMoons
{
    private static readonly CopyOnWriteList<IOrbiter> Below = new();
    private static readonly AccessTools.FieldRef<CopyOnWriteList<IOrbiter>, IOrbiter[]> Items =
        AccessTools.FieldRefAccess<CopyOnWriteList<IOrbiter>, IOrbiter[]>("_items");
    private static readonly List<IOrbiter> Walk = new();

    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(Program), nameof(Program.UpdateShaderData), [typeof(double), typeof(IViewport)]),
            transpiler: new HarmonyMethod(typeof(MoonsOfMoons), nameof(WholeFamily)));

    private static IEnumerable<CodeInstruction> WholeFamily(IEnumerable<CodeInstruction> instructions)
    {
        var children = AccessTools.Field(typeof(Celestial), nameof(Celestial.Children));
        var code = instructions.ToList();
        var reads = code.Where(c => c.LoadsField(children)).ToList();
        if (reads.Count != 1)
        {
            Log.Error($"moons of moons: the body list was expected to read a planet's children once, found {reads.Count} time(s); a moon of a moon keeps no terrain.");
            return code;
        }
        reads[0].opcode = OpCodes.Call;
        reads[0].operand = AccessTools.Method(typeof(MoonsOfMoons), nameof(Family));
        return code;
    }

    /// <summary>The planet's moons, then theirs, and so on. The planet's own list when no moon has one (no copy).</summary>
    private static CopyOnWriteList<IOrbiter> Family(Celestial planet)
    {
        var moons = planet.Children;
        bool deeper = false;
        foreach (var moon in moons)
            if (moon is Celestial { Children.Count: > 0 }) { deeper = true; break; }
        if (!deeper) return moons;
        Walk.Clear();
        Walk.AddRange(moons.AsSpan());
        for (int i = 0; i < Walk.Count; i++)
            if (Walk[i] is Celestial body) Walk.AddRange(body.Children.AsSpan());
        // The game's list copies itself at every change: it is given a new array only when the family changed.
        if (!Items(Below).AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(Walk))) Items(Below) = Walk.ToArray();
        return Below;
    }
}
