using System.Collections.Concurrent;

namespace Campaign.Core.Resources;

/// <summary>Where a resource is taken from, in the order KSP's files number them.</summary>
public enum ResourceKind { Planetary, Oceanic, Atmospheric, Exospheric }

/// <summary>
/// One rule of the install's resource configs: KSP's GLOBAL_RESOURCE (no body), PLANETARY_RESOURCE (a body) or
/// BIOME_RESOURCE (a biome of a body). Amounts in percent, as KSP writes them.
/// </summary>
public sealed record Distribution(string Resource, ResourceKind Kind, string Body, string Biome,
    double Presence, double Min, double Max, double Variance, double Dispersal);

/// <summary>
/// How much of a resource there is at a place, as in KSP: the same rules give the same spread, hot spots and
/// biome-wide levels. Deterministic, thread-safe, no game references.
/// <para>
/// As KSP, each save has its own map: the seed is the save's (<see cref="IsruState.Seed"/>). Differences: a body
/// counts by its name, not its place in the system (any fixed number does: the seed is random), and the
/// height bands of air-borne resources are not drawn (nothing harvests them yet). The difficulty factor is 1.
/// </para>
/// </summary>
public sealed class ResourceMap
{
    public static ResourceMap Empty { get; } = new([], static (_, _, _) => "", 0);

    private readonly Distribution[] rules;
    private readonly Func<string, double, double, string> biomeAt;
    private readonly ConcurrentDictionary<(string Body, string Resource, ResourceKind Kind, string Biome), Draw?> draws = new();
    private readonly ConcurrentDictionary<(string Body, ResourceKind Kind), string[]> present = new();

    /// <summary>What one place's rule drew: the level (percent), and the local variation's spread and pattern.</summary>
    private sealed record Draw(float Level, float Variance, float Dispersal, float Z, int[] Pattern);

    /// <param name="biomeAt">The biome at a latitude and longitude of a body (degrees).</param>
    /// <param name="seed">The save's seed: one map per save, as KSP's game seed.</param>
    public ResourceMap(IEnumerable<Distribution> rules, Func<string, double, double, string> biomeAt, int seed)
    {
        Seed = seed;
        this.rules = [.. rules];
        this.biomeAt = biomeAt;
    }

    /// <summary>The save's seed the map is drawn from.</summary>
    public int Seed { get; }

    /// <summary>The resources a body may have of a kind, by name.</summary>
    public IReadOnlyList<string> ResourcesOf(string body, ResourceKind kind = ResourceKind.Planetary) =>
        present.GetOrAdd((body, kind), key => [.. rules.Where(r => r.Kind == key.Kind).Select(r => r.Resource).Distinct()
            .Where(resource => Possible(key.Body, resource, key.Kind)).OrderBy(r => r, StringComparer.Ordinal)]);

    /// <summary>
    /// The share (0 to 1) of a resource at a place. <paramref name="estimate"/>: the biome is not analysed yet, and
    /// the place shows what an orbital survey sees: the biome's level a third lower, no local
    /// variation. Only surface resources vary from place to place.
    /// </summary>
    public double Abundance(string body, string resource, double latDeg, double lonDeg,
        ResourceKind kind = ResourceKind.Planetary, bool estimate = false)
    {
        string biome = kind switch
        {
            ResourceKind.Planetary => biomeAt(body, latDeg, lonDeg),
            ResourceKind.Oceanic => "SPLASHED",
            ResourceKind.Atmospheric => "FLYING",
            _ => "ORBITING"
        };
        if (DrawFor(body, resource, kind, biome) is not { } draw) return 0;
        float level = draw.Level;
        if (kind == ResourceKind.Planetary)
        {
            if (estimate) level /= 1.5f;
            else
            {
                // A latitude of exactly 90 folds to -90, as in KSP.
                double lat = ((latDeg + 270) % 180 - 90) * Math.PI / 180, lon = ((lonDeg + 540) % 360 - 180) * Math.PI / 180;
                level = Math.Max(0, level + Simplex.Noise(draw.Pattern, (float)lat * draw.Dispersal, (float)lon * draw.Dispersal, draw.Z) * (draw.Variance / 100f));
            }
        }
        return level <= 1e-9 ? 0 : level / 100.0;
    }

    private bool Possible(string body, string resource, ResourceKind kind)
    {
        var own = rules.Where(r => r.Resource == resource && r.Kind == kind && r.Body == body).ToArray();
        var whole = own.Where(r => r.Biome.Length == 0).ToArray();
        var level = whole.Length > 0 ? whole : rules.Where(r => r.Resource == resource && r.Kind == kind && r.Body.Length == 0).ToArray();
        return (level.Length > 0 && Best(level) is { Presence: > 0, Max: > 0 }) || own.Any(r => r.Biome.Length > 0 && r.Presence > 0 && r.Max > 0);
    }

    // What a place drew, kept once drawn: its numbers follow from the save's seed, the names and the kind of rule.
    private Draw? DrawFor(string body, string resource, ResourceKind kind, string biome) => draws.GetOrAdd((body, resource, kind, biome), key =>
    {
        var matching = rules.Where(r => r.Resource == key.Resource && r.Kind == key.Kind).ToArray();
        var inBiome = matching.Where(r => r.Body == key.Body && r.Biome.Length > 0 && r.Biome == key.Biome).ToArray();
        var onBody = matching.Where(r => r.Body == key.Body && r.Biome.Length == 0).ToArray();
        var global = matching.Where(r => r.Body.Length == 0).ToArray();
        int drawn = unchecked(Seed * (Index(key.Body) + 1) * (key.Resource.Length * Second(key.Resource)) * (key.Body.Length * Second(key.Body))
            + key.Biome.Length * Second(key.Biome) * ((int)key.Kind + 1));
        Distribution rule;
        if (inBiome.Length > 0) (rule, drawn) = (Best(inBiome), unchecked(drawn * 2));
        else if (onBody.Length > 0) (rule, drawn) = (Best(onBody), unchecked(drawn * 3));
        else if (global.Length > 0) (rule, drawn) = (Best(global), unchecked(drawn * 4));
        else return null;

        var random = new Crew.KspRandom(drawn);
        double presence = random.NextDouble(), level = random.NextDouble();
        int[] pattern = new int[8];
        for (int i = 0; i < 8; i++) pattern[i] = random.Next(100);
        float z = (float)(random.NextDouble() * 100.0) / 100f;
        if ((float)(int)(presence * 100.0) > (float)rule.Presence) return null;
        int low = (int)((float)rule.Min * 1000f), high = (int)((float)rule.Max * 1000f);
        if (low > high) high = low + 1;
        return new Draw((float)((int)(level * (high - low)) + low) / 1000f, (float)rule.Variance, (float)rule.Dispersal, z, pattern);
    });

    // As in KSP: the first rule, widened by the others where they say more (a zero says nothing).
    private static Distribution Best(Distribution[] found)
    {
        var best = found[0];
        foreach (var r in found)
            best = best with
            {
                Presence = r.Presence > 0 && r.Presence > best.Presence ? r.Presence : best.Presence,
                Min = r.Min > 0 && r.Min < best.Min ? r.Min : best.Min,
                Max = r.Max > 0 && r.Max > best.Max ? r.Max : best.Max,
                Variance = r.Variance > 0 && r.Variance > best.Variance ? r.Variance : best.Variance,
                Dispersal = r.Dispersal > 0 && r.Dispersal > best.Dispersal ? r.Dispersal : best.Dispersal
            };
        return best;
    }

    private static int Second(string text) => text.Length <= 1 ? 0 : text[1];

    /// <summary>The body as a number, from its name.</summary>
    private static int Index(string body) => Crew.KspRandom.Hash(body) & 0x3FF;
}

/// <summary>Ken Perlin's reference simplex noise in three dimensions, an 8-entry pattern for its hash.</summary>
internal static class Simplex
{
    private const float OneThird = 1f / 3f, OneSixth = 1f / 6f;

    internal static float Noise(int[] pattern, float x, float y, float z)
    {
        float s = (x + y + z) * OneThird;
        int i = Floor(x + s), j = Floor(y + s), k = Floor(z + s);
        s = (i + j + k) * OneSixth;
        float u = x - i + s, v = y - j + s, w = z - k + s;
        int hi = u >= w ? (u >= v ? 0 : 1) : (v >= w ? 1 : 2);
        int lo = u < w ? (u < v ? 0 : 1) : (v < w ? 1 : 2);
        Span<int> a = stackalloc int[3];
        return Corner(pattern, a, i, j, k, u, v, w, hi) + Corner(pattern, a, i, j, k, u, v, w, 3 - hi - lo)
            + Corner(pattern, a, i, j, k, u, v, w, lo) + Corner(pattern, a, i, j, k, u, v, w, 0);
    }

    // Perlin's "K": one corner's share, then step to the next corner along axis `step`.
    private static float Corner(int[] pattern, Span<int> a, int i, int j, int k, float u, float v, float w, int step)
    {
        float s = (a[0] + a[1] + a[2]) * OneSixth;
        float x = u - a[0] + s, y = v - a[1] + s, z = w - a[2] + s;
        float t = 0.6f - x * x - y * y - z * z;
        int h = Shuffle(pattern, i + a[0], j + a[1], k + a[2]);
        a[step]++;
        if (t < 0f) return 0f;
        int b5 = (h >> 5) & 1, b4 = (h >> 4) & 1, b3 = (h >> 3) & 1, b2 = (h >> 2) & 1, b = h & 3;
        float p = b == 1 ? x : b == 2 ? y : z, q = b == 1 ? y : b == 2 ? z : x, r = b == 1 ? z : b == 2 ? x : y;
        p = b5 == b3 ? -p : p;
        q = b5 == b4 ? -q : q;
        r = b5 != (b4 ^ b3) ? -r : r;
        t *= t;
        return 8f * t * t * (p + (b == 0 ? q + r : b2 == 0 ? q : r));
    }

    private static int Shuffle(int[] t, int i, int j, int k) =>
        B(t, i, j, k, 0) + B(t, j, k, i, 1) + B(t, k, i, j, 2) + B(t, i, j, k, 3) + B(t, j, k, i, 4) + B(t, k, i, j, 5) + B(t, i, j, k, 6) + B(t, j, k, i, 7);

    private static int B(int[] t, int i, int j, int k, int bit) => t[(((i >> bit) & 1) << 2) | (((j >> bit) & 1) << 1) | ((k >> bit) & 1)];

    // Anything not above zero, zero included, goes one lower.
    private static int Floor(float n) => n > 0f ? (int)n : (int)n - 1;
}
