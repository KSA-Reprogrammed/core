using System.Collections.Immutable;

namespace Campaign.Core;

/// <summary>Stable identity of one physical part instance. It survives save/load, staging and docking; copies get a new one.</summary>
public readonly record struct PartKey(Guid Value) : IComparable<PartKey>
{
    public static PartKey New() => new(Guid.NewGuid());
    public int CompareTo(PartKey other) => Value.CompareTo(other.Value);
    public override string ToString() => Value.ToString("N");
}

/// <summary>
/// What science is about: one experiment at one body in one situation, and in one biome when the experiment
/// tells biomes apart (empty otherwise). Rewards are capped per subject.
/// </summary>
public readonly record struct SubjectId(string ExperimentId, string BodyId, ScienceSituation Situation, string Biome)
    : IComparable<SubjectId>
{
    public int CompareTo(SubjectId other)
    {
        int c = string.CompareOrdinal(ExperimentId, other.ExperimentId);
        if (c == 0) c = string.CompareOrdinal(BodyId, other.BodyId);
        if (c == 0) c = Situation.CompareTo(other.Situation);
        return c != 0 ? c : string.CompareOrdinal(Biome, other.Biome);
    }

    /// <summary>Unambiguous text form used as a save key.</summary>
    public override string ToString() => string.Join('@', Uri.EscapeDataString(ExperimentId),
        Uri.EscapeDataString(BodyId), Situation.ToString(), Uri.EscapeDataString(Biome));

    public static SubjectId Parse(string text)
    {
        string[] parts = text.Split('@');
        if (parts.Length != 4 || parts[0].Length == 0 || parts[1].Length == 0
            || !SituationRule.TryParse(parts[2], out var rule) || rule.ByBiome)
            throw new FormatException($"Invalid subject '{text}'.");
        return new(Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts[1]), rule.Situation,
            Uri.UnescapeDataString(parts[3]));
    }
}

/// <summary>Why an instrument is or is not collecting. Shown to the player.</summary>
public enum CollectionStatus { Stopped, Running, WrongSituation, Requirement, SubjectComplete, DriveFull, NoPower, Depleted, NoCrew, Locked }

/// <summary>What a laboratory did in the last step. Shown to the player.</summary>
public enum LabStatus { Idle, Analysing, NoResearcher, NoPower, NoRoom }

/// <summary>Why a transmitter is or is not sending. Shown to the player.</summary>
public enum TransmissionStatus { Disabled, Sending, NoLink, NoData, NoPower, OutOfRange }

/// <summary>Test control over the link rule. <c>None</c> is normal play.</summary>
public enum LinkOverride { None, Linked, Blocked }

/// <summary>One experiment on one part: its switch, what it is doing, and how much sample material it has used up.</summary>
public sealed record InstrumentState(bool Enabled = false, CollectionStatus Status = CollectionStatus.Stopped,
    double SampleUsedMb = 0);

/// <summary>Campaign state owned by one physical part: instruments, slot choices, antenna switch, stored data, lifetime totals.</summary>
public sealed record EquipmentState
{
    public static readonly ImmutableSortedDictionary<string, InstrumentState> NoInstruments =
        ImmutableSortedDictionary.Create<string, InstrumentState>(StringComparer.Ordinal);

    public required string PartId { get; init; }
    /// <summary>By experiment id: the part's built-in experiments plus those chosen for its slots.</summary>
    public ImmutableSortedDictionary<string, InstrumentState> Instruments { get; init; } = NoInstruments;
    /// <summary>The experiment chosen for each slot; an empty string is an empty slot.</summary>
    public ImmutableArray<string> Setups { get; init; } = [];
    public bool TransmitterEnabled { get; init; }
    public TransmissionStatus Transmission { get; init; } = TransmissionStatus.Disabled;
    /// <summary>The player's switch on the part's scanner (<see cref="Observation.ScannerDefinition"/>), and what the last step made of it.</summary>
    public bool ScannerEnabled { get; init; }
    public Observation.ScanStatus Scan { get; init; }
    /// <summary>Undelivered files and samples on this part's drive, in megabytes by subject. Lost if the part is destroyed.</summary>
    public ImmutableSortedDictionary<SubjectId, double> Drive { get; init; } = ImmutableSortedDictionary<SubjectId, double>.Empty;
    /// <summary>Files a laboratory made of samples, in megabytes by subject: sent and recovered as files, kept on the drive's file side.</summary>
    public ImmutableSortedDictionary<SubjectId, double> Analysed { get; init; } = ImmutableSortedDictionary<SubjectId, double>.Empty;
    /// <summary>What the part's laboratory did in the last step.</summary>
    public LabStatus Lab { get; init; }
    /// <summary>Times this drive was emptied by a recovery or data moved off or onto it; lets a step computed before one be told apart.</summary>
    public int DriveResets { get; init; }
    public double CollectedMb { get; init; }
    public double TransmittedMb { get; init; }
    /// <summary>Energy actually taken from the vessel by this part's instruments and transmitter.</summary>
    public double EnergyConsumedJoules { get; init; }

    public double StoredMb => Drive.Values.Sum() + Analysed.Values.Sum();
    /// <summary>All of a subject this part holds, raw and analysed.</summary>
    public double Stored(SubjectId subject) => Drive.GetValueOrDefault(subject) + Analysed.GetValueOrDefault(subject);
    public bool HoldsData => !Drive.IsEmpty || !Analysed.IsEmpty;
    public bool AnyInstrumentEnabled => Instruments.Values.Any(i => i.Enabled);
}

/// <summary>
/// What the player chose when starting this career: the agency's name and flag (the id of a picture, for whoever
/// shows it), how well contracts and milestones pay and what buildings cost (1 is the content's own figure), and whether
/// buildings limit anything at all.
/// </summary>
public sealed record CareerOptions(string Agency = "", string Flag = "", double FundsRewards = 1, double FacilityPrices = 1,
    bool FacilityLimits = true)
{
    public static readonly CareerOptions Default = new();
    public const double LeastFactor = 0.1, MostFactor = 10;
    public const int LongestName = 64;

    /// <summary>The same, within what a career can be: names cut to length, factors held to their range.</summary>
    public CareerOptions Checked() => this with
    {
        Agency = Cut(Agency),
        Flag = Cut(Flag),
        FundsRewards = Held(FundsRewards),
        FacilityPrices = Held(FacilityPrices)
    };

    public bool IsValid => this == Checked();
    private static string Cut(string? text) => (text ?? "").Length <= LongestName ? text ?? "" : text![..LongestName];
    private static double Held(double factor) => double.IsFinite(factor) ? Math.Clamp(factor, LeastFactor, MostFactor) : 1;
}

/// <summary>
/// A flag a character planted, as KSP has them: where it stands on a body (degrees; its foot's distance from the
/// body's centre, m), which way its cloth points (degrees from north, toward east), when it was planted (universe
/// seconds), and its picture (a flag id, as <see cref="CareerOptions.Flag"/>).
/// </summary>
public sealed record PlantedFlag(string Name, string Body, double Latitude, double Longitude, double Radius, double Heading,
    double UniverseSeconds, string Picture, string PlantedBy)
{
    public const int Most = 1000;

    public bool IsValid => !string.IsNullOrWhiteSpace(Name) && Name.Length <= CareerOptions.LongestName && !string.IsNullOrEmpty(Body)
        && Picture is not null && PlantedBy is not null
        && double.IsFinite(Latitude) && Math.Abs(Latitude) <= 90 && double.IsFinite(Longitude) && Math.Abs(Longitude) <= 360
        && double.IsFinite(Radius) && Radius > 0 && double.IsFinite(Heading) && double.IsFinite(UniverseSeconds) && UniverseSeconds >= 0;
}

/// <summary>
/// The whole campaign at one universe time. Immutable: every rule returns a new value, so a
/// snapshot handed to a save or a simulation worker can never change underneath it.
/// </summary>
public sealed record CampaignState
{
    public required Guid CampaignId { get; init; }
    public required CampaignMode Mode { get; init; }
    /// <summary>Universe time up to which the campaign has been simulated.</summary>
    public required double UniverseSeconds { get; init; }
    /// <summary>Science credited so far per subject; never above the subject's value.</summary>
    public ImmutableSortedDictionary<SubjectId, double> CreditedScience { get; init; } = ImmutableSortedDictionary<SubjectId, double>.Empty;
    public double ScienceSpent { get; init; }
    public ImmutableSortedSet<string> UnlockedNodes { get; init; } = ImmutableSortedSet.Create<string>(StringComparer.Ordinal);
    public ImmutableSortedDictionary<PartKey, EquipmentState> Equipment { get; init; } = ImmutableSortedDictionary<PartKey, EquipmentState>.Empty;
    /// <summary>Test control: treat every vessel as linked or blocked. Not a link model; labelled as such in the UI.</summary>
    public LinkOverride LinkOverride { get; init; }
    /// <summary>Money in hand.</summary>
    public double Funds { get; init; }
    public double Reputation { get; init; }
    /// <summary>The level of each space center building that is above its first.</summary>
    public ImmutableSortedDictionary<string, int> Facilities { get; init; } = NoFacilities;
    public CareerOptions Options { get; init; } = CareerOptions.Default;
    /// <summary>The flags planted so far, oldest first.</summary>
    public ImmutableArray<PlantedFlag> Flags { get; init; } = [];
    /// <summary>Science that came otherwise than from a subject, such as a contract or milestone reward.</summary>
    public double ScienceBonus { get; init; }
    /// <summary>Contracts taken, done and on offer, and what vessels have achieved.</summary>
    public Contracts.ContractBook Contracts { get; init; } = Core.Contracts.ContractBook.Empty;
    public Milestones.MilestoneBook Milestones { get; init; } = Core.Milestones.MilestoneBook.Empty;
    /// <summary>The crew and those applying to join it.</summary>
    public Crew.CrewRoster Crew { get; init; } = Core.Crew.CrewRoster.Empty;
    /// <summary>The strategies in force, each with the commitment (above 0, to 1) it was taken at.</summary>
    public ImmutableSortedDictionary<string, double> Strategies { get; init; } = NoStrategies;
    /// <summary>What is known of each body's surface. Mutable and only growing: see <see cref="Observation.Knowledge"/>.</summary>
    public Observation.Knowledge Knowledge { get; init; } = new();
    /// <summary>Drills and converters set running, and the biomes analysed (Resources/Isru.cs).</summary>
    public Resources.IsruState Isru { get; init; } = Resources.IsruState.Empty;
    /// <summary>Ground levelled for buildings, oldest first (Colonies/Ground.cs).</summary>
    public ImmutableArray<Colonies.GradedArea> Ground { get; init; } = [];
    /// <summary>The colonies founded (Colonies/Colonies.cs).</summary>
    public Colonies.ColonyBook Colonies { get; init; } = Core.Colonies.ColonyBook.Empty;
    /// <summary>Stress of the crew under way, by name (Crew/Stress.cs).</summary>
    public ImmutableSortedDictionary<string, Crew.StressState> Stress { get; init; } = Core.Crew.StressSave.Empty;

    public static readonly ImmutableSortedDictionary<string, double> NoStrategies =
        ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal);

    public static readonly ImmutableSortedDictionary<string, int> NoFacilities =
        ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal);

    public int FacilityLevel(string id) => Facilities.GetValueOrDefault(id, 1);
    // The ledger is immutable: its total is summed once per ledger, not on every read (the research screen reads it per node).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImmutableSortedDictionary<SubjectId, double>, System.Runtime.CompilerServices.StrongBox<double>> CreditedSums = [];
    public double ScienceEarned => CreditedSums.GetValue(CreditedScience, static ledger => new(ledger.Values.Sum())).Value + ScienceBonus;
    public double ScienceBalance => ScienceEarned - ScienceSpent;
    public double Credited(SubjectId subject) => CreditedScience.GetValueOrDefault(subject);

    /// <param name="startingFunds">Funds to start with, when not the content's own figure.</param>
    public static CampaignState New(CampaignContent content, CampaignMode mode, double universeSeconds,
        CareerOptions? options = null, double? startingFunds = null) => new()
    {
        Options = (options ?? CareerOptions.Default).Checked(),
        CampaignId = Guid.NewGuid(),
        Mode = mode,
        UniverseSeconds = universeSeconds,
        UnlockedNodes = ImmutableSortedSet.CreateRange(StringComparer.Ordinal, content.InitialNodes),
        Funds = startingFunds is { } funds && double.IsFinite(funds) ? Math.Max(funds, 0) : content.Economy.StartingFunds,
        // A sandbox has its space center whole from the start.
        Facilities = mode == CampaignMode.Sandbox
            ? NoFacilities.AddRange(content.Economy.Facilities.Where(f => f.Levels > 1).Select(f => KeyValuePair.Create(f.Id, f.Levels)))
            : NoFacilities
    };
}
