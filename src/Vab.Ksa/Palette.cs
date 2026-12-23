using Brutal.ImGuiApi;
using HarmonyLib;
using KSA;
using Vab.Core;

namespace Vab.Ksa;

/// <summary>
/// What the editor's part list shows: the player's search, filters and order, and the parts those come to,
/// gathered by sub-category. <see cref="PartList"/> draws it, in place of the game's own part window.
/// <para>
/// Two places in the game are touched, both in <see cref="Install"/>: the part window's drawing, and placing a
/// part (to remember the parts used last). Should anything here fail, the game's own part window comes back and
/// the log says why. Main thread only.
/// </para>
/// </summary>
internal static class Palette
{
    // What the player asked for.
    internal static readonly ImInputString Search = new(96);
    internal static string Mod = "";
    internal static HashSet<string> Sizes = [];
    internal static bool FavouritesOnly, RecentOnly;
    internal static VabState State { get; private set; } = new();

    // What that comes to, for the category the window is on.
    internal static PartFacets Facets { get; private set; } = new([], [], []);
    internal static List<(string Name, List<PartTemplate> Parts)> Groups { get; private set; } = [];
    internal static int ShownCount { get; private set; }
    internal static int CategoryCount { get; private set; }

    private static string statePath = "";
    private static EditorTag tag = EditorTag.All;
    private static EditorTag? tagBeforeSearch;
    private static bool stale = true, failed;
    private static int frames;

    internal static void Load(string path)
    {
        statePath = path;
        State = VabState.FromJson(File.Exists(path) ? File.ReadAllText(path) : null);
    }

    internal static void Install(Harmony harmony)
    {
        Game.Find();
        var draw = AccessTools.Method(Game.Window, "OnDrawUi");
        var spawn = AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.SpawnPart));
        if (draw is null || spawn is null) throw new InvalidOperationException("this game version's part window is not the one this mod knows.");
        harmony.Patch(draw, prefix: new HarmonyMethod(typeof(Palette), nameof(Draw)));
        harmony.Patch(spawn, postfix: new HarmonyMethod(typeof(Palette), nameof(AfterSpawn)));
    }

    /// <summary>In place of the game's part window while the part list is open; folded away, the game draws its toolbars.</summary>
    private static bool Draw(object __instance, IGameViewport viewport)
    {
        if (failed || Program.Editor is not { } editor || !Game.Shown(__instance)) return true;
        try
        {
            Game.Bind(__instance);
            Sync();
            EditorLooks.Current.Draw(editor, viewport);
            // A look that draws no question of the craft's has none left up, or the editor would wait on it for good.
            if (EditorLooks.Current is not Looks.KspEditor) Crafts.Dismiss();
            Crafts.Name(editor);  // whatever the look: the craft kept at the last way out comes back
            ActionPanel.Hover(editor);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error("stopped after an error; the editor is back to the game's own part list. " + e);
        }
        return false;
    }

    private static void AfterSpawn(PartTemplate partTemplate)
    {
        if (failed) return;
        State.Used(partTemplate.VariantHead.Id);
        Save();
        if (RecentOnly) Changed();
    }

    internal static void Changed() => stale = true;

    internal static void Save()
    {
        try { File.WriteAllText(statePath, State.ToJson()); }
        catch (IOException e) { Log.Error("could not save favourites and settings: " + e.Message); }
    }

    internal static void ToggleFavourite(string id)
    {
        State.ToggleFavourite(id);
        Save();
        Changed();
    }

    private static void Sync()
    {
        tag = Game.Category;
        // Typing searches every category, as it would be tiresome to guess where a part was filed; the category
        // comes back when the box is emptied.
        if (!Search.IsEmpty && tag != EditorTag.All)
        {
            tagBeforeSearch ??= tag;
            Game.Category = tag = EditorTag.All;
        }
        else if (Search.IsEmpty && tagBeforeSearch is { } before)
        {
            if (tag == EditorTag.All) Game.Category = tag = before;
            tagBeforeSearch = null;
        }
        if (tag != lastTag) stale = true;
        if (stale || ++frames % 30 == 0) Refresh();  // Now and then regardless: parts get unlocked meanwhile.
    }

    private static EditorTag lastTag = EditorTag.All;

    private static void Refresh()
    {
        stale = false;
        lastTag = tag;
        var candidates = new List<PartTemplate>();
        // The parts the game's own list would show for this category: what there is to choose from.
        foreach (var template in Game.AllParts())
            if (!template.IsSubPart && !template.IsHiddenVariant && !template.IsHidden && !template.Test && (tag == EditorTag.All || template.HasEditorTag(tag)))
                candidates.Add(template);
        if (RecentOnly)
        {
            var order = State.Recent.Select((id, place) => (id, place)).ToDictionary(r => r.id, r => r.place);
            candidates = [.. candidates.Where(t => order.ContainsKey(t.Id)).OrderBy(t => order[t.Id])];
        }
        var infos = candidates.ConvertAll(Catalog.Of);
        CategoryCount = infos.Count;
        Facets = PartFinder.Facets(infos);
        // A filter that this category has nothing for is dropped rather than left to empty the list unseen.
        if (Mod.Length > 0 && !Facets.Mods.Any(m => m.Name == Mod)) Mod = "";
        if (Sizes.Count > 0 && !Sizes.IsSubsetOf(Facets.Sizes.Select(s => s.Name))) Sizes = [.. Sizes.Intersect(Facets.Sizes.Select(s => s.Name))];
        var query = new PartQuery
        {
            Text = Search.ToString(), Sizes = Sizes, Mod = Mod, FavouritesOnly = FavouritesOnly, Sort = State.Sort, Descending = State.Descending,
        };
        var found = PartFinder.Find(infos, query, State.Favourites);
        ShownCount = found.Count;
        // By type (pods apart from probes) while the list is in its own order; one run once the player has asked
        // for an order of their own, or searches, where the best match must come first.
        bool byType = State.Sort == PartSort.Default && Search.IsEmpty && !RecentOnly;
        Groups = byType
            ? PartFinder.Groups(infos, found).ConvertAll(g => (g.Name, g.Positions.ConvertAll(p => candidates[p])))
            : [("", found.ConvertAll(p => candidates[p]))];
    }
}
