using System.Numerics;
using System.Text.Json;
using Brutal.Numerics;
using BepuUtilities;
using HarmonyLib;
using KSA;
using KSA.Aero;

namespace Campaign.Ksa;

/// <summary>
/// Fairings on ported KSP fairing bases. In KSP the player draws the shell by hand; here the base wears the shell
/// that fits what stands on it, as the Procedural Fairings mod's do: the narrowest, then the shortest, that clears
/// every collider of the load.
/// <para>
/// The game cannot make a mesh once it is running, so the shells are made beforehand (tools/port_ksp_parts.py):
/// one ladder of widths and lengths for each fairing skin of the KSP install, made for a rim of one metre
/// (<c>ported/Shells/shells.json</c>), and worn by every base of that skin at the base's own size, with the
/// game's own part scale (<c>ported/&lt;mod&gt;/fairings.json</c> says which family a base wears, how wide its
/// rim is and how wide its shell may bulge). Each shell is two halves that are parts of their own, hung on the
/// base, each with a decoupler that throws it sideways, as fast at any size. Scaled, a half weighs as its volume:
/// a larger shell has a thicker wall, as KSP's larger bases have heavier ones. The halves are
/// put on, changed and taken off by this file as the vehicle changes in the editor; the player cannot pick them
/// (they would be in the way of everything inside) and finds them in the staging list, where they first stand in
/// a stage of their own after all others. In the editor the half nearer the eye is not drawn, so that what is
/// inside can be seen and worked on in the other.
/// </para>
/// <para>
/// A half collides as a solid: that is what the game's aerodynamics take their shape from, so a closed fairing
/// flies as its pointed arch and what is inside meets no air. What it covers stands inside that solid, so a half
/// let go passes through its vehicle until it is clear of it. Re-entry heating (Reentry.cs) treats a pair of
/// halves as one cover.
/// </para>
/// </summary>
internal static class Fairings
{
    /// <summary>Flat: it goes out from the rim as a shelf, under a load wider than the base that sits right on it;
    /// else it widens as a cone.</summary>
    private sealed record Shell(string Id, double Radius, double Wall, double[][] Inside, bool Flat = false);

    /// <summary>A base: where the shell stands on it, in its own frame, how wide its rim is in metres, how wide its
    /// shell may bulge in rims, and the family of shells it wears; of that family, those it may wear, the first to
    /// fit first. A shell's own measures are in rims.</summary>
    private sealed record Base(double[] Foot, double Radius, double Widest, string Family)
    {
        internal Shell[] Shells = [];
    }

    // The room left between the load and the inside of the shell.
    private const double Clearance = 0.04;

    private static readonly Dictionary<string, Base> Bases = [];
    private static readonly HashSet<string> ShellIds = [];
    private static int _seen, _fitted;
    // The halves not drawn in the editor, and the same as they are being worked out for this frame.
    private static HashSet<Part> _cut = [], _cutNow = [];

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        var families = new Dictionary<string, Shell[]>();
        foreach (string file in Directory.GetFiles(ported, "shells.json", SearchOption.AllDirectories))
            foreach (var (family, shells) in JsonSerializer.Deserialize<Dictionary<string, Shell[]>>(File.ReadAllText(file)) ?? [])
            {
                families[family] = shells;
                foreach (var shell in shells) ShellIds.Add(shell.Id);
            }
        foreach (string file in Directory.GetFiles(ported, "fairings.json", SearchOption.AllDirectories))
            foreach (var (part, fairing) in JsonSerializer.Deserialize<Dictionary<string, Base>>(File.ReadAllText(file)) ?? [])
            {
                if (fairing.Family is null || !families.TryGetValue(fairing.Family, out var shells) || !(fairing.Radius > 0))
                {
                    Log.Error($"fairings: no shells for {part} (family {fairing.Family ?? "none"}): port the parts again (tools/port_ksp_parts.py).");
                    continue;
                }
                // The narrowest first, a cone before a shelf, and of those the shortest: the first that fits is the one to wear.
                fairing.Shells = [.. shells.Where(shell => shell.Radius <= fairing.Widest + 1e-6).OrderBy(shell => shell.Radius).ThenBy(shell => shell.Flat).ThenBy(shell => shell.Wall)];
                if (fairing.Shells.Length > 0) Bases[part] = fairing;
            }
        if (Bases.Count == 0) return;
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnFrame)),
            postfix: new HarmonyMethod(typeof(Fairings), nameof(AfterEditorFrame)));
        // The one with the sub-part hit: the editor's pick of what is under the mouse.
        harmony.Patch(typeof(Part).GetMethods().Single(method => method.Name == nameof(Part.RayCastEgo) && method.GetParameters().Length == 10),
            prefix: new HarmonyMethod(typeof(Fairings), nameof(BeforeRay)));
        harmony.Patch(AccessTools.Method(typeof(PartTreeRenderData), "ComputeMatrixFromFullPart"),
            postfix: new HarmonyMethod(typeof(Fairings), nameof(AfterDrawnPlace)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.Dispose)),
            prefix: new HarmonyMethod(typeof(Fairings), nameof(BeforeEditorCloses)));
        harmony.Patch(AccessTools.Method(typeof(CollisionAvoidancePair), nameof(CollisionAvoidancePair.Link)),
            postfix: new HarmonyMethod(typeof(Fairings), nameof(AfterLink)));
        harmony.Patch(AccessTools.Method(typeof(Decoupler), nameof(Decoupler.SetScale)), postfix: new HarmonyMethod(typeof(Fairings), nameof(AfterPushScaled)));
        Log.Info($"fairings: {Bases.Count} base(s), {ShellIds.Count} shells to fit.");
    }

    internal static bool IsShell(Part part) => ShellIds.Contains(part.Template.Id);

    /// <summary>This half is left out of the editor's picture, for the sake of what is behind it.</summary>
    internal static bool IsCutAway(Part part) => _cut.Contains(part);

    /// <summary>Gives every fairing base of a vehicle the shell that fits what it carries now. True when something changed.</summary>
    internal static bool Fit(PartTree tree)
    {
        List<Part>? stands = null;
        foreach (var part in tree.Parts)
            if (!part.IsSubPart && Bases.ContainsKey(part.Template.Id)) (stands ??= []).Add(part);
        if (stands is null) return false;
        bool changed = false;
        tree.BeginBulkChange();
        try
        {
            foreach (var stand in stands) changed |= Dress(tree, stand, Bases[stand.Template.Id]);
        }
        finally
        {
            tree.EndBulkChange();
        }
        if (changed) tree.SequenceList.ResetCaches();
        return changed;
    }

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
        CutAway(__instance, tree);
    }

    // Of each pair of halves the one nearer the eye is not drawn. It stays so until the other is clearly the
    // nearer, or the picture would flicker when the shell is looked at edge on.
    private static void CutAway(VehicleEditor editor, PartTree tree)
    {
        _cutNow.Clear();
        if (editor.EditorCamera is { } camera)
        {
            var toEye = editor.EditingSpace.GetMatrixAsmb2Ego(camera);
            foreach (var part in tree.Parts)
            {
                if (part.IsSubPart || !IsShell(part) || part.TreeParent is not { } stand) continue;
                Part? mate = null;
                foreach (var other in stand.TreeChildren)
                    if (other != part && IsShell(other)) mate = other;
                if (mate is null || _cutNow.Contains(mate)) continue;
                double mine = Away(part), theirs = Away(mate);
                bool cut = _cut.Contains(part) ? mine < theirs + 0.1 : !_cut.Contains(mate) ? mine < theirs : mine < theirs - 0.1;
                _cutNow.Add(cut ? part : mate);

                // How far from the eye (which is where that frame starts) the middle of a half is.
                double Away(Part half)
                {
                    var at = half.PositionVehicleAsmb + new double3(1, 0.5, 0).Transform(half.Asmb2VehicleAsmb);
                    return new double3(at.X * toEye.M11 + at.Y * toEye.M21 + at.Z * toEye.M31 + toEye.M41,
                        at.X * toEye.M12 + at.Y * toEye.M22 + at.Z * toEye.M32 + toEye.M42,
                        at.X * toEye.M13 + at.Y * toEye.M23 + at.Z * toEye.M33 + toEye.M43).Length();
                }
            }
        }
        if (_cutNow.SetEquals(_cut)) return;
        (_cut, _cutNow) = (_cutNow, _cut);
        tree.RenderData.InvalidateMembership();
    }

    // Where the game is about to draw a part: a half that is cut away is drawn as nothing.
    private static void AfterDrawnPlace(Part inPart, ref double4x4 __result)
    {
        if (_cut.Count != 0 && _cut.Contains(inPart.FullPart)) __result = double4x4.CreateScale(double3.Zero);
    }

    // Leaving the editor, to fly or not: every half is drawn again.
    private static void BeforeEditorCloses(VehicleEditor __instance)
    {
        if (_cut.Count == 0) return;
        _cut.Clear();
        __instance.EditingSpace?.Parts?.RenderData.InvalidateMembership();
    }

    // The mouse goes through a shell in the editor: it is not the player's to move, and it hides what is.
    private static bool BeforeRay(Part __instance, ref bool __result)
    {
        if (Program.Editor is null || !IsShell(__instance)) return true;
        __result = false;
        return false;
    }

    // Two vehicles just parted: the game lets them touch again as soon as the push of the decoupler allows. A
    // half that still reaches into its vehicle (or into its other half) touches nothing of it until it is clear.
    private static void AfterLink(VehicleUpdateState a, VehicleUpdateState b, CollisionAvoidancePair __result)
    {
        if (Loose(a) || Loose(b)) __result.SuppressAllContacts = true;

        static bool Loose(VehicleUpdateState state) => state.ReadOnlyVehicle.Parts is { Root: { } root } && IsShell(root);
    }

    // A half worn larger weighs as its volume, and the game makes its decoupler push as its area: it would leave
    // the slower the larger it is. Pushed as it weighs, a half leaves as fast at any size.
    private static void AfterPushScaled(Decoupler __instance)
    {
        if (__instance.Parent?.FullPart is { } half && IsShell(half)) __instance.Force *= (float)half.Scale.X;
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

    private static bool Dress(PartTree tree, Part stand, Base fairing)
    {
        var worn = new List<Part>();
        foreach (var child in stand.TreeChildren)
            if (IsShell(child)) worn.Add(child);
        var toVehicle = stand.Asmb2VehicleAsmb;
        // The rim in metres, as the base stands (the player may have scaled it): the size its shell is worn at.
        double size = stand.Scale.X * fairing.Radius;
        var foot = stand.PositionVehicleAsmb + (stand.Scale.X * new double3(fairing.Foot[0], fairing.Foot[1], fairing.Foot[2])).Transform(toVehicle);
        var want = Choose(tree, stand, fairing, foot, double3.UnitX.Transform(toVehicle), size);
        if (want is null ? worn.Count == 0 : worn.Count == 2 && worn.TrueForAll(half => half.Template.Id == want.Id && Math.Abs(half.Scale.X - size) < 1e-9 * size)) return false;

        // The stage the player gave the old halves is the new ones'.
        int sequence = 0;
        foreach (var half in worn)
        {
            foreach (var staged in half.SubtreeModules.GetUsing<ISequenced>()) sequence = Math.Max(sequence, staged.Sequence);
            if (half.Disconnect()) half.Tree?.Dispose();
        }
        if (want is null) return true;
        if (sequence <= 0)
        {
            foreach (var part in tree.Parts)
                if (!part.IsSubPart)
                    foreach (var staged in part.SubtreeModules.GetUsing<ISequenced>()) sequence = Math.Max(sequence, staged.Sequence);
            sequence++;
        }
        var template = ModLibrary.Get<PartTemplate>(want.Id);
        int together = Part.GetNextSequenceGroupId();
        for (int side = 0; side < 2; side++)
        {
            var half = new Part(want.Id, template);
            half.Asmb2ParentAsmb = half.Asmb2ParentAsmbSafe = doubleQuat.CreateFromAxisAngle(double3.UnitX, side * Math.PI).Concatenate(toVehicle);
            half.PositionParentAsmb = half.PositionParentAsmbSafe = foot;
            if (!Part.Connection.ConnectSurfaceMount(half, stand) || !stand.AddChild(half))
            {
                Log.Error($"fairings: could not hang {want.Id} on {stand.DisplayName}.");
                continue;
            }
            half.Scale = new double3(size);
            half.RefreshScale();
            half.UpdateBounds();
            half.SetStage(stand.Stage);
            half.SetAllSubtreeModulesSequence(sequence);
            half.SetSequenceGroup(together);
        }
        return true;
    }

    /// <summary>The shell that clears the load, or none when nothing stands on the base. A load too wide for any
    /// gets the widest, as long as the load is high. The load is measured in rims (size: a rim in metres).</summary>
    private static Shell? Choose(PartTree tree, Part stand, Base fairing, double3 foot, double3 up, double size)
    {
        var load = Load(stand);
        if (load.Count == 0) return null;
        // Where the load reaches, as the game's aerodynamics see it: every corner of every collider, by its
        // height above the foot of the shell and its distance from the axis, in the base's own measure.
        var parts = new List<Part>();
        foreach (var part in tree.Parts)
            if (!part.IsSubPart) parts.Add(part);
        var reach = new List<(double Height, double Out)>();
        using var source = AeroMeshSource.Gather(tree);
        var shapes = source.Shapes;
        for (int i = 0; i < shapes.Count; i++)
        {
            if (!load.Contains(parts[shapes.SourcePartIndices[i]])) continue;
            var shape = shapes.Shapes[i];
            switch (shape.Kind)
            {
                case AeroShapeKind.Box:
                    for (int corner = 0; corner < 8; corner++)
                        Add(shape.HalfExtents * new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1), 0);
                    break;
                case AeroShapeKind.Sphere:
                    Add(Vector3.Zero, shape.Radius);
                    break;
                case AeroShapeKind.Capsule:
                    Add(new Vector3(0, shape.HalfLength, 0), shape.Radius);
                    Add(new Vector3(0, -shape.HalfLength, 0), shape.Radius);
                    break;
                case AeroShapeKind.Cylinder:
                    for (int step = 0; step < 16; step++)
                    {
                        var (sin, cos) = MathF.SinCos(step * MathF.PI / 8);
                        Add(new Vector3(shape.Radius * cos, shape.HalfLength, shape.Radius * sin), 0);
                        Add(new Vector3(shape.Radius * cos, -shape.HalfLength, shape.Radius * sin), 0);
                    }
                    break;
                default:
                    var points = shapes.Hulls[shape.HullIndex].Points;
                    for (int bundle = 0; bundle < points.Length; bundle++)
                        for (int slot = 0; slot < Vector<float>.Count; slot++)
                        {
                            Vector3Wide.ReadSlot(ref points[bundle], slot, out var point);
                            Add(point, 0);
                        }
                    break;
            }

            void Add(Vector3 local, double round)
            {
                var at = Vector3.Transform(local, shape.Orientation) + shape.Position;
                var from = new double3(at.X, at.Y, at.Z) - foot;
                double height = double3.Dot(from, up), aside = (from - height * up).Length();
                // What is below the foot the shell does not cover; what stands on the rim, no wider than the rim,
                // is where the shell starts.
                if (height < 0 || (height < 0.3 * size && aside + round <= size + Clearance)) return;
                reach.Add((height / size, (aside + round) / size));
                if (round > 0) reach.Add(((height + round) / size, aside / size));
            }
        }
        if (reach.Count == 0) return null;
        foreach (var shell in fairing.Shells)
            if (Holds(shell, reach, Clearance / size)) return shell;
        double top = reach.Max(point => point.Height);
        return fairing.Shells.FirstOrDefault(shell => shell.Radius == fairing.Shells[^1].Radius && shell.Flat == fairing.Shells[^1].Flat && shell.Inside[^1][0] >= top)
            ?? fairing.Shells[^1];
    }

    private static bool Holds(Shell shell, List<(double Height, double Out)> reach, double clearance)
    {
        var inside = shell.Inside;
        foreach (var (height, aside) in reach)
        {
            if (height < inside[0][0]) continue;  // Under the shelf of a shell that goes out flat: not in it.
            int above = 1;
            while (above < inside.Length && inside[above][0] < height) above++;
            if (above == inside.Length) return false;
            double[] low = inside[above - 1], high = inside[above];
            double room = high[0] > low[0] ? low[1] + (high[1] - low[1]) * (height - low[0]) / (high[0] - low[0]) : Math.Min(low[1], high[1]);
            if (aside + clearance > room) return false;
        }
        return true;
    }

    /// <summary>What stands on the base: all that hangs on its top joint, whichever way the vehicle was built.</summary>
    private static HashSet<Part> Load(Part stand)
    {
        var load = new HashSet<Part>();
        Part? first = null;
        foreach (var joint in stand.Connectors)
            if (joint.Id == "stack_top") first = joint.Connection?.OtherPart(stand);
        if (first is null) return load;
        if (first != stand.TreeParent)
        {
            Collect(first, load);
            return load;
        }
        var below = new HashSet<Part>();
        Collect(stand, below);
        foreach (var part in stand.Tree!.Parts)
            if (!part.IsSubPart && !below.Contains(part)) load.Add(part);
        return load;

        static void Collect(Part part, HashSet<Part> into)
        {
            into.Add(part);
            foreach (var child in part.TreeChildren) Collect(child, into);
        }
    }
}
