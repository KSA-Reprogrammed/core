using static KsaShared.KspUi;

namespace Campaign.Ksa.UI.PartTips;

/// <summary>
/// The part tip as KSP1's, drawn with the pictures of the player's own install: 360 wide; the name in bold yellow,
/// the part's picture in a 128 box beside its figures, the manufacturer's band, the description, and the cost on its
/// plate. KSP scrolls the two texts and pins the tip with the right button; here they are cut at their boxes.
/// "ZTheme": the same from rnd/ui-ztheme, KSP's pictures with ZTheme over them.
/// </summary>
internal sealed class PartTipKsp(string name = "KSP", string ui = "ui") : IPartTip
{
    private readonly string Folder = Path.Combine(ModFolders.Content, "rnd", ui);
    private static readonly string[] Needed = ["rect_round_dark", "rect_round_down_dark_veryTransparent", "bg_top", "bg_bottom"];
    private static readonly uint White = Paint.Rgb(0xFFFFFF), Name14 = Paint.Rgb(0xFFD200), Basic = Paint.Rgb(0xBEFF00), Module = Paint.Rgb(0xA6D0CD);
    private static readonly uint Maker = Paint.Rgb(0xB6FCFF), Described = Paint.Rgb(0xBFC0C2);
    private bool? present;

    public string Name => name;
    public bool Ready => present ??= Needed.All(n => File.Exists(Path.Combine(Folder, n + ".png")));

    public void Draw(Paint p, PartFacts part, float x, float y, float width, float height)
    {
        var regular = Faces.KspNoto ?? Faces.Ksp;
        var bold = Faces.KspNotoBold ?? regular;
        bool priced = part.Price.Length > 0;
        // 4 above, the name 24, the picture and figures 128, 4, the maker 32, the description 128, the cost 4 + 24, 8 below.
        float w = 360, h = 4 + 24 + 128 + 4 + 32 + 128 + (priced ? 28 : 0) + 8;
        var (x0, y0) = PartTip.Beside(x, y, w, h, width, height);
        Nine(p, "rect_round_dark", x0, y0, w, h, 5, Paint.Rgb(0xA8B7C7, 0.772f));
        float cx = x0 + 12, cw = 342, at = y0 + 4;

        Paint.Face = bold;
        Mid(p, cx + 1, at + 12, 14, Name14, part.Title);
        at += 24;

        Nine(p, "rect_round_down_dark_veryTransparent", cx, at, 128, 128, 5, White);
        if (part.Picture is { } picture) p.Image(picture, cx + 4, at + 4, 120, 120, White);
        Nine(p, "rect_round_down_dark_veryTransparent", cx + 130, at, cw - 130, 128, 5, White);
        p.Clip(cx + 130, at + 2, cw - 130, 124);
        float line = 12 * LineEm, ty = at + 6;
        var figures = new List<(string Name, string Value, uint Colour)>();
        // KSA draws its sub-lines' tree ("├─ Thrust") in box characters Noto Sans lacks; KSP's tip has none.
        figures.AddRange(part.Figures.Select(f => (f.Name.TrimStart('├', '└', '─', ' ') + ":", f.Value, Basic)));
        if (part.Sizes.Count > 0) figures.Add(("Size:", string.Join(", ", part.Sizes), Basic));
        if (figures.Count > 0 && part.Stats.Count > 0) figures.Add(("", "", Basic));
        figures.AddRange(part.Stats.Select(s => (s.Name + ":", s.Value, Module)));
        foreach (var (name, value, colour) in figures)
        {
            // The name of a figure in bold, as KSP writes it.
            Paint.Face = bold;
            float named = name.Length > 0 ? p.Text(cx + 136, ty, line, colour, name) + Measure(12, " ") : 0;
            Paint.Face = regular;
            if (value.Length > 0) p.Text(cx + 136 + named, ty, line, colour, value);
            ty += line;
        }
        p.Unclip();
        at += 128 + 4;

        Nine(p, "bg_top", cx, at, cw, 32, 8, Paint.Rgb(0xFFFFFF, 0.734f), bottom: 0);
        p.Text(cx + 5.15f, at + 0.25f, line, Maker, "Manufacturer:");
        p.Text(cx + 5.15f, at + 13, line, Maker, part.Source);
        at += 32;

        Nine(p, "rect_round_down_dark_veryTransparent", cx, at, cw, 128, 5, White);
        p.Clip(cx, at + 2, cw, 124);
        ty = at + 6;
        foreach (string text in Wrap(part.Description, 12, 321.2f))
        {
            p.Text(cx + 6, ty, line, Described, text);
            ty += line;
        }
        p.Unclip();
        at += 128;

        if (!priced) return;
        Nine(p, "bg_bottom", cx, at, 244.24f, 28, 8, Paint.Rgb(0xFFFFFF, 0.803f), top: 0);
        Paint.Face = bold;
        float label = p.Text(cx + 6, at + 8, 14 * LineEm, Name14, "Cost:") + Measure(14, " ");
        Paint.Face = regular;
        p.Text(cx + 6 + label, at + 8, 14 * LineEm, Name14, part.Price);
    }

    private void Nine(Paint p, string name, float x, float y, float w, float h, float border, uint tint, float? top = null, float? bottom = null)
    {
        if (ImageTexture.Of(Path.Combine(Folder, name + ".png")) is { } picture) p.Nine(picture.Handle, x, y, w, h, picture.Width, picture.Height, border, top ?? border, border, bottom ?? border, tint);
    }
}
