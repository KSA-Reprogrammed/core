using System.Text.Json;
using HarmonyLib;
using StarMap.API;

namespace Reprogrammed;

/// <summary>
/// The mod's one entry point: brings its content up to date, points the game to it, and starts the modules. Each of
/// them stands alone, and one turned off in settings/modules.json is not started.
/// </summary>
[StarMapMod]
public sealed class Entry
{
    private const string HarmonyId = "KsaReprogrammed";
    private readonly Harmony harmony = new(HarmonyId);
    private Campaign.Ksa.CampaignMod? campaign;
    private Vab.Ksa.VabMod? editor;
    private KSAMainMenu.Mod? menu;
    private RealAtmospheres.ModMain? skies;

    private sealed record Modules(bool Campaign = true, bool Editor = true, bool Menu = true, bool Skies = true);

    [StarMapBeforeMain]
    public void BeforeMain()
    {
        Exporter.Update();
        harmony.Patch(AccessTools.Method(typeof(KSA.Mod), nameof(KSA.Mod.MakeUsing)), prefix: new HarmonyMethod(typeof(Entry), nameof(FromContent)));
        harmony.Patch(AccessTools.Method(typeof(KSA.Program), "OnFrame"), prefix: new HarmonyMethod(typeof(Entry), nameof(TakesTime)));
        var on = Chosen();
        if (on.Campaign) (campaign = new()).Initialize();
        if (on.Editor) (editor = new()).Initialize();
        // Not beside the mods the last two are forks of, which patch the same places.
        if (on.Menu && !Loads("KSAMainMenu")) (menu = new()).BeforeMain();
        if (on.Skies && !Loads("RealAtmospheres")) (skies = new()).BeforeMain();
    }

    private static bool Loads(string id) => KSA.ModLibrary.Manifest?.Mods.Any(mod => mod.Id == id && mod.Enabled) == true;

    /// <summary>The game reads a mod's assets from the folder its mod.toml is in: for this one, the content's.</summary>
    private static void FromContent(string id, ref string manifestPath)
    {
        if (id == ModFolders.Id) manifestPath = Path.Combine(ModFolders.Content, "mod.toml");
    }

    /// <summary>
    /// The game times its first frame by a stopwatch it has only just started, so that frame can last no time at all.
    /// Its orbit camera, which sets out from the centre of the world it follows, is then still there, and stops the game
    /// as it is kept out of the ground: from there no direction is up. The shortest time the stopwatch tells moves it off.
    /// </summary>
    private static void TakesTime(ref double dtPlayer) => dtPlayer = Math.Max(dtPlayer, 1e-7);

    private static Modules Chosen()
    {
        string file = ModFolders.Setting("modules.json");
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<Modules>(File.ReadAllText(file)) ?? new();
            File.WriteAllText(file, JsonSerializer.Serialize(new Modules(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[Reprogrammed] modules.json was not read, every module is on: {e.Message}");
        }
        return new();
    }

    [StarMapAfterGui]
    public void AfterGui(double dt)
    {
        campaign?.Draw(dt);
        editor?.Draw(dt);
    }

    [StarMapAfterOnFrame]
    public void AfterOnFrame(double currentPlayerTime, double dtPlayer) => campaign?.OnFrame(currentPlayerTime, dtPlayer);

    [StarMapUnload]
    public void Unload()
    {
        campaign?.Unload();
        editor?.Unload();
        menu?.Unload();
        skies?.Unload();
        harmony.UnpatchAll(HarmonyId);
    }
}
