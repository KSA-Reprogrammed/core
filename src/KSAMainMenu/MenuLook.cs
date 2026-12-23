// Fork (KSA Reprogrammed): the look of the title screen. Upstream drew a small wordmark in the corner and a column of
// outlined console buttons under it, which read as too sober; the logo is now placed for the screen, with a choice of
// logos in the settings.
//
// So: the logo large at the top left (KSP's rocket lifting off a star flare, with KSA's name), and the menu
// under it as large title-font words, no boxes. A word under the cursor slides out and lights up, a small flare of
// the same kind as the logo's running up to it. On the menu's other screens the logo draws back to make room.
//
// The logo is a picture of menu/Logos (tools/import_ksp_logo.py), named in menu.json and changed in Menu Options.

using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KSAMainMenu;

internal static class MenuLook
{
    /// Where things stand this frame, in pixels.
    internal struct Placing
    {
        /// One 1080th of the screen's height: every size is in these, so the screen looks the same at any resolution.
        public float U;
        public float2 LogoMin, LogoMax;
        /// Where the menu's left edge and top are.
        public float2 MenuAt;
    }

    private static readonly Dictionary<string, ImageTexture?> Pictures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, float> Lit = new();

    public static readonly float4 Amber = new float4(0.95f, 0.75f, 0.3f, 1f);
    public static readonly float4 Red = new float4(1f, 0.42f, 0.34f, 1f);

    /// How much of the menu shows (the film of the system fades it out, a window of the game over it dims it), and
    /// whether it answers the mouse at all.
    public static float Fade = 1f;
    public static bool Asleep;
    /// How far the hold on QUIT has got, 0 to 1: the other words fade with it, and the scene behind answers (Tour).
    public static float Quitting;
    private static float _quitSpeed;

    public static uint Ink(float4 colour, float alpha = 1f) =>
        ImGui.ColorConvertFloat4ToU32(new float4(colour.X, colour.Y, colour.Z, colour.W * alpha * Fade));

    public static uint White(float alpha) => ImGui.ColorConvertFloat4ToU32(new float4(1f, 1f, 1f, alpha * Fade));
    public static uint Black(float alpha) => ImGui.ColorConvertFloat4ToU32(new float4(0f, 0f, 0f, alpha * Fade));

    public static string LogoFolder => Path.Combine(ModFolders.Content, "menu", "Logos");

    /// The pictures one can choose from, by file name.
    public static List<string> LogoFiles()
    {
        try
        {
            return Directory.Exists(LogoFolder)
                ? Directory.EnumerateFiles(LogoFolder).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
                    .Select(f => Path.GetFileName(f)!).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
                : new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    /// How many pictures may still be read from disk this frame (the menu's frame sets it). Reading the thirty
    /// flags of the New Game screen in the frame it opened made it stutter.
    public static int LoadsLeft = 3;

    /// A picture of a folder of the mod, loaded once and kept; null while it waits its turn to be read.
    public static ImageTexture? Picture(string folder, string file)
    {
        if (string.IsNullOrWhiteSpace(file))
            return null;
        string path = Path.Combine(folder, file);
        if (!Pictures.TryGetValue(path, out ImageTexture? picture))
        {
            if (LoadsLeft <= 0)
                return null;
            LoadsLeft--;
            Pictures[path] = picture = ImageTexture.Load(path);
        }
        return picture;
    }

    public static ImageTexture? LogoPicture => Picture(LogoFolder, MenuConfig.Settings.Logo);

    // How much of its full size the logo has: all of it on the title screen, less behind the other screens.
    private static float _logoSize = 1f;

    /// `main`: the title screen itself, the logo at its full size; else one of the menu's other screens.
    public static Placing Place(ImGuiViewportPtr vp, bool main)
    {
        float u = vp.Size.Y / 1080f;
        _logoSize += ((main ? 1f : 0.58f) - _logoSize) * MathF.Min(1f, ImGui.GetIO().DeltaTime * 9f);
        float full = vp.Size.Y * (float)Math.Clamp(MenuConfig.Settings.LogoHeight, 0.15, 0.6), height = full * _logoSize;
        float aspect = LogoPicture?.Aspect ?? 2.7f;
        // on a 16:9 screen a wide logo at that height would run past the middle, into the kittens
        full = MathF.Min(full, vp.Size.X * 0.45f / aspect);
        height = full * _logoSize;
        var min = vp.Pos + new float2(30f * u, 48f * u);
        // A wide logo has its name set in from its left end (KSA's: the flare's arm, then the rocket): the menu
        // stands under the name, wherever the logo's size has got to.
        float indent = aspect > 2f ? full * aspect * 0.2f : 0f;
        return new Placing
        {
            U = u,
            LogoMin = min,
            LogoMax = min + new float2(height * aspect, height),
            MenuAt = new float2(min.X + indent, min.Y + height + 28f * u),
        };
    }

    /// The logo. (Upstream's line under it, which world this is and "main menu", is gone.)
    public static void DrawLogo(ImDrawListPtr dl, in Placing at)
    {
        if (LogoPicture is { } logo)
        {
            // a soft dark copy under it, so white holds against clouds and the lit side of the planet
            float2 down = new float2(0f, 3f * at.U);
            dl.AddImage(logo.Handle, at.LogoMin + down, at.LogoMax + down, new float2(0f), new float2(1f), Black(0.4f));
            dl.AddImage(logo.Handle, at.LogoMin, at.LogoMax, new float2(0f), new float2(1f), White(1f));
        }
        else
        {
            float size = (at.LogoMax.Y - at.LogoMin.Y) * 0.4f;
            Logo.PushTitleFont(size);
            dl.AddText(at.LogoMin + new float2(0f, 3f * at.U), Black(0.6f), "KITTEN SPACE AGENCY");
            dl.AddText(at.LogoMin, White(1f), "KITTEN SPACE AGENCY");
            ImGui.PopFont();
        }
    }

    /// How large the menu's words are, and how far apart their lines.
    public static float WordSize(float u) => 36f * u;
    public static float Pitch(float u) => 47f * u;

    /// The flare of a lit word: a line that thins to nothing on the left, and a four-pointed glint at its head on the
    /// right; `amount` 0 to 1 brings it in. Also under the name of a world in the film of the system (Tour).
    public static void Flare(ImDrawListPtr dl, float left, float right, float y, float u, float4 accent, float amount)
    {
        dl.AddRectFilledMultiColor(new float2(left, y - 1f * u), new float2(right, y + 1f * u),
            Ink(accent, 0f), Ink(accent, 0.9f * amount), Ink(accent, 0.9f * amount), Ink(accent, 0f));
        float glint = 7f * u * amount;
        dl.AddQuadFilled(new float2(right - glint, y), new float2(right, y - 1.6f * u), new float2(right + glint * 0.6f, y), new float2(right, y + 1.6f * u), Ink(accent, amount));
        dl.AddQuadFilled(new float2(right, y - glint), new float2(right + 1.6f * u, y), new float2(right, y + glint), new float2(right - 1.6f * u, y), Ink(accent, amount));
    }

    /// <summary>
    /// One word of the menu, at the cursor: true when clicked. Under the cursor it slides to the right and turns amber
    /// (red for what ends things), a thin flare running up to it from the left. A word that cannot be used is dim.
    /// `note` is a smaller line under it (the save Continue would load).
    /// With `hold` (seconds), the word is not clicked but held: it fills with its colour from the left, a glint
    /// running under it, the rest of the menu fading (Quitting); true once, when full. Let go, it empties.
    /// </summary>
    public static bool Word(string label, float u, bool enabled = true, bool ends = false, string? note = null, float hold = 0f)
    {
        float keep = Fade;
        if (hold <= 0f)
            Fade *= 1f - 0.92f * Quitting * Quitting * (3f - 2f * Quitting);
        Logo.PushTitleFont(WordSize(u));
        float2 text = ImGui.CalcTextSize(label);
        ImGui.PopFont();
        float pitch = Pitch(u) + (note != null ? 16f * u : 0f);
        float2 at = ImGui.GetCursorScreenPos();
        var size = new float2(MathF.Max(text.X + 90f * u, 330f * u), pitch);
        bool clicked = ImGui.InvisibleButton("##word_" + label, in size) && enabled && !Asleep;
        bool over = enabled && !Asleep && ImGui.IsItemHovered();
        bool down = over && ImGui.IsMouseDown(ImGuiMouseButton.Left);
        if (hold > 0f)
        {
            bool held = enabled && !Asleep && ImGui.IsItemActive(), was = Quitting >= 1f;
            float dt = MathF.Min(ImGui.GetIO().DeltaTime, 0.1f);
            if (!was && held)
                (Quitting, _quitSpeed) = (MathF.Min(1f, Quitting + dt / hold), 0f);
            else if (!was && Quitting > 0f)
            {
                // let go: back to nothing as a damped spring would bring it, slow to leave and slow to arrive
                // (easing back in smoothly, not fast); about a second from full
                const float settle = 0.34f;
                float omega = 2f / settle, x = omega * dt, decay = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
                float pull = (_quitSpeed + omega * Quitting) * dt;
                _quitSpeed = (_quitSpeed - omega * pull) * decay;
                Quitting = (Quitting + pull) * decay;
                if (Quitting < 0.002f)
                    (Quitting, _quitSpeed) = (0f, 0f);
            }
            clicked = !was && Quitting >= 1f;
            over |= held || was;
            down = held;
        }

        // eased towards lit or not, so words glide rather than jump
        Lit.TryGetValue(label, out float lit);
        float step = MathF.Min(1f, ImGui.GetIO().DeltaTime * (over ? 14f : 8f));
        Lit[label] = lit += ((over ? 1f : 0f) - lit) * step;
        float eased = lit * lit * (3f - 2f * lit);

        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float4 accent = ends ? Red : Amber;
        float slide = (22f * eased - (down ? 4f : 0f)) * u;
        var where = new float2(at.X + slide, at.Y + (Pitch(u) - text.Y) / 2f);
        if (eased > 0.01f)
        {
            Flare(dl, at.X - 150f * u * eased, where.X - 12f * u, at.Y + Pitch(u) / 2f, u, accent, eased);
        }
        Logo.PushTitleFont(WordSize(u));
        dl.AddText(where + new float2(0f, 2.5f * u), Black(0.75f), label);
        float bright = enabled ? 0.88f : 0.32f;
        // a word to hold stays white under the cursor: its colour is what fills it
        float tint = hold > 0f ? 0f : eased;
        var colour = new float4(1f + (accent.X - 1f) * tint, 1f + (accent.Y - 1f) * tint, 1f + (accent.Z - 1f) * tint, (bright + (1f - bright) * eased) * Fade);
        dl.AddText(where, ImGui.ColorConvertFloat4ToU32(colour), label);
        if (hold > 0f && Quitting > 0f)
        {
            float full = where.X + text.X * Quitting;
            dl.PushClipRect(new float2(where.X, where.Y - 4f * u), new float2(full, where.Y + text.Y + 4f * u), true);
            dl.AddText(where, Ink(accent), label);
            dl.PopClipRect();
            // under it a rail, filled as far, and the logo's glint at the head of the fill, larger as it goes
            float y = where.Y + text.Y + 5f * u, glint = (6f + 9f * Quitting) * u;
            dl.AddRectFilled(new float2(where.X, y - 1f * u), new float2(where.X + text.X, y + 1f * u), White(0.22f));
            dl.AddRectFilledMultiColor(new float2(where.X, y - 1.5f * u), new float2(full, y + 1.5f * u), Ink(accent, 0.15f), Ink(accent), Ink(accent), Ink(accent, 0.15f));
            dl.AddQuadFilled(new float2(full - glint, y), new float2(full, y - 1.8f * u), new float2(full + glint, y), new float2(full, y + 1.8f * u), White(1f));
            dl.AddQuadFilled(new float2(full, y - glint), new float2(full + 1.8f * u, y), new float2(full, y + glint), new float2(full - 1.8f * u, y), White(1f));
        }
        ImGui.PopFont();
        if (hold > 0f && eased > 0.01f && Quitting < 1f)
        {
            ConsoleStyle.PushLabelFont();
            dl.AddText(new float2(where.X + text.X + 18f * u, where.Y + text.Y / 2f - ImGui.GetFontSize() / 2f), White(0.6f * eased), "HOLD");
            ConsoleStyle.PopFont();
        }
        if (note != null)
        {
            var under = new float2(where.X + 2f * u, at.Y + Pitch(u) - 6f * u);
            dl.AddText(under + new float2(0f, 1f), Black(0.8f), note);
            dl.AddText(under, White(0.55f), note);
        }
        Fade = keep;
        return clicked;
    }

    /// <summary>
    /// The way back, at the top left of a sheet, where the hand already is after the click that opened it: an arrow and
    /// BACK in the title font, which lean left under the cursor. True when clicked.
    /// </summary>
    public static bool Back(float u)
    {
        var size = new float2(104f * u, 40f * u);
        float2 at = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton("##back", in size);
        bool over = ImGui.IsItemHovered(), down = ImGui.IsItemActive();
        Lit.TryGetValue("##back", out float lit);
        Lit["##back"] = lit += ((over ? 1f : 0f) - lit) * MathF.Min(1f, ImGui.GetIO().DeltaTime * 14f);
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float lean = (6f * lit + (down ? 3f : 0f)) * u, y = at.Y + size.Y / 2f;
        var colour = new float4(1f + (Amber.X - 1f) * lit, 1f + (Amber.Y - 1f) * lit, 1f + (Amber.Z - 1f) * lit, 0.75f + 0.25f * lit);
        uint ink = ImGui.ColorConvertFloat4ToU32(colour);
        float x = at.X + 14f * u - lean;
        dl.AddTriangleFilled(new float2(x - 10f * u, y), new float2(x + 2f * u, y - 9f * u), new float2(x + 2f * u, y + 9f * u), ink);
        dl.AddRectFilled(new float2(x + 2f * u, y - 2.5f * u), new float2(x + 14f * u, y + 2.5f * u), ink);
        Logo.PushTitleFont(28f * u);
        float2 text = ImGui.CalcTextSize("BACK");
        dl.AddText(new float2(x + 24f * u, y - text.Y / 2f), ink, "BACK");
        ImGui.PopFont();
        return clicked;
    }

    /// The dark sheet the menu's other screens are written on: two white lines from its top left corner, along the
    /// top and down the side, thinning to nothing.
    public static void SheetEdge(ImDrawListPtr dl, float2 min, float2 max, float u)
    {
        dl.AddRectFilledMultiColor(min, new float2(max.X, min.Y + 2f * u), White(0.95f), White(0f), White(0f), White(0.95f));
        dl.AddRectFilledMultiColor(new float2(min.X, min.Y), new float2(min.X + 2f * u, max.Y), White(0.95f), White(0.95f), White(0f), White(0f));
    }
}
