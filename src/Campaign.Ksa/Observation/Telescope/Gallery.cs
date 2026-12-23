using System.Collections.Concurrent;
using System.Text.Json;
using Brutal.Numerics;
using Brutal.TextureApi;
using Brutal.TextureApi.Abstractions;
using Campaign.Core;
using HarmonyLib;
using KSA;
using RenderCore;

namespace Campaign.Ksa.Observation.Telescope;

/// <summary>
/// The telescope's pictures (Tarsier only wrote PNGs into its folder): each capture is the game's own screenshot of
/// the view, the UI off for that frame and the sky targets drawn, cut to the square in the middle (1024 px, and a
/// 160 px thumbnail) under &lt;documents&gt;/gallery/&lt;campaign&gt;/. The list is gallery.json beside them. Loading an
/// earlier save drops the pictures taken after it from the list; their files stay.
/// </summary>
internal static class Gallery
{
    internal sealed record Shot(string File, string Target, string Title, string Vessel, string Body, double Ut, int Zoom,
        double FovDeg, string[] Subjects);

    private const int Side = 1024, Thumb = 160;
    private static readonly ConcurrentQueue<Shot> Done = new();
    private static List<Shot> shots = [];
    private static Guid campaign;
    private static string folder = "";
    private static Shot? pending;
    private static Shot? developing;
    private static int saving;
    private const int Quiet = 6;
    private static int shutter;
    private static bool uiWas;
    private static double lastUt;

    internal static IReadOnlyList<Shot> Shots => shots;
    internal static bool Busy => pending is not null;

    internal static void Install(Harmony harmony)
    {
        if (AccessTools.Method(typeof(ScreenshotCapture), "SaveToPng") is { } save)
            harmony.Patch(save, prefix: new HarmonyMethod(typeof(Gallery), nameof(Saving)), postfix: new HarmonyMethod(typeof(Gallery), nameof(Saved)));
    }

    /// <summary>Takes a picture over the next frames: two without the UI, then the game's screenshot of the window.</summary>
    internal static void Take(Shot shot)
    {
        if (Busy) return;
        pending = shot;
        uiWas = Program.DrawUI;
        Program.DrawUI = false;
        shutter = Quiet;
    }

    /// <summary>Every frame, before ImGui renders.</summary>
    internal static void Tick()
    {
        Sync();
        while (Done.TryDequeue(out var shot))
        {
            shots.Add(shot);
            Write();
        }
        if (pending is null) return;
        if (shutter > 0)
        {
            // Frames with the UI off and no other screenshot being taken or written (the game writes them on a
            // thread of their own after the frame): the next one written is then ours.
            shutter = Program.Instance.IsScreenshotCaptureActive || Volatile.Read(ref saving) > 0 ? Quiet : shutter - 1;
            if (shutter == 0)
            {
                developing = pending;
                AccessTools.Method(typeof(Program), "Screenshot").Invoke(null, [1, "ui"]);
            }
            return;
        }
        if (Program.Instance.IsScreenshotCaptureActive) return;
        Program.DrawUI = uiWas;
        pending = null;
    }

    /// <summary>The list of the campaign in play; on going back in time, the later pictures leave it.</summary>
    private static void Sync()
    {
        if (CampaignRuntime.State is not { } state) return;
        if (state.CampaignId != campaign)
        {
            campaign = state.CampaignId;
            folder = Path.Combine(Constants.DocumentsFolderPath, "gallery", campaign.ToString("N"));
            string file = Path.Combine(folder, "gallery.json");
            try { shots = File.Exists(file) ? JsonSerializer.Deserialize<List<Shot>>(File.ReadAllText(file)) ?? [] : []; }
            catch (Exception e) when (e is IOException or JsonException) { Log.Error($"gallery: {file}: {e.Message}"); shots = []; }
            lastUt = state.UniverseSeconds;
        }
        double now = Universe.GetElapsedSeconds();
        if (now + 1 < lastUt && shots.RemoveAll(s => s.Ut > now + 1) > 0) Write();
        lastUt = now;
    }

    private static void Write()
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "gallery.json"), JsonSerializer.Serialize(shots));
        }
        catch (IOException e) { Log.Error("gallery: " + e.Message); }
    }

    /// <summary>ScreenshotCapture.SaveToPng, on its own thread: the first one after our request is ours; once written, it is cut and filed.</summary>
    private static void Saving(ref Shot? __state)
    {
        Interlocked.Increment(ref saving);
        __state = Interlocked.Exchange(ref developing, null);
    }

    private static void Saved(Shot? __state)
    {
        Interlocked.Decrement(ref saving);
        if (__state is not { } shot) return;
        try
        {
            var made = new DirectoryInfo(Path.Combine(Constants.DocumentsFolderPath, "exports", "screenshots")).GetFiles("*.png")
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (made is null) return;
            string name = $"{shot.Ut:0}_{shot.Target}".Replace(' ', '_') + "_" + Guid.NewGuid().ToString("N")[..6];
            Directory.CreateDirectory(folder);
            using (var asset = new TextureAsset(made.FullName, new Brutal.TextureApi.Stb.Loader.LoadSettings { ForceChannels = 4, ForceDataType = Brutal.StbApi.Stb.DataType._8Bit }))
            {
                Cut(asset, Side, Path.Combine(folder, name + ".png"));
                Cut(asset, Thumb, Path.Combine(folder, name + "_t.png"));
            }
            made.Delete();
            Done.Enqueue(shot with { File = name });
        }
        catch (Exception e) { Log.Error("gallery: picture not kept: " + e.Message); }
    }

    /// <summary>The square in the middle of the picture, scaled to <paramref name="side"/> by averaging (box filter).</summary>
    private static void Cut(TextureAsset from, int side, string path)
    {
        int w = from.Width, h = from.Height, square = Math.Min(w, h), x0 = (w - square) / 2, y0 = (h - square) / 2;
        long pitch = (long)from.RowPitch.Bytes;
        ReadOnlySpan<byte> src = from.Data;
        var to = GenericTexture.Defaults.RGBA8UNorm(new int2(side, side));
        Span<byte> dst = to.Data;
        double step = (double)square / side;
        for (int y = 0; y < side; y++)
        {
            int ya = y0 + (int)(y * step), yb = Math.Max(ya + 1, y0 + (int)((y + 1) * step));
            for (int x = 0; x < side; x++)
            {
                int xa = x0 + (int)(x * step), xb = Math.Max(xa + 1, x0 + (int)((x + 1) * step));
                int r = 0, g = 0, b = 0, n = 0;
                for (int yy = ya; yy < yb; yy++)
                    for (int xx = xa; xx < xb; xx++)
                    {
                        long i = yy * pitch + xx * 4L;
                        r += src[(int)i]; g += src[(int)i + 1]; b += src[(int)i + 2]; n++;
                    }
                int o = (y * side + x) * 4;
                dst[o] = (byte)(r / n); dst[o + 1] = (byte)(g / n); dst[o + 2] = (byte)(b / n); dst[o + 3] = 255;
            }
        }
        TextureWriter.SaveToFile(to, path);
    }

    /// <summary>A picture of the gallery (thumbnail or whole), loaded once.</summary>
    internal static ImageTexture? Picture(Shot shot, bool thumbnail) => ImageTexture.Of(Path.Combine(folder, shot.File + (thumbnail ? "_t.png" : ".png")));

    /// <summary>Where a picture's science is: still on a vessel's drives, received at home, or none (nothing counted).</summary>
    internal static string Status(Shot shot)
    {
        if (shot.Subjects.Length == 0 || CampaignRuntime.State is not { } state) return "No science";
        var subjects = shot.Subjects.Select(SubjectId.Parse).ToArray();
        if (state.Equipment.Values.Any(e => subjects.Any(e.Drive.ContainsKey))) return "On board";
        return subjects.Any(s => state.Credited(s) > 0) ? "Received" : "Lost";
    }
}
