// Saves for the menu (from KSASaveLauncher, which this mod replaces). A save records its system (meta.toml
// `systems`); KSA swaps to it on load when it is another one, so the menu only reads it to say so.

using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Brutal.Logging;
using Brutal.Numerics;
using KSA;

namespace KSAMainMenu;

/// A save folder's meta.toml, read directly.
internal sealed record SaveInfo(string Id, string Name, DateTime Updated, string[] Systems, string Version)
{
    public string System => Systems.FirstOrDefault() ?? "";
    public bool SystemInstalled => System.Length == 0 || GameWorlds.All.Any(s => s.Id == System);
}

internal static class SaveFolder
{
    private static readonly Regex Str = new(@"^\s*(\w+)\s*=\s*""([^""]*)""", RegexOptions.Multiline);
    private static readonly Regex Systems = new(@"^\s*systems\s*=\s*\[([^\]]*)\]", RegexOptions.Multiline);
    private static readonly Regex Updated = new(@"^\s*updated\s*=\s*(\S+)", RegexOptions.Multiline);

    public static List<SaveInfo> All()
    {
        var list = new List<SaveInfo>();
        string root = GameSaves.SaveFolderPath;
        if (!Directory.Exists(root))
            return list;
        foreach (string dir in Directory.GetDirectories(root))
        {
            string meta = Path.Combine(dir, "meta.toml");
            if (!File.Exists(meta))
                continue;
            try
            {
                string text = File.ReadAllText(meta);
                var kv = Str.Matches(text).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
                Match sys = Systems.Match(text);
                string[] systems = sys.Success
                    ? sys.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => s.Trim('"')).Where(s => s.Length > 0).ToArray()
                    : Array.Empty<string>();
                DateTime updated = Updated.Match(text) is { Success: true } u &&
                                   DateTime.TryParse(u.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime t)
                    ? t : Directory.GetLastWriteTime(dir);
                list.Add(new SaveInfo(Path.GetFileName(dir), kv.GetValueOrDefault("name", Path.GetFileName(dir)), updated,
                    systems, kv.GetValueOrDefault("version", "")));
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Warning($"[KSAMainMenu] unreadable save {dir}: {ex.Message}");
            }
        }
        return list.OrderByDescending(s => s.Updated).ToList();
    }

    public static bool Exists(string name) => Directory.Exists(Path.Combine(GameSaves.SaveFolderPath, name));

    public static string SystemName(string id)
    {
        if (id.Length == 0)
            return "unknown system";
        return GameWorlds.All.FirstOrDefault(s => s.Id == id)?.GetName() is { Length: > 0 } n ? n : id;
    }
}

/// Which saves fit which worlds. A save keeps its vehicles wherever their parent bodies exist (KSA drops the rest), so a
/// save from world A loads into world B when B has every body A has: Kerbol into KerbolInterstellar, Sol into
/// SolSystemInterstellar (body-based, not by system id). Both must also use the same part
/// profile: KerbolInterstellar holds Sol's bodies too, but a Sol save's real-scale craft would load as stock parts
/// (same part ids) around the wrong home.
internal static class Worlds
{
    private static readonly Dictionary<string, HashSet<string>?> Cache = new();

    public static HashSet<string>? Bodies(string world)
    {
        if (Cache.TryGetValue(world, out HashSet<string>? known))
            return known;
        HashSet<string>? bodies = null;
        try
        {
            if (SystemLibrary.Find(world) is { } t)
                bodies = t.BodyTemplates().Where(b => b is not VehicleTemplate).Select(b => b.Id).ToHashSet();   // fork: 2026.11 lists entries, see Compat.cs
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] bodies of '{world}': {ex.Message}");
        }
        return Cache[world] = bodies is { Count: > 0 } ? bodies : null;
    }

    public static bool CanLoadInto(string saveWorld, string world) =>
        saveWorld.Length == 0 || saveWorld == world ||
        (Profile(saveWorld) == Profile(world) &&
         Bodies(saveWorld) is { } from && Bodies(world) is { } into && from.IsSubsetOf(into));

    private static MethodInfo? _profileFor;
    private static MethodInfo? _physicsProfileFor;
    private static bool _profileSearched;

    /// The world's part profile: the campaign mod's physics profile for a resized system copy (a KSRSS save is not a Sol
    /// save though their bodies match), else KSAWorld's World.ProfileFor(systemId) when it has one, else its rule
    /// (worlds whose id starts with "Kerbol" are stock, the rest real).
    public static string Profile(string world)
    {
        if (!_profileSearched)
        {
            _profileSearched = true;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name == "Campaign.Ksa")
                    _physicsProfileFor = asm.GetType("Campaign.Ksa.Physics.PhysicsRuntime")?.GetMethod("ProfileFor", new[] { typeof(string) });
                else if (asm.GetName().Name == "KSAWorld")
                    _profileFor = asm.GetType("KSAWorld.World")?.GetMethod("ProfileFor", new[] { typeof(string) });
            }
        }
        try
        {
            if (_physicsProfileFor?.Invoke(null, new object[] { world }) is string pp)
                return pp;
            if (_profileFor?.Invoke(null, new object[] { world }) is string p)
                return p;
        }
        catch
        {
            // fall back to the rule
        }
        return world.StartsWith("Kerbol", StringComparison.Ordinal) ? "stock" : "real";
    }
}
