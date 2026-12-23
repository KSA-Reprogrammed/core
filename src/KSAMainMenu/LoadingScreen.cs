// The loading screen: a proper loading icon (a rocket orbiting a planet), with the loading info at the bottom of the
// page.
//
// KSA's own loading screen is centred grey text on black (Loading.DrawUi). This replaces it while KSA loads:
// - a slideshow of screenshots, crossfading with a slow zoom. Pictures come from the player's LoadingImages/ folder (drop
//   any png/jpg in) and from the installed KSA_Splash_Screen mod's Assets (credits as that mod gives them);
// - the logo top-left;
// - a bottom bar: the loading icon (the kitten planet with a rocket going round it; KSP's animation after an export),
//   KSA's loading state, the tasks under way, VRAM, and the picture's credit.
// Pictures go to the GPU (ImageTexture) one per frame, but only before ModLibrary.LoadAll: on some GPUs KSA's texture
// streaming shares the graphics queue, and uploading while KSA binds every mod's textures lost the device on the first
// Kerbol load. So up to MaxSlides pictures are uploaded early (during the world picker or the first
// loading steps), the slideshow cycles through those, and nothing is uploaded or freed again until the game runs.

using System.Diagnostics;
using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Logging;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KSAMainMenu;

internal static class LoadingScreen
{
    private sealed record Slide(string Path, string Credit);

    private static readonly Dictionary<string, string> SplashCredits = new()
    {
        ["image1.png"] = "ecruteakcity", ["image2.png"] = "Guitarkittens", ["image3.png"] = "unknown",
        ["image4.png"] = "Daishi", ["image5.png"] = "Daishi", ["image6.png"] = "Daishi",
        ["image7.png"] = "RocketWerkz", ["image8.png"] = "RocketWerkz", ["image9.png"] = "RocketWerkz",
        ["image10.png"] = "RocketWerkz", ["image11.png"] = "RocketWerkz",
    };

    private const double SlideSeconds = 7.0, FadeSeconds = 1.2;

    private static readonly AccessTools.FieldRef<Loading, List<LoadTask>> Tasks = AccessTools.FieldRefAccess<Loading, List<LoadTask>>("_tasks");
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static List<Slide>? _slides;
    private static readonly Dictionary<int, ImageTexture> _gpu = new();
    private static readonly List<(ImageTexture Tex, int Frames)> _retire = new();
    private static readonly HashSet<int> _failed = new();
    private static bool _broken;
    public static bool Broken => _broken;
    private static bool _released;

    private const int MaxSlides = 5;
    private static bool _frozen;          // KSA is loading mod content: no GPU work from us until the game runs
    private static int _nextToTry;
    private static readonly List<int> _ready = new();   // slides on the GPU, in show order

    public static void Patch(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(Loading), nameof(Loading.DrawUi)),
            prefix: new HarmonyMethod(typeof(LoadingScreen), nameof(BeforeDrawUi)));
        h.Patch(AccessTools.Method(typeof(ModLibrary), nameof(ModLibrary.LoadAll)),
            prefix: new HarmonyMethod(typeof(LoadingScreen), nameof(Freeze)));
    }

    private static void Freeze() => _frozen = true;

    private static List<Slide> FindSlides()
    {
        var list = new List<Slide>();
        string own = Path.Combine(ModFolders.Data, "LoadingImages");
        if (Directory.Exists(own))
            foreach (string f in Directory.GetFiles(own).Where(IsImage).OrderBy(f => f))
                list.Add(new Slide(f, CreditFor(f)));
        string gameDir = Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? ".";
        string splash = Path.Combine(gameDir, "Content", "KSA_Splash_Screen-v1.0.0", "Assets");
        if (Directory.Exists(splash))
            foreach (string f in Directory.GetFiles(splash).Where(IsImage).OrderBy(f => f))
                list.Add(new Slide(f, SplashCredits.GetValueOrDefault(Path.GetFileName(f), "")));
        // a different order every launch
        var rng = new Random();
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        DefaultCategory.Log.Info($"[KSAMainMenu] loading screen: {list.Count} pictures");
        return list;
    }

    private static bool IsImage(string f) => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                             f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                             f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    /// "credit.txt" next to the pictures: lines of "file = credit"; else no credit.
    private static string CreditFor(string file)
    {
        try
        {
            string txt = Path.Combine(Path.GetDirectoryName(file)!, "credits.txt");
            if (File.Exists(txt))
                foreach (string line in File.ReadAllLines(txt))
                {
                    string[] kv = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (kv.Length == 2 && kv[0].Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))
                        return kv[1];
                }
        }
        catch
        {
            // no credit
        }
        return "";
    }

    private static bool BeforeDrawUi(Loading __instance)
    {
        if (_broken)
            return true;
        try
        {
            Draw(__instance);
            return false;
        }
        catch (Exception ex)
        {
            _broken = true;
            DefaultCategory.Log.Warning($"[KSAMainMenu] loading screen off, KSA's own is back: {ex}");
            return true;
        }
    }

    /// The loading screen for one more frame, over the game's picture (Menu.Frame, until the menu has opened).
    public static void Hold()
    {
        if (_broken || _released || Loading.Current is not { } loading)
            return;
        try
        {
            Draw(loading);
        }
        catch (Exception ex)
        {
            _broken = true;
            DefaultCategory.Log.Warning($"[KSAMainMenu] loading screen not held: {ex.Message}");
        }
    }

    private static void Draw(Loading loading)
    {
        _slides ??= FindSlides();
        double t = Clock.Elapsed.TotalSeconds;
        // upload a few pictures while it's safe (see the header), one per frame
        if (!_frozen && !_iconTried)
            LoadIcon();
        if (!_frozen && _ready.Count < MaxSlides && _nextToTry < _slides.Count)
        {
            int i = _nextToTry++;
            Upload(i);
            if (_gpu.ContainsKey(i))
                _ready.Add(i);
        }
        int count = _ready.Count;
        int slot = count == 0 ? -1 : (int)(t / SlideSeconds) % count;
        int index = slot < 0 ? -1 : _ready[slot];
        double inSlide = t % SlideSeconds;
        int previous = count == 0 ? -1 : _ready[(slot - 1 + count) % count];
        bool fading = count > 1 && t >= SlideSeconds && inSlide < FadeSeconds;

        ImGuiViewportPtr vp = ImGui.GetMainViewport();
        float2 pos = vp.Pos, size = vp.Size;
        float s = GameSettings.GetInterfaceScale();
        ImDrawListPtr bg = ImGui.GetBackgroundDrawList(vp);
        bg.AddRectFilled(pos, pos + size, Col(0.02f, 0.02f, 0.04f));
        if (index >= 0)
        {
            if (fading)
            {
                DrawSlide(bg, previous, pos, size, 1f, SlideSeconds + inSlide);
                DrawSlide(bg, index, pos, size, (float)(inSlide / FadeSeconds), inSlide);
            }
            else
                DrawSlide(bg, index, pos, size, 1f, inSlide);
        }

        if (Setup.Active)
        {
            Busy.Stop();
            Setup.Draw(pos, size, s, t);
            return;
        }
        if (WorldPicker.Active)
        {
            Busy.Stop();
            WorldPicker.Draw(pos, size, s, t);
            return;
        }
        Busy.Start();
        TrackState(loading.StateText);

        ImGui.SetNextWindowPos(pos, ImGuiCond.Always, (float2?)null);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.SetNextWindowViewport(vp.ID);
        ImGui.Begin("###KSAMainMenuLoading", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoMove |
                                             ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings);
        ImDrawListPtr dl = ImGui.GetWindowDrawList();

        // top shade for the logo, bottom bar for the info
        float barH = 128f * s;
        for (int i = 0; i < 24; i++)
        {
            float a = 0.55f * (1f - i / 24f);
            dl.AddRectFilled(pos + new float2(0f, i * 10f * s), pos + new float2(size.X, (i + 1) * 10f * s), Col(0f, 0f, 0f, a * 0.6f));
            float yb = size.Y - barH - (i + 1) * 8f * s;
            dl.AddRectFilled(pos + new float2(0f, yb), pos + new float2(size.X, yb + 8f * s), Col(0f, 0f, 0f, 0.82f * (1f - i / 24f)));
        }
        dl.AddRectFilled(pos + new float2(0f, size.Y - barH), pos + size, Col(0f, 0f, 0f, 0.82f));
        dl.AddLine(pos + new float2(0f, size.Y - barH), pos + new float2(size.X, size.Y - barH), Col(0.98f, 0.62f, 0.22f, 0.6f), 2f);

        Logo.Draw(dl, pos + new float2(40f * s, 34f * s), 520f * s);

        // the loading icon with the loading text right beside it, the two centred on the bar together
        float iconR = 30f * s;
        float2 icon = new float2(pos.X + 40f * s + iconR * 1.8f, pos.Y + size.Y - barH * 0.5f);
        DrawIcon(dl, icon, iconR, t);

        string tasks;
        List<LoadTask> list = Tasks(loading);
        lock (list)
            tasks = string.Join("   ·   ", list.Select(k => k.Name));
        string vram = Program.GetRenderer().GetDeviceLocalMemoryUsage(out var used, out var budget) ? $"VRAM ~{used} / ~{budget}" : "";
        float stateH = 34f * s, lineH = 22f * s;
        float blockH = stateH + (tasks.Length > 0 ? lineH : 0f) + (vram.Length > 0 ? lineH : 0f);
        float x = icon.X + iconR * 1.75f + 22f * s;     // just clear of the orbit ring
        float y = icon.Y - blockH / 2f - 2f * s;
        Logo.PushTitleFont(stateH);
        dl.AddText(new float2(x, y), Col(1f, 0.98f, 0.93f), loading.StateText.ToUpperInvariant() + Dots(t));
        ImGui.PopFont();
        y += stateH;
        ImGui.PushFont(ImGui.GetFont(), 19f * s);
        float barX0 = Math.Max(x + 560f * s, pos.X + size.X * 0.42f);
        if (tasks.Length > 0)
        {
            // cut short of the progress bars
            float room = barX0 - 28f * s - x;
            if (ImGui.CalcTextSize(tasks).X > room)
            {
                while (tasks.Length > 1 && ImGui.CalcTextSize(tasks + "...").X > room)
                    tasks = tasks[..^1];
                tasks = tasks.TrimEnd(' ', '·') + "...";
            }
            dl.AddText(new float2(x, y), Col(0.62f, 0.84f, 1f, 0.9f), tasks);
            y += lineH;
        }
        if (vram.Length > 0)
            dl.AddText(new float2(x, y), Col(1f, 1f, 1f, 0.45f), vram);
        DrawBars(dl, pos, size, s, icon.Y, barX0);
        if (index >= 0 && _slides[index].Credit.Length > 0)
        {
            string credit = "Picture: " + _slides[index].Credit;
            float w = ImGui.CalcTextSize(credit).X;
            dl.AddText(pos + new float2(size.X - w - 32f * s, size.Y - 40f * s), Col(1f, 1f, 1f, 0.55f), credit);
        }
        ImGui.PopFont();
        ImGui.End();
    }

    // KSP's loading animation, from the player's export: planets going round the sun counter-clockwise, their trails
    // fading behind them. The sun, which doesn't turn, is a picture; a picture turned came out staircased here, so the
    // rest is lines and circles. ksp_loading.json has each orbit in 64ths of the icon's half: the radius of its ring and
    // its planet, the angle it starts at and its degrees a second, the trail's alpha at its far end.
    private sealed record Orbit(float Ring, float Planet, float Start, float Speed, float Trail, int[] Colour);
    private static Orbit[] _orbits = [];
    private static ImageTexture? _sun;
    private static bool _iconTried;

    private static void LoadIcon()
    {
        _iconTried = true;
        string orbits = Path.Combine(CareerSetup.IconFolder, "ksp_loading.json");
        if (!File.Exists(orbits))
            return;
        _orbits = JsonSerializer.Deserialize<Orbit[]>(File.ReadAllText(orbits)) ?? [];
        _sun = ImageTexture.Load(Path.Combine(CareerSetup.IconFolder, "ksp_loading_sun.png"));
    }

    private static void DrawIcon(ImDrawListPtr dl, float2 c, float r, double t)
    {
        if (_sun == null)
        {
            Logo.DrawEmblem(dl, c, r, t * 2.4, rocket: true);
            return;
        }
        float half = r * 1.75f, k = half / 64f;
        dl.AddImage(_sun.Handle, c - new float2(half), c + new float2(half), new float2(0f), new float2(1f), Col(1f, 1f, 1f));

        const int Segments = 120;
        float width = MathF.Max(1f, 1.6f * k);
        foreach (Orbit o in _orbits)
        {
            uint colour = Col(o.Colour[0] / 255f, o.Colour[1] / 255f, o.Colour[2] / 255f);
            float at = (o.Start + (float)(t * o.Speed % 360.0)) * MathF.PI / 180f;
            float2 Point(float a) => c + new float2(MathF.Cos(a), -MathF.Sin(a)) * (o.Ring * k);
            float2 prev = Point(at);
            for (int i = 1; i <= Segments; i++)
            {
                float u = (float)i / Segments;
                float2 next = Point(at - u * MathF.Tau);
                float alpha = 1f + (o.Trail - 1f) * (u - 0.5f / Segments);
                dl.AddLine(prev, next, (colour & 0x00FFFFFFu) | ((uint)(alpha * 255f) << 24), width);
                prev = next;
            }
            dl.AddCircleFilled(Point(at), o.Planet * k, colour, 32);
        }
    }

    // Progress. KSA names its loading stages (StateText) but gives no fractions, so the bars run on time: each launch
    // writes how long every stage took (loading-times.txt), and the next fills against those. The
    // first launch has no times: the total creeps on with each stage and each stage's bar eases towards full.
    // Time in the world picker doesn't count.
    private static readonly Stopwatch Busy = new();
    private static string? _state;
    private static double _stateAt;
    private static readonly List<(string State, double At)> _seen = new();
    private static List<(string State, double At)>? _times;
    private static double _timesTotal;
    private static int _timesIndex = -1;
    private static float _shownAll, _shownStage;

    private static string TimesPath => ModFolders.Cached("loading-times.txt");

    private static void TrackState(string state)
    {
        if (_times == null)
        {
            _times = new List<(string, double)>();
            try
            {
                if (File.Exists(TimesPath))
                    foreach (string line in File.ReadAllLines(TimesPath))
                    {
                        string[] kv = line.Split('\t', 2);
                        if (kv.Length == 2 && double.TryParse(kv[0], System.Globalization.CultureInfo.InvariantCulture, out double at))
                        {
                            if (kv[1] == "END")
                                _timesTotal = at;
                            else
                                _times.Add((kv[1], at));
                        }
                    }
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Warning($"[KSAMainMenu] loading-times.txt unreadable: {ex.Message}");
            }
        }
        if (state == _state)
            return;
        _state = state;
        _stateAt = Busy.Elapsed.TotalSeconds;
        _seen.Add((state, _stateAt));
        _shownStage = 0f;
        // the same stage further on in last launch's list (never back: names can repeat)
        for (int i = _timesIndex + 1; i < _times.Count; i++)
            if (_times[i].State == state)
            {
                _timesIndex = i;
                break;
            }
    }

    private static void SaveTimes()
    {
        if (_seen.Count == 0)
            return;
        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            File.WriteAllLines(TimesPath, _seen.Select(x => x.At.ToString("0.###", inv) + "\t" + x.State)
                .Append(Busy.Elapsed.TotalSeconds.ToString("0.###", inv) + "\tEND"));
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] couldn't write loading-times.txt: {ex.Message}");
        }
    }

    private static (float All, float Stage) Progress()
    {
        double now = Busy.Elapsed.TotalSeconds, inStage = now - _stateAt;
        if (_times is { Count: > 0 } && _timesTotal > 0 && _timesIndex >= 0 && _times[_timesIndex].State == _state)
        {
            double start = _times[_timesIndex].At;
            double end = _timesIndex + 1 < _times.Count ? _times[_timesIndex + 1].At : _timesTotal;
            double stage = end - start > 0.001 ? Math.Min(inStage / (end - start), 0.97) : 1.0;
            return ((float)Math.Min((start + stage * (end - start)) / _timesTotal, 0.99), (float)stage);
        }
        float guess = 1f - (float)Math.Exp(-inStage / 3.0);
        if (_timesTotal > 0)        // a stage last launch didn't have: carry on by the clock
            return ((float)Math.Min(now / _timesTotal, 0.99), guess);
        return (Math.Min((_seen.Count - 1 + guess) / 30f, 0.97f), guess);
    }

    // The overall bar and, under it, the current stage's: right of the loading text, not out at a wide screen's edge.
    private static void DrawBars(ImDrawListPtr dl, float2 pos, float2 size, float s, float midY, float x0)
    {
        (float all, float stage) = Progress();
        _shownAll = Math.Max(_shownAll, _shownAll + (all - _shownAll) * 0.12f);
        _shownStage = Math.Max(_shownStage, _shownStage + (stage - _shownStage) * 0.2f);
        float x1 = Math.Min(pos.X + size.X - 48f * s, x0 + 1100f * s);
        if (x1 - x0 < 160f * s)
            return;
        float top = midY - 12f * s, h = 16f * s;

        dl.AddRectFilled(new float2(x0, top), new float2(x1, top + h), Col(0f, 0f, 0f, 0.6f));
        float fill = x0 + (x1 - x0) * _shownAll;
        if (fill > x0 + 1f)
        {
            dl.AddRectFilledMultiColor(new float2(x0, top), new float2(fill, top + h),
                Col(1f, 0.78f, 0.38f), Col(1f, 0.78f, 0.38f), Col(0.86f, 0.42f, 0.1f), Col(0.86f, 0.42f, 0.1f));
            dl.AddRectFilled(new float2(x0, top + 1f * s), new float2(fill, top + h * 0.42f), Col(1f, 1f, 1f, 0.16f));
        }
        dl.AddRect(new float2(x0, top), new float2(x1, top + h), Col(1f, 1f, 1f, 0.22f), 0f, ImDrawFlags.None, MathF.Max(1f, s));

        float sTop = top + h + 7f * s, sH = 5f * s;
        dl.AddRectFilled(new float2(x0, sTop), new float2(x1, sTop + sH), Col(0f, 0f, 0f, 0.6f));
        dl.AddRectFilled(new float2(x0, sTop), new float2(x0 + (x1 - x0) * _shownStage, sTop + sH), Col(0.62f, 0.84f, 1f, 0.85f));

        string pct = $"{(int)(_shownAll * 100f)}%";
        Logo.PushTitleFont(26f * s);
        dl.AddText(new float2(x1 - ImGui.CalcTextSize(pct).X, top - 30f * s), Col(1f, 0.98f, 0.93f), pct);
        ImGui.PopFont();
    }

    private static string Dots(double t) => new string('.', 1 + (int)(t * 2.0) % 3);

    // cover the screen (crop to its aspect) with a slow zoom over the slide
    private static void DrawSlide(ImDrawListPtr dl, int i, float2 pos, float2 size, float alpha, double age)
    {
        if (!_gpu.TryGetValue(i, out ImageTexture? g) || alpha <= 0f)
            return;
        float screen = size.X / size.Y;
        float2 uv = g.Aspect > screen ? new float2(screen / g.Aspect, 1f) : new float2(1f, g.Aspect / screen);
        float zoom = 1f + 0.06f * (float)Math.Clamp(age / (SlideSeconds + FadeSeconds), 0.0, 1.0);
        uv /= zoom;
        float2 drift = new float2(0.012f, -0.008f) * (float)(age / SlideSeconds) * ((i & 1) == 0 ? 1f : -1f);
        float2 c = new float2(0.5f) + drift;
        float2 uv0 = c - uv * 0.5f, uv1 = c + uv * 0.5f;
        dl.AddImage(g.Handle, pos, pos + size, uv0, uv1, Col(1f, 1f, 1f, alpha));
    }

    private static void Upload(int i)
    {
        if (ImageTexture.Load(_slides![i].Path) is { } tex)
            _gpu[i] = tex;
        else
            _failed.Add(i);
    }

    // A texture may still be in use by frames in flight: forget it now, free it a few game frames later (TickAfterLoad).
    private static void Retire(int i)
    {
        if (_gpu.Remove(i, out ImageTexture? g))
            _retire.Add((g, 6));
    }

    /// Once the game runs (called every frame from the menu; acts once, a few frames in).
    public static void ReleaseAll()
    {
        if (_released)
            return;
        _released = true;
        SaveTimes();
        Busy.Stop();
        foreach (int k in _gpu.Keys.ToList())
            Retire(k);
        // the loading screen no longer ticks, so free them on the game's frames
        _pendingFree = 8;
    }

    private static int _pendingFree = -1;

    public static void TickAfterLoad()
    {
        if (_pendingFree < 0)
            return;
        if (--_pendingFree > 0)
            return;
        _pendingFree = -1;
        foreach ((ImageTexture tex, _) in _retire)
            tex.Free();
        _retire.Clear();
    }

    private static uint Col(float r, float g, float b, float a = 1f) => ImGui.ColorConvertFloat4ToU32(new float4(r, g, b, a));
}
