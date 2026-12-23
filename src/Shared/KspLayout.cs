using System.Text.Json;
using System.Text.RegularExpressions;
using Brutal.ImGuiApi;

namespace KsaShared;

/// <summary>
/// One of KSP1's screens as KSP itself lays it out: measured in the running game and written by
/// the screen's port tool as layout.json, a node a piece in the order drawn: its rect from the screen's top left in
/// KSP's pixels, its picture (whole or in nine pieces, tinted), its words (size, colour, where they sit in the rect).
/// A look draws the pieces that never change with <see cref="Draw"/>, and finds by name those it fills itself.
/// </summary>
internal sealed class KspLayout
{
    internal sealed class Node
    {
        internal string Path = "", Name = "", Align = "";
        internal float X, Y, W, H, Scale = 1, Size;
        internal string? Picture, Text;
        internal bool Sliced, Bold, Wrap, Clip;
        internal uint Tint = 0xFFFFFFFF, Ink = 0xFFFFFFFF;
        /// <summary>The index after the last node under this one.</summary>
        internal int End;
        internal float[]? Basis, Anchor;
        internal Dictionary<string,string>? States;
        internal string? State(string key) => States?.GetValueOrDefault(key);
        /// <summary>A button's or toggle's colour tints (ColorTint): Normal, Highlighted, Pressed, Disabled.</summary>
        internal Dictionary<string,uint>? Tints;
        /// <summary>A list filled at run time (a vertical group): spacing, top, left and right padding.</summary>
        internal float[]? Rows;
        /// <summary>The tip KSP shows over it, in KSP's words.</summary>
        internal string? Tip;
    }

    /// <summary>
    /// KSP's dialog face as the game sets it (measured there: a line of size 14 is 17.55 high, six lines 86.33): a
    /// size's worth from ascender to descender, and from a line to the next.
    /// </summary>
    internal const float Em = 1.2536f, Pitch = 0.9826f;

    internal Node[] Nodes = [];
    /// <summary>Lines and colours KSP writes into the screen, by the port tool's key (KSP's own words).</summary>
    internal Dictionary<string, string> Words = new(StringComparer.Ordinal);
    /// <summary>A picture's nine-piece borders in its pixels: left, top, right, bottom.</summary>
    private readonly Dictionary<string, float[]> borders = new(StringComparer.Ordinal);

    private static readonly Regex Colour = new("<color=#([0-9a-fA-F]{6})>"), Tag = new("<[^>]+>");

    internal static KspLayout? Load(string file)
    {
        if (!File.Exists(file)) return null;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
        var layout = new KspLayout();
        foreach (JsonProperty sprite in doc.RootElement.GetProperty("Sprites").EnumerateObject())
            layout.borders[sprite.Name] = [.. sprite.Value.EnumerateArray().Skip(2).Select(v => v.GetSingle())];
        var nodes = new List<Node>();
        foreach (JsonElement e in doc.RootElement.GetProperty("Nodes").EnumerateArray())
        {
            string path = e.GetProperty("Path").GetString()!;
            float[] r = [.. e.GetProperty("Rect").EnumerateArray().Select(v => v.GetSingle())];
            var node = new Node { Path = path, Name = path[(path.LastIndexOf('/') + 1)..], X = r[0], Y = r[1], W = r[2], H = r[3] };
            if (e.TryGetProperty("Sprite", out var s)) (node.Picture, node.Sliced, node.Scale) = (s.GetString(), e.GetProperty("Sliced").GetBoolean(), e.GetProperty("Scale").GetSingle());
            if (e.TryGetProperty("Raw", out var raw)) node.Picture = raw.GetString();
            if (e.TryGetProperty("Tint", out var tint)) node.Tint = Rgba(tint);
            if (e.TryGetProperty("Text", out var text))
                (node.Text, node.Size, node.Ink, node.Align, node.Bold, node.Wrap) = (text.GetString(), e.GetProperty("Size").GetSingle(), Rgba(e.GetProperty("Ink")),
                    e.GetProperty("Align").GetString()!, e.GetProperty("Bold").GetBoolean(), e.GetProperty("Wrap").GetBoolean());
            node.Clip = e.TryGetProperty("Clip", out _);
            if (e.TryGetProperty("Anchor", out var anchor))
                (node.Basis, node.Anchor) = (r, [.. anchor.EnumerateArray().Select(k => k.GetSingle())]);
            if (e.TryGetProperty("States", out var states))
                node.States = states.Deserialize<Dictionary<string,string>>();
            if (e.TryGetProperty("Tints", out var tints))
                node.Tints = tints.EnumerateObject().ToDictionary(t => t.Name, t => Rgba(t.Value));
            if (e.TryGetProperty("Rows", out var rows))
                node.Rows = [.. rows.EnumerateArray().Select(v => v.GetSingle())];
            if (e.TryGetProperty("Tip", out var tip)) node.Tip = tip.GetString();
            nodes.Add(node);
        }
        layout.Nodes = [.. nodes];
        if (doc.RootElement.TryGetProperty("Words", out var words))
            layout.Words = words.Deserialize<Dictionary<string, string>>() ?? layout.Words;
        int[] depth = [.. nodes.Select(n => n.Path.Count(c => c == '/'))];
        for (int i = 0; i < nodes.Count; i++)
        {
            int end = i + 1;
            while (end < nodes.Count && depth[end] > depth[i]) end++;
            nodes[i].End = end;
        }
        return layout;
    }

    // A layout with anchors follows the screen when its size changes.
    internal void Resize(float width, float height)
    {
        foreach (var n in Nodes)
            if (n.Basis is { } r && n.Anchor is { } a)
                (n.X, n.Y, n.W, n.H) = (r[0] + a[0]*width, r[1] + a[1]*height, r[2] + a[2]*width, r[3] + a[3]*height);
    }

    private static uint Rgba(JsonElement c)
    {
        float[] v = [.. c.EnumerateArray().Select(x => x.GetSingle())];
        return ((uint)(v[3] * 255 + 0.5f) << 24) | ((uint)(v[2] * 255 + 0.5f) << 16) | ((uint)(v[1] * 255 + 0.5f) << 8) | (uint)(v[0] * 255 + 0.5f);
    }

    /// <summary>The first node named so, or whose path ends so, from an index on (under a node: from its index to its End).</summary>
    internal int Find(string path, int from = 0, int to = -1)
    {
        for (int i = from; i < (to < 0 ? Nodes.Length : to); i++)
            if (Nodes[i].Path == path || Nodes[i].Path.EndsWith("/" + path, StringComparison.Ordinal)) return i;
        throw new KeyNotFoundException("KSP layout: no " + path);
    }

    internal Node this[string path] => Nodes[Find(path)];

    /// <summary>A node under another, by its name.</summary>
    internal Node In(int parent, string name) => Nodes[Find(name, parent, Nodes[parent].End)];

    /// <summary>
    /// The nodes from one index to another, moved by an offset, each clipped as KSP's masks clip it.
    /// <paramref name="skip"/> leaves a node out with all under it; <paramref name="say"/> gives a node other words (null: its own).
    /// </summary>
    internal void Draw(Paint p, KspSprite sprite, float dx, float dy, int from, int to, Func<Node, bool>? skip = null, Func<Node, string?>? say = null)
    {
        var clips = new Stack<int>();
        for (int i = from; i < to; i++)
        {
            for (; clips.Count > 0 && clips.Peek() <= i; clips.Pop()) p.Unclip();
            Node node = Nodes[i];
            if (skip?.Invoke(node) == true)
            {
                i = node.End - 1;
                continue;
            }
            One(p, sprite, node, dx, dy, say?.Invoke(node));
            if (!node.Clip) continue;
            p.Clip(dx + node.X, dy + node.Y, node.W, node.H);
            clips.Push(node.End);
        }
        for (; clips.Count > 0; clips.Pop()) p.Unclip();
    }

    /// <summary>One node: its picture (or another in its place) and its words (or others).</summary>
    internal void One(Paint p, KspSprite sprite, Node node, float dx, float dy, string? text = null, string? picture = null)
    {
        if ((picture ?? node.Picture) is { } name) Picture(p, sprite, name, dx + node.X, dy + node.Y, node.W, node.H, node.Tint, node.Sliced, node.Scale);
        if ((text ?? node.Text) is { Length: > 0 } words) Say(p, sprite, node, dx + node.X, dy + node.Y, node.W, node.H, words);
    }

    /// <summary>A picture in a rect, in nine pieces by its own borders when it has some.</summary>
    internal void Picture(Paint p, KspSprite sprite, string name, float x, float y, float w, float h, uint tint = 0xFFFFFFFF, bool sliced = true, float scale = 1)
    {
        if (sprite(name) is not { } picture) return;
        if (sliced && borders.TryGetValue(name, out var b) && b.Any(v => v > 0))
            p.Nine(picture.Handle, x, y, w, h, picture.Width, picture.Height, b[0], b[1], b[2], b[3], tint, scale);
        else p.Image(picture.Handle, x, y, w, h, tint);
    }

    /// <summary>Text broken into lines no wider than a room, at a size of KSP's.</summary>
    internal static List<string> Wrap(string text, float size, float room) => KspUi.Wrap(text, size * Em / KspUi.LineEm, room);

    internal static float Measure(float size, string text) => KspUi.Measure(size * Em / KspUi.LineEm, text);

    /// <summary>Text at a size of KSP's, its line centred on a height.</summary>
    internal static void Mid(Paint p, float x, float y, float size, uint colour, string text, float align = 0) =>
        KspUi.Mid(p, x, y, size * Em / KspUi.LineEm, colour, text, align);

    /// <summary>
    /// Words in a node's rect as KSP sets them: across by Left, Center or Right, down by Top, Bottom or the
    /// middle; wrapped where the node wraps. Of its marks: a colour over the whole, and the funds sign before a cost.
    /// </summary>
    internal static void Say(Paint p, KspSprite sprite, Node node, float x, float y, float w, float h, string text)
    {
        uint colour = node.Ink;
        if (Colour.Match(text) is { Success: true } m) colour = 0xFF000000 | Convert.ToUInt32(m.Groups[1].Value[4..] + m.Groups[1].Value[2..4] + m.Groups[1].Value[..2], 16);
        bool funds = text.Contains("name=\"Funds\"", StringComparison.Ordinal);
        text = Tag.Replace(text, "");
        float line = node.Size * Em, pitch = node.Size * Pitch;
        var lines = new List<string>();
        foreach (string part in text.Split('\n'))
            if (node.Wrap && part.Length > 0) lines.AddRange(Wrap(part, node.Size, w));
            else lines.Add(part);
        float tall = line + (lines.Count - 1) * pitch;
        float across = node.Align.EndsWith("Right", StringComparison.Ordinal) ? 1 : node.Align.Contains("Center", StringComparison.Ordinal) ? 0.5f : 0;
        float top = node.Align.StartsWith("Top", StringComparison.Ordinal) ? y : node.Align.StartsWith("Bottom", StringComparison.Ordinal) ? y + h - tall : y + (h - tall) / 2;
        ImFontPtr? face = Paint.Face;
        if (node.Bold) Paint.Face = Faces.KspNotoBold ?? face;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Length == 0) continue;
            float wide = p.Text(x + w * across, top + i * pitch, line, colour, lines[i], across);
            // The sign is the words' first letter in KSP: here just before them.
            if (funds && i == 0 && sprite("Funds") is { } sign)
                p.Image(sign.Handle, x + w * across - wide * across - node.Size * 0.5f, top + i * pitch + line * 0.1f, node.Size * 0.56f, node.Size * 0.96f, colour);
        }
        Paint.Face = face;
    }
}
