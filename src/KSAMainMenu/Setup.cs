// Fork (KSA Reprogrammed): the first start. The mod plays with what the player's own copy of Kerbal Space Program holds
// (parts, planets, space center, screens): nothing of it comes with it. This screen, where KSA's own start-up popup
// would be (as the world picker is), finds that copy, says which mods it needs and which it can also use, runs the
// export (tools/bridge.py, src/Shared/Exporter.cs) with its progress in sight, and restarts the game into what was
// made. A development instance has no exporter, and none of this.

using System.Diagnostics;
using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Logging;
using Brutal.Numerics;
using KSA;

namespace KSAMainMenu;

internal static class Setup
{
    public static bool Active;

    private static string Folder => Path.Combine(Exporter.Folder, "bridge");
    private static string Stamp => Path.Combine(Exporter.Folder, "ported", "bridge.json");

    /// There is no finished export, or it is not in the game.
    public static bool Needed
    {
        get
        {
            if (!Exporter.Here)
                return false;
            if (ModFolders.Content.StartsWith(ModFolders.Shipped, StringComparison.OrdinalIgnoreCase))
                return true;
            try
            {
                return !JsonDocument.Parse(File.ReadAllText(Stamp)).RootElement.TryGetProperty("complete", out var done) || !done.GetBoolean();
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    public static void OpenLogs() => Open(Path.GetDirectoryName(ModFolders.Logged("_"))!);

    /// The export marked as not made, what each part was made from still remembered, and the game restarted: the
    /// first-start screen shows again and makes anew only what changed.
    public static void Redo()
    {
        try
        {
            var kept = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(Stamp)) ?? new();
            kept.Remove("complete");
            File.WriteAllText(Stamp, JsonSerializer.Serialize(kept));
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] setup: the export's record was not changed: {ex.Message}");
        }
        Restarter.Restart(new LaunchRequest { System = GameSettings.Current.System.LastSystemId, Action = "menu" }, ask: false);
    }

    /// State: "yours" (in the player's KSP), "fetched" (beside the export), "fetch" (will be, when the export starts), "missing".
    /// Choice: one the player may leave out, ticked (On) or not; the bridge keeps the ticks for the next export.
    private sealed record Mod(string Id, string Name, string Kind, string Gives, string Link, string State, double Mb, bool Choice, bool On, string[] Needs, bool Recommended, string Have);
    private sealed record Job(string Title, string State, float Fraction, string Item, double Seconds, string Note);

    // what the bridge last said of this machine
    private static bool _kspFound, _ready, _asking, _again;
    private static string _kspPath = "", _kspHow = "", _kspWanted = "", _kspStore = "", _said = "";
    private static double _freeGb, _needGb, _fetchMb;
    private static int _minutes;
    private static List<Mod> _mods = new();
    private static List<string> _notes = new();
    // the export under way
    private static bool _exporting, _restart;
    private static string _state = "", _message = "";
    private static float _fraction;
    private static double _left;
    private static List<Job> _jobs = new();
    private static Process? _run;
    private static readonly Stopwatch Poll = new(), Done = new(), Shown = new();
    private static readonly bool Auto = Environment.GetEnvironmentVariable("KSAMAINMENU_SETUP") == "auto";
    private static readonly ImInputString PathBox = new(400, "");

    /// Runs the screen until the player plays without, or the game restarts into the export (blocking, like the picker).
    public static void Run()
    {
        Active = true;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cancel();
        Ask("status");
        while (Active && Loading.Current != null && !LoadingScreen.Broken)
            Loading.Current.OnFrame();
        Active = false;
    }

    // --- the bridge ---------------------------------------------------------------------------------------------

    /// Asks the bridge what is on this machine ("status"), or to take a KSP folder ("set-ksp", folder), off the frame.
    private static void Ask(params string[] arguments)
    {
        if (_asking)
            return;
        _asking = true;
        _said = "";
        Task.Run(() =>
        {
            try
            {
                ProcessStartInfo psi = Exporter.Run(arguments);
                psi.RedirectStandardOutput = psi.RedirectStandardError = true;
                using Process p = Process.Start(psi)!;
                p.ErrorDataReceived += (_, _) => { };
                p.BeginErrorReadLine();
                string text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(60000);
                Read(JsonDocument.Parse(text).RootElement);
                if (arguments[0] == "set-ksp" && p.ExitCode != 0)
                    _said = "That folder does not hold Kerbal Space Program (no GameData/Squad in it).";
            }
            catch (Exception ex)
            {
                _said = "The export tool did not answer: " + ex.Message;
                DefaultCategory.Log.Warning($"[KSAMainMenu] setup: bridge {arguments[0]} failed: {ex.Message}");
            }
            _asking = false;
        });
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static double Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static bool Yes(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static void Read(JsonElement status)
    {
        JsonElement ksp = status.GetProperty("ksp");
        _kspPath = Str(ksp, "path");
        _kspHow = Str(ksp, "how");
        _kspWanted = Str(ksp, "wanted");
        _kspStore = Str(ksp, "store");
        _mods = status.GetProperty("mods").EnumerateArray().Select(m => new Mod(Str(m, "id"), Str(m, "name"), Str(m, "kind"), Str(m, "gives"), Str(m, "link"),
            Str(m, "state"), Num(m, "mb"), Yes(m, "choice"), Yes(m, "on"),
            m.TryGetProperty("needs", out var needs) ? needs.EnumerateArray().Select(n => n.GetString() ?? "").ToArray() : [], Yes(m, "recommended"), Str(m, "have"))).ToList();
        _notes = status.GetProperty("notes").EnumerateArray().Select(n => n.GetString() ?? "").ToList();
        _freeGb = Num(status.GetProperty("disk"), "free_gb");
        _needGb = Num(status.GetProperty("disk"), "need_gb");
        _minutes = (int)Num(status, "minutes");
        _fetchMb = Num(status, "fetch_mb");
        _ready = Yes(status, "ready");
        _kspFound = Yes(ksp, "found");
        // An export was finished here before: a new version or the menu's "Redo the export" brought this screen back.
        _again = Num(status, "exported_at") > 0;
    }

    private static void Export()
    {
        try
        {
            File.Delete(Path.Combine(Folder, "run.json"));
            _run = Process.Start(Exporter.Run("run", Ticked()));
            _exporting = true;
            _state = "running";
            _message = "";
            _fraction = 0f;
            _jobs = new();
            Poll.Restart();
            DefaultCategory.Log.Info("[KSAMainMenu] setup: export started");
        }
        catch (Exception ex)
        {
            _said = "The export could not start: " + ex.Message;
        }
    }

    /// A tick pressed. Ticking one takes along what it needs (bridge_mods.json "needs"); unticking one, what needs it.
    /// One that needs a mod that is not to be had stays off, and the screen says which.
    private static void Toggle(Mod pressed)
    {
        bool on = !pressed.On;
        var turned = new HashSet<string> { pressed.Id };
        for (bool more = true; more;)
        {
            more = false;
            foreach (Mod m in _mods.Where(m => m.Choice && !turned.Contains(m.Id)))
                if (on ? _mods.Any(t => turned.Contains(t.Id) && t.Needs.Contains(m.Id)) : m.Needs.Any(turned.Contains))
                    more = turned.Add(m.Id);
        }
        string[] lacking = on ? _mods.Where(m => turned.Contains(m.Id) && m.State == "missing").Select(m => m.Name).ToArray() : [];
        if (lacking.Length > 0)
        {
            _said = $"{pressed.Name} stays off: it needs {string.Join(", ", lacking)} in your KSP.";
            return;
        }
        _mods = _mods.Select(m => turned.Contains(m.Id) ? m with { On = on } : m).ToList();
        Ask("status", Ticked());
    }

    /// The mods the player may leave out that are ticked, as the bridge's --with takes them (one argument, even empty).
    private static string Ticked() => "--with=" + string.Join(",", _mods.Where(m => m.Choice && m.On).Select(m => m.Id));

    private static void Cancel()
    {
        try
        {
            if (_run is { HasExited: false })
                File.WriteAllText(Path.Combine(Folder, "cancel"), "");
        }
        catch (Exception)
        {
            // Best effort: when the bridge is already gone or its folder cannot be written, there is nothing to cancel.
        }
    }

    /// Where the export is, from the file the bridge rewrites twice a second.
    private static void Follow()
    {
        if (Poll.Elapsed.TotalSeconds < 0.3)
            return;
        Poll.Restart();
        bool ended = _run is { HasExited: true };   // seen before the file is read: what it wrote last is then in it
        try
        {
            string file = Path.Combine(Folder, "run.json");
            if (File.Exists(file))
            {
                JsonElement run = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
                _state = Str(run, "state");
                _message = Str(run, "message");
                _fraction = (float)Num(run, "fraction");
                _left = Num(run, "left");
                _jobs = run.GetProperty("jobs").EnumerateArray().Select(j =>
                    new Job(Str(j, "title"), Str(j, "state"), (float)Num(j, "fraction"), Str(j, "item"), Num(j, "seconds"), Str(j, "note"))).ToList();
            }
        }
        catch (Exception)
        {
            // caught mid-write: the next look has it
        }
        if (_state == "running" && ended)
        {
            _state = "failed";
            _message = "The export stopped without saying why. Its notes are in " + Path.GetDirectoryName(ModFolders.Logged("_")) + ".";
        }
        if (_state == "done" && !Done.IsRunning)
            Done.Restart();
    }

    private static void Open(string what)
    {
        try
        {
            Process.Start(new ProcessStartInfo(what) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _said = "Could not open " + what + ": " + ex.Message;
        }
    }

    /// Windows' own folder window, off the frame; what is chosen goes to the bridge.
    private static void Browse()
    {
        if (_asking)
            return;
        Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (string a in new[] { "-NoProfile", "-STA", "-Command",
                             "Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.FolderBrowserDialog; " +
                             "$d.Description = 'The Kerbal Space Program folder (the one that holds GameData)'; $d.ShowNewFolderButton = $false; " +
                             "if ($d.ShowDialog() -eq 'OK') { $d.SelectedPath }" })
                    psi.ArgumentList.Add(a);
                using Process p = Process.Start(psi)!;
                string chosen = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                if (chosen.Length > 0)
                {
                    PathBox.SetValue(chosen);
                    Ask("set-ksp", chosen);
                }
            }
            catch (Exception ex)
            {
                _said = "The folder window did not open: " + ex.Message + " Paste the folder's path instead.";
            }
        });
    }

    // --- the screen ---------------------------------------------------------------------------------------------

    private static uint Col(float r, float g, float b, float a = 1f) => ImGui.ColorConvertFloat4ToU32(new float4(r, g, b, a));
    private static readonly uint Paper = Col(1f, 0.98f, 0.93f), Dim = Col(1f, 1f, 1f, 0.55f), Amber = Col(0.98f, 0.62f, 0.22f),
        Go = Col(0.45f, 0.86f, 0.42f), NoGo = Col(0.95f, 0.33f, 0.26f), Sky = Col(0.62f, 0.84f, 1f, 0.95f);

    private static float _s;
    private static ImDrawListPtr _dl;

    private static void Text(float x, float y, uint col, string text, float size, bool title = false)
    {
        if (title) Logo.PushTitleFont(size * _s);
        else ImGui.PushFont(ImGui.GetFont(), size * _s);
        _dl.AddText(new float2(x, y), col, text);
        ImGui.PopFont();
    }

    private static float Width(string text, float size, bool title = false)
    {
        if (title) Logo.PushTitleFont(size * _s);
        else ImGui.PushFont(ImGui.GetFont(), size * _s);
        float w = ImGui.CalcTextSize(text).X;
        ImGui.PopFont();
        return w;
    }

    /// The text in lines no wider than max, broken between words.
    private static List<string> Lines(string text, float size, float max)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' '))
        {
            string next = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && Width(next, size) > max)
            {
                lines.Add(line);
                line = word;
            }
            else
                line = next;
        }
        if (line.Length > 0)
            lines.Add(line);
        return lines;
    }

    /// The text on one line at most max wide: cut with "..." when longer, the whole of it in a tip under the pointer.
    private static void Clipped(float x, float y, uint col, string text, float size, float max)
    {
        if (Width(text, size) <= max)
        {
            Text(x, y, col, text, size);
            return;
        }
        string cut = text;
        while (cut.Length > 1 && Width(cut + "...", size) > max)
            cut = cut[..^1];
        Text(x, y, col, cut.TrimEnd() + "...", size);
        float2 at = ImGui.GetMousePos();
        if (at.X >= x && at.X <= x + max && at.Y >= y && at.Y <= y + 24f * _s)
            ImGui.SetTooltip(text);
    }

    /// A word to press, as on the main menu: plain, amber under the pointer, with a rule under the one that goes on.
    /// Drawn with its right edge at x; answers its left edge and whether it was pressed.
    private static (float Left, bool Pressed) Word(string label, float right, float y, bool enabled = true, bool main = false)
    {
        float w = Width(label, 30f, title: true), h = 34f * _s;
        float x = right - w;
        ImGui.SetCursorScreenPos(new float2(x - 8f * _s, y - 4f * _s));
        bool pressed = ImGui.InvisibleButton("##setup_" + label, new float2(w + 16f * _s, h + 8f * _s)) && enabled;
        bool over = enabled && ImGui.IsItemHovered();
        Text(x, y, !enabled ? Col(1f, 1f, 1f, 0.25f) : over ? Amber : main ? Paper : Col(1f, 1f, 1f, 0.8f), label, 30f, title: true);
        if (main && enabled)
            _dl.AddRectFilled(new float2(x, y + h), new float2(x + w, y + h + 3f * _s), Amber);
        return (x - 34f * _s, pressed);
    }

    /// A small word in a row ("GET", "BROWSE").
    private static bool Small(string label, string id, float x, float y)
    {
        float w = Width(label, 19f, title: true);
        ImGui.SetCursorScreenPos(new float2(x - 6f * _s, y - 3f * _s));
        bool pressed = ImGui.InvisibleButton("##setup_s_" + id, new float2(w + 12f * _s, 26f * _s));
        bool over = ImGui.IsItemHovered();
        Text(x, y, over ? Paper : Amber, label, 19f, title: true);
        _dl.AddLine(new float2(x, y + 21f * _s), new float2(x + w, y + 21f * _s), over ? Paper : Amber, 1f);
        return pressed;
    }

    /// The lamp of a readiness poll and its word.
    private static void Lamp(float x, float y, string word, uint col)
    {
        _dl.AddRectFilled(new float2(x, y + 5f * _s), new float2(x + 10f * _s, y + 17f * _s), col);
        Text(x + 18f * _s, y, col, word, 20f, title: true);
    }

    /// A mod's tick: its box, filled when it is in, and the lamp's word (OFF when left out); answers whether it was pressed.
    private static bool Tick(float x, float y, Mod m)
    {
        ImGui.SetCursorScreenPos(new float2(x - 4f * _s, y - 2f * _s));
        bool pressed = ImGui.InvisibleButton("##setup_t_" + m.Id, new float2(110f * _s, 26f * _s));
        // Not in the player's KSP and not to be fetched: nothing to tick.
        bool can = m.State != "missing", over = can && ImGui.IsItemHovered();
        uint col = !can ? Col(1f, 1f, 1f, 0.25f) : !m.On ? (over ? Paper : Dim) : m.State == "fetch" ? Amber : Go;
        _dl.AddRect(new float2(x, y + 4f * _s), new float2(x + 14f * _s, y + 18f * _s), over ? Paper : col, 0f, ImDrawFlags.None, 1.5f * _s);
        if (m.On && can)
            _dl.AddRectFilled(new float2(x + 3.5f * _s, y + 7.5f * _s), new float2(x + 10.5f * _s, y + 14.5f * _s), col);
        Text(x + 22f * _s, y, !can ? Dim : col, !can ? "NOT IN" : !m.On ? "OFF" : m.State == "fetch" ? "FETCH" : "GO", 20f, title: true);
        return pressed;
    }

    private static void Bar(float x, float y, float w, float h, float fraction, uint fill)
    {
        _dl.AddRectFilled(new float2(x, y), new float2(x + w, y + h), Col(1f, 1f, 1f, 0.09f));
        if (fraction > 0f)
            _dl.AddRectFilled(new float2(x, y), new float2(x + w * Math.Clamp(fraction, 0f, 1f), y + h), fill);
    }

    /// Out of the game from this screen. An export under way is stopped first; what is finished or fetched is kept.
    private static void Quit()
    {
        Cancel();
        Environment.Exit(0);
    }

    private static string Clock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    /// Drawn by LoadingScreen over its slideshow while Active.
    public static void Draw(float2 pos, float2 size, float s, double time)
    {
        // At the player's interface scale, or smaller where the list, its notes and the words under it are taller than the screen.
        _s = s = MathF.Min(s, size.Y / (806f + 32f * _mods.Count));
        ImGui.SetNextWindowPos(pos, ImGuiCond.Always, (float2?)null);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.Begin("###KSAMainMenuSetup", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings);
        _dl = ImGui.GetWindowDrawList();
        _dl.AddRectFilled(pos, pos + size, Col(0.01f, 0.015f, 0.035f, 0.86f));
        Logo.Draw(_dl, pos + new float2(40f * s, 34f * s), 420f * s);

        // one column, in the middle of the screen however wide it is
        float w = MathF.Min(1180f * s, size.X - 80f * s), x = pos.X + (size.X - w) / 2f, right = x + w;
        float y = pos.Y + MathF.Max(150f * s, size.Y * 0.13f);
        float bottom = pos.Y + size.Y - 96f * s;
        if (_exporting)
            Exporting(x, y, w, right, bottom, time);
        else
            Checking(x, y, w, right, bottom);
        ImGui.End();
        if (_restart)
        {
            _restart = false;
            Restarter.Relaunch(new LaunchRequest { System = "Kerbol", Action = "menu" });
        }
    }

    private static void Head(float x, ref float y, float w, string title, string says)
    {
        Text(x, y, Paper, title, 56f, title: true);
        y += 66f * _s;
        _dl.AddRectFilled(new float2(x, y), new float2(x + w, y + 2f * _s), Amber);
        y += 16f * _s;
        if (says.Length > 0)
        {
            foreach (string line in Lines(says, 19f, w))
            {
                Text(x, y, Dim, line, 19f);
                y += 26f * _s;
            }
            y += 14f * _s;
        }
    }

    private static void Section(float x, ref float y, float w, string label)
    {
        y += 12f * _s;
        Text(x, y, Sky, label, 22f, title: true);
        y += 28f * _s;
        _dl.AddLine(new float2(x, y), new float2(x + w, y), Col(1f, 1f, 1f, 0.16f), 1f);
        y += 8f * _s;
    }

    private static void Checking(float x, float y, float w, float right, float bottom)
    {
        Head(x, ref y, w, _again ? "EXPORT AGAIN" : "FIRST START", _again
            ? "Only what changed since your last export is made again from your Kerbal Space Program. Your saves and settings are kept. Your KSP is not changed."
            : "This plays with your own copy of Kerbal Space Program: its parts, planets and space center are read from your install and rebuilt for KSA. Your KSP is not changed. Nothing is uploaded or shared.");
        float lamp = x, name = x + 120f * _s, gives = x + 420f * _s, row = 32f * _s;

        Section(x, ref y, w, "KERBAL SPACE PROGRAM " + _kspWanted);
        if (_kspFound)
        {
            Lamp(lamp, y, "GO", Go);
            Text(name, y, Paper, _kspHow == "steam" ? "Found through Steam" : "Found where you said", 20f);
            Clipped(gives, y + 1f * _s, Dim, _kspPath, 18f, right - gives - Width("CHANGE", 19f, true) - 24f * _s);
            if (Small("CHANGE", "change", right - Width("CHANGE", 19f, true), y))
                Browse();
            y += row;
        }
        else
        {
            Lamp(lamp, y, _asking ? "..." : "NO GO", _asking ? Dim : NoGo);
            Text(name, y, Paper, _asking ? "Looking for it" : "Not found through Steam. Where is it?", 20f);
            y += row;
            if (!_asking)
            {
                ImGui.SetCursorScreenPos(new float2(name, y));
                ImGui.SetNextItemWidth(w - 120f * _s - 330f * _s);
                ImGui.PushFont(ImGui.GetFont(), 18f * _s);
                bool entered = ImGui.InputText("##setup_ksp", PathBox, ImGuiInputTextFlags.EnterReturnsTrue);
                ImGui.PopFont();
                float bx = right - 300f * _s;
                if (Small("BROWSE", "browse", bx, y + 3f * _s))
                    Browse();
                if (Small("USE THIS", "use", bx + 100f * _s, y + 3f * _s) || entered)
                    Ask("set-ksp", PathBox.ToString());
                if (Small("GET KSP", "store", bx + 212f * _s, y + 3f * _s))
                    Open(_kspStore);
                y += row + 6f * _s;
            }
        }

        // What it needs; the optional mods it is made to be played with (on unless unticked); then the other optional ones.
        foreach (var (title, group) in new (string, Func<Mod, bool>)[]
                 {
                     ("MODS IT NEEDS  (yours if you have them, fetched from their authors if not)", m => m.Kind == "required"),
                     ("RECOMMENDED  (untick any you do not want)", m => m.Kind == "suggested" && m.Recommended),
                     ("OPTIONAL  (tick any you want)", m => m.Kind == "suggested" && !m.Recommended),
                 })
        {
            List<Mod> mods = _mods.Where(group).ToList();
            if (mods.Count == 0)
                continue;
            Section(x, ref y, w, title);
            foreach (Mod m in mods)
            {
                string kind = m.Kind;
                bool missing = m.State is "missing" or "off";
                // An optional one: a tick; the bridge says again what that changes (fetch, time).
                if (m.Choice)
                {
                    if (Tick(lamp, y, m) && !_asking && m.State != "missing")
                        Toggle(m);
                }
                else if (m.State is "yours" or "fetched") Lamp(lamp, y, "GO", Go);
                else if (m.State == "fetch") Lamp(lamp, y, "FETCH", Amber);
                else if (kind == "required") Lamp(lamp, y, "NO GO", NoGo);
                else Lamp(lamp, y, "NOT IN", Dim);
                Clipped(name, y, missing && kind != "required" ? Dim : Paper, m.Name, 20f, gives - name - 16f * _s);
                Clipped(gives, y + 1f * _s, Dim, m.Gives, 18f, right - gives - 80f * _s);
                // where it is, or what fetching it weighs; a link to its page where it has to be got by hand
                // (unticked: where it is all the same, so the player knows a tick would use it)
                string where = m.State switch { "yours" => "yours", "fetched" => "fetched", "fetch" => m.Mb >= 1000 ? $"{m.Mb / 1024.0:0.0} GB" : $"{m.Mb:0} MB", "off" => m.Have, _ => "" };
                if (where.Length > 0)
                    Text(right - Width(where, 18f), y + 1f * _s, m.State == "fetch" ? Amber : Dim, where, 18f);
                else if (m.State != "off" && m.Link.Length > 0 && Small("GET", m.Name, right - Width("GET", 19f, true), y))
                    Open(m.Link);
                y += row;
            }
        }

        y += 10f * _s;
        if (_kspFound && _mods.Any(m => m.Choice && m.State == "missing"))
        {
            Text(x, y, Dim, "NOT IN: not installed, and not fetched for you. Press GET for its page, install it in your KSP (KSP Characters: in KSA), then CHECK AGAIN.", 18f);
            y += 26f * _s;
        }
        foreach (string note in _notes.Append(_said).Where(n => n.Length > 0))
        {
            Text(x, y, Amber, note, 18f);
            y += 26f * _s;
        }

        Text(x, y, Dim, Exporter.About, 18f);

        // what it costs, and the way on
        _dl.AddRectFilled(new float2(x, bottom - 18f * _s), new float2(x + w, bottom - 16f * _s), Col(1f, 1f, 1f, 0.16f));
        string cost = !_kspFound ? "Point to your Kerbal Space Program folder to go on."
            : !_ready ? (_freeGb < _needGb ? $"Not enough room: this needs about {_needGb:0} GB, {_freeGb:0} GB are free." : "Get what shows NO GO, then check again.")
            : _fetchMb > 0 ? $"Ready. Fetches {(_fetchMb >= 1000 ? $"{_fetchMb / 1024.0:0.0} GB" : $"{_fetchMb:0} MB")} of mods, then exports for about {_minutes} minutes. Needs {_needGb:0} GB ({_freeGb:0} free). Done once."
            : $"Ready. The export takes about {_minutes} minutes and {_needGb:0} GB ({_freeGb:0} GB free). It is made once.";
        var (left, export) = Word("EXPORT", right, bottom, _ready && !_asking, main: true);
        var (left2, again) = Word("CHECK AGAIN", left, bottom, !_asking);
        var (left3, without) = Word("PLAY WITHOUT", left2, bottom);
        var (left4, quit) = Word("QUIT", left3, bottom);
        if (quit) Quit();
        // left of the words, on two lines when one is too long
        List<string> costLines = Lines(cost, 20f, left4 + 34f * _s - x - 24f * _s);
        for (int i = 0; i < costLines.Count; i++)
            Text(x, bottom + (costLines.Count > 1 ? -6f : 4f) * _s + i * 24f * _s, _ready ? Paper : Dim, costLines[i], 20f);
        // For a run with no one at the mouse (KSAMAINMENU_SETUP=auto): EXPORT presses itself once this page has been up a while.
        if (Auto && _ready && !_asking && !Shown.IsRunning) Shown.Restart();
        if (export || (Auto && Shown.Elapsed.TotalSeconds > 6)) { Shown.Reset(); Export(); }
        if (again) Ask(_mods.Count == 0 ? ["status"] : ["status", Ticked()]);   // the ticks made since the last export stay
        if (without)
        {
            DefaultCategory.Log.Info("[KSAMainMenu] setup: played without an export");
            Active = false;
        }
    }

    private static void Exporting(float x, float y, float w, float right, float bottom, double time)
    {
        Follow();
        bool running = _state == "running", done = _state == "done";
        Head(x, ref y, w, done ? "EXPORT COMPLETE" : running ? "EXPORTING FROM YOUR KSP" : "EXPORT STOPPED",
            running ? "You can leave this running. Closing the game stops it; what is finished or fetched is kept." : _message);

        // the whole of it
        string percent = $"{(int)(_fraction * 100f)}%";
        Text(x, y, Paper, percent, 64f, title: true);
        string remaining = done ? "" : !running ? "" : _left > 90 ? $"about {(int)Math.Ceiling(_left / 60.0)} minutes left" : _left > 0 ? "about a minute left" : "";
        Text(x + 150f * _s, y + 36f * _s, Dim, remaining, 20f);
        y += 78f * _s;
        Bar(x, y, w, 10f * _s, _fraction, done ? Go : Amber);
        y += 44f * _s;

        float title = x, bar = x + 330f * _s, barW = 360f * _s, state = bar + barW + 28f * _s;
        float row = MathF.Min(46f * _s, (bottom - 26f * _s - y) / Math.Max(1, _jobs.Count));  // with every mod ticked: closer
        foreach (Job j in _jobs)
        {
            bool live = j.State == "running";
            uint ink = j.State switch { "done" => Paper, "running" => Paper, "failed" => NoGo, _ => Dim };
            Text(title, y, ink, j.Title.ToUpperInvariant(), 26f, title: true);
            Bar(bar, y + 12f * _s, barW, 6f * _s, j.State == "done" ? 1f : j.Fraction, j.State == "failed" ? NoGo : j.State == "done" ? Go : Amber);
            string says = j.State switch
            {
                "running" => j.Item.Length > 0 ? j.Item : "working",
                "done" => j.Note.Length > 0 ? j.Note : "done in " + Clock(j.Seconds),
                "failed" => j.Note,
                "skipped" => j.Note,
                "cancelled" => "stopped",
                _ => "waiting its turn",
            };
            float room = right - state - (live ? 70f * _s : 0f);
            while (says.Length > 4 && Width(says, 18f) > room)
                says = says[..^4] + "...";
            Text(state, y + 3f * _s, j.State == "failed" ? NoGo : live ? Sky : Dim, says, 18f);
            if (live)
                Text(right - Width(Clock(j.Seconds), 18f), y + 3f * _s, Dim, Clock(j.Seconds), 18f);
            y += row;
        }

        _dl.AddRectFilled(new float2(x, bottom - 18f * _s), new float2(x + w, bottom - 16f * _s), Col(1f, 1f, 1f, 0.16f));
        if (running)
        {
            var (left, stop) = Word("STOP", right, bottom);
            if (stop) Cancel();
            if (Word("QUIT", left, bottom).Pressed) Quit();
        }
        else if (done)
        {
            double wait = 3.0 - Done.Elapsed.TotalSeconds;
            Text(x, bottom + 4f * _s, Paper, $"The game restarts to load it in {Math.Max(1, (int)Math.Ceiling(wait))}...", 20f);
            if (wait <= 0 || Word("RESTART NOW", right, bottom, main: true).Pressed)
                _restart = true;
        }
        else
        {
            var (left, again) = Word("TRY AGAIN", right, bottom, main: true);
            var (left2, back) = Word("BACK", left, bottom);
            var (left3, without) = Word("PLAY WITHOUT", left2, bottom);
            if (Word("QUIT", left3, bottom).Pressed) Quit();
            if (again) Export();
            if (back)
            {
                _exporting = false;
                Ask("status");
            }
            if (without) Active = false;
        }
    }
}
