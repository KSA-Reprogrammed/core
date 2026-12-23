using System.Reflection;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Mirror symmetry in the vehicle editor, as KSP has it beside radial symmetry. The game's own symmetry turns a
/// part's twin about the axis of what it is mounted on: right for fins round a rocket, wrong for wheels on the
/// two sides of a rover, where the twin of a wheel that points down then points up, or stands at the far corner
/// instead of straight across.
/// <para>
/// A mirrored twin stands straight across the vehicle's own middle plane (the one its nose and its pitch lie
/// in: X and Z of the vehicle), through the middle of what the part is mounted on. No part can be drawn
/// reflected, so the twin is the part itself, turned: reflected, and then turned about within itself across the
/// one of its own axes it is most alike on both sides of (as its bounds lie about its middle: for a wheel
/// mounted by its back the way it rolls, for a gear mounted by its top its width, or its length where its wheel
/// stands off to one side). For a part truly alike on both sides of that axis the two are the same thing: a
/// wheel keeps its down, its outward side and its way of rolling. A part placed in the plane itself gets no twin.
/// </para>
/// <para>
/// It is one more step of the game's own symmetry control, between 2 X and 3 X, on its button and its keys
/// alike, and the key the game keeps for toggling symmetry (R, as in KSP) goes straight to and from it. Under
/// the hood it is the game's symmetry of two: the game makes the twin, previews it, links the pair, and removes
/// one with the other; this file only poses the twin, in the preview, on placing, and again whenever the
/// editor's move and turn tools have moved one of a pair (the game would carry the other round the axis).
/// What is mounted on a mirrored part and moved with those tools afterwards is still carried round the axis.
/// </para>
/// </summary>
internal static class MirrorSymmetry
{
    // The step of the game's symmetry control that mirror shares with "2 X", and what the game writes on it.
    private const int Two = 1;
    private const string TwoLabel = "2 X", MirrorLabel = "MIRROR";
    // Nearer the plane than this (metres), a part is in it.
    private const double InPlane = 0.01;

    private static readonly doubleQuat AcrossY = doubleQuat.CreateFromAxisAngle(double3.UnitY, Math.PI);
    // Half a turn about each of a part's own axes.
    private static readonly doubleQuat[] Within =
        [doubleQuat.CreateFromAxisAngle(double3.UnitX, Math.PI), AcrossY, doubleQuat.CreateFromAxisAngle(double3.UnitZ, Math.PI)];

    // The other of a mirrored pair, and the axis of its own each is turned about within itself.
    private sealed record Pairing(Part Other, int Axis);
    private static readonly AccessTools.FieldRef<VehicleEditor, int> Index = AccessTools.FieldRefAccess<VehicleEditor, int>("_symmetryIndex");
    private static readonly AccessTools.FieldRef<VehicleEditor, Part?> Ghost = AccessTools.FieldRefAccess<VehicleEditor, Part?>("_ghostSource");
    private static readonly FieldInfo Preview = AccessTools.Field(typeof(VehicleEditor), "_previewTarget");
    // Mirrored pairs, each of the two to the other: what the move and turn tools keep mirrored.
    private static readonly ConditionalWeakTable<Part, Pairing> Twins = [];
    private static PropertyInfo? _kind, _snapPart, _amount, _inherit;
    private static MethodInfo? _pressed;
    private static string[]? _labels;
    private static int _before;
    private static bool _inheritBefore, _complained;
    private static Part? _looked;

    /// <summary>Whether the symmetry of two is, for now, a mirror.</summary>
    internal static bool On { get; set; }

    internal static void Install(Harmony harmony)
    {
        try
        {
            _labels = (string[])AccessTools.Field(typeof(VehicleEditor), "_symmetryLabels").GetValue(null)!;
            var target = Preview.FieldType;
            (_kind, _snapPart, _amount, _inherit) = (target.GetProperty("Kind"), target.GetProperty("SnapPart"), target.GetProperty("SymmetryAmount"), target.GetProperty("Inherit"));
            if (_labels.Length <= Two || _labels[Two] != TwoLabel || _kind is null || _snapPart is null || _amount is null || _inherit is null)
                throw new InvalidOperationException("the editor's symmetry control is not as this file knows it");
            _pressed = AccessTools.Method(typeof(Input), "MatchPressed");
            var before = new HarmonyMethod(typeof(MirrorSymmetry), nameof(BeforeStep));
            harmony.Patch(AccessTools.Method(typeof(VehicleEditor), "DrawSymmetryToolbarButtons"), prefix: before, postfix: new HarmonyMethod(typeof(MirrorSymmetry), nameof(AfterButtons)));
            harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnKey)), prefix: before, postfix: new HarmonyMethod(typeof(MirrorSymmetry), nameof(AfterKey)));
            harmony.Patch(AccessTools.Method(typeof(VehicleEditor), "CreateRadialCopies"),
                prefix: new HarmonyMethod(typeof(MirrorSymmetry), nameof(BeforeCopies)), postfix: new HarmonyMethod(typeof(MirrorSymmetry), nameof(AfterCopies)));
            harmony.Patch(AccessTools.Method(typeof(VehicleEditor), "UpdateGhostRenderData"), prefix: new HarmonyMethod(typeof(MirrorSymmetry), nameof(BeforeGhosts)));
            harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnFrame)), postfix: new HarmonyMethod(typeof(MirrorSymmetry), nameof(AfterFrame)));
            var domain = AppDomain.CurrentDomain;
            domain.SetData("KsaMirrorSymmetry.Step", (Action<VehicleEditor, int>)StepBy);
            domain.SetData("KsaMirrorSymmetry.Toggle", (Action<VehicleEditor>)Toggle);
            domain.SetData("KsaMirrorSymmetry.IsOn", (Func<bool>)(() => On));
        }
        catch (Exception e)
        {
            Log.Error("mirror symmetry: the editor could not be reached, there is radial symmetry only. " + e.Message);
        }
    }

    /// <summary>Where a part's mirrored twin is and how it is turned, for a part mounted on something whose middle
    /// is there, turned about within itself across this axis of its own (0, 1, 2 for X, Y, Z). All in the vehicle's frame.</summary>
    internal static (double3 At, doubleQuat Turn) Twin(double3 at, doubleQuat turn, double3 middle, int axis) =>
        (new double3(at.X, 2 * middle.Y - at.Y, at.Z), (AcrossY * turn * Within[axis]).NormalizeOrIdentity());

    /// <summary>The mirrored twin of a part as it stands, mounted on another.</summary>
    internal static (double3 At, doubleQuat Turn) Twin(Part part, Part mount) =>
        Twin(part.PositionVehicleAsmb, part.Asmb2VehicleAsmb, mount.PositionVehicleAsmb, Axis(part));

    /// <summary>The axis of its own a part is most alike on both sides of: the one its bounds are best centred on,
    /// its Y before its X before its Z where they are as good.</summary>
    internal static int Axis(Part part)
    {
        var box = part.BoundingBoxPartAsmb;
        double Off(double low, double high, double later) => high - low < 1e-6 ? 1 : Math.Abs(low + high) / (high - low) + later;
        double x = Off(box.Min.X, box.Max.X, 0.02), y = Off(box.Min.Y, box.Max.Y, 0), z = Off(box.Min.Z, box.Max.Z, 0.04);
        return y <= x && y <= z ? 1 : x <= z ? 0 : 2;
    }

    /// <summary>What a step of the game's symmetry control comes to with mirror in it: from where it was to where
    /// the game has just put it, the step it should be on and whether that is mirror. Mirror follows 2 X and
    /// comes before 3 X, either way round; nothing else changes.</summary>
    internal static (int Index, bool Mirror) Stepped(int before, int now, bool mirror) => (before, now, mirror) switch
    {
        (Two, Two + 1, false) => (Two, true),
        (Two, Two - 1, true) => (Two, false),
        (Two + 1, Two, _) => (Two, true),
        _ => (now, false),
    };

    private static void BeforeStep(VehicleEditor __instance) => (_before, _inheritBefore) = (Index(__instance), __instance.InheritSymmetry);

    private static void AfterButtons(VehicleEditor __instance) => Step(__instance);

    // The key event is of a type this mod has no name for: taken as it comes, and shown to the game's own matcher.
    private static void AfterKey(VehicleEditor __instance, object __0, ref bool __result)
    {
        Step(__instance);
        if (__result || _pressed?.Invoke(null, [__0, InputAction.EditorToggleSymmetry]) is not true) return;
        // To mirror from anything else, and from mirror back to the plain two.
        On = Index(__instance) != Two || !On;
        Index(__instance) = Two;
        Label();
        __result = true;
    }

    private static void Step(VehicleEditor editor)
    {
        int now = Index(editor);
        if (now == _before) return;
        // The key that turns inheritance off puts the control back to none: that is not a step.
        (Index(editor), On) = editor.InheritSymmetry != _inheritBefore ? (now, false) : Stepped(_before, now, On);
        Label();
    }

    /// <summary>Steps an editor's symmetry control forward (+1) or backward (-1), including mirror between 2 X and 3 X.</summary>
    internal static void StepBy(VehicleEditor editor, int delta)
    {
        if (delta == 0) return;
        int before = Index(editor), count = _labels?.Length ?? 6;
        int raw = (before + (delta > 0 ? 1 : -1) + count) % count;
        (Index(editor), On) = Stepped(before, raw, On);
        Label();
    }

    /// <summary>Switches straight between mirror and plain 2 X, as the R key does.</summary>
    internal static void Toggle(VehicleEditor editor)
    {
        On = Index(editor) != Two || !On;
        Index(editor) = Two;
        Label();
    }

    /// <summary>Puts an editor's symmetry control on mirror, as stepping it there does.</summary>
    internal static string Show(VehicleEditor editor)
    {
        (Index(editor), On) = (Two, true);
        Label();
        return _labels?[Two] ?? "";
    }

    private static void Label()
    {
        if (_labels is not null) _labels[Two] = On ? MirrorLabel : TwoLabel;
    }

    // The game is about to make the twin of a part just placed with a symmetry of two: none, for one placed in the plane.
    private static bool BeforeCopies(Part grabbed, Part snapToPart, int symmetryAmount) =>
        !On || symmetryAmount != 2 || Math.Abs(grabbed.PositionVehicleAsmb.Y - snapToPart.PositionVehicleAsmb.Y) >= InPlane;

    // It has made it, turned about the axis: put straight across instead, with all that is mounted on it.
    private static void AfterCopies(Part grabbed, Part snapToPart, int symmetryAmount)
    {
        if (!On || symmetryAmount != 2 || Other(grabbed, snapToPart) is not { } twin) return;
        int axis = Axis(grabbed);
        Pose(twin, Twin(grabbed.PositionVehicleAsmb, grabbed.Asmb2VehicleAsmb, snapToPart.PositionVehicleAsmb, axis));
        Twins.AddOrUpdate(grabbed, new Pairing(twin, axis));
        Twins.AddOrUpdate(twin, new Pairing(grabbed, axis));
    }

    // The other part of the pair of two a part is in, about this base or about any.
    private static Part? Other(Part part, Part? about = null) => Pair(part, about)?.Other;

    private static (Part Other, Part Base)? Pair(Part part, Part? about = null)
    {
        if (part.SymmetryLink is not { Symmetries: { } groups }) return null;
        foreach (var group in groups)
            if (group is { Order: 2, Parts.Count: 2, Base: not null } && (about is null || group.Base == about) && group.Parts.Contains(part))
                return (group.Parts[0] == part ? group.Parts[1] : group.Parts[0], group.Base);
        return null;
    }

    // Moves a part there and turns it so, and all that is mounted on it with it, as one piece.
    private static void Pose(Part part, (double3 At, doubleQuat Turn) to)
    {
        var from = part.PositionVehicleAsmb;
        var turned = (to.Turn * doubleQuat.Inverse(part.Asmb2VehicleAsmb)).NormalizeOrIdentity();
        var nodes = new PartTreeIterator(part);
        while (nodes.GetNextNode() is { } node)
        {
            node.PositionParentAsmb = node.PositionParentAsmbSafe = (node.PositionVehicleAsmb - from).Transform(turned) + to.At;
            node.Asmb2ParentAsmb = node.Asmb2ParentAsmbSafe = (turned * node.Asmb2ParentAsmb).NormalizeOrIdentity();
        }
    }

    private static bool Same((double3 At, doubleQuat Turn) pose, Part part) =>
        (pose.At - part.PositionVehicleAsmb).Length() < 1e-4 && Math.Abs(doubleQuat.Dot(pose.Turn, part.Asmb2VehicleAsmb)) > 1 - 1e-9;

    // The twin of the part being dragged, as it will stand: drawn here in place of the game's, which turns it about the axis.
    private static bool BeforeGhosts(VehicleEditor __instance, ref double4x4 matrixVehicleAsmb2Ego, IViewport viewport, int frameIndex)
    {
        try
        {
            if (!On || Ghost(__instance) is not { Tree: { } tree } source || Preview.GetValue(__instance) is not { } target) return true;
            if (_kind!.GetValue(target)?.ToString() is not ("FaceSnap" or "ToSurface") || (int)_amount!.GetValue(target)! != 2 || _snapPart!.GetValue(target) is not Part mount) return true;
            if (Math.Abs(source.PositionVehicleAsmb.Y - mount.PositionVehicleAsmb.Y) < InPlane) return false;
            var twin = Twin(source, mount);
            var turn = (twin.Turn * doubleQuat.Inverse(source.Asmb2VehicleAsmb)).NormalizeOrIdentity();
            var across = (Turn: turn, Shift: twin.At - source.PositionVehicleAsmb.Transform(turn));
            var toEgo = matrixVehicleAsmb2Ego;
            Draw(across);
            // And, where what it is mounted on has twins of its own that pass on what is mounted on them, on each of those.
            if ((bool)_inherit!.GetValue(target)! && mount.SymmetryLink is { Symmetries: { } groups })
            {
                var seen = new HashSet<Part> { mount };
                foreach (var group in groups)
                    foreach (var sibling in group.Parts)
                    {
                        if (!seen.Add(sibling)) continue;
                        var round = (sibling.Asmb2VehicleAsmb * doubleQuat.Inverse(mount.Asmb2VehicleAsmb)).NormalizeOrIdentity();
                        var there = (Turn: round, Shift: sibling.PositionVehicleAsmb - mount.PositionVehicleAsmb.Transform(round));
                        Draw(there);
                        Draw(((there.Turn * across.Turn).NormalizeOrIdentity(), across.Shift.Transform(there.Turn) + there.Shift));
                    }
            }
            return false;

            void Draw((doubleQuat Turn, double3 Shift) ghost)
            {
                var matrix = double4x4.CreateFromQuaternion(ghost.Turn) * double4x4.CreateTranslation(ghost.Shift) * toEgo;
                tree.ComposeRenderData(in matrix, isEditedVehicle: true, viewport, frameIndex);
            }
        }
        catch (Exception e)
        {
            Complain(e);
            return true;
        }
    }

    // Each frame of the editor: the part its tools are on, where it is one of a mirrored pair, has its twin put
    // straight across again.
    private static void AfterFrame(VehicleEditor __instance)
    {
        try
        {
            if (__instance.Selected is not { Grabbed: false, Tree.IsDisposed: false } selected)
            {
                _looked = null;
                return;
            }
            if (Pair(selected) is not var (other, mount) || other.Tree != selected.Tree) return;
            (double3 At, doubleQuat Turn) Across(int axis) => Twin(selected.PositionVehicleAsmb, selected.Asmb2VehicleAsmb, mount.PositionVehicleAsmb, axis);
            if (!ReferenceEquals(_looked, selected))
            {
                // Newly picked: a pair that stands mirrored (made so before a load or an undo) is one.
                _looked = selected;
                if (!Twins.TryGetValue(selected, out _))
                    foreach (int axis in new[] { Axis(selected), 0, 1, 2 })
                    {
                        if (!Same(Across(axis), other)) continue;
                        Twins.AddOrUpdate(selected, new Pairing(other, axis));
                        Twins.AddOrUpdate(other, new Pairing(selected, axis));
                        break;
                    }
            }
            if (Twins.TryGetValue(selected, out var twin) && ReferenceEquals(twin.Other, other) && !Same(Across(twin.Axis), other)) Pose(other, Across(twin.Axis));
        }
        catch (Exception e)
        {
            Complain(e);
        }
    }

    private static void Complain(Exception e)
    {
        if (!_complained) Log.Error("mirror symmetry: " + e);
        _complained = true;
    }
}
