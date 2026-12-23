// Fork (KSA Reprogrammed): the New Game screen as the founding of a space agency. Upstream asked for a world, career or
// sandbox (two radio buttons) and a save name; this screen sets the flag and the career settings visually, and a
// switch starts this game whenever KSA opens.
//
// On the left, what the agency is: its flag, in a frame, the cloth barely stirring (pick another from the rack under
// it; any picture put in the mod's Flags folder is on the rack, a sub-folder a group) and its name, which is also
// the save's. On the right, how its game goes.
//
// The right side is written in the menu's own hand, MenuLook's: words of the title font that turn amber, a thin flare
// under the one chosen, thin white lines, the four-pointed glint. So:
//   - career or sandbox, and easy, normal or hard: words, the chosen one amber and underlined;
//   - the three figures the difficulty sets (funds to start with, what contracts and milestones pay, what buildings cost): each a
//     thin arc filled as far as the value, the glint at its head and the value written inside; dragged or turned
//     with the wheel. The tick outside the arc is the campaign's own figure. Changing one makes the game a custom one;
//   - the world: a drop-down, each world drawn as what it is (its stars, its planets by size and colour, their moons)
//     from the game's own data, with a count in words;
//   - a tick box to load this game whenever KSA starts, and START as a word of the menu.
//
// The pictures come from the KSP install (tools/import_ksp_icons.py, local only); without them plain shapes stand in.
// The choices go to the career mod before the game starts (Configure, then upstream's SetProgression), and through a
// restart (LaunchRequest) when the world they ask for is too big to swap in.

using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Logging;
using Brutal.Numerics;
using KSA;

namespace KSAMainMenu;

internal static class CareerSetup
{
    // ---- the choices -----------------------------------------------------------------------------------------------

    public static bool Career = true;
    public static string Flag = "";
    public static double StartingFunds = 25000, FundsRewards = 1, FacilityPrices = 1;
    /// Start this game by itself whenever KSA opens, without the menu.
    public static bool AutoStart;
    /// 0 easy, 1 normal, 2 hard, 3 custom (a dial was turned by hand).
    private static int _difficulty = 1;
    private static double _usualFunds = 25000;

    // What the difficulty keys set: funds to start with (times the campaign's own figure), what contracts and milestones pay, buildings' prices.
    private static readonly (string Name, double Funds, double Rewards, double Prices, string Says)[] Stops =
    {
        ("EASY", 2.0, 1.5, 0.75, "Deep pockets and cheap concrete: room to try things."),
        ("NORMAL", 1.0, 1.0, 1.0, "As the campaign was balanced."),
        ("HARD", 0.4, 0.7, 1.5, "Every launch has to earn the next building."),
    };

    private static readonly float4 Kind = new float4(0.36f, 0.82f, 0.56f, 1f);
    private static readonly float4 Harsh = new float4(1f, 0.42f, 0.34f, 1f);

    private static List<string>? _flags;
    private static readonly Dictionary<string, float> Down = new();
    private static double _time, _turned;
    private static string? _turning;

    public static string FlagFolder => Path.Combine(ModFolders.Content, "Flags");
    public static string IconFolder => Path.Combine(ModFolders.Content, "menu", "Icons");

    /// A fresh screen: the usual career, the flag flown last time.
    public static void Open(Type? careerApi)
    {
        _flags = null;
        try
        {
            if (careerApi?.GetMethod("DefaultStartingFunds", Type.EmptyTypes)?.Invoke(null, null) is double usual && usual > 0)
                _usualFunds = usual;
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] the career's starting funds: {ex.Message}");
        }
        Career = careerApi != null;
        AutoStart = false;
        SetStop(1);
        if (Flags().Contains(MenuConfig.Settings.LastFlag))
            Flag = MenuConfig.Settings.LastFlag;
        else if (Flag.Length == 0 || !Flags().Contains(Flag))
            Flag = Flags().FirstOrDefault(f => f.Equals("kitten", StringComparison.OrdinalIgnoreCase)) ?? Flags().FirstOrDefault() ?? "";
    }

    private static void SetStop(int stop)
    {
        _difficulty = stop;
        StartingFunds = Math.Round(_usualFunds * Stops[stop].Funds / 1000.0) * 1000.0;
        FundsRewards = Stops[stop].Rewards;
        FacilityPrices = Stops[stop].Prices;
    }

    /// The flags on the rack: the pictures of the Flags folder and of its sub-folders (a sub-folder a group of the
    /// rack: "Nations/France"), by name without extension (FlagModel.Rack, shared with the flag pole).
    private static string Group(string flag) => FlagModel.Group(flag);

    public static List<string> Flags()
    {
        if (_flags != null)
            return _flags;
        _flags = new List<string>();
        try
        {
            _flags = FlagModel.Rack(FlagFolder);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] flags: {ex.Message}");
        }
        return _flags;
    }

    // While the title screen stands, the New Game screen's pictures are read a couple a frame (the flags it shows
    // first, the icons), so that it opens at once.
    private static int _warmed;
    private static readonly string[] Icons = { "career", "sandbox", "funds", "science", "buildings" };

    public static void Warm()
    {
        List<string> flags = Flags();
        int first = Math.Min(flags.Count, 40);
        if (_warmed >= first + Icons.Length)
            return;
        int before = MenuLook.LoadsLeft;
        if (_warmed < first)
            MenuLook.Picture(FlagFolder, flags[_warmed] + ".png");
        else
            MenuLook.Picture(IconFolder, Icons[_warmed - first] + ".png");
        if (MenuLook.LoadsLeft < before || MenuLook.LoadsLeft > 0)
            _warmed++;
    }

    /// Hands the choices to the career mod, if it takes any (KSAScience takes none; this project's career does).
    public static void Configure(Type? careerApi, string agency)
    {
        try
        {
            careerApi?.GetMethod("Configure", new[] { typeof(string), typeof(string), typeof(double), typeof(double), typeof(double), typeof(bool) })
                ?.Invoke(null, new object[] { agency, Flag, StartingFunds, FundsRewards, FacilityPrices, true });
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] career settings not taken: {ex.Message}");
        }
    }

    /// The flag flown is the one offered first next time.
    public static void Remember()
    {
        if (MenuConfig.Settings.LastFlag == Flag)
            return;
        MenuConfig.Settings.LastFlag = Flag;
        MenuConfig.Save();
    }

    public static void Into(LaunchRequest request)
    {
        request.Flag = Flag;
        request.StartingFunds = StartingFunds;
        request.FundsRewards = FundsRewards;
        request.FacilityPrices = FacilityPrices;
        request.AutoStart = AutoStart;
    }

    public static void From(LaunchRequest request)
    {
        if (request.StartingFunds is not { } funds)
            return;   // a request from before these choices existed
        (Flag, StartingFunds, FundsRewards, FacilityPrices, AutoStart) =
            (request.Flag ?? "", funds, request.FundsRewards ?? 1, request.FacilityPrices ?? 1, request.AutoStart ?? false);
    }

    // ---- drawing ---------------------------------------------------------------------------------------------------

    private static uint Amber(float a = 1f) => MenuLook.Ink(MenuLook.Amber, a);
    private static float Glide(float now, float goal, float rate = 12f) => now + (goal - now) * MathF.Min(1f, ImGui.GetIO().DeltaTime * rate);
    private static string Money(double amount) => amount.ToString("#,0", CultureInfo.InvariantCulture);
    private static float4 Mix(float4 a, float4 b, float t) => new float4(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, 1f);
    private static uint Grey(float light, float alpha = 1f) => ImGui.ColorConvertFloat4ToU32(new float4(light * 0.92f, light * 0.95f, light, alpha * MenuLook.Fade));

    internal static void Label(string text, float u)
    {
        ConsoleStyle.PushLabelFont();
        ImGui.TextColored(new float4(1f, 1f, 1f, 0.55f * MenuLook.Fade), text);
        ConsoleStyle.PopFont();
        ImGui.Dummy(new float2(0f, 1f * u));
    }

    /// A picture from the KSP install's icons, `size` across and centred on `c`; false when it is not there.
    private static bool Icon(ImDrawListPtr dl, string name, float2 c, float size, float alpha = 1f)
    {
        if (MenuLook.Picture(IconFolder, name + ".png") is not { } picture)
            return false;
        var half = new float2(size / 2f);
        dl.AddImage(picture.Handle, c - half, c + half, new float2(0f), new float2(1f), MenuLook.White(alpha));
        return true;
    }

    /// The left side: the flag in its frame, the agency's name, the rack of flags. `width` wide.
    public static void DrawAgency(float width, float u, ImInputString name)
    {
        _time += ImGui.GetIO().DeltaTime;
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float2 at = ImGui.GetCursorScreenPos();
        float flagW = width - 20f * u, flagH = flagW * 0.625f;
        // the frame: sunk into the sheet, the flag in it, a shadow under the cloth
        var frameMin = at;
        var frameMax = at + new float2(width, flagH + 20f * u);
        dl.AddRectFilled(frameMin, frameMax, MenuLook.Black(0.55f), 3f * u);
        dl.AddRect(frameMin, frameMax, MenuLook.White(0.22f), 3f * u, ImDrawFlags.None, 1f * u);
        dl.AddLine(new float2(frameMin.X + 3f * u, frameMin.Y + 1.5f * u), new float2(frameMax.X - 3f * u, frameMin.Y + 1.5f * u), MenuLook.Black(0.7f), 2f * u);
        var clothAt = at + new float2(10f * u, 10f * u);
        dl.AddRectFilled(clothAt + new float2(3f * u, 5f * u), clothAt + new float2(flagW + 3f * u, flagH + 5f * u), MenuLook.Black(0.5f));
        Cloth(dl, MenuLook.Picture(FlagFolder, Flag + ".png"), clothAt, new float2(flagW, flagH), u);
        ImGui.Dummy(new float2(width, flagH + 30f * u));

        Label("AGENCY", u);
        ImGui.SetNextItemWidth(width);
        ImGui.InputText("##agency", name);
        ImGui.Dummy(new float2(0f, 6f * u));

        Label("FLAG", u);
        const int perRow = 4;
        float gap = 6f * u, cellW = (width - gap * (perRow - 1) - 14f * u) / perRow, cellH = cellW * 0.625f;
        List<string> flags = Flags();
        if (flags.Count == 0)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextDisabled("No flag yet: put pictures (png, 256 x 160) in the mod's Flags folder.");
            ImGui.PopTextWrapPos();
            return;
        }
        if (ImGui.BeginChild("##rack", new float2?(new float2(width, (cellH + gap) * 7.4f)), ImGuiChildFlags.None, ImGuiWindowFlags.None))
        {
            ImDrawListPtr rack = ImGui.GetWindowDrawList();
            int column = 0;
            for (int i = 0; i < flags.Count; i++)
            {
                // a group's name over its flags
                if (i > 0 && Group(flags[i]) != Group(flags[i - 1]))
                {
                    ImGui.Dummy(new float2(0f, 2f * u));
                    ConsoleStyle.PushLabelFont();
                    ImGui.TextColored(new float4(1f, 1f, 1f, 0.5f * MenuLook.Fade), Group(flags[i]).ToUpperInvariant());
                    ConsoleStyle.PopFont();
                    column = 0;
                }
                if (column++ % perRow != 0)
                    ImGui.SameLine(0f, gap);
                float2 min = ImGui.GetCursorScreenPos(), max = min + new float2(cellW, cellH);
                if (ImGui.InvisibleButton("##flag_" + flags[i], new float2(cellW, cellH)))
                    Flag = flags[i];
                bool over = ImGui.IsItemHovered(), chosen = flags[i] == Flag;
                // only the flags in sight are loaded
                if (ImGui.IsItemVisible() && MenuLook.Picture(FlagFolder, flags[i] + ".png") is { } picture)
                    rack.AddImage(picture.Handle, min, max, new float2(0f), new float2(1f), MenuLook.White(chosen || over ? 1f : 0.72f));
                else
                    rack.AddRectFilled(min, max, MenuLook.White(0.08f));
                if (chosen)
                    rack.AddRect(min - new float2(2f * u), max + new float2(2f * u), Amber(), 0f, ImDrawFlags.None, 2f * u);
                else if (over)
                    rack.AddRect(min, max, MenuLook.White(0.8f), 0f, ImDrawFlags.None, 1f * u);
                if (over)
                    ImGui.SetTooltip(flags[i][(flags[i].IndexOf('/') + 1)..]);
            }
            ImGui.Dummy(new float2(0f, gap));
        }
        ImGui.EndChild();
    }

    /// The flag as cloth hung flat: upright strips that barely rise and fall, lit by their slope, so it lives without waving.
    private static void Cloth(ImDrawListPtr dl, ImageTexture? flag, float2 at, float2 size, float u)
    {
        const int strips = 32;
        float Lift(float along) => MathF.Sin((float)_time * 1.1f - along * 5.2f) * 1.6f * u + MathF.Sin((float)_time * 0.7f - along * 2.3f) * 1.1f * u;
        for (int i = 0; i < strips; i++)
        {
            float a = (float)i / strips, b = (float)(i + 1) / strips;
            float ya = Lift(a), yb = Lift(b);
            float light = Math.Clamp(0.93f - (yb - ya) / (size.X / strips) * 1.6f, 0.72f, 1f);
            uint shade = ImGui.ColorConvertFloat4ToU32(new float4(light, light, light, MenuLook.Fade));
            float2 p1 = at + new float2(size.X * a, ya), p2 = at + new float2(size.X * b, yb);
            float2 p3 = p2 + new float2(0f, size.Y), p4 = p1 + new float2(0f, size.Y);
            if (flag != null)
                dl.AddImageQuad(flag.Handle, p1, p2, p3, p4, new float2(a, 0f), new float2(b, 0f), new float2(b, 1f), new float2(a, 1f), shade);
            else
                dl.AddQuadFilled(p1, p2, p3, p4, Grey(light * 0.35f));
        }
    }

    /// The right side: career or sandbox, and how a career goes. `width` wide. `careerMod` false: sandbox only.
    public static void DrawProgram(float width, float u, bool careerMod)
    {
        Label("PROGRAM", u);
        if (!careerMod)
            Career = false;
        float gap = 10f * u, half = (width - gap) / 2f;
        if (Option("CAREER", "mode_career", new float2(half, 70f * u), u, Career, careerMod, 34f, icon: "career", says: "Science opens parts. Funds build the base."))
            Career = true;
        ImGui.SameLine(0f, gap);
        if (Option("SANDBOX", "mode_sandbox", new float2(half, 70f * u), u, !Career, true, 34f, icon: "sandbox", says: careerMod ? "Every part, every building, no bill." : "No career mod is installed."))
            Career = false;
        ImGui.Dummy(new float2(0f, 12f * u));

        Label("DIFFICULTY", u);
        float third = (width - 2f * gap) / 3f;
        for (int i = 0; i < 3; i++)
        {
            if (i > 0)
                ImGui.SameLine(0f, gap);
            if (Option(Stops[i].Name, "difficulty_" + i, new float2(third, 36f * u), u, Career && _difficulty == i, Career, 27f, stars: i + 1))
                SetStop(i);
        }
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        ImGui.TextColored(new float4(1f, 1f, 1f, (Career ? 0.5f : 0.22f) * MenuLook.Fade), _difficulty < 3 ? Stops[_difficulty].Says : "Your own figures. A word above brings its figures back.");
        ImGui.PopTextWrapPos();
        ImGui.Dummy(new float2(0f, 8f * u));

        double funds = StartingFunds, rewards = FundsRewards, prices = FacilityPrices;
        Gauge("funds", "STARTING FUNDS", Money(StartingFunds), ref funds, 0, _usualFunds * 4, _usualFunds / 5, _usualFunds, moreIsKind: true, third, u, Career);
        ImGui.SameLine(0f, gap);
        Gauge("science", "REWARDS", $"{FundsRewards * 100:0} %", ref rewards, 0.25, 3, 0.05, 1, moreIsKind: true, third, u, Career);
        ImGui.SameLine(0f, gap);
        Gauge("buildings", "BUILDING PRICES", $"{FacilityPrices * 100:0} %", ref prices, 0.25, 3, 0.05, 1, moreIsKind: false, third, u, Career);
        if (Career && (funds != StartingFunds || rewards != FundsRewards || prices != FacilityPrices))
        {
            (StartingFunds, FundsRewards, FacilityPrices) = (funds, rewards, prices);
            _difficulty = 3;
        }
    }

    /// <summary>
    /// One of a few words to choose from, as the menu writes its own: the title font, white, and when chosen amber
    /// with the thin flare under it. Under the cursor it brightens and leans a little. With a picture before it and a
    /// line of what it means under it (the modes), or stars after it (the difficulties). True when clicked.
    /// </summary>
    private static bool Option(string name, string id, float2 size, float u, bool chosen, bool enabled, float font, string? icon = null, string? says = null, int stars = 0)
    {
        float2 min = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton("##option_" + id, in size) && enabled;
        bool over = enabled && ImGui.IsItemHovered();
        Down.TryGetValue(id, out float lit);
        Down[id] = lit = Glide(lit, chosen ? 1f : 0f, 12f);
        Down.TryGetValue(id + "~", out float near);
        Down[id + "~"] = near = Glide(near, over ? 1f : 0f, 14f);
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float dim = enabled ? 1f : 0.3f, x = min.X + 4f * u * near * (1f - lit);
        if (icon != null)
        {
            float box = size.Y - 10f * u;
            Icon(dl, icon, new float2(x + box / 2f, min.Y + size.Y / 2f), box, (0.4f + 0.6f * MathF.Max(lit, near * 0.6f)) * dim);
            x += box + 14f * u;
        }
        Logo.PushTitleFont(font * u);
        float2 text = ImGui.CalcTextSize(name);
        float y = says != null ? min.Y + 2f * u : min.Y + (size.Y - text.Y) / 2f - 2f * u;
        float bright = 0.5f + 0.4f * near;
        float4 a = MenuLook.Amber;
        uint ink = ImGui.ColorConvertFloat4ToU32(new float4(1f + (a.X - 1f) * lit, 1f + (a.Y - 1f) * lit, 1f + (a.Z - 1f) * lit, (bright + (1f - bright) * lit) * dim * MenuLook.Fade));
        dl.AddText(new float2(x, y), ink, name);
        ImGui.PopFont();
        for (int i = 0; i < stars; i++)
            Star(dl, new float2(x + text.X + 13f * u + i * 12f * u, y + text.Y / 2f - 1f * u), 4.5f * u, ink);
        if (lit > 0.01f)
        {
            // the flare under the word chosen: from the word's start, thinning to nothing past its end
            float line = y + text.Y, reach = (text.X + 60f * u) * lit;
            dl.AddRectFilledMultiColor(new float2(x, line), new float2(x + reach, line + 2f * u), Amber(lit * dim), Amber(0f), Amber(0f), Amber(lit * dim));
        }
        if (says != null)
            dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new float2(x, y + text.Y + 7f * u), MenuLook.White((0.42f + 0.2f * lit) * dim), says, min.X + size.X - x);
        return clicked;
    }

    private static void Star(ImDrawListPtr dl, float2 c, float r, uint ink)
    {
        Span<float2> points = stackalloc float2[10];
        for (int i = 0; i < 10; i++)
        {
            float a = i * MathF.PI / 5f - MathF.PI / 2f, radius = i % 2 == 0 ? r : r * 0.42f;
            points[i] = new float2(c.X + MathF.Cos(a) * radius, c.Y + MathF.Sin(a) * radius);
        }
        // a star is not convex: its five points as triangles on a middle pentagon
        for (int i = 0; i < 5; i++)
            dl.AddTriangleFilled(points[(i * 2 + 9) % 10], points[i * 2], points[i * 2 + 1], ink);
        Span<float2> inner = stackalloc float2[5];
        for (int i = 0; i < 5; i++)
            inner[i] = points[i * 2 + 1];
        dl.AddConvexPolyFilled(inner, ink);
    }

    /// The logo's glint: four thin points.
    private static void Glint(ImDrawListPtr dl, float2 p, float s, uint ink)
    {
        dl.AddQuadFilled(new float2(p.X - s, p.Y), new float2(p.X, p.Y - s * 0.24f), new float2(p.X + s, p.Y), new float2(p.X, p.Y + s * 0.24f), ink);
        dl.AddQuadFilled(new float2(p.X, p.Y - s), new float2(p.X + s * 0.24f, p.Y), new float2(p.X, p.Y + s), new float2(p.X - s * 0.24f, p.Y), ink);
    }

    /// A stretch of a circle, angles in radians clockwise from the right.
    private static void Arc(ImDrawListPtr dl, float2 c, float r, float from, float to, uint ink, float thickness)
    {
        if (to - from < 0.005f)
            return;
        int n = Math.Clamp((int)((to - from) / 0.08f) + 2, 2, 64);
        Span<float2> points = stackalloc float2[n];
        for (int i = 0; i < n; i++)
        {
            float a = from + (to - from) * i / (n - 1);
            points[i] = new float2(c.X + MathF.Cos(a) * r, c.Y + MathF.Sin(a) * r);
        }
        dl.AddPolyline(points, ink, ImDrawFlags.None, thickness);
    }

    /// <summary>
    /// A figure on an arc: a thin line from seven o'clock round to five, filled as far as the value, the glint at
    /// the head of the fill, the value written inside and its picture and name under. The tick outside the arc is
    /// the campaign's own figure; the fill leans green where the value is kinder than that, red where it is harsher.
    /// Changed by dragging up or down (or sideways), or with the wheel.
    /// </summary>
    private static void Gauge(string icon, string name, string value, ref double figure, double least, double most, double step, double usual, bool moreIsKind, float width, float u, bool enabled)
    {
        var size = new float2(width, 126f * u);
        float2 min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##gauge_" + name, in size);
        bool over = enabled && ImGui.IsItemHovered(), held = enabled && ImGui.IsItemActive();
        ImGuiIOPtr io = ImGui.GetIO();
        if (held)
        {
            if (_turning != name)
                (_turning, _turned) = (name, figure);
            _turned = Math.Clamp(_turned + (io.MouseDelta.X - io.MouseDelta.Y) * (most - least) / (260.0 * u), least, most);
            figure = Math.Clamp(Math.Round(_turned / step) * step, least, most);
        }
        else
        {
            if (_turning == name)
                _turning = null;
            if (over && io.MouseWheel != 0f)
                figure = Math.Clamp(Math.Round((figure + Math.Sign(io.MouseWheel) * step) / step) * step, least, most);
        }
        Down.TryGetValue(name, out float near);
        Down[name] = near = Glide(near, over || held ? 1f : 0f, 14f);
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float dim = enabled ? 1f : 0.3f;

        double off = figure >= usual ? (figure - usual) / Math.Max(most - usual, 1e-9) : (figure - usual) / Math.Max(usual - least, 1e-9);
        float kindness = (float)Math.Clamp(moreIsKind ? off : -off, -1.0, 1.0);
        float4 colour = kindness >= 0f ? Mix(MenuLook.Amber, Kind, MathF.Min(1f, kindness * 1.6f)) : Mix(MenuLook.Amber, Harsh, MathF.Min(1f, -kindness * 1.6f));

        var c = new float2(min.X + width / 2f, min.Y + 48f * u);
        float r = 42f * u;
        float At(double v) => (0.75f + 1.5f * (float)((v - least) / (most - least))) * MathF.PI;
        float2 On(float angle, float radius) => new float2(c.X + MathF.Cos(angle) * radius, c.Y + MathF.Sin(angle) * radius);
        float now = At(figure), mark = At(usual);
        Arc(dl, c, r, At(least), At(most), MenuLook.White((0.16f + 0.1f * near) * dim), 2f * u);
        Arc(dl, c, r, At(least), now, MenuLook.Ink(colour, dim), 3f * u);
        dl.AddLine(On(mark, r + 4f * u), On(mark, r + 9f * u), MenuLook.White(0.7f * dim), 1.5f * u);
        Glint(dl, On(now, r), (6f + 3f * near) * u, MenuLook.White(dim));

        Logo.PushTitleFont(25f * u);
        float2 text = ImGui.CalcTextSize(value);
        dl.AddText(new float2(c.X - text.X / 2f, c.Y - text.Y / 2f), MenuLook.White((0.85f + 0.15f * near) * dim), value);
        ImGui.PopFont();

        ConsoleStyle.PushLabelFont();
        float2 label = ImGui.CalcTextSize(name);
        float picture = 18f * u, row = picture + 6f * u + label.X, y = min.Y + 108f * u;
        bool pictured = Icon(dl, icon, new float2(c.X - row / 2f + picture / 2f, y), picture, 0.8f * dim);
        dl.AddText(new float2(pictured ? c.X - row / 2f + picture + 6f * u : c.X - label.X / 2f, y - label.Y / 2f), MenuLook.White(0.55f * dim), name);
        ConsoleStyle.PopFont();
    }

    // ---- the world ---------------------------------------------------------------------------------------------------

    /// A world as a drawing: its stars' colours, and its planets (colour, radius in u, moons, rings), with a count in words.
    private sealed record Sketch(List<float4> Stars, List<(float4 Colour, float Radius, int Moons, bool Rings)> Planets, string Says);

    private static readonly Dictionary<string, Sketch?> Sketches = new();

    private static string NameOf(SystemInfo world) => world.GetName() is { Length: > 0 } n ? n : world.Id;

    private static Sketch? SketchOf(SystemInfo world)
    {
        if (Sketches.TryGetValue(world.Id, out Sketch? known))
            return known;
        Sketch? sketch = null;
        try
        {
            List<AstronomicalTemplate> bodies = world.BodyTemplates();
            List<StellarBodyTemplate> stars = bodies.OfType<StellarBodyTemplate>().ToList();
            HashSet<string> starIds = stars.Select(s => s.Id).ToHashSet(), pairIds = bodies.OfType<BarycenterTemplate>().Select(b => b.Id).ToHashSet();
            List<CelestialTemplate> round = bodies.OfType<CelestialTemplate>().Where(b => b is not MinorBodyTemplate).ToList();
            static string Parent(AstronomicalTemplate b) => b.ParentBody?.Value?.Id ?? b.ParentBody?.Ref ?? "";
            static double Radius(CelestialTemplate b) => (double)b.MeanRadius is var r && r > 0 ? r : 3e6;
            // round a barycentre (Pluto and Charon), the larger body is the planet and the others its moons
            Dictionary<string, CelestialTemplate> lead = round.Where(b => pairIds.Contains(Parent(b))).GroupBy(Parent)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(Radius).First());
            bool Planet(CelestialTemplate b) => Parent(b).Length == 0 || starIds.Contains(Parent(b)) || (lead.TryGetValue(Parent(b), out CelestialTemplate? first) && first == b);
            List<CelestialTemplate> planets = round.Where(Planet).ToList();
            int MoonsOf(CelestialTemplate p) => round.Count(m => !Planet(m) && (Parent(m) == p.Id || (pairIds.Contains(Parent(p)) && Parent(m) == Parent(p))));
            int moons = round.Count - planets.Count;
            static string Count(int n, string what) => n == 0 ? "" : n == 1 ? $"1 {what}" : $"{n} {what}s";
            sketch = new Sketch(
                stars.Select(s => Mix(new float4(s.ColorRgb.R, s.ColorRgb.G, s.ColorRgb.B, 1f), new float4(1f, 1f, 1f, 1f), 0.35f)).ToList(),
                planets.Select(p => (new float4(p.ColorRgb.R, p.ColorRgb.G, p.ColorRgb.B, 1f),
                    1.7f + 2.1f * (float)Math.Clamp(Math.Log10(Radius(p) / 1e6), 0.0, 2.0), MoonsOf(p), p.RingsReference != null)).ToList(),
                string.Join(" · ", new[] { Count(stars.Count, "star"), Count(planets.Count, "planet"), Count(moons, "moon") }.Where(s => s.Length > 0)));
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] the picture of '{world.Id}': {ex.Message}");
        }
        return Sketches[world.Id] = sketch;
    }

    /// The world drawn: its star (others, smaller, about it), and its planets in a row out from it, each with its
    /// colour, its size (by the logarithm, or the giants would hide the rest), a line for rings, dots for moons.
    private static void Orrery(ImDrawListPtr dl, Sketch s, float2 min, float2 size, float u)
    {
        float y = min.Y + size.Y / 2f, x = min.X + 10f * u, end = min.X + size.X;
        dl.AddRectFilledMultiColor(new float2(x, y - 0.5f * u), new float2(end, y + 0.5f * u), MenuLook.White(0.22f), MenuLook.White(0f), MenuLook.White(0f), MenuLook.White(0.22f));
        int suns = Math.Min(s.Stars.Count, 5);
        for (int i = suns - 1; i >= 0; i--)
        {
            float r = (i == 0 ? 7.5f : 3.6f) * u;
            var c = new float2(x + (i == 0 ? 0f : (6f + i * 6f) * u), y + (i == 0 ? 0f : (i % 2 == 0 ? 9f : -9f) * u));
            dl.AddCircleFilled(c, r * 2f, MenuLook.Ink(s.Stars[i], 0.12f), 24);
            dl.AddCircleFilled(c, r * 1.4f, MenuLook.Ink(s.Stars[i], 0.25f), 24);
            dl.AddCircleFilled(c, r, MenuLook.Ink(s.Stars[i]), 24);
        }
        if (suns == 0)
            x -= 14f * u;
        int n = Math.Min(s.Planets.Count, 11);
        float from = x + (suns > 1 ? 44f : 26f) * u, pitch = n > 1 ? MathF.Min((end - 10f * u - from) / (n - 1), 22f * u) : 0f;
        for (int i = 0; i < n; i++)
        {
            (float4 colour, float radius, int moons, bool rings) = s.Planets[i];
            var c = new float2(from + pitch * i, y);
            float r = radius * u;
            if (rings)
                dl.AddLine(new float2(c.X - r * 2f, c.Y + r * 0.55f), new float2(c.X + r * 2f, c.Y - r * 0.55f), MenuLook.Ink(colour, 0.75f), 1.2f * u);
            dl.AddCircleFilled(c, r, MenuLook.Ink(colour), 20);
            for (int m = 0; m < Math.Min(moons, 3); m++)
                dl.AddCircleFilled(new float2(c.X + r + (1.5f + m * 3f) * u, c.Y - r - (2.5f - m * 1.6f) * u), 1.1f * u, MenuLook.White(0.75f), 8);
        }
    }

    /// A world on a line: its drawing, its name, and under the name what is in it (and that choosing it switches world).
    private static void WorldRow(ImDrawListPtr dl, SystemInfo world, float2 min, float2 size, float u, bool over, bool chosen, string loaded)
    {
        Sketch? sketch = SketchOf(world);
        float picture = 176f * u, x = min.X + 6f * u;
        if (sketch != null)
            Orrery(dl, sketch, new float2(x, min.Y + 4f * u), new float2(picture, size.Y - 8f * u), u);
        x += picture + 16f * u;
        Logo.PushTitleFont(24f * u);
        dl.AddText(new float2(x, min.Y + 4f * u), chosen ? Amber() : MenuLook.White(over ? 1f : 0.8f), NameOf(world).ToUpperInvariant());
        ImGui.PopFont();
        dl.AddText(new float2(x + 1f * u, min.Y + 29f * u), MenuLook.White(0.45f), sketch?.Says ?? "");
        if (world.Id != loaded)
        {
            // at the row's right end (left of the box's arrow), small: this one is not the world running
            ConsoleStyle.PushLabelFont();
            const string note = "SWITCHES WORLD";
            dl.AddText(new float2(min.X + size.X - ImGui.CalcTextSize(note).X - 38f * u, min.Y + 9f * u), MenuLook.White(0.4f), note);
            ConsoleStyle.PopFont();
        }
    }

    /// The worlds as a drop-down, each a drawing of itself. `loaded`: the world running now. Returns the one chosen.
    public static int WorldBox(IReadOnlyList<SystemInfo> worlds, int chosen, string loaded, float width, float u)
    {
        var size = new float2(width, 50f * u);
        float2 min = ImGui.GetCursorScreenPos(), max = min + size;
        if (ImGui.InvisibleButton("##world", in size))
            ImGui.OpenPopup("##worlds");
        bool over = ImGui.IsItemHovered();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        WorldRow(dl, worlds[chosen], min, size, u, over, false, loaded);
        // what says it opens: a small arrow at its right end, and a line under it as under a field
        float cx = max.X - 16f * u, cy = min.Y + size.Y / 2f;
        dl.AddTriangleFilled(new float2(cx - 6f * u, cy - 3f * u), new float2(cx + 6f * u, cy - 3f * u), new float2(cx, cy + 4f * u), MenuLook.White(over ? 1f : 0.55f));
        dl.AddRectFilledMultiColor(new float2(min.X, max.Y - 1.5f * u), max, MenuLook.White(over ? 0.9f : 0.5f), MenuLook.White(0.08f), MenuLook.White(0.08f), MenuLook.White(over ? 0.9f : 0.5f));

        int now = chosen;
        // under the box, or over it when the screen ends first (the list must stay inside the game's window)
        ImGuiViewportPtr vp = ImGui.GetMainViewport();
        float list = worlds.Count * 50f * u + 10f * u;
        bool under = max.Y + 4f * u + list <= vp.Pos.Y + vp.Size.Y - 6f * u;
        ImGui.SetNextWindowPos(new float2(min.X, under ? max.Y + 4f * u : min.Y - 4f * u - list), ImGuiCond.Always, (float2?)null);
        ImGui.SetNextWindowSize(new float2(width, 0f), ImGuiCond.Always);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new float4(0.025f, 0.035f, 0.065f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Border, new float4(1f, 1f, 1f, 0.22f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(4f * u, 4f * u));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, 0f));
        if (ImGui.BeginPopup("##worlds"))
        {
            ImDrawListPtr rows = ImGui.GetWindowDrawList();
            var row = new float2(ImGui.GetContentRegionAvail().X, 50f * u);
            for (int i = 0; i < worlds.Count; i++)
            {
                float2 at = ImGui.GetCursorScreenPos();
                if (ImGui.InvisibleButton("##world_" + i, in row))
                {
                    now = i;
                    ImGui.CloseCurrentPopup();
                }
                bool on = ImGui.IsItemHovered();
                if (on)
                    rows.AddRectFilled(at, at + row, MenuLook.White(0.07f));
                WorldRow(rows, worlds[i], at, row, u, on, i == chosen, loaded);
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        ImGui.PopStyleColor();
        return now;
    }

    /// A box to tick, with its name and what its present state means; true when clicked.
    public static bool Tick(string name, string says, bool on, float width, float u)
    {
        var size = new float2(width, 36f * u);
        float2 min = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton("##tick_" + name, in size);
        bool over = ImGui.IsItemHovered();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        Down.TryGetValue(name, out float fill);
        Down[name] = fill = Glide(fill, on ? 1f : 0f, 16f);
        var boxMin = new float2(min.X + 2f * u, min.Y + 9f * u);
        var boxMax = boxMin + new float2(17f * u);
        dl.AddRect(boxMin, boxMax, on ? Amber() : MenuLook.White(over ? 0.95f : 0.5f), 0f, ImDrawFlags.None, 1.3f * u);
        if (fill > 0.01f)
            dl.AddRectFilled(boxMin + new float2(4f * u), boxMax - new float2(4f * u), Amber(fill));
        ConsoleStyle.PushLabelFont();
        dl.AddText(new float2(min.X + 32f * u, min.Y + 3f * u), MenuLook.White(0.55f), name);
        ConsoleStyle.PopFont();
        dl.AddText(new float2(min.X + 32f * u, min.Y + 18f * u), MenuLook.White(over ? 0.95f : 0.78f), says);
        return clicked;
    }
}
