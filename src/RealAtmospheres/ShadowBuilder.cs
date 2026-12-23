namespace RealAtmospheres;

/// <summary>
/// Builds the shadow shader tree at every launch, cache\ShadowContent\Core\Shaders\** (a full copy
/// of the game's, then patched), which ModMain's redirect makes the game compile from. The full copy matters:
/// shaderc resolves an #include relative to the including file, so once a top-level shader is read from here, its
/// includes are too. The folder name contains "Content" so the game's shader reloader still finds a mod path in it.
///
/// Every patch is all-or-nothing and fail-soft: if one of its anchors is missing or occurs a different number of
/// times than expected (a game update changed the shader), none of its edits are made, it is listed as skipped,
/// and the game runs that part stock.
/// </summary>
internal static class ShadowBuilder
{
    public static string? ShadowShadersRoot;

    /// <summary>A named, switchable patch of the shader tree. Sites null: off by settings or nothing to do (Why says which).</summary>
    public sealed record ShaderPatch(string Name, Payloads.Site[]? Sites, string? Why = null);

    public static readonly List<string> Applied = new(), Skipped = new(), Off = new();

    public static void Build(string coreDir, string shadow, IEnumerable<ShaderPatch> patches)
    {
        string src = Path.Combine(coreDir, "Shaders");
        string dst = Path.Combine(shadow, "Core", "Shaders");
        if (Directory.Exists(dst))
            Directory.Delete(dst, recursive: true);
        CopyTree(src, dst);

        foreach (ShaderPatch patch in patches)
        {
            if (patch.Sites == null)
            {
                Off.Add(patch.Why == null ? patch.Name : $"{patch.Name} ({patch.Why})");
                continue;
            }
            string? problem = Apply(dst, patch.Sites);
            if (problem == null) Applied.Add(patch.Name);
            else Skipped.Add($"{patch.Name} ({problem})");
        }
        if (Settings.DebugBreakShader.Length > 0)
        {
            string broken = Path.Combine(dst, Settings.DebugBreakShader.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(broken))
            {
                File.AppendAllText(broken, "\n#error RealAtmospheres debug_break_shader\n");
                Log($"WARN: debug_break_shader: {Settings.DebugBreakShader} broken on purpose, to test the fallback");
            }
        }
        ShadowShadersRoot = dst;
    }

    /// <summary>Applies every site of one patch, or none. Returns null, or why it was skipped.</summary>
    private static string? Apply(string shadersDir, Payloads.Site[] sites)
    {
        var texts = new Dictionary<string, string>();
        foreach (Payloads.Site site in sites)
        {
            string path = Path.Combine(shadersDir, site.File.Replace('/', Path.DirectorySeparatorChar));
            if (!texts.TryGetValue(path, out string? text))
            {
                if (!File.Exists(path)) return $"{site.File} missing";
                text = texts[path] = ReadLf(path);
            }
            int n = CountOf(text, site.Stock);
            if (n != site.Count)
                return $"{site.File} anchor '{Truncate(site.Stock)}' found {n}x, expected {site.Count}";
            texts[path] = text.Replace(site.Stock, site.Patch);
        }
        foreach (var (path, text) in texts)
            File.WriteAllText(path, text);
        return null;
    }

    /// <summary>Read with newlines normalized to LF so multi-line anchors match whatever the file's line ends.</summary>
    private static string ReadLf(string path) => File.ReadAllText(path).Replace("\r\n", "\n");

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));
        foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(dst, Path.GetRelativePath(src, file)), overwrite: true);
    }

    private static int CountOf(string s, string needle)
    {
        int count = 0;
        for (int i = s.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = s.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Truncate(string s)
    {
        s = s.Trim().Replace("\n", "\\n");
        return s.Length <= 60 ? s : s[..60] + "...";
    }

    internal static void Log(string msg) => Console.WriteLine("RealAtmospheres - " + msg);
}
