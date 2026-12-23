using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Campaign.Core;
using Campaign.Core.Resources;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Resources;

/// <summary>
/// The step of a vessel's machinery, shared by every system that runs some (ISRU's drills and converters, the crew
/// parts' processes): what each wants to run this step, as rates, is solved together over the step
/// (<see cref="IsruStep"/>) against the vessel's tanks and power, so two systems on one tank or one battery share it
/// as they would in real time. Worked inside each vessel's own update, near or far, at any warp.
/// <para>
/// Power comes first from what the generators made this step that the batteries could not take (real time would
/// have spent it as it came), then from the batteries.
/// </para>
/// </summary>
internal static class VesselWork
{
    /// <summary>Why a job got less than it asked: nothing stopped it, its output had no room, an input or a need ran out, no power.</summary>
    internal enum Short { None, Full, Empty, Power }

    /// <summary>
    /// One thing to run over a vessel's step: kilograms a second in and out at full rate by game substance, the share
    /// of full rate it may run at (<paramref name="Cap"/>), the watts it asks at full rate, substances it needs some of
    /// without using them, and what to tell when the step is solved (share run, and why less).
    /// </summary>
    internal sealed record Job(Part Part, IReadOnlyDictionary<string, double> In, IReadOnlyDictionary<string, double> Out, double Cap,
        double Watts, Action<double, Short> Done, IReadOnlyList<string>? Needs = null);

    /// <summary>What a system adds to a vessel's step. Worker thread: reads only what that system published.</summary>
    internal delegate void Source(Vehicle vehicle, CampaignState state, List<Job> jobs);

    private sealed record Entry(Func<Vehicle, bool> Has, Source Add);

    private static volatile Entry[] sources = [];
    private static readonly ConcurrentDictionary<Vehicle, ConcurrentQueue<(string Substance, double Share)>> Vents = new(ReferenceEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<Vehicle, ConcurrentQueue<(SubstancePhase Phase, double Kg)>> Cargo = new(ReferenceEqualityComparer.Instance);
    private static readonly ConditionalWeakTable<Vehicle, Dictionary<string, double>> Carries = [];
    private static readonly ConcurrentDictionary<string, SubstancePhase?> Phases = new();
    private static volatile bool fault;
    private static bool hooked;
    private const double LumpKg = 0.05;

    /// <summary>The vessel whose update this worker thread is in (null outside one).</summary>
    [ThreadStatic] internal static Vehicle? Current;
    [ThreadStatic] private static bool capturing;
    [ThreadStatic] private static double spilt;

    /// <summary>Adds a system's jobs to every vessel step it has some for. The first one hooks the vessel update.</summary>
    internal static void Add(Harmony harmony, Func<Vehicle, bool> has, Source add)
    {
        Hook(harmony);
        sources = [.. sources, new(has, add)];
    }

    /// <summary>Hooks the vessel update, once: for jobs, or for <see cref="Vent"/> alone.</summary>
    internal static void Hook(Harmony harmony)
    {
        if (hooked) return;
        hooked = true;
        harmony.Patch(AccessTools.Method(typeof(VehicleUpdateState), nameof(VehicleUpdateState.UpdateModules)),
            prefix: new HarmonyMethod(typeof(VesselWork), nameof(BeforeModules)), postfix: new HarmonyMethod(typeof(VesselWork), nameof(AfterModules)));
        harmony.Patch(AccessTools.Method(typeof(PowerManager), nameof(PowerManager.Produce)), postfix: new HarmonyMethod(typeof(VesselWork), nameof(AfterProduce)));
    }

    /// <summary>Lets a share of what a vessel holds of a substance go, on its next step (a valve opened). Any thread.</summary>
    internal static void Vent(Vehicle vehicle, string substance, double share) => Vents.GetOrAdd(vehicle, static _ => new()).Enqueue((substance, share));

    /// <summary>
    /// Puts kilograms of a substance into a vessel's stores (or takes them, below zero) on its next step, every
    /// store of it by its room or contents, cabin storage too: cargo from outside it (a colony). Any thread. A write
    /// to the stores outside the vessel's own update is lost once its update commits stores of its own.
    /// </summary>
    internal static void Transfer(Vehicle vehicle, SubstancePhase phase, double kg) => Cargo.GetOrAdd(vehicle, static _ => new()).Enqueue((phase, kg));

    /// <summary>Kilograms asked to move and not yet moved (the vessel's next step does it): in above zero, out below.</summary>
    internal static double Pending(Vehicle vehicle, SubstancePhase phase)
    {
        double kg = 0;
        if (Cargo.TryGetValue(vehicle, out var queued))
            foreach (var (what, amount) in queued)
                if (ReferenceEquals(what, phase)) kg += amount;
        return kg;
    }

    /// <summary>The game's phase of a substance (its id, "H2O(l)"), or null when the game has none.</summary>
    internal static SubstancePhase? Phase(string substance) => Phases.GetOrAdd(substance, static id =>
    {
        try { return SubstanceLibrary.GetSubstancePhaseOrThrow(KeyHash.Make(id), id); }
        catch (Exception e) { Log.Error($"No substance {id} ({e.Message})."); return null; }
    });

    /// <summary>Main thread: a new or loaded game.</summary>
    internal static void Reset()
    {
        fault = false;
        Vents.Clear();
        Cargo.Clear();
    }

    private static void BeforeModules(VehicleUpdateState __instance)
    {
        var vehicle = Current = __instance.ReadOnlyVehicle;
        bool any = Vents.ContainsKey(vehicle) || Cargo.ContainsKey(vehicle);
        foreach (var source in sources) any |= source.Has(vehicle);
        capturing = any;
        spilt = 0;
    }

    // What a generator made that the batteries had no room for: real time would have run the machinery on it.
    private static void AfterProduce(Joules joulesChange, Joules producedAmount)
    {
        if (capturing) spilt += Math.Max(0, joulesChange.Value() - producedAmount.Value());
    }

    private static void AfterModules(VehicleUpdateState __instance, SimStep step)
    {
        bool mine = capturing;
        capturing = false;
        Current = null;
        if (!mine || fault || step.DeltaTime <= 0 || CampaignRuntime.State is not { } state) return;
        try { Run(__instance.ReadOnlyVehicle, state, __instance.UpdateData.Updaters, step.DeltaTime, spilt); }
        catch (Exception e)
        {
            fault = true;
            Log.Error("Vessel machinery stopped: " + e);
        }
    }

    private static void Run(Vehicle vehicle, CampaignState state, ModuleStateUpdaters updaters, double seconds, double spare)
    {
        var jobs = new List<Job>();
        foreach (var source in sources)
            if (source.Has(vehicle)) source.Add(vehicle, state, jobs);
        Vents.TryRemove(vehicle, out var vents);
        Cargo.TryRemove(vehicle, out var cargo);
        if ((jobs.Count == 0 && vents is null && cargo is null) || !ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.TryGetOrCreateFrom(updaters, out var moles)) return;

        var stored = moles.GetNewStates();
        foreach (var (phase, kg) in cargo ?? [])
        {
            var held = new List<Mole>();
            foreach (var mole in vehicle.Parts.Moles.Modules)
                if (ReferenceEquals(mole.SubstancePhase, phase)) held.Add(mole);
            Move(held, stored, kg);
        }

        // What the vessel's tanks hold of each substance the jobs move or need, and the room left.
        var tanks = new Dictionary<string, List<Mole>>();
        foreach (var job in jobs)
            foreach (string substance in job.In.Keys.Concat(job.Out.Keys).Concat(job.Needs ?? []))
                tanks.TryAdd(substance, []);
        foreach (var (substance, _) in vents ?? []) tanks.TryAdd(substance, []);
        foreach (Tank tank in vehicle.Parts.Modules.Get<Tank>())
            if (tank.PropellantUseEnabled)
                foreach (var mole in tank.Moles)
                    foreach (var (substance, list) in tanks)
                        if (ReferenceEquals(mole.SubstancePhase, Phase(substance))) list.Add(mole);
        var stores = new Dictionary<string, IsruStep.Store>(tanks.Count);
        foreach (var (substance, list) in tanks)
        {
            double stock = 0, room = 0;
            foreach (var m in list)
            {
                stock += stored[m.StatesIdx].Mass;
                room += m.GetStoredMass(m.ContainerVolume) - stored[m.StatesIdx].Mass;
            }
            stores[substance] = new(stock, room);
        }
        foreach (var (substance, vented) in vents ?? [])
        {
            Move(tanks[substance], stored, -vented * stores[substance].Stock);
            stores[substance] = new(stores[substance].Stock * (1 - vented), stores[substance].Room + stores[substance].Stock * vented);
        }
        if (jobs.Count == 0) return;

        // What the jobs could do with all the power they ask for; then the power there is for that, then what that power allows.
        var lacking = jobs.Select(j => j.Needs?.Any(n => stores[n].Stock <= 0) == true).ToArray();
        var units = jobs.Select((j, i) => new IsruStep.Unit(j.In, j.Out, lacking[i] ? 0 : j.Cap)).ToList();
        var share = IsruStep.Run(units, stores, seconds);
        double asked = 0;
        for (int i = 0; i < jobs.Count; i++) asked += share[i] * jobs[i].Watts * seconds;
        bool powered = true;
        if (asked > 0)
        {
            double fromSpare = Math.Min(spare, asked), fromBatteries = NativeCircuit.Draw(jobs[0].Part, updaters, asked - fromSpare);
            EnergyTaken.Add(fromSpare, fromBatteries);
            double got = Math.Clamp((fromSpare + fromBatteries) / asked, 0, 1);
            if (got < 1)
            {
                powered = false;
                for (int i = 0; i < units.Count; i++) units[i] = units[i] with { Cap = share[i] * got };
                share = IsruStep.Run(units, stores, seconds);
            }
        }

        // Into and out of the tanks, exactly over time: what single precision cannot take this step waits for the next.
        var carry = Carries.GetValue(vehicle, static _ => []);
        foreach (var (substance, list) in tanks)
        {
            double kg = carry.GetValueOrDefault(substance);
            for (int i = 0; i < jobs.Count; i++)
                kg += share[i] * (jobs[i].Out.GetValueOrDefault(substance) - jobs[i].In.GetValueOrDefault(substance)) * seconds;
            carry[substance] = Math.Clamp(kg - Move(list, stored, kg), -LumpKg, LumpKg);  // Rounding only; never a store of its own.
        }
        for (int i = 0; i < jobs.Count; i++)
            jobs[i].Done(share[i], share[i] >= jobs[i].Cap * (1 - 1e-9) && jobs[i].Cap > 0 ? Short.None
                : lacking[i] ? Short.Empty
                : jobs[i].Out.Keys.Any(s => stores[s].Room <= 0) ? Short.Full
                : jobs[i].In.Keys.Any(s => stores[s].Stock <= 0) ? Short.Empty
                : !powered ? Short.Power : Short.None);
    }

    /// <summary>Energy the machinery took, all vessels: from generators' surplus and from batteries (diagnostics).</summary>
    internal static class EnergyTaken
    {
        private static long spare, batteries;
        internal static (double Spare, double Batteries) Taken => (Interlocked.Read(ref spare) / 1000.0, Interlocked.Read(ref batteries) / 1000.0);
        internal static void Add(double fromSpare, double fromBatteries)
        {
            Interlocked.Add(ref spare, (long)(fromSpare * 1000));
            Interlocked.Add(ref batteries, (long)(fromBatteries * 1000));
        }
    }

    /// <summary>Adds (or takes, below zero) kilograms across the tanks, each by its room (or its contents); returns what moved.</summary>
    internal static double Move(List<Mole> moles, Span<MoleState> stored, double kg)
    {
        double total = 0, moved = 0;
        foreach (var m in moles) total += kg > 0 ? m.GetStoredMass(m.ContainerVolume) - stored[m.StatesIdx].Mass : stored[m.StatesIdx].Mass;
        if (total <= 0 || kg == 0) return 0;
        double part = Math.Min(Math.Abs(kg), total) / total;
        foreach (var m in moles)
        {
            ref var state = ref stored[m.StatesIdx];
            moved += kg > 0 ? m.ProduceStored(ref state, (float)(part * (m.GetStoredMass(m.ContainerVolume) - state.Mass)))
                : -m.ConsumeStored(ref state, (float)(part * state.Mass));
        }
        return moved;
    }
}
