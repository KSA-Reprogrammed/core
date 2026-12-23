using System.Globalization;
using Brutal.ImGuiApi;
using Core;
using KSA;

namespace Vab.Ksa;

/// <summary>
/// The card shown over a part in the list: the game's own lines (mass, volume, power, thrust), then what the
/// game does not say: size, cost, the tech that unlocks it, what it does for science, its description and where
/// it comes from.
/// </summary>
internal static class PartCard
{
    internal static void Draw(VehicleEditor editor, PartTemplate template, bool favourite)
    {
        var info = Catalog.Of(template);
        Span<char> buffer = stackalloc char[1024];
        var written = new SpanBuilder(buffer);
        editor.Archetypes.AppendTooltip(template, ref written);
        ReadOnlySpan<char> text = written.Written;
        int end = text.IndexOf('\n');
        ReadOnlySpan<char> title = end >= 0 ? text[..end] : text;
        ReadOnlySpan<char> body = end >= 0 ? text[(end + 1)..] : [];

        var more = new List<(string Name, string Value)>();
        if (info.Sizes.Count > 0) more.Add(("Size", string.Join(", ", info.Sizes)));
        if (info.Cost > 0) more.Add(("Cost", info.Cost.ToString("#,0", CultureInfo.InvariantCulture)));
        if (info.Tech.Length > 0) more.Add(("Tech", info.Tech));
        foreach (string[] stat in info.Stats)
            if (stat.Length == 2) more.Add((stat[0], stat[1]));
        if (template.HasVariants) more.Add(("Variant", $"{template.VariantIndex + 1}/{template.Variants.Count}"));

        // Wide enough for the longest line; a description gets room to read in.
        float width = info.Description.Length > 0 ? 300 * ImGuiHelper.InterfaceScale : 0;
        for (var rest = body; Next(ref rest, out var line);)
            if (Split(line, out var key, out var value)) width = MathF.Max(width, ConsoleWidgets.ReadoutWidth(key, value));
        foreach (var (name, value) in more) width = MathF.Max(width, ConsoleWidgets.ReadoutWidth(name, value));

        if (!ConsoleWidgets.BeginTooltipCard(title, width)) return;
        for (var rest = body; Next(ref rest, out var line);)
        {
            if (Split(line, out var key, out var value)) ConsoleWidgets.Readout(key, value);
            else ImGui.Text(line);
        }
        foreach (var (name, value) in more) ConsoleWidgets.Readout(name, value);

        ImGui.PushStyleColor(ImGuiCol.Text, in ConsoleStyle.TextMuted);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        if (info.Description.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(info.Description);
        }
        ImGui.Separator();
        string source = info.Manufacturer.Length > 0 && info.Manufacturer != info.Mod ? $"{info.Manufacturer} ({info.Mod})" : info.Mod;
        ImGui.TextWrapped(source);
        ImGui.TextWrapped(favourite ? "Favourite. Right-click to remove." : "Right-click: favourite.");
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
        ConsoleWidgets.EndTooltipCard();
    }

    private static bool Next(ref ReadOnlySpan<char> rest, out ReadOnlySpan<char> line)
    {
        line = default;
        while (!rest.IsEmpty && line.IsEmpty)
        {
            int end = rest.IndexOf('\n');
            line = end >= 0 ? rest[..end] : rest;
            rest = end >= 0 ? rest[(end + 1)..] : [];
        }
        return !line.IsEmpty;
    }

    /// <summary>A line of the game's own card is "Name: value" where it has a colon.</summary>
    private static bool Split(ReadOnlySpan<char> line, out ReadOnlySpan<char> key, out ReadOnlySpan<char> value)
    {
        int colon = line.IndexOf(':');
        key = colon < 0 ? default : line[..colon];
        value = colon < 0 ? default : line[(colon + 1)..].TrimStart(' ');
        return colon >= 0;
    }
}
