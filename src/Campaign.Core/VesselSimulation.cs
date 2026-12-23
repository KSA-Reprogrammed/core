using System.Collections.Immutable;

namespace Campaign.Core;

/// <summary>
/// The vessel's real electrical supply. The game adapter implements this against native batteries;
/// the rules never assume a request was honoured.
/// </summary>
public interface IPowerSource
{
    /// <summary>
    /// Takes up to <paramref name="joules"/> from the circuit of <paramref name="consumer"/> and returns the
    /// energy actually removed. May marginally exceed the request when native storage is quantized.
    /// </summary>
    double Draw(PartKey consumer, double joules);
}

public readonly record struct Delivery(SubjectId Subject, double Mb);

/// <summary>Outcome of one step for one vessel. Nothing is credited until it is committed to the campaign.</summary>
public sealed record VesselStepResult(ImmutableArray<KeyValuePair<PartKey, EquipmentState>> Equipment,
    ImmutableArray<Delivery> Deliveries);

/// <summary>
/// Advances the science equipment of one vessel over an interval of universe time.
/// <para>
/// Order within a step: the antennas first send what the drives hold, then the scanners sweep, the laboratories
/// analyse samples into files and each instrument collects. New files go straight out through whatever antenna time
/// is left and only the rest is stored, so a small drive does not throttle an experiment while the link keeps up — at
/// any step length. Samples are stored only. Data and credit are always proportional to energy actually supplied,
/// never to energy requested.
/// </para>
/// </summary>
public static partial class VesselSimulation
{
    /// <summary>Data amounts at or below this are treated as zero, so finite experiments terminate.</summary>
    public const double DataEpsilon = 1e-9;

    /// <summary>A supply within this relative shortfall of the request counts as complete (native storage is single precision).</summary>
    private const double FullSupplyTolerance = 1e-9;

    public static VesselStepResult Step(CampaignContent content, CampaignState campaign,
        IEnumerable<KeyValuePair<PartKey, EquipmentState>> vesselEquipment, VesselConditions conditions,
        double seconds, IPowerSource power)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        var parts = vesselEquipment.OrderBy(p => p.Key).ToArray();
        if (seconds == 0 || parts.Length == 0) return new([.. parts], []);

        var run = new Run(content, campaign, parts, conditions, seconds, power);
        run.SendStored();
        run.Scan();
        run.Analyse();
        run.Collect();
        return run.Finish();
    }

    /// <summary>
    /// Data of a subject still worth collecting anywhere: its uncredited share, less what already sits on
    /// any drive in the campaign.
    /// </summary>
    public static double RemainingToCollect(CampaignContent content, CampaignState campaign, SubjectId subject)
    {
        double stored = 0;
        foreach (var equipment in campaign.Equipment.Values) stored += equipment.Stored(subject);
        return Math.Max(0, Uncredited(content, campaign, subject) - stored);
    }

    /// <summary>Megabytes of a subject that would still earn science if delivered now.</summary>
    public static double Uncredited(CampaignContent content, CampaignState campaign, SubjectId subject)
    {
        double share = 1 - campaign.Credited(subject) / content.SubjectValue(subject);
        return content.Experiment(subject.ExperimentId).DataMb * Math.Clamp(share, 0, 1);
    }

    /// <summary>Megabytes of files (analysed samples among them) or of samples on a part's drive.</summary>
    public static double Stored(CampaignContent content, EquipmentState state, bool samples)
    {
        double total = 0;
        foreach (var entry in state.Drive)
            if (content.Experiment(entry.Key.ExperimentId).IsSample == samples) total += entry.Value;
        if (!samples) foreach (double mb in state.Analysed.Values) total += mb;
        return total;
    }

    /// <summary>
    /// Why an experiment cannot run on this vessel wherever it is, or null: a crewed one with nobody aboard, or one
    /// whose building is not yet at the level it needs (only where buildings limit anything).
    /// </summary>
    public static CollectionStatus? Barred(CampaignState campaign, ExperimentDefinition experiment, VesselConditions conditions) =>
        experiment.Crewed && conditions.Aboard.Count == 0 ? CollectionStatus.NoCrew
        : experiment.Needs is { } need && campaign.Mode != CampaignMode.Sandbox && campaign.Options.FacilityLimits
          && campaign.FacilityLevel(need.Facility) < need.Level ? CollectionStatus.Locked
        : null;

    private sealed partial class Run
    {
        private readonly CampaignContent content;
        private readonly CampaignState campaign;
        private readonly VesselConditions conditions;
        private readonly double seconds;
        private readonly IPowerSource power;
        private readonly PartKey[] keys;
        private readonly EquipmentState[] states;
        private readonly EquipmentDefinition?[] definitions;
        private readonly SortedDictionary<SubjectId, double> delivered = [];
        private readonly Dictionary<SubjectId, double> storedElsewhere = [];

        private readonly List<int> antennas = [];
        private readonly LinkQuality link;
        /// <summary>Megabytes the antennas can still send in this step.</summary>
        private double budget;
        private double activeSeconds, sentMb;
        private bool antennaStarved;

        internal Run(CampaignContent content, CampaignState campaign, KeyValuePair<PartKey, EquipmentState>[] parts,
            VesselConditions conditions, double seconds, IPowerSource power)
        {
            this.content = content;
            this.campaign = campaign;
            this.conditions = conditions;
            this.seconds = seconds;
            this.power = power;
            keys = Array.ConvertAll(parts, p => p.Key);
            states = Array.ConvertAll(parts, p => p.Value);
            definitions = Array.ConvertAll(states, s => content.TryEquipment(s.PartId, out var d) ? d : null);

            for (int i = 0; i < states.Length; i++)
                if (definitions[i]?.Transmitter is not null && states[i].TransmitterEnabled) antennas.Add(i);
            link = LinkRules.Quality(CampaignRules.Link(campaign, content), [.. antennas.Select(i => definitions[i]!.Transmitter!)], conditions.Link);
            budget = link.Connected ? link.MbPerSecond * seconds : 0;
        }

        internal void SendStored()
        {
            if (budget <= DataEpsilon) return;
            var files = new List<(double SciencePerMb, int Part, SubjectId Subject, double Mb, bool Analysed)>();
            void Add(int part, SubjectId subject, double mb, bool analysed)
            {
                // Data of a subject that is already fully credited earns nothing: it goes last.
                double value = content.SubjectValue(subject);
                files.Add((campaign.Credited(subject) < value ? value / content.Experiment(subject.ExperimentId).DataMb : 0, part, subject, mb, analysed));
            }
            for (int i = 0; i < states.Length; i++)
            {
                foreach (var entry in states[i].Drive)
                    if (!content.Experiment(entry.Key.ExperimentId).IsSample) Add(i, entry.Key, entry.Value, false);
                foreach (var entry in states[i].Analysed) Add(i, entry.Key, entry.Value, true);
            }
            double stored = files.Sum(f => f.Mb);
            if (stored <= DataEpsilon) return;

            double left = UseAntennas(Math.Min(budget, stored));
            // Most valuable data first; then a fixed order so results never depend on enumeration.
            files.Sort((a, b) => b.SciencePerMb != a.SciencePerMb ? b.SciencePerMb.CompareTo(a.SciencePerMb)
                : a.Part != b.Part ? a.Part.CompareTo(b.Part) : a.Subject != b.Subject ? a.Subject.CompareTo(b.Subject)
                : a.Analysed.CompareTo(b.Analysed));
            foreach (var file in files)
            {
                if (left <= DataEpsilon) break;
                // Do not leave unsendable dust behind: a near-complete file is sent whole.
                double take = file.Mb - left <= DataEpsilon ? file.Mb : left;
                var state = states[file.Part];
                var held = file.Analysed ? state.Analysed : state.Drive;
                held = take >= file.Mb ? held.Remove(file.Subject) : held.SetItem(file.Subject, file.Mb - take);
                states[file.Part] = file.Analysed ? state with { Analysed = held } : state with { Drive = held };
                Deliver(file.Subject, take);
                left -= take;
            }
        }

        internal void Collect()
        {
            for (int i = 0; i < states.Length; i++)
                foreach (string experimentId in states[i].Instruments.Keys)
                {
                    var instrument = states[i].Instruments[experimentId];
                    var updated = CollectOne(i, content.Experiment(experimentId), instrument);
                    if (updated != instrument)
                        states[i] = states[i] with { Instruments = states[i].Instruments.SetItem(experimentId, updated) };
                }
        }

        private InstrumentState CollectOne(int part, ExperimentDefinition experiment, InstrumentState instrument)
        {
            if (!instrument.Enabled) return instrument with { Status = CollectionStatus.Stopped };
            if (Barred(campaign, experiment, conditions) is { } barred) return instrument with { Status = barred };
            if (content.SubjectFor(experiment, conditions, out var obstacle) is not { } subject)
                return instrument with { Status = obstacle };

            double remaining = VesselSimulation.Uncredited(content, campaign, subject) - StoredAnywhere(subject)
                               - delivered.GetValueOrDefault(subject);
            if (remaining <= DataEpsilon) return instrument with { Status = CollectionStatus.SubjectComplete };
            // A gathered sample comes from the place itself: only a carried one runs out.
            double material = experiment.SampleRuns > 0
                ? experiment.SampleRuns * experiment.DataMb - instrument.SampleUsedMb : double.PositiveInfinity;
            if (material <= DataEpsilon) return instrument with { Status = CollectionStatus.Depleted };

            var drives = DrivesFor(part);
            double space = 0;
            foreach (int d in drives) space += Free(d, experiment.IsSample);
            double outlet = experiment.IsSample ? 0 : budget;
            if (space + outlet <= DataEpsilon) return instrument with { Status = CollectionStatus.DriveFull };

            double rate = experiment.MbPerSecond;
            double wanted = Math.Min(Math.Min(rate * seconds, remaining), material);
            // Storage full means storage held the instrument back, not that it happened to keep up exactly.
            bool roomLimited = space + outlet < wanted - DataEpsilon;
            double planned = Math.Min(wanted, space + outlet);
            // Antenna time for the share that goes straight out is bought first: if the antennas turn out to
            // be short of power, the instrument produces no more than the drives can take instead.
            double direct = Math.Min(planned, outlet);
            if (direct > DataEpsilon) direct = UseAntennas(direct);
            else direct = 0;
            planned = Math.Min(planned, space + direct);
            if (planned <= DataEpsilon) return instrument with { Status = CollectionStatus.DriveFull };

            double requested = content.Joules(experiment.EcPerSecond) * planned / rate;
            double supplied = Supply(part, requested);
            double collected = planned * SuppliedFraction(supplied, requested);
            if (collected <= DataEpsilon) return instrument with { Status = CollectionStatus.NoPower };

            double sent = Math.Min(collected, direct);
            if (sent > DataEpsilon) Deliver(subject, sent);
            else sent = 0;
            double toStore = collected - sent;
            foreach (int d in drives)
            {
                if (toStore <= DataEpsilon) break;
                double put = Math.Min(toStore, Free(d, experiment.IsSample));
                if (put <= 0) continue;
                states[d] = states[d] with { Drive = states[d].Drive.SetItem(subject, states[d].Drive.GetValueOrDefault(subject) + put) };
                toStore -= put;
            }
            states[part] = states[part] with { CollectedMb = states[part].CollectedMb + collected };

            return instrument with
            {
                SampleUsedMb = experiment.SampleRuns > 0 ? instrument.SampleUsedMb + collected : instrument.SampleUsedMb,
                Status = remaining - collected <= DataEpsilon ? CollectionStatus.SubjectComplete
                    : material - collected <= DataEpsilon ? CollectionStatus.Depleted
                    : roomLimited ? CollectionStatus.DriveFull
                    : CollectionStatus.Running
            };
        }

        /// <summary>
        /// Each laboratory with a researcher in its part turns the vessel's samples into files, the most science a
        /// megabyte first and only those whose subject still earns something. New files go out through what antenna
        /// time is left, the rest onto the laboratory's own drive.
        /// </summary>
        internal void Analyse()
        {
            for (int i = 0; i < states.Length; i++)
                if (definitions[i]?.Lab is { } lab)
                {
                    var status = AnalyseFor(i, lab); // first: it changes this part's state
                    states[i] = states[i] with { Lab = status };
                }
        }

        private LabStatus AnalyseFor(int lab, LabDefinition definition)
        {
            var waiting = new List<(double SciencePerMb, int Part, SubjectId Subject)>();
            for (int i = 0; i < states.Length; i++)
                foreach (var (subject, mb) in states[i].Drive)
                {
                    var experiment = content.Experiment(subject.ExperimentId);
                    double value = content.SubjectValue(subject);
                    if (experiment.IsSample && mb > DataEpsilon && campaign.Credited(subject) < value)
                        waiting.Add((value / experiment.DataMb, i, subject));
                }
            if (waiting.Count == 0) return LabStatus.Idle;
            var levels = conditions.Aboard.Where(c => c.Part == keys[lab] && c.Trait == definition.Researcher).Select(c => c.Level).ToList();
            if (levels.Count == 0) return LabStatus.NoResearcher;
            waiting.Sort((a, b) => b.SciencePerMb != a.SciencePerMb ? b.SciencePerMb.CompareTo(a.SciencePerMb)
                : a.Part != b.Part ? a.Part.CompareTo(b.Part) : a.Subject.CompareTo(b.Subject));

            double rate = definition.Rate(levels), time = seconds;
            foreach (var (_, part, subject) in waiting)
            {
                double held = states[part].Drive[subject], room = Free(lab, samples: false);
                double wanted = Math.Min(held, rate * time);
                double planned = Math.Min(wanted, room + budget);
                double direct = Math.Min(planned, budget);
                direct = direct > DataEpsilon ? UseAntennas(direct) : 0;
                planned = Math.Min(planned, room + direct);
                if (planned <= DataEpsilon) return LabStatus.NoRoom;
                bool roomLimited = planned < wanted - DataEpsilon;

                double requested = content.Joules(definition.EcPerSecond) * planned / rate;
                double done = planned * SuppliedFraction(Supply(lab, requested), requested);
                if (done <= DataEpsilon) return LabStatus.NoPower;
                // Do not leave unanalysable dust behind: a near-finished sample is done whole.
                if (held - done <= DataEpsilon) done = held;
                states[part] = states[part] with
                {
                    Drive = done >= held ? states[part].Drive.Remove(subject) : states[part].Drive.SetItem(subject, held - done)
                };
                double sent = Math.Min(done, direct);
                if (sent > DataEpsilon) Deliver(subject, sent);
                else sent = 0;
                if (done - sent > 0)
                    states[lab] = states[lab] with { Analysed = states[lab].Analysed.SetItem(subject, states[lab].Analysed.GetValueOrDefault(subject) + done - sent) };
                if (done < planned * (1 - FullSupplyTolerance)) return LabStatus.NoPower;
                if (roomLimited) return LabStatus.NoRoom;
                time -= done / rate;
                if (time <= 1e-12) break;
            }
            return LabStatus.Analysing;
        }

        internal VesselStepResult Finish()
        {
            double rateTotal = antennas.Sum(i => definitions[i]!.Transmitter!.MbPerSecond);
            double idleSeconds = Math.Max(0, seconds - activeSeconds);
            for (int i = 0; i < states.Length; i++)
            {
                if (definitions[i]?.Transmitter is not { } transmitter) continue;
                if (!states[i].TransmitterEnabled)
                {
                    states[i] = states[i] with { Transmission = TransmissionStatus.Disabled };
                    continue;
                }
                // A switched-on antenna keeps drawing a little whenever it is not sending.
                Supply(i, content.Joules(transmitter.EcPerSecond * content.Link.IdleEcFactor) * idleSeconds);
                states[i] = states[i] with
                {
                    Transmission = !link.Connected ? link.Status
                        : sentMb > 0 ? TransmissionStatus.Sending
                        : antennaStarved ? TransmissionStatus.NoPower
                        : TransmissionStatus.NoData,
                    TransmittedMb = states[i].TransmittedMb + sentMb * transmitter.MbPerSecond / rateTotal
                };
            }

            var equipment = ImmutableArray.CreateBuilder<KeyValuePair<PartKey, EquipmentState>>(states.Length);
            for (int i = 0; i < states.Length; i++) equipment.Add(new(keys[i], states[i]));
            return new(equipment.MoveToImmutable(), [.. delivered.Select(d => new Delivery(d.Key, d.Value))]);
        }

        /// <summary>
        /// Spends antenna time on <paramref name="mb"/> megabytes and returns how much of it the antennas
        /// were actually powered to send. The time is used up either way.
        /// </summary>
        private double UseAntennas(double mb)
        {
            double time = mb / link.MbPerSecond;
            budget -= mb;
            activeSeconds += time;
            double requested = 0, supplied = 0;
            foreach (int i in antennas)
            {
                double joules = content.Joules(definitions[i]!.Transmitter!.EcPerSecond * content.Link.ActiveEcFactor) * time;
                requested += joules;
                supplied += Supply(i, joules);
            }
            double powered = mb * SuppliedFraction(supplied, requested);
            if (powered <= DataEpsilon)
            {
                antennaStarved = true;
                return 0;
            }
            return powered;
        }

        private void Deliver(SubjectId subject, double mb)
        {
            delivered[subject] = delivered.GetValueOrDefault(subject) + mb;
            sentMb += mb;
        }

        /// <summary>
        /// The drives an instrument on this part may write to, in the order they are filled: its own part's
        /// drive, then (unless that one is private) the vessel's other shared drives in part order.
        /// </summary>
        private List<int> DrivesFor(int part)
        {
            var result = new List<int>();
            if (definitions[part]?.Drive is not null) result.Add(part);
            if (definitions[part]?.Drive is { Private: true }) return result;
            for (int i = 0; i < states.Length; i++)
                if (i != part && definitions[i]?.Drive is { Private: false }) result.Add(i);
            return result;
        }

        private double Free(int part, bool samples)
        {
            var (data, sampleMb) = definitions[part]!.Drive!.Capacity(campaign.UnlockedNodes, campaign.Mode);
            return Math.Max(0, (samples ? sampleMb : data) - VesselSimulation.Stored(content, states[part], samples));
        }

        /// <summary>Data of a subject on this vessel's drives now plus, as last published, on every other vessel's.</summary>
        private double StoredAnywhere(SubjectId subject)
        {
            if (!storedElsewhere.TryGetValue(subject, out double elsewhere))
            {
                foreach (var other in campaign.Equipment)
                    if (Array.BinarySearch(keys, other.Key) < 0) elsewhere += other.Value.Stored(subject);
                storedElsewhere[subject] = elsewhere;
            }
            double here = 0;
            foreach (var state in states) here += state.Stored(subject);
            return here + elsewhere;
        }

        private double Supply(int part, double requested)
        {
            if (requested <= 0) return 0;
            double supplied = power.Draw(keys[part], requested);
            if (!double.IsFinite(supplied) || supplied < 0)
                throw new InvalidOperationException("Power source returned an invalid supplied energy.");
            states[part] = states[part] with { EnergyConsumedJoules = states[part].EnergyConsumedJoules + supplied };
            return supplied;
        }
    }

    private static double SuppliedFraction(double supplied, double requested) =>
        requested <= 0 ? 1 : supplied >= requested * (1 - FullSupplyTolerance) ? 1 : supplied / requested;
}

/// <summary>
/// How finely a step must be cut while science equipment draws power on a vessel that also generates it.
/// The game applies generation, then consumption, once per step; a step much longer than the battery can
/// buffer would clip generation against a full battery or starve consumers that real time would have fed.
/// </summary>
public static class PowerStepPolicy
{
    /// <summary>Largest share of battery capacity the total demand may move in one step.</summary>
    public const double CapacityFractionPerStep = 0.005;
    public const double MinimumStepSeconds = 0.01;

    public static double MaxStepSeconds(double batteryCapacityJoules, double totalDemandWatts)
    {
        if (!(batteryCapacityJoules > 0) || !(totalDemandWatts > 0)) return double.PositiveInfinity;
        return Math.Max(MinimumStepSeconds, batteryCapacityJoules * CapacityFractionPerStep / totalDemandWatts);
    }
}
