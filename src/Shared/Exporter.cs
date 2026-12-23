using System.Diagnostics;
using KSA;

namespace KsaShared;

/// <summary>
/// The tool that makes the game's content from the player's own KSP (tools/bridge.py, on the Python beside it). Only a
/// release has it.
/// </summary>
internal static class Exporter
{
    private static readonly string Tools = Path.Combine(ModFolders.Shipped, "tools");

    internal static bool Here => File.Exists(Path.Combine(Tools, "bridge.py"));

    /// <summary>The release's number, which the content it installs also carries; empty in a development instance.</summary>
    internal static string Version => VersionOf(ModFolders.Shipped);

    /// <summary>For the foot of the menu: the release, and the game's build where it is not the one the mod was made for.</summary>
    internal static string About
    {
        get
        {
            string madeFor = $"{typeof(Exporter).Assembly.GetReferencedAssemblies().First(a => a.Name == "KSA").Version}", have = $"{typeof(Universe).Assembly.GetName().Version}";
            return $"KSA Reprogrammed {Version}" + (have == madeFor ? "" : $", made for KSA {madeFor}: some things may not work on {have}");
        }
    }

    /// <summary>What it writes: the export itself, and what the first-start screen reads of it.</summary>
    internal static string Folder => Path.Combine(ModFolders.Data, "export");

    /// <summary>A run of it, ready to start.</summary>
    internal static ProcessStartInfo Run(params string[] arguments)
    {
        Directory.CreateDirectory(ModFolders.Data);
        // Nothing is written beside the tools, Python's compiled files included; nor is their folder held open by standing in it.
        var start = new ProcessStartInfo(Path.Combine(Tools, "python", "python.exe"),
            ["-P", "-X", "pycache_prefix=" + ModFolders.Cached("python"), Path.Combine(Tools, "bridge.py"), .. arguments])
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = ModFolders.Data
        };
        start.Environment["KSA_DATA"] = ModFolders.Data;
        start.Environment["KSA_PATH"] = Path.GetDirectoryName(typeof(Universe).Assembly.Location);
        return start;
    }

    /// <summary>
    /// After an update of the mod: what it ships goes under the player's export, which is kept. An export that has to be
    /// made again for it is asked for on the first-start screen. Where this fails the game has the content as shipped.
    /// </summary>
    internal static void Update()
    {
        string made = Path.Combine(ModFolders.Data, "content");
        if (!Here || !Directory.Exists(made) || VersionOf(made) == Version) return;
        Console.WriteLine($"[Reprogrammed] updating to {Version}");
        try
        {
            using var run = Process.Start(Run("update"))!;
            run.WaitForExit();
            if (run.ExitCode == 0) return;
            Console.Error.WriteLine($"[Reprogrammed] the update failed (code {run.ExitCode}): see {ModFolders.Logged("install.txt")}");
        }
        catch (Exception e) { Console.Error.WriteLine("[Reprogrammed] the update failed: " + e.Message); }
        File.Delete(Path.Combine(made, "mod.toml"));
    }

    private static string VersionOf(string folder)
    {
        string file = Path.Combine(folder, "version.txt");
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "";
    }
}
