using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Keeps locked and unmapped parts out of flight in campaign mode. The rule is enforced where a craft
/// becomes a vehicle, whatever its origin (built, imported from a vehicle save, duplicated or restored by
/// undo); the editor additionally refuses to spawn a locked part so the lock is visible while building.
/// Debug spawning through the terminal is outside enforcement scope.
/// </summary>
internal static class LaunchGuard
{
    /// <summary>The most recent refusal, for the campaign window. Cleared by the next permitted launch.</summary>
    internal static string LastRefusal { get; private set; } = "";
    internal static int RefusalCount { get; private set; }
    internal static event Action<string, object>? Reported;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), "FinalizeExit"),
            prefix: new HarmonyMethod(typeof(LaunchGuard), nameof(BeforeEditorExit)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.Dispose)),
            prefix: new HarmonyMethod(typeof(LaunchGuard), nameof(BeforeEditorDispose)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.SpawnPart)),
            prefix: new HarmonyMethod(typeof(LaunchGuard), nameof(BeforeSpawnPart)));
        harmony.Patch(AccessTools.Method(typeof(Program), "OnFrameEditor"),
            prefix: new HarmonyMethod(typeof(LaunchGuard), nameof(BeforeEditorOpens)));
        harmony.Patch(AccessTools.Method(typeof(VehicleLaunchMenu), "LaunchVehicle"),
            prefix: new HarmonyMethod(typeof(LaunchGuard), nameof(BeforeLaunchMenu)));
        harmony.Patch(AccessTools.Method(typeof(InputEvents.CreateVehicleData), nameof(InputEvents.CreateVehicleData.Apply)),
            prefix: new HarmonyMethod(typeof(LaunchGuard), nameof(BeforeVehicleCreated)));
    }

    /// <summary>Parts of a craft that may not fly in the current campaign. Empty when there is no campaign.</summary>
    internal static IReadOnlyList<LaunchProblem> Check(PartTree tree)
    {
        if (CampaignRuntime.State is not { } state) return [];
        var ids = new List<string>(tree.Parts.Length);
        foreach (var part in tree.Parts)
            // Of their engine, base or pod, as in KSP: not parts of their own (a pod's interior comes with it).
            if (!Shrouds.IsShroud(part) && !Fairings.IsShell(part) && !part.IsAttachedInternal) ids.Add(part.Template.Id);
        // As it would stand on the pad, tanks as filled in the editor: kilograms to tonnes.
        double tonnes = (tree.ComputeInertMassPropertiesAsmb().Props.Mass + tree.ComputePropellantMassPropertiesAsmb().Props.Mass) / 1000.0;
        // Its size as it would stand there: X is up, the widest of the other two across.
        var (min, max) = tree.ComputeSpawnBoundingBoxAsmb();
        return CampaignRules.CheckLaunch(state, CampaignRuntime.Content, ids, tonnes, Career.Hall, Career.Pad,
            Math.Max(max.Y - min.Y, max.Z - min.Z), max.X - min.X);
    }

    private static bool Permit(PartTree tree, string origin)
    {
        var problems = Check(tree);
        string refusal = CampaignRules.Describe(problems, CampaignRuntime.PartName);
        // The craft is paid for where it becomes a vehicle, once: the launch menu only asks whether it could be
        // (its vehicle is made by the creation event, which pays), and an edit to a vehicle already flying is free.
        if (problems.Count == 0 && CampaignRuntime.State is { } state && origin is "editor-launch" or "vehicle-created" or "launch-menu")
        {
            double cost = Economy.Value(tree);
            refusal = CampaignRules.PayForLaunch(state, CampaignRuntime.Content, cost).Error ?? "";
            if (refusal.Length == 0 && origin != "launch-menu" && state.Mode != CampaignMode.Sandbox && cost > 0)
            {
                // What the strategies in force make of the price, and of our standing; paid in any case once the craft exists.
                double bill = CampaignRules.LaunchCost(state, CampaignRuntime.Content, cost);
                CampaignRuntime.Enqueue(s => CampaignRules.PayForLaunch(s, CampaignRuntime.Content, cost) is { Ok: true } paid ? paid
                    : new(s with { Funds = Math.Max(s.Funds - bill, 0) }, null));
                CampaignRuntime.Say($"Launched for {bill:N0} funds.");
            }
        }
        if (refusal.Length == 0)
        {
            LastRefusal = "";
            if (origin is not ("launch-menu" or "editor-apply")) Launch.Revert.Await(tree.Root);
            return true;
        }
        LastRefusal = refusal;
        RefusalCount++;
        Log.Info($"{LastRefusal} [{origin}]");
        TimedAlert.CreateWarning(LastRefusal, 8);
        Reported?.Invoke("launch-refused", new { Origin = origin, Message = LastRefusal, Parts = problems.Select(p => p.PartId).ToArray() });
        return false;
    }

    // A vehicle that exists is paid for as it stands: in a paid career the editor does not open on it. Only this
    // path opens the editor on the controlled vehicle; every way to build a new one makes its editor itself.
    private static void BeforeEditorOpens()
    {
        if (!Program.EditorFlag || Program.Editor is not null || Program.ControlledVehicle is null
            || CampaignRuntime.State is not { Mode: not CampaignMode.Sandbox }) return;
        Program.EditorFlag = false;
        TimedAlert.CreateWarning("A launched vehicle cannot be edited in a career. Build a new one at the space center.", 6);
        Reported?.Invoke("edit-refused", new { Vehicle = Program.ControlledVehicle.Id });
    }

    // Leaving the editor either launches a new vehicle or applies the edit to an existing one.
    private static bool BeforeEditorExit(VehicleEditor __instance, bool launchNewVehicle) =>
        !(launchNewVehicle || __instance.ExistingVehicle is not null)
        || __instance.EditingSpace.Parts is not { } tree
        || Permit(tree, launchNewVehicle ? "editor-launch" : "editor-apply");

    // Backstop for any path that closes the editor with a pending launch without passing through FinalizeExit.
    private static void BeforeEditorDispose(VehicleEditor __instance)
    {
        if (__instance.LaunchNewVehicle && __instance.ExistingVehicle is null
            && __instance.EditingSpace.Parts is { } tree && !Permit(tree, "editor-dispose"))
            __instance.LaunchNewVehicle = false;
    }

    private static bool BeforeSpawnPart(PartTemplate partTemplate)
    {
        if (CampaignRuntime.State is not { } state
            || CampaignRules.IsPartAvailable(state, CampaignRuntime.Content, partTemplate.Id)) return true;
        string message = CampaignRuntime.Content.TryNodeForPart(partTemplate.Id, out var node)
            ? $"{CampaignRuntime.PartName(partTemplate.Id)} is locked. Research \"{node.Title}\" first."
            : $"{CampaignRuntime.PartName(partTemplate.Id)} is not part of this campaign.";
        TimedAlert.CreateWarning(message, 6);
        Reported?.Invoke("part-spawn-refused", new { PartId = partTemplate.Id, Message = message });
        return false;
    }

    private static bool BeforeLaunchMenu(PartTree partTree) => Permit(partTree, "launch-menu");

    // Backstop on the queued creation event itself (launch menu, duplicate).
    private static bool BeforeVehicleCreated(ref InputEvents.CreateVehicleData __instance) =>
        __instance.Template is not null || __instance.Root?.Tree is not { } tree || Permit(tree, "vehicle-created");
}
