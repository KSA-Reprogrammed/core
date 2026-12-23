using System.Reflection;
using Campaign.Core.Physics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Physics;

/// <summary>
/// Resized copies of star systems, such as KSRSS over Sol. A copy is registered as a system of its own that lists the
/// original's bodies, so it costs no textures or meshes. Just before the game builds a copy, its bodies' templates are
/// resized in place; just before it builds any system, the last resize is undone. Every change is logged with the
/// object it replaced, so undoing puts back exactly what the content loaded and swapping systems never drifts.
/// </summary>
internal static class SystemScaler
{
    private static readonly FieldInfo AllSystemsField = Field(typeof(ModLibrary), "AllSystems");
    private static readonly FieldInfo CloudBottomField = Field(typeof(CloudLayerReference), "_bottomAltitude");
    private static readonly FieldInfo CloudTopField = Field(typeof(CloudLayerReference), "_topAltitude");
    private static readonly MethodInfo DecalBuildFrame = AccessTools.Method(typeof(DecalModifierReference), "BuildFrame")
        ?? throw new MissingMethodException(typeof(DecalModifierReference).FullName, "BuildFrame");

    private const string LaunchSite = "KSC", LaunchSiteDecal = "LaunchSite_KSC";

    /// <summary>How to undo each change of the current resize, newest last.</summary>
    private static readonly Stack<Action> Undo = new();
    private static readonly List<AstronomicalTemplate> Resized = [];

    internal static void Install(Harmony harmony)
    {
        // The world picker reads the systems during preload; a full load clears and reloads them before reselecting.
        harmony.Patch(AccessTools.Method(typeof(ModLibrary), nameof(ModLibrary.PreloadAssetBundles)),
            postfix: new HarmonyMethod(typeof(SystemScaler), nameof(RegisterCopies)));
        harmony.Patch(AccessTools.Method(typeof(SystemLibrary), "Reselect"),
            prefix: new HarmonyMethod(typeof(SystemScaler), nameof(RegisterCopies)));
        harmony.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.CreateSystem)),
            prefix: new HarmonyMethod(typeof(SystemScaler), nameof(BeforeCreateSystem)));
        // Resized copies share the base system's body ids, so KSA's body-containment check treats them as interchangeable;
        // force a swap whenever the running and saved systems belong to different physics profiles.
        harmony.Patch(AccessTools.Method(typeof(SaveSystemSwap), nameof(SaveSystemSwap.PlanLoad),
                [typeof(string), typeof(SystemTemplate), typeof(SystemTemplate)]),
            postfix: new HarmonyMethod(typeof(SystemScaler), nameof(AfterPlanLoad)));
    }

    private static void AfterPlanLoad(SystemTemplate? running, SystemTemplate? saved, ref SaveLoadPlan __result)
    {
        if (__result != SaveLoadPlan.LoadIntoRunning || running is null || saved is null) return;
        if (PhysicsRuntime.Catalog.For(running.Id) != PhysicsRuntime.Catalog.For(saved.Id))
            __result = SaveLoadPlan.Swap;
    }

    private static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

    private static void RegisterCopies()
    {
        var systems = (SerializedCollection<SystemTemplate>)AllSystemsField.GetValue(null)!;
        foreach (var (id, of, profile) in PhysicsRuntime.Catalog.Copies)
        {
            if (systems.Find(KeyHash.Make(id)) is not null || systems.Find(KeyHash.Make(of)) is not { } source) continue;
            var copy = new SystemTemplate
            {
                Id = id,
                Test = source.Test,
                DisplayName = new StringReference { Value = profile.Name },
                GalacticPlane = source.GalacticPlane,
                InterstellarGas = source.InterstellarGas,
                CosmicRays = source.CosmicRays,
                UnscaledTextures = source.UnscaledTextures,
                VesselTextures = source.VesselTextures,
                TerrainTextures = source.TerrainTextures,
                Bodies = [.. source.Bodies],
                // The original's craft are placed for its own orbits, not the copy's.
                Vehicles = [],
            };
            copy.OnDataLoad(source.Mod ?? Mod.Empty);
            systems.Register(copy);
        }
    }

    private static void BeforeCreateSystem(string id)
    {
        var world = PhysicsRuntime.Activate(id).World;
        var changed = new HashSet<AstronomicalTemplate>(Resized, ReferenceEqualityComparer.Instance);
        while (Undo.TryPop(out var undo)) undo();
        Resized.Clear();
        KspAtmospheres.Unstretch();

        if (!world.IsIdentity && SystemLibrary.Find(id) is { } system)
        {
            Resize(system, world);
            changed.UnionWith(Resized);
        }
        // The air of every body whose size changed either way is worked out again from its template.
        foreach (var body in changed)
        {
            if (body is not CelestialTemplate airy || AtmosphereLibrary.TryGet(body.Hash) is null) continue;
            try { AtmosphereLibrary.Rebuild(airy); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
            {
                KspAtmospheres.Unstretch(body.Id);
                Log.Error($"physics: {body.Id} keeps its last atmosphere ({e.Message}).");
            }
        }
    }

    /// <summary>Parents before their moons, so a moon is placed against its parent's new size and sky.</summary>
    private static void Resize(SystemTemplate system, WorldScale world)
    {
        var home = system.Bodies.FirstOrDefault(entry => entry.HomeBody)?.Value;
        var skyTops = new Dictionary<AstronomicalTemplate, double>(ReferenceEqualityComparer.Instance);
        foreach (var body in system.BodyTemplates().Where(body => !body.LoadFailed).OrderBy(Depth))
        {
            Resized.Add(body);
            if (body is StellarBodyTemplate star) ResizeStar(star, world);
            else if (body is CelestialTemplate celestial)
                skyTops[celestial] = ResizeBody(celestial, world, skyTops, celestial == home ? world.HomeAtmosphereTop : null);
        }
    }

    private static int Depth(AstronomicalTemplate body) => body.ParentBody?.Value is { } parent ? Depth(parent) + 1 : 0;

    private static void ResizeStar(StellarBodyTemplate star, WorldScale world)
    {
        Scale(star.MeanRadius, world.RadiusScale, v => star.MeanRadius = v);
        Set(star.Mass, new MassReference(ScaleMath.ScaledMass(star.Mass, world.RadiusScale)), v => star.Mass = v);
        Set(star.Luminosity, DoubleReference.FromValue(ScaleMath.ScaledLuminosity(star.Luminosity, world.OrbitScale)), v => star.Luminosity = v);
        Scale(star.StarMaskRadius, world.RadiusScale, v => star.StarMaskRadius = v);
        Scale(star.SphereOfInfluence, world.OrbitScale, v => star.SphereOfInfluence = v);
    }

    /// <summary>Resizes a planet or moon and returns the altitude its air now ends at, 0 without air.</summary>
    private static double ResizeBody(CelestialTemplate body, WorldScale world, Dictionary<AstronomicalTemplate, double> skyTops, double? skyTop)
    {
        double radius = body.MeanRadius * world.RadiusScale;
        Set(body.MeanRadius, DistanceReference.FromMeters(radius), v => body.MeanRadius = v);
        Set(body.Mass, new MassReference(ScaleMath.ScaledMass(body.Mass, world.RadiusScale)), v => body.Mass = v);

        // Same surface gravity and same mass ratios: periods follow from the new distances and masses.
        var orbit = body.Orbit;
        double sma = orbit.SemiMajorAxis, orbitRatio = world.OrbitScale;
        if (sma > 0)
        {
            double resized = body.ParentBody?.Value is CelestialTemplate parent
                ? ScaleMath.ScaledMoonSemiMajorAxis(sma, world.OrbitScale, world.RadiusScale, parent.MeanRadius, skyTops.GetValueOrDefault(parent))
                : sma * world.OrbitScale;
            orbitRatio = resized / sma;
            Scale(orbit.SemiMajorAxis, orbitRatio, v => orbit.SemiMajorAxis = v);
            Scale(orbit.Periapsis, orbitRatio, v => orbit.Periapsis = v);
            double periapsisTime = ((UniverseTime)orbit.TimeAtPeriapsis).Seconds() * ScaleMath.OrbitalPeriodFactor(orbitRatio, world.RadiusScale);
            Set(orbit.TimeAtPeriapsis, new UniverseTimeReference(new UniverseTime(periapsisTime)), v => orbit.TimeAtPeriapsis = v);
        }
        if (orbit.CentralMass.IsValid())
            Set(orbit.CentralMass, new MassReference(ScaleMath.ScaledMass(orbit.CentralMass, world.RadiusScale)), v => orbit.CentralMass = v);
        Scale(body.SphereOfInfluence, orbitRatio, v => body.SphereOfInfluence = v);

        var rotation = body.Rotation;
        if (!rotation.IsTidallyLocked.Value)
            Set(rotation.SiderealPeriod, TimeSpanReference.FromSeconds(rotation.SiderealPeriod * world.DayLengthScale), v => rotation.SiderealPeriod = v);

        double relief = ResizeTerrain(body, world, radius);
        double top = KspAtmospheres.Stretch(body, world.AtmosphereScale, skyTop) ?? 0;
        if (body.AtmosphereReference?.Visual is { } visual) ResizeSky(visual, world.AtmosphereScale);
        if (body.CloudsReference is { } clouds) ResizeClouds(clouds, world, top);

        if (body.OceanReference is { } ocean)
        {
            Scale(ocean.Level, relief, v => ocean.Level = v);
            Scale(ocean.TransparencyDepth, Math.Max(relief, 0.25), v => ocean.TransparencyDepth = v);
        }
        if (body.RingsReference is { } rings)
        {
            Scale(rings.InnerRadius, world.RadiusScale, v => rings.InnerRadius = v);
            Scale(rings.OuterRadius, world.RadiusScale, v => rings.OuterRadius = v);
        }
        if (body.MagnetosphereReference is { } field)
        {
            Refresh(() => field.OnDataLoad(Mod.Empty));
            var offset = field.Offset;
            Scale(offset.X, world.RadiusScale, v => offset.X = v);
            Scale(offset.Y, world.RadiusScale, v => offset.Y = v);
            Scale(offset.Z, world.RadiusScale, v => offset.Z = v);
            if (field.Aurora is { } aurora)
                Set(aurora.AltitudeScale, aurora.AltitudeScale * Math.Max(world.AtmosphereScale, 0.45), v => aurora.AltitudeScale = v);
            field.OnDataLoad(Mod.Empty);
        }
        if (body.AuroraReference is { } standaloneAurora)
            Set(standaloneAurora.AltitudeScale, standaloneAurora.AltitudeScale * Math.Max(world.AtmosphereScale, 0.45), v => standaloneAurora.AltitudeScale = v);
        foreach (var location in body.Locations)
            Scale(location.Radius, world.RadiusScale, v => location.Radius = v);
        return top;
    }

    /// <summary>Scales the relief, capped so a small body keeps its shape, and returns the share of it kept.</summary>
    private static double ResizeTerrain(CelestialTemplate body, WorldScale world, double radius)
    {
        double relief = world.TerrainHeightScale;
        if (body.HeightReference?.Value is { } height)
        {
            double min = height.Minimum, max = height.Maximum;
            var (newMin, newMax) = ScaleMath.ClampedTerrainBounds(min, max, world.TerrainHeightScale, radius);
            double peak = Math.Max(Math.Abs(min), Math.Abs(max));
            if (peak > 1) relief = Math.Max(Math.Abs(newMin), Math.Abs(newMax)) / peak;
            Set(height.Minimum, DistanceReference.FromMeters(newMin), v => height.Minimum = v);
            Set(height.Maximum, DistanceReference.FromMeters(newMax), v => height.Maximum = v);
        }
        if (body.TerrainReference?.ProceduralModifiers?.Modifiers is not { } modifiers) return relief;

        var site = body.Locations.FirstOrDefault(location => location.Key == LaunchSite);
        foreach (var modifier in modifiers)
        {
            var amplitude = modifier.Amplitude;
            Set(amplitude.Value, amplitude.Value * relief, v => amplitude.Value = v);
            if (modifier is not DecalModifierReference decal) continue;
            double km = decal.AltitudeOffset.InKilometers() * relief;
            Set(decal.AltitudeOffset, new DistanceReference(km, DistanceUnit.Kilometers), v => decal.AltitudeOffset = v);
            // The pad's flattened ground stays under the pad: its offset from the pad shrinks with the body.
            if (decal.Key != LaunchSiteDecal || site is null || decal.Poi is not { } poi) continue;
            Refresh(() => { poi.OnDataLoad(Mod.Empty); DecalBuildFrame.Invoke(decal, null); });
            var (lat, lon) = ScaleMath.ScaledDecalCenter(site.Latitude.ToDegrees(), site.Longitude.ToDegrees(),
                poi.Latitude.ToDegrees(), poi.Longitude.ToDegrees(), world.RadiusScale);
            Set(poi.Latitude, RadianReference.FromDegrees(lat), v => poi.Latitude = v);
            Set(poi.Longitude, RadianReference.FromDegrees(lon), v => poi.Longitude = v);
            poi.OnDataLoad(Mod.Empty);
            DecalBuildFrame.Invoke(decal, null);
        }
        return relief;
    }

    /// <summary>The drawn sky, squeezed like the air: thinner layers, each as opaque over its new depth.</summary>
    private static void ResizeSky(VisualAtmosphereReference sky, double scale)
    {
        Refresh(sky.CalculateBoundaryHeight);
        var (rayleigh, mie, ozone) = (sky.RayleighScattering, sky.MieScattering, sky.Ozone);
        ScaleCoefficients(rayleigh.Coefficients, 1 / scale);
        Scale(rayleigh.ScaleHeight, scale, v => rayleigh.ScaleHeight = v);
        ScaleCoefficients(mie.Coefficients, 1 / scale);
        Scale(mie.ScaleHeight, scale, v => mie.ScaleHeight = v);
        Scale(sky.StartHeight, scale, v => sky.StartHeight = v);
        Scale(ozone.Altitude, scale, v => ozone.Altitude = v);
        Scale(ozone.Extent, scale, v => ozone.Extent = v);
        sky.CalculateBoundaryHeight();
    }

    private static void ScaleCoefficients(ScatteringCoefficientsReference coefficients, double factor)
    {
        Refresh(() => coefficients.OnDataLoad(Mod.Empty));
        Set(coefficients.R, coefficients.R * factor, v => coefficients.R = v);
        Set(coefficients.G, coefficients.G * factor, v => coefficients.G = v);
        Set(coefficients.B, coefficients.B * factor, v => coefficients.B = v);
        coefficients.OnDataLoad(Mod.Empty);
    }

    private static void ResizeClouds(CloudsReference clouds, WorldScale world, double top)
    {
        double near = Math.Max(world.RadiusScale, 0.05);
        Put(clouds.OrbitTransitionStartAltitude, Math.Max(clouds.OrbitTransitionStartAltitude * near, top * 0.6), v => clouds.OrbitTransitionStartAltitude = v);
        Put(clouds.OrbitTransitionEndAltitude, Math.Max(clouds.OrbitTransitionEndAltitude * near, top * 1.4), v => clouds.OrbitTransitionEndAltitude = v);
        Put(clouds.MaxShadowsAltitude, Math.Max(clouds.MaxShadowsAltitude * near, top * 2), v => clouds.MaxShadowsAltitude = v);
        Scale(clouds.VolumetricsFlickerReductionDistance, near, v => clouds.VolumetricsFlickerReductionDistance = v);

        foreach (var layer in clouds.Layers)
        {
            var types = layer.VolumetricCloud.CloudTypes;
            if (types.Count == 0) continue;
            double bottom = double.PositiveInfinity, ceiling = double.NegativeInfinity;
            foreach (var type in types)
            {
                double start = type.StartAltitude * world.AtmosphereScale, depth = type.Height * world.AtmosphereScale;
                Put(type.StartAltitude, start, v => type.StartAltitude = v);
                Put(type.Height, depth, v => type.Height = v);
                Scale(type.NoiseScale, Math.Max(world.RadiusScale, 0.2), v => type.NoiseScale = v);
                (bottom, ceiling) = (Math.Min(bottom, start), Math.Max(ceiling, start + depth));
            }
            Put(layer.BottomAltitude, bottom, v => CloudBottomField.SetValue(layer, v));
            Put(layer.TopAltitude, ceiling, v => CloudTopField.SetValue(layer, v));
        }
    }

    private static void Set<T>(T old, T value, Action<T> assign)
    {
        Undo.Push(() => assign(old));
        assign(value);
    }

    private static void Put(DistanceReference old, double meters, Action<DistanceReference> assign) =>
        Set(old, DistanceReference.FromMeters(meters), assign);

    private static void Scale(DistanceReference old, double factor, Action<DistanceReference> assign) =>
        Put(old, old * factor, assign);

    /// <summary>Work that derives state from values about to change: done again once they are put back.</summary>
    private static void Refresh(Action refresh) => Undo.Push(refresh);
}
