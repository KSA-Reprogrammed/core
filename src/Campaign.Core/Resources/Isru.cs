using System.Collections.Immutable;

namespace Campaign.Core.Resources;

/// <summary>A KSP resource as the game holds it: the substance phase standing for it, and the kilograms of one KSP unit.</summary>
public sealed record Material(string Substance, double Kg);

/// <summary>
/// KSP's specialist bonus: efficiency <c>Base + PerLevel * (level + 1)</c> with the best crew member of the trait
/// aboard, <c>Base</c> with none (a drill without an engineer runs at a twentieth).
/// </summary>
public sealed record Specialist(string Trait, double Base, double PerLevel)
{
    /// <param name="level">The best level of the trait aboard, or -1 for nobody.</param>
    public double Bonus(int level) => Base + PerLevel * (level + 1);
}

/// <summary>A drill (KSP's ModuleResourceHarvester). Rates in KSP units per second at full efficiency.</summary>
public sealed record Drill(string Resource, ResourceKind Kind, double Efficiency, double Ec, double Threshold, double Reach,
    Specialist? Specialist);

/// <summary>A converter mode (KSP's ModuleResourceConverter): KSP units per second of each resource in and out.</summary>
public sealed record Converter(string Name, IReadOnlyDictionary<string, double> In, IReadOnlyDictionary<string, double> Out,
    double Ec, Specialist? Specialist);

/// <summary>A resource readout (KSP's ModuleResourceScanner): up to an altitude, and only estimates in unanalysed biomes when it needs analysis.</summary>
public sealed record Scanner(string Resource, ResourceKind Kind, double MaxAltitude, bool NeedsAnalysis);

/// <summary>
/// What a ported part does for ISRU. Its units are its drills, then its converter modes; each runs on its own.
/// <paramref name="Analyses"/>: a surface scanner that analyses the biome it stands in (KSP's ModuleBiomeScanner).
/// <paramref name="Holds"/>: a tank of that resource (an ore tank). <paramref name="Deploys"/>: it must be deployed to run.
/// </summary>
public sealed record IsruPart(Drill[]? Drills = null, Converter[]? Converters = null, Scanner[]? Scanners = null,
    bool Analyses = false, string? Holds = null, bool Deploys = false)
{
    public int Units => (Drills?.Length ?? 0) + (Converters?.Length ?? 0);
}

/// <summary>Everything ISRU reads from the install: resources, where they are, and what the parts do.</summary>
public sealed record IsruCatalog(IReadOnlyDictionary<string, Material> Materials, IReadOnlyDictionary<string, IsruPart> Parts,
    IReadOnlyList<Distribution> Distributions)
{
    public static IsruCatalog Empty { get; } = new(new Dictionary<string, Material>(), new Dictionary<string, IsruPart>(), []);
}

/// <summary>
/// What the player has set going, and which biomes a surface scanner analysed (KSP's biome lock). Running units
/// are kept per part as a bit each, in the order of <see cref="IsruPart.Units"/>; a part with nothing running has
/// no entry.
/// </summary>
public sealed record IsruState(ImmutableSortedDictionary<PartKey, IsruRun> Parts, ImmutableSortedSet<string> Analysed)
{
    public static IsruState Empty { get; } = new(ImmutableSortedDictionary<PartKey, IsruRun>.Empty, ImmutableSortedSet.Create<string>(StringComparer.Ordinal));

    /// <summary>The save's own resource map (as KSP's game seed): drawn when the campaign first runs, 0 until then.</summary>
    public int Seed { get; init; }

    public bool IsAnalysed(string body, string biome) => Analysed.Contains(BiomeKey(body, biome));

    public bool IsRunning(PartKey part, int unit) => Parts.TryGetValue(part, out var run) && (run.Running & (1 << unit)) != 0;

    public IsruState SetRunning(PartKey part, string partId, int unit, bool on)
    {
        int running = Parts.TryGetValue(part, out var run) ? run.Running : 0;
        running = on ? running | (1 << unit) : running & ~(1 << unit);
        return this with { Parts = running == 0 ? Parts.Remove(part) : Parts.SetItem(part, new(partId, running)) };
    }

    public IsruState Analyse(string body, string biome) => this with { Analysed = Analysed.Add(BiomeKey(body, biome)) };

    /// <summary>Forgets the parts that no longer exist.</summary>
    public IsruState Keep(IReadOnlySet<PartKey> live) =>
        Parts.Keys.All(live.Contains) ? this : this with { Parts = Parts.RemoveRange(Parts.Keys.Where(k => !live.Contains(k))) };

    public static string BiomeKey(string body, string biome) => body + "/" + biome;
}

/// <summary>One part's running units, as bits.</summary>
public readonly record struct IsruRun(string PartId, int Running);
