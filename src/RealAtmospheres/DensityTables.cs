using System.Globalization;
using System.Text;

namespace RealAtmospheres;

/// <summary>One body's gas density against altitude: ln(density / density at the sky's bottom) every StepM.</summary>
internal sealed record DensityTable(string Id, string Source, double RadiusM, double? ScaleHeightM, double StepM, float[] LnDensity);

/// <summary>
/// The data-driven form of upstream's measured density tables. Upstream compiled ten Sol bodies' tables into the
/// mod, keyed in the shader by (radius, scale height). Here any mod ships its own bodies' tables as files:
///   &lt;its mod folder&gt;/RealAtmospheres/*.density.toml    (and this mod's own density/*.density.toml)
/// each holding [[body]] entries (id, radius_m, rayleigh_scale_height_m, step_m, ln_density = [..]), and the GLSL
/// is built from them at start-up. tools/make_density_tables.py writes them from a system's own physical
/// atmospheres (the &lt;Physical&gt; profiles, through the game's model).
/// </summary>
internal static class DensityTables
{
    /// <summary>A body counts as the table's while its sky's bottom is within this of the table's radius.</summary>
    private const double RadiusToleranceM = 1000.0;

    public static List<DensityTable> Load()
    {
        var files = new List<string>();
        string own = Path.Combine(ModFolders.Content, "density");
        if (Directory.Exists(own)) files.AddRange(Directory.GetFiles(own, "*.density.toml"));
        foreach (string dir in Directory.GetDirectories(Path.GetDirectoryName(ModFolders.Shipped)!))
        {
            string shipped = Path.Combine(dir, "RealAtmospheres");
            if (Directory.Exists(shipped))
                files.AddRange(Directory.GetFiles(shipped, "*.density.toml"));
        }

        var tables = new List<DensityTable>();
        foreach (string file in files)
        {
            try
            {
                foreach (DensityTable t in Parse(File.ReadAllText(file), Path.GetFileName(file)))
                {
                    DensityTable? clash = tables.FirstOrDefault(o => Math.Abs(o.RadiusM - t.RadiusM) < RadiusToleranceM
                        && Nullable.Equals(o.ScaleHeightM, t.ScaleHeightM));
                    if (clash != null)
                        ShadowBuilder.Log($"WARN: density table {t.Id} ({t.Source}) has the key of {clash.Id} ({clash.Source}); the first stands");
                    else
                        tables.Add(t);
                }
            }
            catch (Exception e)
            {
                ShadowBuilder.Log($"WARN: density file {file} skipped: {e.Message}");
            }
        }
        return tables;
    }

    /// <summary>The [[body]] entries of one file. An entry missing a value, or with fewer than two points, is skipped.</summary>
    public static IEnumerable<DensityTable> Parse(string text, string source)
    {
        var result = new List<DensityTable>();
        var inv = CultureInfo.InvariantCulture;
        foreach (string section in text.Replace("\r\n", "\n").Split("[[body]]").Skip(1))
        {
            var values = new Dictionary<string, string>();
            string[] lines = section.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripComment(lines[i]).Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
                if (value.StartsWith('['))
                {
                    var array = new StringBuilder(value);
                    while (!array.ToString().Contains(']') && ++i < lines.Length)
                        array.Append(' ').Append(StripComment(lines[i]));
                    value = array.ToString();
                }
                values[key] = value.Trim('"');
            }
            string id = values.GetValueOrDefault("id", "?");
            if (!values.TryGetValue("radius_m", out string? r) || !double.TryParse(r, NumberStyles.Float, inv, out double radius)
                || !values.TryGetValue("step_m", out string? st) || !double.TryParse(st, NumberStyles.Float, inv, out double step) || !(step > 0)
                || !values.TryGetValue("ln_density", out string? ln))
            {
                ShadowBuilder.Log($"WARN: density table {id} ({source}): radius_m, step_m or ln_density missing, skipped");
                continue;
            }
            double? scale = values.TryGetValue("rayleigh_scale_height_m", out string? sh)
                && double.TryParse(sh, NumberStyles.Float, inv, out double s) ? s : null;
            float[] points = ln.Trim('[', ']', ' ').Split(new[] { ',', ' ', '[', ']' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(v => float.Parse(v, NumberStyles.Float, inv)).ToArray();
            if (points.Length < 2 || points.Any(p => !float.IsFinite(p)))
            {
                ShadowBuilder.Log($"WARN: density table {id} ({source}): fewer than two points, skipped");
                continue;
            }
            result.Add(new DensityTable(id, source, radius, scale, step, points));
        }
        return result;
    }

    private static string StripComment(string line)
    {
        int hash = line.IndexOf('#');
        return hash < 0 ? line : line[..hash];
    }

    /// <summary>
    /// The shift (ln) that gives a table the visual exponential's column: the body's sky then holds as much gas as
    /// its artist set, laid out with height as its physical air is. 0 without a scale height to take the column from.
    /// </summary>
    public static double ColumnShift(DensityTable t)
    {
        if (t.ScaleHeightM is not double h || !(h > 0)) return 0.0;
        double column = 0.0;
        for (int i = 0; i + 1 < t.LnDensity.Length; i++)
            column += 0.5 * (Math.Exp(t.LnDensity[i]) + Math.Exp(t.LnDensity[i + 1])) * t.StepM;
        // past the last point its slope continues: the tail of an exponential
        float last = t.LnDensity[^1], slope = (t.LnDensity[^1] - t.LnDensity[^2]) / (float)t.StepM;
        if (slope < 0) column += Math.Exp(last) / -slope;
        return column > 0 ? Math.Log(h / column) : 0.0;
    }

    /// <summary>
    /// GLSL for AtmosphereData.glsl: RaDensityFalloff(seaLevelAltitude, rayleighScaleHeight, mieScaleHeight,
    /// bottomRadius), the stock exp(-altitude / scale height) pair with the Rayleigh half from a table where one
    /// matches the body. Mie (aerosol) keeps its exponential: the physical profile is the gas's.
    /// </summary>
    public static string Glsl(IReadOnlyList<DensityTable> tables, bool keepColumn)
    {
        var inv = CultureInfo.InvariantCulture;
        string F(double v) => v.ToString("0.0###", inv);
        var sb = new StringBuilder();
        sb.AppendLine("// ---- RealAtmospheres: gas density from tables (DensityTables.cs) ----");
        sb.AppendLine("// ln(density / density at the sky's bottom) on even steps, per body; the stock exponential where none matches.");
        int total = tables.Sum(t => t.LnDensity.Length), n = tables.Count;
        sb.Append($"const float raGasLn[{total}] = float[{total}](");
        sb.AppendJoin(", ", tables.SelectMany(t => t.LnDensity).Select(v => v.ToString("0.0###", inv)));
        sb.AppendLine(");");
        var offsets = new List<int>();
        int o = 0;
        foreach (var t in tables) { offsets.Add(o); o += t.LnDensity.Length; }
        sb.AppendLine($"const int raGasOffset[{n}] = int[{n}]({string.Join(", ", offsets)});");
        sb.AppendLine($"const int raGasCount[{n}] = int[{n}]({string.Join(", ", tables.Select(t => t.LnDensity.Length))});");
        sb.AppendLine($"const float raGasStep[{n}] = float[{n}]({string.Join(", ", tables.Select(t => F(t.StepM)))});");
        sb.AppendLine($"const float raGasShift[{n}] = float[{n}]({string.Join(", ", tables.Select(t => F(keepColumn ? ColumnShift(t) : 0.0)))});");
        sb.AppendLine();
        sb.AppendLine("int RaGasTable(float bottomRadius, float rayleighScaleHeight)");
        sb.AppendLine("{");
        for (int i = 0; i < n; i++)
        {
            var t = tables[i];
            string guard = t.ScaleHeightM is double h ? $" && abs(rayleighScaleHeight - {F(h)}) < 1.0" : "";
            sb.AppendLine($"    if (abs(bottomRadius - {F(t.RadiusM)}) < {F(RadiusToleranceM)}{guard}) return {i};   // {t.Id}");
        }
        sb.AppendLine("    return -1;");
        sb.AppendLine("}");
        sb.AppendLine("""

            // Linear in ln between points; past the last one its slope carries on.
            float RaGasDensity(int table, float seaLevelAltitude)
            {
                float x = max(seaLevelAltitude, 0.0) / raGasStep[table];
                int i = min(int(x), raGasCount[table] - 2);
                int o = raGasOffset[table] + i;
                return exp(max(mix(raGasLn[o], raGasLn[o + 1], x - float(i)), -60.0) + raGasShift[table]);
            }

            vec2 RaDensityFalloff(float seaLevelAltitude, float rayleighScaleHeight, float mieScaleHeight, float bottomRadius)
            {
                int table = RaGasTable(bottomRadius, rayleighScaleHeight);
                float rayleigh = table >= 0 ? RaGasDensity(table, seaLevelAltitude) : exp(-seaLevelAltitude / rayleighScaleHeight);
                return vec2(rayleigh, exp(-seaLevelAltitude / mieScaleHeight));
            }
            // ---- end gas density ----
            """);
        return sb.ToString();
    }
}
