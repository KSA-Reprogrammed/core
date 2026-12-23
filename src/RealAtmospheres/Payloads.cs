using System.Globalization;

namespace RealAtmospheres;

/// <summary>
/// Anchors (text of the game's shaders, 2026.11.10) and what replaces them. An anchor is matched exactly, after line
/// ends are made LF, and must occur exactly as often as its site says; otherwise the whole patch is skipped.
/// </summary>
internal static class Payloads
{
    /// <summary>One textual edit: in File, Stock (expected Count times) becomes Patch.</summary>
    public sealed record Site(string File, string Stock, string Patch, int Count = 1);

    // ---------------- 2DCloud.comp: terminator fade (upstream, unchanged) ----------------
    // The transmittance LUT's planet shadow is a knife edge at the layer's top. A layer shaded like a surface
    // (Lambertian 0.5 and up) fades across ~11 deg of solar zenith around the terminator, standing in for the
    // self-shadowing its volumetric clouds have; a thin, unshaded layer fades over the sweep in which the planet's
    // shadow climbs from its base to its top. Generic: it reads only the layer's radii and its Lambertian.

    private const string TerminatorAnchor =
        "color.rgb *= mix(1.0, lambertian, uboCloudLayer.twoDimensionalCloudLambertian);";

    public static readonly Site[] CloudTerminator =
    {
        new("Clouds/2DCloud.comp", TerminatorAnchor, TerminatorAnchor + "\n" +
"""

        // PATCHED (RealAtmospheres: 2D cloud terminator fade): the day/night rolloff, apart from the Lambertian blend.
        // The transmittance LUT's planet shadow is a knife edge at the layer's top. A layer shaded like a surface
        // fades across ~11 deg of solar zenith around the terminator, standing in for the self-shadowing its
        // volumetric clouds have; a thin, unshaded layer fades as the planet's shadow climbs from its base to its top.
        {
            float raSunCos = dot(normalize(cloudPosition - planetPosition), lightDirection);
            float raTop = min(atmosphereDataUbo.planetRadius / uboCloudLayer.topRadius, 1.0);
            float raBase = min(atmosphereDataUbo.planetRadius / uboCloudLayer.bottomRadius, 1.0);
            float raShadowAtTop = -sqrt(1.0 - raTop * raTop);      // the Sun's zenith cosine as the shadow reaches it
            float raShadowAtBase = -sqrt(1.0 - raBase * raBase);
            float raShaded = smoothstep(0.0, 0.5, uboCloudLayer.twoDimensionalCloudLambertian);
            color.rgb *= smoothstep(mix(raShadowAtTop, -0.12, raShaded), mix(raShadowAtBase + 0.02, 0.08, raShaded), raSunCos);
        }
""".TrimEnd('\n')),
    };

    // ---------------- Planet.frag + GroundClutter/Solid.frag: the planet's own shadow on its terrain ----------------
    // Upstream's, unchanged except for the sky-light anchor, which moved in this build (the ambient LUT term and
    // the presampled sky now take selfShadowFactor in two places; upstream's single prefilteredAmbient line is gone),
    // and for calling the game's shadow and transmittance functions where upstream wrote them out again.
    // The game draws a body's shadow on its own ground as a smooth ball's (the LUT's 0.57 deg soft shadow, and the
    // body eclipsing itself as a 0.999 R ball), so ground facing the Sun went from lit to black along one line. The
    // shadow now starts at the ball's horizon as seen from each point's height and closes over the band the body's
    // relief (uboPlanet.heightScale) spreads it across, sqrt(2 relief / R) held to 0.01-0.1 rad. Generic.

    private const string TerrainShadowFuncs =
"""

// ---- RealAtmospheres: the planet's own shadow on its terrain, softened by its relief (upstream Real Atmospheres) ----
bool RaOwnShadowKnown(int celestialIndex)
{
    return celestialIndex >= 0 && celestialIndex < global.celestial.bodyCount;
}

// 1 sunward of the horizon of a ball of `limb` times the body's mean radius seen from the point's height, 0 a band
// below it: sqrt(2 relief / R), held between 0.01 and 0.1 rad and never narrower than the Sun's own diameter.
float RaOwnShadow(vec3 worldPosition, vec4 sunPosition, int celestialIndex, float relief, float limb)
{
    if (!RaOwnShadowKnown(celestialIndex))
        return 1.0;
    vec3 centre = global.celestial.bodies[celestialIndex].xyz;
    float radius = global.celestial.bodies[celestialIndex].w;
    vec3 up = worldPosition - centre;
    float r = length(up);
    vec3 toSun = sunPosition.xyz - worldPosition;
    float sunDistance = length(toSun);
    float sunElevation = asin(clamp(dot(up, toSun) / (r * sunDistance), -1.0, 1.0));
    float horizonDip = acos(clamp(limb * radius / r, 0.0, 1.0));
    float sunDiameter = 2.0 * asin(clamp(sunPosition.w / sunDistance, 0.0, 1.0));
    float band = max(clamp(sqrt(2.0 * max(relief, 0.0) / radius), 0.01, 0.1), sunDiameter);
    return smoothstep(-band, 0.0, sunElevation + horizonDip);
}

// The other bodies' shadows on a body's ground, by the game's own function, and the fade toward its night side. The
// body's own shadow is RaOwnShadow's. The game's switch for that (CELESTIAL_SHADOWS_DISABLE_SELF_SHADOWING) reaches a
// tenth of the radius up, and the ground of small moons stands higher.
float RaOtherShadows(vec3 ground, vec4 sun, vec3 up, int body)
{
    if (!RaOwnShadowKnown(body))
        return getCelestialShadow(ground, sun);
    float light = smoothstep(-0.2, 0.0, dot(up, normalize(sun.xyz - global.celestial.bodies[body].xyz)));
    for (int other = 0; other < global.celestial.bodyCount && light > 0.0; other++)
        if (other != body)
            light *= applyCelestialShadow(ground, sun, other);
    return light;
}

// The radius to give GetTransmittanceFromLut for the planet's shadow in it: next to none where RaOwnShadow stands in.
float RaShadowRadius(float planetRadius, int body)
{
    return RaOwnShadowKnown(body) ? planetRadius * 1e-6 : planetRadius;
}
""";

    private const string PlanetFrag = "Planet/Planet.frag", ClutterFrag = "Planet/GroundClutter/Solid.frag";

    public static readonly Site[] TerrainShadow =
    {
        new(PlanetFrag, "#include \"../Common/CelestialShadows.glsl\"\n",
            "#include \"../Common/CelestialShadows.glsl\"\n" + TerrainShadowFuncs + "\n"),
        new(PlanetFrag,
            "    float selfShadowFactor = getSelfCelestialShadow(inWorldPosition.xyz, sunPosition, sphereWorldNormal, uboPlanet.celestialIndex);\n",
            "    // PATCHED (RealAtmospheres: the planet's own shadow, softened by its relief): in place of the body's eclipse of\n" +
            "    // itself and the LUT's planet soft shadow; the sky's light keeps the game's cut-off point, closed over the same band\n" +
            "    float raOtherShadows = RaOtherShadows(inWorldPosition.xyz, sunPosition, sphereWorldNormal, uboPlanet.celestialIndex);\n" +
            "    float selfShadowFactor = raOtherShadows * RaOwnShadow(inWorldPosition.xyz, sunPosition, uboPlanet.celestialIndex, uboPlanet.heightScale, 1.0);\n" +
            "    float raSkyShadowFactor = raOtherShadows * RaOwnShadow(inWorldPosition.xyz, sunPosition, uboPlanet.celestialIndex, uboPlanet.heightScale, 0.999);\n"),
        new(PlanetFrag,
            "        vec3 transmittanceToSun = GetTransmittanceFromLut(planetRadius, planetRadius, atmosphereRadius, distanceFromPlanetCenter,\n" +
            "        dot(zenithDirection, directionToSun), TRANSMITTANCE_LUT_TEXTURE, GLOBAL_CLAMP_SAMPLER, float(global.lighting.atmosphereLutLayer));\n",
            "        vec3 transmittanceToSun = GetTransmittanceFromLut(RaShadowRadius(planetRadius, uboPlanet.celestialIndex), planetRadius, atmosphereRadius, distanceFromPlanetCenter,\n" +
            "        dot(zenithDirection, directionToSun), TRANSMITTANCE_LUT_TEXTURE, GLOBAL_CLAMP_SAMPLER, float(global.lighting.atmosphereLutLayer));\n"),
        // the sky's light: both places this build takes the self shadow for it (upstream's one anchor is gone)
        new(PlanetFrag, "        vec3 ambientLut = selfShadowFactor * GetAmbient(", "        vec3 ambientLut = raSkyShadowFactor * GetAmbient("),
        new(PlanetFrag, "            selfShadowFactor * global.camera.pbrExposure, prefilteredAmbient, prefilteredReflection);",
            "            raSkyShadowFactor * global.camera.pbrExposure, prefilteredAmbient, prefilteredReflection);"),
        new(ClutterFrag, "#include \"../../Common/CelestialShadows.glsl\"\n",
            "#include \"../../Common/CelestialShadows.glsl\"\n" + TerrainShadowFuncs + "\n"),
        new(ClutterFrag, "    lightColor *= global.camera.pbrExposure;\n",
            "    lightColor *= global.camera.pbrExposure;\n" +
            "    // PATCHED (RealAtmospheres: the planet's own shadow, softened by its relief), with or without the shadow terms\n" +
            "    lightColor *= RaOwnShadow(inWorldPosition.xyz, sunPosition, pushConsts.celestialIndex, uboPlanet.heightScale, 1.0);\n"),
        // the stock asks for body 1 here; the rocks' own body is the one planetPos() reads
        new(ClutterFrag,
            "        float shadowFactor = getSelfCelestialShadow(inWorldPosition.xyz, sunPosition, normalize(inWorldPosition.xyz - planetPos()), 1);\n",
            "        float shadowFactor = RaOtherShadows(inWorldPosition.xyz, sunPosition, normalize(inWorldPosition.xyz - planetPos()), pushConsts.celestialIndex);\n"),
        new(ClutterFrag,
            "        vec3 transmittanceToSun = GetTransmittanceFromLut(planetRadius, planetRadius, atmosphereRadius, distanceFromPlanetCenter,\n" +
            "            dot(zenithDirection, directionToSun), TRANSMITTANCE_LUT_TEXTURE, GLOBAL_CLAMP_SAMPLER, float(global.lighting.atmosphereLutLayer));\n",
            "        vec3 transmittanceToSun = GetTransmittanceFromLut(RaShadowRadius(planetRadius, pushConsts.celestialIndex), planetRadius, atmosphereRadius, distanceFromPlanetCenter,\n" +
            "            dot(zenithDirection, directionToSun), TRANSMITTANCE_LUT_TEXTURE, GLOBAL_CLAMP_SAMPLER, float(global.lighting.atmosphereLutLayer));\n"),
    };

    // ---------------- RaymarchCloud.comp: an optically thick step lit at its near face ----------------
    // Upstream's lighting, re-keyed. The raymarch takes one sample at the end of each step and lets it stand for the
    // whole step; in a dense deck one step holds tens of optical depths, and the light is looked up kilometres inside
    // the cloud, where next to none arrives, so a dense deck darkens as the camera backs away. Where a step holds more
    // than 2 optical depths, the point where its first optical depth ends is found by halving (up to five times), and
    // the light, colour and position are taken there; the light there also sums the density toward the Sun over the
    // first 7.5 mean free paths, which the engine's long light-march steps miss. Upstream applied it to the giants
    // (colour-mapped layers) and to Venus by its radii; here to any colour-mapped layer and to any layer at least
    // deck_min_thickness_km thick (lowest base to highest top), whatever the body.

    private const string FaceLightFuncAnchor =
        "// Raymarches the cloud color, returns color, cloud absorption (to be applied to background)\n";

    private static string FaceLightFunc(double deckMinThicknessKm) =>
        "// ---- RealAtmospheres: thick decks lit at the face of an optically thick step, under the cloud's own shadow there ----\n" +
        "// Colour-mapped layers (gas giants' decks) and any layer at least " + deckMinThicknessKm.ToString("0.###", CultureInfo.InvariantCulture) + " km from its lowest base to its highest top.\n" +
        "bool RaLitAtFace()\n" +
        "{\n" +
        "    return volumetricColorMapSpecialization > 0\n" +
        "        || uboCloudLayer.topRadius - uboCloudLayer.bottomRadius >= " + (deckMinThicknessKm * 1000.0).ToString("0.0###", CultureInfo.InvariantCulture) + ";\n" +
        "}\n" +
        "\n" + FaceLightFuncAnchor;

    private const string FaceLightAnchor =
        "        // Perform lighting calculations if we have non-zero density\n" +
        "        if (cloudDensity > 0.0)\n" +
        "        {\n" +
        "            float densityToLight = GetDensityToLight(rayPosition, planetPosition, lightDirection, innerCloudRadius,\n";

    private const string FaceLight =
        "        // PATCHED (RealAtmospheres: an optically thick step is lit where its first optical depth ends, not at its far end)\n" +
        "        vec3 raLitPosition = rayPosition;\n" +
        "        float raLitDensity = cloudDensity;\n" +
        "        if (RaLitAtFace() && cloudDensity * currentStepSize > 2.0)\n" +
        "        {\n" +
        "            vec3 raStepStart = rayPosition - worldViewDir * currentStepSize;\n" +
        "            float raNear = 0.0; float raFar = currentStepSize; float raDepth = 0.0;\n" +
        "            int raCuts = clamp(int(ceil(log2(cloudDensity * currentStepSize))), 1, 5);\n" +
        "            for (int raCut = 0; raCut < raCuts; raCut++)\n" +
        "            {\n" +
        "                float raMiddle = 0.5 * (raNear + raFar);\n" +
        "                vec3 raPosition = raStepStart + worldViewDir * raMiddle;\n" +
        "                float raProfile = 0.0; float raBrightness = 1.0; float raNoise = 0.0; vec3 raColor;\n" +
        "                float raDensity = GetCloudDensity(raPosition, planetPosition, innerCloudRadius, outerCloudRadius,\n" +
        "                    noiseSampler, interpolatedMipLevels, vec2(uboCloudLayer.minInvNoiseScale, uboCloudLayer.maxInvNoiseScale),\n" +
        "                    raProfile, raBrightness, raColor, raNoise);\n" +
        "                if (raDepth + raDensity * (raMiddle - raNear) >= 1.0)\n" +
        "                {\n" +
        "                    raFar = raMiddle;\n" +
        "                    raLitPosition = raPosition;\n" +
        "                    raLitDensity = raDensity;\n" +
        "                    dimensionalProfile = raProfile; multipleScatteringBrightness = raBrightness;\n" +
        "                    localColor = raColor; noiseProfile = raNoise;\n" +
        "                }\n" +
        "                else\n" +
        "                {\n" +
        "                    raDepth += raDensity * (raMiddle - raNear);\n" +
        "                    raNear = raMiddle;\n" +
        "                }\n" +
        "            }\n" +
        "        }\n" +
        "\n" +
        "        // Perform lighting calculations if we have non-zero density\n" +
        "        if (cloudDensity > 0.0)\n" +
        "        {\n" +
        "            float densityToLight = GetDensityToLight(raLitPosition, planetPosition, lightDirection, innerCloudRadius,\n";

    private const string NearLightAnchor =
        "            // Animate the light ray dithering noise with the golden ratio which is cheaper than resampling the noise texture per-step\n";

    private const string NearLight =
        "            // PATCHED (RealAtmospheres: the cloud's own shadow on the sample, which the light march's long steps miss)\n" +
        "            if (RaLitAtFace())\n" +
        "            {\n" +
        "                float raFree = 1.0 / max(raLitDensity, 1e-9);\n" +
        "                float raNearLight = 0.0; float raFrom = 0.0;\n" +
        "                for (int raPart = 0; raPart < 4; raPart++)\n" +
        "                {\n" +
        "                    float raTo = raFree * (raPart == 0 ? 0.5 : raPart == 1 ? 1.5 : raPart == 2 ? 3.5 : 7.5);\n" +
        "                    float raProfile = 0.0; float raBrightness = 1.0; float raNoise = 0.0; vec3 raColor;\n" +
        "                    raNearLight += (raTo - raFrom) * GetCloudDensity(raLitPosition + lightDirection * (0.5 * (raFrom + raTo)),\n" +
        "                        planetPosition, innerCloudRadius, outerCloudRadius, noiseSampler, interpolatedMipLevels,\n" +
        "                        vec2(uboCloudLayer.minInvNoiseScale, uboCloudLayer.maxInvNoiseScale), raProfile, raBrightness, raColor, raNoise);\n" +
        "                    raFrom = raTo;\n" +
        "                }\n" +
        "                densityToLight = max(densityToLight, raNearLight);\n" +
        "            }\n" +
        "\n" + NearLightAnchor;

    public static Site[] ThickDeckLight(double deckMinThicknessKm) => new Site[]
    {
        new("Clouds/RaymarchCloud.comp", FaceLightFuncAnchor, FaceLightFunc(deckMinThicknessKm)),
        new("Clouds/RaymarchCloud.comp", FaceLightAnchor, FaceLight),
        new("Clouds/RaymarchCloud.comp", NearLightAnchor, NearLight),
        new("Clouds/RaymarchCloud.comp", "            averagePosition += integrationWeight * rayPosition;\n",
            "            averagePosition += integrationWeight * raLitPosition;\n"),
    };

    // ---------------- Atmosphere.comp: stars hidden by a bright sky (new in this fork) ----------------
    // The sky pass composites what is behind it as background * transmittance + inscatter, so stars are dimmed only
    // by the air's extinction, and they show in a mid-blue daytime sky. An eye (or a camera exposed for the sky) sees
    // a star only against a dark enough sky. So where the pixel is background (no geometry: depth 0, the stars and
    // the Milky Way), its transmittance is further multiplied by a veil that falls, in log of the sky's own
    // luminance along that ray (after eclipses and godrays are taken off), from 1 below stars_full_below to 0 above
    // stars_gone_above. The Sun's disc and a few of its radii round it are left alone. From above the atmosphere a
    // ray that misses it never reaches this code, so the black sky of space is unchanged; behind the bright limb,
    // as from the ground, the stars fade as they really do.

    private const string StarVeilAnchor =
        "    inscatter *= global.lighting.sunColor.rgb;\n    inscatter += aurora;\n";

    private static string StarVeil(double fullBelow, double goneAbove)
    {
        var inv = CultureInfo.InvariantCulture;
        return
            "    inscatter *= global.lighting.sunColor.rgb;\n" +
            "\n" +
            "    // PATCHED (RealAtmospheres: stars hidden by a bright sky): the background (depth 0: stars, Milky Way) is\n" +
            "    // veiled by the sky's own luminance along this ray, in log, from fully seen to gone; the Sun's disc is kept\n" +
            "    if (depth <= 0.0)\n" +
            "    {\n" +
            "        float raSky = max(dot(inscatter, vec3(0.2126, 0.7152, 0.0722)), 1e-20);\n" +
            $"        float raVeil = 1.0 - smoothstep({Math.Log(fullBelow).ToString("0.0#####", inv)}, {Math.Log(goneAbove).ToString("0.0#####", inv)}, log(raSky));\n" +
            "        float raSunDistance = length(global.lighting.sunPosition.xyz);\n" +
            "        float raSunRadius = asin(clamp(global.lighting.sunPosition.w / max(raSunDistance, 1.0), 0.0, 1.0));\n" +
            "        float raFromSun = acos(clamp(dot(worldViewDir, global.lighting.sunPosition.xyz / max(raSunDistance, 1.0)), -1.0, 1.0));\n" +
            "        raVeil = mix(1.0, raVeil, smoothstep(2.0 * raSunRadius, 4.0 * raSunRadius, raFromSun));\n" +
            "        transmittance *= raVeil;\n" +
            (Settings.DebugSkyLuminance
                ? "        // DEBUG (debug_sky_luminance): the background shows the sky's luminance by quarter decades: the quarter\n" +
                  "        // in hue (red .00, green .25, blue .50, white .75 of a decade), the decade in stripes (one per decade\n" +
                  "        // above 1e-6: 1e-2 has four dark stripes across each band)\n" +
                  "        {\n" +
                  "            float raLog = log(raSky) / log(10.0);\n" +
                  "            int raQuarter = int(floor(fract(raLog) * 4.0));\n" +
                  "            const vec3 raHues[4] = vec3[4](vec3(1.0, 0.0, 0.0), vec3(0.0, 1.0, 0.0), vec3(0.0, 0.0, 1.0), vec3(1.0, 1.0, 1.0));\n" +
                  "            float raDecade = floor(raLog) + 6.0;\n" +
                  "            float raStripe = step(0.5, fract(float(gl_GlobalInvocationID.x) / 40.0 * max(raDecade, 1.0)));\n" +
                  "            inscatter = raHues[raQuarter] * mix(0.3, 2.0, raStripe);\n" +
                  "            transmittance = vec3(0.0);\n" +
                  "        }\n"
                : "") +
            "    }\n" +
            "    inscatter += aurora;\n";
    }

    public static Site[] StarsHiddenBySky(double fullBelow, double goneAbove) => new Site[]
    {
        new("Atmosphere/Atmosphere.comp", StarVeilAnchor, StarVeil(fullBelow, goneAbove)),
    };

    // ---------------- Rings/RingShading.glsl: rings lit by a Sun no lower than some way over their plane (this fork's) ----------------
    // The rings shade themselves along the light's path through them, their column over |N.L|: right for Saturn,
    // tilted 27 degrees. A body without tilt has them edge-on to the Sun for good (every KSP planet: Sarnus's Sun is
    // never more than 2 degrees off its ring plane) and they come out nearly black. Their own shading is worked out
    // for a Sun at least `minSunDeg` over the plane, in the 2D ring and in the volumetric one alike; the planet's
    // shadow on them and theirs on the planet stay where the real Sun puts them.
    private const string RingLightStock2D = "float cosLightRayVertical = max(abs(dot(ringNormal, lightDirection)), 1e-5);";
    private const string RingLightStockVolume = "return densityIntegral * currentVerticalDensity * uboRingData.invAbsNdotL;";

    public static Site[] RingLight(double minSunDeg)
    {
        string floor = FormattableString.Invariant($"{Math.Sin(Math.Clamp(minSunDeg, 0.1, 89.0) * Math.PI / 180.0):0.#####}");
        return new Site[]
        {
            new("Rings/RingShading.glsl", RingLightStock2D,
                "float cosLightRayVertical = max(abs(dot(ringNormal, lightDirection)), " + floor + "); // PATCHED (RealAtmospheres: ring light)"),
            new("Rings/RingShading.glsl", RingLightStockVolume,
                "return densityIntegral * currentVerticalDensity * min(uboRingData.invAbsNdotL, 1.0 / " + floor + "); // PATCHED (RealAtmospheres: ring light)"),
        };
    }

    // ---------------- gas density from tables (data-driven; upstream's mechanism) ----------------
    // The helper goes into AtmosphereData.glsl before its include guard closes; the six density sites in four files
    // call it. All of them, or none (a sky whose LUTs and per-pixel march disagreed would show seams).

    public const string AtmosphereDataEndif = "#endif // ATMOSPHERE_DATA_GLSL_INCLUDED";
    private const string DensAStock = "exp(-seaLevelAltitude / vec2(atmosphereData.rayleighCoefficientsAndScaleHeight.w, atmosphereData.mieCoefficientsAndScaleHeight.w))";
    private const string DensAPatch = "RaDensityFalloff(seaLevelAltitude, atmosphereData.rayleighCoefficientsAndScaleHeight.w, atmosphereData.mieCoefficientsAndScaleHeight.w, atmosphereData.bottomRadius)";
    private const string DensBStock = "exp(-seaLevelAltitude / vec2(rayleighScaleHeight, mieScaleHeight))";
    private const string DensBPatch = "RaDensityFalloff(seaLevelAltitude, rayleighScaleHeight, mieScaleHeight, atmosphereData.bottomRadius)";

    public static Site[] DensityTables(string glsl) => new Site[]
    {
        new("Atmosphere/AtmosphereData.glsl", AtmosphereDataEndif, glsl.TrimEnd('\n', '\r') + "\n\n" + AtmosphereDataEndif),
        new("Atmosphere/AtmosphereFunctions.glsl", DensAStock, DensAPatch, 2),
        new("Atmosphere/AerialPerspectiveLut.comp", DensAStock, DensAPatch),
        new("Atmosphere/Atmosphere.comp", DensBStock, DensBPatch),
        new("Atmosphere/Godrays.glsl", DensBStock, DensBPatch, 2),
    };
}
