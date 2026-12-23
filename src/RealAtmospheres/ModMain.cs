using System.Reflection;
using Brutal.ShaderCApi;
using Brutal.VulkanApi;
using HarmonyLib;
using RenderCore;

namespace RealAtmospheres;

/// <summary>
/// RealAtmospheres (this project's fork of Brimfyr's Real Atmospheres): the generic half of its sky rendering, for
/// any star system. At StarMap's before-main hook, before any shader is compiled, it builds a patched copy of the
/// game's shader folder in the mod's cache (ShadowBuilder) and redirects the game's shader loads into it with a
/// prefix on RenderCore.ShaderModuleUtils.FromFile. No game file is touched; a game update changes the source the
/// copy is rebuilt from at the next launch, and an anchor the update moved skips its patch (logged).
///
/// A shader that the patches make fail to compile is not fatal: a finalizer on the same method catches the error,
/// logs it, and compiles the game's own file instead (its includes then resolve in the game's tree, all stock), and
/// every later load of that file goes straight to the stock one.
/// </summary>
public sealed class ModMain
{
    private const string HarmonyId = "KsaReprogrammed.Skies";
    private const string ShadersMarker = @"\Content\Core\Shaders\";
    private static Harmony? _harmony;

    [ThreadStatic] private static bool _bypass;
    private static readonly HashSet<string> Failed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object FailedLock = new();

    public void BeforeMain()
    {
        try
        {
            Install();
        }
        catch (Exception e)
        {
            // Whatever went wrong, the game must run as it would without the mod.
            ShadowBuilder.ShadowShadersRoot = null;
            try { _harmony?.UnpatchAll(HarmonyId); } catch { /* Best effort: the warning below already reports the failure. */ }
            ShadowBuilder.Log("WARN: not installed, the game runs stock: " + e);
        }
    }

    public void Unload() => _harmony?.UnpatchAll(HarmonyId);

    private static void Install()
    {
        Settings.Load();

        Type modType = AccessTools.TypeByName("KSA.Mod") ?? throw new InvalidOperationException("KSA.Mod not found");
        string installRoot = Path.GetDirectoryName(modType.Assembly.Location)!;
        string coreDir = Path.Combine(installRoot, "Content", "Core");
        if (!Directory.Exists(Path.Combine(coreDir, "Shaders")))
            throw new DirectoryNotFoundException("the game's shaders not found under " + coreDir);
        MethodInfo fromFile = FindFromFile(modType, installRoot);
        ShadowBuilder.Build(coreDir, ModFolders.Cached("ShadowContent"), ShaderPatches());

        _harmony = new Harmony(HarmonyId);
        _harmony.Patch(fromFile,
            prefix: new HarmonyMethod(typeof(ModMain), nameof(ShaderFromFilePrefix)),
            finalizer: new HarmonyMethod(typeof(ModMain), nameof(ShaderFromFileFinalizer)));

        if (!Settings.NearbyBody)
            ShadowBuilder.Off.Add("nearby-body (settings)");
        else if (NearbyBody.Install(_harmony) is string why)
            ShadowBuilder.Skipped.Add($"nearby-body ({why})");
        else
            ShadowBuilder.Applied.Add("nearby-body");

        // The shaders' half is in the list above; this is the per-frame half that tells them how far to fade.
        if (Settings.StarsDimmedByGlare && StarGlare.Install(_harmony) is string glare)
            ShadowBuilder.Skipped.Add($"stars-dimmed-by-glare frame ({glare})");

        ShadowBuilder.Log($"patches: {ShadowBuilder.Applied.Count} applied [{string.Join(", ", ShadowBuilder.Applied)}]; "
            + $"{ShadowBuilder.Skipped.Count} skipped [{string.Join("; ", ShadowBuilder.Skipped)}]; "
            + $"{ShadowBuilder.Off.Count} off [{string.Join(", ", ShadowBuilder.Off)}]");
        ShadowBuilder.Log($"shaders compiled from {ShadowBuilder.ShadowShadersRoot}; one that fails there falls back to the game's own");
    }

    /// <summary>The shader patches, each on its own switch (skies.toml, loaded first).</summary>
    internal static List<ShadowBuilder.ShaderPatch> ShaderPatches()
    {
        var patches = new List<ShadowBuilder.ShaderPatch>
        {
            Settings.CloudTerminator ? new("cloud-terminator", Payloads.CloudTerminator) : new("cloud-terminator", null, "settings"),
            Settings.TerrainShadow ? new("terrain-shadow", Payloads.TerrainShadow) : new("terrain-shadow", null, "settings"),
            Settings.ThickDeckLight ? new("thick-deck-light", Payloads.ThickDeckLight(Settings.DeckMinThicknessKm)) : new("thick-deck-light", null, "settings"),
            Settings.StarsHiddenBySky
                ? new("stars-hidden-by-sky", Payloads.StarsHiddenBySky(Settings.StarsFullBelow, Settings.StarsGoneAbove))
                : new("stars-hidden-by-sky", null, "settings"),
            Settings.StarsDimmedByGlare ? new("stars-dimmed-by-glare", StarGlare.ShaderSites()) : new("stars-dimmed-by-glare", null, "settings"),
            Settings.RingLight ? new("ring-light", Payloads.RingLight(Settings.RingMinSunDeg)) : new("ring-light", null, "settings"),
        };
        if (!Settings.DensityTables)
            patches.Add(new("density-tables", null, "settings"));
        else
        {
            List<DensityTable> tables = DensityTables.Load();
            if (tables.Count == 0)
                patches.Add(new("density-tables", null, "no *.density.toml table found"));
            else
            {
                ShadowBuilder.Log("density tables: " + string.Join(", ", tables.Select(t => FormattableString.Invariant(
                    $"{t.Id} ({t.LnDensity.Length} x {t.StepM / 1000:0.##} km, {t.Source}; physical gas column {Math.Exp(-DensityTables.ColumnShift(t)):0.##}x the visual one")
                    + (Settings.DensityKeepColumn ? ", the visual column kept)" : ", bottom density kept)"))));
                patches.Add(new($"density-tables[{tables.Count}]", Payloads.DensityTables(DensityTables.Glsl(tables, Settings.DensityKeepColumn))));
            }
        }
        return patches;
    }

    /// <summary>
    /// ShaderModuleUtils.FromFile(Device, string, out VkShaderStageFlags, CompileOptions?). Planet.Render.Core loads
    /// lazily and may not be in the process yet at before-main: it is loaded into KSA's own load context first, so
    /// the method patched is the one the game will call.
    /// </summary>
    private static MethodInfo FindFromFile(Type modType, string installRoot)
    {
        Type? utils = AccessTools.TypeByName("RenderCore.ShaderModuleUtils");
        if (utils == null)
        {
            var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(modType.Assembly)
                ?? System.Runtime.Loader.AssemblyLoadContext.Default;
            utils = context.LoadFromAssemblyPath(Path.Combine(installRoot, "Planet.Render.Core.dll")).GetType("RenderCore.ShaderModuleUtils");
        }
        if (utils == null)
            throw new InvalidOperationException("RenderCore.ShaderModuleUtils not found");
        return utils.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == "FromFile"
                   && m.GetParameters() is { Length: 4 } p && p[1].ParameterType == typeof(string) && p[1].Name == "filePath")
               ?? throw new InvalidOperationException("ShaderModuleUtils.FromFile(device, filePath, out shaderStage, options) not found");
    }

    /// <summary>Remaps a game shader path into the shadow tree; __state keeps the game's path for the finalizer.</summary>
    public static void ShaderFromFilePrefix(ref string filePath, out string? __state)
    {
        __state = null;
        string? root = ShadowBuilder.ShadowShadersRoot;
        if (_bypass || root == null) return;
        string full = Normalize(filePath);
        int i = full.IndexOf(ShadersMarker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return;
        lock (FailedLock)
            if (Failed.Contains(full)) return;
        string candidate = Path.Combine(root, full[(i + ShadersMarker.Length)..]);
        if (!File.Exists(candidate)) return;
        __state = full;
        filePath = candidate;
    }

    /// <summary>
    /// A redirected shader that failed: logged, marked, and compiled from the game's own file instead. If that fails
    /// too the error is the game's, and it goes on as it would have.
    /// </summary>
    public static Exception? ShaderFromFileFinalizer(Exception? __exception, Device device, ref VkShaderStageFlags shaderStage,
        CompileOptions? options, ref VkShaderModule __result, string? __state)
    {
        if (__exception == null || __state == null)
            return __exception;
        lock (FailedLock)
            Failed.Add(__state);
        string first = __exception.Message.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? __exception.GetType().Name;
        ShadowBuilder.Log($"WARN: {Path.GetFileName(__state)} does not compile with this mod's patches ({first}); the game's own shader is used");
        _bypass = true;
        try
        {
            __result = ShaderModuleUtils.FromFile(device, __state, out shaderStage, options);
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
        finally
        {
            _bypass = false;
        }
    }

    /// <summary>Full path with consistent separators; relative paths resolve against the game's working directory.</summary>
    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path.Replace('/', '\\')); }
        catch { return path; }
    }
}
