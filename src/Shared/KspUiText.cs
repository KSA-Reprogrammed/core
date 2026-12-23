using Brutal.ImGuiApi;
using KSA;

namespace KsaShared;

/// <summary>
/// Text set at KSP1's sizes in its dialog face, for every screen drawn as KSP's, in either mod. KSP gives a text's size
/// as its em; the face (Noto Sans) is 1.362 em from ascender to descender, which is what a size means here.
/// </summary>
internal static partial class KspUi
{
    internal const float LineEm = 1.362f;


    /// <summary>Text at a size in KSP's terms, its line centred on a height. <paramref name="align"/> as <see cref="Paint.Text"/>.</summary>
    internal static void Mid(Paint p, float x, float y, float size, uint colour, string text, float align = 0)
    {
        if (text.Length > 0) p.Text(x, y - size * LineEm / 2, size * LineEm, colour, text, align);
    }

    /// <summary>Text broken between words into lines no wider than a room, in the face now set.</summary>
    internal static List<string> Wrap(string text, float size, float room)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && Measure(size, longer) > room)
            {
                lines.Add(line);
                line = word;
            }
            else line = longer;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    /// <summary>How wide text comes out at a size, in KSP pixels, as <see cref="Paint.Text"/> sets it.</summary>
    internal static float Measure(float size, string text)
    {
        ImGui.PushFont(ImGui.GetFont(), 16);
        float fontRatio = ImGui.GetFontSize() / 16;
        ImGui.PopFont();
        float unit = ImGuiHelper.InterfaceScale;
        ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), size * LineEm * unit / fontRatio);
        float width = ImGui.CalcTextSize(text).X;
        ImGui.PopFont();
        return width / unit;
    }
}
