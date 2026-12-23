using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using KSA;
using RenderCore;

namespace Campaign.Ksa.Observation;

/// <summary>
/// A picture made in memory (RGBA, 8 bits a channel) for ImGui to draw, refilled in place when what it shows changes.
/// <see cref="ImageTexture"/> without the file, kept for the session.
/// </summary>
internal sealed class MapTexture
{
    internal readonly int Width, Height;
    internal readonly ImTextureRef Handle;
    private readonly SimpleVkTexture texture;

    internal MapTexture(string name, int width, int height)
    {
        (Width, Height) = (width, height);
        var renderer = Program.GetRenderer();
        texture = new SimpleVkTexture(name, renderer.Allocator, width, height, 1, VkFormat.R8G8B8A8UNorm, 1);
        Upload(new byte[width * height * 4]);
        Handle = ImGuiBackend.Vulkan.AddTexture(Program.LinearClampedSampler, texture.VkImageView);
    }

    /// <summary>Replaces every pixel (rows top to bottom, RGBA). Waits for the copy, so it is safe to call between frames.</summary>
    internal void Upload(byte[] rgba)
    {
        if (rgba.Length != Width * Height * 4) throw new ArgumentException("A picture of another size.", nameof(rgba));
        var renderer = Program.GetRenderer();
        using var staging = renderer.Allocator.CreateStagingPool(renderer.Graphics, 1);
        var commands = staging.NextCommandBuffer();
        commands.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        texture.UploadData(staging, commands, rgba, [rgba.Length]);
        commands.End();
    }
}
