using System.Runtime.CompilerServices;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Campaign.Ksa.UI;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.ActionGroups;

/// <summary>
/// KSP's action groups on KSA's vehicles. Seventeen groups, KSP's, in its order (Stage, Gear, Light, RCS, SAS, Brakes,
/// Abort, Custom01 to Custom10), each the part actions put in it (<see cref="PartActions"/>, <see cref="Assignments"/>).
/// A group is on or off: its key flips it and runs every action in it with the new state. Stage, Light, RCS and SAS
/// are KSA's own keys and states (next stage; the lights; the flight computer's RCS mode; attitude hold): those keys
/// still do what KSA does, and their group runs with it. Gear (G), Brakes (B, held), Abort (Backspace) and the ten
/// custom groups (1 to 0) are KSP's keys, read here; G and B are a kitten's own keys on EVA, where none of these run.
/// Main thread.
/// </summary>
internal static class Groups
{
    internal const int Count = 17, Stage = 0, Gear = 1, Light = 2, Rcs = 3, Sas = 4, Brakes = 5, Abort = 6, Custom = 7;

    internal static int Bit(int group) => 1 << group;

    private static readonly string[] Ours = ["Stage", "Gear", "Light", "RCS", "SAS", "Brakes", "Abort",
        "Custom 1", "Custom 2", "Custom 3", "Custom 4", "Custom 5", "Custom 6", "Custom 7", "Custom 8", "Custom 9", "Custom 10"];

    private static readonly ImGuiKey[] CustomKeys = [ImGuiKey._1, ImGuiKey._2, ImGuiKey._3, ImGuiKey._4, ImGuiKey._5,
        ImGuiKey._6, ImGuiKey._7, ImGuiKey._8, ImGuiKey._9, ImGuiKey._0];

    internal static string Name(int group) => KspWords.Of("#autoLOC_" + (6003001 + group), Ours[group]);

    /// <summary>The key a group answers to, as the player sees it: KSA's binding where KSA has the group's key.</summary>
    internal static string Key(int group) => group switch
    {
        Stage => Input.GetAssignmentString(InputAction.CameraUp),
        Light => Input.GetAssignmentString(InputAction.ToggleLights),
        Rcs => Input.GetAssignmentString(InputAction.ToggleRCS),
        Sas => Input.GetAssignmentString(InputAction.ToggleStabilization),
        Gear => "G",
        Brakes => "B",
        Abort => "Backspace",
        _ => group == Count - 1 ? "0" : (group - Custom + 1).ToString(),
    };

    // -- Each vehicle's groups --------------------------------------------------------------------------------------

    private sealed class State
    {
        internal int On;
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = [];

    /// <summary>Groups each vehicle of the loaded save had on, by vehicle id, until the vehicle is first seen.</summary>
    internal static readonly Dictionary<string, int> Loaded = [];

    // KSP brakes a wheel while its brake action is on; Tyres reads it on the physics thread.
    private static readonly ConditionalWeakTable<Part, object> Braked = [];
    private static readonly object Held = new();

    internal static bool Braking(Part part) => Braked.TryGetValue(part, out _);

    internal static void Brake(Part part, bool on)
    {
        if (on) Braked.AddOrUpdate(part, Held);
        else Braked.Remove(part);
    }

    private static State StateOf(Vehicle v) => States.GetValue(v, static v =>
    {
        // As KSP: a vessel starts with its groups off, but for Gear when it stands on its gear.
        if (Loaded.Remove(v.Id, out int on)) return new State { On = on };
        foreach (var part in Full(v))
            foreach (var action in PartActions.Of(part))
                if (action.Id == "gear" && PartAnimations.DeploymentOf(part) == KeyframeAnimationModule.DeploymentState.Deployed)
                    return new State { On = Bit(Gear) };
        return new State();
    });

    /// <summary>The groups this mod keeps for a vehicle (not KSA's own: Stage, lights, RCS, SAS), for its save.</summary>
    internal static int Kept(Vehicle v) => States.TryGetValue(v, out var s) ? s.On & ~(Bit(Stage) | Bit(Light) | Bit(Rcs) | Bit(Sas)) : 0;

    internal static bool IsOn(Vehicle v, int group) => group switch
    {
        Stage => false,
        Light => v.LightsOn,
        Rcs => v.FlightComputer.RCSMode == FlightComputerRCSMode.Enabled,
        Sas => v.IsStabilizationOn(),
        _ => (StateOf(v).On & Bit(group)) != 0,
    };

    /// <summary>What a group's key does: KSA's own deed for its groups (which then run theirs), else flips the group.
    /// Stage is one-shot (stateless: every press fires On, never latched or toggled off).</summary>
    internal static void Toggle(Vehicle v, int group)
    {
        switch (group)
        {
            case Stage:
                v.Parts.SequenceList.ActivateNextSequence(v);
                Run(v, Stage, Act.On);
                return;
            case Light: v.ToggleLights(); return;
            case Rcs: v.FlightComputer.ToggleRCSMode(); break;
            case Sas: v.ToggleStabilization(); break;
        }
        if (group is Rcs or Sas) Follow(v, group);
        else Set(v, group, !IsOn(v, group));
    }

    /// <summary>A group KSA keeps (RCS, SAS) after KSA switched it: its actions run with its new state.</summary>
    internal static void Follow(Vehicle v, int group) => Run(v, group, IsOn(v, group) ? Act.On : Act.Off);

    /// <summary>Puts a group of this mod's on or off; at a change, its actions run.</summary>
    internal static void Set(Vehicle v, int group, bool on)
    {
        if (group == Stage)
        {
            if (on) Run(v, Stage, Act.On);
            return;
        }
        var state = StateOf(v);
        if (((state.On & Bit(group)) != 0) == on) return;
        state.On ^= Bit(group);
        Run(v, group, on ? Act.On : Act.Off);
    }

    /// <summary>Every action in a group, on every whole part of the vehicle.</summary>
    internal static void Run(Vehicle v, int group, Act act)
    {
        foreach (var part in Full(v))
            foreach (var action in PartActions.Of(part))
                if ((Assignments.Of(part, action) & Bit(group)) != 0) action.Run(v, act);
    }

    private static IEnumerable<Part> Full(Vehicle v)
    {
        if (v.Parts is not { } tree) yield break;
        var parts = tree.Parts.ToArray();
        foreach (var part in parts)
            if (!part.IsSubPart && !part.IsAttachedInternal) yield return part;
    }

    // -- Keys and KSA's own ----------------------------------------------------------------------------------------

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.ToggleLights)), prefix: new HarmonyMethod(typeof(Groups), nameof(BeforeToggleLights)));
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.ProcessInput)), postfix: new HarmonyMethod(typeof(Groups), nameof(AfterProcessInput)));
        Assignments.Install(harmony);
        Bridge.Install();
    }

    /// <summary>KSA's lights key switches every light: here, the lights in the Light group (every light, on a new part).</summary>
    private static bool BeforeToggleLights(Vehicle __instance)
    {
        __instance.LightsOn = !__instance.LightsOn;
        Run(__instance, Light, __instance.LightsOn ? Act.On : Act.Off);
        return false;
    }

    /// <summary>KSA's stage, RCS and SAS keys, once KSA has done its own: their group runs too.</summary>
    private static void AfterProcessInput(Vehicle __instance, InputAction action, GlfwKeyAction keyAction)
    {
        if (__instance is KittenEva) return;
        if (action == InputAction.CameraUp && keyAction == GlfwKeyAction.Release) Run(__instance, Stage, Act.On);
        else if (action == InputAction.ToggleRCS && keyAction == GlfwKeyAction.Press) Follow(__instance, Rcs);
        else if (action == InputAction.ToggleStabilization && keyAction == GlfwKeyAction.Press) Follow(__instance, Sas);
    }

    /// <summary>Every frame: KSP's keys for the groups KSA has none for, on the vehicle in hand, when the game has the keyboard.</summary>
    internal static void Keys()
    {
        if (Program.Editor != null || Program.ControlledVehicle is not { } v || v is KittenEva) return;
        // Let go wherever the keyboard is: brakes held by the key never stay on.
        if (ImGui.IsKeyReleased(ImGuiKey.B)) Set(v, Brakes, false);
        if (!v.IsControllable || ImGui.GetIO().WantCaptureKeyboard) return;
        if (ImGui.IsKeyPressed(ImGuiKey.G, false)) Toggle(v, Gear);
        if (ImGui.IsKeyPressed(ImGuiKey.B, false)) Set(v, Brakes, true);
        if (ImGui.IsKeyPressed(ImGuiKey.Backspace, false)) Toggle(v, Abort);
        for (int i = 0; i < CustomKeys.Length; i++)
            if (ImGui.IsKeyPressed(CustomKeys[i], false)) Toggle(v, Custom + i);
    }
}
