// The menu itself: title, a KSP2-style column of buttons over the orbit scene, and its screens (New Game, Load Game,
// menu options, credits). KSA's own settings window and popups (quit, confirm, restart) draw over it.
//
// A new game in the system that's loaded starts in place, from a copy of the universe as it loaded; one in another
// world, or a save of another world, has that world swapped in first (WorldSwap). Nothing restarts KSA but a world
// too big for video memory.

using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Logging;
using Brutal.Numerics;
using KSA;

namespace KSAMainMenu;

public static class Menu
{
    /// Is the main menu showing? (For other mods, e.g. menu music.)
    public static bool IsOpen => MenuScene.Active;

    /// The Credits screen is showing (KSAMusic plays the credits track).
    public static bool IsCreditsOpen => MenuScene.Active && _screen == Screen.Credits;

    /// KSA is about to exit and relaunch into another system or a fresh universe.
    public static bool IsRestarting { get; internal set; }

    internal enum Screen { Main, NewGame, Load, Options, Credits }

    internal static Screen _screen;
    private static bool _started;
    private static int _frames;
    private static bool _pristine;
    private static bool _fromGame, _fromSpaceCenter;
    private static string _loadedSystem = "";
    private static GameSettings.GameType _loadedGameType;
    private static List<SaveInfo>? _saves;
    private static string _loadFilter = "";

    // New Game choices
    private static string _newSystem = "";
    private static bool _newCareer = true;
    private static readonly ImInputString NameBuffer = new ImInputString(64, "");

    // deferred actions (a couple of frames after the menu closes, like a menu click)
    private static Action? _pending;
    private static int _pendingFrames;

    internal static void Frame(double dt)
    {
        try
        {
            if (!Program.IsLoaded || Universe.CurrentSystem == null)
                return;
            if (!_started)
            {
                // Fork: the game's own first frames (its start vehicle, its HUD) are never seen: the loading screen
                // stays over them (MenuScene hides the HUD from the first, see Holding), this one included, whose
                // camera was set before the menu opened.
                // Otherwise a few frames of the default ship flash between the load and the menu.
                if (++_frames >= 3)
                {
                    _started = true;
                    OnUniverseReady();
                    if (!MenuScene.Active)
                        MenuScene.RestoreUi();
                }
                LoadingScreen.Hold();
                return;
            }
            // A save loaded at launch: the loading screen stays up until it is in and the camera is at the space
            // center, or the game's own start vehicle shows for the frames in between.
            if (_veil)
            {
                LoadingScreen.Hold();
                if (_veilFrames > 0 && --_veilFrames == 0)
                {
                    _veil = false;
                    MenuScene.RestoreUi();
                }
            }
            else
            {
                LoadingScreen.ReleaseAll();
                LoadingScreen.TickAfterLoad();
            }
            if (_pending != null && --_pendingFrames <= 0)
            {
                Action a = _pending;
                _pending = null;
                a();
            }
            Departing(dt);
            UiOut(dt);
            MenuScene.Tick(dt);
            if (MenuScene.Active)
                Draw();
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Error($"[KSAMainMenu] menu frame: {ex}");
            if (MenuScene.Active)
                Close();
            else
                MenuScene.RestoreUi();
        }
    }

    /// The game runs but the menu has not decided what opens yet: the loading screen is still up (Frame).
    internal static bool Holding => (!_started || _veil) && Program.IsLoaded && Universe.CurrentSystem != null;

    /// A star system swapped in play (WorldSwap): it is the menu's loaded world from now on, and the next launch's.
    internal static void OnSwapped()
    {
        Remember();
        _saves = null;
        GameSettings.Current.System.LastSystemId = _loadedSystem;
        GameSettings.Current.Save();
    }

    private static void OnUniverseReady()
    {
        Remember();
        LaunchRequest? req = MenuConfig.Launch;
        MenuConfig.Launch = null;
        // Fork: the world asked for did not load and KSA quietly opened another (seen on a first start after the
        // export: Kerbol, a texture the game could not open that once, and Earth instead). One more start; a second
        // failure is said on screen, never passed off as the world asked for.
        if (req != null && req.System.Length > 0 && req.System != _loadedSystem)
        {
            if (!req.Retried && Restarter.CanRelaunch)
            {
                DefaultCategory.Log.Warning($"[KSAMainMenu] '{req.System}' did not load, '{_loadedSystem}' did: starting again, once");
                req.Retried = true;
                Restarter.Restart(req, ask: false);
                return;
            }
            DefaultCategory.Log.Error($"[KSAMainMenu] '{req.System}' did not load twice: the menu stays on '{_loadedSystem}'");
            TimedAlert.Create($"{SaveFolder.SystemName(req.System)} could not be loaded, so KSA opened {SaveFolder.SystemName(_loadedSystem)}. " +
                "Its log (KSA's logs folder) says which file failed.", Color.Red, 30.0);
        }
        if (req?.Action == "continue" && req.Save != null && SaveFolder.Exists(req.Save))
        {
            LoadInPlace(req.Save, atLaunch: true);
            return;
        }
        if (req?.Action == "new")
        {
            CareerSetup.From(req);   // fork
            StartInPlace(req.Name ?? "", req.Career);
            return;
        }
        // fork: the save set to load at launch (New Game's switch, or the popup), unless Shift was held while KSA loaded
        if (req == null && !Startup.ShiftSeen && AutoStart.Save() is { } auto && auto.SystemInstalled)
        {
            DefaultCategory.Log.Info($"[KSAMainMenu] auto-load: '{auto.Id}'");
            LoadInPlace(auto.Id, atLaunch: true);
            return;
        }
        if (req != null || !MenuConfig.Settings.SkipMenu)
            Open(fromGame: false);
    }

    /// The running universe, untouched: its world, and a copy of it for later new games in that world.
    internal static void Remember()
    {
        _loadedSystem = Universe.CurrentSystem!.Id;
        _loadedGameType = GameSettings.Current.System.StartGameType;
        _pristine = true;
        Startup.SystemId = _loadedSystem;
        try
        {
            // the untouched universe, for later new games in this world; kept serialized (KSA's own save serializer) so
            // each restore gets its own copy and playing never changes the snapshot
            var buffer = new MemoryStream();
            GameSaves.UniverseSerializer.Serialize(buffer, UniverseData.Create());
            _fresh = buffer.ToArray();
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] no fresh-universe snapshot (a later New Game swaps the world in again): {ex.Message}");
        }
    }

    /// Open the menu over the running universe (also from the pause menu's MAIN MENU button).
    internal static void Open(bool fromGame)
    {
        _fromGame = fromGame;
        _screen = Screen.Main;
        _saves = null;
        MenuLook.Quitting = 0f;
        EscMenu.Open = false;
        // Fork: opened over the space center (Vab.Ksa's, known by its name alone), RESUME goes back down to it.
        _fromSpaceCenter = fromGame && Program.GetCamera().Following?.Id == "Space Center";
        MenuScene.Enter(fromGame);
    }

    private static void Close()
    {
        MenuScene.Leave();
        Universe.SetSimulationSpeed(1.0, alert: false);
        try
        {
            Camera camera = Program.GetCamera();
            // fork: from where it is (MenuScene.Follow), the space center or the game's own camera taking it on
            if (Program.ControlledVehicle is Vehicle v)
                MenuScene.Follow(camera, v);
            else if (Universe.CurrentSystem?.HomeBody is Celestial home)
                MenuScene.Follow(camera, home);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] camera after menu: {ex.Message}");
        }
    }

    // Fork (KSA Reprogrammed): the menu does not vanish as a game is gone to: its words fade and its kittens slide off
    // first, a short moment, and only then does the game start.
    private static Action? _departing;
    private static double _depart;
    private const double DepartSeconds = 0.6;

    private static void Depart(Action then)
    {
        if (!MenuScene.Active)
            then();
        else if (_departing == null)
            (_departing, _depart) = (then, 0.0);
    }

    private static void Departing(double dt)
    {
        if (_departing == null)
            return;
        _depart += Math.Clamp(dt, 0.0, 0.1) / DepartSeconds;
        MenuScene.Leaving = Math.Min(_depart, 1.0);
        if (_depart < 1.0)
            return;
        Action then = _departing;
        _departing = null;
        try
        {
            then();
        }
        finally
        {
            MenuScene.Leaving = 0.0;
            _screen = Screen.Main;   // the page is closed: the menu, next seen, is at its title
        }
    }

    // Fork (KSA Reprogrammed): gone to from a game, the game's interface fades out first (all that ImGui draws, by the
    // style's own alpha), a short moment, and the camera sets off as it is gone. The interface
    // fades when the camera starts or stops moving, never while it is under way.
    private static bool _uiOut;
    private static double _uiOutClock;
    private static float _uiAlpha = 1f;
    private const double UiOutSeconds = 0.4;

    internal static void OpenFromGame()
    {
        if (_uiOut || MenuScene.Active)
            return;
        EscMenu.Open = false;
        (_uiOut, _uiOutClock, _uiAlpha) = (true, 0.0, ImGui.GetStyle().Alpha);
    }

    private static void UiOut(double dt)
    {
        if (!_uiOut)
            return;
        _uiOutClock += Math.Clamp(dt, 0.0, 0.1) / UiOutSeconds;
        double w = Math.Min(_uiOutClock, 1.0);
        ImGui.GetStyle().Alpha = _uiAlpha * (float)Math.Max(0.02, 1.0 - w * w * (3.0 - 2.0 * w));
        if (_uiOutClock < 1.0)
            return;
        _uiOut = false;
        try
        {
            Open(fromGame: true);
        }
        finally
        {
            ImGui.GetStyle().Alpha = _uiAlpha;
        }
    }

    private static void Resume()
    {
        Close();
        if (_fromSpaceCenter)
            ToSpaceCenter();
    }

    private static void Later(int frames, Action a)
    {
        _pending = a;
        _pendingFrames = frames;
    }

    // --- actions ---------------------------------------------------------------------------------------------------

    // Fork: a save chosen on the menu. The third launch running that the same game is loaded, a popup first asks
    // whether KSA should load it by itself at launch (AutoStart.Offer); the save loads whatever the answer.
    private static void Chosen(SaveInfo save)
    {
        if (AutoStart.Offer(save))
            AutoLoadPopup.Ask(save, () => Continue(save));
        else
            Continue(save);
    }

    // A save of another world loads all the same: KSA swaps its star system in first.
    private static void Continue(SaveInfo save) => Depart(() =>
    {
        MenuScene.Leave();
        LoadInPlace(save.Id);
    });

    private static bool _veil;
    private static int _veilFrames;

    private static void LoadInPlace(string id, bool atLaunch = false)
    {
        _pristine = false;
        _veil = atLaunch;
        _veilFrames = 0;
        Later(2, () =>
        {
            try
            {
                GameSaves.Refresh();
                // fork: a loaded game opens at the space center too, as KSP's "Resume Game" does. At launch it is there
                // when the loading screen lifts: no way in from wherever the save's camera was.
                WorldSwap.Load(id, () =>
                {
                    ToSpaceCenter(atOnce: _veil);
                    _veilFrames = 30;
                });
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Warning($"[KSAMainMenu] couldn't load '{id}': {ex.Message}");
                TimedAlert.Create($"Couldn't load save '{id}': {ex.Message}", Color.Red, 8.0);
                _veil = false;
                Open(fromGame: false);
            }
        });
    }

    // A copy of the universe as it loaded, before anything ran: a new game in the same world restores it (the way a save
    // load restores a save) instead of restarting KSA.
    private static byte[]? _fresh;

    private static void NewGame(string system, string name, bool career) => Depart(() => NewGameNow(system, name, career));

    private static void NewGameNow(string system, string name, bool career)
    {
        if (system == _loadedSystem && (_pristine || RestoreFresh()))
        {
            StartInPlace(name, career, restored: !_pristine);
            return;
        }
        // Another world (or no copy of this one): KSA swaps it in fresh. Only one too big for video memory restarts.
        var request = new LaunchRequest { System = system, Action = "new", Name = name, Career = career };
        CareerSetup.Into(request);   // fork: the career's choices go through a restart, should there be one
        MenuScene.Leave();
        WorldSwap.Request(system, () => StartInPlace(name, career), request);
    }

    private static bool RestoreFresh()
    {
        if (_fresh == null)
            return false;
        try
        {
            var data = (UniverseData)GameSaves.UniverseSerializer.Deserialize(new MemoryStream(_fresh))!;
            data.OnDataLoad(KSA.Mod.Empty);   // as UniverseData.LoadFrom does for a save
            Universe.DeserializeSave(data);
            Program.OnGameLoaded();
            DefaultCategory.Log.Info("[KSAMainMenu] new game: universe reset to its fresh start");
            return true;
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] couldn't reset the universe, restarting instead: {ex}");
            return false;
        }
    }

    private static void StartInPlace(string name, bool career, bool restored = false)
    {
        _pristine = false;
        AutoStart.NewGame(CareerSetup.AutoStart);   // fork: its first save, just below, is then the one KSA opens with
        CareerSetup.Configure(ScienceApi(), name.Trim());   // fork: flag, funds and the rest, before the career starts
        SetProgression(career);
        if (restored)
            ResetScience();
        // Fork (KSA Reprogrammed): a new game, career or sandbox, has nothing in it until something is built and
        // launched. The vehicles the game places itself at a start (its rocket on the pad, Gemini 7, kittens out on
        // EVA) go, their crews' missions ended, not lost; their ship saves stay in the craft lists.
        if (Universe.CurrentSystem is { } world)
        {
            var placedAll = new List<Vehicle>();
            foreach (Vehicle placed in world.All.OfType<Vehicle>())
                placedAll.Add(placed);
            foreach (Vehicle placed in placedAll)
            {
                try
                {
                    Universe.DestroyVehicle(placed);
                }
                catch (Exception ex)
                {
                    DefaultCategory.Log.Warning($"[KSAMainMenu] '{placed.Id}' placed by the game stays: {ex.Message}");
                }
            }
        }
        if (MenuScene.Active)
            Close();
        else
            Universe.SetSimulationSpeed(1.0, alert: false);
        ToSpaceCenter();
        if (name.Trim().Length == 0)
            return;
        Later(3, () =>
        {
            try
            {
                if (!SaveName.TryAccept(name, out string clean))
                    clean = SaveName.Sanitize(name);
                if (SaveFolder.Exists(clean))
                    clean = SaveName.Sanitize($"{clean} {DateTime.Now:yyyy-MM-dd HHmm}");
                GameSaves.MakeUncompressedSave(clean);
                TimedAlert.Create($"New game '{clean}' started and saved.", Color.Green, 5.0);
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Warning($"[KSAMainMenu] first save failed: {ex.Message}");
            }
        });
    }

    // Fork (KSA Reprogrammed): a new game opens at the space center, when the mod that has one is there.
    // By name, with no reference: Vab.Ksa's Ksc.EnterNext.
    private static void ToSpaceCenter(bool atOnce = false)
    {
        try
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                if (asm.GetName().Name == "Vab.Ksa")
                {
                    var ksc = asm.GetType("Vab.Ksa.Ksc");
                    if (atOnce) ksc?.GetField("EnterAtOnce", BindingFlags.Public | BindingFlags.Static)?.SetValue(null, true);
                    ksc?.GetField("EnterNext", BindingFlags.Public | BindingFlags.Static)?.SetValue(null, true);
                }
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] the space center was not asked for: {ex.Message}");
        }
    }

    // KSAScience (optional): career or sandbox for the game that's starting.
    private static MethodInfo? _setProgression;
    private static bool _scienceSearched;

    private static MethodInfo? ScienceSetProgression()
    {
        if (!_scienceSearched)
        {
            _scienceSearched = true;
            _setProgression = ScienceApi()?.GetMethod("SetProgression", new[] { typeof(bool) });
        }
        return _setProgression;
    }

    // Fork (KSA Reprogrammed): the career mods this menu knows, by assembly and the class holding the two calls it makes
    // (SetProgression(bool career), StartNewGame()). Upstream knew KSAScience only.
    private static readonly (string Assembly, string Type)[] CareerMods =
    {
        ("KSAScience", "KSAScience.ScienceApi"),
        ("Campaign.Ksa", "Campaign.Ksa.Career"),
    };

    private static Type? ScienceApi()
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            foreach ((string assembly, string type) in CareerMods)
                if (asm.GetName().Name == assembly && asm.GetType(type) is { } api)
                    return api;
        return null;
    }

    // KSAScience starts a blank science state when a world is made (a postfix on Universe.CreateSystem, at start or on a
    // swap); a new game from the fresh snapshot doesn't make one, so it asks for the same reset (ScienceApi.StartNewGame,
    // after SetProgression).
    private static void ResetScience()
    {
        try
        {
            ScienceApi()?.GetMethod("StartNewGame", Type.EmptyTypes)?.Invoke(null, null);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] KSAScience reset failed: {ex.Message}");
        }
    }

    private static void SetProgression(bool career)
    {
        try
        {
            ScienceSetProgression()?.Invoke(null, new object[] { career });
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] KSAScience SetProgression failed: {ex.Message}");
        }
    }

    // --- drawing ---------------------------------------------------------------------------------------------------

    private static float S => GameSettings.GetInterfaceScale();
    // Fork (KSA Reprogrammed): one 1080th of the screen's height, as MenuLook lays the screen out.
    private static float _u = 1f;
    // Fork: a screen of the menu comes in over a moment (quickly, so it does not pop).
    private static Screen? _shown;
    private static float _appear;

    private static void Draw()
    {
        // Fork (KSA Reprogrammed): upstream drew nothing while KSA's settings window or a popup was up, so
        // the buttons and logo vanished. They stay, dimmed and deaf.
        bool behind = GameSettings.Show || Popup.AnyOpen;

        ImGuiViewportPtr vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.Pos, ImGuiCond.Always, (float2?)null);
        ImGui.SetNextWindowSize(vp.Size, ImGuiCond.Always);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0f));
        // Deaf for the mouse too: this window covers the screen and would be the one under the cursor, so a popup's
        // buttons would never see it.
        ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                                 ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoBackground | (behind ? ImGuiWindowFlags.NoInputs : 0);
        bool open = ImGui.Begin("###KSAMainMenu", flags);
        ImGui.PopStyleColor();
        if (open)
        {
            // Fork (KSA Reprogrammed): the logo large at the top left, the menu under it (MenuLook).
            MenuLook.LoadsLeft = 3;
            MenuLook.Placing at = MenuLook.Place(vp, _screen == Screen.Main);
            _u = at.U;
            if (_screen == Screen.Main)
                CareerSetup.Warm();
            // the film of the system, when the title screen is left alone (Tour)
            ImGuiIOPtr io = ImGui.GetIO();
            bool touched = io.MouseDelta.X != 0f || io.MouseDelta.Y != 0f || io.MouseWheel != 0f || ImGui.IsMouseDown(ImGuiMouseButton.Left)
                || ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsKeyDown(ImGuiKey.Escape) || ImGui.IsKeyDown(ImGuiKey.Space) || ImGui.IsKeyDown(ImGuiKey.Enter);
            Tour.Tick(io.DeltaTime, touched, _screen == Screen.Main && !behind, Universe.CurrentSystem?.HomeBody as Celestial);
            MenuLook.Fade = 1f;
            Tour.Draw(ImGui.GetWindowDrawList(), vp, at.U);
            // fork: opened over a game, the menu comes in as its camera nears its own view (MenuScene.Rise)
            float fade = Tour.MenuFade * (behind ? 0.45f : 1f) * (float)(MenuScene.Arrived * (1.0 - MenuScene.Leaving)), quit = MenuLook.Quitting;
            MenuLook.Asleep = behind || Tour.Running || _departing != null;
            MenuLook.Fade = fade * (1f - 0.85f * quit * quit * (3f - 2f * quit));
            MenuLook.DrawLogo(ImGui.GetWindowDrawList(), in at);
            if (_shown != _screen)
                (_shown, _appear) = (_screen, 0f);
            _appear = MathF.Min(1f, _appear + io.DeltaTime / 0.14f);
            MenuLook.Fade = fade * _appear;
            // Fork: a page goes out with the menu as a game is gone to (Depart), sheet, fields and all, and answers
            // nothing on its way out: it closes and fades cleanly when a game is started or a save loaded.
            float going = 1f - (float)MenuScene.Leaving, shows = _appear * going * going * (3f - 2f * going);
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * MathF.Max(0.02f, shows));
            ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, 1f);
            ImGui.BeginDisabled(_departing != null);
            if (_screen == Screen.Main)
            {
                ImGui.SetCursorScreenPos(at.MenuAt);
                ImGui.BeginGroup();
                DrawMain();
                ImGui.EndGroup();
            }
            else
            {
                float width = (_screen == Screen.NewGame ? 930f : 640f) * at.U;
                float top = at.MenuAt.Y - 14f * at.U;
                ImGui.SetCursorScreenPos(new float2(at.MenuAt.X - 18f * at.U, top));
                ImGui.PushStyleColor(ImGuiCol.ChildBg, new float4(0.02f, 0.03f, 0.06f, 0.82f));   // the style's alpha fades it
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(18f * at.U, 14f * at.U));
                // the save list scrolls in a sheet of fixed height; the other screens are as tall as what they hold
                bool fit = _screen != Screen.Load;
                float height = fit ? 0f : vp.Pos.Y + vp.Size.Y - top - 28f * at.U;
                if (ImGui.BeginChild("##menupanel", new float2?(new float2(width, height)),
                        ImGuiChildFlags.AlwaysUseWindowPadding | (fit ? ImGuiChildFlags.AutoResizeY : ImGuiChildFlags.None),
                        ImGuiWindowFlags.None))
                {
                    ConsoleStyle.PushWidgetStyle();
                    switch (_screen)
                    {
                        case Screen.NewGame: DrawNewGame(); break;
                        case Screen.Load: DrawLoad(); break;
                        case Screen.Options: DrawOptions(); break;
                        case Screen.Credits: DrawCredits(); break;
                    }
                    ConsoleStyle.PopWidgetStyle();
                    if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                        _screen = Screen.Main;
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor();
                MenuLook.SheetEdge(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), at.U);
            }
            ImGui.EndDisabled();
            ImGui.PopStyleVar(2);
            if (_screen == Screen.Main && !Tour.Running && quit <= 0f && MenuScene.Arrived >= 1.0 && _departing == null)
                DrawFooter(vp);
            MenuLook.Fade = 1f;
        }
        ImGui.End();
    }

    private static void DrawFooter(ImGuiViewportPtr vp)
    {
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        string text = (Exporter.Here ? Exporter.About + "   ·   " : "") + "Hold Shift while KSA loads for KSA's own start-up popup";
        float2 at = vp.Pos + new float2(56f * S, vp.Size.Y - 36f * S);
        dl.AddText(at + new float2(1f, 1f), ImGui.ColorConvertFloat4ToU32(new float4(0f, 0f, 0f, 0.8f)), text);
        dl.AddText(at, ImGui.ColorConvertFloat4ToU32(new float4(1f, 1f, 1f, 0.6f)), text);
    }

    private static void DrawMain()
    {
        // Fork (KSA Reprogrammed): words of the title font (MenuLook.Word), where upstream had outlined buttons.
        _saves ??= SaveFolder.All();
        SaveInfo? newest = _saves.FirstOrDefault(s => s.SystemInstalled);
        float u = _u;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0f, 0f));
        if (_fromGame && MenuLook.Word("RESUME", u))
            Depart(Resume);
        bool cont = MenuLook.Word("CONTINUE", u, enabled: newest != null,
            note: newest != null ? $"{newest.Name} · {SaveFolder.SystemName(newest.System)} · {newest.Updated:yyyy-MM-dd HH:mm}" : null);
        if (cont && newest != null)
            Confirmed("CONTINUE", $"Load '{newest.Name}'?", () => Chosen(newest));
        if (MenuLook.Word("NEW GAME", u))
            OpenNewGame();
        if (MenuLook.Word("LOAD GAME", u))
        {
            _saves = SaveFolder.All();
            _screen = Screen.Load;
        }
        if (MenuLook.Word("SETTINGS", u))
            GameSettings.Show = true;
        if (MenuLook.Word("MODS", u))
            OpenModsTab();
        if (MenuLook.Word("MENU OPTIONS", u))
            _screen = Screen.Options;
        if (MenuLook.Word("CREDITS", u))
            _screen = Screen.Credits;
        ImGui.Dummy(new float2(0f, 12f * u));
        // fork: held, not clicked and then confirmed in a popup; the scene falls away as it fills (Tour)
        if (MenuLook.Word("QUIT", u, ends: true, hold: 1.25f))
            Program.Instance.RequestExit(0);
        ImGui.PopStyleVar();
    }

    // In a game, anything that replaces it asks first (KSA keeps no unsaved state on disk).
    private static void Confirmed(string title, string question, Action a)
    {
        if (_fromGame)
            ConfirmActionPopup.Create(a, title, question + " Anything since your last save is lost.");
        else
            a();
    }

    internal static void OpenNewGame()
    {
        _newSystem = _loadedSystem;
        _newCareer = ScienceSetProgression() != null;
        CareerSetup.Open(ScienceApi());
        _saves ??= SaveFolder.All();
        int n = 1;
        while (_saves.Any(s => s.Id.Equals($"Kitten Program {n}", StringComparison.OrdinalIgnoreCase)))
            n++;
        NameBuffer.SetValue($"Kitten Program {n}");
        _screen = Screen.NewGame;
    }

    private static void DrawNewGame()
    {
        // Fork (KSA Reprogrammed): the founding of an agency (CareerSetup), where upstream had radio buttons.
        float u = _u;
        Heading("NEW GAME");
        bool science = ScienceSetProgression() != null;
        float left = 300f * u, gap = 36f * u, right = ImGui.GetContentRegionAvail().X - left - gap;
        ImGui.BeginGroup();
        CareerSetup.DrawAgency(left, u, NameBuffer);
        ImGui.EndGroup();
        float foot = ImGui.GetItemRectMax().Y;
        ImGui.SameLine(0f, gap);
        ImGui.BeginGroup();
        float rightEdge = ImGui.GetCursorScreenPos().X + right;
        CareerSetup.DrawProgram(right, u, science);
        List<SystemInfo> worlds = GameWorlds.All;
        if (worlds.Count > 1)
        {
            ImGui.Dummy(new float2(0f, 6f * u));
            CareerSetup.Label("WORLD", u);
            int now = Math.Max(0, worlds.FindIndex(w => w.Id == _newSystem));
            _newSystem = worlds[CareerSetup.WorldBox(worlds, now, _loadedSystem, right, u)].Id;
        }
        ImGui.Dummy(new float2(0f, 8f * u));
        if (CareerSetup.Tick("AUTO START", CareerSetup.AutoStart ? "KSA loads this game at launch, skipping the menu" : "KSA shows the menu at launch", CareerSetup.AutoStart, right, u))
            CareerSetup.AutoStart = !CareerSetup.AutoStart;
        ImGui.Dummy(new float2(0f, 4f * u));
        // the way in is a word of the menu, as on the title screen (an amber slab here would be too loud), at the
        // sheet's bottom right, where a form is confirmed
        string start = CareerSetup.Career && science ? "START CAREER" : "START SANDBOX";
        Logo.PushTitleFont(MenuLook.WordSize(u));
        float startWidth = ImGui.CalcTextSize(start).X;
        ImGui.PopFont();
        ImGui.SetCursorScreenPos(new float2(rightEdge - startWidth - 28f * u, MathF.Max(ImGui.GetCursorScreenPos().Y, foot - MenuLook.Pitch(u) + 4f * u)));
        if (MenuLook.Word(start, u))
        {
            CareerSetup.Remember();
            string name = NameBuffer.ToString();
            string sys = _newSystem;
            bool career = CareerSetup.Career && science;
            Confirmed("NEW GAME", $"Start '{name}'?", () => NewGame(sys, name, career));
        }
        ImGui.EndGroup();
    }

    private static void DrawLoad()
    {
        Heading("LOAD GAME");
        _saves ??= SaveFolder.All();
        var systems = _saves.Select(s => s.System).Where(s => s.Length > 0).Distinct().ToList();
        if (ImGui.RadioButton("All", _loadFilter.Length == 0))
            _loadFilter = "";
        foreach (string sys in systems)
        {
            ImGui.SameLine();
            if (ImGui.RadioButton($"{SaveFolder.SystemName(sys)}##f_{sys}", _loadFilter == sys))
                _loadFilter = sys;
        }
        ImGui.Spacing();
        float listH = ImGui.GetContentRegionAvail().Y - 84f * S;
        if (ImGui.BeginChild("##saves", new float2?(new float2(0f, listH)), ImGuiChildFlags.None, ImGuiWindowFlags.None))
        {
            int shown = 0;
            foreach (SaveInfo s in _saves)
            {
                if (_loadFilter.Length > 0 && s.System != _loadFilter)
                    continue;
                shown++;
                ImGui.PushID(s.Id);
                ConsoleStyle.PushDisabled(!s.SystemInstalled);
                bool load = ConsoleWidgets.Button("LOAD", new float2(80f * S, 30f * S));
                ConsoleStyle.PopDisabled();
                ImGui.SameLine(0f, 6f * S);
                if (ConsoleWidgets.DangerButton("DELETE", new float2(80f * S, 30f * S)))
                {
                    SaveInfo doomed = s;
                    ConfirmActionPopup.Create(() => TrashSave(doomed), "DELETE SAVE",
                        $"Delete '{s.Name}'? It goes to the trash (or a saves-deleted folder), so you can still get it back.");
                }
                ImGui.SameLine(0f, 12f * S);
                ImGui.BeginGroup();
                ImGui.Text(s.Name);
                string where = SaveFolder.SystemName(s.System);
                if (!s.SystemInstalled)
                    where += " (not installed)";
                else if (s.System.Length > 0 && SaveSystemSwap.PlanLoad(s.System) == SaveLoadPlan.Swap)
                    where += " (switches world)";
                ImGui.TextDisabled($"{where} · {s.Updated:yyyy-MM-dd HH:mm}{(s.Version.Length > 0 ? " · " + s.Version : "")}");
                ImGui.EndGroup();
                ImGui.PopID();
                ImGui.Spacing();
                if (load && s.SystemInstalled)
                {
                    SaveInfo pick = s;
                    Confirmed("LOAD GAME", $"Load '{s.Name}'?", () => Chosen(pick));
                }
            }
            if (shown == 0)
                ImGui.TextDisabled("No saves yet.");
        }
        ImGui.EndChild();
        if (_loadStatus.Length > 0)
            ImGui.TextDisabled(_loadStatus);
    }

    private static string _loadStatus = "";   // the last delete's outcome (KSA's alerts don't show on the menu)

    // Deleting a save never erases it: on Linux it goes to the desktop trash (gio), elsewhere (or without gio) into a
    // saves-deleted folder next to the saves, so a slip can be undone. (KSA's own delete is permanent.)
    private static void TrashSave(SaveInfo save)
    {
        string dir = Path.Combine(GameSaves.SaveFolderPath, save.Id);
        try
        {
            if (OperatingSystem.IsLinux() && TryGioTrash(dir))
            {
                _loadStatus = $"'{save.Name}' moved to the trash.";
            }
            else
            {
                string bin = Path.Combine(KSA.Constants.DocumentsFolderPath, "saves-deleted");
                Directory.CreateDirectory(bin);
                string target = Path.Combine(bin, $"{save.Id} {DateTime.Now:yyyy-MM-dd HHmmss}");
                Directory.Move(dir, target);
                _loadStatus = $"'{save.Name}' moved to {bin}.";
            }
            DefaultCategory.Log.Info($"[KSAMainMenu] save '{save.Id}' deleted: {_loadStatus}");
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] couldn't delete save '{save.Id}': {ex.Message}");
            _loadStatus = $"Couldn't delete '{save.Name}': {ex.Message}. It's still there.";
        }
        _saves = SaveFolder.All();
        try
        {
            GameSaves.Refresh();
        }
        catch
        {
            // KSA's own save list catches up next time it opens
        }
    }

    private static bool TryGioTrash(string dir)
    {
        try
        {
            using var gio = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("gio")
            {
                ArgumentList = { "trash", dir },
                UseShellExecute = false,
                RedirectStandardError = true,
            });
            if (gio == null)
                return false;
            gio.StandardError.ReadToEnd();
            gio.WaitForExit(10000);
            return gio.ExitCode == 0 && !Directory.Exists(dir);
        }
        catch
        {
            return false;   // no gio: use the saves-deleted folder
        }
    }

    private static void DrawOptions()
    {
        Heading("MENU OPTIONS");
        MenuSettings s = MenuConfig.Settings;
        bool changed = false;
        changed |= ImGui.Checkbox("Skip the menu at launch (go straight into the game)", ref s.SkipMenu);
        changed |= ImGui.Checkbox("Ask which world (Sol, Kerbol, ...) when KSA starts", ref s.AskWorld);
        changed |= ImGui.Checkbox("Use KSA's own start-up popup instead", ref s.ClassicPopup);
        changed |= ImGui.Checkbox("Kittens", ref s.Kittens);
        ImGui.Spacing();
        ImGui.TextDisabled("View");
        changed |= Slider("Height (body radii)", ref s.AltitudeRadii, 0.05f, 3f);
        changed |= Slider("Planet below centre (deg)", ref s.PlanetBelowDeg, 10f, 80f);
        changed |= Slider("Angle from the sun (deg)", ref s.SunAngleDeg, 0f, 150f);
        changed |= Slider("Drift (deg/min)", ref s.DriftDegPerMin, 0f, 20f);
        // Fork (KSA Reprogrammed): the logo, from menu/Logos; a click goes to the next picture there.
        ImGui.Spacing();
        ImGui.TextDisabled("Logo");
        changed |= NextPicture("Logo", ref s.Logo);
        ImGui.SameLine();
        if (ConsoleWidgets.DangerButton("Reset everything to default"))
        {
            // fork: every option as the mod comes (kittens' places too)
            MenuConfig.Settings = s = new MenuSettings();
            changed = true;
        }
        changed |= Slider("Logo height (of the screen's)", ref s.LogoHeight, 0.15f, 0.6f);
        changed |= Slider("Film of the system after (s idle, 0: never)", ref s.TourAfterSeconds, 0f, 120f);
        if (s.AutoStartSave.Length > 0)
        {
            // fork: the game asked to open by itself on the New Game screen
            ImGui.Spacing();
            ImGui.TextDisabled($"Auto-load: KSA loads '{s.AutoStartSave}' at launch (hold Shift while it loads for the menu).");
            if (ConsoleWidgets.Button("Show the menu at launch"))
            {
                (s.AutoStartSave, AutoStart.Ours) = ("", false);
                changed = true;
            }
        }
        else
            changed |= ImGui.Checkbox("Don't suggest auto-load for a save loaded three launches in a row", ref s.NoAutoStartOffer);
        if (changed)
            MenuConfig.Save();
        // fork: a release's own two: its notes for a report, and the export from KSP made again.
        if (Exporter.Here)
        {
            ImGui.Spacing();
            if (ConsoleWidgets.Button("Open the log folder"))
                Setup.OpenLogs();
            ImGui.SameLine();
            if (ConsoleWidgets.Button("Redo the export from KSP"))
                ConfirmActionPopup.Create(Setup.Redo, "REDO THE EXPORT?",
                    "KSA restarts on the first-start screen. Only what changed in your KSP or its mods is exported again.");
        }
        ImGui.Spacing();
        ImGui.TextWrapped($"Kitten positions and poses are in {ModFolders.Setting("menu.json")}. Changing \"Kittens\" " +
                          "takes effect next launch.");
        ImGui.Spacing();
    }

    private static bool NextPicture(string what, ref string file)
    {
        List<string> files = MenuLook.LogoFiles();
        files.Add("");
        if (!ConsoleWidgets.Button($"{what}: {(file.Length > 0 ? file : "none")}"))
            return false;
        file = files[(files.IndexOf(file) + 1) % files.Count];
        return true;
    }

    private static bool Slider(string label, ref double value, float min, float max)
    {
        float v = (float)value;
        ImGui.SetNextItemWidth(260f * S);
        if (!ImGui.SliderFloat(label, ref v, min, max))
            return false;
        value = v;
        return true;
    }

    private static void DrawCredits()
    {
        Heading("CREDITS");
        ImGui.TextWrapped("Kitten Space Agency by RocketWerkz: the game, its kittens (Hunter, Banjo and Polaris), " +
                          "planets and everything this menu stands on.");
        ImGui.Spacing();
        ImGui.TextWrapped("Kerbal Space Program and KSP2 by Squad / Intercept Games, whose title screens inspired this one.");
        ImGui.Spacing();
        ImGui.TextWrapped("StarMap (mod loader), Borea (launcher), Harmony, and the community mods in the Mods tab.");
        ImGui.Spacing();
        ImGui.TextWrapped("Bebas Neue font by Dharma Type (SIL Open Font License).");
        ImGui.Spacing();
        ImGui.TextWrapped("Kitten Main Menu by ghost225.");
        ImGui.Spacing();
    }

    private static void Heading(string text)
    {
        // Fork (KSA Reprogrammed): the way back first, at the top left (close to the button that opens
        // them, so going back is a short move), then the title, in the title font.
        if (MenuLook.Back(_u))
        {
            _screen = Screen.Main;
            _loadStatus = "";
        }
        ImGui.SameLine(0f, 18f * _u);
        Logo.PushTitleFont(38f * _u);
        ImGui.Text(text);
        ImGui.PopFont();
        ConsoleWidgets.Rule();
    }

    private static void OpenModsTab()
    {
        GameSettings.Show = true;
        try
        {
            FieldInfo? tab = typeof(GameSettings).GetField("_openTab", BindingFlags.NonPublic | BindingFlags.Static);
            if (tab != null)
                tab.SetValue(null, Enum.Parse(tab.FieldType, "Mods"));
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] couldn't open the Mods tab: {ex.Message}");
        }
    }
}
