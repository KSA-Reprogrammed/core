using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KsaShared;

/// <summary>
/// A window of the mod's own over the game, without frame or ground: what is drawn in it goes through
/// <see cref="Paint"/>. It is there until disposed, and nothing is to be drawn in one that is not <see cref="Open"/>.
/// </summary>
internal readonly ref struct Sheet
{
    /// <summary>A window that stays where it is put.</summary>
    internal const ImGuiWindowFlags Fixed = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollWithMouse;

    internal readonly bool Open;
    internal readonly Paint Paint;

    /// <param name="at">Its corner on the screen, in pixels, as its size.</param>
    /// <param name="unit">Pixels to a unit of what is drawn in it.</param>
    internal Sheet(string id, float2 at, float2 size, float unit, ImGuiWindowFlags flags = Fixed)
    {
        ImGui.SetNextWindowPos(at, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, 0u);
        ImGui.PushStyleColor(ImGuiCol.Border, 0u);   // of the tooltips in it
        Open = ImGui.Begin(id, flags);
        Paint = new(ImGui.GetWindowDrawList(), ImGui.GetWindowPos(), unit, FontRatio());
    }

    public void Dispose()
    {
        ImGui.End();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    /// <summary>In front of the game's own windows when it comes up; <paramref name="shownAt"/> is when it was last there.</summary>
    internal static void ToFront(ref double shownAt)
    {
        double now = ImGui.GetTime();
        if (now - shownAt > 0.25) ImGui.SetNextWindowFocus();
        shownAt = now;
    }

    /// <summary>The game's font as it is drawn, to the size asked for (its settings scale it).</summary>
    internal static float FontRatio()
    {
        ImGui.PushFont(ImGui.GetFont(), 16);
        float ratio = ImGui.GetFontSize() / 16;
        ImGui.PopFont();
        return ratio;
    }
}
