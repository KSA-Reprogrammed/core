using Brutal.ImGuiApi;
using Campaign.Core.Milestones;

namespace Campaign.Ksa.Milestones;

/// <summary>Original instrument and portrait drawings in a 98 by 88 monitor.</summary>
internal static class ToastDisplay
{
    /// <summary>A record's instrument at a share of its last mark, for the Milestones board.</summary>
    internal static void DrawRecord(Paint p, MilestoneKind kind, float progress)
    {
        p.Clip(0, 0, 98, 88);
        try
        {
            p.Box(0, 0, 98, 88, Paint.Rgb(0x10161E));
            Record(p, kind, 1, progress);
        }
        finally { p.Unclip(); }
    }

    /// <summary>The toast's monitor: a record's instrument rising to its mark, a crew portrait, or a signal.</summary>
    internal static void Draw(Paint p, MilestoneKind kind, float alpha, float seconds)
    {
        p.Clip(0, 0, 98, 88);
        try
        {
            p.Box(0, 0, 98, 88, Paint.Rgb(0x10161E, alpha));
            if (kind.IsRecord()) Record(p, kind, alpha, 1 - MathF.Pow(1 - Math.Clamp(seconds / 0.85f, 0, 1), 3));
            else if (kind is MilestoneKind.ReachSpace or MilestoneKind.FirstLaunch or MilestoneKind.Science or MilestoneKind.Orbit)
                Crew(p, alpha, seconds);
            else Signal(p, alpha, seconds);
            for (int i = 1; i < 88; i += 3)
                p.Line(0, i, 98, i, Paint.Rgb(0x020817, 0.13f * alpha));
            p.Frame(0, 0, 98, 88, Paint.Rgb(0x121219, alpha), 5, 3);
        }
        finally { p.Unclip(); }
    }

    private static void Record(Paint p, MilestoneKind kind, float alpha, float progress)
    {
        uint Ink(uint rgb) => Paint.Rgb(rgb, alpha);
        switch (kind)
        {
            case MilestoneKind.AltitudeRecord:
                Altimeter(p, alpha, progress);
                break;
            case MilestoneKind.SpeedRecord:
                Speedometer(p, alpha, progress);
                break;
            case MilestoneKind.DepthRecord:
                p.Fade(0, 10, 98, 78, Ink(0x187EAA), Ink(0x07192B));
                for (int i = 0; i < 10; i++) p.Line(7, 11 + i * 8, i % 3 == 0 ? 23 : 15, 11 + i * 8, Ink(0xBCE7F4), 2);
                float depth = 14 + progress * 60;
                p.Line(56, 0, 56, depth, Ink(0xE2E9F1), 2);
                p.Box(40, depth - 7, 32, 14, Ink(0xFFAB37), 7);
                p.Dot(62, depth, 4, Ink(0x183540));
                break;
            default:
                // Distance: a trip's arc over the planet.
                p.Dot(49, 46, 34, Ink(0x1767A7));
                p.Ring(49, 46, 34, Ink(0x69D7FF), 2);
                p.Arc(49, 46, 27, 24, 156, Ink(0x77BE5A), 8);
                p.Line(12, 57, 86, 35, Ink(0xF5F7FF), 2);
                p.Dot(12, 57, 4, Ink(0xFFFFFF));
                p.Dot(12 + 74 * progress, 57 - 22 * progress, 6, Ink(0xFF922D));
                break;
        }
    }

    private static void Altimeter(Paint p, float alpha, float rise)
    {
        uint Ink(uint rgb) => Paint.Rgb(rgb, alpha);
        p.Fade(0, 0, 98, 74, Ink(0x050A17), Ink(0x2C70C3));
        for (int i = 0; i < 16; i++) p.Dot(8 + i * 31 % 86, 4 + i * 17 % 42, 0.8f, Ink(0xD6E4FF));
        p.Dot(57, 178, 126, Ink(0x2879BE));
        p.Dot(57, 178, 121, Ink(0x50C7FC));
        p.Dot(57, 178, 117, Ink(0xD6F8FF));
        p.Dot(57, 178, 114, Ink(0x1767A7));
        p.List.AddQuadFilled(p.Pixel(24, 73), p.Pixel(52, 65), p.Pixel(76, 72), p.Pixel(49, 80), Ink(0x7FC44A));
        p.Dot(42, 77, 7, Ink(0x7FC44A));
        p.Line(10, 7, 10, 81, Ink(0xFFFFFF), 2);
        for (int i = 0; i <= 12; i++)
            p.Line(10, 8 + i * 6, i % 3 == 0 ? 21 : 16, 8 + i * 6, Ink(0xEDF8FF), 1.6f);
        float y = 55 - 32 * rise;
        p.List.AddTriangleFilled(p.Pixel(9, y - 5), p.Pixel(34, y), p.Pixel(9, y + 5), Ink(0xFF982A));
        p.List.AddTriangleFilled(p.Pixel(51, y + 6), p.Pixel(63, y + 6), p.Pixel(57, y + 30), Ink(0xFFA339));
        p.List.AddTriangleFilled(p.Pixel(53, y + 6), p.Pixel(61, y + 6), p.Pixel(57, y + 21), Ink(0xFFFFDD));
        p.List.AddQuadFilled(p.Pixel(53, y - 10), p.Pixel(61, y - 10), p.Pixel(68, y + 6), p.Pixel(46, y + 6), Ink(0xF5F7FF));
        p.Box(47, y + 6, 20, 3, Ink(0x343340));
        p.Dot(57, y - 3, 3, Ink(0x263953));
    }

    private static void Speedometer(Paint p, float alpha, float rise)
    {
        uint Ink(uint rgb) => Paint.Rgb(rgb, alpha);
        p.Ring(49, 46, 39, Ink(0x393E4E), 5);
        p.Arc(49, 46, 39, -36, 16, Ink(0xF46C3F), 5);
        p.Arc(49, 46, 39, 18, 216, Ink(0x58CAF3), 5);
        for (int i = 0; i <= 24; i++)
        {
            float t = (216 - i * 10.5f) * MathF.PI / 180;
            float dx = MathF.Cos(t), dy = -MathF.Sin(t);
            float r = i % 4 == 0 ? 26 : 31;
            p.Line(49 + dx * r, 46 + dy * r, 49 + dx * 34, 46 + dy * 34, Ink(0xF2F5FB), 2);
        }
        float angle = (216 - rise * 224) * MathF.PI / 180;
        p.Line(49, 46, 49 + MathF.Cos(angle) * 34, 46 - MathF.Sin(angle) * 34, Ink(0xFF9235), 4);
        p.Dot(49, 46, 6, Ink(0xEEEEF1));
        p.Text(49, 58, 16, Ink(0xBBD8F7), "m/s", align: 0.5f);
    }

    private static void Crew(Paint p, float alpha, float seconds)
    {
        uint Ink(uint rgb) => Paint.Rgb(rgb, alpha);
        p.Fade(0, 0, 98, 88, Ink(0x1B353F), Ink(0x517682));
        p.Dot(49, 49, 47, Ink(0xCFD2CC));
        p.Arc(49, 49, 43, 61, 119, Ink(0xE9762C), 7);
        p.Box(2, 33, 94, 31, Ink(0xA1A7AA), 6);
        p.Dot(49, 49, 41, Ink(0x333C48));
        p.Dot(49, 49, 37, Ink(0x162633));
        uint fur = Ink(0xB0A59A), stripe = Ink(0x665E5F), cream = Ink(0xF6E5CB);
        bool blink = seconds % 3.2f is > 1.65f and < 1.79f;
        for (int side = -1; side <= 1; side += 2)
        {
            p.List.AddTriangleFilled(p.Pixel(49 + side * 29, 43), p.Pixel(49 + side * 24, 16), p.Pixel(49 + side * 5, 34), fur);
            p.List.AddTriangleFilled(p.Pixel(49 + side * 25, 38), p.Pixel(49 + side * 22, 23), p.Pixel(49 + side * 11, 34), Ink(0xCC8678));
        }
        p.Box(19, 28, 60, 47, fur, 21);
        for (int i = -1; i <= 1; i++)
            p.List.AddTriangleFilled(p.Pixel(45 + i * 9, 28), p.Pixel(53 + i * 9, 28), p.Pixel(49 + i * 7, i == 0 ? 41 : 36), stripe);
        p.Dot(49, 66, 6, Ink(0x422D30));
        for (int side = -1; side <= 1; side += 2)
        {
            float x = 49 + side * 13;
            if (blink) p.Line(x - 7, 48, x + 7, 48, stripe, 3);
            else
            {
                p.Dot(x, 47, 10, stripe);
                p.Dot(x, 47, 9, Ink(0xF1D675));
                p.Dot(x + 1, 46, 7, Ink(0x181821));
                p.Dot(x + 3, 43, 2.4f, Ink(0xFFFFFF));
            }
            p.Dot(49 + side * 6, 61, 8, cream);
            for (int i = 0; i < 3; i++)
                p.Line(49 + side * 11, 60 + i * 2, 49 + side * 32, 55 + i * 6, cream);
            float paw = 49 + side * 26;
            p.Dot(paw, 82, 13, cream);
            p.Dot(paw, 83, 6, Ink(0xC58177));
            for (int i = -1; i <= 1; i++) p.Dot(paw + i * 6, 74 + Math.Abs(i) * 2, 2.4f, Ink(0xC58177));
        }
        p.List.AddTriangleFilled(p.Pixel(44, 56), p.Pixel(54, 56), p.Pixel(49, 61), Ink(0x834A48));
        p.Arc(49, 49, 36, 115, 148, Paint.Rgb(0xFFFFFF, 0.48f * alpha), 3);
    }

    private static void Signal(Paint p, float alpha, float seconds)
    {
        for (int i = 0; i < 15; i++)
        {
            float length = 6 + 45 * MathF.Abs(MathF.Sin(i * 0.62f + seconds * 3)) * MathF.Sin(i * MathF.PI / 14);
            p.Box(5 + i * 6, 44 - length / 2, 4, length, Paint.Rgb(0x8AD971, alpha));
        }
    }
}
