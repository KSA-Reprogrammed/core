using System.Text.Json;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Engine shrouds, as KSP's ModuleJettison (isFairing): an engine with something on its bottom joint wears the
/// shroud of its model, and the shroud stays with that part when the stages part, so it falls with the stage below
/// and the engine fires bare. KSP keeps the shroud in the engine's model and hands it over at launch; the game here
/// cannot move a mesh between vehicles, so the shroud is a part of its own (tools/port_ksp_parts.py, shroud_of),
/// hung on the part below in the engine's own place, size and turn. Like KSP's, it has no collider and no mass, and
/// it is not a part the player handles: the mouse goes through it, it counts for nothing at launch.
/// <c>ported/&lt;mod&gt;/shrouds.json</c>: engine part id to its shroud's part id and the joint below the engine.
/// </summary>
internal static class Shrouds
{
    /// <summary>What an engine wears: the shroud's part id and the engine's joint below.</summary>
    private sealed record Wear(string Shroud, string Joint);

    private static readonly Dictionary<string, Wear> Of = [];
    private static readonly HashSet<string> Ids = [];
    private static int _seen, _fitted;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        foreach (string file in Directory.GetFiles(ported, "shrouds.json", SearchOption.AllDirectories))
            foreach (var (engine, wear) in JsonSerializer.Deserialize<Dictionary<string, Wear>>(File.ReadAllText(file)) ?? [])
            {
                Of[engine] = wear;
                Ids.Add(wear.Shroud);
            }
        if (Of.Count == 0) return;
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnFrame)),
            postfix: new HarmonyMethod(typeof(Shrouds), nameof(AfterEditorFrame)));
        harmony.Patch(typeof(Part).GetMethods().Single(method => method.Name == nameof(Part.RayCastEgo) && method.GetParameters().Length == 10),
            prefix: new HarmonyMethod(typeof(Shrouds), nameof(BeforeRay)));
        Log.Info($"shrouds: {Of.Count} engine(s) wear one.");
    }

    internal static bool IsShroud(Part part) => Ids.Contains(part.Template.Id);

    /// <summary>True when this shroud still surrounds its engine (or heat shield) on the same vehicle.</summary>
    internal static bool IsWorn(Part shroud, ReadOnlySpan<Part> parts)
    {
        if (!Ids.Contains(shroud.Template.Id)) return false;
        foreach (var part in parts)
            if (part != shroud && Covers(shroud, part)) return true;
        return false;
    }

    /// <summary>True when <paramref name="shroud"/> is the shroud currently worn by <paramref name="part"/>.</summary>
    internal static bool Covers(Part shroud, Part part) =>
        Of.TryGetValue(part.Template.Id, out var wear) && wear.Shroud == shroud.Template.Id && Same(shroud, part);

    /// <summary>Puts on every shroud the vehicle's engines should wear and takes off the others. True when something changed.</summary>
    internal static bool Fit(PartTree tree)
    {
        var wanted = new List<(Part Engine, Part Below, string Id)>();
        var worn = new List<Part>();
        foreach (var part in tree.Parts)
        {
            if (part.IsSubPart) continue;
            if (Ids.Contains(part.Template.Id)) worn.Add(part);
            else if (Of.TryGetValue(part.Template.Id, out var wear))
                foreach (var joint in part.Connectors)
                    if (joint.Id == wear.Joint && joint.Connection?.OtherPart(part).FullPart is { } below && !IsShroud(below))
                        wanted.Add((part, below, wear.Shroud));
        }
        if (wanted.Count == 0 && worn.Count == 0) return false;
        bool changed = false;
        tree.BeginBulkChange();
        try
        {
            foreach (var shroud in worn)
            {
                int match = wanted.FindIndex(want => want.Id == shroud.Template.Id && shroud.TreeParent == want.Below && Same(shroud, want.Engine));
                if (match >= 0) wanted.RemoveAt(match);
                else
                {
                    if (shroud.Disconnect()) shroud.Tree?.Dispose();
                    changed = true;
                }
            }
            foreach (var (engine, below, id) in wanted)
            {
                var shroud = new Part(id, ModLibrary.Get<PartTemplate>(id));
                shroud.Asmb2ParentAsmb = shroud.Asmb2ParentAsmbSafe = engine.Asmb2VehicleAsmb;
                shroud.PositionParentAsmb = shroud.PositionParentAsmbSafe = engine.PositionVehicleAsmb;
                if (!Part.Connection.ConnectSurfaceMount(shroud, below) || !below.AddChild(shroud))
                {
                    Log.Error($"shrouds: could not hang {id} on {below.DisplayName}.");
                    continue;
                }
                shroud.Scale = engine.Scale;
                shroud.RefreshScale();
                shroud.UpdateBounds();
                shroud.SetStage(below.Stage);
                changed = true;
            }
        }
        finally
        {
            tree.EndBulkChange();
        }
        return changed;
    }

    private static bool Same(Part shroud, Part engine) =>
        (shroud.PositionVehicleAsmb - engine.PositionVehicleAsmb).LengthSquared() < 1e-12 && shroud.Scale == engine.Scale
        && Math.Abs(doubleQuat.Dot(shroud.Asmb2VehicleAsmb, engine.Asmb2VehicleAsmb)) > 1 - 1e-12;

    // In the editor, once what was changed has come to rest (a part being dragged changes every frame).
    private static void AfterEditorFrame(VehicleEditor __instance)
    {
        if (__instance.EditingSpace?.Parts is not { Root: not null } tree) return;
        int mark = Mark(tree);
        if (mark != _seen) _seen = mark;
        else if (mark != _fitted)
        {
            if (Fit(tree)) __instance.IsChangeStartOrEnd = true;
            _fitted = _seen = Mark(tree);
        }
    }

    // The mouse goes through a shroud in the editor: the engine inside is what the player means.
    private static bool BeforeRay(Part __instance, ref bool __result)
    {
        if (Program.Editor is null || !IsShroud(__instance)) return true;
        __result = false;
        return false;
    }

    private static int Mark(PartTree tree)
    {
        var mark = new HashCode();
        foreach (var part in tree.Parts)
        {
            if (part.IsSubPart) continue;
            mark.Add(part.InstanceId);
            mark.Add(part.PositionParentAsmb);
            mark.Add(part.Asmb2ParentAsmb);
            mark.Add(part.Scale);
        }
        return mark.ToHashCode();
    }
}
