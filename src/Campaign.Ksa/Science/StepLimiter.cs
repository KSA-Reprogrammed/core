using System.Runtime.CompilerServices;
using Brutal.Numerics;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Bounds the next simulation step for vessels whose science equipment is active, so warp cannot blur what
/// real time would have separated. The game applies a whole step of generation and then a whole step of
/// consumption, and the campaign samples sunlight, link and situation once per step; a long step would clip
/// power, credit a transmission across a link that ended, or keep collecting for a region the vessel has
/// left. Vessels with nothing switched on that could be affected are never limited, so normal play pays nothing.
/// </summary>
internal static class StepLimiter
{
    /// <summary>Step cap for active equipment on a vessel that is not coasting, where orbit prediction does not apply.</summary>
    private const double OffRailsStepSeconds = 10;

    /// <summary>While sending, the distance to home may change by at most this share of the antenna range per step.</summary>
    private const double RangeFractionPerStep = 0.001;

    internal static void Apply(CampaignState state)
    {
        if (Universe.CurrentSystem is not { } system) return;
        var content = CampaignRuntime.Content;
        double now = Universe.GetElapsedSeconds();
        foreach (var body in system.All.AsSpan())
        {
            if (body is not Vehicle vessel || vessel.IsDisposed) continue;
            EquipmentIndex.ByVessel.TryGetValue(vessel, out var parts);
            double seconds = PowerLimit(state, content, vessel, parts, now);
            if (parts is not null)
                seconds = Math.Min(seconds, Math.Min(LinkLimit(state, content, vessel, parts, now), SubjectLimit(state, content, vessel, parts, now)));
            if (double.IsFinite(seconds))
                Universe.LimitNextStep(new UniverseTime(now + Math.Max(PowerStepPolicy.MinimumStepSeconds, seconds)));
        }
    }

    /// <summary>Only matters while mod consumers or a fuel cell run on a vessel that can also generate power.</summary>
    private static double PowerLimit(CampaignState state, CampaignContent content, Vehicle vessel, EquipmentPart[]? parts, double now)
    {
        double demand = 0;
        Part? consumer = null;
        if (parts is not null)
        {
            foreach (var part in parts)
            {
                if (!state.Equipment.TryGetValue(part.Key, out var equipment)
                    || !content.TryEquipment(equipment.PartId, out var definition)) continue;
                double watts = ActiveWatts(content, definition, equipment);
                if (watts > 0) { demand += watts; consumer ??= part.Part; }
            }
        }
        var (isruWatts, isruPart) = Resources.ResourceRuntime.ActiveDemand(vessel, state);
        if (isruWatts > 0) { demand += isruWatts; consumer ??= isruPart; }
        var (wheelWatts, wheelPart) = ReactionWheels.ActiveDemand(vessel);
        if (wheelWatts > 0) { demand += wheelWatts; consumer ??= wheelPart; }

        var tree = vessel.Parts;
        bool hasPanels = tree.SolarPanels.Modules.Length > 0;
        bool hasGenerators = tree.Generators.Modules.Length > 0;
        if (!hasPanels && !hasGenerators) return double.PositiveInfinity; // Battery-only drain is linear: exact at any step.

        // A fueled fuel cell tops batteries up to 90% and rests above that, so even with native-only consumers
        // a long step must not drain past its wake threshold without giving it a chance to burn.
        Part? cellPart = null;
        bool hasFuelCell = hasGenerators && Generators.HasFueledCell(vessel, out cellPart);
        if (consumer is null && !hasFuelCell) return double.PositiveInfinity;

        foreach (var native in tree.PowerConsumers.Modules)
            if (native.IsSwitchedOn())
            {
                double w = native.Consumed.Value();
                if (w > 0) { demand += w; consumer ??= native.Parent; }
            }
        consumer ??= cellPart;
        if (demand <= 0 || consumer is null) return double.PositiveInfinity;

        bool generating = false;
        foreach (var panel in tree.SolarPanels.Modules)
            if (!tree.SolarPanels.GetState(panel).IsOccluded) { generating = true; break; }
        if (!generating)
            foreach (var generator in tree.Generators.Modules)
                if (tree.Generators.GetState(generator).Active) { generating = true; break; }

        var (capacity, charge) = NativeCircuit.Read(vessel, consumer);
        if (generating) return PowerStepPolicy.MaxStepSeconds(capacity, demand);

        // The game's own occlusion flag and the geometric prediction can disagree for a moment at the terminator;
        // a sunrise is only predicted while the geometry also says dark, otherwise steps stay fine.
        double toSunrise = !hasPanels ? double.PositiveInfinity
            : OrbitEvents.InShadow(vessel, now) && OrbitEvents.TryNextChange(vessel, "sun", t => OrbitEvents.InShadow(vessel, t), now, out double sunrise) ? sunrise - now
            : PowerStepPolicy.MaxStepSeconds(capacity, demand);
        if (hasFuelCell)
        {
            double fine = PowerStepPolicy.MaxStepSeconds(capacity, demand);
            double threshold = Generators.FullChargeFraction * capacity;
            double toWake = charge > threshold ? (charge - threshold) / demand : fine;
            return Math.Min(Math.Max(fine, toWake), toSunrise);
        }

        // Nothing charges the circuit, so it drains linearly: one step to depletion is exact, and an
        // empty circuit stays empty until sunrise. Stop exactly there rather than sampling the dark.
        double toEmpty = charge > 0 ? charge / demand : double.PositiveInfinity;
        return Math.Min(toEmpty, toSunrise);
    }

    /// <summary>
    /// While the antennas have something to send: stop exactly where the link to home begins or ends, and
    /// keep steps short enough that signal strength, sampled once per step, barely moves within one.
    /// </summary>
    private static double LinkLimit(CampaignState state, CampaignContent content, Vehicle vessel, EquipmentPart[] parts, double now)
    {
        if (state.LinkOverride != LinkOverride.None) return double.PositiveInfinity;
        var antennas = new List<TransmitterDefinition>();
        bool busy = false;
        foreach (var part in parts)
        {
            if (!state.Equipment.TryGetValue(part.Key, out var equipment)
                || !content.TryEquipment(equipment.PartId, out var definition)) continue;
            if (equipment.TransmitterEnabled && definition.Transmitter is { } transmitter) antennas.Add(transmitter);
            busy |= VesselSimulation.Stored(content, equipment, samples: false) > VesselSimulation.DataEpsilon;
            busy |= definition.Lab is not null && equipment.Lab is LabStatus.Analysing or LabStatus.NoPower;
            foreach (var (id, instrument) in equipment.Instruments)
                busy |= instrument.Enabled && !content.Experiment(id).IsSample && Producing(instrument.Status);
        }
        if (antennas.Count == 0 || !busy) return double.PositiveInfinity;
        if (vessel.Situation != Situation.Freefall) return OffRailsStepSeconds;

        double power = LinkRules.Strongest(antennas);
        // What is foreseen holds while the vessel keeps its orbit and the relays stay as they are (Relays.Stamp).
        double limit = OrbitEvents.NextCheck(vessel, "link" + power.ToString("R"), t => ConditionsMonitor.Linked(vessel, t, power), now, Relays.Stamp) - now;
        var link = ConditionsMonitor.Link(vessel, now, power);
        if (!(LinkRules.Strength(Relays.Settings, power, link) > 0)) return limit;

        // Halve the step until the distance it covers is small against the range (to home, or to the relay in use).
        double allowed = LinkRules.Range(Relays.Settings, power, link) * RangeFractionPerStep;
        double here = link.DistanceMeters;
        for (int i = 0; i < 24 && limit > PowerStepPolicy.MinimumStepSeconds
                        && Math.Abs(ConditionsMonitor.Link(vessel, now + limit, power).DistanceMeters - here) > allowed; i++)
            limit /= 2;
        return limit;
    }

    /// <summary>While an experiment is switched on, stop exactly where what it studies changes: situation, region or body.</summary>
    private static double SubjectLimit(CampaignState state, CampaignContent content, Vehicle vessel, EquipmentPart[] parts, double now)
    {
        var running = new List<ExperimentDefinition>();
        foreach (var part in parts)
            if (state.Equipment.TryGetValue(part.Key, out var equipment))
                foreach (var (id, instrument) in equipment.Instruments)
                    if (instrument.Enabled) running.Add(content.Experiment(id));
        if (running.Count == 0 || vessel.Situation.HasAnyContact()) return double.PositiveInfinity; // At rest nothing changes.
        if (vessel.Situation != Situation.Freefall) return OffRailsStepSeconds;

        int Subjects(double seconds)
        {
            var conditions = ConditionsMonitor.At(vessel, seconds);
            var hash = new HashCode();
            foreach (var experiment in running)
                hash.Add(content.SubjectFor(experiment, conditions, out var obstacle) is { } subject ? subject.GetHashCode() : (int)obstacle);
            return hash.ToHashCode();
        }
        int current = Subjects(now);
        return OrbitEvents.TryNextChange(vessel, "subject:" + string.Join(',', running.Select(e => e.Id)),
            t => Subjects(t) == current, now, out double change) ? change - now : OrbitEvents.Horizon(vessel);
    }

    private static bool Producing(CollectionStatus status) =>
        status is CollectionStatus.Stopped or CollectionStatus.Running or CollectionStatus.DriveFull or CollectionStatus.NoPower;

    /// <summary>
    /// Power the equipment would draw next step if it were supplied; zero when it is waiting on something else.
    /// The trickle an idle antenna draws is left out: it is far too small to clip against a battery.
    /// </summary>
    private static double ActiveWatts(CampaignContent content, EquipmentDefinition definition, EquipmentState state)
    {
        double watts = 0;
        foreach (var (id, instrument) in state.Instruments)
            if (instrument.Enabled && instrument.Status is CollectionStatus.Stopped or CollectionStatus.Running or CollectionStatus.NoPower)
                watts += content.Joules(content.Experiment(id).EcPerSecond);
        if (definition.Transmitter is { } transmitter && state.TransmitterEnabled
            && state.Transmission is TransmissionStatus.Sending or TransmissionStatus.NoPower)
            watts += content.Joules(transmitter.EcPerSecond * content.Link.ActiveEcFactor);
        if (definition.Scanner is { } scanner && state.ScannerEnabled && state.Scan is not Core.Observation.ScanStatus.DriveFull)
            watts += content.Joules(scanner.EcPerSecond);
        if (definition.Lab is { } lab && state.Lab is LabStatus.Analysing or LabStatus.NoPower)
            watts += content.Joules(lab.EcPerSecond);
        return watts;
    }
}

/// <summary>
/// Predicts, from published orbits, when something about a coasting vessel next changes (leaving a shadow,
/// gaining or losing its link, entering another region). Used only to choose step boundaries; generation,
/// debits and credit stay with the game and the rules.
/// </summary>
internal static class OrbitEvents
{
    private sealed record Prediction(Orbit Orbit, double Time, object? Stamp);

    /// <summary>A look ahead under way: how many samples of the orbit are done, and up to when nothing changed.</summary>
    private sealed class Scan(Orbit orbit, object? stamp, double start, double period, bool initial)
    {
        internal readonly Orbit Orbit = orbit;
        internal readonly object? Stamp = stamp;
        internal readonly double Start = start, Period = period;
        internal readonly bool Initial = initial;
        internal int Done;
        internal double Same = start;
    }

    private static readonly ConditionalWeakTable<Vehicle, Dictionary<string, Prediction>> Cache = [];
    private static readonly ConditionalWeakTable<Vehicle, Dictionary<string, Scan>> Scans = [];
    private const int Samples = 128;
    /// <summary>Samples of a look ahead made a step when it is spread (<see cref="NextCheck"/>): a whole orbit in eight steps.</summary>
    private const int SamplesPerStep = 16;
    private const double ResolutionSeconds = 0.001;

    internal static void Reset()
    {
        Cache.Clear();
        Scans.Clear();
    }

    /// <summary>
    /// How far ahead a prediction for this vessel is worth making: one orbit, or for an open trajectory the
    /// time in which its distance from the body changes by a few percent.
    /// </summary>
    internal static double Horizon(Vehicle vessel)
    {
        double period = vessel.Orbit.Period;
        if (Closed(period)) return period;
        double speed = vessel.GetVelocityCci().Length();
        return speed > 0 ? Math.Max(10, 0.02 * vessel.GetPositionCci().Length() / speed) : 10;
    }

    /// <summary>
    /// The next time within one orbit at which <paramref name="condition"/> differs from its value now, looked for
    /// at once. Results are cached per vessel and <paramref name="kind"/> until that time passes or the orbit changes.
    /// </summary>
    /// <param name="stamp">What else the answer hangs on, if anything: it holds only while this is the same object.</param>
    internal static bool TryNextChange(Vehicle vessel, string kind, Func<double, bool> condition, double now, out double time, object? stamp = null)
    {
        if (Known(vessel, kind, now, stamp, out time)) return true;
        double period = vessel.Orbit.Period;
        if (!Closed(period)) return false;
        try
        {
            bool initial = condition(now);
            double same = now;
            // A bounded scan of one orbit followed by bisection; never a per-second loop.
            for (int i = 1; i <= Samples; i++)
            {
                double changed = now + period * i / Samples;
                if (condition(changed) == initial) { same = changed; continue; }
                Cache.GetOrCreateValue(vessel)[kind] = new(vessel.Orbit, time = Bisect(condition, initial, same, changed), stamp);
                return true;
            }
        }
        catch (InvalidOperationException) { /* An orbit the game cannot evaluate here: no change found, so no limit. */ }
        return false;
    }

    /// <summary>
    /// The time to stop at next for <paramref name="condition"/>, for one that is dear to ask about (the link, with
    /// its whole network): where it changes, or, when it does not within one orbit, where that look ahead ends.
    /// The look ahead is spread: a few samples of the orbit at each call, and until it is done the answer is how
    /// far it has got with nothing changed, so a step never runs past what was looked at and no frame pays for
    /// the whole orbit. The answer, once had, is remembered as <see cref="TryNextChange"/> remembers, so a condition
    /// that never changes is looked ahead for once an orbit, not at every step.
    /// </summary>
    internal static double NextCheck(Vehicle vessel, string kind, Func<double, bool> condition, double now, object? stamp = null)
    {
        if (Known(vessel, kind, now, stamp, out double time)) return time;
        var orbit = vessel.Orbit;
        if (!Closed(orbit.Period)) return now + Horizon(vessel);
        var scans = Scans.GetOrCreateValue(vessel);
        try
        {
            // Begun afresh when the orbit or what else it hangs on changed, or time ran past what was looked at.
            if (!scans.TryGetValue(kind, out var scan) || !ReferenceEquals(scan.Orbit, orbit) || !ReferenceEquals(scan.Stamp, stamp) || now > scan.Same)
                scans[kind] = scan = new(orbit, stamp, now, orbit.Period, condition(now));
            for (int left = SamplesPerStep; left > 0 && scan.Done < Samples; left--, scan.Done++)
            {
                double changed = scan.Start + scan.Period * (scan.Done + 1) / Samples;
                if (condition(changed) == scan.Initial) { scan.Same = changed; continue; }
                scan.Same = Bisect(condition, scan.Initial, scan.Same, changed);
                scan.Done = Samples;
                break;
            }
            if (scan.Done < Samples) return scan.Same;
            scans.Remove(kind);
            Cache.GetOrCreateValue(vessel)[kind] = new(orbit, scan.Same, stamp);
            return scan.Same;
        }
        catch (InvalidOperationException)
        {
            // An orbit the game cannot evaluate here: nothing foreseen, so one horizon at a time.
            scans.Remove(kind);
            return now + Horizon(vessel);
        }
    }

    /// <summary>An orbit that comes round, in a time worth looking along.</summary>
    private static bool Closed(double period) => double.IsFinite(period) && period > 0 && period <= 1e8;

    /// <summary>What is remembered for a vessel and kind, while it still holds: the same orbit and stamp, a time still ahead.</summary>
    private static bool Known(Vehicle vessel, string kind, double now, object? stamp, out double time)
    {
        time = 0;
        if (!Cache.TryGetValue(vessel, out var cache) || !cache.TryGetValue(kind, out var known)) return false;
        if (ReferenceEquals(known.Orbit, vessel.Orbit) && ReferenceEquals(known.Stamp, stamp) && known.Time > now + ResolutionSeconds)
        {
            time = known.Time;
            return true;
        }
        cache.Remove(kind);
        return false;
    }

    /// <summary>Where, between a time the condition still held its first value and one it no longer did, it changed.</summary>
    private static double Bisect(Func<double, bool> condition, bool initial, double same, double changed)
    {
        for (int k = 0; k < 40 && changed - same > ResolutionSeconds; k++)
        {
            double middle = (same + changed) * 0.5;
            if (condition(middle) == initial) same = middle; else changed = middle;
        }
        return changed;
    }

    /// <summary>True when the vessel's parent body hides its star. The parent is the only occluder considered; no penumbra.</summary>
    internal static bool InShadow(Vehicle vessel, double seconds)
    {
        var star = Universe.BrightestStar(vessel.GetPositionEcl());
        if (star is null) return false;
        var time = new UniverseTime(seconds);
        var position = PositionAt(vessel, time);
        var fromParent = position - PositionAt(vessel.Parent, time);
        var toStar = PositionAt(star, time) - position;
        double along = -double3.Dot(fromParent, toStar) / toStar.LengthSquared();
        if (along <= 0 || along >= 1) return false;
        double radius = vessel.Parent.MeanRadius;
        return (fromParent + toStar * along).LengthSquared() <= radius * radius;
    }

    /// <summary>Ecliptic position of a body or vessel at a universe time, following its chain of orbits.</summary>
    internal static double3 PositionAt(IPosition body, UniverseTime time, int depth = 0)
    {
        if (depth > 16) throw new InvalidOperationException("Cyclic native orbit hierarchy.");
        if (body is not IOrbiter { Orbit: { } orbit } || orbit.Parent is not { } parent || ReferenceEquals(parent, body))
            return body.GetPositionEcl();
        var relative = orbit.GetStateVectorsAt(time).PositionCci.Transform(parent.GetCci2Cce());
        var offset = parent.GetPositionEclFromCce(relative) - parent.GetPositionEcl();
        return PositionAt(parent, time, depth + 1) + offset;
    }
}
