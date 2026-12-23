using KSA;

namespace KsaShared;

/// <summary>
/// Where this mod reads and writes. The folder it was installed in is only ever read: a mod manager shares it between
/// instances, and replaces it whole at an update. All that is made or saved on this PC is in a folder of the mod's own
/// beside the game's saves, and stays there through an update.
/// </summary>
internal static class ModFolders
{
    internal const string Id = "KSA-Reprogrammed";

    /// <summary>The mod as installed.</summary>
    internal static readonly string Shipped = Path.GetDirectoryName(typeof(ModFolders).Assembly.Location)!;

    /// <summary>What is made or saved here: settings, the export from the player's KSP, logs.</summary>
    internal static readonly string Data = Path.Combine(Constants.DocumentsFolderPath, Id);

    /// <summary>What the game loads of this mod: what an export made (tools/install.py), or as shipped before one. Its
    /// mod.toml is written last, so a folder without one is not whole. Not asked for before Update has run.</summary>
    internal static string Content => content ??= File.Exists(Path.Combine(Data, "content", "mod.toml")) ? Path.Combine(Data, "content") : Path.Combine(Shipped, "content");
    private static string? content;

    /// <summary>The part-info.json files: this mod's, and those any other mod ships, in any of its folders.</summary>
    internal static IEnumerable<string> PartInfo()
    {
        string mods = Path.GetDirectoryName(Shipped)!;
        return Directory.GetDirectories(mods).Where(folder => folder != Shipped).Append(Content)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "part-info.json", SearchOption.AllDirectories));
    }

    /// <summary>A file of the player's settings, its folder made.</summary>
    internal static string Setting(string file) => In("settings", file);

    /// <summary>A file this mod can make again at any time.</summary>
    internal static string Cached(string file) => In("cache", file);

    /// <summary>A file for a report of what went wrong.</summary>
    internal static string Logged(string file) => In("logs", file);

    private static string In(string folder, string file)
    {
        folder = Path.Combine(Data, folder);
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, file);
    }
}
