using Campaign.Core.Crew;
using Campaign.Ksa.UI;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Crew;

/// <summary>
/// KSP1's engineer repair, for what the game can lose: a parachute cut away is packed again by a kerbal on EVA within
/// 4 m of it, an engineer of level 1 or more in a career (anyone in a sandbox, as KSP with experience off). Packed, it
/// is stowed and can be armed again. A canopy torn or with its lines severed is gone for good. KSP's other repairs
/// (wheels, legs, panels) have nothing to mend here: the game does not break those.
/// </summary>
internal static class Repack
{
    internal const string Skill = "RepairSkill";
    internal const int LevelNeeded = 1;
    private const double Reach = 4;
    private static readonly AccessTools.FieldRef<Parachute, float> Stretch = AccessTools.FieldRefAccess<Parachute, float>("_lineStretchElapsedS");
    private static readonly AccessTools.FieldRef<Parachute, float> Disreef = AccessTools.FieldRefAccess<Parachute, float>("_disreefElapsedS");
    private static readonly Action<Parachute> Mass = AccessTools.MethodDelegate<Action<Parachute>>(AccessTools.Method(typeof(Parachute), "RefreshInertMass"));
    private static readonly Action<Parachute, bool> Doors = AccessTools.MethodDelegate<Action<Parachute, bool>>(AccessTools.Method(typeof(Parachute), "SetBayDoorsOpen"));

    internal static void Install() => PartLines.Add(Lines);

    private static IEnumerable<PartLine> Lines(Part part, Vehicle vehicle)
    {
        if (Program.ControlledVehicle is not KittenEva kitten || ReferenceEquals(kitten, vehicle) || !Packable(part)
            || Brutal.Numerics.double3.Distance(kitten.GetPositionCci(), Where(vehicle, part)) > Reach) return [];
        string? why = Refusal(kitten.Id);
        return [new(why is null ? "Repack chute" : $"Repack chute ({why})", () => Pack(part), why is null, Remote: true)];
    }

    internal static bool Packable(Part part)
    {
        foreach (var chute in part.Modules.Get<Parachute>()) if (chute.Fitted && chute.State == ChuteState.Cut) return true;
        return false;
    }

    /// <summary>Why the kerbal of that name may not repack, or null.</summary>
    internal static string? Refusal(string name)
    {
        if (!CrewRuntime.Active || CampaignRuntime.State is not { } state) return null;
        var content = CampaignRuntime.Content;
        if (state.Crew.Find(name) is { } k && CrewRules.Has(content, k, Skill) && CrewRules.Level(k, state, content) >= LevelNeeded) return null;
        string trade = content.Crew.Traits.FirstOrDefault(t => t.Skills?.Contains(Skill) == true)?.Title ?? "engineer";
        return $"{trade.ToLowerInvariant()} of level {LevelNeeded} or more";
    }

    internal static void Pack(Part part)
    {
        foreach (var chute in part.Modules.Get<Parachute>())
        {
            if (chute.State != ChuteState.Cut) continue;
            chute.State = ChuteState.Stowed;
            (chute.Fill, chute.ReefElapsedS, chute.DeployLatched) = (0, 0, false);
            Stretch(chute) = Disreef(chute) = 0;
            Mass(chute);
            Doors(chute, false);
        }
    }

    private static Brutal.Numerics.double3 Where(Vehicle vehicle, Part part) =>
        vehicle.GetPositionCci() + (part.PositionVehicleAsmb - vehicle.CenterOfMassAsmb).Transform(vehicle.GetAsmb2Cci());
}
