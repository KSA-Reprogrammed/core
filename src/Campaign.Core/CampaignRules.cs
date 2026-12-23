using Campaign.Core.Strategies;
using System.Collections.Immutable;

namespace Campaign.Core;

/// <summary>Result of a player command: the new state, or the unchanged state with the reason it was refused.</summary>
public readonly record struct Outcome(CampaignState State, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>Where a node stands. <c>Open</c>: an empty node (nothing to research) whose prerequisites are met.</summary>
public enum NodeStatus { Purchased, Available, MissingPrerequisite, InsufficientScience, Open }

/// <summary>
/// What stops a launch. A part: locked behind <see cref="RequiredNode"/>, or unknown to the campaign when that is
/// null. Or the whole craft, too much for a building of the space center: <see cref="Limit"/> then says what, and
/// there is no part.
/// </summary>
/// <param name="Title">The refusal's heading, as KSP's pre-flight dialog words it; "" for a part.</param>
public sealed record LaunchProblem(string PartId, TechNode? RequiredNode, string? Limit = null, string Title = "");

/// <summary>Every campaign state transition outside the per-vessel simulation step. All functions are pure.</summary>
public static class CampaignRules
{
    private const double ScienceEpsilon = 1e-9;

    /// <summary>Levels a rectangle of ground for good (Colonies/Ground.cs).</summary>
    public static Outcome Grade(CampaignState state, Colonies.GradedArea area)
    {
        if (area is not { IsValid: true }) return new(state, "That ground cannot be levelled.");
        if (state.Ground.Length >= Colonies.GradedArea.Most) return new(state, $"No more than {Colonies.GradedArea.Most} pieces of ground can be levelled.");
        return new(state with { Ground = state.Ground.Add(area) }, null);
    }

    /// <summary>Plants a flag where a character stands; its name is trimmed and cut to length.</summary>
    public static Outcome PlantFlag(CampaignState state, PlantedFlag flag)
    {
        string name = (flag.Name ?? "").Trim();
        flag = flag with { Name = name.Length <= CareerOptions.LongestName ? name : name[..CareerOptions.LongestName] };
        if (!flag.IsValid) return new(state, "That flag cannot be planted there.");
        if (state.Flags.Length >= PlantedFlag.Most) return new(state, $"No more than {PlantedFlag.Most} flags.");
        return new(state with { Flags = state.Flags.Add(flag) }, null);
    }

    /// <summary>
    /// Changes the agency's flag, as KSP's flag pole does: free, in a career or a sandbox alike. Flags already planted
    /// keep the picture they were planted with; the next one takes the new one.
    /// </summary>
    public static Outcome SetFlag(CampaignState state, string flag)
    {
        string id = (flag ?? "").Trim();
        if (id.Length == 0 || id.Length > CareerOptions.LongestName) return new(state, "That is not a flag.");
        return new(state with { Options = state.Options with { Flag = id } }, null);
    }

    /// <summary>
    /// Publishes one vessel step: drives lose what was delivered and the award ledger gains it in the same
    /// transition. Credit is capped per subject across all vessels, so re-sent or repeated data earns nothing extra.
    /// </summary>
    public static CampaignState Commit(CampaignState state, CampaignContent content, VesselStepResult result,
        double universeSeconds)
    {
        // A step computed before the vessel was recovered describes data that has since been credited and
        // removed: none of it may be applied, or the same data would count twice.
        foreach (var part in result.Equipment)
            if (state.Equipment.TryGetValue(part.Key, out var now) && now.DriveResets != part.Value.DriveResets)
                return state with { UniverseSeconds = Math.Max(state.UniverseSeconds, universeSeconds) };

        var equipment = state.Equipment.ToBuilder();
        foreach (var part in result.Equipment)
        {
            // A part destroyed or replaced since the step was computed is left as it is now.
            if (!equipment.TryGetValue(part.Key, out var current) || current.PartId != part.Value.PartId) continue;
            // The step was computed from an earlier snapshot. Switches and slot choices belong to the player,
            // so a command issued meanwhile wins; everything else belongs to the simulation.
            var instruments = current.Instruments.ToBuilder();
            foreach (var (id, mine) in current.Instruments)
                if (part.Value.Instruments.TryGetValue(id, out var stepped))
                    instruments[id] = stepped with
                    {
                        Enabled = mine.Enabled,
                        Status = mine.Enabled ? stepped.Status : CollectionStatus.Stopped
                    };
            equipment[part.Key] = part.Value with
            {
                Instruments = instruments.ToImmutable(),
                Setups = current.Setups,
                TransmitterEnabled = current.TransmitterEnabled,
                Transmission = current.TransmitterEnabled ? part.Value.Transmission : TransmissionStatus.Disabled,
                ScannerEnabled = current.ScannerEnabled,
                Scan = current.ScannerEnabled ? part.Value.Scan : Observation.ScanStatus.Off
            };
        }

        return Earn(state, content, result.Deliveries, Reason.ScienceTransmission) with
        {
            Equipment = equipment.ToImmutable(),
            UniverseSeconds = Math.Max(state.UniverseSeconds, universeSeconds)
        };
    }

    /// <summary>
    /// Credits delivered data as science. It pays no funds, as in KSP: those come from contracts and milestones.
    /// </summary>
    private static CampaignState Earn(CampaignState state, CampaignContent content, IEnumerable<Delivery> deliveries, Reason reason)
    {
        var ledger = state.CreditedScience.ToBuilder();
        double science = 0;
        foreach (var delivery in deliveries)
        {
            if (!double.IsFinite(delivery.Mb) || delivery.Mb < 0) throw new InvalidOperationException("Invalid delivery.");
            if (!content.TryExperiment(delivery.Subject.ExperimentId, out var experiment))
                throw new InvalidOperationException($"Delivery for unknown experiment '{delivery.Subject.ExperimentId}'.");
            double cap = content.SubjectValue(delivery.Subject);
            double before = ledger.GetValueOrDefault(delivery.Subject);
            double after = Math.Min(cap, before + delivery.Mb / experiment.DataMb * cap);
            // Snap to the exact cap so a fully delivered subject reads as complete.
            if (cap - after <= ScienceEpsilon) after = cap;
            if (after <= before) continue;
            ledger[delivery.Subject] = after;
            science += after - before;
        }
        if (science <= 0) return state;
        var gain = StrategyRules.Modified(state, content, reason, new(0, science, 0));
        double extra = gain.Science - science;
        return state with
        {
            CreditedScience = ledger.ToImmutable(),
            Funds = state.Funds + gain.Funds,
            Reputation = content.Economy.Standing(state.Reputation, gain.Reputation),
            ScienceBonus = state.ScienceBonus + Math.Max(extra, 0),
            ScienceSpent = state.ScienceSpent + Math.Max(-extra, 0)
        };
    }

    /// <summary>
    /// Reconciles campaign equipment with the parts that physically exist. New parts start with empty
    /// drives; parts that no longer exist take their undelivered data with them. Earned science is untouched.
    /// Returns the same instance when nothing changed.
    /// </summary>
    public static CampaignState SyncEquipment(CampaignState state, CampaignContent content,
        IReadOnlyDictionary<PartKey, string> liveParts)
    {
        ImmutableSortedDictionary<PartKey, EquipmentState>.Builder? builder = null;
        foreach (var existing in state.Equipment)
            if (!liveParts.TryGetValue(existing.Key, out string? partId) || partId != existing.Value.PartId)
                (builder ??= state.Equipment.ToBuilder()).Remove(existing.Key);
        foreach (var live in liveParts)
            if (content.TryEquipment(live.Value, out var definition)
                && !(state.Equipment.TryGetValue(live.Key, out var known) && known.PartId == live.Value))
                (builder ??= state.Equipment.ToBuilder())[live.Key] = NewEquipment(state, content, definition);
        return builder is null ? state : state with { Equipment = builder.ToImmutable() };
    }

    /// <summary>
    /// A part as it comes out of the factory: experiments off, antenna on, and its first slot holding the
    /// first experiment research already allows, so a bare probe core can do something.
    /// </summary>
    public static EquipmentState NewEquipment(CampaignState state, CampaignContent content, EquipmentDefinition definition)
    {
        var instruments = EquipmentState.NoInstruments.ToBuilder();
        foreach (string id in definition.Experiments ?? []) instruments[id] = new InstrumentState();
        var setups = ImmutableArray<string>.Empty;
        if (definition.Slots is { } slots)
        {
            var filled = new string[CampaignContent.SlotCount(slots, state.UnlockedNodes, state.Mode)];
            Array.Fill(filled, "");
            if (content.Group(slots.Group).Setups.FirstOrDefault(s => SetupAvailable(state, s)) is { } first)
            {
                filled[0] = first.ExperimentId;
                instruments[first.ExperimentId] = new InstrumentState();
            }
            setups = [.. filled];
        }
        return new EquipmentState
        {
            PartId = definition.PartId,
            Instruments = instruments.ToImmutable(),
            Setups = setups,
            TransmitterEnabled = definition.Transmitter is not null
        };
    }

    public static bool SetupAvailable(CampaignState state, SetupDefinition setup) =>
        state.Mode == CampaignMode.Sandbox || state.UnlockedNodes.Contains(setup.Node);

    public static Outcome SetInstrumentEnabled(CampaignState state, PartKey part, string experimentId, bool enabled)
    {
        if (!state.Equipment.TryGetValue(part, out var equipment)) return new(state, "That part no longer exists.");
        if (!equipment.Instruments.TryGetValue(experimentId, out var instrument))
            return new(state, "That part does not carry that experiment.");
        if (instrument.Enabled == enabled) return new(state, null);
        var updated = instrument with { Enabled = enabled, Status = enabled ? instrument.Status : CollectionStatus.Stopped };
        return new(state with { Equipment = state.Equipment.SetItem(part,
            equipment with { Instruments = equipment.Instruments.SetItem(experimentId, updated) }) }, null);
    }

    public static Outcome SetTransmitterEnabled(CampaignState state, CampaignContent content, PartKey part, bool enabled)
    {
        if (!state.Equipment.TryGetValue(part, out var equipment)) return new(state, "That part no longer exists.");
        if (!content.TryEquipment(equipment.PartId, out var definition) || definition.Transmitter is null)
            return new(state, "That part carries no transmitter.");
        if (equipment.TransmitterEnabled == enabled) return new(state, null);
        return new(state with { Equipment = state.Equipment.SetItem(part, equipment with
            { TransmitterEnabled = enabled, Transmission = enabled ? equipment.Transmission : TransmissionStatus.Disabled }) }, null);
    }

    /// <summary>True where instruments may be swapped and vessels recovered: on the ground or water of the home body.</summary>
    public static bool AtHome(CampaignContent content, VesselConditions conditions) =>
        conditions.Contact != Contact.None && conditions.Body.Id == content.HomeBody;

    /// <summary>
    /// Puts an experiment in a slot (an empty id empties it). Allowed before departure only: on the ground at
    /// the home body, or anywhere in sandbox.
    /// </summary>
    public static Outcome SetSetup(CampaignState state, CampaignContent content, PartKey part, int slot,
        string experimentId, VesselConditions conditions)
    {
        if (!state.Equipment.TryGetValue(part, out var equipment)) return new(state, "That part no longer exists.");
        if (!content.TryEquipment(equipment.PartId, out var definition) || definition.Slots is not { } slots)
            return new(state, "That part has no configurable slot.");
        int count = CampaignContent.SlotCount(slots, state.UnlockedNodes, state.Mode);
        if (slot < 0 || slot >= count) return new(state, "That slot is not available on this part.");
        if (state.Mode != CampaignMode.Sandbox && !AtHome(content, conditions))
            return new(state, $"Instruments can only be changed on the ground at {content.HomeBody}.");

        var setups = equipment.Setups.ToBuilder();
        while (setups.Count < count) setups.Add("");
        string previous = setups[slot];
        if (previous == experimentId) return new(state, null);
        if (experimentId.Length > 0)
        {
            if (content.Group(slots.Group).Setups.FirstOrDefault(s => s.ExperimentId == experimentId) is not { } setup)
                return new(state, "That experiment does not fit this part.");
            if (!SetupAvailable(state, setup))
                return new(state, $"{content.Experiment(experimentId).Title} needs \"{content.Node(setup.Node).Title}\" researched first.");
            if (setups.Contains(experimentId)) return new(state, "That experiment is already installed in another slot.");
        }
        setups[slot] = experimentId;
        var instruments = equipment.Instruments;
        if (previous.Length > 0) instruments = instruments.Remove(previous);
        if (experimentId.Length > 0) instruments = instruments.SetItem(experimentId, new InstrumentState());
        return new(state with { Equipment = state.Equipment.SetItem(part,
            equipment with { Setups = setups.ToImmutable(), Instruments = instruments }) }, null);
    }

    /// <summary>Funds a tonne of propellant costs, whatever it is: about KSP's liquid fuel and oxidizer mix.</summary>
    public const double FundsPerPropellantTonne = 90;

    /// <summary>What a craft is worth: its parts at their price, and the propellant in its tanks by mass.</summary>
    public static double VesselValue(double partsCost, double propellantTonnes) =>
        Math.Round(Math.Max(partsCost, 0) + Math.Max(propellantTonnes, 0) * FundsPerPropellantTonne);

    /// <summary>Takes the price of a craft as it leaves for the pad. Free in sandbox; refused when the funds are short.</summary>
    public static Outcome PayForLaunch(CampaignState state, CampaignContent content, double cost)
    {
        if (state.Mode == CampaignMode.Sandbox || cost <= 0) return new(state, null);
        var bill = Bill(state, content, Reason.VesselRollout, cost);
        if (state.Funds + ScienceEpsilon < -bill.Funds)
            return new(state, $"Launch refused: this craft costs {-bill.Funds:N0} funds; {state.Funds:N0} available.");
        return new(StrategyRules.Add(state, content, bill), null);
    }

    /// <summary>A price once the strategies in force have had their say: the funds to pay, whole and never a gain, and what else they make of it.</summary>
    private static Tally Bill(CampaignState state, CampaignContent content, Reason reason, double price)
    {
        if (state.Strategies.IsEmpty) return new(-price);
        var bill = StrategyRules.Modified(state, content, reason, new(-price));
        return bill with { Funds = -Math.Round(Math.Max(-bill.Funds, 0)) };
    }

    /// <summary>What a craft worth this much costs to launch, once the strategies in force have had their say.</summary>
    public static double LaunchCost(CampaignState state, CampaignContent content, double value) =>
        -Bill(state, content, Reason.VesselRollout, value).Funds;

    public const double FullRecoveryMeters = 10_000, NearRecoveryShare = 0.9, FarRecoveryShare = 0.4;

    /// <summary>
    /// The share of a vessel's value its recovery pays back. All of it for one that never left the pad, or that
    /// came down within sight of a launch site; from there it falls evenly with distance, down to its least a
    /// quarter of the way round the body and beyond. Unlike KSP's, the worst landing still pays a fair part.
    /// </summary>
    public static double RecoveryShare(double distanceMeters, double bodyRadiusMeters, bool launched,
        double nearShare = NearRecoveryShare, double farShare = FarRecoveryShare)
    {
        if (!launched || distanceMeters <= FullRecoveryMeters) return 1;
        double far = Math.PI * bodyRadiusMeters / 2;
        if (!(far > FullRecoveryMeters)) return farShare;
        double along = Math.Clamp((distanceMeters - FullRecoveryMeters) / (far - FullRecoveryMeters), 0, 1);
        return nearShare + (farShare - nearShare) * along;
    }

    /// <summary>The same in a career: strategies can raise the least a recovery pays and lower the most (KSP's recovery value modifiers).</summary>
    public static double RecoveryShare(CampaignState state, CampaignContent content, double distanceMeters, double bodyRadiusMeters, bool launched) =>
        RecoveryShare(distanceMeters, bodyRadiusMeters, launched,
            Math.Clamp(NearRecoveryShare + StrategyRules.ValueDelta(state, content, StrategyRules.RecoveryMaximum), 0, 1),
            Math.Clamp(FarRecoveryShare + StrategyRules.ValueDelta(state, content, StrategyRules.RecoveryMinimum), 0, 1));

    /// <summary>
    /// Recovers a vessel that is back on the home body: everything on its drives, files and samples alike,
    /// is credited as if delivered, and the drives are emptied. <paramref name="refund"/> is what the vessel
    /// itself pays back in funds (nothing in sandbox, where nothing was paid).
    /// </summary>
    public static Outcome Recover(CampaignState state, CampaignContent content, IEnumerable<PartKey> vesselParts,
        VesselConditions conditions, double refund = 0)
    {
        if (state.Mode == CampaignMode.Sandbox || !(refund > 0)) refund = 0;
        if (refund > 0)
        {
            var data = Recover(state, content, vesselParts, conditions);
            if (!data.Ok && !AtHome(content, conditions)) return data;
            return new(StrategyRules.Transact(data.State, content, Reason.VesselRecovery, new(refund)), null);
        }
        if (!AtHome(content, conditions))
            return new(state, $"A vessel can only be recovered on the ground or water at {content.HomeBody}.");
        var equipment = state.Equipment.ToBuilder();
        var deliveries = new List<Delivery>();
        foreach (var key in vesselParts)
        {
            if (!equipment.TryGetValue(key, out var part) || !part.HoldsData) continue;
            deliveries.AddRange(part.Drive.Concat(part.Analysed).Select(d => new Delivery(d.Key, d.Value)));
            equipment[key] = part with { Drive = part.Drive.Clear(), Analysed = part.Analysed.Clear(), DriveResets = part.DriveResets + 1 };
        }
        if (deliveries.Count == 0) return new(state, "Nothing to recover: the drives are empty.");
        return new(Earn(state, content, deliveries, Reason.VesselRecovery) with { Equipment = equipment.ToImmutable() }, null);
    }

    /// <summary>
    /// Moves the files and samples held by <paramref name="from"/> onto the shared drives of <paramref name="to"/>, in
    /// that order, the most science a megabyte first, as far as there is room: what a crew member carries out or in on
    /// EVA. What finds no room stays where it was. Both sides count it as a reset of their drives, so a vessel step
    /// computed before cannot bring the data back or lose it.
    /// </summary>
    public static Outcome Transfer(CampaignState state, CampaignContent content, IReadOnlyCollection<PartKey> from, IEnumerable<PartKey> to)
    {
        var equipment = state.Equipment.ToBuilder();
        var targets = to.Where(k => !from.Contains(k) && equipment.TryGetValue(k, out var e)
            && content.TryEquipment(e.PartId, out var d) && d.Drive is { Private: false }).ToList();
        var items = new List<(double SciencePerMb, PartKey Part, SubjectId Subject, double Mb, bool Analysed)>();
        // Science a megabyte of it would still earn: none past what its subject still lacks.
        double Worth(SubjectId subject, double mb) => Math.Min(mb, VesselSimulation.Uncredited(content, state, subject)) / mb
            * content.SubjectValue(subject) / content.Experiment(subject.ExperimentId).DataMb;
        foreach (var key in from)
            if (equipment.TryGetValue(key, out var part))
            {
                foreach (var (subject, mb) in part.Drive) items.Add((Worth(subject, mb), key, subject, mb, false));
                foreach (var (subject, mb) in part.Analysed) items.Add((Worth(subject, mb), key, subject, mb, true));
            }
        if (items.Count == 0) return new(state, "Nothing to move: no data there.");
        items.Sort((a, b) => b.SciencePerMb != a.SciencePerMb ? b.SciencePerMb.CompareTo(a.SciencePerMb)
            : a.Part != b.Part ? a.Part.CompareTo(b.Part) : a.Subject != b.Subject ? a.Subject.CompareTo(b.Subject) : a.Analysed.CompareTo(b.Analysed));

        var touched = new HashSet<PartKey>();
        foreach (var (_, source, subject, mb, analysed) in items)
        {
            bool sample = !analysed && content.Experiment(subject.ExperimentId).IsSample;
            double left = mb;
            foreach (var key in targets)
            {
                var target = equipment[key];
                var (data, samples) = content.TryEquipment(target.PartId, out var d) ? d.Drive!.Capacity(state.UnlockedNodes, state.Mode) : (0, 0);
                double put = Math.Min(left, (sample ? samples : data) - VesselSimulation.Stored(content, target, sample));
                if (put <= VesselSimulation.DataEpsilon) continue;
                equipment[key] = analysed ? target with { Analysed = target.Analysed.SetItem(subject, target.Analysed.GetValueOrDefault(subject) + put) }
                    : target with { Drive = target.Drive.SetItem(subject, target.Drive.GetValueOrDefault(subject) + put) };
                touched.Add(key);
                if ((left -= put) <= VesselSimulation.DataEpsilon) { left = 0; break; }
            }
            if (left >= mb) continue;
            var origin = equipment[source];
            var held = analysed ? origin.Analysed : origin.Drive;
            held = left > 0 ? held.SetItem(subject, left) : held.Remove(subject);
            equipment[source] = analysed ? origin with { Analysed = held } : origin with { Drive = held };
            touched.Add(source);
        }
        if (touched.Count == 0) return new(state, "No room there for any of it.");
        foreach (var key in touched) equipment[key] = equipment[key] with { DriveResets = equipment[key].DriveResets + 1 };
        return new(state with { Equipment = equipment.ToImmutable() }, null);
    }

    /// <summary>Readies the used sample instruments of these parts for another run: a laboratory's or a scientist's cleaning.</summary>
    public static Outcome Clean(CampaignState state, IEnumerable<PartKey> parts)
    {
        var equipment = state.Equipment.ToBuilder();
        bool cleaned = false;
        foreach (var key in parts)
            if (equipment.TryGetValue(key, out var part) && part.Instruments.Values.Any(i => i.SampleUsedMb > 0))
            {
                equipment[key] = part with
                {
                    Instruments = part.Instruments.SetItems(part.Instruments.Where(i => i.Value.SampleUsedMb > 0)
                        .Select(i => KeyValuePair.Create(i.Key, i.Value with { SampleUsedMb = 0 })))
                };
                cleaned = true;
            }
        return cleaned ? new(state with { Equipment = equipment.ToImmutable() }, null)
            : new(state, "Nothing to clean: no sample instrument has been used.");
    }

    /// <summary>What a building allows at its present level; no limit in sandbox, or for a building the content has not got.</summary>
    public static double FacilityLimitNow(CampaignState state, CampaignContent content, string facilityId) =>
        state.Mode != CampaignMode.Sandbox && state.Options.FacilityLimits && content.TryFacility(facilityId, out var facility)
            ? facility.LimitAt(state.FacilityLevel(facilityId)) : double.PositiveInfinity;

    /// <summary>
    /// How many changes of orbit ahead the tracking station follows a vessel, as in KSP: none
    /// (its orbit only, and no burn planned), some, or any number. No limit where no building limits it.
    /// </summary>
    public static double PatchesAhead(CampaignState state, CampaignContent content) =>
        content.Economy?.Facilities.FirstOrDefault(f => f.Limit == FacilityLimit.PatchesAhead) is { } facility
            ? FacilityLimitNow(state, content, facility.Id) : double.PositiveInfinity;

    /// <summary>
    /// The link as the tracking station's level makes it, as in KSP: the home antenna grows with the
    /// building. At its best where buildings limit nothing.
    /// </summary>
    public static LinkSettings Link(CampaignState state, CampaignContent content) => content.LinkAt(
        state.Mode != CampaignMode.Sandbox && state.Options.FacilityLimits && content.TrackingFacility is { } id
            ? state.FacilityLevel(id) : int.MaxValue);

    /// <summary>Burns can be planned once the tracking station follows a vessel past its present orbit (KSP: patched conics).</summary>
    public static bool FlightPlanning(CampaignState state, CampaignContent content) => PatchesAhead(state, content) > 0;

    /// <summary>Asteroids and comets are known with the tracking station at its best, as in KSP.</summary>
    public static bool SpaceObjects(CampaignState state, CampaignContent content) => double.IsPositiveInfinity(PatchesAhead(state, content));

    /// <summary>Funds a building's next level costs in this career; not a number when it has none.</summary>
    public static double UpgradeCost(CampaignState state, CampaignContent content, string facilityId)
    {
        if (!content.TryFacility(facilityId, out var facility) || state.FacilityLevel(facilityId) >= facility.Levels) return double.NaN;
        if (state.Mode == CampaignMode.Sandbox) return 0;
        double cost = facility.UpgradeCosts[state.FacilityLevel(facilityId) - 1] * state.Options.FacilityPrices;
        return Math.Round(-Bill(state, content, Reason.StructureConstruction, cost).Funds);
    }

    /// <summary>The building whose level is too low to research a node, and the level that would do; null when none stands in the way.</summary>
    public static (FacilityDefinition Facility, int Level)? FacilityNeeded(CampaignState state, CampaignContent content, TechNode node)
    {
        if (state.Mode == CampaignMode.Sandbox || !state.Options.FacilityLimits) return null;
        foreach (var facility in content.Economy.Facilities)
            if (facility.Limit == FacilityLimit.NodeScienceCost && node.ScienceCost > facility.LimitAt(state.FacilityLevel(facility.Id)))
                return (facility, facility.LevelFor(node.ScienceCost));
        return null;
    }

    /// <summary>Raises a building one level, for its price in funds. Free in sandbox.</summary>
    public static Outcome UpgradeFacility(CampaignState state, CampaignContent content, string facilityId)
    {
        if (!content.TryFacility(facilityId, out var facility)) return new(state, $"Unknown facility '{facilityId}'.");
        int level = state.FacilityLevel(facilityId);
        if (level >= facility.Levels) return new(state, $"{facility.Title} is at its highest level.");
        double cost = UpgradeCost(state, content, facilityId);
        if (state.Funds + ScienceEpsilon < cost)
            return new(state, $"{facility.Title} level {level + 1} costs {cost:N0} funds; {state.Funds:N0} available.");
        if (cost > 0)
        {
            double list = facility.UpgradeCosts[level - 1] * state.Options.FacilityPrices;
            state = StrategyRules.Add(state, content, Bill(state, content, Reason.StructureConstruction, list) with { Funds = -Math.Min(cost, state.Funds) });
        }
        return new(state with { Facilities = state.Facilities.SetItem(facilityId, level + 1) }, null);
    }

    /// <summary>Puts a building at any of its levels. Sandbox only: in a campaign levels are bought, and kept.</summary>
    public static Outcome SetFacilityLevel(CampaignState state, CampaignContent content, string facilityId, int level)
    {
        if (!content.TryFacility(facilityId, out var facility)) return new(state, $"Unknown facility '{facilityId}'.");
        if (state.Mode != CampaignMode.Sandbox) return new(state, "Buildings only change level freely in sandbox.");
        if (level < 1 || level > facility.Levels) return new(state, $"{facility.Title} has no level {level}.");
        return new(state with { Facilities = level == 1 ? state.Facilities.Remove(facilityId) : state.Facilities.SetItem(facilityId, level) }, null);
    }

    public static bool PrerequisitesMet(TechNode node, IReadOnlySet<string> unlocked) =>
        node.Prerequisites.Count == 0
        || (node.AnyPrerequisite ? node.Prerequisites.Any(unlocked.Contains) : node.Prerequisites.All(unlocked.Contains));

    public static NodeStatus Status(CampaignState state, CampaignContent content, TechNode node)
    {
        if (state.UnlockedNodes.Contains(node.Id)) return NodeStatus.Purchased;
        var researched = content.Researched(state.UnlockedNodes);
        if (!PrerequisitesMet(node, researched)) return NodeStatus.MissingPrerequisite;
        if (content.IsEmpty(node)) return NodeStatus.Open;
        return state.ScienceBalance + ScienceEpsilon >= node.ScienceCost ? NodeStatus.Available : NodeStatus.InsufficientScience;
    }

    /// <summary>A node researched, or an empty one open (see <see cref="CampaignContent.IsEmpty"/>).</summary>
    public static bool IsResearched(CampaignState state, CampaignContent content, string nodeId) =>
        content.Researched(state.UnlockedNodes).Contains(nodeId);

    public static Outcome Purchase(CampaignState state, CampaignContent content, string nodeId)
    {
        if (!content.TryNode(nodeId, out var node)) return new(state, $"Unknown research node '{nodeId}'.");
        if (state.Mode == CampaignMode.Sandbox) return new(state, "Sandbox: all equipment is already available.");
        if (content.IsEmpty(node)) return new(state, $"{node.Title} has nothing to research yet.");
        if (Status(state, content, node) == NodeStatus.Available && FacilityNeeded(state, content, node) is { } needed)
            return new(state, needed.Level > 0
                ? $"{node.Title} needs {needed.Facility.Title} at level {needed.Level}."
                : $"{node.Title} is beyond what {needed.Facility.Title} can research.");
        return Status(state, content, node) switch
        {
            NodeStatus.Purchased => new(state, $"{node.Title} is already researched."),
            NodeStatus.MissingPrerequisite => new(state, $"{node.Title} needs an earlier node first."),
            NodeStatus.InsufficientScience => new(state,
                $"{node.Title} costs {node.ScienceCost:0.#} science; {state.ScienceBalance:0.#} available."),
            _ => new(state with
            {
                ScienceSpent = state.ScienceSpent + node.ScienceCost,
                UnlockedNodes = state.UnlockedNodes.Add(node.Id)
            }, null)
        };
    }

    public static bool IsPartAvailable(CampaignState state, CampaignContent content, string partId) =>
        state.Mode == CampaignMode.Sandbox
        || (content.TryNodeForPart(partId, out var node) && state.UnlockedNodes.Contains(node.Id));

    /// <summary>
    /// The largest craft a pad or runway takes, metres across and tall, as in KSP, by how far up its
    /// levels the building is: 15 by 20, 20 by 28, 28 by 36, 36 by 50, then any size. No limit where none apply.
    /// </summary>
    public static (double Across, double Tall) SizeLimit(CampaignState state, CampaignContent content, string pad)
    {
        if (state.Mode == CampaignMode.Sandbox || !state.Options.FacilityLimits || !content.TryFacility(pad, out var facility)) return (double.PositiveInfinity, double.PositiveInfinity);
        double level = facility.Levels > 1 ? (state.FacilityLevel(pad) - 1) / (double)(facility.Levels - 1) : 1;
        return level switch { < 0.2 => (15, 20), < 0.4 => (20, 28), < 0.6 => (28, 36), < 0.8 => (36, 50), _ => (double.PositiveInfinity, double.PositiveInfinity) };
    }

    /// <summary>
    /// What prevents a craft from launching: the craft as a whole first (too many parts for the hall it was built
    /// in, too heavy for where it launches from), then its parts, each listed once. Empty means the launch is
    /// allowed. In campaign mode a part the content does not map is refused rather than assumed harmless.
    /// </summary>
    public static IReadOnlyList<LaunchProblem> CheckLaunch(CampaignState state, CampaignContent content,
        IEnumerable<string> partIds, double massTonnes = 0, string hall = "vab", string pad = "launchpad", double across = 0, double tall = 0)
    {
        if (state.Mode == CampaignMode.Sandbox) return [];
        var problems = new List<LaunchProblem>();
        var parts = partIds as IReadOnlyCollection<string> ?? [.. partIds];
        if (content.TryFacility(hall, out var built) && built.Limit == FacilityLimit.PartCount
            && FacilityLimitNow(state, content, hall) is var most && parts.Count > most)
            problems.Add(new("", null, $"{parts.Count} parts, and {built.Title} at level {state.FacilityLevel(hall)} takes {most:0}.", "Too many parts!"));
        if (SizeLimit(state, content, pad) is var (widest, tallest) && (across > widest || tall > tallest) && content.TryFacility(pad, out var room))
            problems.Add(new("", null, $"{across:0.#} m across and {tall:0.#} m tall, and {room.Title} at level {state.FacilityLevel(pad)} takes {widest:0} m by {tallest:0} m.",
                $"Craft is too large for {room.Title}!"));
        if (content.TryFacility(pad, out var from) && from.Limit == FacilityLimit.LaunchMassTonnes
            && FacilityLimitNow(state, content, pad) is var heaviest && massTonnes > heaviest)
            problems.Add(new("", null, $"{massTonnes:0.#} t, and {from.Title} at level {state.FacilityLevel(pad)} bears {heaviest:0.#} t.", "Too heavy to launch!"));
        foreach (string id in parts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            if (!content.TryNodeForPart(id, out var node)) problems.Add(new(id, null));
            else if (!state.UnlockedNodes.Contains(node.Id)) problems.Add(new(id, node));
        return problems;
    }

    /// <summary>One-line explanation for the player. <paramref name="partName"/> maps a part id to its display name.</summary>
    public static string Describe(IReadOnlyList<LaunchProblem> problems, Func<string, string>? partName = null)
    {
        if (problems.Count == 0) return "";
        var first = problems[0];
        if (first.Limit is { } limit) return $"Launch refused: {limit} Upgrade it at the space center.";
        string name = partName?.Invoke(first.PartId) ?? first.PartId;
        string text = first.RequiredNode is { } node
            ? $"Launch refused: {name} is locked. Research \"{node.Title}\" first."
            : $"Launch refused: {name} is not part of this campaign.";
        return problems.Count == 1 ? text : $"{text} ({problems.Count - 1} more part(s) also blocked.)";
    }
}
