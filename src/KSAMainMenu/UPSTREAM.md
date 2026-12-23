# KSAMainMenu (fork)

A KSP-style main menu for Kitten Space Agency providing a title screen over the home body, New Game, Load Game,
Settings, Credits, and Quit. Originally written by ghost225 under the MIT license (see `LICENSE`; the bundled Bebas Neue
font is under the SIL Open Font License, `content/Fonts/BebasNeue-OFL.txt`).

- Upstream: https://github.com/ghost225/KSAMainMenu
- Forked from commit `8f608b5a2e7be6ff06932fe27d6d5b394cf7f27b` (2026-11-06, version 0.1.0).

## Changes in this fork

- **`Menu.cs`:** Generalizes the Career/Sandbox toggle in New Game to work with any career mod listed in `CareerMods`
  rather than only KSAScience; integrates this project's `Campaign.Ksa.Career` (`SetProgression(bool)`, `StartNewGame()`).
- **`MenuLook.cs` (new) and `Menu.cs` (`Draw`, `DrawMain`, `Heading`, `DrawOptions`):** Places a large title logo at top
  left (loaded from `menu/Logos`, selected via `menu.json` and configurable in Menu Options) with borderless title-font
  menu items beneath it; scales proportionally with screen height and dims the logo behind sub-screens. `Logo.Draw` also
  renders the active logo on the loading screen and world picker.
- **`CareerSetup.cs` (new), `Menu.cs` (`DrawNewGame`, `NewGame`, `StartInPlace`, `OnUniverseReady`), `MenuConfig.cs`
  (`LaunchRequest`):** Replaces New Game with an agency-founding screen: flag selector (`content/Flags`), agency name,
  Career/Sandbox mode, difficulty preset and three reward multipliers, and a building-limits toggle. Passes choices to
  the career mod's `Configure(string, string, double, double, double, bool)` if available.
- **`CareerSetup.cs` (styling):** Styled to match the rest of the menu (clean typography, thin arcs, world selector
  populated from KSA body data), with optional icons exported locally from the player's KSP install
  (`tools/import_ksp_icons.py`, stored in `menu/Icons`).
- **`Menu.cs` (navigation & overlays):** Keeps the menu visible (dimmed) behind KSA's settings window and popups instead
  of hiding it; adds a consistent top-left Back control (`MenuLook.Back`) on every sub-screen; adds "Reset everything
  to default" in Menu Options.
- **`MenuLook.Word(hold:)` and `Menu.cs`:** Makes QUIT a hold-to-confirm action instead of a confirmation modal; `Tour.cs`
  animates a camera pull-back and black shutters while holding. Removes the subtitle line under the logo and fades
  screens in smoothly.
- **`AutoStart.cs` (new), `Startup.cs`, `Menu.cs`:** Adds an optional auto-load target save (New Game `AUTO START`
  toggle; `AutoStartSave` in `menu.json` tracks saves in that campaign; hold Shift at launch or disable in Menu Options
  to bypass). Automatically offers to enable auto-start after opening the same save three launches in a row
  (`AutoStart.Offer`, `AutoLoadPopup`).
- **`Tour.cs` (new), `MenuScene.cs` (`BeforeCameraFrame`, kittens), `Menu.cs` (`Draw`):** Adds an idle camera tour
  (`TourAfterSeconds` in `menu.json`, `0` to disable) that pulls away from the home body and cycles through other bodies
  across six continuous camera moves with full-screen fade transitions.
- **`Tour.cs` (`Programmes`) and `MenuScene.cs` (ground scenes & takes):** Adds 18 surface-shot templates (`Vista`,
  `Close`, `Far`, `Chase`, `Skim`, `Crane`, `Circle`, `Hero`, `Dusk`, `Swim`, `Jet`, `Land`, `Sunset`, `Lander`,
  `Aerial`, `Descent`, `Ascent`, `Watch`), each defining a camera path and animated cast (standing, walking, running,
  jetpacking) on a level sunlit spot (or shoreline on ocean worlds, framed toward a large neighbor when available) and
  mirrored to stay on the sunlit side. `Descent` and `Ascent` transition continuously between orbit and surface;
  eclipsed bodies are skipped. Over Kerbin the tour follows a curated sequence of orbital and ground takes, and when
  KSP Characters is installed Kerbals replace kittens in both orbital and surface shots.
- **`MenuScene.cs` (props, lighting, animation):** Instantiates KSP's Two-Stage Lander in memory from exported parts
  (`crafts/TwoStageLander.json`, submitted before `Universe.UpdateRenderData`) and places a planted flag
  (`content/flag.xml`, using the last agency flag texture). Applies character expression poses, idle head/body turns on
  standing Kerbals, and per-helmet point fill lights (submitted after `CrewPortraitPanel.SubmitFaceCamFillLights`).
  Renders jetpack plumes via KSA's native `MmuRcsVac` exhaust after `VolumetricExhaustRenderer.UpdateTestInstances`,
  advancing ocean waves and plumes on the menu clock while the universe is paused. Forces crew animation at any distance
  (`AnimatedRenderable.Priority`) and culls beyond 2.5 km. Fades briefly to black between cuts (shorter between cuts on
  the same body, keeping the body title visible until the tour changes bodies) and holds black on new surface targets
  until terrain maps and clutter finish loading.
- **`MenuScene.BeforeMilkyWay`:** Skips `MilkyWayRenderer.RenderMilkyWay` during ground shots to work around gray/green
  sky blocks and black shadow artifacts on affected frames.
- **`src/Shared/TessellationBudget.cs` (shared with `Campaign.Ksa`, installed from `MenuScene.Patch`):** Dynamically
  adjusts the planet renderer's `_tessellationRange` (50 m base) from GPU tessellation readbacks to prevent buffer
  overflows and flashing terrain holes on small bodies (Minmus, Gilly). `Tour.Follow` also avoids re-targeting a body
  the camera is already following.
- **`Compat.cs` (new) plus single-line updates in `Saves.cs`, `Startup.cs`, `WorldPicker.cs`, `Menu.cs`:** Adapts to
  KSA 2026.11 API renames (`SystemLibrary.PickerSystems()`, `SystemTemplate.BodyTemplates()`).
- **`Restarter.cs`:** Adds Windows relaunch support (`SpawnWindows`); upstream only supported Linux.
- **`KSAMainMenu.csproj` and file layout:** Builds against repository `Directory.Build.props` paths instead of NuGet
  packages and runs as a module initialized by `src/Reprogrammed` (no StarMap attributes or standalone `mod.toml`).
  Reads static assets from `content/` and stores settings, logs, and caches in the user data directory
  (`src/Shared/ModFolders.cs`) instead of beside the DLL.

Everything else remains upstream. Keep modifications minimal and documented here to simplify merging future upstream updates.
