using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KsaShared;

/// <summary>
/// The pointer over the vessel panel. While the mouse is on the panel the system's pointer gives way to one drawn
/// in the screen's ink, in the shape the player chose (<see cref="PanelOptions"/>); over something that answers a
/// click the shape closes on it, and closes further while the button is down. Where no panel draws a pointer of
/// its own, a region that answers a click only asks for the system's hand.
/// </summary>
internal static class PanelCursor
{
    /// <summary>The player's choice; whoever keeps it sets it.</summary>
    internal static PointerShape Shape = PointerShape.System;

    /// <summary>The panel drew its own pointer this frame.</summary>
    internal static bool Shown { get; private set; }

    private const float GlowSeconds = 0.28f;
    private const int Bloom = 44;
    // Where the spot has been, newest at head.
    private static readonly (float2 At, double When)[] Trail = new (float2, double)[32];
    private static int head;
    private static bool hot, arrows;
    private static float tight;

    /// <summary>Told by a region that answers a click, while the pointer is on it.</summary>
    internal static void Over(ImGuiMouseCursor shape = ImGuiMouseCursor.Hand)
    {
        hot = true;
        // A drag keeps the system's arrows, which say which way.
        arrows = shape != ImGuiMouseCursor.Hand;
        if (arrows || Shape == PointerShape.System) ImGui.SetMouseCursor(shape);
    }

    /// <summary>Draws the panel's own pointer, once the panel is drawn; <paramref name="inside"/> while the mouse is on it.</summary>
    internal static void Draw(bool inside, uint ink)
    {
        bool over = hot;
        Shown = inside && !arrows && Shape != PointerShape.System;
        hot = arrows = false;
        if (!Shown)
        {
            tight = 0;
            return;
        }
        ImGui.SetMouseCursor(ImGuiMouseCursor.None);
        // How far the shape has closed: open over nothing, most of the way on what answers a click, shut while pressed.
        float target = !over ? 0 : ImGui.IsMouseDown(ImGuiMouseButton.Left) ? 1 : 0.6f;
        tight += (target - tight) * MathF.Min(1, ImGui.GetIO().DeltaTime * 22);

        var list = ImGui.GetForegroundDrawList();
        var at = ImGui.GetMousePos();
        float unit = ImGuiHelper.InterfaceScale;
        if (Shape == PointerShape.Spot) Afterglow(list, at, ink, unit);
        Figure(list, at, Shape, tight, ink, unit);
    }

    /// <summary>Where the spot has just been, still glowing in a tail that thins out.</summary>
    private static void Afterglow(ImDrawListPtr list, float2 at, uint ink, float unit)
    {
        double now = ImGui.GetTime();
        if (Trail[head].At != at) Trail[head = (head + 1) % Trail.Length] = (at, now);
        for (int i = 0; i < Trail.Length - 1; i++)
        {
            var (to, when) = Trail[(head - i + Trail.Length) % Trail.Length];
            var (from, _) = Trail[(head - i - 1 + Trail.Length) % Trail.Length];
            float left = 1 - (float)(now - when) / GlowSeconds;
            // A jump is not a stroke: the tail does not bridge it.
            if (left <= 0 || (to - from).Length() > 90 * unit) break;
            left *= left;
            // Beads along the stroke, so the tail thins and dims smoothly however fast it was drawn.
            int beads = Math.Clamp((int)((to - from).Length() / (1.5f * unit)), 1, 40);
            for (int bead = 0; bead < beads; bead++)
                list.AddCircleFilled(from + (to - from) * ((bead + 0.5f) / beads), (0.6f + 2.2f * left) * unit, Paint.Fade(ink, 0.16f * left), 8);
        }
    }

    /// <summary>
    /// One shape at a point, <paramref name="tight"/> closed (0 over nothing, 0.6 on what answers a click, 1 pressed):
    /// the pointer itself, or its picture where the panel shows the shapes to pick from. The system's own is drawn
    /// as the plain white arrow it is.
    /// </summary>
    internal static void Figure(ImDrawListPtr list, float2 at, PointerShape shape, float tight, uint ink, float unit)
    {
        float2 Off(float x, float y) => at + new float2(x, y) * unit;
        // Dark under the ink, so it reads on a lit screen and on a pale case alike.
        foreach (var (colour, thick) in ((uint, float)[])[(Paint.Rgb(0x000000, 0.75f), 3.4f * unit), (ink, 1.5f * unit)])
            switch (shape)
            {
                case PointerShape.Spot:
                {
                    // A spot of lit phosphor, drawn in light alone: a white-hot point, its bloom, and a fine ring
                    // that closes on what answers a click.
                    if (colour != ink) break;
                    // A little shade under it: unseen on the dark glass, it keeps the point readable on the pale case.
                    list.AddCircleFilled(at, 4.5f * unit, Paint.Rgb(0x000000, 0.4f));
                    // The bloom: many faint discs, each a step too small to see, crowding toward the point.
                    for (int layer = 1; layer <= Bloom; layer++)
                        list.AddCircleFilled(at, (1.5f + 15 * MathF.Pow((float)layer / Bloom, 1.7f)) * unit, Paint.Fade(ink, 0.011f), 32);
                    list.AddCircleFilled(at, 2.3f * unit, ink);
                    list.AddCircleFilled(at, 1.1f * unit, Paint.Rgb(0xFFFFFF, 0.9f));
                    if (tight > 0.03f)
                    {
                        float ring = (14 - 6.5f * tight) * unit, lit = MathF.Min(1, tight * 1.8f);
                        list.AddCircle(at, ring, Paint.Fade(ink, 0.25f * lit), 32, 3 * unit);
                        list.AddCircle(at, ring, Paint.Fade(ink, lit), 32, 1 * unit);
                    }
                    break;
                }
                case PointerShape.Reticle:
                {
                    float ring = 9 - 4 * tight;
                    list.AddCircle(at, ring * unit, colour, 24, thick);
                    foreach (var (x, y) in Sides)
                        list.AddLine(Off(x * ring, y * ring), Off(x * (ring + 5), y * (ring + 5)), colour, thick);
                    list.AddCircleFilled(at, thick * 0.9f, colour);
                    break;
                }
                case PointerShape.Cross:
                {
                    float gap = 6 - 4.5f * tight;
                    foreach (var (x, y) in Sides)
                        list.AddLine(Off(x * gap, y * gap), Off(x * (gap + 8), y * (gap + 8)), colour, thick);
                    if (tight > 0.3f) list.AddCircleFilled(at, thick * 0.8f, colour);
                    break;
                }
                case PointerShape.Brackets:
                {
                    float half = 11 - 5 * tight;
                    foreach (var (x, y) in Corners)
                    {
                        list.AddLine(Off(x * half, y * half), Off(x * (half - 5), y * half), colour, thick);
                        list.AddLine(Off(x * half, y * half), Off(x * half, y * (half - 5)), colour, thick);
                    }
                    list.AddCircleFilled(at, thick * 0.8f, colour);
                    break;
                }
                case PointerShape.Arrow or PointerShape.System:
                {
                    // A head and a tail from the point; a ring closes on the point over what answers a click. The
                    // system's is the same arrow, white on black, and does not close.
                    bool plain = shape == PointerShape.System;
                    uint fill = plain ? (colour == ink ? Paint.Rgb(0xFFFFFF) : Paint.Rgb(0x000000)) : colour;
                    float2 tip = at, heel = Off(0, 16), wing = Off(11.5f, 11.4f);
                    float2 a = Off(4.2f, 12.4f), b = Off(6.8f, 11.4f), c = Off(9.6f, 17.8f), d = Off(7, 18.9f);
                    if (colour == ink)
                    {
                        list.AddTriangleFilled(tip, heel, wing, fill);
                        list.AddTriangleFilled(a, b, c, fill);
                        list.AddTriangleFilled(a, c, d, fill);
                    }
                    else
                        foreach (var (from, to) in ((float2, float2)[])[(tip, heel), (heel, wing), (wing, tip), (b, c), (c, d), (d, a)])
                            list.AddLine(from, to, fill, plain ? 2.4f * unit : thick);
                    if (!plain && tight > 0.05f) list.AddCircle(at, (12 - 6 * tight) * unit, Paint.Fade(colour, MathF.Min(1, tight * 1.7f)), 24, thick);
                    break;
                }
                case PointerShape.Dot:
                    list.AddCircleFilled(at, (3 + tight) * unit + thick * 0.5f, colour);
                    list.AddCircle(at, (10 - 4 * tight) * unit, Paint.Fade(colour, 0.45f + 0.55f * tight), 24, thick);
                    break;
            }
    }

    private static readonly (int X, int Y)[] Sides = [(-1, 0), (1, 0), (0, -1), (0, 1)], Corners = [(-1, -1), (1, -1), (1, 1), (-1, 1)];
}
