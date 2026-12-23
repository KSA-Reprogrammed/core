using System.Text.Json;
using Brutal.Numerics;
using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// What craft cost and pay back. A part's price is the one its part-info.json gives (KSP's own, for ported
/// parts; nothing for a part no file prices) less the propellant that price counts, which is priced by mass: a full
/// tank costs what KSP asks. The price is taken where a craft
/// becomes a vehicle (see <see cref="LaunchGuard"/>); the game's own recovery pays back the vessel's value, by
/// how near a launch site it came down, and brings home what is on its drives.
/// </summary>
internal static class Economy
{
    private static readonly Dictionary<string, double> Costs = new(StringComparer.Ordinal);

    internal static void Install(Harmony harmony)
    {
        foreach (string file in ModFolders.PartInfo())
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var part in document.RootElement.EnumerateArray())
                    if (part.TryGetProperty("Id", out var id) && id.GetString() is { Length: > 0 } key
                        && part.TryGetProperty("Cost", out var cost) && cost.TryGetDouble(out double funds) && funds > 0)
                        Costs[key] = Math.Max(0, funds - (part.TryGetProperty("FuelKg", out var fuel) ? fuel.GetDouble() : 0) / 1000 * CampaignRules.FundsPerPropellantTonne);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or IOException)
            {
                Log.Error($"{file} gives no part prices: {e.Message}");
            }
        }
        Log.Info($"economy: {Costs.Count} part price(s).");
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.Recover)),
            prefix: new HarmonyMethod(typeof(Economy), nameof(BeforeRecover)));
    }

    internal static double Value(PartTree tree) => Value(tree, tree.ComputePropellantMassPropertiesAsmb().Props.Mass);

    /// <summary>What a vessel is worth now: its parts, and the propellant it still carries.</summary>
    internal static double Value(Vehicle vessel) => Value(vessel.Parts, vessel.PropellantMass);

    private static double Value(PartTree tree, double propellantKg)
    {
        double parts = 0;
        foreach (var part in tree.Parts) parts += Costs.GetValueOrDefault(part.Template.Id);
        return CampaignRules.VesselValue(parts, propellantKg / 1000.0);
    }

    private static VehicleEditor? pricedEditor;
    private static double pricedAt = double.NegativeInfinity, price;

    /// <summary>What the craft in the editor would cost to launch, worked out a few times a second; 0 with none, or in sandbox.</summary>
    internal static double EditorCost()
    {
        if (Program.Editor is not { EditingSpace.Parts: { } tree } editor || CampaignRuntime.State is not { Mode: not CampaignMode.Sandbox }) return 0;
        double now = Environment.TickCount64 / 1000.0;
        if (!ReferenceEquals(editor, pricedEditor) || now - pricedAt > 0.25) (pricedEditor, pricedAt, price) = (editor, now, Value(tree));
        return price;
    }

    /// <summary>The share of its value a vessel's recovery would pay back now, where it stands.</summary>
    internal static double RecoveryShare(Vehicle vessel)
    {
        if (Universe.CurrentSystem?.HomeBody is not Celestial home) return CampaignRules.FarRecoveryShare;
        double3 here = double3.NormalizeOrZero(vessel.GetPositionCce().Transform(home.GetCce2Ccf()));
        var (_, distance) = NearestLaunchSite(home, here);
        return CampaignRuntime.State is { } state
            ? CampaignRules.RecoveryShare(state, CampaignRuntime.Content, distance, home.MeanRadius, vessel.HasLaunched)
            : CampaignRules.RecoveryShare(distance, home.MeanRadius, vessel.HasLaunched);
    }

    internal static (double3 Direction, double DistanceMeters) NearestLaunchSite(Celestial home, double3 here)
    {
        // The nearest launch pad; any named place, on a body that has no pad.
        double nearest = double.PositiveInfinity, nearestAny = double.PositiveInfinity;
        double3 direction = here, anyDirection = here;
        foreach (var location in home.BodyTemplate?.Locations ?? [])
        {
            double angle = Math.Acos(Math.Clamp(double3.Dot(here, location.ForwardCcf), -1, 1));
            if (angle < nearestAny) (nearestAny, anyDirection) = (angle, location.ForwardCcf);
            if (angle < nearest && location is LandmarkReference { IsLaunchPad: true })
                (nearest, direction) = (angle, location.ForwardCcf);
        }
        return double.IsFinite(nearest) ? (direction, nearest * home.MeanRadius) : (anyDirection, nearestAny * home.MeanRadius);
    }

    internal static double Refund(Vehicle vessel) => Math.Round(Value(vessel) * RecoveryShare(vessel));

    // The game recovers a vessel (crew home, vessel gone): the career is paid for it, and its data comes home.
    // What the vessel is and where it stands is read now: by the time the command runs it no longer exists.
    private static void BeforeRecover(Vehicle __instance)
    {
        if (CampaignRuntime.State is null) return;
        var vessel = __instance;
        double refund = Refund(vessel), share = RecoveryShare(vessel);
        PartKey[] parts = EquipmentIndex.ByVessel.TryGetValue(vessel, out var known) ? [.. known.Select(p => p.Key)] : [];
        var conditions = ConditionsMonitor.Sample(vessel);
        string id = vessel.Id, where = Missions.Where(vessel);
        bool hadLaunched = vessel.HasLaunched;
        int crewCount = Milestones.MilestoneRuntime.CountCrew(vessel);
        var flight = Missions.Take(vessel);
        Milestones.MilestoneRuntime.FlushNotices();
        CampaignRuntime.Enqueue(s =>
        {
            var outcome = conditions is { } at
                ? CampaignRules.Recover(s, CampaignRuntime.Content, parts, at, refund)
                : new Outcome(s.Mode == CampaignMode.Sandbox ? s : s with { Funds = s.Funds + refund }, null);
            // Only science that did come home with it: a recovery that brings none must not mark the next transmission as recovered.
            if (!ReferenceEquals(outcome.State.CreditedScience, s.CreditedScience)) Contracts.ContractRuntime.Recovering();
            if (outcome.Ok)
                CampaignRuntime.Say($"Recovered {id}: {outcome.State.Funds - s.Funds:N0} funds ({share:P0} of its value), {outcome.State.ScienceEarned - s.ScienceEarned:0.0} science.");
            // A vessel with nothing to bring back is still recovered by the game: nothing to refuse.
            bool paid = outcome.Ok && s.Mode != CampaignMode.Sandbox;
            if (!outcome.Ok) outcome = new Outcome(s, null);
            outcome = outcome with { State = Milestones.MilestoneRuntime.ScienceCommitted(s, outcome.State, id, crewCount > 0) };
            outcome = outcome with { State = Crew.CrewRuntime.Recovered(outcome.State, id) };
            outcome = outcome with { State = Milestones.MilestoneRuntime.Recovered(outcome.State, id, hadLaunched, crewCount) };
            Missions.Recovered(flight, id, where, s, outcome.State, paid ? refund : 0, share);
            return outcome;
        });
    }
}
