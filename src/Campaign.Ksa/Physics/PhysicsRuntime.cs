using System.Text.Json;
using Campaign.Core.Physics;
using HarmonyLib;

namespace Campaign.Ksa.Physics;

/// <summary>
/// The physics profile of the star system in play (<c>physics/profiles.json</c> in the mod folder, see
/// <see cref="PhysicsCatalog"/>). Without the file every system keeps the game's own physics.
/// </summary>
public static class PhysicsRuntime
{
    internal static PhysicsCatalog Catalog { get; private set; } = PhysicsCatalog.Empty;

    private static volatile PhysicsProfile active = PhysicsProfile.Native;

    /// <summary>The profile of the system created last: the one in play.</summary>
    internal static PhysicsProfile Active => active;

    /// <summary>
    /// For the main menu (found by reflection): a resized copy's profile name, so that saves of the system it copies
    /// (the same bodies at other sizes) never load into it; null for every other system.
    /// </summary>
    public static string? ProfileFor(string systemId) => Catalog.IsCopy(systemId) ? Catalog.For(systemId).Name : null;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string path = Path.Combine(modDirectory, "physics", "profiles.json");
        try
        {
            if (File.Exists(path)) Catalog = PhysicsCatalog.Load(File.ReadAllText(path));
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException)
        {
            Log.Error($"physics: {path} is not readable ({e.Message}); every system keeps the game's physics.");
        }
        Log.Info($"physics: {Catalog.Copies.Count} resized system(s): {string.Join(", ", Catalog.Copies.Select(c => $"{c.Id} ({c.Profile.Name} of {c.Of})"))}.");
        SystemScaler.Install(harmony);
        AeroPatch.Install(harmony);
        HeadingHold.Install(harmony);
    }

    internal static PhysicsProfile Activate(string systemId)
    {
        var chosen = Catalog.For(systemId);
        active = chosen;
        Log.Info($"physics: '{systemId}' runs the {chosen.Name} profile (KSP aero {(chosen.KspAero ? "on" : "off")}, heating x{chosen.Reentry.HeatingMultiplier}).");
        return chosen;
    }
}
