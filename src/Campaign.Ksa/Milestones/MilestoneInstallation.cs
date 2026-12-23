using Campaign.Core;
using Campaign.Core.Milestones;

namespace Campaign.Ksa.Milestones;

/// <summary>Reads the shipped catalog, an optional replacement, then the player's ordered overlays.</summary>
internal static class MilestoneInstallation
{
    internal static MilestoneCatalog Load(string directory)
    {
        var catalog = MilestoneCatalog.Load();
        foreach (var (from, file) in new[] { (directory, "milestones.default.json"), (ModFolders.Data, "milestones.json") })
        {
            string path = Path.Combine(from, file);
            if (!File.Exists(path)) continue;
            try { catalog = MilestoneCatalog.Load(File.ReadAllText(path)); }
            catch (Exception e) when (IsReadFailure(e)) { Log.Error($"[Milestones] {file} was skipped. {e.Message}"); }
        }

        string folder = Path.Combine(ModFolders.Data, "milestones");
        string[] overlays;
        try
        {
            overlays = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : [];
            Array.Sort(overlays, StringComparer.Ordinal);
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            Log.Error($"[Milestones] Could not list milestone packs. {e.Message}");
            overlays = [];
        }
        foreach (string path in overlays)
        {
            string file = Path.GetFileName(path);
            try { catalog = catalog.WithPack(file, File.ReadAllText(path)); }
            catch (Exception e) when (IsReadFailure(e)) { Log.Error($"[Milestones] {file} was skipped. {e.Message}"); }
        }
        Log.Info($"[Milestones] {catalog.Definitions.Length} milestone definitions active.");
        return catalog;
    }

    private static bool IsReadFailure(Exception error) => error is ContentException or IOException or UnauthorizedAccessException;
}
