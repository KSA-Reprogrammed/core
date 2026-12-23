using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using Campaign.Core.Contracts;

namespace Campaign.Core.Milestones;

public enum MilestoneKind
{
    FirstLaunch,
    ReachSpace,
    CrewRecovery,
    AltitudeRecord,
    SpeedRecord,
    DistanceRecord,
    DepthRecord,
    Orbit,
    Escape,
    Landing,
    Splashdown,
    Science,
    Rendezvous,
    Docking,
    Spacewalk,
    SurfaceEva,
    FlagPlant,
    BaseConstruction,
    StationConstruction,
    CrewTransfer,
    ReturnFromOrbit,
    Flight,
    Suborbit,
    Flyby,
    ReturnFromFlyby,
    ReturnFromSurface
}

public static class MilestoneKinds
{
    public static bool IsRecord(this MilestoneKind kind) =>
        kind is MilestoneKind.AltitudeRecord or MilestoneKind.SpeedRecord or MilestoneKind.DistanceRecord or MilestoneKind.DepthRecord;

    public static bool IsGlobal(this MilestoneKind kind) =>
        MilestoneCatalog.Default.TryGet(kind.ToString(), out var definition) && definition.IsGlobal;

    public static bool IsNonHomeOnly(this MilestoneKind kind) =>
        MilestoneCatalog.Default.TryGet(kind.ToString(), out var definition) && definition.Body == MilestoneDefinition.AwayToken;

    public static bool ImpliesCrewed(this MilestoneKind kind) =>
        kind is MilestoneKind.CrewRecovery or MilestoneKind.CrewTransfer or MilestoneKind.FlagPlant or MilestoneKind.Spacewalk
            or MilestoneKind.SurfaceEva;

    public static bool IsApplicable(this MilestoneKind kind, WorldBody body, string homeBody) =>
        MilestoneCatalog.Default.TryGet(kind.ToString(), out var definition) && definition.IsApplicable(body, homeBody);
}

public sealed record MilestoneSettings(
    double FundsBase = 80000,
    double ScienceBase = 8,
    double ReputationBase = 16,
    double PassiveRatio = 0.2,
    double BodyRatio = 0.3,
    double OutlierMultiplier = 1.5,
    int RecordSplit = 5,
    double FallbackMaxAltitudeMeters = 70000,
    double MaxSpeedMetersPerSecond = 2500,
    double MaxDistanceMeters = 100000,
    double MaxDepthMeters = 750)
{
    public static readonly MilestoneSettings Default = new();
}

/// <summary>One achievement in the permanent ledger. Global achievements carry an empty body ID.</summary>
public sealed record MilestoneEntry(MilestoneKind Kind, string Body, int Tier, double Value, double UniverseSeconds,
    string Vessel, Payout Paid, bool Crewed, string? DefinitionId = null, string? Title = null, string? Headline = null,
    string? ObservedBody = null)
{
    [JsonIgnore] public string Id => DefinitionId ?? Kind.ToString();
    [JsonIgnore] public string Key => MilestoneBook.KeyOf(Id, Body, Tier);
}

/// <summary>Where a launched vessel has been, used to identify what it returns from.</summary>
[Flags]
public enum TripMarks { None = 0, Flyby = 1 << 0, Orbit = 1 << 1, Surface = 1 << 2 }

public sealed record MilestoneBook
{
    public static readonly MilestoneBook Empty = new();

    public ImmutableArray<MilestoneEntry> Entries { get; init; } = [];
    public ImmutableSortedDictionary<string, double> BestRecords { get; init; } =
        ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal);
    public ImmutableSortedDictionary<string, int> RecordTiers { get; init; } =
        ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal);
    public ImmutableSortedDictionary<string, ImmutableSortedDictionary<string, TripMarks>> Trips { get; init; } =
        ImmutableSortedDictionary.Create<string, ImmutableSortedDictionary<string, TripMarks>>(StringComparer.Ordinal);
    public int Unseen { get; init; }

    public static string KeyOf(MilestoneKind kind, string body = "", int tier = 0) =>
        KeyOf(kind.ToString(), kind.IsGlobal() ? "" : body, tier);

    public static string KeyOf(string id, string body = "", int tier = 0)
    {
        string key = string.IsNullOrEmpty(body) ? id : $"{id}:{body}";
        return tier > 0 ? $"{key}:{tier.ToString(CultureInfo.InvariantCulture)}" : key;
    }

    public static string RecordKey(MilestoneDefinition definition, string body = "") =>
        KeyOf(definition.Id, definition.IsGlobal ? "" : body);

    public bool Has(MilestoneKind kind, string body = "", int tier = 0) => Has(kind.ToString(), kind.IsGlobal() ? "" : body, tier);

    public bool Has(string id, string body = "", int tier = 0) => Find(id, body, tier) >= 0;

    public bool HasCrewed(MilestoneKind kind, string body = "") => HasCrewed(kind.ToString(), kind.IsGlobal() ? "" : body);

    public bool HasCrewed(string id, string body = "", int tier = 0)
    {
        int index = Find(id, body, tier);
        return index >= 0 && Entries[index].Crewed;
    }

    /// <summary>Home is always reached. A visit elsewhere is evidenced by an achievement there.</summary>
    public bool ReachedBody(string body, string homeBody, bool crewedOnly = false) =>
        body == homeBody || Entries.Any(e => e.Body == body && (!crewedOnly || e.Crewed));

    internal int Find(string id, string body, int tier)
    {
        for (int i = 0; i < Entries.Length; i++)
        {
            var entry = Entries[i];
            if (entry.Id == id && entry.Body == body && entry.Tier == tier) return i;
        }
        return -1;
    }
}
