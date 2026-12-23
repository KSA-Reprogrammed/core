using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Campaign.Ksa.Flight;

/// <summary>
/// One of the 3D pieces KSP puts on its flight canvas (the navball's sphere, its marker planes, the tumbler drums),
/// from the port tool's meshes.json: Unity's vertices, uv and triangles. Drawn as textured triangles seen straight on,
/// as KSP's orthographic UI camera sees them.
/// </summary>
internal sealed class KspMesh
{
    private readonly float3[] verts;
    private readonly float2[] uv;
    private readonly int[] tris;
    private readonly float3[] seen;

    private KspMesh(float3[] verts, float2[] uv, int[] tris) => (this.verts, this.uv, this.tris, seen) = (verts, uv, tris, new float3[verts.Length]);

    internal static Dictionary<string, KspMesh> Load(string file)
    {
        var meshes = new Dictionary<string, KspMesh>(StringComparer.Ordinal);
        if (!File.Exists(file)) return meshes;
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        foreach (var mesh in doc.RootElement.EnumerateObject())
        {
            float[] v = [.. mesh.Value.GetProperty("Verts").EnumerateArray().Select(e => e.GetSingle())];
            float[] t = [.. mesh.Value.GetProperty("Uv").EnumerateArray().Select(e => e.GetSingle())];
            meshes[mesh.Name] = new KspMesh(
                [.. Enumerable.Range(0, v.Length / 3).Select(i => new float3(v[3 * i], v[3 * i + 1], v[3 * i + 2]))],
                [.. Enumerable.Range(0, t.Length / 2).Select(i => new float2(t[2 * i], t[2 * i + 1]))],
                [.. mesh.Value.GetProperty("Tris").EnumerateArray().Select(e => e.GetInt32())]);
        }
        return meshes;
    }

    /// <summary>
    /// The mesh turned (rows: where a vertex goes right, up and into the screen), scaled, centred on a point in panel
    /// units. <paramref name="keep"/>: +1 only the triangles beyond the centre (KSP's navball shows its far side),
    /// -1 those before it (a drum's face), 0 all. A texture tile by uv scale and offset (Unity's, from the bottom).
    /// </summary>
    internal void Draw(Paint p, ImTextureRef texture, float cx, float cy, float scale, float3 right, float3 up, float3 into,
        float2 uvScale, float2 uvOffset, int keep, uint tint)
    {
        for (int i = 0; i < verts.Length; i++)
        {
            float3 v = verts[i];
            seen[i] = new float3(float3.Dot(right, v), float3.Dot(up, v), float3.Dot(into, v));
        }
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            int a = tris[i], b = tris[i + 1], c = tris[i + 2];
            float depth = seen[a].Z + seen[b].Z + seen[c].Z;
            if (keep > 0 ? depth <= 0 : keep < 0 && depth >= 0) continue;
            float2 pa = At(p, a, cx, cy, scale), pb = At(p, b, cx, cy, scale), pc = At(p, c, cx, cy, scale);
            float2 ua = Tex(a, uvScale, uvOffset), ub = Tex(b, uvScale, uvOffset), uc = Tex(c, uvScale, uvOffset);
            p.List.AddImageQuad(texture, in pa, in pb, in pc, in pc, ua, ub, uc, uc, tint);
        }
    }

    private float2 At(Paint p, int i, float cx, float cy, float scale) => p.Pixel(cx + seen[i].X * scale, cy - seen[i].Y * scale);

    private float2 Tex(int i, float2 scale, float2 offset) => new(uv[i].X * scale.X + offset.X, 1 - (uv[i].Y * scale.Y + offset.Y));

    /// <summary>Unity's rotation matrix of a quaternion, as the rows <see cref="Draw"/> takes.</summary>
    internal static (float3 Right, float3 Up, float3 Into) Rows(float x, float y, float z, float w) => (
        new float3(1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)),
        new float3(2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)),
        new float3(2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)));
}
