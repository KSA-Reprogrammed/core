using HarmonyLib;

namespace Campaign.Ksa;

/// <summary>
/// Room in the profiler's table of names. The game's profiler keeps, for its memory graphs, one entry for every
/// name a texture or a buffer on the graphics card was given, in a table of 4096 that cannot grow; and every
/// part's thumbnail has a name of its own ("Thumbnail_" and the part), as has every texture file (its path). A
/// table that is full does not stop the loading, but the first of the game's own entries made after that does,
/// wherever it is ("Profiler tag capacity (4096) exceeded": opening the pause menu, with some two thousand parts
/// ported; 1328 parts took 2919 places). So all thumbnails go under one name and all that is ported under
/// another, and once the table is nearly full whatever is new goes under a third: the game's own late entries
/// always find room. Only the profiler's memory graph is the poorer for it: one line for each of the three.
/// <para>Must be installed before the game creates its renderer (StarMap's before-main hook).</para>
/// </summary>
internal static class ProfilerRoom
{
    /// <summary>The names thumbnails and everything ported go under, and the one for what comes when the table is nearly full.</summary>
    internal const string Thumbnails = "Part thumbnails", Shared = "Ported KSP parts", Late = "Other (table nearly full)";

    // Places kept free for the game's own entries.
    private const int Kept = 256;
    private static Func<int>? _count;
    private static int _most = int.MaxValue;

    internal static void Install(Harmony harmony)
    {
        // Looked up by name: the type lives in the renderer's assembly, which this mod does not reference.
        var profiler = AccessTools.TypeByName("KSA.Profiler");
        var named = profiler is null ? null : AccessTools.Method(profiler, "GetOrRegisterTag", [typeof(string)]);
        if (named is null || AccessTools.PropertyGetter(profiler, "TagCount") is not { } count || AccessTools.Field(profiler, "MAX_TAGS")?.GetRawConstantValue() is not int most)
        {
            Log.Error("profiler names not found: with some thousands of ported parts this game version may stop on its pause menu.");
            return;
        }
        (_count, _most) = (AccessTools.MethodDelegate<Func<int>>(count), most - Kept);
        harmony.Patch(named, prefix: new HarmonyMethod(typeof(ProfilerRoom), nameof(Fold)));
    }

    private static void Fold(ref string name)
    {
        if (name.StartsWith("Thumbnail_", StringComparison.Ordinal)) name = Thumbnails;
        else if (name.Contains("/ported/", StringComparison.Ordinal) || name.Contains(@"\ported\", StringComparison.Ordinal)) name = Shared;
        else if (name.Length > 0 && name != Late && _count!() >= _most) name = Late;
    }
}
