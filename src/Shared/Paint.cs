using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KsaShared;

/// <summary>
/// Draws a custom panel in its own units: every coordinate is multiplied by one scale and offset by the window's
/// corner, so a skin is written once at its design size.
/// </summary>
internal readonly ref struct Paint(ImDrawListPtr list, float2 origin, float unit, float fontRatio)
{
    private readonly ImDrawListPtr list = list;
    private readonly float2 origin = origin;
    private readonly float unit = unit, fontRatio = fontRatio;

    /// <summary>0xRRGGBB to the packed colour the draw list takes.</summary>
    internal static uint Rgb(uint rgb, float alpha = 1) =>
        (uint)(Math.Clamp(alpha, 0, 1) * 255) << 24 | (rgb & 0xFF) << 16 | rgb & 0xFF00 | rgb >> 16 & 0xFF;

    /// <summary>A colour at another strength.</summary>
    internal static uint Fade(uint colour, float alpha) => colour & 0x00FFFFFF | (uint)(Math.Clamp(alpha, 0, 1) * 255) << 24;

    /// <summary>The typeface text is set in until it is taken off again (<see cref="Faces"/>); the game's own when null.</summary>
    internal static ImFontPtr? Face;

    /// <summary>Lit text wears its halo; off on a screen set flat.</summary>
    internal static bool Glow = true;

    /// <summary>The same panel, everything a little lower.</summary>
    internal Paint Down(float by) => new(list, origin + new float2(0, by * unit), unit, fontRatio);

    internal ImDrawListPtr List => list;
    internal float Unit => unit;

    /// <summary>A panel position in screen pixels.</summary>
    internal float2 Pixel(float x, float y) => origin + new float2(x * unit, y * unit);

    internal float MouseX => (ImGui.GetMousePos().X - origin.X) / unit;
    internal float MouseY => (ImGui.GetMousePos().Y - origin.Y) / unit;

    internal void Box(float x, float y, float w, float h, uint colour, float round = 0)
    {
        if (w <= 0 || h <= 0) return;
        if (Tube.Bending && w > 2 * Piece && h * 3 <= w)
        {
            // A long band on a bent tube: one mesh, so that it curves with the lines and the text around it (Band).
            // Off the tube a box is just a box.
            Band(x, y, w, h, round, colour);
            return;
        }
        // ImGui draws a square-cornered fill without smoothing its edges; bent by the tube, they staircase. A half
        // pixel of rounding, too little to see, takes the smoothed path. Specks of snow stay crisp.
        float corner = round * unit;
        if (corner < 0.5f && MathF.Min(w, h) * unit >= 2) corner = 0.5f;
        var min = Pixel(x, y);
        list.AddRectFilled(in min, Pixel(x + w, y + h), colour, corner, ImDrawFlags.None);
    }

    /// <summary>
    /// A long band as one mesh, for a bent tube: a strip of quads from its top edge down to its bottom one, its
    /// rounded ends in steps, smoothed all round as ImGui smooths a fill (half a pixel in, half out). The bend moves
    /// points only: a filled rectangle has just its corners to bend, a fill fanned from one corner folds over itself
    /// where the bend hollows it, a thick stroke has square ends, and boxes laid side by side show their seams.
    /// </summary>
    private void Band(float x, float y, float w, float h, float round, uint colour)
    {
        // Columns across: the left end's steps, the straight run cut into pieces, the right end's steps. The
        // rounding stops a hair short of half the height, so that each column's top and bottom stay apart.
        round = round * unit >= 0.5f ? MathF.Min(round, h / 2 - 0.01f) : 0;
        int steps = round > 0 ? Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(round * unit) * 1.6f), 2, 12) : 0;
        int pieces = Math.Clamp((int)(w / Piece) + 1, 2, 16), columns = 2 * steps + pieces + 1, count = 2 * columns;
        // Around it clockwise: the top edge left to right, then the bottom one back.
        Span<float2> loop = stackalloc float2[count];
        for (int i = 0; i < columns; i++)
        {
            int end = Math.Min(i, columns - 1 - i);
            float across, rise = 0;
            if (end <= steps)
            {
                float angle = steps == 0 ? 0 : MathF.PI / 2 * end / steps;
                (across, rise) = (round * (1 - MathF.Cos(angle)), round * (1 - MathF.Sin(angle)));
                if (end != i) across = w - across;
            }
            else across = round + (w - 2 * round) * (i - steps) / pieces;
            loop[i] = Pixel(x + across, y + rise);
            loop[count - 1 - i] = Pixel(x + across, y + h - rise);
        }

        var list = this.list;
        list.PrimReserve(3 * (count - 2) + 6 * count, 2 * count);
        uint first = list._VtxCurrentIdx, clear = colour & 0x00FFFFFF;
        var white = ImGui.GetFontTexUvWhitePixel();
        for (int k = 0; k < count; k++)
        {
            // Out along the mean of the two edges' normals, further at a sharp corner, as ImGui reaches.
            float2 at = loop[k], one = Outward(loop[(k + count - 1) % count], at), two = Outward(at, loop[(k + 1) % count]);
            float mx = (one.X + two.X) / 2, my = (one.Y + two.Y) / 2, reach = 0.5f * MathF.Min(1 / MathF.Max(mx * mx + my * my, 1e-6f), 100);
            list.PrimWriteVtx(new float2(at.X - mx * reach, at.Y - my * reach), white, colour);
            list.PrimWriteVtx(new float2(at.X + mx * reach, at.Y + my * reach), white, clear);
        }
        // The fill: quads between neighbouring columns, a column being the loop's i and count - 1 - i.
        for (int i = 0; i < columns - 1; i++)
            Quad(list, first + 2 * (uint)i, first + 2 * (uint)(i + 1), first + 2 * (uint)(count - 2 - i), first + 2 * (uint)(count - 1 - i));
        // The smoothing: from each edge to its fading copy outside.
        for (int k = 0; k < count; k++)
        {
            uint inner = first + 2 * (uint)k, next = first + 2 * (uint)((k + 1) % count);
            Quad(list, inner, next, next + 1, inner + 1);
        }

        static float2 Outward(float2 from, float2 to)
        {
            float dx = to.X - from.X, dy = to.Y - from.Y, length = MathF.Sqrt(dx * dx + dy * dy);
            return length > 1e-6f ? new float2(dy / length, -dx / length) : default;
        }

        static void Quad(ImDrawListPtr list, uint a, uint b, uint c, uint d)
        {
            foreach (uint corner in (ReadOnlySpan<uint>)[a, b, c, a, c, d]) list.PrimWriteIdx((ushort)corner);
        }
    }

    internal void Frame(float x, float y, float w, float h, uint colour, float round = 0, float thick = 1)
    {
        if (w <= Piece && h <= Piece)
        {
            var min = Pixel(x, y);
            var max = Pixel(x + w, y + h);
            list.AddRect(in min, in max, colour, round * unit, ImDrawFlags.None, MathF.Max(1, thick * unit));
            return;
        }
        // Strokes sit on the edge as AddRect's do: half a pixel in.
        float inset = 0.5f / unit;
        Outline(x + inset, y + inset, w - 2 * inset, h - 2 * inset, round);
        list.PathStroke(colour, ImDrawFlags.Closed, MathF.Max(1, thick * unit));
    }

    // How long a straight run may be before it is cut, so that a bent tube curves it (as Line does).
    private const float Piece = 70;

    /// <summary>
    /// A rounded rectangle's edge as a path, clockwise from its top left corner, its long sides cut into short
    /// pieces: on a bent tube it curves with the lines and the text around it, where AddRect's stays straight.
    /// </summary>
    private void Outline(float x, float y, float w, float h, float round)
    {
        round = MathF.Min(round, MathF.Min(w, h) / 2);
        float r = round * unit;
        list.PathArcTo(Pixel(x + round, y + round), r, MathF.PI, MathF.PI * 1.5f, 0);
        Side(x + round, y, x + w - round, y);
        list.PathArcTo(Pixel(x + w - round, y + round), r, MathF.PI * 1.5f, MathF.PI * 2, 0);
        Side(x + w, y + round, x + w, y + h - round);
        list.PathArcTo(Pixel(x + w - round, y + h - round), r, 0, MathF.PI * 0.5f, 0);
        Side(x + w - round, y + h, x + round, y + h);
        list.PathArcTo(Pixel(x + round, y + h - round), r, MathF.PI * 0.5f, MathF.PI, 0);
        Side(x, y + h - round, x, y + round);
    }

    /// <summary>The points between a path's corners along one straight side.</summary>
    private void Side(float x1, float y1, float x2, float y2)
    {
        int pieces = Math.Clamp((int)((MathF.Abs(x2 - x1) + MathF.Abs(y2 - y1)) / Piece), 1, 16);
        for (int i = 1; i < pieces; i++) list.PathLineTo(Pixel(x1 + (x2 - x1) * i / pieces, y1 + (y2 - y1) * i / pieces));
    }

    /// <summary>A line, cut into short pieces when long so that a bent tube can curve it.</summary>
    internal void Line(float x1, float y1, float x2, float y2, uint colour, float thick = 1)
    {
        int pieces = Math.Clamp((int)((MathF.Abs(x2 - x1) + MathF.Abs(y2 - y1)) / 70), 1, 16);
        float width = MathF.Max(1, thick * unit);
        for (int i = 0; i < pieces; i++)
        {
            float a = (float)i / pieces, b = (float)(i + 1) / pieces;
            list.AddLine(Pixel(x1 + (x2 - x1) * a, y1 + (y2 - y1) * a), Pixel(x1 + (x2 - x1) * b, y1 + (y2 - y1) * b), colour, width);
        }
    }

    /// <summary>A dashed line; <paramref name="shift"/> slides the dashes along it, for things that flow.</summary>
    internal void Dash(float x1, float y1, float x2, float y2, uint colour, float thick = 1, float dash = 6, float gap = 6, float shift = 0)
    {
        float dx = x2 - x1, dy = y2 - y1, length = MathF.Sqrt(dx * dx + dy * dy), step = dash + gap;
        if (length < 0.5f) return;
        float width = MathF.Max(1, thick * unit);
        shift = (shift % step + step) % step;
        for (float at = shift - step; at < length; at += step)
        {
            float a = MathF.Max(0, at) / length, b = MathF.Min(length, at + dash) / length;
            if (b > a) list.AddLine(Pixel(x1 + dx * a, y1 + dy * a), Pixel(x1 + dx * b, y1 + dy * b), colour, width);
        }
    }

    internal void Dot(float x, float y, float radius, uint colour) => list.AddCircleFilled(Pixel(x, y), radius * unit, colour);

    /// <summary>A filled triangle; its corners clockwise on the screen, or its edges are not smoothed.</summary>
    internal void Triangle(float x1, float y1, float x2, float y2, float x3, float y3, uint colour) =>
        list.AddTriangleFilled(Pixel(x1, y1), Pixel(x2, y2), Pixel(x3, y3), colour);

    internal void Ring(float x, float y, float radius, uint colour, float thick = 1) =>
        Frame(x - radius, y - radius, radius * 2, radius * 2, colour, radius, thick);

    /// <summary>Part of a circle's edge, drawn as a band. Angles in degrees: 0 points right, 90 up.</summary>
    internal void Arc(float x, float y, float radius, float from, float to, uint colour, float thick)
    {
        const float Degree = MathF.PI / 180;
        list.PathArcTo(Pixel(x, y), radius * unit, -to * Degree, -from * Degree, 0);
        list.PathStroke(colour, ImDrawFlags.None, thick * unit);
    }

    /// <summary>A square-cornered fill that runs from one colour at the top to another at the bottom.</summary>
    internal void Fade(float x, float y, float w, float h, uint top, uint bottom)
    {
        if (w <= 0 || h <= 0) return;
        var min = Pixel(x, y);
        list.AddRectFilledMultiColor(in min, Pixel(x + w, y + h), top, top, bottom, bottom);
    }

    /// <summary>A rounded face lit from above: one colour at the top running to another at the bottom.</summary>
    internal void Slab(float x, float y, float w, float h, uint top, uint bottom, float round)
    {
        round = MathF.Min(round, h / 2);
        Box(x, y, w, h, top, round);
        Box(x, y + h - round * 2, w, round * 2, bottom, round);
        Fade(x, y + round, w, h - round * 2, top, bottom);
    }

    /// <summary>A soft shadow thrown down and out from a rounded shape.</summary>
    internal void Shadow(float x, float y, float w, float h, float round, float reach, float alpha)
    {
        for (int i = 1; i <= 6; i++)
        {
            float grow = reach * i / 6;
            Box(x - grow, y - grow + reach * 0.5f, w + grow * 2, h + grow * 2, Rgb(0x000000, alpha / 6), round + grow);
        }
    }

    /// <summary>Darkness gathering at the inside edge of a rounded shape: a recess, or the corners of a tube.</summary>
    internal void Hollow(float x, float y, float w, float h, float round, int depth, float alpha)
    {
        for (int i = 0; i < depth; i++)
            Frame(x + i, y + i, w - i * 2, h - i * 2, Rgb(0x000000, alpha * (depth - i) / depth), MathF.Max(0, round - i), 1.6f);
    }

    /// <summary>The grain of moulded plastic: fine specks, some lighter, some darker, always in the same places.</summary>
    internal void Grain(float x, float y, float w, float h, int specks, int seed)
    {
        var random = new Random(seed);
        for (int i = 0; i < specks; i++)
        {
            float alpha = 0.03f + random.NextSingle() * 0.05f;
            Box(x + random.NextSingle() * w, y + random.NextSingle() * h, 1.3f, 1.3f, Rgb(random.Next(2) == 0 ? 0x000000u : 0xFFFFFFu, alpha));
        }
    }

    /// <summary>
    /// A moulded shell: its shadow on the scene, the edge where it turns under, a face lit from above, grain,
    /// and one thin line of light along the top edge.
    /// </summary>
    internal void Shell(float x, float y, float w, float h, uint top, uint bottom, uint under, float round, int seed)
    {
        Shadow(x, y + 4, w, h, round, 16, 0.6f);
        Slab(x, y, w, h + 3, bottom, under, round);
        Slab(x, y, w, h, top, bottom, round);
        Grain(x + 4, y + 4, w - 8, h - 8, (int)(w * h / 420), seed);
        Line(x + round, y + 1, x + w - round, y + 1, Rgb(0xFFFFFF, 0.5f), 1);
    }

    /// <summary>A small indicator window in a key or panel: dark when off, softly lit when on. No halo, no sparkle.</summary>
    internal void Slit(float x, float y, float w, uint colour, bool lit)
    {
        Box(x - 0.8f, y - 0.8f, w + 1.6f, 4.6f, Rgb(0x000000, 0.45f), 2);
        if (lit)
        {
            Box(x - 2.5f, y - 2.5f, w + 5, 8, colour & 0x00FFFFFF | 0x2C000000, 4);
            Box(x, y, w, 3, colour, 1.5f);
        }
        else Box(x, y, w, 3, Rgb(0x1A1814, 0.75f), 1.5f);
    }

    /// <summary>
    /// A keycap as moulded: a contact shadow, a skirt that stays put, and a dished top face that travels down
    /// into it by <paramref name="sink"/>. Returns the top face's y for a legend.
    /// </summary>
    internal float Cap(float x, float y, float w, float h, float sink, uint top, uint bottom, uint skirtTop, uint skirtBottom, float round)
    {
        Shadow(x, y + 3, w, h - 3, round, 4, 0.4f);
        Slab(x, y + 4, w, h - 4, skirtTop, skirtBottom, round);
        float faceY = y + sink, faceH = h - 9;
        Slab(x + 3, faceY, w - 6, faceH, top, bottom, MathF.Max(2, round - 2));
        Line(x + 3 + round, faceY + 1, x + w - 3 - round, faceY + 1, Rgb(0xFFFFFF, 0.4f), 1);
        Line(x + 3 + round, faceY + faceH - 1, x + w - 3 - round, faceY + faceH - 1, Rgb(0x000000, 0.14f), 1);
        return faceY;
    }

    /// <summary>A picture the game holds (a part's thumbnail, an icon), tinted.</summary>
    internal void Image(ImTextureRef picture, float x, float y, float w, float h, uint tint) =>
        list.AddImage(picture, Pixel(x, y), Pixel(x + w, y + h), (float2?)null, (float2?)null, tint);

    /// <summary>A part of a picture: from <paramref name="uv0"/> (top left, shares of its size) to <paramref name="uv1"/>.</summary>
    internal void Image(ImTextureRef picture, float x, float y, float w, float h, float2 uv0, float2 uv1, uint tint) =>
        list.AddImage(picture, Pixel(x, y), Pixel(x + w, y + h), uv0, uv1, tint);

    /// <summary>
    /// A picture stretched as nine pieces: its corners kept at their size, its edges stretched one way, its middle
    /// both. <paramref name="texW"/> and <paramref name="texH"/> are its size in pixels, the borders in the same
    /// pixels, drawn <paramref name="scale"/> panel units a pixel (shrunk when the box is smaller than the borders).
    /// </summary>
    internal void Nine(ImTextureRef picture, float x, float y, float w, float h, float texW, float texH,
        float left, float top, float right, float bottom, uint tint, float scale = 1, float scaleDown = -1)
    {
        if (w <= 0 || h <= 0) return;
        float across = MathF.Min(scale, w / MathF.Max(1, left + right)), down = MathF.Min(scaleDown < 0 ? scale : scaleDown, h / MathF.Max(1, top + bottom));
        float[] xs = [x, x + left * across, x + w - right * across, x + w], ys = [y, y + top * down, y + h - bottom * down, y + h];
        float[] us = [0, left / texW, 1 - right / texW, 1], vs = [0, top / texH, 1 - bottom / texH, 1];
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 3; column++)
            {
                if (xs[column + 1] - xs[column] <= 0 || ys[row + 1] - ys[row] <= 0) continue;
                list.AddImage(picture, Pixel(xs[column], ys[row]), Pixel(xs[column + 1], ys[row + 1]),
                    new float2(us[column], vs[row]), new float2(us[column + 1], vs[row + 1]), tint);
            }
    }

    /// <summary>Keeps what is drawn next inside a region, until <see cref="Unclip"/>.</summary>
    internal void Clip(float x, float y, float w, float h)
    {
        var min = Pixel(x, y);
        var max = Pixel(x + w, y + h);
        list.PushClipRect(in min, in max, intersectWithCurrentClipRect: true);
    }

    internal void Unclip() => list.PopClipRect();

    /// <summary>A screw head set in a panel.</summary>
    internal void Screw(float x, float y, uint shade, uint face)
    {
        Dot(x, y + 0.8f, 5, shade);
        Dot(x, y, 4.2f, face);
        list.AddLine(Pixel(x - 2.6f, y + 1.6f), Pixel(x + 2.6f, y - 1.6f), shade, MathF.Max(1, 1.2f * unit));
    }

    /// <summary>
    /// Text at a size in panel units. <paramref name="align"/>: 0 starts at x, 0.5 centres on it, 1 ends at it.
    /// <paramref name="glow"/> is lit phosphor: a halo, and the red and blue guns landing a little apart. Returns its width.
    /// </summary>
    internal float Text(float x, float y, float size, uint colour, string text, float align = 0, bool glow = false)
    {
        ImGui.PushFont(Face ?? ImGui.GetFont(), size * unit / fontRatio);
        float width = ImGui.CalcTextSize(text).X;
        var at = Pixel(x, y) - new float2(width * align, 0);
        if (glow && Glow)
        {
            uint halo = colour & 0x00FFFFFF | 0x24000000;
            float spread = MathF.Max(1, size * unit * 0.07f);
            list.AddText(at + new float2(0, spread), halo, text);
            list.AddText(at - new float2(0, spread), halo, text);
            list.AddText(at - new float2(spread, 0), Rgb(0xFF2A3C, 0.34f), text);
            list.AddText(at + new float2(spread, 0), Rgb(0x2A8CFF, 0.34f), text);
        }
        list.AddText(at, colour, text);
        ImGui.PopFont();
        return width / unit;
    }

    /// <summary>How wide a text would be at a size, in panel units.</summary>
    internal float Measure(float size, string text)
    {
        ImGui.PushFont(Face ?? ImGui.GetFont(), size * unit / fontRatio);
        float width = ImGui.CalcTextSize(text).X;
        ImGui.PopFont();
        return width / unit;
    }

    /// <summary>A text cut short to a width, in panel units.</summary>
    internal string Fit(float size, string text, float width)
    {
        float full = Measure(size, text);
        return full <= width ? text : text[..Math.Max(0, (int)(text.Length * width / full) - 2)] + "..";
    }

    /// <summary>An unseen button over a region; true when clicked. Ask ImGui about hover and hold right after. On a bent tube it sits where the picture went.</summary>
    internal bool Hit(string id, float x, float y, float w, float h, ImGuiMouseCursor pointer = ImGuiMouseCursor.Hand)
    {
        bool clicked = Region(id, x, y, w, h);
        if (ImGui.IsItemHovered() || ImGui.IsItemActive()) PanelCursor.Over(pointer);
        return clicked;
    }

    /// <summary>A region that only tells whether the pointer is over it: nothing to click, so the pointer stays as it is.</summary>
    internal bool Over(string id, float x, float y, float w, float h)
    {
        Region(id, x, y, w, h);
        return ImGui.IsItemHovered();
    }

    private bool Region(string id, float x, float y, float w, float h)
    {
        var middle = Pixel(x + w / 2, y + h / 2);
        ImGui.SetCursorScreenPos(Pixel(x, y) + Tube.Bent(middle) - middle);
        var size = new float2(w * unit, h * unit);
        return ImGui.InvisibleButton(id, in size);
    }
}
