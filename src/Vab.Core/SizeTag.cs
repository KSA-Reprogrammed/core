using System.Globalization;

namespace Vab.Core;

/// <summary>
/// The tag a part's size shows on its thumbnail: a short label and a colour that says the size at a glance.
/// Colours run with the diameter, from red for the smallest through yellow and green to blue and purple for the
/// largest, the way VABOrganizer colours KSP's sizes; a shape ("Mk2") takes the colour of the round size it fits.
/// </summary>
public static class SizeTag
{
    // Diameter in metres -> hue in degrees. Between two of these the hue follows the diameter (by its logarithm).
    private static readonly (double Metres, double Hue)[] Hues =
        [(0.25, 345), (0.5, 360), (1, 415), (1.5, 443), (2, 471), (3, 554), (4, 582), (6, 630)];

    private static readonly Dictionary<string, double> Shapes = new(StringComparer.OrdinalIgnoreCase) { ["Mk1"] = 1, ["Mk2"] = 2, ["Mk3"] = 3 };

    /// <summary>"1.25 m" -> "1.25", "Mk2" -> "MK2", "Surface" -> "SRF".</summary>
    public static string Label(string size) =>
        Metres(size) is not null ? size.Split(' ')[0] : size.Equals("Surface", StringComparison.OrdinalIgnoreCase) ? "SRF" : size.ToUpperInvariant();

    /// <summary>The tag's colour. A size that is neither a diameter nor a known shape is grey.</summary>
    public static (byte R, byte G, byte B) Colour(string size)
    {
        double? metres = Metres(size) ?? (Shapes.TryGetValue(size, out double fits) ? fits : null);
        if (metres is not { } m || m <= 0) return (150, 150, 150);
        double at = Math.Log2(Math.Clamp(m, Hues[0].Metres, Hues[^1].Metres));
        int next = Math.Max(1, Array.FindIndex(Hues, h => Math.Log2(h.Metres) >= at));
        var (low, high) = (Hues[next - 1], Hues[next]);
        double share = (at - Math.Log2(low.Metres)) / (Math.Log2(high.Metres) - Math.Log2(low.Metres));
        return Rgb((low.Hue + (high.Hue - low.Hue) * share) % 360, 0.7, 0.78);
    }

    private static double? Metres(string size) =>
        double.TryParse(size.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double metres) ? metres : null;

    private static (byte, byte, byte) Rgb(double hue, double saturation, double value)
    {
        double Channel(double n)
        {
            double k = (n + hue / 60) % 6;
            return value - value * saturation * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
        }
        return ((byte)Math.Round(Channel(5) * 255), (byte)Math.Round(Channel(3) * 255), (byte)Math.Round(Channel(1) * 255));
    }
}
