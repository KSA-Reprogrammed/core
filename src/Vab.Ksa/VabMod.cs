using HarmonyLib;

namespace Vab.Ksa;

/// <summary>
/// The vehicle editor and the space center: a better part list (search, order, filters, sub-categories, favourites,
/// fuller part cards), which reads what it knows about parts from the game and from the part-info.json files any mod
/// may ship. It stands alone: it needs none of this mod's other modules.
/// </summary>
public sealed class VabMod
{
    private const string HarmonyId = "KsaReprogrammed.Editor";
    private readonly HashSet<Type> told = [];
    private Harmony? harmony;

    public void Initialize()
    {
        try
        {
            Catalog.Load();
            Icons.Load(Path.Combine(ModFolders.Content, "icons"));
            Palette.Load(ModFolders.Setting("editor.json"));
            harmony = new Harmony(HarmonyId);
            TextureRoom.Install(harmony);
            Palette.Install(harmony);
            ActionPanel.Install(harmony);
            Crafts.Install(harmony);
            GameWindows.Install(harmony);
            Looks.Ksp.Install(harmony, Path.Combine(ModFolders.Content, "editor"));
            Ksc.Load(ModFolders.Content, ModFolders.Setting("space-center.json"));
            Ksc.Install(harmony);
            Log.Info($"initialized: {Catalog.Described} described part(s) from {Catalog.Files} file(s).");
        }
        catch (Exception e)
        {
            // A broken install must not take the game down: the editor then simply stays as the game made it.
            harmony?.UnpatchAll(HarmonyId);
            harmony = null;
            Log.Error("initialization failed; the editor is unchanged. " + e);
        }
    }

    public void Draw(double dt)
    {
        try { Ksc.Draw(dt); }
        catch (Exception e)
        {
            // Once, with where it failed: the loader's own catch says that it did, every frame.
            if (told.Add(e.GetType())) Log.Error("the space center could not be drawn. " + e);
        }
    }

    public void Unload() => harmony?.UnpatchAll(HarmonyId);
}

internal static class Log
{
    internal static void Info(string message) => Console.WriteLine("[Vab] " + message);
    internal static void Error(string message) => Console.Error.WriteLine("[Vab] " + message);
}
