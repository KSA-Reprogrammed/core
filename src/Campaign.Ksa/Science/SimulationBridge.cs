using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Runs the campaign rules inside the game's own vehicle update, so science equipment draws from native
/// batteries exactly where native consumers do — for the controlled vessel and unattended ones alike,
/// at any warp.
/// <para>
/// Worker threads compute a private batch per vessel solve against the working battery states. The batch
/// only becomes campaign state if the game publishes that solve; a discarded solve discards the batch and
/// its battery debits together.
/// </para>
/// </summary>
internal static class SimulationBridge
{
    private sealed class Batch
    {
        /// <summary>The campaign as this vessel sees it mid-solve: published state plus its own uncommitted steps.</summary>
        internal CampaignState? View;
        internal string Vessel = "";
        internal bool Crewed;
        internal readonly HashSet<PartKey> Parts = [];
        internal readonly SortedDictionary<SubjectId, double> Deliveries = [];

        internal VesselStepResult ToResult() => new(
            [.. Parts.Where(View!.Equipment.ContainsKey).Select(k => new KeyValuePair<PartKey, EquipmentState>(k, View.Equipment[k]))],
            [.. Deliveries.Select(d => new Delivery(d.Key, d.Value))]);
    }

    private static readonly ConditionalWeakTable<VehicleUpdateData, Batch> Pending = [];
    private static readonly ConcurrentQueue<Batch> Published = new();
    private static readonly string[] SituationNames = BuildSituationNames();
    private static long stepCount;

    /// <summary>Native module-update calls observed, for work-bound diagnostics.</summary>
    internal static long StepCount => Interlocked.Read(ref stepCount);

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(VehicleUpdateData), nameof(VehicleUpdateData.Prepare)),
            postfix: new HarmonyMethod(typeof(SimulationBridge), nameof(AfterPrepare)));
        harmony.Patch(AccessTools.Method(typeof(VehicleUpdateState), nameof(VehicleUpdateState.UpdateModules)),
            postfix: new HarmonyMethod(typeof(SimulationBridge), nameof(AfterModules)));
        harmony.Patch(AccessTools.Method(typeof(PartTree), nameof(PartTree.UpdateFromTaskResults)),
            postfix: new HarmonyMethod(typeof(SimulationBridge), nameof(AfterPublish)));
    }

    internal static void Reset()
    {
        Pending.Clear();
        Published.Clear();
    }

    internal static string SituationName(Situation situation) =>
        (byte)situation < SituationNames.Length ? SituationNames[(byte)situation] : situation.ToString();

    private static string[] BuildSituationNames()
    {
        var values = Enum.GetValues<Situation>();
        var names = new string[values.Max(v => (byte)v) + 1];
        for (int i = 0; i < names.Length; i++) names[i] = ((Situation)i).ToString();
        return names;
    }

    // A new solve starts from the published native states; whatever an abandoned solve computed is void.
    private static void AfterPrepare(VehicleUpdateData __instance) => Pending.Remove(__instance);

    // Worker thread. Native consumers and generators have already run for this step.
    private static void AfterModules(VehicleUpdateState __instance, SimStep step)
    {
        Interlocked.Increment(ref stepCount);
        var campaign = CampaignRuntime.State;
        if (campaign is null || step.DeltaTime <= 0 || CampaignRuntime.Fault.Length > 0) return;
        var vessel = __instance.ReadOnlyVehicle;
        if (!EquipmentIndex.ByVessel.TryGetValue(vessel, out var parts)) return;
        try
        {
            Pending.TryGetValue(__instance.UpdateData, out var batch);
            var view = batch?.View ?? campaign;
            var equipment = new List<KeyValuePair<PartKey, EquipmentState>>(parts.Length);
            bool anyEnabled = false;
            foreach (var part in parts)
                if (view.Equipment.TryGetValue(part.Key, out var state))
                {
                    equipment.Add(new(part.Key, state));
                    anyEnabled |= state.TransmitterEnabled || state.AnyInstrumentEnabled || state.ScannerEnabled
                                  || CampaignRuntime.Content.TryEquipment(state.PartId, out var definition) && definition.Lab is not null;
                }
            // Conditions are measured on the main thread at the safe point that preceded this step.
            if (!anyEnabled || ConditionsMonitor.Sample(vessel) is not { } conditions) return;

            var content = CampaignRuntime.Content;
            var result = VesselSimulation.Step(content, view, equipment, conditions, step.DeltaTime,
                new NativeCircuit(parts, __instance.UpdateData.Updaters));

            batch ??= Pending.GetValue(__instance.UpdateData, _ => new Batch());
            batch.View = CampaignRules.Commit(view, content, result, step.NextTime.Seconds());
            foreach (var part in result.Equipment) batch.Parts.Add(part.Key);
            if (!result.Deliveries.IsEmpty)
            {
                batch.Vessel = vessel.Id;
                batch.Crewed = conditions.Aboard.Count > 0;
            }
            foreach (var delivery in result.Deliveries)
                batch.Deliveries[delivery.Subject] = batch.Deliveries.GetValueOrDefault(delivery.Subject) + delivery.Mb;
        }
        catch (Exception e) { CampaignRuntime.Fail("vessel " + vessel.Id, e); }
    }

    // The game publishes vessel results in parallel between physics bubbles; only queue here.
    private static void AfterPublish(in VehicleUpdateData updateData)
    {
        if (!Pending.TryGetValue(updateData, out var batch)) return;
        Pending.Remove(updateData);
        Published.Enqueue(batch);
    }

    /// <summary>Main thread, after the game joined all publications: fold the published batches into the campaign.</summary>
    internal static CampaignState CommitPublished(CampaignState state)
    {
        double now = Universe.GetElapsedSeconds();
        while (Published.TryDequeue(out var batch))
        {
            var before = state;
            state = CampaignRules.Commit(state, CampaignRuntime.Content, batch.ToResult(), now);
            if (batch.Deliveries.Count > 0)
                state = Milestones.MilestoneRuntime.ScienceCommitted(before, state, batch.Vessel, batch.Crewed, batch.Deliveries.Keys);
        }
        return state.UniverseSeconds == now ? state : state with { UniverseSeconds = now };
    }
}

/// <summary>The electrical circuit a part is wired to, read and debited through the game's own power manager.</summary>
internal readonly struct NativeCircuit(EquipmentPart[] parts, ModuleStateUpdaters updaters) : IPowerSource
{
    private static readonly ConditionalWeakTable<Part, PowerManager> Managers = [];

    internal static PowerManager ManagerFor(Part part) => Managers.GetValue(part, static p => new PowerManager(p));

    public double Draw(PartKey consumer, double joules)
    {
        foreach (var candidate in parts)
            if (candidate.Key == consumer) return Draw(candidate.Part, updaters, joules);
        return 0;
    }

    /// <summary>Takes energy from the circuit a part is wired to; returns what it got. Worker thread of the owning vessel.</summary>
    internal static double Draw(Part part, ModuleStateUpdaters updaters, double joules)
    {
        if (joules <= 0
            || !ModuleStateful<Battery, BatteryState, EmptyStruct, EmptyStruct>.TryGetOrCreateFrom(updaters, out var updater))
            return 0;

        // Native charge is single precision, so the battery can only change in steps of one representable
        // value (about 0.002 J at 20 kJ). A frame-sized request is of that order: taken literally it would be
        // rounded up or down every step, or not debited at all. So energy is bought from the battery in
        // whole representable steps and the unused remainder is carried for this part: what the rules are
        // told they received is exact, and the battery loses exactly what was received plus a carry that
        // never exceeds a couple of steps.
        var carry = Carries.GetValue(part, static _ => new StrongBox<double>());
        if (carry.Value >= joules)
        {
            carry.Value -= joules;
            return joules;
        }

        var manager = ManagerFor(part);
        var states = updater.GetNewStates();
        double before = 0;
        float quantum = 0;
        foreach (var battery in manager.Batteries)
        {
            float charge = states[battery.StatesIdx].Charge.Value();
            before += charge;
            if (charge > 0) quantum = Math.Max(quantum, charge - MathF.BitDecrement(charge));
        }
        double needed = joules - carry.Value;
        // One extra step on top of what is needed: the battery rounds the new charge to the nearest
        // representable value, which can otherwise leave the debit just short and slow the equipment down.
        manager.Consume(states, new Joules((float)(needed + quantum)), out _);
        double after = 0;
        foreach (var battery in manager.Batteries) after += states[battery.StatesIdx].Charge.Value();

        double available = carry.Value + Math.Max(0, before - after);
        double supplied = Math.Min(joules, available);
        carry.Value = available - supplied;
        return supplied;
    }

    /// <summary>Energy already removed from a part's circuit and not yet used by it. Worker thread of the owning vessel.</summary>
    private static readonly ConditionalWeakTable<Part, StrongBox<double>> Carries = [];

    /// <summary>Published capacity and charge of the circuit a part belongs to. Main thread.</summary>
    internal static (double CapacityJoules, double ChargeJoules) Read(Vehicle vessel, Part part)
    {
        double capacity = 0, charge = 0;
        foreach (var battery in ManagerFor(part).Batteries)
        {
            capacity += battery.MaximumCapacity.Value();
            charge += vessel.Parts.Batteries.GetState(battery).Charge.Value();
        }
        return (capacity, charge);
    }
}
