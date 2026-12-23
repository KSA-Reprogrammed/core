using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Colonies;

/// <summary>
/// Levels the ground of a body under a footprint while the game runs, with the game's own means: a Decal terrain
/// modifier (what the game puts under its launch pads) moved to the spot. One modifier list drives the height the
/// simulation reads (<c>Celestial.GetTerrainHeightFromDirCcf</c>) and the mesh the GPU draws, so both follow.
/// The renderer sizes its modifier buffer once, so spare decals are declared before the body loads (<c>Reserve</c>).
/// </summary>
internal static class Terraform
{
    /// <summary>The body's decals (launch site pads, as data).</summary>
    internal static IEnumerable<DecalModifierReference> Decals(Celestial body) =>
        body.BodyTemplate.TerrainReference?.ProceduralModifiers.Modifiers.OfType<DecalModifierReference>() ?? [];

    /// <summary>
    /// Moves <paramref name="decal"/> to <paramref name="dirCcf"/> and levels the ground there at
    /// <paramref name="height"/> metres: flat within <paramref name="flat"/> metres of the centre, easing into the
    /// land around out to <paramref name="radius"/>. Main thread only.
    /// </summary>
    internal static void Level(Celestial body, DecalModifierReference decal, double3 dirCcf, double height, double flat, double radius, bool upload = true)
    {
        var site = decal.Location;
        site.Latitude.Radians = Math.Asin(Math.Clamp(dirCcf.Z, -1, 1));
        site.Latitude.Degrees = site.Latitude.Radians * 180 / Math.PI;
        site.Longitude.Radians = Math.Atan2(dirCcf.Y, dirCcf.X);
        site.Longitude.Degrees = site.Longitude.Radians * 180 / Math.PI;
        AccessTools.PropertySetter(typeof(LocationReference), nameof(LocationReference.ForwardCcf)).Invoke(site, [dirCcf]);
        // The game's decal figures are metres, whatever their names say (its pads: Radius 275, AltitudeOffset Km 75).
        decal.Radius.Value = radius;
        decal.AltitudeOffset.Km = height;
        decal.SmoothFactor.Value = 1 - flat / radius;
        decal.Amplitude.Value = 0;
        decal.Additive.Value = false;
        decal.BiomeMask = uint.MaxValue;
        // Without a picture the game's own reading of the ground skips the decal.
        if (decal.HeightMapTexture is null && ModLibrary.TryGet<TextureReference>("Circle", out var circle)) decal.HeightMapTexture = circle;
        AccessTools.Method(typeof(DecalModifierReference), "BuildFrame").Invoke(decal, null);
        if (upload) Program.GetPlanetRenderer().ApplyModifierChanges(body);
    }

    /// <summary>
    /// Levels a rectangle (a runway, a building's footprint) with one of our spare decals: a plane touching the
    /// body's curve at <paramref name="dirCcf"/>, <paramref name="halfLength"/> metres each way along
    /// <paramref name="alongCcf"/> and <paramref name="halfWidth"/> across, easing into the land over
    /// <paramref name="margin"/> more, with rounded corners. Needs the game's decal shader as changed by
    /// <see cref="Reserve"/> (<see cref="RectanglesReady"/>). False when the body has no spare left.
    /// </summary>
    internal static bool Rectangle(Celestial body, double3 dirCcf, double3 alongCcf, double height, double halfLength, double halfWidth, double margin)
    {
        if (!RectanglesReady || Spare(body) is not { } decal) return false;
        Level(body, decal, dirCcf, height, 1, Math.Max(halfLength, halfWidth) + margin, upload: false);
        decal.NoCurvature.Value = true;
        // The decal's own frame: its X along, its Y across (the game turns it by a compass angle only).
        double3 across = double3.Cross(dirCcf, alongCcf);
        var turn = Quaternion(alongCcf, across, dirCcf);
        var fields = Traverse.Create(decal);
        fields.Field("_rotationQuat").SetValue(turn);
        fields.Field("_rotationQuatPacked").SetValue(new float4((float)turn.X, (float)turn.Y, (float)turn.Z, (float)turn.W));
        rectangles = new Dictionary<DecalModifierReference, (double, double, double)>(rectangles) { [decal] = (halfLength, halfWidth, margin) };
        Program.GetPlanetRenderer().ApplyModifierChanges(body);
        Clear(body, dirCcf, alongCcf, halfLength, halfWidth + 10);
        return true;
    }

    private static System.Collections.Immutable.ImmutableArray<Campaign.Core.Colonies.GradedArea> shown = [];

    /// <summary>
    /// Keeps the ground as the campaign has it levelled (a new game, a load, a piece levelled): called at every
    /// safe point, it does something only when the campaign's list is another one. Nothing without spare decals.
    /// </summary>
    internal static void Follow(Campaign.Core.CampaignState? state)
    {
        var ground = state?.Ground ?? [];
        if (spares == 0 || Universe.CurrentSystem is not { } system || (ground.IsDefaultOrEmpty && shown.IsDefaultOrEmpty) || ground == shown) return;
        var bodies = shown.Concat(ground).Select(a => a.Body).Distinct().Select(id => system.Get(id) as Celestial).Where(b => b is not null).ToList();
        // From nothing each time: our decals back to doing nothing, then one a piece of ground.
        rectangles = [];
        foreach (var body in bodies)
            foreach (var decal in Decals(body!).Where(d => d.Key.StartsWith(SpareKey))) decal.Additive.Value = true;
        foreach (var area in ground)
        {
            if (system.Get(area.Body) is not Celestial body) continue;
            double lat = area.Latitude * Math.PI / 180, lon = area.Longitude * Math.PI / 180, heading = area.Heading * Math.PI / 180;
            var dir = new double3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
            double3 east = double3.Cross(double3.UnitZ, dir).Normalized(), north = double3.Cross(dir, east);
            if (!Rectangle(body, dir, north * Math.Cos(heading) + east * Math.Sin(heading), area.Height, area.HalfLength, area.HalfWidth, area.Margin))
                Log.Error($"terraform: ground on {area.Body} stays as it is, the body has no spare decal left or rectangles are off.");
        }
        foreach (var body in bodies) Program.GetPlanetRenderer().ApplyModifierChanges(body!);
        Flush();
        shown = ground;
    }

    /// <summary>The rotation that takes these three axes, square to each other, to X, Y and Z.</summary>
    private static doubleQuat Quaternion(double3 x, double3 y, double3 z)
    {
        // Rows of the matrix are the axes; Shepperd's way, by the largest of the four.
        double m00 = x.X, m01 = x.Y, m02 = x.Z, m10 = y.X, m11 = y.Y, m12 = y.Z, m20 = z.X, m21 = z.Y, m22 = z.Z, trace = m00 + m11 + m22;
        double qw, qx, qy, qz;
        if (trace > 0) { double k = Math.Sqrt(trace + 1) * 2; qw = k / 4; qx = (m21 - m12) / k; qy = (m02 - m20) / k; qz = (m10 - m01) / k; }
        else if (m00 > m11 && m00 > m22) { double k = Math.Sqrt(1 + m00 - m11 - m22) * 2; qw = (m21 - m12) / k; qx = k / 4; qy = (m01 + m10) / k; qz = (m02 + m20) / k; }
        else if (m11 > m22) { double k = Math.Sqrt(1 + m11 - m00 - m22) * 2; qw = (m02 - m20) / k; qx = (m01 + m10) / k; qy = k / 4; qz = (m12 + m21) / k; }
        else { double k = Math.Sqrt(1 + m22 - m00 - m11) * 2; qw = (m10 - m01) / k; qx = (m02 + m20) / k; qy = (m12 + m21) / k; qz = k / 4; }
        return new doubleQuat(qx, qy, qz, qw);
    }

    /// <summary>A vector turned by a rotation, as the game's decal shader turns one.</summary>
    internal static double3 Turn(doubleQuat q, double3 v)
    {
        var axis = new double3(q.X, q.Y, q.Z);
        double3 t = 2 * double3.Cross(axis, v);
        return v + q.W * t + double3.Cross(axis, t);
    }

    // Read by the game's worker threads: replaced whole, never changed in place.
    private static Dictionary<DecalModifierReference, (double HalfLength, double HalfWidth, double Margin)> rectangles = [];

    /// <summary>Whether the game compiled its decal shader with our rectangle in it.</summary>
    internal static bool RectanglesReady { get; private set; }

    /// <summary>A rectangle's figures to the GPU, in the decal's three unused places.</summary>
    private static void RenderData(DecalModifierReference __instance, ref ProceduralModifiersRenderData.ModifierRenderParams __result)
    {
        if (!rectangles.TryGetValue(__instance, out var r)) return;
        __result.FloatParam11 = (float)r.HalfLength;
        __result.FloatParam12 = (float)r.HalfWidth;
        __result.FloatParam13 = (float)r.Margin;
    }

    /// <summary>A rectangle as the simulation reads the ground: the same sum as the shader's (<see cref="ShaderRectangle"/>).</summary>
    private static bool Height(DecalModifierReference __instance, ref ProceduralModifiersRenderData.ModifierInputData modData, ref float heightKm)
    {
        if (!rectangles.TryGetValue(__instance, out var r)) return true;
        double3 centre = __instance.Location.ForwardCcf, dir = modData.Direction;
        if (double3.Dot(centre, dir) < 0) return false;
        double radius = modData.CelestialRadiusKm, reach = __instance.Radius.Value;
        double3 local = Turn(Traverse.Create(__instance).Field("_rotationQuat").GetValue<doubleQuat>(), (dir - centre) * radius);
        if (Math.Abs(local.X) > reach || Math.Abs(local.Y) > reach) return false;
        double outX = Math.Max(Math.Abs(local.X) - r.HalfLength, 0), outY = Math.Max(Math.Abs(local.Y) - r.HalfWidth, 0);
        double t = Math.Clamp(Math.Sqrt(outX * outX + outY * outY) / r.Margin, 0, 1), feather = 1 - t * t * (3 - 2 * t);
        double flatSq = local.X * local.X + local.Y * local.Y, drop = flatSq / (radius + Math.Sqrt(Math.Max(radius * radius - flatSq, 0)));
        double target = radius * (__instance.AltitudeOffset.Km + drop) / (radius - drop);
        heightKm = (float)(heightKm + (target - heightKm) * feather);
        return false;
    }

    private const string ShaderLine = "    float feather = 1.0f - smoothstep(1.0f - mod.modSmoothFactor, 1.0f, dist);";
    private const string ShaderRectangle = "\n    if (mod.floatParam11 > 0.0f) { vec2 outside = max(abs(local.xy) - vec2(mod.floatParam11, mod.floatParam12), vec2(0.0f)); feather = 1.0f - smoothstep(0.0f, 1.0f, length(outside) / mod.floatParam13); }";

    /// <summary>
    /// Before the planet renderer compiles its modifier shaders: a copy of the game's shader folder in the player's
    /// data, its decal given a rectangle (one line added, used only by decals that carry a rectangle's figures), and
    /// the game's "ProceduralModifiers" shader pointed at the copy. Nothing of the game is changed or shipped.
    /// </summary>
    private static void SwapShader()
    {
        if (RectanglesReady) return;
        try
        {
            var shader = ModLibrary.Get<ShaderReference>("ProceduralModifiers");
            string source = Path.GetFullPath(shader.ModPath), folder = Path.GetDirectoryName(source)!;
            string root = folder;
            while (Path.GetFileName(root) != "Shaders") root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("no Shaders folder over " + source);
            string copy = Path.Combine(Constants.DocumentsFolderPath, "cache", "ColonyShaders");
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(copy, Path.GetRelativePath(root, file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (!File.Exists(to) || File.GetLastWriteTimeUtc(to) < File.GetLastWriteTimeUtc(file)) File.Copy(file, to, true);
            }
            string decals = Path.Combine(copy, Path.GetRelativePath(root, folder), "Modifiers.glsl");
            string text = File.ReadAllText(Path.Combine(folder, "Modifiers.glsl"));
            if (!text.Contains(ShaderLine)) { Log.Error("terraform: rectangles are off, the game's decal shader is not as expected."); return; }
            File.WriteAllText(decals, text.Replace(ShaderLine, ShaderLine + ShaderRectangle));
            shader.LocalPath = Path.Combine(copy, Path.GetRelativePath(root, source));
            RectanglesReady = true;
        }
        catch (Exception e) { Log.Error("terraform: rectangles are off, " + e.Message); }
    }

    /// <summary>
    /// No rocks or trees on a rectangle of ground, <paramref name="halfLength"/> metres each way along
    /// <paramref name="alongCcf"/> and <paramref name="halfWidth"/> across: every cell of the game's ground clutter
    /// that it touches is emptied, for each kind of clutter the body grows, through the game's own mask of removed
    /// pieces (what a vehicle knocking a rock away writes; it is saved with the game). To the cell, so a little more
    /// than asked is cleared. Returns the cells emptied.
    /// </summary>
    internal static int Clear(Celestial body, double3 dirCcf, double3 alongCcf, double halfLength, double halfWidth)
    {
        var clutter = Program.GetPlanetRenderer()?.GroundClutterRenderer;
        if (clutter is null || !clutter.PlanetPlacementData.TryGetValue(body.Hash, out var kinds)) return 0;
        clutter.PlanetEcotypeRenderData.TryGetValue(body.Hash, out var drawn);
        clutter.PlanetPhysicalData.TryGetValue(body.Hash, out var solid);
        double3 across = double3.Cross(dirCcf, alongCcf), centre = dirCcf * body.MeanRadius;
        int emptied = 0;
        for (int kind = 0; kind < kinds.Length; kind++)
        {
            if (kinds[kind] is not { } placement) continue;
            var cells = new HashSet<CubeCellGrid.Cell>();
            for (double e = -halfLength; e <= halfLength; e += 5)
                for (double n = -halfWidth; n <= halfWidth; n += 5)
                    cells.Add(placement.GetOccupiedCell(centre + alongCcf * e + across * n));
            foreach (var cell in cells)
            {
                placement.ExcludeCell(cell, default);
                if (drawn?[kind] is { } render) render.QueueExclusionUpload(cell);
                if (solid?[kind] is { } physical) physical.QueueExclusionUpload(cell);
            }
            emptied += cells.Count;
        }
        return emptied;
    }

    private const string SpareKey = "ColonyGround_";
    private static int spares;

    /// <summary>
    /// Has every body with terrain modifiers load with <paramref name="count"/> decals of our own,
    /// doing nothing until <see cref="Level"/> takes one: the renderer sizes its modifier buffer when the system
    /// loads, so they must be there by then. They carry no texture of their own (a body has 16 texture places).
    /// </summary>
    internal static void Reserve(Harmony harmony, int count)
    {
        bool patched = spares > 0;
        spares = Math.Max(spares, count);
        if (patched) return;
        harmony.Patch(AccessTools.Method(typeof(TerrainReference), nameof(TerrainReference.OnDataLoad)),
            postfix: new HarmonyMethod(typeof(Terraform), nameof(AfterTerrainLoad)));
        harmony.Patch(AccessTools.GetDeclaredConstructors(typeof(PlanetRenderer)).Single(c => !c.IsStatic), prefix: new HarmonyMethod(typeof(Terraform), nameof(SwapShader)));
        harmony.Patch(AccessTools.Method(typeof(DecalModifierReference), nameof(DecalModifierReference.ToRenderData)), postfix: new HarmonyMethod(typeof(Terraform), nameof(RenderData)));
        harmony.Patch(AccessTools.Method(typeof(DecalModifierReference), nameof(DecalModifierReference.Evaluate)), prefix: new HarmonyMethod(typeof(Terraform), nameof(Height)));
    }

    private static void AfterTerrainLoad(TerrainReference __instance, Mod mod)
    {
        var modifiers = __instance.ProceduralModifiers.Modifiers;
        if (modifiers.Count == 0 || modifiers.Any(m => m.Key.StartsWith(SpareKey))) return;
        for (int i = 0; i < spares; i++)
        {
            // The game asks a decal for a picture; ours never show one (no amplitude), and get the game's "Circle" when used.
            var spare = new DecalModifierReference { Key = SpareKey + i, Poi = new PoiReference { Key = SpareKey + i }, HeightMap = new DataReference<TextureReference> { Ref = "Circle" } };
            spare.Poi.Latitude = new RadianReference(0);
            spare.Poi.Longitude = new RadianReference(0);
            spare.Radius.Value = 1;
            spare.AltitudeOffset = new DistanceReference(0, DistanceUnit.Kilometers);
            spare.Amplitude.Value = 0;
            spare.Additive.Value = true;
            spare.Order.Value = 10000 + i;
            spare.OnDataLoad(mod);
            spare.TextureReferences.Clear();
            spare.Requirements &= ~ProceduralModifiersRenderData.ModifierRequirements.Texture;
            modifiers.Add(spare);
        }
        __instance.ProcessModifiers();
    }

    /// <summary>A decal of ours on this body that levels nothing yet, if any is left.</summary>
    internal static DecalModifierReference? Spare(Celestial body) => Decals(body).FirstOrDefault(d => d.Key.StartsWith(SpareKey) && d.Additive.Value);

    /// <summary>Has the physics read the ground again: each vessel's cached heights and collision patch are dropped. Main thread, between steps.</summary>
    internal static void Flush()
    {
        foreach (var vehicle in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (Traverse.Create(vehicle).Field("_threadWorkerUpdateState").GetValue() is not VehicleUpdateState state) continue;
            state.Bubble?.TerrainGrid.Invalidate();
            TerrainPatch.Reset(state.TerrainPatchState);
        }
    }
}
