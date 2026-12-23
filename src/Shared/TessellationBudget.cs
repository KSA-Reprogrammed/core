using Brutal;
using Brutal.Logging;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Core;
using HarmonyLib;
using KSA;
using KSA.Rendering.Planet;

namespace KsaShared;

// The ground's tessellation kept within the room the game has for it. The game tessellates the ground within a
// range of the camera (PlanetRenderer._tessellationRange, 50 m) into buffers of a fixed size and does not check
// that it fits (ComputeTessellation.comp, SetupPatches: atomicAdd, no limit): on a small world, whose ground mesh
// is finer, it does not, and holes flash in the ground, others every frame. Measured on Minmus (60 km) at 1080p,
// the camera a metre up: 1 121 906 vertices asked for at 50 m against room for 1 048 576, the holes there exactly
// as long as the count is over; 610 000 at 20 m and no hole; Duna at 50 m: 345 000.
//
// So the range follows what the tessellation counted, read back from the GPU each frame: shortened while the
// fullest of its three buffers is over nine tenths, let out again towards the game's own while it is under three
// quarters. Where it fits (Duna, Kerbin, the Mun) nothing changes. A world first come to starts from a guess by
// its radius, and the range it ended with is kept for the next visit.
//
// Compiled into both mods (src/KSAMainMenu for the menu's film, src/Campaign.Ksa for the game), which do not
// reference each other: the first to install has it.
internal static class TessellationBudget
{
    private const string Key = "KsaReprogrammed.TessellationBudget";
    private const float High = 0.9f, Low = 0.75f, Shortest = 5f;

    private static System.Reflection.FieldInfo? _rangeField;
    private static BufferEx? _read;
    private static MappedMemory? _map;
    private static bool _failed;
    private static float _own, _told;
    private static string? _world;
    private static readonly Dictionary<string, float> Kept = new();
    private static ulong _frame = ulong.MaxValue;

    private static void Log(string line) => DefaultCategory.Log.Info("[TessellationBudget] " + line);

    internal static void Install(Harmony harmony)
    {
        if (AppDomain.CurrentDomain.GetData(Key) != null)
            return;
        AppDomain.CurrentDomain.SetData(Key, true);
        _rangeField = AccessTools.Field(typeof(PlanetRenderer), "_tessellationRange");
        var pass = AccessTools.Method(typeof(PlanetTessellation), nameof(PlanetTessellation.PerformTessellation));
        if (_rangeField == null || pass == null)
        {
            Log("tessellation range or pass not found: the ground of a small world may show holes.");
            return;
        }
        harmony.Patch(pass, postfix: new HarmonyMethod(typeof(TessellationBudget), nameof(After)));
    }

    private static void After(PlanetTessellation __instance, CommandBuffer commandBuffer, IViewport inViewport, Celestial celestial)
    {
        if (_failed || !inViewport.IsMain() || Program.GetPlanetRenderer() is not { } planets)
            return;
        try
        {
            if (_read == null)
            {
                var renderer = (Renderer)AccessTools.Field(typeof(PlanetTessellation), "_renderer").GetValue(__instance)!;
                _read = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo
                {
                    Name = "TessellationBudget.Counters",
                    BufferUsage = VkBufferUsageFlags.TransferDstBit,
                    BufferSize = ByteSize.Of<PlanetTessellationCounters>(),
                    AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,
                });
                _map = _read.Value.Map();
            }
            else if (Program.FrameNumber != _frame)
            {
                _frame = Program.FrameNumber;
                float range = (float)_rangeField!.GetValue(planets)!, want = range;
                if (_own == 0)
                    _own = range;
                if (celestial.Id != _world)
                {
                    if (_world != null)
                        Kept[_world] = range;
                    _world = celestial.Id;
                    want = Kept.TryGetValue(_world, out float kept) ? kept : Math.Clamp(_own * (float)(celestial.MeanRadius / 150e3), Shortest, _own);
                }
                else
                {
                    // (what an earlier frame counted: near enough, the camera moves little in a frame)
                    PlanetTessellationCounters c = _map!.Value.As<PlanetTessellationCounters>();
                    float fill = Math.Max(c.VertexCount / (float)PlanetTessellation.MAX_TESSELLATED_VERTICES,
                        Math.Max(c.IndexCount / (float)PlanetTessellation.MAX_TESSELLATED_INDICES, c.VertexBatchCount / (float)PlanetTessellation.MAX_TESSELLATION_VERTEX_BATCHES));
                    if (fill > High)
                        want = Math.Max(Shortest, range * (fill > 1 ? 0.7f : 0.92f));
                    else if (fill < Low && range < _own)
                        want = Math.Min(_own, range * 1.02f);
                }
                if (want != range)
                    _rangeField.SetValue(planets, want);
                if (Math.Abs(want - _told) > 0.2f * Math.Max(want, _told))
                {
                    _told = want;
                    Log($"range on {_world}: {want:F0} m");
                }
            }
            commandBuffer.CopyBuffer(__instance.CounterBuffer.VkBuffer, _read.Value.VkBuffer, new VkBufferCopy
            {
                SrcOffset = ByteSize.Zero,
                DstOffset = ByteSize.Zero,
                Size = ByteSize.Of<PlanetTessellationCounters>(),
            });
        }
        catch (Exception ex)
        {
            _failed = true;
            Log($"range left alone: {ex.Message}");
        }
    }
}
