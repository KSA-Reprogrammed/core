using Brutal.ImGuiApi;
using KSA;

namespace Vab.Ksa;

/// <summary>
/// What is heard inside the space center's buildings, as KSP1 has it: the research building,
/// Mission Control and the Astronaut Complex each loop their own theme; the two halls loop their ambience under a playlist of construction
/// music, one piece after another at random. The game's own music gives way over half a second on the way in and
/// comes back on the way out. The sounds are those of content/ksc-sounds.xml; one that is not installed is not
/// played, and a building with nothing installed leaves the game's music alone. A building is added by one line here
/// and its sounds there.
/// </summary>
internal static class KscMusic
{
    private static readonly string[] Construction =
        ["KsaReprogrammed.Construction.1", "KsaReprogrammed.Construction.2", "KsaReprogrammed.Construction.3", "KsaReprogrammed.Construction.4", "KsaReprogrammed.Construction.5", "KsaReprogrammed.Construction.6"];

    /// <summary>By the building's id: what loops there, and the playlist over it if any.</summary>
    private static readonly Dictionary<string, (string Loop, string[] Playlist)> Places = new()
    {
        ["vab"] = ("KsaReprogrammed.Ambience.Vab", Construction),
        ["sph"] = ("KsaReprogrammed.Ambience.Sph", Construction),
        ["rnd"] = ("KsaReprogrammed.Music.Research", []),
        ["mission"] = ("KsaReprogrammed.Music.Mission", []),
        ["astronaut"] = ("KsaReprogrammed.Music.Astronaut", []),
    };

    private const float CrossfadeSeconds = 0.5f, BetweenPieces = 1f;
    private static readonly Random Chance = new();
    private static string? place;
    private static IChannel? loop, piece;
    private static float gameMusic = 1f, sincePiece;
    private static int frame = -1, last = -1;

    /// <summary>Once a frame, from wherever the space center runs: the building the player is inside, or none.</summary>
    internal static void Tick(string? inside)
    {
        int now = ImGui.GetFrameCount();
        if (now == frame) return;
        frame = now;
        float dt = (float)Math.Clamp(Program.GetPlayerDeltaTime(), 0.0, 0.1);
        if (inside != null && !Places.ContainsKey(inside)) inside = null;
        if (inside != place)
        {
            loop?.Stop();
            piece?.Stop();
            (loop, piece, place, sincePiece) = (null, null, inside, BetweenPieces);
            if (inside != null) loop = Play(Places[inside].Loop);
        }
        sincePiece += dt;
        if (place != null && Places[place].Playlist is { Length: > 0 } list && piece?.IsPlaying() != true && sincePiece >= BetweenPieces)
        {
            // Not the same piece twice running.
            int next = Chance.Next(list.Length);
            if (next == last && list.Length > 1) next = (next + 1) % list.Length;
            (piece, last, sincePiece) = (Play(list[next]), next, 0f);
        }

        // The game's own music under it: down to nothing inside, back up outside. Left alone when it is all there is.
        float target = loop != null || piece != null ? 0f : 1f;
        if (gameMusic == target && target == 1f) return;
        gameMusic = target > gameMusic ? MathF.Min(target, gameMusic + dt / CrossfadeSeconds) : MathF.Max(target, gameMusic - dt / CrossfadeSeconds);
        Quieten(MusicPlayer.CurrentChannel);
        Quieten(MusicPlayer.NextChannel);
    }

    private static void Quieten(IChannel? channel)
    {
        if (channel is null) return;
        channel.VolumeMultiplier = gameMusic;
        channel.UpdateVolume();
    }

    private static IChannel? Play(string id)
    {
        if (!ModLibrary.TryGet(id, out SoundReference? sound) || sound is null) return null;
        GameAudio.PlaySound(sound, out IChannel? channel);
        return channel;
    }
}
