using System.Diagnostics;
using Brutal.Numerics;
using Campaign.Core.Observation;
using Campaign.Core.Resources;
using KSA;

namespace Campaign.Ksa.Observation;

/// <summary>What a map shows. Each needs its kind known (lo-res in one-degree blocks, hi-res in full).</summary>
internal enum MapLayer { Altimetry, Slope, Biome, Visual, Resources }

/// <summary>
/// One body's surface as a picture grid (equirectangular, north up, 180 degrees west at the left): terrain heights
/// sampled once from the game a little each frame, biomes from the campaign's biome maps. Any layer is then drawn
/// from these and the knowledge, off the main thread. Unknown ground is left transparent.
/// </summary>
internal sealed class SurfaceMap
{
    internal const int Width = 1024, Height = 512;
    private const int Pixels = Width * Height;

    internal readonly string Body;
    internal readonly double Radius;
    private readonly Celestial celestial;
    private readonly bool ocean;
    private readonly float[] heights = new float[Pixels];
    private readonly byte[] biome = new byte[Pixels];
    private readonly List<string> biomeNames = [];
    private int sampled;
    private float low = float.MaxValue, high = float.MinValue;

    internal SurfaceMap(Celestial body)
    {
        celestial = body;
        Body = body.Id;
        Radius = body.MeanRadius;
        try { ocean = body.BodyTemplate.OceanReference is not null; } catch { ocean = false; }
    }

    internal float Progress => sampled / (float)Pixels;
    internal bool Ready => sampled == Pixels;
    internal IReadOnlyList<string> Biomes => biomeNames;
    /// <summary>Lowest and highest terrain sampled so far, metres; none before the first.</summary>
    internal (float Low, float High)? Heights => sampled > 0 ? (low, high) : null;

    /// <summary>Samples terrain for about this long (main thread: the game's terrain is asked there).</summary>
    internal void Sample(double milliseconds)
    {
        if (Ready) return;
        var clock = Stopwatch.StartNew();
        var content = CampaignRuntime.Content;
        bool terrain = celestial.HasTerrainHeightmap;
        while (sampled < Pixels && (sampled & 255) != 0 || sampled < Pixels && clock.Elapsed.TotalMilliseconds < milliseconds)
        {
            int x = sampled % Width, y = sampled / Width;
            (double lat, double lon) = LatLon(x, y);
            float h = terrain ? (float)celestial.GetTerrainHeightFromDirCcf(Dir(lat, lon), accurate: false) : 0;
            heights[sampled] = h;
            low = MathF.Min(low, h);
            high = MathF.Max(high, h);
            string name = content.BiomeAt(Body, lat, lon);
            int index = biomeNames.IndexOf(name);
            if (index < 0 && biomeNames.Count < 255) { biomeNames.Add(name); index = biomeNames.Count - 1; }
            biome[sampled] = (byte)Math.Max(0, index);
            sampled++;
        }
    }

    internal static (double Lat, double Lon) LatLon(int x, int y) => (90 - (y + 0.5) * 180 / Height, -180 + (x + 0.5) * 360 / Width);
    internal static double3 Dir(double lat, double lon)
    {
        double phi = lat * Math.PI / 180, lambda = lon * Math.PI / 180;
        return new(Math.Cos(phi) * Math.Cos(lambda), Math.Cos(phi) * Math.Sin(lambda), Math.Sin(phi));
    }

    private static int Index(double lat, double lon) =>
        Math.Clamp((int)((90 - lat) * Height / 180), 0, Height - 1) * Width + Math.Clamp((int)((Knowledge.Wrap(lon) + 180) * Width / 360), 0, Width - 1);

    /// <summary>The picture pixel at the middle of the knowledge cell holding this one: what a one-degree map shows.</summary>
    private static int Block(int x, int y)
    {
        (double lat, double lon) = LatLon(x, y);
        return Index(Math.Floor(lat) + 0.5, Math.Floor(lon) + 0.5);
    }

    private bool Has(int i) => i < sampled;

    // ---------------------------------------------------------------- readouts at a point (main thread)

    internal float? HeightAt(double lat, double lon) => Has(Index(lat, lon)) ? heights[Index(lat, lon)] : null;
    internal string? BiomeAt(double lat, double lon) => Has(Index(lat, lon)) && biomeNames.Count > 0 ? biomeNames[biome[Index(lat, lon)]] : null;

    /// <summary>Steepest slope at a point, degrees, from the heights around it.</summary>
    internal float? SlopeAt(double lat, double lon)
    {
        int i = Index(lat, lon);
        int x = i % Width, y = i / Width;
        return Has(Math.Min(Pixels - 1, (y + 1) * Width + x)) ? Slope(x, y) : null;
    }

    private float Slope(int x, int y)
    {
        int xl = (x + Width - 1) % Width, xr = (x + 1) % Width, yu = Math.Max(0, y - 1), yd = Math.Min(Height - 1, y + 1);
        double lat = LatLon(x, y).Lat * Math.PI / 180;
        double dx = Radius * Math.Max(0.02, Math.Cos(lat)) * 2 * Math.PI / Width * 2, dy = Radius * Math.PI / Height * Math.Max(1, yd - yu);
        double gx = (heights[y * Width + xr] - heights[y * Width + xl]) / dx, gy = (heights[yd * Width + x] - heights[yu * Width + x]) / dy;
        return (float)(Math.Atan(Math.Sqrt(gx * gx + gy * gy)) * 180 / Math.PI);
    }

    // ---------------------------------------------------------------- pictures (any thread)

    /// <summary>
    /// The layer as RGBA rows, top first. <paramref name="cells"/> is the body's knowledge (<see cref="Knowledge.CellsOf"/>);
    /// <paramref name="analysed"/> tells, per biome, whether a surface scan lifted the resource estimate there.
    /// </summary>
    /// <param name="biomes">The biomes met so far, copied on the main thread: sampling goes on adding to the list.</param>
    internal byte[] Render(MapLayer layer, ushort[] cells, string[] biomes, string? resource, ResourceMap? resources, Func<string, bool> analysed)
    {
        var rgba = new byte[Pixels * 4];
        if (cells.Length == 0) return rgba;
        int done = sampled;
        float span = MathF.Max(1, high - low);
        double richest = 0;
        if (layer == MapLayer.Resources && resource is not null && resources is not null)
            for (int i = 0; i < done; i += 97)
            {
                (double lat, double lon) = LatLon(i % Width, i / Width);
                richest = Math.Max(richest, resources.Abundance(Body, resource, lat, lon));
            }
        // Sampling may name one more biome meanwhile: its few pixels are drawn as not yet analysed until the next picture.
        var biomeLocked = new bool[256];
        for (int i = 0; i < biomeLocked.Length; i++) biomeLocked[i] = i >= biomes.Length || !analysed(biomes[i]);

        for (int y = 0; y < Height; y++)
        {
            double lat = LatLon(0, y).Lat;
            int row = Knowledge.Row(lat) * Knowledge.Width;
            for (int x = 0; x < Width; x++)
            {
                int i = y * Width + x;
                if (i >= done) continue;
                var known = (DataKind)cells[row + x * Knowledge.Width / Width];
                uint colour = 0;
                switch (layer)
                {
                    case MapLayer.Altimetry:
                        if (known.HasFlag(DataKind.AltimetryHi)) colour = Altitude(heights[i], span);
                        else if (known.HasFlag(DataKind.AltimetryLo)) colour = Altitude(heights[Math.Min(Block(x, y), done - 1)], span);
                        break;
                    case MapLayer.Slope:
                        if (known.HasFlag(DataKind.AltimetryHi) && i + Width < done) colour = SlopeColour(Slope(x, y));
                        break;
                    case MapLayer.Biome:
                        if (known.HasFlag(DataKind.Biome)) colour = BiomeColour(biome[i], Edge(x, y, i, done));
                        break;
                    case MapLayer.Visual:
                        if (known.HasFlag(DataKind.VisualHi)) colour = Relief(x, y, i, done, span);
                        else if (known.HasFlag(DataKind.VisualLo)) { int b = Math.Min(Block(x, y), done - 1); colour = Relief(b % Width, b / Width, b, done, span); }
                        break;
                    case MapLayer.Resources:
                        // As SCANsat: the finds laid over the known ground, in grey.
                        uint ground = known.HasFlag(DataKind.AltimetryLo) ? Grey(Altitude(heights[Math.Min(Block(x, y), done - 1)], span)) : 0;
                        uint find = 0;
                        if (resource is not null && resources is not null && richest > 0)
                        {
                            (double plat, double plon) = LatLon(x, y);
                            if (known.HasFlag(DataKind.ResourceHi))
                                find = Abundance(resources.Abundance(Body, resource, plat, plon, estimate: biomeLocked[biome[i]]) / richest);
                            else if (known.HasFlag(DataKind.ResourceLo))
                                find = Band(resources.Abundance(Body, resource, Math.Floor(plat) + 0.5, Math.Floor(plon) + 0.5, estimate: true) / richest);
                        }
                        colour = ground == 0 ? find : Mix(ground, find | 0xFF000000, (find >> 24) / 255f);
                        break;
                }
                rgba[i * 4] = (byte)(colour >> 16);
                rgba[i * 4 + 1] = (byte)(colour >> 8);
                rgba[i * 4 + 2] = (byte)colour;
                rgba[i * 4 + 3] = (byte)(colour >> 24);
            }
        }
        return rgba;
    }

    // Colours as 0xAARRGGBB.
    private uint Altitude(float h, float span)
    {
        if (ocean && h < 0)
            return Mix(0xFF1B3A5C, 0xFF3F86B5, Math.Clamp(1 + h / MathF.Max(500, -low), 0, 1));
        float t = Math.Clamp((h - MathF.Max(ocean ? 0 : low, low)) / MathF.Max(1, high - MathF.Max(ocean ? 0 : low, low)), 0, 1);
        return Ramp(t, LandStops);
    }

    private static readonly (float At, uint Colour)[] LandStops =
        [(0f, 0xFF4F7A36), (0.18f, 0xFF8AA04A), (0.38f, 0xFFC9B46E), (0.6f, 0xFF9C6B45), (0.82f, 0xFF6E5245), (1f, 0xFFF0ECE4)];
    // SCANsat's slope colours (its settings): low slopes olive to yellow, steep ones yellow to red.
    private static readonly (float At, uint Colour)[] SlopeStops =
        [(0f, 0xFF9AAE07), (0.15f, 0xFFFDFF52), (0.5f, 0xFFFDB234), (1f, 0xFFFD411E)];

    internal static uint LandColour(float t) => Ramp(t, LandStops);
    internal static uint AbundanceColour(double t) => Abundance(t);
    internal static uint SlopeColour(float degrees) => Ramp(Math.Clamp(degrees / 35, 0, 1), SlopeStops);

    private bool Edge(int x, int y, int i, int done)
    {
        int right = y * Width + (x + 1) % Width, down = Math.Min(Height - 1, y + 1) * Width + x;
        return right < done && biome[right] != biome[i] || down < done && biome[down] != biome[i];
    }

    private static uint BiomeColour(int index, bool edge)
    {
        // Spread round the colour wheel by the golden angle; muted like a printed atlas.
        float hue = (index * 137.508f + 25) % 360;
        uint c = Hsv(hue, 0.42f, 0.78f);
        return edge ? Mix(c, 0xFF1A1A14, 0.55f) : c;
    }

    /// <summary>A photograph's stand-in: the land's tint lit from the north-west.</summary>
    private uint Relief(int x, int y, int i, int done, float span)
    {
        int xr = (x + 1) % Width, yd = Math.Min(Height - 1, y + 1);
        if (yd * Width + x >= done) return Altitude(heights[i], span) & 0xFFFFFFFF;
        double lat = LatLon(x, y).Lat * Math.PI / 180;
        double dx = Radius * Math.Max(0.05, Math.Cos(lat)) * 2 * Math.PI / Width, dy = Radius * Math.PI / Height;
        double gx = (heights[y * Width + xr] - heights[i]) / dx, gy = (heights[yd * Width + x] - heights[i]) / dy;
        double shade = Math.Clamp(0.72 + (-gx + gy) * 2.2, 0.25, 1.25);
        uint baseColour = Mix(Altitude(heights[i], span), 0xFF8A877F, 0.55f);
        return Scale(baseColour, (float)shade);
    }

    private static uint Abundance(double t) =>
        t <= 0.001 ? 0x00000000 : Ramp((float)Math.Clamp(t, 0, 1), [(0f, 0x6022402A), (0.3f, 0xC038A84A), (0.65f, 0xE0E8D040), (1f, 0xF0E8402A)]);

    /// <summary>What a lo-res scan tells: poor, fair or rich.</summary>
    private static uint Band(double t) => t < 0.05 ? 0x00000000 : t < 0.35 ? 0xA0367A44 : t < 0.7 ? 0xC0C8B23A : 0xD0D8582E;

    /// <summary>A colour as dim, part see-through grey: the ground under the resource finds.</summary>
    private static uint Grey(uint c)
    {
        uint l = (uint)((((c >> 16) & 0xFF) * 0.3 + ((c >> 8) & 0xFF) * 0.59 + (c & 0xFF) * 0.11) * 0.6);
        return 0xC0000000 | l << 16 | l << 8 | l;
    }

    private static uint Ramp(float t, (float At, uint Colour)[] stops)
    {
        for (int k = 1; k < stops.Length; k++)
            if (t <= stops[k].At) return Mix(stops[k - 1].Colour, stops[k].Colour, (t - stops[k - 1].At) / (stops[k].At - stops[k - 1].At));
        return stops[^1].Colour;
    }

    private static uint Mix(uint a, uint b, float t)
    {
        uint Lerp(int shift) => (uint)Math.Clamp(MathF.Round(((a >> shift) & 0xFF) * (1 - t) + ((b >> shift) & 0xFF) * t), 0, 255) << shift;
        return Lerp(24) | Lerp(16) | Lerp(8) | Lerp(0);
    }

    private static uint Scale(uint c, float k)
    {
        uint Channel(int shift) => (uint)Math.Clamp(MathF.Round(((c >> shift) & 0xFF) * k), 0, 255) << shift;
        return (c & 0xFF000000) | Channel(16) | Channel(8) | Channel(0);
    }

    private static uint Hsv(float h, float s, float v)
    {
        float c = v * s, x = c * (1 - MathF.Abs(h / 60 % 2 - 1)), m = v - c;
        (float r, float g, float b) = h < 60 ? (c, x, 0f) : h < 120 ? (x, c, 0f) : h < 180 ? (0f, c, x) : h < 240 ? (0f, x, c) : h < 300 ? (x, 0f, c) : (c, 0f, x);
        return 0xFF000000 | (uint)((r + m) * 255) << 16 | (uint)((g + m) * 255) << 8 | (uint)((b + m) * 255);
    }
}

/// <summary>
/// A map picture kept up to date: drawn again off the main thread when the body, layer, resource or knowledge changed,
/// at most a couple of times a second, then uploaded. Costs nothing while nothing changes.
/// </summary>
internal sealed class MapPicture(string name)
{
    private MapTexture? texture;
    private Task<byte[]>? job;
    private object? jobKey, shownKey;
    private double lastStart = double.NegativeInfinity;
    private static readonly Dictionary<string, SurfaceMap> maps = new(StringComparer.Ordinal);

    /// <summary>Time a frame spent sampling terrain until a body's map is whole (a picture run may give it more).</summary>
    internal static double SampleMilliseconds = 2.0;
    internal bool Shown => shownKey is not null && texture is not null;
    internal MapTexture? Texture => Shown ? texture : null;

    /// <summary>Another campaign, perhaps another star system: its bodies are sampled anew.</summary>
    internal static void Reset() => maps.Clear();

    internal static SurfaceMap Map(Celestial body)
    {
        if (!maps.TryGetValue(body.Id, out var map)) maps[body.Id] = map = new SurfaceMap(body);
        return map;
    }

    /// <summary>Each frame the picture is wanted (main thread).</summary>
    internal void Update(SurfaceMap map, MapLayer layer, string? resource, double now)
    {
        if (CampaignRuntime.State is not { } state) return;
        map.Sample(map.Ready ? 0 : SampleMilliseconds);
        if (job is { IsCompleted: true })
        {
            if (job.IsCompletedSuccessfully)
            {
                texture ??= new MapTexture(name, SurfaceMap.Width, SurfaceMap.Height);
                texture.Upload(job.Result);
                shownKey = jobKey;
            }
            else Log.Error($"[Observation] map picture failed: {job.Exception?.GetBaseException().Message}");
            job = null;
        }
        var knowledge = state.Knowledge;
        int analysed = state.Isru.Analysed.Count;
        var key = (map.Body, layer, resource, knowledge.Version(map.Body), map.Ready ? 100 : (int)(map.Progress * 10), analysed, state.Isru.Seed);
        if (job is not null || Equals(key, shownKey) || now - lastStart < 0.4) return;
        lastStart = now;
        jobKey = key;
        var cells = knowledge.CellsOf(map.Body).ToArray();
        var resources = layer == MapLayer.Resources ? Resources.ResourceRuntime.Map : null;
        var isru = state.Isru;
        string[] biomes = [.. map.Biomes];
        job = Task.Run(() => map.Render(layer, cells, biomes, resource, resources, biome => isru.IsAnalysed(map.Body, biome)));
    }
}
