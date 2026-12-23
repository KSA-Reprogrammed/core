using System.Text.Json;
using Brutal.Numerics;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Builds vehicles from blueprints: the <c>crafts/*.json</c> files beside the mod, made
/// from KSP craft files. A blueprint only says which part stands where and
/// what it is joined to; the vehicle is assembled here with the game's own parts, joints, staging and fuel lines,
/// and saved the way the editor saves one, so it appears in the game's vehicle list like any craft the player built.
/// <para>A blueprint is built once; it is built again when its file changes.</para>
/// </summary>
internal static class CraftImport
{
    private sealed record Blueprint(string Name, Plan[] Parts, int[][]? Links);

    /// <summary>One part: its pose in the vehicle, the part it hangs on, and the joints used on both. No joint on
    /// the parent means it sits on the parent's surface. Fires is KSP's stage number: the highest goes first.</summary>
    private sealed record Plan(string Part, double[] Position, double[] Rotation, int Parent, string? ParentJoint, string? Joint, int Fires);

    private static bool done;

    /// <summary>Call from the main thread once the game's content and vehicle list are loaded.</summary>
    internal static void BuildNew()
    {
        if (done) return;
        done = true;
        string folder = Path.Combine(ModFolders.Content, "crafts");
        if (!Directory.Exists(folder)) return;
        foreach (string file in Directory.GetFiles(folder, "*.json"))
        {
            string stamp = ModFolders.Setting(Path.GetFileName(file) + ".built"), written = File.GetLastWriteTimeUtc(file).Ticks.ToString();
            if (File.Exists(stamp) && File.ReadAllText(stamp) == written) continue;
            try
            {
                var blueprint = JsonSerializer.Deserialize<Blueprint>(File.ReadAllText(file)) ?? throw new InvalidDataException("empty blueprint");
                Log.Info($"craft '{blueprint.Name}' built: {Build(blueprint)}");
                File.WriteAllText(stamp, written);
            }
            catch (Exception e)
            {
                Log.Error($"craft blueprint {Path.GetFileName(file)} could not be built: {e.Message}");
            }
        }
    }

    /// <summary>Assembles and saves one vehicle; returns a one-line account for the log.</summary>
    private static string Build(Blueprint blueprint)
    {
        var parts = new Part[blueprint.Parts.Length];
        double gap = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            var plan = blueprint.Parts[i];
            var part = parts[i] = new Part(plan.Part, ModLibrary.Get<PartTemplate>(plan.Part));
            // A full part's pose is the vehicle's own frame, whatever it hangs on.
            part.Asmb2ParentAsmb = part.Asmb2ParentAsmbSafe = new doubleQuat(plan.Rotation[0], plan.Rotation[1], plan.Rotation[2], plan.Rotation[3]);
            part.PositionParentAsmb = part.PositionParentAsmbSafe = new double3(plan.Position[0], plan.Position[1], plan.Position[2]);
            if (plan.Parent < 0)
            {
                part.CreateOwnTree();
                continue;
            }
            var parent = parts[plan.Parent];
            bool joined;
            if (plan.ParentJoint is null)
            {
                joined = Part.Connection.ConnectSurfaceMount(part, parent);
            }
            else
            {
                var theirs = Joint(parent, plan.ParentJoint);
                var ours = Joint(part, plan.Joint ?? "");
                joined = Part.Connection.Connect(theirs, ours);
                gap = Math.Max(gap, (theirs.PositionVehicleAsmb - ours.PositionVehicleAsmb).Length());
            }
            if (!joined || !parent.AddChild(part, recomputeDerivedData: false))
                throw new InvalidDataException($"part {i} ({plan.Part}) could not be joined to part {plan.Parent} ({blueprint.Parts[plan.Parent].Part})");
        }

        var tree = parts[0].Tree ?? throw new InvalidDataException("the blueprint has no root part");
        tree.ReinitializeDerivedValues();

        // Staging. KSP fires its highest stage first, the game its lowest sequence; a part KSP never stages is
        // switched off rather than left to fire with the first.
        int last = blueprint.Parts.Max(p => p.Fires);
        for (int i = 0; i < parts.Length; i++)
        {
            foreach (ISequenced module in parts[i].SubtreeModules.GetUsing<ISequenced>())
            {
                int fires = blueprint.Parts[i].Fires;
                module.Sequence = last - Math.Max(fires, 0) + 1;
                if (fires < 0 && module is IEnable switched) switched.SetIsEnabled(false);
            }
        }
        tree.SequenceList.ResetCaches();

        // Which tanks an engine may drain follows from the decouplers, as in the editor; fuel lines add to that.
        tree.ResourceGroupList.CalculateStages();
        int lines = 0;
        foreach (int[] link in blueprint.Links ?? [])
            if (tree.FuelLinks.Add(parts[link[0]], parts[link[1]], FuelLinkFlow.AToB)) lines++;
        tree.ReinitializeDerivedValues();
        tree.ApplyTankAssignments();
        // What the editor puts on by itself: a KSP craft file names neither.
        Fairings.Fit(tree);
        Shrouds.Fit(tree);

        if (UncompressedVehicleSave.FromRootPart(tree, blueprint.Name) is null)
            throw new InvalidDataException("the game could not save the vehicle");
        string account = $"{parts.Length} parts, {tree.SequenceList.Count} stages, {lines} fuel lines, joints within {gap * 1000:0.#} mm";
        tree.Dispose();
        return account;
    }

    private static Part.Connector Joint(Part part, string key)
    {
        foreach (var connector in part.Connectors)
            if (connector.Id == key) return connector;
        throw new InvalidDataException($"part {part.Id} has no joint '{key}'");
    }
}
