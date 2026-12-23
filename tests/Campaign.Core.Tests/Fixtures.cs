using System.Collections.Immutable;
using Campaign.Core;

namespace Campaign.Core.Tests;

/// <summary>
/// Shared content, conditions, states and power sources for the rules tests. Numbers are chosen to be checked
/// by hand: one joule per EC, round rates (most experiments collect 1 MB/s), and a link whose strength is 1 at
/// distance 0 with every exponent and factor trivially 1 or 0.
/// </summary>
public static class Fixtures
{
    /// <summary>Reputation after these changes one after another, by the default standing rules.</summary>
    public static double Standing(double from, params double[] changes) => changes.Aggregate(from, ReputationSettings.Default.Add);

    /// <summary>The view past these bodies; in play it is the game's own test.</summary>
    public static Sight Past(params Sphere[] bodies) => (from, to) => bodies.All(body =>
    {
        var way = to - from;
        double nearest = Math.Clamp(Vector3d.Dot(body.Center - from, way) / way.LengthSquared, 0, 1);
        return (from + way * nearest - body.Center).Length >= body.Radius * (1 - 1e-9);
    });

    public const string Kerbin = "Kerbin", Mun = "Mun", Sun = "Sun", Duna = "Duna";

    /// <summary>Home body: explicit thresholds (18 km, 250 km), atmosphere 70 km.</summary>
    public static readonly BodyFacts KerbinFacts = new(Kerbin, 600_000, 70_000);
    /// <summary>Airless moon with its own multipliers and default thresholds (space high above 80 km).</summary>
    public static readonly BodyFacts MunFacts = new(Mun, 200_000, 0);
    public static readonly BodyFacts SunFacts = new(Sun, 100_000_000, 0);
    /// <summary>Not listed in the content: uses the default body entry. Flying high above 12.5 km, space high above 128 km.</summary>
    public static readonly BodyFacts DunaFacts = new(Duna, 320_000, 50_000);

    /// <summary>Fixed keys so part order (which drives power and drive order) is predictable: A &lt; B &lt; C &lt; D.</summary>
    public static readonly PartKey KeyA = new(new Guid("00000000-0000-0000-0000-00000000000a"));
    public static readonly PartKey KeyB = new(new Guid("00000000-0000-0000-0000-00000000000b"));
    public static readonly PartKey KeyC = new(new Guid("00000000-0000-0000-0000-00000000000c"));
    public static readonly PartKey KeyD = new(new Guid("00000000-0000-0000-0000-00000000000d"));

    // ---- Content -------------------------------------------------------------------------------------------

    /// <summary>10 MB in 10 s (1 MB/s), 2 J/s, worth 10 (1 science per MB at multiplier 1).</summary>
    public static ExperimentDefinition Temp() => new("temp", "Thermometer", 10, 10, 10, 2,
        ["SrfLanded@Biomes", "FlyingLow@Biomes", "InSpaceLow", "InSpaceHigh"]);

    /// <summary>Merged situations. 20 MB at 2 MB/s, 1 J/s, worth 20. Not at stars.</summary>
    public static ExperimentDefinition Mag() => new("mag", "Magnetometer", 20, 20, 10, 1,
        ["Surface@Biomes", "Space"], Bodies: BodyFilter.NotStar);

    /// <summary>Atmospheric bodies only. 5 MB at 1 MB/s, 1 J/s, worth 5.</summary>
    public static ExperimentDefinition Baro() => new("baro", "Barometer", 5, 5, 5, 1,
        ["SrfLanded", "Flying@Biomes"], Bodies: BodyFilter.Atmospheric);

    /// <summary>Needs an inclination of 80..100 degrees in orbit. 4 MB at 1 MB/s, 1 J/s, worth 8.</summary>
    public static ExperimentDefinition Polar() => new("polar", "Polar Survey", 8, 4, 4, 1,
        ["SrfLanded", "InSpaceLow"], MinInclination: 80, MaxInclination: 100);

    /// <summary>Sample: 512 MB at 1 MB/s, 1 J/s, worth 15, two runs (1024 MB of material) per instrument.</summary>
    public static ExperimentDefinition Goo() => new("goo", "Mystery Goo", 15, 512, 512, 1, ["BodyGlobal"], SampleRuns: 2);

    /// <summary>Slot experiments. rad: 6 MB at 1 MB/s; spectro: 3 MB at 1 MB/s, 3 J/s, 4 science per MB; imaging: 60 MB at 2 MB/s.</summary>
    public static ExperimentDefinition Rad() => new("rad", "Radiation Counter", 6, 6, 6, 1, ["Space"]);
    public static ExperimentDefinition Spectro() => new("spectro", "Spectrometer", 12, 3, 3, 3, ["Space@Biomes"]);
    public static ExperimentDefinition Imaging() => new("imaging", "Imager", 30, 60, 30, 2, ["InSpaceLow@Biomes"],
        Bodies: BodyFilter.NotStar);

    /// <summary>Range 1e6 m (power 1e12 with home power 1 and scale 1); 1 MB/s; 2 J/s while sending.</summary>
    public static readonly TransmitterDefinition AntennaTx = new(1, 2, 1e12);
    /// <summary>Range 2e6 m; 4 MB/s; 4 J/s while sending.</summary>
    public static readonly TransmitterDefinition DishTx = new(4, 4, 4e12);

    /// <summary>Strength exponent 1, active factor 1, no idle draw.</summary>
    public static readonly LinkSettings SimpleLink = new(HomeAntennaPower: 1, RangeScale: 1, SignalExponent: 1,
        ActiveEcFactor: 1, IdleEcFactor: 0);

    /// <summary>CommNet-like numbers: antenna range 5e11 m, dish range 1e12 m, rate falls with strength squared.</summary>
    public static readonly LinkSettings RealisticLink = new(HomeAntennaPower: 2.5e11, RangeScale: 1, SignalExponent: 2,
        ActiveEcFactor: 1.5, IdleEcFactor: 0.1);

    public static CampaignContentData Data() => new(
        HomeBody: Kerbin,
        JoulesPerEc: 1,
        Link: SimpleLink,
        Bodies:
        [
            new BodyDefinition("*", Landed: 2, Splashed: 3, FlyingLow: 4, FlyingHigh: 5, SpaceLow: 6, SpaceHigh: 7),
            new BodyDefinition(Kerbin, 1, 1, 1, 1, 1, 1.5, FlyingHighAltitude: 18_000, SpaceHighAltitude: 250_000),
            new BodyDefinition(Mun, Landed: 4, Splashed: 1, FlyingLow: 1, FlyingHigh: 1, SpaceLow: 3, SpaceHigh: 2),
            new BodyDefinition(Sun, 1, 1, 1, 1, SpaceLow: 10, SpaceHigh: 5, Star: true)
        ],
        Experiments: [Temp(), Mag(), Baro(), Polar(), Goo(), Rad(), Spectro(), Imaging()],
        SetupGroups:
        [
            new SetupGroup("probe", [new("rad", "start"), new("spectro", "science"), new("imaging", "advanced")])
        ],
        Equipment:
        [
            new EquipmentDefinition("probe", Slots: new SlotDefinition("probe", 1, [new SlotUpgrade("science", 2)]),
                Drive: new DriveDefinition(5, 0)),
            new EquipmentDefinition("sensor", Experiments: ["temp"]),
            new EquipmentDefinition("magboom", Experiments: ["mag", "polar"]),
            new EquipmentDefinition("canister", Experiments: ["goo"], Drive: new DriveDefinition(0, 1, Private: true)),
            new EquipmentDefinition("goopod", Experiments: ["goo"]),
            new EquipmentDefinition("capsule", Experiments: ["baro"], Drive: new DriveDefinition(50, 2)),
            new EquipmentDefinition("antenna", Transmitter: AntennaTx),
            new EquipmentDefinition("dish", Transmitter: DishTx)
        ],
        TechNodes:
        [
            new TechNode("start", "Start", 0, [], ["probe", "sensor", "capsule", "antenna", "tank"]),
            new TechNode("science", "First Science", 10, ["start"], ["magboom", "canister", "goopod"]),
            new TechNode("comms", "Improved Comms", 5, ["start"], ["dish"]),
            new TechNode("advanced", "Advanced Science", 20, ["science", "comms"], []),
            new TechNode("either", "Field Kit", 3, ["science", "comms"], ["toolbox"], AnyPrerequisite: true)
        ],
        InitialNodes: ["start"]);

    public static readonly CampaignContent Content = new(Data());
    public static readonly CampaignContent Realistic = new(Data() with { Link = RealisticLink });

    public static CampaignContent WithLink(LinkSettings link) => new(Data() with { Link = link });

    // ---- Subjects ------------------------------------------------------------------------------------------

    public static SubjectId Subject(string experiment, string body, ScienceSituation situation, string biome = "") =>
        new(experiment, body, situation, biome);

    public static readonly SubjectId TempLow = Subject("temp", Kerbin, ScienceSituation.InSpaceLow);
    public static readonly SubjectId TempHigh = Subject("temp", Kerbin, ScienceSituation.InSpaceHigh);
    public static readonly SubjectId TempMunLow = Subject("temp", Mun, ScienceSituation.InSpaceLow);
    public static readonly SubjectId TempLanded = Subject("temp", Kerbin, ScienceSituation.SrfLanded, "Tropics");
    public static readonly SubjectId MagSpace = Subject("mag", Kerbin, ScienceSituation.Space);
    public static readonly SubjectId RadSpace = Subject("rad", Kerbin, ScienceSituation.Space);
    public static readonly SubjectId SpectroTropics = Subject("spectro", Kerbin, ScienceSituation.Space, "Tropics");
    public static readonly SubjectId GooKerbin = Subject("goo", Kerbin, ScienceSituation.BodyGlobal);
    public static readonly SubjectId GooMun = Subject("goo", Mun, ScienceSituation.BodyGlobal);
    public static readonly SubjectId GooSun = Subject("goo", Sun, ScienceSituation.BodyGlobal);
    public static readonly SubjectId BaroLanded = Subject("baro", Kerbin, ScienceSituation.SrfLanded);

    // ---- Conditions ----------------------------------------------------------------------------------------

    /// <summary>Free flight; with the defaults, low Kerbin orbit (100 km, equator) with a clear link at distance 0.</summary>
    public static VesselConditions InOrbit(double altitude = 100_000, double latitude = 0, double inclination = 0,
        double linkDistance = 0, BodyFacts? body = null) =>
        new(body ?? KerbinFacts, Contact.None, altitude, latitude, 0, inclination, new LinkState(true, linkDistance));

    public static VesselConditions Landed(BodyFacts? body = null, double latitude = 0, Contact contact = Contact.Landed,
        double linkDistance = 0) =>
        new(body ?? KerbinFacts, contact, 0, latitude, 0, 0, new LinkState(true, linkDistance));

    public static VesselConditions Splashed(BodyFacts? body = null, double latitude = 0) =>
        Landed(body, latitude, Contact.Splashed);

    public static VesselConditions Flying(double altitude, BodyFacts? body = null, double latitude = 0) =>
        new(body ?? KerbinFacts, Contact.None, altitude, latitude, 0, 0, LinkState.Clear);

    public static VesselConditions NoLink(this VesselConditions conditions) => conditions with { Link = LinkState.Blocked };

    /// <summary>Low Kerbin orbit, linked at distance 0.</summary>
    public static readonly VesselConditions Orbit = InOrbit();
    /// <summary>Low Kerbin orbit, no line of sight.</summary>
    public static readonly VesselConditions OrbitBlocked = InOrbit().NoLink();

    // ---- States --------------------------------------------------------------------------------------------

    public static CampaignState NewState(CampaignMode mode = CampaignMode.Campaign) => CampaignState.New(Content, mode, 0);

    public static EquipmentDefinition Definition(string partId) =>
        Content.TryEquipment(partId, out var definition) ? definition : throw new ArgumentException(partId);

    /// <summary>A part fresh from the factory in a new campaign (antenna on, first slot setup installed), with the listed instruments switched on.</summary>
    public static EquipmentState Part(string partId, params string[] enabled)
    {
        var equipment = CampaignRules.NewEquipment(NewState(), Content, Definition(partId));
        foreach (string id in enabled) equipment = equipment.Enable(id);
        return equipment;
    }

    public static EquipmentState Enable(this EquipmentState equipment, string experimentId, bool enabled = true) =>
        equipment with
        {
            Instruments = equipment.Instruments.SetItem(experimentId,
                equipment.Instruments[experimentId] with { Enabled = enabled })
        };

    public static EquipmentState AntennaOff(this EquipmentState equipment) => equipment with { TransmitterEnabled = false };

    public static EquipmentState WithData(this EquipmentState equipment, SubjectId subject, double mb) =>
        equipment with { Drive = equipment.Drive.SetItem(subject, mb) };

    public static EquipmentState WithSampleUsed(this EquipmentState equipment, string experimentId, double mb) =>
        equipment with
        {
            Instruments = equipment.Instruments.SetItem(experimentId,
                equipment.Instruments[experimentId] with { SampleUsedMb = mb })
        };

    public static CollectionStatus StatusOf(this EquipmentState equipment, string experimentId) =>
        equipment.Instruments[experimentId].Status;

    public static CampaignState With(this CampaignState state, PartKey key, EquipmentState equipment) =>
        state with { Equipment = state.Equipment.SetItem(key, equipment) };

    public static CampaignState WithCredit(this CampaignState state, SubjectId subject, double credit) =>
        state with { CreditedScience = state.CreditedScience.SetItem(subject, credit) };

    public static CampaignState WithNodes(this CampaignState state, params string[] nodes) =>
        state with { UnlockedNodes = state.UnlockedNodes.Union(nodes) };

    // ---- Simulation ----------------------------------------------------------------------------------------

    public static EquipmentState Get(this VesselStepResult result, PartKey key) =>
        result.Equipment.Single(e => e.Key == key).Value;

    public static double DeliveredTotal(this VesselStepResult result) => result.Deliveries.Sum(d => d.Mb);

    public static double Delivered(this VesselStepResult result, SubjectId subject) =>
        result.Deliveries.Where(d => d.Subject == subject).Sum(d => d.Mb);

    public static VesselStepResult Step(CampaignState state, VesselConditions conditions, double seconds, IPowerSource power,
        CampaignContent? content = null) =>
        VesselSimulation.Step(content ?? Content, state, state.Equipment, conditions, seconds, power);

    /// <summary>Steps the whole state <paramref name="steps"/> times over <paramref name="seconds"/>, committing each step.</summary>
    public static (CampaignState State, double Delivered) Advance(CampaignState state, VesselConditions conditions,
        double seconds, int steps, IPowerSource power, CampaignContent? content = null)
    {
        content ??= Content;
        double dt = seconds / steps, delivered = 0, t = state.UniverseSeconds;
        for (int i = 0; i < steps; i++)
        {
            var result = VesselSimulation.Step(content, state, state.Equipment, conditions, dt, power);
            delivered += result.DeliveredTotal();
            t += dt;
            state = CampaignRules.Commit(state, content, result, t);
        }
        return (state, delivered);
    }

    public static Battery Unlimited() => new(double.PositiveInfinity);
    public static Battery Empty() => new(0);

    public static ImmutableSortedDictionary<PartKey, PartLocation> Locations(CampaignState state) =>
        ImmutableSortedDictionary.CreateRange(state.Equipment.Keys.Select((k, i) =>
            KeyValuePair.Create(k, new PartLocation("vessel-1", (uint)(100 + i)))));

    /// <summary>Field-by-field equality; the records hold immutable collections that compare by reference.</summary>
    public static void AssertSameEquipment(EquipmentState expected, EquipmentState actual)
    {
        Assert.Equal(expected.PartId, actual.PartId);
        Assert.Equal(expected.Instruments.ToArray(), actual.Instruments.ToArray());
        Assert.Equal(expected.Setups.ToArray(), actual.Setups.ToArray());
        Assert.Equal(expected.TransmitterEnabled, actual.TransmitterEnabled);
        Assert.Equal(expected.Transmission, actual.Transmission);
        Assert.Equal(expected.Drive.ToArray(), actual.Drive.ToArray());
        Assert.Equal(expected.DriveResets, actual.DriveResets);
        Assert.Equal(expected.CollectedMb, actual.CollectedMb);
        Assert.Equal(expected.TransmittedMb, actual.TransmittedMb);
        Assert.Equal(expected.EnergyConsumedJoules, actual.EnergyConsumedJoules);
    }
}

public sealed record DrawRecord(PartKey Consumer, double Requested, double Supplied);

/// <summary>A finite battery: supplies min(request, charge) and records every draw.</summary>
public class Battery(double charge) : IPowerSource
{
    public double Charge { get; private set; } = charge;
    public List<DrawRecord> Draws { get; } = [];
    public double TotalRequested => Draws.Sum(d => d.Requested);
    public double TotalSupplied => Draws.Sum(d => d.Supplied);
    public double SuppliedTo(PartKey key) => Draws.Where(d => d.Consumer == key).Sum(d => d.Supplied);

    public void Recharge(double joules) => Charge = joules;

    public virtual double Draw(PartKey consumer, double joules)
    {
        double supplied = Math.Min(joules, Charge);
        Charge -= supplied;
        Draws.Add(new(consumer, joules, supplied));
        return supplied;
    }
}

/// <summary>A quantized store that always hands out a little more than asked.</summary>
public sealed class OverSupply(double quantum) : Battery(double.PositiveInfinity)
{
    public override double Draw(PartKey consumer, double joules)
    {
        double supplied = joules + quantum;
        Draws.Add(new(consumer, joules, supplied));
        return supplied;
    }
}

/// <summary>A weak supply that meets a fixed share of every request.</summary>
public sealed class Metered(double share) : Battery(double.PositiveInfinity)
{
    public override double Draw(PartKey consumer, double joules)
    {
        double supplied = joules * share;
        Draws.Add(new(consumer, joules, supplied));
        return supplied;
    }
}
