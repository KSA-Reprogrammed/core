namespace Campaign.Ksa.UI.PartTips;

/// <summary>
/// The part tip in the research chart's own look: a dark card, the part's picture beside its name and main figures,
/// the further figures as rows, its description, and where it comes from.
/// </summary>
internal sealed class PartTipOurs : IPartTip
{
    private const float Width = 320, Pad = 14, Thumb = 88, Row = 17;
    private static readonly uint Cream = Paint.Rgb(0xF2EBDD), Grey = Paint.Rgb(0x9AA3B8), Dim = Paint.Rgb(0x56608A), Line = Paint.Rgb(0x2B3558), Gold = Paint.Rgb(0xFFD23F);

    public string Name => "Ours";
    public bool Ready => true;

    public void Draw(Paint p, PartFacts part, float x, float y, float width, float height)
    {
        Paint.Face = null;
        var title = Lines(part.Title.ToUpperInvariant(), 20);
        var description = Lines(part.Description, 44).Take(7).ToList();
        var main = part.Figures.Select(f => (Name: f.Name.ToUpperInvariant(), f.Value)).ToList();
        if (part.Price.Length > 0) main.Add(("COST", part.Price));
        if (part.Sizes.Count > 0) main.Add(("SIZE", string.Join(", ", part.Sizes)));
        float head = MathF.Max(Thumb, title.Count * 20 + 6 + main.Count * Row);
        float h = Pad + head + (part.Stats.Count > 0 ? 12 + part.Stats.Count * Row : 0) + (description.Count > 0 ? 12 + description.Count * 15 : 0) + 12 + 14 + Pad;
        var (x0, y0) = PartTip.Beside(x, y, Width, h, width, height);

        p.Shadow(x0, y0, Width, h, 8, 14, 0.5f);
        p.Slab(x0, y0, Width, h, Paint.Rgb(0x1A2238), Paint.Rgb(0x070B18), 8);
        p.Frame(x0, y0, Width, h, Line, 8, 1.2f);

        // The picture, and beside it the name over the figures every part has.
        p.Slab(x0 + Pad, y0 + Pad, Thumb, Thumb, Paint.Rgb(0x070B18), Paint.Rgb(0x1A2238), 6);
        if (part.Picture is { } picture) p.Image(picture, x0 + Pad + 2, y0 + Pad + 2, Thumb - 4, Thumb - 4, Paint.Rgb(0xFFFFFF));
        p.Frame(x0 + Pad, y0 + Pad, Thumb, Thumb, Line, 6, 1);
        float tx = x0 + Pad + Thumb + 12, right = x0 + Width - Pad, at = y0 + Pad;
        foreach (string line in title)
        {
            p.Text(tx, at, 15, Cream, line);
            at += 20;
        }
        at += 6;
        foreach (var (name, value) in main) at = Readout(p, tx, right, at, name, value, Gold);

        at = y0 + Pad + head;
        if (part.Stats.Count > 0)
        {
            p.Line(x0 + Pad, at + 6, right, at + 6, Line, 1.2f);
            at += 12;
            foreach (var (name, value) in part.Stats) at = Readout(p, x0 + Pad, right, at, name.ToUpperInvariant(), value, Cream);
        }
        if (description.Count > 0)
        {
            p.Line(x0 + Pad, at + 6, right, at + 6, Line, 1.2f);
            at += 12;
            foreach (string line in description)
            {
                p.Text(x0 + Pad, at, 11.5f, Grey, line);
                at += 15;
            }
        }
        p.Line(x0 + Pad, at + 6, right, at + 6, Line, 1.2f);
        p.Text(x0 + Pad, at + 12, 10.5f, Dim, part.Source.ToUpperInvariant());
    }

    /// <summary>A figure: its name on the left, its value against the right edge.</summary>
    private static float Readout(Paint p, float left, float right, float y, string name, string value, uint colour)
    {
        p.Text(left, y, 11, Grey, name);
        p.Text(right, y, 12, colour, value, 1);
        return y + Row;
    }

    /// <summary>Text broken between words into lines of so many letters at most (the game's face is of one width).</summary>
    private static List<string> Lines(string text, int letters)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > letters)
            {
                lines.Add(line);
                line = word;
            }
            else line = line.Length == 0 ? word : line + " " + word;
            // A word longer than a line is cut where the line ends.
            for (; line.Length > letters; line = line[letters..]) lines.Add(line[..letters]);
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }
}
