using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Brutal.GlfwApi;
using HarmonyLib;
using RenderCore.Input;
using KSA;

namespace Vab.Ksa;

/// <summary>
/// The craft in the editor as a file, by KSP's rules on the game's own vehicle saves. It has a name, the vessel's once
/// launched; Save writes it under that name and asks before writing over another craft; New, Load and Leave ask first
/// while it has changes not saved. As KSP keeps the craft last in its editor, whatever was answered, the craft is
/// kept on the way out (to the launch pad or not) as KSP's "Auto-Saved Ship", and is back in the editor when it next
/// opens on a new craft; only New lets go of it. A look draws the questions
/// (<see cref="Asked"/>) and the list (<see cref="Browsing"/>, <see cref="Listed"/>) and calls back for what the
/// player does. With a look that draws neither, the game's own windows save and load as before, the name follows
/// them, and the craft is kept and brought back all the same.
/// </summary>
internal static class Crafts
{
    /// <summary>A question over the editor: a heading, what is asked, and a button a way out (no action: only closes).</summary>
    internal sealed record Prompt(string Title, string Text, (string Label, Action? Do)[] Buttons);

    /// <summary>What a saved craft's folder says of it without reading it whole; -1 where it does not.</summary>
    internal sealed class Info
    {
        /// <summary>The hall it was saved in ("vab", "sph"), as the campaign mod notes it; "" when not known: listed in both.</summary>
        internal string Hall = "";
        internal int Parts = -1, Stages = -1;
        internal double Cost = -1;
    }

    private const string Figures = "craft.txt", HallFile = "hall.txt", Kept = "resume.txt";

    internal static Prompt? Asked { get; private set; }
    internal static bool Browsing { get; private set; }
    /// <summary>Goes up whenever the saved craft change: a list made before is stale.</summary>
    internal static int Version { get; private set; }
    /// <summary>A line in KSP's words by the look's key for it, else ours: set by a look that has KSP's.</summary>
    internal static Func<string, string, string> Word = (_, ours) => ours;

    // A tree read from a save, and the save's name: how a craft loaded by any window gets its name.
    private static readonly ConditionalWeakTable<PartTree, string> From = [];
    private static readonly ConditionalWeakTable<VehicleSave, Info> Known = [];
    private static FieldInfo? renamed;
    private static MethodInfo? clear;
    private static VehicleEditor? known;
    private static string name = "", id = "", savedAs = "";
    private static bool autosaving, unsaved, resumedChanged;
    // The craft's changes, by the editor's own undo history: where it stood once the last save, load or new craft had
    // settled (the game's own mark turns on a loaded craft by itself, when its stages are worked out).
    private static FieldInfo? history;
    private static int settling, cleanAt;

    internal static void Install(Harmony harmony)
    {
        renamed = AccessTools.Field(typeof(VehicleEditor), "_historyVehicleIds");
        history = AccessTools.Field(typeof(VehicleEditor), "_history") ?? throw new InvalidOperationException("this game version's editor has no _history.");
        clear = AccessTools.Method(typeof(VehicleEditor), "FinalizeNewVehicle") ?? throw new InvalidOperationException("this game version's editor has no FinalizeNewVehicle.");
        harmony.Patch(clear, postfix: new HarmonyMethod(typeof(Crafts), nameof(AfterCleared)));
        harmony.Patch(AccessTools.Method(typeof(UncompressedVehicleSave), nameof(UncompressedVehicleSave.Load), [typeof(IViewport)]), postfix: new HarmonyMethod(typeof(Crafts), nameof(AfterRead)));
        harmony.Patch(AccessTools.Method(typeof(UncompressedVehicleSave), nameof(UncompressedVehicleSave.Write)), postfix: new HarmonyMethod(typeof(Crafts), nameof(AfterWritten)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.LoadVehicle)), postfix: new HarmonyMethod(typeof(Crafts), nameof(AfterLoaded)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), "FinalizeExit") ?? throw new InvalidOperationException("this game version's editor has no FinalizeExit."), prefix: new HarmonyMethod(typeof(Crafts), nameof(BeforeExit)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnMouseButton)), prefix: new HarmonyMethod(typeof(Crafts), nameof(BeforeMouse)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnKey)), prefix: new HarmonyMethod(typeof(Crafts), nameof(BeforeKey)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.Dispose)), prefix: new HarmonyMethod(typeof(Crafts), nameof(Dismiss)));
    }

    // -- The craft's name -----------------------------------------------------------------------------------------------

    /// <summary>The name of the craft in the editor: of the vessel being changed, of the save it came from, as typed, or KSP's for a new one.</summary>
    internal static string Name(VehicleEditor editor)
    {
        Sync(editor);
        return name;
    }

    internal static void Rename(VehicleEditor editor, string to)
    {
        Sync(editor);
        Set(editor, to);
    }

    /// <summary>Whether the craft has changes since it was last saved, loaded or started.</summary>
    internal static bool Changed(VehicleEditor editor) =>
        editor is { ExistingVehicle: null, EditingSpace.Parts: not null } && settling == 0 && At(editor) != cleanAt;

    private static int At(VehicleEditor editor) => ((EditorHistory<EditorSnapshot>)history!.GetValue(editor)!).Version;

    // The craft is as saved from here on, once the editor has taken the save, load or new craft into its history.
    private static void Clean() => (settling, resumedChanged) = (3, false);

    /// <summary>Keeps up with the editor: another one opened starts a new craft; a name typed in the game's own field is the craft's.</summary>
    private static void Sync(VehicleEditor editor)
    {
        if (!ReferenceEquals(editor, known))
        {
            (known, savedAs, unsaved) = (editor, "", false);
            Clean();
            Dismiss();
            if (editor.ExistingVehicle is { } vessel) (name, id) = (vessel.Id, editor.EditingSpace.Id);
            else
            {
                Set(editor, "");
                Resume(editor);
            }
        }
        else
        {
            if (editor.ExistingVehicle is null && editor.EditingSpace.Id != id) name = id = editor.EditingSpace.Id;
            if (settling > 0 && --settling == 0) cleanAt = resumedChanged ? -1 : At(editor);
        }
    }

    // The name is one a save can have. The vessel to be takes it, or the next one free while a vessel of that name flies,
    // as the game's own name field renames it (the crew seated follow the names it had).
    private static void Set(VehicleEditor editor, string to)
    {
        name = SaveName.Sanitize(to) is { Length: > 0 } clean ? clean : Word("Untitled", "Untitled craft");
        if (editor.ExistingVehicle is not null) return;
        id = name;
        if (Universe.CurrentSystem is { } system)
            for (int n = 1; system.All.TryGet(id, out Astronomical? _); n++) id = $"{name}_{n}";
        editor.EditingSpace.Id = id;
        (renamed?.GetValue(editor) as HashSet<KeyHash>)?.Add(KeyHash.Make(id));
    }

    private static void AfterCleared(VehicleEditor __instance)
    {
        Sync(__instance);
        Set(__instance, "");
        savedAs = "";
        Clean();
        Forget();
    }

    private static void AfterRead(UncompressedVehicleSave __instance, PartTree? __result)
    {
        if (__result is not null) From.AddOrUpdate(__result, __instance.Id);
    }

    /// <summary>A saved craft put in the editor as the craft (not beside it): the craft has its name, and is that save.</summary>
    private static void AfterLoaded(VehicleEditor __instance, PartTree parts)
    {
        if (!ReferenceEquals(__instance.EditingSpace.Parts, parts) || !From.TryGetValue(parts, out string? saved)) return;
        Sync(__instance);
        Set(__instance, saved);
        savedAs = name;
        Clean();
    }

    // -- Saving -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// KSP's save: under the craft's name; a craft of that name that is not this one saved before is asked about first.
    /// <paramref name="then"/> runs once it is written (at once with nothing to write).
    /// </summary>
    internal static void Save(VehicleEditor editor, Action? then = null)
    {
        Sync(editor);
        if (editor.EditingSpace.Parts is not { } tree)
        {
            then?.Invoke();
            return;
        }
        void Write()
        {
            if (UncompressedVehicleSave.FromRootPart(tree, name) is not null) then?.Invoke();
        }
        if (!string.Equals(name, savedAs, StringComparison.OrdinalIgnoreCase) && Saved(name))
            Ask(Word("OverwriteTitle", "Replace the craft?"), Word("Exists", "<<1>> is saved already. Replace it?").Replace("<<1>>", name),
                (Word("Overwrite", "Replace"), Write), (Word("Cancel", "Cancel"), null));
        else Write();
    }

    private static bool Saved(string craft)
    {
        foreach (VehicleSave save in VehicleSaves.AsSpan())
            if (string.Equals(save.Id, craft, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// A craft written, by whichever window: its figures go beside it for the list (parts, stages, and its price in a paid
    /// career when it is the craft in the editor). The craft in the editor is that save from then on.
    /// </summary>
    private static void AfterWritten(UncompressedVehicleSave __instance, bool __result)
    {
        if (!__result || __instance.PartTree is not { } tree) return;
        Version++;
        VehicleEditor? editor = Program.Editor is { } open && ReferenceEquals(open.EditingSpace.Parts, tree) ? open : null;
        double cost = editor is not null && KscCareer.Active && !KscCareer.Sandbox ? KscCareer.CraftCost : -1;
        int parts = 0;
        foreach (var part in tree.Parts) if (!part.IsAttachedInternal) parts++;  // a pod's interior is the pod's
        try
        {
            File.WriteAllText(Path.Combine(__instance.Directory.FullName, Figures),
                string.Create(CultureInfo.InvariantCulture, $"{parts} {tree.SequenceList?.Count ?? -1} {cost:R}"));
        }
        catch (IOException e) { Log.Error($"no figures kept for the craft '{__instance.Id}': {e.Message}"); }
        if (editor is null || autosaving) return;
        Sync(editor);
        if (name != __instance.Id) Set(editor, __instance.Id);
        savedAs = name;
        Clean();
    }

    // -- The craft kept between visits ------------------------------------------------------------------------------------

    private static string KeptFile => Path.Combine(VehicleSaves.SaveFolderPath, Word("AutoSaved", "Autosaved craft"), Kept);

    /// <summary>
    /// The way out of the editor, once nothing is left to ask: a new craft is kept as KSP's "Auto-Saved Ship", with its
    /// name, the save it is and whether it had changes not saved; an empty editor keeps none. On the way to the pad
    /// the vessel's name is made sure to be free.
    /// </summary>
    private static void BeforeExit(VehicleEditor __instance, bool launchNewVehicle)
    {
        if (__instance.ExistingVehicle is not null) return;
        Sync(__instance);
        if (__instance.EditingSpace.Parts is not { } tree)
        {
            Forget();
            return;
        }
        bool dirty = unsaved || Changed(__instance);
        unsaved = false;
        autosaving = true;
        try
        {
            if (UncompressedVehicleSave.FromRootPart(tree, Word("AutoSaved", "Autosaved craft")) is not null) File.WriteAllLines(KeptFile, [name, savedAs, dirty ? "1" : "0"]);
        }
        catch (IOException e) { Log.Error($"the craft was not kept for the next visit: {e.Message}"); }
        finally { autosaving = false; }
        if (launchNewVehicle) Set(__instance, name);
    }

    /// <summary>The craft kept at the last way out, back in an empty editor as it was: its name, its save, its changes.</summary>
    internal static void Resume(VehicleEditor editor)
    {
        if (editor.ExistingVehicle is not null || !editor.IsEmpty || !File.Exists(KeptFile)) return;
        try
        {
            string[] said = File.ReadAllLines(KeptFile);
            string kept = Word("AutoSaved", "Autosaved craft");
            VehicleSaves.Refresh();
            VehicleSave? save = null;
            foreach (VehicleSave one in VehicleSaves.AsSpan())
                if (one.Id == kept) save = one;
            if (said.Length < 3 || save?.Load(Program.MainViewport) is not { } tree) return;
            editor.LoadVehicle(tree);
            Set(editor, said[0]);
            Clean();
            (savedAs, resumedChanged) = (said[1], said[2] == "1");
        }
        catch (IOException e) { Log.Error($"the craft kept could not be brought back: {e.Message}"); }
    }

    private static void Forget()
    {
        try { File.Delete(KeptFile); }
        catch (IOException) { /* Still there: the craft comes back once more. */ }
    }

    // -- New, load, leave -------------------------------------------------------------------------------------------------

    /// <summary>KSP's new craft: the editor emptied, after the question when the craft has changes not saved.</summary>
    internal static void New(VehicleEditor editor) => Guard(editor, Word("NewTitle", "New craft"), () => clear!.Invoke(editor, null));

    /// <summary>KSP's leave: out of the editor, after the same question.</summary>
    internal static void Leave(VehicleEditor editor) =>
        Guard(editor, Word("LeaveTitle", "Leave <<1>>").Replace("<<1>>", Ksc.EditorHall == "sph" ? "Spaceplane Hangar" : "Vehicle Assembly Building"), () =>
        {
            // Answered here: the game's own question has nothing left to ask of this craft.
            if (editor is { ExistingVehicle: null, EditingSpace.Parts: { } tree }) (unsaved, tree.HasUnsavedChanges) = (Changed(editor), false);
            editor.RequestExit();
        });

    /// <summary>KSP's load: the list of saved craft, after the same question.</summary>
    internal static void Browse(VehicleEditor editor) => Guard(editor, Word("LoadTitle", "Load a craft"), () =>
    {
        VehicleSaves.Refresh();
        Version++;
        Browsing = true;
    });

    private static void Guard(VehicleEditor editor, string title, Action then)
    {
        Sync(editor);
        if (!Changed(editor)) then();
        else Ask(title, Word("SaveFirst", "Save this craft first?"), (Word("SaveAndContinue", "Save and go on"), () => Save(editor, then)),
            (Word("Cancel", "Cancel"), null), (Word("DontSave", "Don't save"), then));
    }

    /// <summary>
    /// A craft of the list into the editor: in place of the one there (KSP's Load), or beside it, loose, to be attached
    /// (KSP's Merge, which is what the game does with a craft loaded onto another).
    /// </summary>
    internal static void Load(VehicleEditor editor, VehicleSave save, bool merge)
    {
        if (save.Load(Program.MainViewport) is not { } tree) return;  // The game has said why.
        Browsing = false;
        if (!merge && !editor.IsEmpty) clear!.Invoke(editor, null);
        editor.LoadVehicle(tree);
    }

    internal static void Delete(VehicleSave save) => Ask(Word("DeleteTitle", "Delete the craft"), Word("DeleteText", "Delete this craft for good?"),
        (Word("Delete", "Delete"), () =>
        {
            save.Delete();
            Version++;
        }), (Word("Cancel", "Cancel"), null));

    internal static void Close() => Browsing = false;

    // -- The list ---------------------------------------------------------------------------------------------------------

    /// <summary>The saved craft of a hall (and those of no known hall), whose name has the words searched, by name.</summary>
    internal static List<VehicleSave> Listed(string hall, string search)
    {
        var list = new List<VehicleSave>();
        foreach (VehicleSave save in VehicleSaves.AsSpan())
            if (Of(save).Hall is { } built && (built.Length == 0 || built == hall) && save.Id.Contains(search, StringComparison.OrdinalIgnoreCase)) list.Add(save);
        list.Sort(static (a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    internal static Info Of(VehicleSave save) => Known.GetValue(save, static save =>
    {
        var info = new Info();
        if (save is not UncompressedVehicleSave { Directory: { } folder }) return info;
        try
        {
            string hall = Path.Combine(folder.FullName, HallFile), figures = Path.Combine(folder.FullName, Figures);
            if (File.Exists(hall)) info.Hall = File.ReadAllText(hall).Trim();
            if (File.Exists(figures) && File.ReadAllText(figures).Split(' ') is { Length: 3 } said
                && int.TryParse(said[0], out int parts) && int.TryParse(said[1], out int stages)
                && double.TryParse(said[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double cost))
                (info.Parts, info.Stages, info.Cost) = (parts, stages, cost);
        }
        catch (IOException) { /* Unreadable: nothing known of it, so listed everywhere without figures. */ }
        return info;
    });

    // -- Questions, and the editor's own clicks and keys while one or the list is up ----------------------------------------

    private static void Ask(string title, string text, params (string, Action?)[] buttons) => Asked = new(title, text, buttons);

    /// <summary>The answer picked: the question goes, then what the answer does (which may ask another).</summary>
    internal static void Answer(int button)
    {
        if (Asked is not { } asked) return;
        Asked = null;
        asked.Buttons[button].Do?.Invoke();
    }

    /// <summary>Nothing is asked or listed any more: the editor closed, or a look that draws neither took over.</summary>
    internal static void Dismiss() => (Asked, Browsing) = (null, false);

    private static bool BeforeMouse(ref bool __result)
    {
        if (Asked is null && !Browsing) return true;
        __result = true;
        return false;
    }

    private static bool BeforeKey(GlfwKeyEvent keyEvent, ref bool __result)
    {
        if (Asked is null && !Browsing) return true;
        var (_, _, key, _) = keyEvent;
        if (key is GlfwKey.LeftControl or GlfwKey.RightControl or GlfwKey.LeftShift or GlfwKey.RightShift or GlfwKey.LeftAlt or GlfwKey.RightAlt) return true;
        __result = false;
        return false;
    }
}
