using Brutal.ImGuiApi;

namespace KsaShared;

/// <summary>One of KSP1's pictures by its name there, as the screen asking has it installed; null when it has not.</summary>
internal delegate (ImTextureRef Handle, float Width, float Height)? KspSprite(string name);

/// <summary>
/// The pieces of KSP1's interface that several of its screens share, each drawn once here as KSP lays it out
/// (sizes in KSP's pixels, scales included): the plain tip, the scrollbar, the cost of a craft and the agency's
/// funds. A screen hands in its own pictures (<see cref="KspSprite"/>) and sets the face; nothing here knows which
/// mod or screen is drawing. Compiled into each mod that draws a KSP look.
/// </summary>
internal static class KspWidgets
{
    private const float LineEm = 1.362f;
    private static readonly uint White = Paint.Rgb(0xFFFFFF);
    // Where the funds' seven digits stand from the middle of their row, as KSP's do.
    private static readonly float[] Digits = [-97.3f, -77.8f, -57.6f, -37.6f, -17.1f, 3.2f, 23.6f];

    /// <summary>
    /// KSP's plain tip: the dark plate at 78%, 8 around yellow 14 in the face set (KSP's is
    /// bold), over the pointer by a tenth of its height, kept on a screen <paramref name="width"/> wide.
    /// </summary>
    internal static void Tip(Paint p, KspSprite sprite, string text, float width)
    {
        if (text.Length == 0) return;
        float line = 14 * LineEm, w = 16 + p.Text(0, 0, line, 0, text), h = 16 + line;
        float x = Math.Clamp(p.MouseX - w / 2, 0, MathF.Max(0, width - w)), y = p.MouseY - 0.1f * h - h;
        if (y < 0) y = p.MouseY + 24;
        if (sprite("tooltip_bg") is { } plate) p.Nine(plate.Handle, x, y, w, h, plate.Width, plate.Height, 10, 10, 10, 10, Paint.Rgb(0xFFFFFF, 0.784f));
        p.Text(x + 8, y + 8, line, Paint.Rgb(0xFDD901), text);
    }

    /// <summary>
    /// KSP's scrollbar, along or down: its knob the share in sight (never under <paramref name="least"/>: shorter, a
    /// knob is its two round ends alone), dragged to scroll.
    /// </summary>
    internal static void Scrollbar(Paint p, KspSprite sprite, string id, bool along, float x, float y, float w, float h, float share, float most, ref float scroll, float least = 24)
    {
        float length = along ? w : h, knob = most > 0 ? MathF.Min(length, MathF.Max(least, length * Math.Clamp(share, 0, 1))) : length;
        if (sprite(along ? "scrollbarHbg" : "scrollbarVbg") is { } bed)
            p.Nine(bed.Handle, x, y, w, h, bed.Width, bed.Height, along ? 4 : 1, along ? 1 : 4, along ? 4 : 2, along ? 2 : 4, White);
        p.Hit(id, x, y, w, h);
        if (ImGui.IsItemActive() && most > 0 && length > knob) scroll = ((along ? p.MouseX - x : p.MouseY - y) - knob / 2) / (length - knob) * most;
        scroll = Math.Clamp(scroll, 0, most);
        float at = most > 0 ? (length - knob) * scroll / most : 0;
        if (sprite(along ? "scrollbarHknob" : "scrollbarVknob") is not { } grip) return;
        if (along) p.Nine(grip.Handle, x + at, y, knob, h, grip.Width, grip.Height, 12, 0, 12, 0, White);
        else p.Nine(grip.Handle, x, y + at, w, knob, grip.Width, grip.Height, 0, 12, 0, 12, White);
    }

    /// <summary>
    /// KSP's search box: the plate, what is typed at 14 in the face set, and
    /// while it is empty and not typed in, KSP's words in grey (KSP's are italic: <paramref name="hintFace"/>).
    /// True when the text changed.
    /// </summary>
    internal static bool Search(Paint p, KspSprite sprite, string id, float x, float y, float w, float h, ImInputString text, string hint, ImFontPtr? hintFace = null, float em = LineEm)
    {
        if (sprite("gen_bg_textfield") is { } plate) p.Nine(plate.Handle, x, y, w, h, plate.Width, plate.Height, 4, 4, 4, 4, White);
        float size = 14 * em;
        ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), (p.Pixel(0, size).Y - p.Pixel(0, 0).Y) / Sheet.FontRatio());
        var none = new Brutal.Numerics.float4(0, 0, 0, 0);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, in none);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, in none);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, in none);
        ImGui.PushStyleColor(ImGuiCol.Text, new Brutal.Numerics.float4(0.918f, 0.918f, 0.918f, 1));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Brutal.Numerics.float2(0, MathF.Max(0, (p.Pixel(0, h).Y - p.Pixel(0, 0).Y - ImGui.GetFontSize()) / 2)));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.SetCursorScreenPos(p.Pixel(x + 4, y));
        ImGui.SetNextItemWidth(p.Pixel(w - 8, 0).X - p.Pixel(0, 0).X);
        bool changed = ImGui.InputTextWithHint(id, "", text);
        bool typing = ImGui.IsItemActive();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(4);
        ImGui.PopFont();
        if (text.IsEmpty && !typing)
        {
            var face = Paint.Face;
            Paint.Face = hintFace ?? face;
            p.Text(x + 4, y + h / 2 - size / 2, size, Paint.Rgb(0x9F9F9F, 0.69f), hint);
            Paint.Face = face;
        }
        return changed;
    }

    /// <summary>
    /// What a craft costs (194 by 42 about the point it hangs from, its holder 0.9 across): the
    /// plate (0.75 down), the mark (0.75), and the figure at 24 against the right of its window, in the face set.
    /// </summary>
    internal static void Cost(Paint p, KspSprite sprite, float x, float y, double cost, uint colour)
    {
        Image(p, sprite, "UiElements_20", x + 1.3f * 0.9f, y, 203.3f * 0.9f, 65 * 0.75f);
        Image(p, sprite, "UiElements_06", x - 80 * 0.9f, y - 1, 48 * 0.75f * 0.9f, 65 * 0.75f);
        string figure = cost.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        p.Text(x + 92 * 0.9f, y + 0.5f - 22 * LineEm / 2, 22 * LineEm, colour, figure, 1);
    }

    /// <summary>
    /// The agency's funds (KSP's funds widget, the same size and holder): seven black digits (KSP's own numerals) on
    /// their white wheels behind the window plate, an eighth wheel for the unit from a million (K, then m, in the
    /// face set: KSP's is bold), a comma after the millions and the thousands, the mark at the left. KSP's wheels
    /// roll; these stand. <paramref name="ink"/>: the digits' colour, KSP's black unless a theme
    /// </summary>
    internal static void Funds(Paint p, KspSprite sprite, float x, float y, double funds, uint? ink = null)
    {
        Image(p, sprite, "UiElements_04", x + 15.4f * 0.9f, y, 160.6f * 0.9f, 49.5f * 0.7f);
        // From a million the figure is cut by a thousand, and again, and the eighth wheel
        // says how often (K, then m).
        int unit = 0;
        for (funds = Math.Abs(funds); funds >= 1e6 && unit < 2; unit++) funds /= 1000;
        string figure = ((long)Math.Min(funds, 9_999_999)).ToString("0000000", System.Globalization.CultureInfo.InvariantCulture);
        // The eighth wheel in red, to tell the unit from the digits; dark grey in KSP.
        if (sprite("tumbler_wheel") is { } wheel) p.Image(wheel.Handle, x + 65.9f, y - 49.5f * 0.35f, 19.6f, 49.5f * 0.7f, Paint.Rgb(0xE8463C));
        if (unit > 0) p.Text(x + 75.4f, y - 0.45f - 19 * LineEm / 2, 19 * LineEm, White, unit == 1 ? "K" : "m", 0.5f);
        for (int i = 0; i < Digits.Length; i++)
            if (sprite("tumbler_" + figure[i]) is { } digit)
            {
                // Set by eye on the wheels as drawn: 0.3 right of KSP's place, at 0.88 of the texture's size.
                float w = digit.Width * 0.9f * 0.88f, h = digit.Height * 0.88f;
                p.Image(digit.Handle, x + (40 + 0.98f * Digits[i]) * 0.9f + 0.3f - w / 2, y + 0.4f - h / 2, w, h, ink ?? Paint.Rgb(0x000000));
            }
        Image(p, sprite, "UiElements_03", x + 1.2f * 0.9f, y + 0.49f, 205.5f * 0.9f, 64.7f * 0.75f);
        foreach (float comma in (float[])[-46.3f, 12.7f])
            if (sprite("tumbler_comma") is { } mark) p.Image(mark.Handle, x + comma * 0.9f - 7.6f, y + 12.5f - 7.4f, 15.2f, 14.8f, Paint.Rgb(0x9FB0C1));
        Image(p, sprite, "UiElements_05", x - 80 * 0.9f, y - 1, 48 * 0.75f * 0.9f, 65 * 0.75f);
    }

    /// <summary>A picture stretched over a box given by its middle.</summary>
    private static void Image(Paint p, KspSprite sprite, string name, float x, float y, float w, float h)
    {
        if (sprite(name) is { } picture) p.Image(picture.Handle, x - w / 2, y - h / 2, w, h, White);
    }
}
