using Brutal.GlfwApi;
using HarmonyLib;
using RenderCore.Input;
using KSA;

namespace Vab.Ksa;

/// <summary>
/// The editor's action groups mode, as KSP's: the parts list gives way to three columns (the groups; the actions in
/// the group in sight, part by part; the actions of the parts picked that are not in it). A click on a part of the craft
/// picks it (Alt or Shift adds it), a click on an action moves it in or out of the group; a part's mirrors go with it.
/// While the mode is on the craft is not built on: the editor's clicks and keys go to the mode. Picked parts are tinted
/// as KSA tints a chosen part, the part of the action under the pointer as a pickable one. What a part can do and which
/// groups it is in belong to the campaign mod (its "KsaActionGroups.*" delegates): without it the mode stays off. Each
/// look draws the columns from <see cref="Groups"/>, <see cref="InGroup"/> and <see cref="Picked"/>.
/// </summary>
internal static class ActionPanel
{
    /// <summary>A line of a column: a part's title (no <see cref="Id"/>), an action of it, or the part's reset key.</summary>
    internal readonly record struct Row(Part Part, string? Id, string Text, int In, bool Reset = false)
    {
        internal bool Title => Id is null && !Reset;
    }

    internal static bool Open { get; private set; }

    /// <summary>The group in sight, by its number (0 Stage ... 16 Custom10).</summary>
    internal static int Group { get; set; }

    /// <summary>The part of the action under the pointer, lit on the craft; each look sets it while it draws.</summary>
    internal static Part? Pointed { get; set; }

    internal static readonly List<Part> Selected = [];
    /// <summary>The group's actions, part by part; every action of the picked parts, part by part, with a reset where one moved.</summary>
    internal static readonly List<Row> InGroup = [], Picked = [];

    /// <summary>How many actions each group holds (a part and its mirrors counted once).</summary>
    internal static readonly int[] Counts = new int[17];

    private static readonly HashSet<Part> Tinted = [];
    private static (int Group, int Parts, int Changes, double At) built = (-1, -1, -1, 0);
    private static int changes;

    // The campaign mod's delegates, found once.
    private static bool bound;
    private static Func<Part, (string Id, string Name, int Groups, int Default)[]>? actions;
    private static Action<Part, string, int>? assign;
    private static Action<Part>? reset;
    private static Func<Part, bool>? changed;
    private static Func<int, (string Name, string Key)>? group;
    private static Func<string, string, string>? word;

    internal static bool Ready
    {
        get
        {
            if (bound) return actions is not null;
            bound = true;
            var domain = AppDomain.CurrentDomain;
            actions = domain.GetData("KsaActionGroups.Actions") as Func<Part, (string, string, int, int)[]>;
            assign = domain.GetData("KsaActionGroups.Assign") as Action<Part, string, int>;
            reset = domain.GetData("KsaActionGroups.Reset") as Action<Part>;
            changed = domain.GetData("KsaActionGroups.Changes") as Func<Part, bool>;
            group = domain.GetData("KsaActionGroups.Group") as Func<int, (string, string)>;
            word = domain.GetData("KsaActionGroups.Word") as Func<string, string, string>;
            if (assign is null || reset is null || changed is null || group is null || word is null) actions = null;
            return actions is not null;
        }
    }

    /// <summary>A line in KSP's words (by its dictionary id), else ours.</summary>
    internal static string Word(string id, string ours) => word?.Invoke(id, ours) ?? ours;

    internal static (string Name, string Key) GroupOf(int number) => group!(number);

    /// <summary>How many groups the hall's level gives, as KSP: none at level 1, KSP's seven at 2, all seventeen at 3
    /// (and always, out of a career).</summary>
    internal static int Groups
    {
        get
        {
            if (!KscCareer.Active || KscCareer.Sandbox) return 17;
            int level = KscCareer.Level(Ksc.EditorHall);
            return level >= 3 ? 17 : level == 2 ? 7 : 0;
        }
    }

    /// <summary>The groups that hold an action of a picked part: KSP writes their names in yellow.</summary>
    internal static int Held
    {
        get
        {
            int held = 0;
            foreach (var part in Selected)
                foreach (var action in actions!(part)) held |= action.Groups;
            return held;
        }
    }

    internal static void Toggle(VehicleEditor editor)
    {
        if (Open || !Ready)
        {
            Close();
            return;
        }
        Open = true;
        if (editor.Highlighted is { Grabbed: true } held) Game.DeleteGrabbed(editor, held);  // as a part dropped on the list
        built.Group = -1;
    }

    /// <summary>Picks a part of the craft; with <paramref name="adding"/>, beside those picked. Mirrors count as one.</summary>
    internal static void Pick(Part part, bool adding)
    {
        part = part.FullPart;
        if (!adding) Selected.Clear();
        if (!Selected.Any(p => Mirrors(p).Contains(part))) Selected.Add(part);
        built.Group = -1;
    }

    internal static void Click(Row row)
    {
        if (row.Reset) reset!(row.Part);
        else if (row.Id is { } id) assign!(row.Part, id, row.In ^ (1 << Group));
        else return;
        changes++;
    }

    /// <summary>Every frame the mode is drawn: the columns brought up to date, and the craft's tints.</summary>
    internal static void Frame(VehicleEditor editor)
    {
        var parts = Parts(editor);
        Selected.RemoveAll(p => !parts.Contains(p));
        if (Group >= Groups) Group = 0;
        double now = Environment.TickCount64 / 1000.0;
        if (built.Group != Group || built.Parts != parts.Count || built.Changes != changes || now - built.At > 0.5) Build(parts, now);
        Tint();
    }

    /// <summary>Takes the tints off and leaves the mode, as the editor closes or the look changes.</summary>
    internal static void Close()
    {
        Open = false;
        Selected.Clear();
        Pointed = null;
        Tint();
    }

    private static void Build(List<Part> parts, double now)
    {
        built = (Group, parts.Count, changes, now);
        int bit = 1 << Group;
        InGroup.Clear();
        Picked.Clear();
        Array.Clear(Counts);
        var seen = new HashSet<Part>();
        foreach (var part in parts)
        {
            if (!seen.Add(part)) continue;
            seen.UnionWith(Mirrors(part));
            bool titled = false;
            foreach (var action in actions!(part))
            {
                for (int g = 0; g < Counts.Length; g++)
                    if ((action.Groups & (1 << g)) != 0) Counts[g]++;
                if ((action.Groups & bit) != 0)
                {
                    if (!titled) InGroup.Add(new(part, null, part.DisplayName, 0));
                    titled = true;
                    InGroup.Add(new(part, action.Id, action.Name, action.Groups));
                }
            }
        }
        foreach (var part in Selected)
        {
            Picked.Add(new(part, null, part.DisplayName, 0));
            foreach (var action in actions!(part)) Picked.Add(new(part, action.Id, action.Name, action.Groups));
            if (changed!(part)) Picked.Add(new(part, null, Word("#autoLOC_900305", "Reset"), 0, Reset: true));
        }
    }

    /// <summary>The craft's whole parts, root first.</summary>
    private static List<Part> Parts(VehicleEditor editor)
    {
        var list = new List<Part>();
        if (editor.EditingSpace.Parts is { } tree)
            foreach (var part in tree.Parts)
                if (!part.IsSubPart && !part.IsAttachedInternal) list.Add(part);
        return list;
    }

    internal static IEnumerable<Part> Mirrors(Part part)
    {
        yield return part;
        if (part.SymmetryLink is not { } link) yield break;
        foreach (var symmetry in link.Symmetries)
            foreach (var other in symmetry.Parts)
                if (other != part) yield return other;
    }

    /// <summary>
    /// Out of the mode, every frame the editor is drawn: the part under the pointer is lit green, its mirrors with it, as
    /// KSP lights the part its pointer is on (the game's own outline for it does not show on these parts).
    /// </summary>
    internal static void Hover(VehicleEditor editor)
    {
        if (Open)
        {
            hovered = null;
            return;
        }
        Part? now = editor.Highlighted is { Grabbed: false } part ? part : null;
        if (ReferenceEquals(now, hovered)) return;
        Tint(hovered = now);
    }

    private static Part? hovered;

    private static void Tint(Part? lit = null)
    {
        var want = new Dictionary<Part, HighlightTint>();
        if (lit is not null)
            foreach (var each in Mirrors(lit)) want[each] = HighlightTint.Green;
        if (Open)
        {
            foreach (var part in Selected)
                foreach (var each in Mirrors(part)) want[each] = HighlightTint.Purple;
            if (Pointed is { } pointed)
                foreach (var each in Mirrors(pointed)) want[each] = HighlightTint.Green;
        }
        foreach (var part in Tinted)
            if (!want.ContainsKey(part)) part.HighlightedForPicking = HighlightTint.None;
        Tinted.Clear();
        foreach (var (part, tint) in want)
        {
            part.HighlightedForPicking = tint;
            Tinted.Add(part);
        }
    }

    // -- The editor's own clicks and keys while the mode is on --------------------------------------------------------

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnMouseButton)), prefix: new HarmonyMethod(typeof(ActionPanel), nameof(BeforeMouse)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnKey)), prefix: new HarmonyMethod(typeof(ActionPanel), nameof(BeforeKey)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.Dispose)), prefix: new HarmonyMethod(typeof(ActionPanel), nameof(Close)));
    }

    /// <summary>A left click on the craft picks the part under the pointer, and nothing else happens to it.</summary>
    private static bool BeforeMouse(VehicleEditor __instance, GlfwMouseButton button, GlfwButtonAction action, GlfwModifier mods, ref bool __result)
    {
        if (!Open || button != GlfwMouseButton.Number1) return true;
        if (action == GlfwButtonAction.Release && __instance.Highlighted is { } part)
            Pick(part, (mods & (GlfwModifier.Alt | GlfwModifier.Shift)) != 0);
        __result = true;
        return false;
    }

    /// <summary>The editor's keys (place, delete, undo...) wait; the modifier keys still reach it.</summary>
    private static bool BeforeKey(GlfwKeyEvent keyEvent, ref bool __result)
    {
        if (!Open) return true;
        var (_, _, key, _) = keyEvent;
        if (key is GlfwKey.LeftControl or GlfwKey.RightControl or GlfwKey.LeftShift or GlfwKey.RightShift or GlfwKey.LeftAlt or GlfwKey.RightAlt) return true;
        __result = false;
        return false;
    }
}
