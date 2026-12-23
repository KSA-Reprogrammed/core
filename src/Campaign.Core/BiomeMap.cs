using System.IO.Compression;
using System.Text;

namespace Campaign.Core;

/// <summary>
/// The science biomes of one body: a grid of biome indices, row 0 the north, the columns running west from longitude 90.
/// The export makes it from the player's own KSP.
/// A body KSP gives no biomes has the single biome "".
/// </summary>
public sealed class BiomeMap
{
    private const string Magic = "KBIO";
    private const int HeaderBytes = 12;

    private readonly byte[] cells;

    public IReadOnlyList<string> Names { get; }
    public int Width { get; }
    public int Height { get; }

    public BiomeMap(IReadOnlyList<string> names, int width, int height, byte[] cells)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(cells);
        if (names.Count is < 1 or > 256) throw new ArgumentException("A map needs 1 to 256 biomes.", nameof(names));
        if (width < 1 || height < 1 || cells.Length != (long)width * height)
            throw new ArgumentException("The cells do not fill width x height.", nameof(cells));
        if (cells.Any(c => c >= names.Count)) throw new ArgumentException("A cell names a biome that does not exist.", nameof(cells));
        (Names, Width, Height, this.cells) = ([.. names], width, height, cells);
    }

    /// <summary>A body with one biome everywhere, named <paramref name="name"/> (KSP's global one is "").</summary>
    public static BiomeMap Single(string name = "") => new([name], 1, 1, [0]);

    /// <summary>
    /// The biome at a place: the nearest cell, longitude wrapped. The map is KSP's own, so its columns run west
    /// from longitude 90: column u (0..1) is longitude 90 - 360 u.
    /// </summary>
    public string At(double latitudeDegrees, double longitudeDegrees)
    {
        double u = (((90 - longitudeDegrees) / 360) % 1 + 1) % 1;
        int column = Math.Min((int)(u * Width), Width - 1);
        int row = Math.Clamp((int)((90 - latitudeDegrees) / 180 * Height), 0, Height - 1);
        return Names[cells[row * Width + column]];
    }

    /// <summary>Reads a <c>.biome</c> file: "KBIO", int32 width and height, then the zlib-compressed index bytes.</summary>
    public static BiomeMap Load(IReadOnlyList<string> names, byte[] file)
    {
        if (file.Length < HeaderBytes || Encoding.ASCII.GetString(file, 0, 4) != Magic)
            throw new InvalidDataException("Not a biome map file.");
        int width = BitConverter.ToInt32(file, 4), height = BitConverter.ToInt32(file, 8);
        if (width < 1 || height < 1 || (long)width * height > 1 << 26) throw new InvalidDataException("Bad biome map size.");
        var cells = new byte[width * height];
        using var stream = new ZLibStream(new MemoryStream(file, HeaderBytes, file.Length - HeaderBytes), CompressionMode.Decompress);
        stream.ReadExactly(cells);
        try { return new BiomeMap(names, width, height, cells); }
        catch (ArgumentException e) { throw new InvalidDataException(e.Message); }
    }

    /// <summary>The file format for these cells; the inverse of <see cref="Load"/>.</summary>
    public byte[] ToFile()
    {
        var output = new MemoryStream();
        output.Write(Encoding.ASCII.GetBytes(Magic));
        output.Write(BitConverter.GetBytes(Width));
        output.Write(BitConverter.GetBytes(Height));
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(cells);
        return output.ToArray();
    }
}
