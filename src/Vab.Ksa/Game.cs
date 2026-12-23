using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Vab.Ksa;

/// <summary>
/// The pieces of the game's own part window that this mod's part list still uses, so that thumbnails, variants,
/// toolbars and placing a part behave exactly as the game made them. Most of them are not public: they are found
/// by name once, in <see cref="Find"/>, which throws if this game version no longer has one of them.
/// </summary>
internal static class Game
{
    internal static Type Window = null!;

    private static FieldInfo shown = null!, selectedTag = null!, allParts = null!, symmetryIndex = null!, newVehicleAsked = null!, showMass = null!, listRight = null!;
    private static Action<VehicleEditor> dropGrabbed = null!;
    private static MethodInfo allPartsList = null!, categories = null!, remembered = null!, cycle = null!, imageButton = null!;
    private static Action<ImDrawListPtr, float2, float2, PartTemplate, bool> variantMarks = null!;
    private static Func<EditorTag, bool> hasRootPart = null!;
    private static Func<float> toolRowHeight = null!;
    private static Func<float2> toolButtonSize = null!;
    private static Action<VehicleEditor> gizmoButtons = null!, symmetryButtons = null!;
    private static Func<VehicleEditor, PartTemplate, bool> allowedAsRoot = null!;
    private static Action<VehicleEditor, PartTemplate?> setHovered = null!;
    private static Action<VehicleEditor, Part> deleteGrabbed = null!;

    // Bound to the game's one part window, the first time it draws.
    private static object? window;
    private static Func<List<EditorTag>> categoriesOf = null!;
    private static Func<PartTemplate, PartTemplate> rememberedOf = null!;
    private static Action<PartTemplate, int> cycleOf = null!;
    private static Action<PartTemplate, KSA.Rendering.Thumbnails.ThumbnailDynamic?, float2> imageButtonOf = null!;

    internal static void Find()
    {
        Window = AccessTools.Inner(typeof(VehicleEditor), "PartWindow") ?? throw Missing("PartWindow");
        shown = AccessTools.Field(Window, "_show") ?? throw Missing("_show");
        allParts = AccessTools.Field(typeof(ModLibrary), "AllParts") ?? throw Missing("AllParts");
        allPartsList = Method(allParts.FieldType, "GetList");
        selectedTag = AccessTools.Field(Window, "_selectedTag") ?? throw Missing("_selectedTag");
        if (selectedTag.FieldType != typeof(EditorTag)) throw Missing("_selectedTag as a category");
        categories = Method(Window, "Categories");
        remembered = Method(Window, "Remembered");
        cycle = Method(Window, "CycleRemembered");
        imageButton = Method(Window, "DrawPartImageButton");
        variantMarks = Static<Action<ImDrawListPtr, float2, float2, PartTemplate, bool>>(Window, "DrawVariantDecoration");
        hasRootPart = Static<Func<EditorTag, bool>>(Window, "CategoryHasRootPart");
        toolRowHeight = Static<Func<float>>(typeof(VehicleEditor), "get_ToolRowHeight");
        toolButtonSize = Static<Func<float2>>(typeof(VehicleEditor), "get_ToolButtonSize");
        gizmoButtons = Static<Action<VehicleEditor>>(typeof(VehicleEditor), "DrawGizmoToolbarButtons");
        symmetryButtons = Static<Action<VehicleEditor>>(typeof(VehicleEditor), "DrawSymmetryToolbarButtons");
        allowedAsRoot = Static<Func<VehicleEditor, PartTemplate, bool>>(typeof(VehicleEditor), "IsAllowedAsRootPart");
        setHovered = Static<Action<VehicleEditor, PartTemplate?>>(typeof(VehicleEditor), "SetHoveredPartTemplate");
        deleteGrabbed = Static<Action<VehicleEditor, Part>>(typeof(VehicleEditor), "DeleteGrabbedPart");
        dropGrabbed = Static<Action<VehicleEditor>>(typeof(VehicleEditor), "DropGrabbedPart");
        symmetryIndex = AccessTools.Field(typeof(VehicleEditor), "_symmetryIndex") ?? throw Missing("_symmetryIndex");
        newVehicleAsked = AccessTools.Field(typeof(VehicleEditor), "_showNewVehicleConfirm") ?? throw Missing("_showNewVehicleConfirm");
        listRight = AccessTools.Field(typeof(VehicleEditor), "_partsColumnRightPx") ?? throw Missing("_partsColumnRightPx");
        showMass = AccessTools.Field(typeof(VehicleEditor), "_showCenterOfMass") ?? throw Missing("_showCenterOfMass");
    }

    internal static void Bind(object partWindow)
    {
        if (ReferenceEquals(window, partWindow)) return;
        window = partWindow;
        categoriesOf = AccessTools.MethodDelegate<Func<List<EditorTag>>>(categories, partWindow);
        rememberedOf = AccessTools.MethodDelegate<Func<PartTemplate, PartTemplate>>(remembered, partWindow);
        cycleOf = AccessTools.MethodDelegate<Action<PartTemplate, int>>(cycle, partWindow);
        imageButtonOf = AccessTools.MethodDelegate<Action<PartTemplate, KSA.Rendering.Thumbnails.ThumbnailDynamic?, float2>>(imageButton, partWindow);
    }

    /// <summary>Whether the part list is open (the player can fold it away, leaving the toolbars).</summary>
    internal static bool Shown(object partWindow) => (bool)shown.GetValue(partWindow)!;

    internal static EditorTag Category
    {
        get => (EditorTag)selectedTag.GetValue(window)!;
        set => selectedTag.SetValue(window, value);
    }

    internal static List<EditorTag> Categories() => categoriesOf();
    /// <summary>Every part the game has loaded, in the game's order.</summary>
    internal static List<PartTemplate> AllParts() => (List<PartTemplate>)allPartsList.Invoke(allParts.GetValue(null), null)!;
    /// <summary>The variant of a part the player last chose, which is the one its thumbnail shows.</summary>
    internal static PartTemplate Remembered(PartTemplate head) => rememberedOf(head);
    internal static void CycleVariant(PartTemplate head, int direction) => cycleOf(head, direction);
    internal static void ImageButton(PartTemplate part, VehicleEditor editor, float size) => imageButtonOf(part, editor.DynamicThumbnail, new float2(size));
    internal static void VariantMarks(ImDrawListPtr list, float2 min, float2 max, PartTemplate part, bool hovered) => variantMarks(list, min, max, part, hovered);
    internal static bool HasRootPart(EditorTag category) => hasRootPart(category);
    internal static float ToolRowHeight => toolRowHeight();
    internal static float2 ToolButtonSize => toolButtonSize();
    internal static void GizmoButtons(VehicleEditor editor) => gizmoButtons(editor);
    internal static void SymmetryButtons(VehicleEditor editor) => symmetryButtons(editor);
    internal static bool AllowedAsRoot(VehicleEditor editor, PartTemplate part) => allowedAsRoot(editor, part);
    internal static void SetHovered(VehicleEditor editor, PartTemplate? part) => setHovered(editor, part);
    internal static void DeleteGrabbed(VehicleEditor editor, Part part) => deleteGrabbed(editor, part);

    /// <summary>The editor's tool: 0 places parts, 1 moves, 2 turns, 3 scales the part picked. As the game's own tool buttons set it.</summary>
    internal static int Tool(VehicleEditor editor) => editor.TranslateGizmoEnabled ? 1 : editor.RotationGizmoEnabled ? 2 : editor.ScaleGizmoEnabled ? 3 : 0;

    internal static void SetTool(VehicleEditor editor, int tool)
    {
        // A second press on a tool goes back to placing.
        if (tool == Tool(editor)) tool = 0;
        (editor.TranslateGizmoEnabled, editor.RotationGizmoEnabled, editor.ScaleGizmoEnabled) = (tool == 1, tool == 2, tool == 3);
        if (tool == 0) editor.Selected = null;
        else dropGrabbed(editor);
    }

    /// <summary>Which of the game's symmetries is on: 0 none, then 2, 3, 4, 6, 8 around.</summary>
    internal const int Symmetries = 6;
    internal static int Symmetry(VehicleEditor editor) => (int)symmetryIndex.GetValue(editor)!;
    internal static void SetSymmetry(VehicleEditor editor, int index) => symmetryIndex.SetValue(editor, (index % Symmetries + Symmetries) % Symmetries);

    private static bool mirrorLooked;
    private static Action<VehicleEditor, int>? mirrorStep;
    private static Func<bool>? mirrorOn;

    private static void BindMirror()
    {
        if (mirrorLooked) return;
        mirrorLooked = true;
        var domain = AppDomain.CurrentDomain;
        mirrorStep = domain.GetData("KsaMirrorSymmetry.Step") as Action<VehicleEditor, int>;
        mirrorOn = domain.GetData("KsaMirrorSymmetry.IsOn") as Func<bool>;
    }

    /// <summary>Whether the campaign mod's mirror symmetry mode is currently active.</summary>
    internal static bool MirrorSymmetry
    {
        get
        {
            BindMirror();
            return mirrorOn?.Invoke() ?? false;
        }
    }

    /// <summary>Steps symmetry forward (+1) or backward (-1), through MirrorSymmetry when installed.</summary>
    internal static void StepSymmetry(VehicleEditor editor, int delta)
    {
        BindMirror();
        if (mirrorStep is not null) mirrorStep(editor, delta);
        else SetSymmetry(editor, Symmetry(editor) + delta);
    }

    /// <summary>The game's centre of mass markers (grey dry, blue wet), shown or hidden as its MASS button does.</summary>
    internal static bool ShowMass
    {
        get => (bool)showMass.GetValue(null)!;
        set => showMass.SetValue(null, value);
    }

    /// <summary>What the game's "New vehicle" button does: asks, then clears the editor.</summary>
    /// <summary>Where the part list ends on screen, as the game notes of its own: its resources panel stands beside that.</summary>
    internal static void ListRight(float pixels) => listRight.SetValue(null, pixels);

    internal static void NewVehicle(VehicleEditor editor) => newVehicleAsked.SetValue(editor, true);

    /// <summary>What the game's "Launch vehicle" button does: its checks, then out of the editor onto the pad.</summary>
    internal static void Launch(VehicleEditor editor)
    {
        if (editor.EditingSpace.Parts is { } parts) LaunchCheck.Run(parts, () => editor.RequestExit(launchNewVehicle: true));
        else editor.RequestExit(launchNewVehicle: true);
    }

    private static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw Missing(name);

    private static T Static<T>(Type type, string name) where T : Delegate => AccessTools.MethodDelegate<T>(Method(type, name));

    private static InvalidOperationException Missing(string what) => new($"this game version's part window is not the one this mod knows (no {what}).");
}
