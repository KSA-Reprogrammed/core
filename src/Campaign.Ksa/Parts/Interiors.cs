using System.Reflection.Emit;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Interiors for parts that name one (the game's AttachedInternal: ported KSP pods carry KSP's interior and seats
/// that way) but were put together without it. The game's editor adds a part's interior only when the part is
/// picked from the list, so a craft saved before its pods had interiors, or a vehicle built in code, has none, and
/// no seats. This adds each missing one as the editor does, when a craft is loaded and when a vehicle is made.
/// Vehicles already flying in a save keep what they have.
/// In a ported interior the kerbals sit as in KSP: KSP's interiors, and the bodies in them, skip a part's
/// rescaleFactor, so they stand at 0.8 of a ported part's size (port_ksp_parts.py SIZE), and a kerbal's root is on
/// the seat transform, its IVA eye (the seat here) 0.6021 m above and 0.1538 m ahead of it.
/// The game seats every body full size, 0.63 m below the eye. KSP Characters' kerbal is 1.125 times KSP's (its eyes
/// 0.641 m above its root against KSP's 0.570, its head as much wider: measured against a KSP portrait), so it
/// takes 0.8 / 1.125 to sit KSP's size.
/// </summary>
internal static class Interiors
{
    private const double Ksp = 0.8, Body = Ksp / 1.125, EyeUp = 0.6021 * Ksp, EyeForward = 0.1538 * Ksp, KspEyesUp = 0.570 * Ksp, KspEyesForward = 0.042 * Ksp;

    internal static void Install(Harmony harmony)
    {
        var seat = new HarmonyMethod(typeof(Interiors), nameof(Seat));
        harmony.Patch(AccessTools.Method(typeof(IVASeat), nameof(IVASeat.UpdateSeatedRenderable)), transpiler: seat);
        harmony.Patch(AccessTools.Method(typeof(IVASeat), nameof(IVASeat.GetSeatedBonePointAsmb)), transpiler: seat);
        harmony.Patch(AccessTools.Method(typeof(CrewPortraitPanel), "GetSeatedEyeLocalAsmb"), transpiler: seat);
        harmony.Patch(AccessTools.Method(typeof(UncompressedVehicleSave), nameof(UncompressedVehicleSave.Load), [typeof(IViewport)]),
            postfix: new HarmonyMethod(typeof(Interiors), nameof(AfterLoad)));
        harmony.Patch(AccessTools.Method(typeof(InputEvents.CreateVehicleData), nameof(InputEvents.CreateVehicleData.Apply)),
            prefix: new HarmonyMethod(typeof(Interiors), nameof(BeforeCreate)));
    }

    // The seated body's point and scale, wherever the game reads them: GetSeatedModelPointAsmb becomes Point, and
    // the body's scale of 1 (the seated scale, folded in) becomes Scale.
    private static IEnumerable<CodeInstruction> Seat(IEnumerable<CodeInstruction> code)
    {
        var point = AccessTools.Method(typeof(IVASeat), nameof(IVASeat.GetSeatedModelPointAsmb));
        var list = code.ToList();
        int rewritten = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Calls(point))
            {
                list[i] = new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Interiors), nameof(Point))).MoveLabelsFrom(list[i]);
                rewritten++;
            }
            else if (list[i].opcode == OpCodes.Ldc_R8 && (double)list[i].operand == 1.0 && i + 1 < list.Count
                && list[i + 1].operand is System.Reflection.MethodInfo { Name: "CreateScale" or "op_Multiply" })
            {
                list[i] = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(list[i]);
                list.Insert(i + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Interiors), nameof(Scale))));
                rewritten++;
            }
        }
        // A game update can reshape these methods: say so, or ported interiors seat their crew wrong without a word.
        if (rewritten == 0) Log.Error("[Interiors] a seat method of the game no longer reads the seated point or scale as expected: crew in ported interiors may sit wrong.");
        return list;
    }

    internal static bool Ported(IVASeat seat) => seat.Parent.Template.Id is var id && id.StartsWith("Ksp_", StringComparison.Ordinal) && id.EndsWith("_IVA", StringComparison.Ordinal);

    private static double Scale(IVASeat seat) => Ported(seat) ? Body : 1.0;

    // A ported seat's body: its root where KSP's kerbal root sits, then moved up/forward so its eyes land where KSP's
    // seated IVA kerbal has them (its eye joints 0.570 m above the root and 0.042 m ahead,
    // 3 cm under and 11 cm behind its IVA camera). The body sits in KSP Characters' seated clip (KSP's EVA "Docking"
    // pose), whose eyes are further back: rooted alone, it sat too far back.
    private static double3 Point(IVASeat seat, in float3 offset, double height)
    {
        if (!Ported(seat)) return seat.GetSeatedModelPointAsmb(offset, height);
        double3 forward = double3.Normalize(seat.ForwardAxisAsmb), up = double3.Normalize(seat.UpAxisAsmb);
        var root = seat.PositionAsmb - up * EyeUp - forward * EyeForward + up * (height * Body);
        if (placing || seat.Renderable is not { } body || EyeBones.GetValue(body, Find) is not { Found: true } eyes) return root;
        if (Crew.IvaAnimation.Steady(body) || !eyes.Measured)
        {
            placing = true;  // the bone points below come back here: the root alone for them
            try
            {
                if (seat.GetSeatedBonePointAsmb(offset, eyes.Left) is { } left && seat.GetSeatedBonePointAsmb(offset, eyes.Right) is { } right)
                {
                    var miss = seat.PositionAsmb - up * (EyeUp - KspEyesUp) - forward * (EyeForward - KspEyesForward) - (left + right) * 0.5;
                    (eyes.Up, eyes.Forward, eyes.Measured) = (double3.Dot(miss, up), double3.Dot(miss, forward), true);
                }
            }
            finally { placing = false; }
        }
        return root + up * eyes.Up + forward * eyes.Forward;
    }

    [ThreadStatic] private static bool placing;
    // The eye joints, and how far the root moves to put them on KSP's; measured on the rest pose under KSP's animation.
    private sealed record Eyes(bool Found, int Left, int Right)
    {
        public double Up, Forward;
        public bool Measured;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<KittenRenderable, Eyes> EyeBones = new();
    private static Eyes Find(KittenRenderable body) =>
        new(body.TryFindBoneIndex("EyeJoint_L", out int left) & body.TryFindBoneIndex("EyeJoint_R", out int right), left, right);

    private static void AfterLoad(PartTree? __result) => Fit(__result);

    private static void BeforeCreate(ref InputEvents.CreateVehicleData __instance) => Fit(__instance.Root?.Tree);

    /// <summary>Adds the interiors a tree's parts name and lack; true if it added any.</summary>
    internal static bool Fit(PartTree? tree)
    {
        if (tree?.Root is null) return false;
        bool added = false;
        foreach (var part in tree.Parts.ToArray())
            foreach (var inside in part.Modules.Get<AttachedInternal>())
            {
                if (part.TreeChildren.Exists(child => child.Template.Id == inside.InstanceOf)) continue;
                // As the editor finds it (ModLibrary.TryGet does not list templates only referenced from a part).
                PartTemplate? template = null;
                try { template = ModLibrary.Get<PartTemplate>(inside.InstanceOf); } catch (Exception) { /* Not found: reported just below as not loaded. */ }
                if (template is null || template.LoadFailed)
                {
                    Log.Info($"interiors: {part.Template.Id} names '{inside.InstanceOf}', which did not load.");
                    continue;
                }
                var child = new Part(template.Id, template)
                {
                    PositionParentAsmb = part.PositionParentAsmb + inside.PositionParentAsmb.Transform(part.Asmb2ParentAsmb),
                    Asmb2ParentAsmb = inside.Asmb2ParentAsmb * part.Asmb2ParentAsmb
                };
                child.PositionParentAsmbSafe = child.PositionParentAsmb;
                child.Asmb2ParentAsmbSafe = child.Asmb2ParentAsmb;
                if (part.AddChild(child, recomputeDerivedData: false) && Part.Connection.Connect(part, child)) added = true;
            }
        if (added) tree.ReinitializeDerivedValues();
        return added;
    }
}
