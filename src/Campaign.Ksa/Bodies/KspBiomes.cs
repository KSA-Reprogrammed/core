using System.Globalization;
using System.Text.Json;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// The science biomes of the bodies ported from KSP: a mod's KspBiomes/biomes.json (tools/port_ksp_biomes.py) names
/// each body's biomes and the map file that draws them. A vessel's biome on such a body is then KSP's at its
/// latitude and longitude; a body listed with the single biome "" has none (KSP's global one). A body that is not
/// listed, such as every one of the game's own, keeps the latitude bands.
/// </summary>
internal static class KspBiomes
{
    private const string FolderName = "KspBiomes", ListName = "biomes.json";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private static Dictionary<string, BiomeMap>? maps;
    private static CampaignContent? attached;
    private static bool logged;

    private sealed record Entry(string[] Names, string? File);

    /// <summary>The content with the maps of every enabled mod, loaded on first use. Content that already has them is returned as is.</summary>
    internal static CampaignContent Attach(CampaignContent content)
    {
        if (maps is null && ModLibrary.Manifest is not null) maps = Load();
        if (maps is not { Count: > 0 } || ReferenceEquals(content, attached)) return content;
        return attached = content.WithBiomeMaps(maps);
    }

    /// <summary>Logs once per game session where the controlled vessel's biome comes from, to see the maps work.</summary>
    internal static void LogFirst(string vessel, VesselConditions conditions)
    {
        if (logged || maps is null || !maps.TryGetValue(conditions.Body.Id, out var map) || map.Names.Count < 2) return;
        logged = true;
        string biome = CampaignRuntime.Content.BiomeAt(conditions.Body.Id, conditions.LatitudeDegrees, conditions.LongitudeDegrees);
        Log.Info(string.Create(CultureInfo.InvariantCulture,
            $"science biome of {vessel} at {conditions.Body.Id}: {biome} ({conditions.LatitudeDegrees:F2}, {conditions.LongitudeDegrees:F2})"));
    }

    /// <summary>Every enabled mod's maps, by body. A later mod's entry for a body replaces an earlier one's.</summary>
    private static Dictionary<string, BiomeMap> Load()
    {
        var found = new Dictionary<string, BiomeMap>();
        foreach (var mod in ModLibrary.Manifest?.Mods ?? [])
        {
            string? root = ModLibrary.Find(mod.Id)?.DirectoryPath;
            if (string.IsNullOrEmpty(root)) continue;
            string folder = Path.Combine(root, FolderName), list = Path.Combine(folder, ListName);
            if (!File.Exists(list)) continue;
            Dictionary<string, Entry> entries;
            try { entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(list), Json)!; }
            catch (Exception e) when (e is JsonException or IOException or NullReferenceException)
            {
                Log.Error($"{list} is not readable ({e.Message}); its bodies keep the latitude bands.");
                continue;
            }
            foreach (var (body, entry) in entries)
            {
                string? file = entry?.File is { Length: > 0 } name ? Path.Combine(folder, name) : null;
                try
                {
                    if (entry?.Names is not { Length: > 0 } names) throw new InvalidDataException("no biome names");
                    found[body] = file is null ? BiomeMap.Single(names[0]) : BiomeMap.Load(names, File.ReadAllBytes(file));
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Log.Error($"{file ?? list} is not readable ({e.Message}); {body} keeps the latitude bands.");
                }
            }
        }
        Log.Info($"KSP biomes: {found.Count} bodies with maps, {found.Values.Count(m => m.Names.Count == 1)} of them with none of their own.");
        return found;
    }
}
