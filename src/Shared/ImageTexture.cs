using Brutal.ImGuiApi;
using Brutal.Logging;
using Brutal.StbApi;
using Brutal.VulkanApi.Abstractions;
using KSA;
using RenderCore;

namespace KsaShared;

/// <summary>A picture file on the GPU for ImGui to draw, as the game puts one there. Main thread only.</summary>
internal sealed class ImageTexture
{
    private static readonly Dictionary<string, ImageTexture?> Known = new(StringComparer.Ordinal);
    private readonly SimpleVkTexture texture;

    public ImTextureRef Handle { get; }
    public float Width { get; }
    public float Height { get; }
    public float Aspect => Width / Height;

    private ImageTexture(string path)
    {
        var renderer = Program.GetRenderer();
        using var asset = new TextureAsset(path, new Brutal.TextureApi.Stb.Loader.LoadSettings { ForceChannels = 4, ForceDataType = Stb.DataType._8Bit });
        using var staging = renderer.Allocator.CreateStagingPool(renderer.Graphics, 1);
        texture = new SimpleVkTexture(renderer.Allocator, staging, asset);
        Handle = ImGuiBackend.Vulkan.AddTexture(Program.LinearClampedSampler, texture.VkImageView);
        (Width, Height) = (asset.Width, asset.Height);
    }

    /// <summary>The picture, loaded the first time it is asked for and kept until the game closes; null when it is not there.</summary>
    public static ImageTexture? Of(string path)
    {
        if (!Known.TryGetValue(path, out var picture)) Known[path] = picture = Load(path);
        return picture;
    }

    /// <summary>The picture, for a caller that keeps it and may <see cref="Free"/> it.</summary>
    public static ImageTexture? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try { return new(path); }
        catch (Exception e)
        {
            DefaultCategory.Log.Warning($"[KSA Reprogrammed] picture {path} not loaded: {e.Message}");
            return null;
        }
    }

    /// <summary>Only once no frame in flight can still use it.</summary>
    public void Free()
    {
        ImGuiBackend.Vulkan.RemoveTexture(Handle);
        texture.Dispose();
    }
}
