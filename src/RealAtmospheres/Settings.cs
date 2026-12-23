using System.Globalization;

namespace RealAtmospheres;

/// <summary>
/// The switches, read once at start-up from skies.toml. Plain key = value lines, # for
/// comments; a missing file, key or unreadable value is the default. Upstream kept its one switch under the game's
/// documents folder and edited it from ModMenu; this fork has no page, the file is the interface.
/// </summary>
internal static class Settings
{
    public static bool NearbyBody = true;
    public static bool CloudTerminator = true;
    public static bool TerrainShadow = true;
    public static bool ThickDeckLight = false;   // off: artefacts on Eve and Jool, see UPSTREAM.md
    /// <summary>A cloud layer at least this thick (its lowest base to its highest top) counts as a deck.</summary>
    public static double DeckMinThicknessKm = 8.0;
    public static bool StarsHiddenBySky = true;
    /// <summary>Sky radiance (luminance, in the game's units: the star's light is 9) below which stars show fully.</summary>
    public static double StarsFullBelow = 2e-5;
    /// <summary>Sky radiance above which the stars are gone.</summary>
    public static double StarsGoneAbove = 2e-3;
    public static bool StarsDimmedByGlare = true;
    /// <summary>Share of the view lit (weighted by how squarely the Sun strikes it) at which the stars begin to fade.</summary>
    public static double GlareLitFrom = 0.003;
    /// <summary>Share of the view lit at which they are gone.</summary>
    public static double GlareLitFull = 0.3;
    public static bool RingLight = true;
    /// <summary>The rings shade themselves as if the Sun stood at least this many degrees over their plane.</summary>
    public static double RingMinSunDeg = 20.0;
    public static bool DensityTables = true;
    /// <summary>A table's shape with the visual exponential's column (true), or its sea-level density (false).</summary>
    public static bool DensityKeepColumn = true;
    /// <summary>Testing only: a top-level shader (path under Shaders, e.g. Star.frag) broken on purpose in the shadow,
    /// to see the fallback to the game's own shader work. Not in the shipped skies.toml.</summary>
    public static string DebugBreakShader = "";
    /// <summary>Testing only: the background shows the decade of the sky's luminance in false colour (Payloads.StarVeil).</summary>
    public static bool DebugSkyLuminance;

    public static void Load()
    {
        // The player's copy, where they made one, over the one that ships.
        string own = ModFolders.Setting("skies.toml"), path = File.Exists(own) ? own : Path.Combine(ModFolders.Content, "skies.toml");
        try
        {
            foreach (string raw in File.ReadAllLines(path))
            {
                if (Parse(raw) is not (string key, string value)) continue;
                switch (key)
                {
                    case "nearby_body": Bool(ref NearbyBody, key, value); break;
                    case "cloud_terminator": Bool(ref CloudTerminator, key, value); break;
                    case "terrain_shadow": Bool(ref TerrainShadow, key, value); break;
                    case "thick_deck_light": Bool(ref ThickDeckLight, key, value); break;
                    case "deck_min_thickness_km": Number(ref DeckMinThicknessKm, key, value); break;
                    case "stars_hidden_by_sky": Bool(ref StarsHiddenBySky, key, value); break;
                    case "stars_full_below": Number(ref StarsFullBelow, key, value); break;
                    case "stars_gone_above": Number(ref StarsGoneAbove, key, value); break;
                    case "stars_dimmed_by_glare": Bool(ref StarsDimmedByGlare, key, value); break;
                    case "stars_glare_lit_from": Number(ref GlareLitFrom, key, value); break;
                    case "stars_glare_lit_full": Number(ref GlareLitFull, key, value); break;
                    case "ring_light":Bool(ref RingLight, key, value); break;
                    case "ring_min_sun_deg": Number(ref RingMinSunDeg, key, value); break;
                    case "density_tables": Bool(ref DensityTables, key, value); break;
                    case "density_keep_column": Bool(ref DensityKeepColumn, key, value); break;
                    case "debug_break_shader": DebugBreakShader = value; break;
                    case "debug_sky_luminance": Bool(ref DebugSkyLuminance, key, value); break;
                    default: ShadowBuilder.Log($"WARN: skies.toml: unknown key '{key}', ignored"); break;
                }
            }
        }
        catch (Exception e)
        {
            ShadowBuilder.Log("WARN: skies.toml could not be read, the defaults stand: " + e.Message);
        }
        if (!(StarsFullBelow > 0 && StarsGoneAbove > StarsFullBelow))
        {
            ShadowBuilder.Log("WARN: skies.toml: stars_full_below must be > 0 and below stars_gone_above; their defaults stand");
            StarsFullBelow = 2e-5;
            StarsGoneAbove = 2e-3;
        }
    }

    /// <summary>A line's key and value, or null for a comment, a blank or anything else.</summary>
    internal static (string Key, string Value)? Parse(string line)
    {
        string s = line.Trim();
        if (s.Length == 0 || s[0] == '#') return null;
        int eq = s.IndexOf('=');
        if (eq <= 0) return null;
        string value = s[(eq + 1)..];
        int hash = value.IndexOf('#');
        if (hash >= 0) value = value[..hash];
        return (s[..eq].Trim(), value.Trim().Trim('"'));
    }

    private static void Bool(ref bool field, string key, string value)
    {
        if (bool.TryParse(value, out bool b)) field = b;
        else ShadowBuilder.Log($"WARN: skies.toml: {key} = '{value}' is not true or false, default kept");
    }

    private static void Number(ref double field, string key, string value)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d)) field = d;
        else ShadowBuilder.Log($"WARN: skies.toml: {key} = '{value}' is not a number, default kept");
    }
}
