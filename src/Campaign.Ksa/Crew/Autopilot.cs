using System.Collections.Frozen;
using System.Text.Json;
using Campaign.Core;
using Campaign.Core.Crew;
using Campaign.Ksa.UI;
using HarmonyLib;
using KSA;
using T = KSA.FlightComputerAttitudeTrackTarget;

namespace Campaign.Ksa.Crew;

/// <summary>
/// SAS as KSP1's: what the flight computer may hold depends on who flies. The best pilot aboard, or a probe core's
/// own service level, opens the modes in four steps: 0 holds attitude, 1 adds prograde and retrograde, 2 normal and
/// radial, 3 target and manoeuvre. The game's other holds sort the same way (surface prograde with prograde, the
/// horizon and vertical holds with radial, docking alignment and the burn's own pointing with manoeuvre), and its
/// automatic burns, which KSP has not, ask for level 3. Below 0 (a cabin with no pilot and no core of its own)
/// nothing is held. Career only: a sandbox has every mode, as KSP's by default. A mode that is not open is greyed on
/// the game's buttons, hidden on KSP's navball, refused when asked, and dropped back to holding attitude when the
/// level falls (the pilot goes out on EVA). Levels of parts come from the port (<c>ported/&lt;mod&gt;/autopilot.json</c>);
/// a vessel with no ported command part keeps the game's own rules.
/// </summary>
internal static class Autopilot
{
    internal const string Skill = "AutopilotSkill";
    internal const int Full = 3;
    private static readonly Dictionary<string, int> ByPart = new(StringComparer.Ordinal);
    // Each held-back vessel's level as of the last crew pass; read by the physics step on any thread.
    private static volatile FrozenDictionary<Vehicle, int> levels = FrozenDictionary<Vehicle, int>.Empty;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (Directory.Exists(ported))
            foreach (string file in Directory.GetFiles(ported, "autopilot.json", SearchOption.AllDirectories))
                foreach (var (part, level) in JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(file)) ?? [])
                    ByPart[part] = level;
        Log.Info($"[Crew] SAS levels for {ByPart.Count} ported command parts.");
        if (ByPart.Count == 0) return;
        harmony.Patch(AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer"),
            prefix: new HarmonyMethod(typeof(Autopilot), nameof(BeforeFlightComputer)));
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.SetEnum)),
            prefix: new HarmonyMethod(typeof(Autopilot), nameof(BeforeSetEnum)));
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.SetStabilization)),
            prefix: new HarmonyMethod(typeof(Autopilot), nameof(BeforeSetStabilization)));
        // The game's own buttons: greyed, and drawn so, above the level.
        harmony.Patch(AccessTools.Method(typeof(GaugeButtonFlightComputer), nameof(GaugeButtonFlightComputer.IsDisabled)),
            postfix: new HarmonyMethod(typeof(Autopilot), nameof(AfterButtonDisabled)));
        harmony.Patch(AccessTools.Method(typeof(GaugeButtonFlightComputer), nameof(GaugeButtonFlightComputer.PackData)),
            postfix: new HarmonyMethod(typeof(Autopilot), nameof(AfterButtonPacked)));
    }

    /// <summary>A vessel's SAS level, -1 for none; null where nothing is held back.</summary>
    internal static int? Level(Vehicle vessel) => levels.TryGetValue(vessel, out int level) ? level : null;

    /// <summary>What a command part can hold with nobody aboard, in words; null for a part that commands nothing.</summary>
    internal static string? Says(string partId) => !ByPart.TryGetValue(partId, out int level) ? null : level switch
    {
        < 0 => "with a pilot only",
        0 => "attitude",
        1 => "attitude, prograde",
        2 => "attitude, prograde, normal, radial",
        _ => "every mode",
    };

    /// <summary>The level a hold asks for.</summary>
    internal static int Needs(T target) => target switch
    {
        T.None or T.Custom => 0,
        T.Prograde or T.Retrograde or T.Forward or T.Backward => 1,
        T.Normal or T.AntiNormal or T.RadialOut or T.RadialIn or T.Outward or T.Inward or T.Up or T.Down or T.Ahead or T.Behind => 2,
        _ => Full,  // the target's holds, docking alignment, and the burn's
    };

    /// <summary>Whether the vessel may be set to a flight computer value (a hold, a frame to hold in, automatic attitude or burns).</summary>
    internal static bool Allows(Vehicle vessel, Enum? value) => Level(vessel) is not { } level || value switch
    {
        T target => level >= Needs(target),
        VehicleReferenceFrame => level >= 0,
        FlightComputerAttitudeMode mode => mode != FlightComputerAttitudeMode.Auto || level >= 0,
        FlightComputerBurnMode mode => mode != FlightComputerBurnMode.Auto || level >= Full,
        _ => true,
    };

    internal static void Forget() => levels = FrozenDictionary<Vehicle, int>.Empty;

    /// <summary>Each vessel's level from its ported command parts and the pilots aboard. Main thread, with the crew pass.</summary>
    internal static void Refresh(CampaignState state, CampaignContent content, CelestialSystem system)
    {
        var now = new Dictionary<Vehicle, int>(ReferenceEqualityComparer.Instance);
        foreach (var vessel in system.All.OfType<Vehicle>())
        {
            if (vessel.IsDisposed || vessel is KittenEva) continue;
            int own = int.MinValue;
            foreach (var part in vessel.Parts.Parts)
                if (ByPart.TryGetValue(part.Template.Id, out int level)) own = Math.Max(own, level);
            if (own > int.MinValue) now[vessel] = Math.Max(own, CrewRules.SkillLevel(state, content, vessel.Id, Skill));
        }
        var before = levels;
        if (now.Count != before.Count || now.Any(p => !before.TryGetValue(p.Key, out int was) || was != p.Value))
            levels = now.ToFrozenDictionary(ReferenceEqualityComparer.Instance);
    }

    // Whatever set it (a key, a loaded save, a pilot gone out), the step flies only what is open, as KSP falls back to stability assist.
    private static void BeforeFlightComputer(VehicleUpdateState vehicleState)
    {
        if (!levels.TryGetValue(vehicleState.ReadOnlyVehicle, out int level)) return;
        var computer = vehicleState.FlightComputer;
        if (level < Full && computer.BurnMode == FlightComputerBurnMode.Auto) computer.BurnMode = FlightComputerBurnMode.Manual;
        if (computer.AttitudeMode != FlightComputerAttitudeMode.Auto) return;
        if (level < 0) computer.AttitudeMode = FlightComputerAttitudeMode.Manual;
        else if (Needs(computer.AttitudeTrackTarget) > level) computer.SetNullRot(computer.AttitudeFrame);
    }

    private static bool BeforeSetEnum(Vehicle __instance, Enum? enumValue) => Allows(__instance, enumValue);

    // SAS asked for by the key, the navball or a panel with nothing aboard to hold it: refused aloud, as KSP does.
    private static bool BeforeSetStabilization(Vehicle __instance, bool active)
    {
        if (!active || Allows(__instance, FlightComputerAttitudeMode.Auto)) return true;
        if (__instance == Program.ControlledVehicle)
            TimedAlert.CreateWarning(KspWords.Of("#autoLOC_6003109", $"{__instance.Id}: no pilot aboard and no probe core with SAS.", __instance.Id), 5);
        return false;
    }

    internal static readonly AccessTools.FieldRef<GaugeButtonFlightComputer, Enum?> ButtonValue = AccessTools.FieldRefAccess<GaugeButtonFlightComputer, Enum?>("_enumValue");

    // A toggle turns automatic attitude or burns on: that is what it asks for.
    private static bool Shut(GaugeButtonFlightComputer button) => Program.ControlledVehicle is { } vessel && !Allows(vessel, (button.Toggle, ButtonValue(button)) switch
    {
        (true, FlightComputerAttitudeMode) => FlightComputerAttitudeMode.Auto,
        (true, FlightComputerBurnMode) => FlightComputerBurnMode.Auto,
        (_, var value) => value,
    });

    private static void AfterButtonDisabled(GaugeButtonFlightComputer __instance, ref bool __result) => __result |= Shut(__instance);

    // The state the gauge's shader draws: the disabled bit on, the enabled and pressed bits off.
    private static void AfterButtonPacked(GaugeButtonFlightComputer __instance, ref Brutal.Numerics.uint2 __result)
    {
        if (Shut(__instance)) __result = new((__result.X & ~0b1001u) | 0b100u, __result.Y);
    }
}
