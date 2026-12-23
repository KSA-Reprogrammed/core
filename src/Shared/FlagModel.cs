using Brutal.Numerics;
using Core;
using KSA;
using RenderCore;
using RenderCore.Systems;

namespace KsaShared;

// The planted flag, as the menu film and the campaign both draw it: a pole and a cloth (registered by each mod under
// its own glTF id), each flag's cloth with its own picture. The model is this mod's own stand-in, or KSP's
// own flag (tools/port_ksp_flag.py): its clip baked, one glTF mesh a frame of it, each the pole (material 0) and the
// cloth (material 1); the last frame is the flag planted. Compiled into both mods (src/KSAMainMenu,
// src/Campaign.Ksa), which do not reference each other.
internal sealed class FlagModel(string gltfId, string prefix, Action<string> log)
{
    /// <summary>KSP's planting: the flag stays unseen for <see cref="UnseenFor"/> (the part's
    /// deploy delay), and its animation runs <see cref="PlantSeconds"/> from the moment it is created.</summary>
    public const double PlantSeconds = 10.375, UnseenFor = 1.0;

    private Pieces? _mesh;
    private bool _failed;
    private int _frames = 1, _perFrame;
    private int? _defaultCloth;
    private readonly Dictionary<string, int> _cloths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The picture of a flag id (a path in a Flags folder without ".png"), else KSP's own, else the kitten's.</summary>
    public static string? Picture(string folder, params string?[] ids) =>
        ids.Concat(new[] { "KSP/default", "kitten" }).Where(id => !string.IsNullOrEmpty(id))
            .Select(id => Path.Combine(folder, id!.Replace('/', Path.DirectorySeparatorChar) + ".png")).FirstOrDefault(File.Exists);

    /// <summary>The groups of the rack in their order: the Flags folder's own pictures first, then its sub-folders.</summary>
    private static readonly string[] GroupOrder = { "", "Nations", "KSP", "Agencies", "Mods" };

    /// <summary>The group a flag id is in: its sub-folder ("Nations/France" ? "Nations"), "" for the folder's own.</summary>
    public static string Group(string flag) => flag.Contains('/') ? flag[..flag.IndexOf('/')] : "";

    /// <summary>
    /// The flags on the rack (the main menu's New Game screen, the flag pole): the pictures of a Flags folder and of its
    /// sub-folders, one level deep, by id (path without ".png", '/' between); grouped in <see cref="GroupOrder"/>, then by name.
    /// </summary>
    public static List<string> Rack(string folder) => !Directory.Exists(folder) ? new List<string>()
        : Directory.EnumerateFiles(folder, "*.png", SearchOption.AllDirectories)
            .Select(f => Path.ChangeExtension(Path.GetRelativePath(folder, f), null)!.Replace(Path.DirectorySeparatorChar, '/'))
            .Where(f => f.Count(c => c == '/') <= 1)
            .OrderBy(f => Array.IndexOf(GroupOrder, Group(f)) is >= 0 and var known ? known : GroupOrder.Length)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Builds the model once, and the cloth with this picture (none: the model's own cloth). The first picture made
    /// ready is the one a flag drawn without one wears.
    /// </summary>
    public bool Ready(string? picture)
    {
        if (_mesh == null)
        {
            if (_failed)
                return false;
            _failed = true;   // one try
            try
            {
                SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
                _mesh = new Pieces(s.MeshRendererStaticPbr, new AssetName(gltfId), s.MeshRendererStaticPrePass);
                // One cloth a frame; a model whose pieces do not split evenly into frames is one frame.
                int cloths = Enumerable.Range(0, _mesh.Count).Count(_mesh.IsCloth);
                (_frames, _perFrame) = cloths > 0 && _mesh.Count % cloths == 0 ? (cloths, _mesh.Count / cloths) : (1, _mesh.Count);
                _failed = false;
                log($"the flag model: {_mesh.Count} pieces, {_frames} frame(s)");
            }
            catch (Exception ex)
            {
                log($"no flag: {ex}");
                return false;
            }
        }
        if (picture != null && Cloth(picture) is { } cloth)
            _defaultCloth ??= cloth;
        return true;
    }

    /// <summary>The material of a cloth with this picture, made the first time: the picture sewn on white cloth.</summary>
    private int? Cloth(string picture)
    {
        if (_cloths.TryGetValue(picture, out int known))
            return known;
        try
        {
            SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
            var asset = new TextureAsset(picture, new Brutal.TextureApi.Stb.Loader.LoadSettings { ForceChannels = 4, ForceDataType = Brutal.StbApi.Stb.DataType._8Bit });
            // A flag picture is a mark on nothing (KSP lays it on a part): on the pole it is sewn on white cloth.
            // Without the cloth the picture reads as a transparent decal floating in the air.
            var texels = asset.FaceData(0);
            for (int i = 0; i + 3 < texels.Length; i += 4)
            {
                int a = texels[i + 3];
                for (int c = 0; c < 3; c++)
                    texels[i + c] = (byte)((texels[i + c] * a + 236 * (255 - a)) / 255);
                texels[i + 3] = 255;
            }
            AssetName texture = $"{prefix}/FlagCloth{_cloths.Count}", material = $"{prefix}/FlagCloth{_cloths.Count}.mat";
            s.TextureSystem.TryAddTexture(texture, asset, repeat: false);
            s.MaterialSystem.CreateObject(material, new MaterialData
            {
                AlbedoTexture = s.TextureSystem.GetOrLoad(texture).BindlessHandle,
                Sampler = s.TextureSystem.SamplerClampHandle,
                AlbedoColor = float4.One,
                NormalTexture = s.GltfSystem.BlankNormalTexture.BindlessHandle,
                RoughMetallicAOTexture = s.GltfSystem.BlankMaterialTexture.BindlessHandle,
                RoughnessMetalScale = float4.One,
                EmissiveTexture = s.TextureSystem.DefaultBlackTexture.BindlessHandle,
            });
            int handle = s.MaterialSystem.GetOrLoad(material).Handle;
            log($"the flag's cloth: {picture}");
            return _cloths[picture] = handle;
        }
        catch (Exception ex)
        {
            log($"no cloth {picture}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// One flag, its foot at <paramref name="pos"/> (camera-relative), the pole along <paramref name="up"/>, the cloth
    /// along <paramref name="cloth"/>, wearing <paramref name="picture"/> (none: the first made ready). <paramref name="since"/>
    /// is how long ago it was planted (s; none: long ago): while it goes in it is drawn as KSP plays it. Call
    /// <see cref="Ready"/> first.
    /// </summary>
    public void Draw(IViewport viewport, double3 pos, double3 up, double3 cloth, string? picture = null, double? since = null)
    {
        if (_mesh == null)
            return;
        double t = since ?? PlantSeconds;
        if (t < UnseenFor)
            return;
        try
        {
            SuperMeshRenderSystem s = Program.Instance.SuperMeshRenderSystem;
            int frame = _frames - 1;
            if (t < PlantSeconds)
            {
                if (_frames > 1)
                    frame = Math.Clamp((int)Math.Round(t / PlantSeconds * (_frames - 1)), 0, _frames - 1);
                else
                    // The stand-in has no clip: it goes in from half a metre up, over the time KSP's pole takes (to 4 s).
                    pos += up * (0.5 * Math.Pow(1 - Math.Clamp((t - UnseenFor) / (4 - UnseenFor), 0, 1), 2));
            }
            // the model: the pole up its Y, the cloth along its X
            double3 y = up, x = double3.Normalize(cloth - y * double3.Dot(cloth, y)), z = double3.Cross(x, y);
            doubleQuat q = doubleQuat.CreateFromRotationMatrix(new double4x4(
                x.X, x.Y, x.Z, 0.0,
                y.X, y.Y, y.Z, 0.0,
                z.X, z.Y, z.Z, 0.0,
                0.0, 0.0, 0.0, 1.0));
            _mesh.Transform = float4x4.CreateFromQuaternion(floatQuat.Pack(q)) * float4x4.CreateTranslation(float3.Pack(in pos));
            int? wears = picture != null ? Cloth(picture) : null;
            _mesh.Draw(s.ViewForViewport(viewport), frame * _perFrame, _perFrame, wears ?? _defaultCloth);
        }
        catch (Exception ex)
        {
            _mesh = null;
            _failed = true;
            log($"no flag: {ex}");
        }
    }

    /// <summary>The model's pieces, of which one frame's are drawn, its cloth in the material asked for (the game's
    /// StaticMeshRenderable.Draw, for a range of pieces).</summary>
    private sealed class Pieces(IMeshRenderer<InstanceData> main, AssetName gltf, IMeshRenderer<InstanceData>? prepass)
        : StaticMeshRenderable(main, gltf, prepass)
    {
        public int Count => MaterialIndices.Length;
        public bool IsCloth(int i) => GltfAssetRef.MaterialIndices[i] == 1;

        public void Draw(ViewHandle view, int first, int count, int? cloth)
        {
            var buckets = Program.Instance.SuperMeshRenderSystem.PassBucketSystem;
            var shadows = Program.Instance.SuperMeshRenderSystem.ShadowRenderablePool;
            float scale = float.Max(Transform.X.XYZ.Length(), float.Max(Transform.Y.XYZ.Length(), Transform.Z.XYZ.Length()));
            var instance = new InstanceData { model = Transform, data = new float4(0f, 0f, 1f, (int)Highlight) };
            for (int i = first; i < first + count && i < Count; i++)
            {
                instance.data.X = IsCloth(i) && cloth is { } c ? c : MaterialIndices[i];
                buckets.DrawMeshInstanceAllPasses(in ColourMeshBucketHandles[i], instance, view);
                if (CastShadows)
                    shadows.Add(new ShadowRenderable
                    {
                        Center = instance.model.Translation,
                        Radius = (GltfAssetRef.Meshes[i]?.BoundingRadius ?? 2f) * scale,
                        BucketHandle = ShadowDepthMeshBucketHandles[i],
                        InstanceData = instance
                    });
            }
        }
    }
}