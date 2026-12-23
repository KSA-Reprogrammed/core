namespace KsaShared;

/// <summary>What a picture tube does to its picture: all of it; only what holds still (the bulge, the lines, the glow); nothing.</summary>
internal enum ScreenEffects { Full, Still, Flat }

/// <summary>The colours a screen is lit in: its main ink, what it marks with, what it warns in.</summary>
internal enum ScreenColour { Amber, Green, White, Ice }

/// <summary>The typeface the panel is set in: the game's, a typewriter's, a narrow stamp's.</summary>
internal enum PanelFace { Game, Mono, Narrow }

/// <summary>The pointer while it is on the panel: the system's own, or one of the panel's, drawn in the screen's ink.</summary>
internal enum PointerShape { System, Spot, Reticle, Cross, Brackets, Arrow, Dot }

/// <summary>How often the panel reads the vessel again: every frame, ten times a second, twice a second.</summary>
internal enum PanelRefresh { Live, Fast, Slow }

/// <summary>How much case there is around the screen: a thin rim, or the thick moulded one. Kept by name, so the order is free.</summary>
internal enum PanelBorder { Slim, Full }

/// <summary>How the player set the vessel panel up, whether they left it folded, and whether its welcome has run; kept in settings.json.</summary>
internal sealed record PanelOptions(float Zoom = 1.15f, ScreenEffects Effects = ScreenEffects.Full, ScreenColour Colour = ScreenColour.Amber,
    PanelFace Face = PanelFace.Game, PointerShape Pointer = PointerShape.Spot, PanelRefresh Refresh = PanelRefresh.Fast, PanelBorder Border = PanelBorder.Slim,
    bool Folded = false, bool Welcomed = false)
{
    internal const float SmallestZoom = 0.7f, LargestZoom = 2.4f;

    /// <summary>One line of the setup page: its name, its stops, the one chosen, and the options with another chosen.</summary>
    internal sealed record Choice(string Label, string[] Stops, string Note, Func<PanelOptions, int> At, Func<PanelOptions, int, PanelOptions> With);

    internal static readonly Choice[] Choices =
    [
        new("SCREEN", ["FULL", "STILL", "FLAT"], "STILL: NO FLICKER, HUM OR TEARING.  FLAT: NO CURVE, LINES OR GLOW EITHER.",
            o => (int)o.Effects, (o, i) => o with { Effects = (ScreenEffects)i }),
        new("COLOUR", ["AMBER", "GREEN", "WHITE", "ICE"], "THE SCREEN'S INK, ITS MARKS AND ITS WARNINGS.",
            o => (int)o.Colour, (o, i) => o with { Colour = (ScreenColour)i }),
        new("TYPE", ["GAME", "MONO", "NARROW"], "THE TYPEFACE THE PANEL IS SET IN.",
            o => (int)o.Face, (o, i) => o with { Face = (PanelFace)i }),
        new("CURSOR", ["SYSTEM", "SPOT", "RETICLE", "CROSS", "BRACKETS", "ARROW", "DOT"], "THE CURSOR WHILE IT IS ON THE PANEL. IT CLOSES ON WHAT ANSWERS A CLICK.",
            o => (int)o.Pointer, (o, i) => o with { Pointer = (PointerShape)i }),
        new("BORDER", ["THIN", "THICK"], "HOW MUCH CASE THERE IS AROUND THE SCREEN.",
            o => (int)o.Border, (o, i) => o with { Border = (PanelBorder)i }),
        new("REFRESH", ["LIVE", "FAST", "SLOW"], "HOW OFTEN THE PANEL READS THE VESSEL: EVERY FRAME, TEN TIMES A SECOND, TWICE A SECOND.",
            o => (int)o.Refresh, (o, i) => o with { Refresh = (PanelRefresh)i }),
    ];

    /// <summary>The setup line of that name.</summary>
    internal static Choice Of(string label) => Array.Find(Choices, c => c.Label == label)!;
}
