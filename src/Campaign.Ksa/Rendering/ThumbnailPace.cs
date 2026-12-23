using HarmonyLib;
using KSA;
using KSA.Rendering;

namespace Campaign.Ksa;

/// <summary>
/// The game draws and presents a frame of its loading screen after every part it prepares a thumbnail for: with a
/// thousand parts, a thousand frames, which is most of what that stage takes. Here the loading screen is drawn once
/// in <see cref="Every"/> parts while thumbnails are prepared. Taken out, the game does as it did.
/// </summary>
internal static class ThumbnailPace
{
    private const int Every = 64;
    private static bool preparing;
    private static int frames;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(ThumbnailCreator), nameof(ThumbnailCreator.PreparePartThumbnails)),
            prefix: new HarmonyMethod(typeof(ThumbnailPace), nameof(Begin)), finalizer: new HarmonyMethod(typeof(ThumbnailPace), nameof(End)));
        harmony.Patch(AccessTools.Method(typeof(Loading), nameof(Loading.OnFrame)), prefix: new HarmonyMethod(typeof(ThumbnailPace), nameof(BeforeFrame)));
    }

    private static void Begin() => (preparing, frames) = (true, 0);
    private static void End() => preparing = false;
    private static bool BeforeFrame() => !preparing || frames++ % Every == 0;
}
