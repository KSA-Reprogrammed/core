using System.Reflection;
using Brutal.VulkanApi;
using HarmonyLib;
using KSA;
using RenderCore.Pipelines;

namespace Campaign.Ksa;

/// <summary>
/// One compile per variant of a ground clutter shader. Building a kind of clutter compiles its shaders from source
/// again, about fifteen of them at 15 ms each, although a system's kinds share a few dozen variants between them:
/// 254 compiles and nearly four seconds for Kerbin's eleven kinds, and every body's kinds are built when a star
/// system loads. So each variant is compiled once here and handed out again.
/// <para>A variant is named by where it is asked for (which of the kind's pipelines), the material flags its macros
/// are made from, and the shader. The compiled modules are kept for the session; a settings change or a new star
/// system starts the list over, since either can change what a variant compiles to.</para>
/// </summary>
internal static class ClutterShaders
{
    private static readonly List<(MethodBase Original, MethodInfo Patch)> Applied = new();
    private static readonly Dictionary<(string Variant, string Shader), VkShaderModule> Compiled = new();
    private static string? pipeline, macros;

    internal static void Install(Harmony harmony)
    {
        try
        {
            Patch(harmony);
        }
        catch (Exception e)
        {
            foreach (var (original, patch) in Applied) harmony.Unpatch(original, patch);
            Applied.Clear();
            Log.Error("ground clutter shaders: the game's clutter pipelines are not as expected; a body's clutter takes seconds to build when the camera comes near. " + e.Message);
        }
    }

    private static void Patch(Harmony harmony)
    {
        foreach (string name in new[] { "CreateColorRenderer", "CreateDepthPrePassRenderer", "CreateDepthNormalPrePassRenderer", "CreateShadowDepthRenderer" })
            Apply(harmony, Method(typeof(ClutterEcotypeRenderData), name), nameof(Enter), nameof(Leave));
        Apply(harmony, Method(typeof(ClutterViewResources), nameof(ClutterViewResources.CreatePipelines)), nameof(EnterView), nameof(Leave));
        Apply(harmony, Method(typeof(GroundClutterMaterialReference), nameof(GroundClutterMaterialReference.PopulateShaderMacrosFromFlags), 3), postfix: nameof(Macros));
        Apply(harmony, Method(typeof(GroundClutterRenderer), nameof(GroundClutterRenderer.RebuildFrameResources)), nameof(Forget));
        Apply(harmony, Method(typeof(GroundClutterRenderer), nameof(GroundClutterRenderer.CreateRenderData)), nameof(Forget));
        // Last: without the ones above it does nothing.
        Apply(harmony, Method(typeof(KSA.Rendering.Utils), nameof(KSA.Rendering.Utils.SetShaderFromMod)), nameof(Reuse));
    }

    private static MethodInfo Method(Type type, string name, int parameters = -1) =>
        AccessTools.GetDeclaredMethods(type).SingleOrDefault(m => m.Name == name && (parameters < 0 || m.GetParameters().Length == parameters))
        ?? throw new MissingMethodException(type.Name, name);

    private static void Apply(Harmony harmony, MethodInfo original, string? prefix = null, string? finalizer = null, string? postfix = null)
    {
        foreach (var (name, kind) in new[] { (prefix, 0), (finalizer, 1), (postfix, 2) })
        {
            if (name is null) continue;
            var patch = new HarmonyMethod(AccessTools.Method(typeof(ClutterShaders), name));
            harmony.Patch(original, prefix: kind == 0 ? patch : null, finalizer: kind == 1 ? patch : null, postfix: kind == 2 ? patch : null);
            Applied.Add((original, patch.method));
        }
    }

    private static void Enter(MethodBase __originalMethod)
    {
        pipeline = __originalMethod.Name;
        macros = null;
    }

    // The culling pipelines of a view take no material: their one macro says which view it is.
    private static void EnterView(ClutterViewResources __instance)
    {
        pipeline = "view";
        macros = __instance.ViewType.ToString();
    }

    private static void Leave() => pipeline = macros = null;

    private static void Macros(GroundClutterMaterialReference.PipelineFlags flags, bool inAlphaToCoverage)
    {
        if (pipeline is not null) macros = $"{(int)flags}/{inAlphaToCoverage}";
    }

    private static void Forget() => Compiled.Clear();

    /// <summary>In place of the game's compile-and-own: the kept module, lent (a pipeline does not destroy a lent module).</summary>
    private static bool Reuse(SimpleShaderStages stages, Device device, string modId, bool useCustomOptions)
    {
        if (pipeline is null || macros is null || !useCustomOptions || !stages.CompileOptions.HasValue) return true;
        var shader = ModLibrary.Get<ShaderReference>(modId);
        var key = (pipeline + "/" + macros, modId);
        if (!Compiled.TryGetValue(key, out var module))
        {
            var fresh = shader.CompileVariantWithCustomOptions(stages.CompileOptions.Value);
            if (!fresh.HasValue) return true;
            Compiled[key] = module = fresh.Value;
        }
        stages.SetShader(device, () => module, shader.Stage);
        return false;
    }
}
