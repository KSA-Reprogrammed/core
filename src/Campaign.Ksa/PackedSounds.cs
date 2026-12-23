using Brutal.FmodApi;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// KSP's sounds as its install has them: each in a pack of FMOD's (.fsb) that holds one sound. The game opens such a
/// file but then plays the pack, which FMOD refuses: here it is given the sound inside.
/// </summary>
internal static class PackedSounds
{
    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(GameAudio), nameof(GameAudio.CreateFmodSound)), postfix: new HarmonyMethod(typeof(PackedSounds), nameof(Unpack)));

    private static void Unpack(SoundFileReference soundReference, ref Sound sound, bool __result)
    {
        if (!__result || sound.TryGetSubSound(0, out Sound inside) != Result.Ok) return;   // refused for a plain sound
        sound = inside;
        soundReference.LoopData?.Apply(sound);
    }
}
