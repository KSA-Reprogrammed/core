using System.IO.Compression;

namespace Campaign.Core.Observation;

/// <summary>
/// What can be known of a body's surface, as SCANsat's sensor types (same bits, so part configs carry over as they
/// are). Telescopes write <see cref="VisualLo"/> only; the rest come from scanners.
/// </summary>
[Flags]
public enum DataKind : ushort
{
    None = 0,
    AltimetryLo = 1, AltimetryHi = 2, VisualLo = 4, Biome = 8, Anomaly = 16, AnomalyDetail = 32, VisualHi = 64,
    ResourceLo = 128, ResourceHi = 256,
    All = 511
}

/// <summary>A round patch of a body's surface: its centre (degrees) and its angular radius (degrees, up to 180).</summary>
public readonly record struct Cap(double LatDeg, double LonDeg, double RadiusDeg);

/// <summary>
/// What the agency knows of each body's surface: a grid of 360 by 180 cells of one degree (SCANsat's), each holding
/// the <see cref="DataKind"/>s known there. Knowledge only ever grows.
/// <para>
/// The one mutable thing a <see cref="CampaignState"/> holds: the main thread writes it, anyone may read it. Since it
/// only grows, a reader on another thread sees at worst a cell learnt a moment early, never one lost.
/// </para>
/// </summary>
public sealed class Knowledge
{
    public const int Width = 360, Height = 180, Kinds = 9;
    private const int Cells = Width * Height;

    /// <summary>The area of each row's cells, relative (the cosine of the row's middle latitude), and of the whole grid.</summary>
    private static readonly double[] RowArea = Enumerable.Range(0, Height).Select(r => Math.Cos((r - 89.5) * Math.PI / 180)).ToArray();
    private static readonly double GridArea = RowArea.Sum() * Width;

    private sealed class Body
    {
        internal readonly ushort[] Cells = new ushort[Knowledge.Cells];
        internal readonly double[] Area = new double[Kinds];
        internal volatile int Version;
    }

    // Replaced whole when a body is added, so readers on other threads never see it change under them.
    private volatile Dictionary<string, Body> bodies = new(StringComparer.Ordinal);

    /// <summary>Changes whenever anything more is learnt of this body; maps redraw on it.</summary>
    public int Version(string body) => bodies.TryGetValue(body, out var b) ? b.Version : 0;

    /// <summary>Share of the body's surface, by area, where this one kind is known (0 to 1).</summary>
    public double Coverage(string body, DataKind kind) =>
        bodies.TryGetValue(body, out var b) ? b.Area[Bit(kind)] / GridArea : 0;

    public bool Known(string body, DataKind kind, double latDeg, double lonDeg) =>
        bodies.TryGetValue(body, out var b) && (b.Cells[Row(latDeg) * Width + Column(lonDeg)] & (ushort)kind) == (ushort)kind;

    /// <summary>A body's cells (row by row from the south, <see cref="Width"/> a row), live; empty when nothing is known.</summary>
    public ReadOnlySpan<ushort> CellsOf(string body) => bodies.TryGetValue(body, out var b) ? b.Cells : [];

    /// <summary>The kinds known in one cell (row 0 is the south pole's, column 0 starts at 180 degrees west).</summary>
    public DataKind At(string body, int column, int row) =>
        bodies.TryGetValue(body, out var b) ? (DataKind)b.Cells[row * Width + column] : DataKind.None;

    /// <summary>
    /// Learns these kinds in every cell whose middle lies in <paramref name="view"/> (widened by half a cell, so any cap
    /// reaches the cell under its centre) and, when given, in <paramref name="light"/> too.
    /// </summary>
    /// <returns>How many cell kinds were new.</returns>
    public int Cover(string body, DataKind kinds, Cap view, Cap? light = null)
    {
        kinds &= DataKind.All;
        if (kinds == 0 || !Finite(view) || light is { } l && !Finite(l)) return 0;
        var b = Of(body);
        double reach = Math.Min(view.RadiusDeg + 0.5, 180);
        int first = Math.Max(0, (int)Math.Floor(view.LatDeg - reach + 90)), last = Math.Min(Height - 1, (int)Math.Floor(view.LatDeg + reach + 90));
        int added = 0;
        for (int row = first; row <= last; row++)
        {
            double lat = row - 89.5;
            double span = HalfSpan(lat, view.LatDeg, reach);
            if (span < 0) continue;
            if (light is not { } lit) { added += Mark(b, row, view.LonDeg - span, view.LonDeg + span, kinds); continue; }
            double litSpan = HalfSpan(lat, lit.LatDeg, lit.RadiusDeg);
            if (litSpan < 0) continue;
            // Both are arcs of the same circle of latitude: their overlap is up to two arcs.
            double from = view.LonDeg - span, to = view.LonDeg + span;
            double centre = view.LonDeg + Wrap(lit.LonDeg - view.LonDeg);
            for (int turn = -1; turn <= 1; turn++)
            {
                double a = Math.Max(from, centre + 360 * turn - litSpan), z = Math.Min(to, centre + 360 * turn + litSpan);
                if (z >= a) added += Mark(b, row, a, z, kinds);
            }
        }
        if (added > 0) b.Version++;
        return added;
    }

    /// <summary>Learns these kinds everywhere on the body (a stock orbital survey, a cheat).</summary>
    public int Fill(string body, DataKind kinds)
    {
        kinds &= DataKind.All;
        if (kinds == 0) return 0;
        var b = Of(body);
        int added = 0;
        for (int row = 0; row < Height; row++) added += Mark(b, row, -180, 180, kinds);
        if (added > 0) b.Version++;
        return added;
    }

    /// <summary>One degree of arc on a body of this radius, in metres: the size of a cell at the equator.</summary>
    public static double CellMetres(double bodyRadius) => bodyRadius * Math.PI / 180;

    public static int Row(double latDeg) => Math.Clamp((int)Math.Floor(latDeg + 90), 0, Height - 1);
    public static int Column(double lonDeg) => ((int)Math.Floor(Wrap(lonDeg) + 180) % Width + Width) % Width;

    /// <summary>The same longitude between -180 (included) and 180.</summary>
    public static double Wrap(double lonDeg) => lonDeg - 360 * Math.Floor((lonDeg + 180) / 360);

    /// <summary>
    /// Half the width, in degrees of longitude, of what a cap covers on the circle of latitude <paramref name="lat"/>:
    /// 180 for the whole circle, below 0 for none.
    /// </summary>
    private static double HalfSpan(double lat, double centreLat, double radius)
    {
        if (radius >= 180) return 180;
        if (Math.Abs(lat - centreLat) > radius) return -1;
        double phi = lat * Math.PI / 180, phiC = centreLat * Math.PI / 180;
        double across = Math.Cos(phi) * Math.Cos(phiC), along = Math.Sin(phi) * Math.Sin(phiC), reach = Math.Cos(radius * Math.PI / 180);
        if (across < 1e-12) return along >= reach ? 180 : -1;
        double x = (reach - along) / across;
        return x <= -1 ? 180 : x > 1 ? -1 : Math.Acos(x) * 180 / Math.PI;
    }

    /// <summary>Learns the kinds in the cells of a row whose middles lie between two longitudes (degrees, any turn).</summary>
    private static int Mark(Body b, int row, double fromLon, double toLon, DataKind kinds)
    {
        int first = (int)Math.Ceiling(fromLon + 179.5), last = (int)Math.Floor(toLon + 179.5);
        if (last - first >= Width - 1) { first = 0; last = Width - 1; }
        else if (last < first) return 0;
        int added = 0, offset = row * Width;
        ushort want = (ushort)kinds;
        for (int k = first; k <= last; k++)
        {
            ref ushort cell = ref b.Cells[offset + (k % Width + Width) % Width];
            int fresh = want & ~cell;
            if (fresh == 0) continue;
            cell |= (ushort)fresh;
            for (int bit = 0; fresh != 0; bit++, fresh >>= 1)
                if ((fresh & 1) != 0) { b.Area[bit] += RowArea[row]; added++; }
        }
        return added;
    }

    private Body Of(string body)
    {
        if (bodies.TryGetValue(body, out var b)) return b;
        b = new Body();
        bodies = new Dictionary<string, Body>(bodies, StringComparer.Ordinal) { [body] = b };
        return b;
    }

    private static int Bit(DataKind kind)
    {
        int value = (ushort)kind;
        if (value == 0 || (value & (value - 1)) != 0 || kind > DataKind.ResourceHi)
            throw new ArgumentException("Coverage is asked of one kind at a time.", nameof(kind));
        return System.Numerics.BitOperations.TrailingZeroCount(value);
    }

    private static bool Finite(Cap c) => double.IsFinite(c.LatDeg) && double.IsFinite(c.LonDeg) && double.IsFinite(c.RadiusDeg) && c.RadiusDeg >= 0;

    // ------------------------------------------------------------------ saving

    /// <summary>Each body's grid, deflated and in base 64; none when nothing is known.</summary>
    public SortedDictionary<string, string>? Encode()
    {
        if (bodies.Count == 0) return null;
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, b) in bodies)
        {
            using var packed = new MemoryStream();
            using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal))
                deflate.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(b.Cells.AsSpan()));
            result[id] = Convert.ToBase64String(packed.ToArray());
        }
        return result;
    }

    /// <exception cref="SaveException">A grid that is not one this wrote.</exception>
    public static Knowledge Decode(IReadOnlyDictionary<string, string>? saved)
    {
        var knowledge = new Knowledge();
        if (saved is null) return knowledge;
        var bodies = new Dictionary<string, Body>(StringComparer.Ordinal);
        foreach (var (id, text) in saved)
        {
            if (string.IsNullOrEmpty(id) || text is null) throw new SaveException("Observation: a body without a name or grid.");
            var b = new Body();
            try
            {
                using var deflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
                var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(b.Cells.AsSpan());
                deflate.ReadExactly(bytes);
                if (deflate.ReadByte() != -1) throw new SaveException($"Observation: the grid of '{id}' is too long.");
            }
            catch (Exception e) when (e is FormatException or InvalidDataException or EndOfStreamException)
            {
                throw new SaveException($"Observation: the grid of '{id}' cannot be read.");
            }
            for (int i = 0; i < Cells; i++)
            {
                int cell = b.Cells[i];
                if (cell > (int)DataKind.All) throw new SaveException($"Observation: the grid of '{id}' holds an unknown kind.");
                for (int bit = 0; cell != 0; bit++, cell >>= 1)
                    if ((cell & 1) != 0) b.Area[bit] += RowArea[i / Width];
            }
            b.Version = 1;
            bodies[id] = b;
        }
        knowledge.bodies = bodies;
        return knowledge;
    }
}
