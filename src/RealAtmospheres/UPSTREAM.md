# RealAtmospheres (fork)

The system-agnostic sky-rendering half of Real Atmospheres, a KSA mod that patches KSA's atmosphere and cloud shaders.
Originally written by Brimfyr under the MIT license (see `LICENSE`). This fork retains only improvements that apply to
any star system (such as Kerbol) and targets KSA 2026.11.10.5801+.

- Upstream: https://github.com/Brimfyr/RealAtmospheres
- Forked from commit `19dc37a55b2e359bd8eec2f5b41722ab11ae0c46` (2026-10-09, version 1.1.0, built for KSA 2026.10.10).

## Retained from upstream

- **Shadow-shader pipeline (`ShadowBuilder.cs`, `ModMain.cs`):** During StarMap's `BeforeMain` hook, copies KSA's
  `Content/Core/Shaders` into `ShadowContent/Core/Shaders` in the mod cache, applies text-anchored patches, and uses a
  Harmony prefix on `RenderCore.ShaderModuleUtils.FromFile` to redirect shader compilation. Patches are fail-soft: if an
  anchor match count differs from expectations, that patch is skipped and logged.
- **`NearbyBody.cs`:** Harmony transpiler on `CelestialSystem.GetNearbyAstronomical` preventing a small moon from
  displacing its parent planet as the detailed body. `Install` now reports its status, and the IL matcher handles
  compiler-fused `bge.un` branches used by this KSA build (upstream expected `clt` and skipped).
- **Core shader patches in `Payloads.cs`:** 2D cloud terminator fade (`2DCloud.comp`), relief-softened planetary
  self-shadowing on terrain and ground clutter (`Planet.frag`, `GroundClutter/Solid.frag`), and thick-deck near-face
  lighting (`RaymarchCloud.comp`).
- **Tabulated density-falloff hook:** `RaDensityFalloff` helper in `AtmosphereData.glsl` and the six density evaluation
  sites in `AtmosphereFunctions.glsl`, `AerialPerspectiveLut.comp`, `Atmosphere.comp`, and `Godrays.glsl`.

## Changes in this fork

- **`ModMain.cs`:** Removes obsolete upstream content hooks (`KSA.Mod.LoadAssetBundles`, `LoadSystems`, `PrepareSystems`,
  removed in this KSA build). Adds a Harmony finalizer on `FromFile` that catches shader compilation failures, logs the
  error, compiles KSA's stock shader instead, and permanently falls back to stock for that file. Logs a single startup
  summary listing applied, skipped, and disabled patches. Initializes as a module under `src/Reprogrammed` (no StarMap
  attributes or standalone `mod.toml`).
- **`Settings.cs` and `content/skies.toml`:** Replaces upstream's ModMenu UI (`Menu.cs`) and Documents-folder config
  with a plain TOML toggle per patch.
- **`Payloads.cs` (terrain self-shadow):** Updates anchors after KSA removed `vec3 prefilteredAmbient = selfShadowFactor * GetAmbient(`,
  patching both current sky-light self-shadow sites (`ambientLut` and presampled sky scale).
- **`Payloads.cs` (thick-deck lighting):** Generalizes `RaLitAtFace()` beyond Venus's hardcoded radii to any
  color-mapped layer (as upstream) or any layer spanning at least `deck_min_thickness_km` (8 km) from base to top.
  **Disabled by default (`thick_deck_light = false`):** testing on Eve, Jool, and Duna showed negligible benefit at
  20 km, surface, or terminator views while introducing bright blue blotches and colored speckles above Eve's and Jool's
  terminator limb from low orbit.
- **`DensityTables.cs` (new), `density/*.density.toml`, `tools/make_density_tables.py`:** Moves ln-density tables from
  compiled C# arrays into data files. Any mod can ship `[[body]]` tables (ID, radius, Rayleigh scale-height guard, step,
  and ln-density samples) under `<mod folder>/RealAtmospheres/*.density.toml`, which are compiled into GLSL at startup.
  Tables affect only the gas (Rayleigh) component while aerosols remain exponential; with `density_keep_column` enabled
  (default), each table preserves the visual exponential's total optical column. During export, `kerbol.density.toml` is
  generated locally from the player's KSP pressure/temperature curves (`p * M / (R * T)` up to `DepthM`) for Kerbin, Eve,
  Duna, and Laythe; unlisted bodies use their XML `<Physical>` profile. Jool is intentionally omitted because its KSP
  curve holds roughly one-third the column of its 46 km visual scale height and loses its orbital limb glow.
- **`Payloads.cs` (new patch: `stars-hidden-by-sky`):** Masks background stars and the Milky Way (depth 0) in
  `Atmosphere.comp` according to sky luminance along the view ray while leaving the Sun disc and space views untouched.
  Because small bodies in KSA stay bright well into twilight (Kerbin at -8 deg solar elevation matches daytime zenith
  luminance, measured via `debug_sky_luminance`), stars emerge deeper into night rather than during early twilight.

## Dropped from upstream

- XML shadow copying, `SharedShadow.cs`, and all Sol body/cloud XML edits (this project manages its own system XML).
- Flight atmosphere tables (`FlightAtmospheres.cs`, flight arrays in `AtmosphereTables*.cs`, `make_flight_atmospheres.py`),
  superseded by KSA's native tabulated physical atmosphere.
- Sol-specific shader patches: Mars dust phase and double exponential, Titan altitude Rayleigh color, giant haze bands
  and sim clock, Venus shell, Triton cloud gain and thin-cloud shadows (`CloudShadows.glsl` no longer exists), Earth/Mars
  coverage lift, giant map flow and 2D skylight tinting, and cloud ring shadows.
- Upstream non-commercial release assets (textures, images in `content/`, and Python asset generators).

Keep modifications minimal and documented here to simplify merging future upstream updates.

## Additional fork patches

### Ring lighting (`ring-light`)
Settings: `ring_light`, `ring_min_sun_deg = 20`. Clamps the effective solar elevation to at least 20 deg above the ring
plane for self-shading in `Rings/RingShading.glsl` (both 2D and volumetric rings). KSA scales ring brightness by column
optical depth over `|N.L|`, which turns zero-tilt KSP rings nearly black (e.g., Sarnus stays within 2 deg of its ring
plane). Planet-on-ring and ring-on-planet shadows are unchanged.

### Star glare dimming (`stars-dimmed-by-glare`)
Settings: `stars_dimmed_by_glare`, `stars_glare_lit_from = 0.003`, `stars_glare_lit_full = 0.3` (`StarGlare.cs`). Fades
stars and the Milky Way when bright objects are in view (similar to Distant Object Enhancement in KSP, whereas stock KSA
keeps stars at constant brightness).

- **Measurement (postfix on `Program.UpdateShaderData`):** Per camera and frame, the Sun contributes `1.0` when on
  screen, fading to `0.0` at 10 deg off-screen and scaled by its unoccluded disc fraction (circle-circle lens overlap).
  Planetary glare is sampled with a frame-jittered (R2 sequence) 24x14 frustum ray grid against in-view bodies, summing
  the screen fraction of sunlit surface weighted by `cos(sun_angle)`. The target fade is the max of the Sun term and a
  log-scale smoothstep of the lit screen fraction, eased down over ~0.2 s and back up over ~1 s.
- **Shader plumbing:** Packs the fade float into `UboCameraData._padding2` (`pad0` in GLSL, 0 by default = no fade);
  `Star.frag` and `MilkyWay.frag` multiply their output by `1.0 - fade`.
- **Differences from DOE / stock KSP:** Uses measured lit screen fraction rather than angular-size/phase approximations,
  works in map view as well as flight, and preserves KSA's native un-dimmed skybox brightness (instead of DOE's 0.25
  cap). Distant planets dim less than in DOE (e.g., Kerbin from Mun is ~0 vs ~20% in DOE). Lit vessels and rings are
  excluded; daytime atmospheric veiling is handled separately by `stars-hidden-by-sky`.
- **Verified values (Kerbol/Kerbin scenario, 9 views):** night side 0.01, Sun occluded behind Kerbin 0.00, day side at
  2.5 radii 1.00 (lit share 0.32), at 8 radii 0.46 (0.026), half phase at 3 radii 0.66, Sun on screen 1.00, Sun 5 deg
  above top edge 0.51, 15 deg off-screen 0.01.
