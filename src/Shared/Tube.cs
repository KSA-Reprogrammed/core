using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KsaShared;

/// <summary>
/// What a picture tube does to its picture. Everything drawn between <see cref="Begin"/> and <see cref="End"/> is
/// then moved and tinted point by point: the glass bulges, the picture hums sideways, a refresh band rolls down it,
/// it flickers, now and then a band tears, and a change of page collapses to a line and opens again.
/// <see cref="Effects"/> turns that down: still, only the bulge is left; flat, nothing is.
/// </summary>
internal static class Tube
{
    private const float Bulge = 0.042f;
    /// <summary>How much of this the player wants; set by the skin before it starts a picture.</summary>
    internal static ScreenEffects Effects = ScreenEffects.Full;
    private static bool bent;
    private static float2 centre, half;
    private static double tearAt = 4;
    private static float tearY, tearShift;

    /// <summary>Starts a picture on glass centred at <paramref name="middle"/> (pixels). Returns the mark to hand to <see cref="End"/>.</summary>
    internal static int Begin(ImDrawListPtr list, float2 middle, float2 halfSize)
    {
        (bent, centre, half) = (Effects != ScreenEffects.Flat, middle, halfSize);
        return list.VtxBuffer.Count;
    }

    /// <summary>A picture is being drawn that <see cref="End"/> will bend.</summary>
    internal static bool Bending => bent;

    /// <summary>Where the bulge of the glass puts a point: the edges pulled in, the corners most.</summary>
    internal static float2 Bent(float2 at)
    {
        if (!bent) return at;
        float nx = (at.X - centre.X) / half.X, ny = (at.Y - centre.Y) / half.Y;
        float pull = (1 - Bulge * (nx * nx + ny * ny)) * (1 + Bulge * 0.9f);
        return new float2(centre.X + (at.X - centre.X) * pull, centre.Y + (at.Y - centre.Y) * pull);
    }

    /// <param name="sinceSwitch">Seconds since the page last changed.</param>
    internal static void End(ImDrawListPtr list, int mark, float unit, float sinceSwitch)
    {
        if (!bent) return;
        bool moving = Effects == ScreenEffects.Full;
        if (!moving) sinceSwitch = 1;
        float time = (float)ImGui.GetTime();
        // A tear: every few seconds, for a few frames, one band of the picture slips sideways.
        if (time > tearAt + 0.12)
        {
            tearAt = time + 3 + Random.Shared.NextDouble() * 6;
            tearY = centre.Y + (Random.Shared.NextSingle() * 2 - 1) * half.Y * 0.9f;
            tearShift = (Random.Shared.NextSingle() * 2 - 1) * 9 * unit;
        }
        bool tearing = moving && time >= tearAt;
        float opening = Math.Clamp(sinceSwitch / 0.28f, 0, 1);
        // Opening: first a bright line across, then full height.
        float tall = opening >= 1 ? 1 : MathF.Max(0.012f, MathF.Pow(Math.Clamp((opening - 0.25f) / 0.75f, 0, 1), 2));
        float wide = opening >= 1 ? 1 : Math.Clamp(opening / 0.25f, 0.05f, 1);
        float flicker = moving ? 0.94f + 0.04f * MathF.Sin(time * 61) + 0.02f * MathF.Sin(time * 13.7f) + (1 - opening) * 0.8f : 1;
        float roll = centre.Y - half.Y + time * 0.11f % 1 * half.Y * 2.6f - half.Y * 0.3f;

        var points = list.VtxBuffer.Span;
        for (int i = mark; i < points.Length; i++)
        {
            ref var point = ref points[i];
            float x = centre.X + (point.pos.X - centre.X) * wide, y = centre.Y + (point.pos.Y - centre.Y) * tall;
            // Mains hum: the picture leans a little, in slow waves down the glass.
            if (moving) x += MathF.Sin(y / unit * 0.045f + time * 2.3f) * 0.7f * unit;
            if (tearing && MathF.Abs(y - tearY) < 16 * unit) x += tearShift;
            point.pos = Bent(new float2(x, y));

            // Flicker, and the refresh band rolling down: brighter where it passes.
            if (!moving) continue;
            point.col = Lit(point.col, flicker + MathF.Max(0, 1 - MathF.Abs(y - roll) / (half.Y * 0.16f)) * 0.22f);
        }
        bent = false;
    }

    /// <summary>
    /// Squeezes what was drawn since <paramref name="mark"/> toward the corner <paramref name="from"/> (pixels), to
    /// the shares <paramref name="to"/> of its width and height, brighter as it thins: the picture collapsing into
    /// a line, as a tube's does. Call it before <see cref="End"/>, which then bends the squeezed picture with the rest.
    /// </summary>
    internal static void Squeeze(ImDrawListPtr list, int mark, float2 from, float2 to)
    {
        if (to.X >= 1 && to.Y >= 1) return;
        float light = Effects == ScreenEffects.Flat ? 1 : 1 + (1 - to.Y) * 0.7f;
        var points = list.VtxBuffer.Span;
        for (int i = mark; i < points.Length; i++)
        {
            ref var point = ref points[i];
            point.pos = new float2(from.X + (point.pos.X - from.X) * to.X, from.Y + (point.pos.Y - from.Y) * to.Y);
            point.col = Lit(point.col, light);
        }
    }

    /// <summary>A colour brighter (or dimmer) by a factor, each gun at most full; its alpha kept.</summary>
    private static uint Lit(uint colour, float light)
    {
        uint r = Math.Min(255, (uint)((colour & 0xFF) * light)), g = Math.Min(255, (uint)((colour >> 8 & 0xFF) * light)),
            b = Math.Min(255, (uint)((colour >> 16 & 0xFF) * light));
        return colour & 0xFF000000 | b << 16 | g << 8 | r;
    }
}
