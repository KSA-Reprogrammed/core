using Brutal.ImGuiApi;

namespace KsaShared;

/// <summary>
/// KSP1's pop-up, in its UI skin, as the launch checks raise it ("<site> not clear"). Laid out as in
/// KSP: the window in the middle of the screen, as wide as the caller asks (300 when
/// not said), a vertical group 6 in from each side and 4 between rows; the title (window style: 16, bold, #B7FE00, at
/// the top in the middle), the message (label style: 12, #B7FE00, from the top left, wrapped), then each option a
/// button the width of the group and 32 high. The window is at least 100 high. Text in the dialogs' face (Noto Sans,
/// in KSP's metrics: a line of size N is N x 1.2531, line spacing in hundredths of an em). The pictures come
/// from the screen asking, so a theme's (ZTheme) are drawn when its look is on. In KSP's pixels.
/// </summary>
internal static class KspPopup
{
    private const float Pad = 6, Gap = 4, Button = 32, Least = 100, Line = 1.2531f;
    // The skin's colours: window and label text, button text; the window's and buttons' plate tint.
    private static readonly uint Lime = Paint.Rgb(0xB7FE00), ButtonText = Paint.Rgb(0xD4F4FD), Plate = Paint.Rgb(0xE6E6E6);
    // Sprite borders as the skin's pictures have them, at their pixels per unit against the canvas' 100.
    private const float RoundBorder = 4.638f, RoundScale = 100f / 92.75f;

    /// <summary>
    /// Draws the pop-up over a screen <paramref name="width"/> by <paramref name="height"/>; the index of the option
    /// clicked this frame, else -1. <paramref name="space"/>: the 5 of room the pre-flight check puts before its options.
    /// </summary>
    internal static int Draw(Paint p, KspSprite sprite, float width, float height, string title, string message, IReadOnlyList<string> options,
        float wide = 300, bool space = false)
    {
        float inner = wide - 2 * Pad;
        List<string> lines = message.Length > 0 ? KspLayout.Wrap(message, 12, inner) : [];
        // KSP's height of a block: the first line whole, each further one its pitch (line spacing -10 here).
        float titleH = 16 * Line, messageH = lines.Count == 0 ? 0 : 12 * Line + (lines.Count - 1) * 12 * (Line - 0.10f);
        float content = Pad + titleH + (lines.Count > 0 ? Gap + messageH : 0) + (space ? Gap + 5 : 0) + options.Count * (Gap + Button) + Pad;
        float h = MathF.Max(Least, content);
        float x = MathF.Round((width - wide) / 2), y = MathF.Round((height - h) / 2);
        Window(p, sprite, x, y, wide, h);

        ImFontPtr? face = Paint.Face;
        float at = y + Pad;
        Paint.Face = Faces.KspNotoBold ?? face;
        p.Text(x + wide / 2, at, titleH, Lime, title, 0.5f);
        at += titleH;
        Paint.Face = Faces.KspNoto ?? face;
        if (lines.Count > 0)
        {
            at += Gap;
            for (int i = 0; i < lines.Count; i++) p.Text(x + Pad, at + i * 12 * (Line - 0.10f), 12 * Line, Lime, lines[i]);
            at += messageH;
        }
        if (space) at += Gap + 5;

        int clicked = -1;
        Paint.Face = face;
        for (int i = 0; i < options.Count; i++)
        {
            at += Gap;
            if (Key(p, sprite, "##kspPopup" + i, x + Pad, at, inner, Button, options[i])) clicked = i;
            at += Button;
        }
        return clicked;
    }

    /// <summary>A plate of the skin: the window's, or another of its round pictures by name.</summary>
    internal static void Window(Paint p, KspSprite sprite, float x, float y, float w, float h, string picture = "rect_round_dark_transparent")
    {
        if (sprite(picture) is { } window)
            p.Nine(window.Handle, x, y, w, h, window.Width, window.Height, RoundBorder, RoundBorder, RoundBorder, RoundBorder, Plate, RoundScale);
    }

    /// <summary>One of the dialog's buttons, its words in the bold face at KSP's auto size; true when clicked this frame.</summary>
    internal static bool Key(Paint p, KspSprite sprite, string id, float x, float y, float w, float h, string words)
    {
        bool clicked = p.Hit(id, x, y, w, h);
        bool down = ImGui.IsItemActive(), over = ImGui.IsItemHovered();
        // The button at rest keeps its dark plate: the skin swaps in its highlight and pressed pictures only.
        string plate = down ? "rect_round_down_dark_transparent" : over ? "rect_round_highlight" : "rect_round_dark";
        if (sprite(plate) is { } picture)
        {
            (float border, float scale) = down ? (5f, 1f) : (over ? 5.565f : RoundBorder, RoundScale);
            p.Nine(picture.Handle, x, y, w, h, picture.Width, picture.Height, border, border, border, border, Plate, scale);
        }
        ImFontPtr? face = Paint.Face;
        Paint.Face = Faces.KspNotoBold ?? face;
        // KSP's auto size, 11 to 14: the largest the words fit at, across and down.
        string[] rows = words.Split('\n');
        float size = 14;
        foreach (string row in rows) size = MathF.Min(size, 14 * w / MathF.Max(1, KspLayout.Measure(14, row)));
        size = Math.Clamp(MathF.Min(size, h / (rows.Length * Line)), 11, 14);
        float top = y + (h - rows.Length * size * Line) / 2;
        for (int r = 0; r < rows.Length; r++) p.Text(x + w / 2, top + r * size * Line, size * Line, ButtonText, rows[r], 0.5f);
        Paint.Face = face;
        return clicked;
    }
}
