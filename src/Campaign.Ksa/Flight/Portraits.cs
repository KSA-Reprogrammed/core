using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;
using RenderCore;

namespace Campaign.Ksa.Flight;

/// <summary>
/// Live faces for the KSP look's portrait gallery, three wide as KSP's and paged by its arrows. KSA films two faces
/// (its crew panel's cameras) and has no room to make more: its renderer holds 8 viewports, all made at start (main,
/// part thumbnails, four camera windows, two portraits). The third face takes one of the four camera windows for the
/// session, made a portrait camera as the game makes its own. In the KSP look these three replace the crew panel's
/// aiming with KSP's: a ported seat is filmed from its own portrait camera (exported to
/// ported/&lt;mod&gt;/portraits.json), its field of view and its near clip, which cuts the panel between camera
/// and face; any other seat from in front of the face. A cabin face is lit as KSP lights it (sun through the hull,
/// ambient, lamps with Unity's falloff: Unlit); an EVA face by KSA's fill light.
/// </summary>
internal static class Portraits
{
    /// <summary>Portraits in view at once, as KSP's gallery.</summary>
    internal const int Page = 3;

    /// <summary>The first kerbal in view; the gallery's arrows move it.</summary>
    internal static int First;

    // The camera of a seat without one of its own: 0.606 m in front of the eyes and 0.112 m below them, 60°, near clip
    // 0.1; KSP metres, 0.8 of them here as every ported size.
    private const double Ksp = 0.8, Before = 0.606 * Ksp, Below = 0.112 * Ksp;
    private const float KerbalFov = 60f, KerbalNear = (float)(0.1 * Ksp);
    /// <summary>A face is filmed at twice the size it is drawn and shrunk smoothly, as KSP films 256 for 128.</summary>
    private const int Super = 2;
    /// <summary>Each face camera's picture through a linear sampler (the game's own is point-sampled, so a shrunk
    /// picture would keep its jagged edges), with the picture's generation: a resize makes a new one.</summary>
    private static readonly Dictionary<IGameViewport, (ImTextureRef Texture, int Generation)> Smooth = new(ReferenceEqualityComparer.Instance);
    /// <summary>Pictures replaced by a resize, freed some frames later: a frame still on the GPU may draw them.</summary>
    private static readonly Queue<(ImTextureRef Texture, ulong Frame)> Retired = new();

    /// <summary>The size a face is drawn at on the screen, in pixels, once drawn: its camera films at twice that
    /// (the game's 128 drawn larger came out in blocks).</summary>
    internal static int Pixels;

    /// <summary>A seat's KSP portrait camera, in its part's frame.</summary>
    private sealed record Shot(double[] Position, double[] Forward, double[] Up, float Fov, float Near);
    private static readonly Dictionary<string, Shot> Shots = [];
    /// <summary>The near clip of each camera filming a face now.</summary>
    private static readonly Dictionary<Camera, float> Nears = new(ReferenceEqualityComparer.Instance);
    /// <summary>Cameras filming a face inside a cabin: lit as KSP's cabins, without the sun or the planet's light,
    /// which the game's portrait cameras let through the hull (they draw no shadows).</summary>
    private static readonly HashSet<IViewport> Cabin = new(ReferenceEqualityComparer.Instance);
    /// <summary>Where the face is, from each camera filming a ported seat (its lamps are KSP's).</summary>
    private static readonly Dictionary<Camera, double3> Faces = new(ReferenceEqualityComparer.Instance);

    private sealed class Owner : IViewportOwner;
    private static readonly Owner Holder = new();
    private static IGameViewport? third;
    private static readonly bool[] live = new bool[Page];

    private static readonly Func<IVASeat, KeyHash, CrewPortraitPanel.FaceCamBoneTarget, double3> Eyes =
        AccessTools.MethodDelegate<Func<IVASeat, KeyHash, CrewPortraitPanel.FaceCamBoneTarget, double3>>(AccessTools.Method(typeof(CrewPortraitPanel), "GetSeatedEyeLocalAsmb"));
    private delegate void Walker(Camera camera, KittenEva kitten, KeyHash hash, CrewPortraitPanel.FaceCamBoneTarget target);
    private static readonly Walker EvaCam = AccessTools.MethodDelegate<Walker>(AccessTools.Method(typeof(CrewPortraitPanel), "PositionFaceCamEva"));
    private static readonly AccessTools.FieldRef<int> PanelShown = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(CrewPortraitPanel), "_visibleCount"));
    private static readonly AccessTools.FieldRef<Camera, ViewProjection> Projection = AccessTools.FieldRefAccess<Camera, ViewProjection>("_vp");
    private static readonly AccessTools.FieldRef<Camera, ViewProjection> Unprojection = AccessTools.FieldRefAccess<Camera, ViewProjection>("_vpInv");
    private static readonly AccessTools.FieldRef<Camera, float> Angle = AccessTools.FieldRefAccess<Camera, float>("_fovRadians");
    private static readonly AccessTools.FieldRef<UboCameraData[]> CameraData = AccessTools.StaticFieldRefAccess<UboCameraData[]>(AccessTools.Field(typeof(Program), "_cameraData"));

    internal static void Install(Harmony harmony, string directory)
    {
        string ported = Path.Combine(directory, "ported");
        if (Directory.Exists(ported))
            foreach (string file in Directory.GetFiles(ported, "portraits.json", SearchOption.AllDirectories))
                foreach (var (seat, shot) in JsonSerializer.Deserialize<Dictionary<string, Shot>>(File.ReadAllText(file)) ?? [])
                    Shots[seat] = shot;
        string air = Path.Combine(directory, "menu", "Icons", "ksp_air.json");
        if (File.Exists(air))
            foreach (var (body, c) in JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(air)) ?? [])
                AirColours[body] = new(c[0], c[1], c[2]);
        harmony.Patch(AccessTools.Method(typeof(CrewPortraitPanel), nameof(CrewPortraitPanel.Update)), prefix: new HarmonyMethod(typeof(Portraits), nameof(Aim)));
        harmony.Patch(AccessTools.Method(typeof(CrewPortraitPanel), nameof(CrewPortraitPanel.SubmitFaceCamFillLights)), postfix: new HarmonyMethod(typeof(Portraits), nameof(Light)));
        harmony.Patch(AccessTools.Method(typeof(Camera), nameof(Camera.UpdateProjection)), postfix: new HarmonyMethod(typeof(Portraits), nameof(Clip)));
        harmony.Patch(AccessTools.Method(typeof(Program), nameof(Program.SetCameraUbo)), postfix: new HarmonyMethod(typeof(Portraits), nameof(ClipUbo)));
        harmony.Patch(AccessTools.Method(typeof(KSA.Rendering.Lighting.ClusteredLightSystem), nameof(KSA.Rendering.Lighting.ClusteredLightSystem.WriteForwardLights)),
            postfix: new HarmonyMethod(typeof(Portraits), nameof(Unlit)));
        Log.Info($"portraits: KSP's portrait cameras for {Shots.Count} ported seat(s).");
    }

    /// <summary>Whether the gallery lists a seat, as the game's crew panel does: taken by a kerbal on the roster.</summary>
    internal static bool Listed(IVASeat seat) => seat.AssignedKittenHash != KeyHash.Zero && Universe.KittenRoster.Find(seat.AssignedKittenHash) is not null;

    /// <summary>The camera filming the portrait at a place in view, or null when it films nothing.</summary>
    internal static IGameViewport? View(int slot) => slot is >= 0 and < Page && live[slot] && GameSettings.ShowCrewPortraitCameras() ? Viewport(slot) : null;

    /// <summary>The third camera stops (the KSP look's gallery is gone; the game's panel minds its own two).</summary>
    internal static void Off()
    {
        if (third is not null) Stop(third);
        live[2] = false;
    }

    private static IGameViewport? Viewport(int slot) => slot < 2 ? Program.GetCrewPortraitViewport(slot) : third ??= Claim();

    // The crew portraits' place in the frame; in the KSP look the gallery's cameras are aimed here instead.
    private static bool Aim()
    {
        if (!FlightHud.Covering)
        {
            Off();
            Nears.Clear();
            Faces.Clear();
            Cabin.Clear();
            Resize(Program.GetCrewPortraitViewport(0), 128);  // the game's panel films at 128
            Resize(Program.GetCrewPortraitViewport(1), 128);
            return true;
        }
        PanelShown() = 0;  // the panel's fill lights are this class's now
        Array.Clear(live);
        // Map view folds the gallery away: nothing to film.
        var vehicle = Program.GetCameraMode() == CameraMode.Map ? null : Program.ControlledVehicle;
        int slot = 0;
        if (vehicle is KittenEva walker && Viewport(0) is { } own)
        {
            Show(own, false);
            EvaCam(own.BaseCamera, walker, Universe.KittenRoster.Find(walker.Id)?.NameHash ?? default, CrewPortraitPanel.FaceCamBoneTarget.Default);
            own.BaseCamera.SetFieldOfView(42f);
            live[slot++] = true;
        }
        else if (vehicle is not null)
        {
            int skip = First;
            foreach (var seat in vehicle.Crew)
            {
                if (slot == Page) break;
                if (!Listed(seat) || skip-- > 0) continue;
                if (Viewport(slot) is not { } view) break;
                Show(view, true);
                Face(view.BaseCamera, vehicle, seat);
                live[slot++] = true;
            }
        }
        for (; slot < Page; slot++)
            if (slot < 2 || third is not null) Stop(Viewport(slot)!);
        return false;
    }

    /// <summary>A seated kerbal filmed as KSP films it: from the seat's own portrait camera, else from in front of the face.</summary>
    private static void Face(Camera camera, Vehicle vehicle, IVASeat seat)
    {
        camera.NoRotation = true;
        if (camera.Following != vehicle) camera.SetFollow(vehicle, tidalLocking: false, changeControl: false, alert: false);
        doubleQuat turn = vehicle.Asmb2Cce * seat.Parent.Asmb2VehicleAsmb;
        double3 Cce(double3 partAsmb) => vehicle.PosAsmbToBody(seat.Parent.PositionVehicleAsmbOffset(partAsmb)).Transform(vehicle.Body2Cce);
        double3 up = double3.Normalize(seat.UpAxisAsmb.Transform(turn));
        double3 eyes = Cce(Eyes(seat, seat.AssignedKittenHash, CrewPortraitPanel.FaceCamBoneTarget.Default));
        if (Shots.TryGetValue(seat.TemplateId, out var shot))
        {
            camera.PositionCce = Cce(Vector(shot.Position));
            camera.LocalRotation = KSA.Camera.LookAtRotation(double3.Normalize(Vector(shot.Forward).Transform(turn)), double3.Normalize(Vector(shot.Up).Transform(turn)));
            Nears[camera] = shot.Near;
            Faces[camera] = eyes - camera.PositionCce;  // the camera's frame (ego): CCE axes about it
            camera.SetFieldOfView(shot.Fov);
            return;
        }
        Faces.Remove(camera);
        camera.PositionCce = eyes + double3.Normalize(seat.ForwardAxisAsmb.Transform(turn)) * Before - up * Below;
        camera.LocalRotation = KSA.Camera.LookAtRotation(double3.Normalize(eyes - camera.PositionCce), up);
        Nears[camera] = KerbalNear;
        camera.SetFieldOfView(KerbalFov);
    }

    private static double3 Vector(double[] v) => new(v[0], v[1], v[2]);

    // Camera.UpdateProjection: a face camera's projection with its own near clip (the game's is 0.1 m for all).
    private static void Clip(Camera __instance)
    {
        if (!Nears.TryGetValue(__instance, out float near)) return;
        ref var projection = ref Projection(__instance);
        projection.projection = ReverseDepthBufferUtils.CreatePerspectiveFieldOfViewReverseZ(Angle(__instance), __instance.AspectRatio, near, __instance.FarPlane);
        float4x4.Invert(projection.projection, out Unprojection(__instance).projection);
    }

    // ClusteredLightSystem.WriteForwardLights: a cabin face lit as KSP lights it. The sun in a cabin is 0.9 of the
    // one outside, itself 0.9, tinted, behind a soft shadow of strength 0.64, so 36% comes through the hull; KSA's
    // portrait cameras draw no shadows, so every face gets that share (none gets KSP's full sunbeam through a window).
    // No planet light, as in KSP. Then KSP's ambient, and the cabin's lamps with Unity's falloff. KSA's eclipses still
    // dim the sun (its occlusion colour).
    private static void Unlit(IViewport inViewport, ref UboLightingData outLightingData)
    {
        if (!Cabin.Contains(inViewport)) return;
        float sun = Ksa(0.9f * 0.9f * (1f - 0.64f));
        outLightingData.SunColor = new float4(CabinSunTint * sun, outLightingData.SunColor.W);
        outLightingData.PlanetColor = default;
        var camera = inViewport.GetCamera();
        if (Faces.TryGetValue(camera, out var face)) Lamps(face, ref outLightingData);
        Ambient(camera.Following as Vehicle, ref outLightingData);
    }

    private static readonly float3 CabinSunTint = new(1f, 0.977f, 0.896f);

    /// <summary>A KSP light's strength as KSA light. KSP lights in gamma space (a face shows its colour × the light);
    /// KSA in linear light, shown through its exposure, so a KSP light L is KSA's Linear × L^2.2. Linear is measured
    /// on these face cameras against a KSP capture in orbit (Mk1-3, face and wall brightness): 3.5.</summary>
    private static float Ksa(float ksp) => Linear * MathF.Pow(MathF.Max(ksp, 0f), 2.2f);
    private const float Linear = 3.5f;

    /// <summary>A ported cabin's lamps re-shaped to light the face as Unity lights it. Unity's built-in point light
    /// falls off as 1 / (1 + 25 (d/r)²), to nothing at its range; KSA's falls off as 1 / d², so near the face it
    /// burns the crown and loses the chin. Each lamp moves back along its line to the face, to where KSA's falloff
    /// has Unity's slope at the face, and takes the strength that gives Unity's light there. A ported lamp is KSP's
    /// colour × strength × LampGain (port_ksp_parts.py LAMP_GAIN, keep in step).</summary>
    private static void Lamps(double3 face, ref UboLightingData data)
    {
        const float LampGain = 0.15f;
        for (int i = 0; i < data.ForwardLightCount; i++)
        {
            var at = data.ForwardLightPositionRange[i];
            var to = new double3(at.X, at.Y, at.Z) - face;
            double d = Math.Max(to.Length(), 0.05), x = d / Math.Max(at.W, 1e-3);
            float unity = x >= 1 ? 0f : (float)(1 / (1 + 25 * x * x) * Math.Min(1, (1 - x) / 0.2));
            double back = (at.W * at.W + 25 * d * d) / (25 * d);
            var lamp = data.ForwardLightColorSpotOffset[i];
            float Light(float channel) => Ksa(channel / LampGain * unity) * (float)(back * back);
            data.ForwardLightPositionRange[i] = new float4(float3.Pack(face + to * (back / d)), (float)(3 * back));
            data.ForwardLightColorSpotOffset[i] = new float4(Light(lamp.X), Light(lamp.Y), Light(lamp.Z), lamp.W);
        }
    }

    /// <summary>KSP's ambient: its vacuum grey, 0.0597, towards the body's air colour as the air
    /// thickens (static pressure over sea level's), laid as six far lights along the axes: their light on a face sums
    /// to |x|+|y|+|z| of its normal, 1.5 on average.</summary>
    private static void Ambient(Vehicle? vehicle, ref UboLightingData data)
    {
        const float Vacuum = 0.0597f, Far = 100f;
        var colour = new float3(Vacuum);
        if (vehicle?.Parent is Celestial body && AirColours.TryGetValue(body.Id, out var air) && body.GetPhysicalAtmosphere() is { } atmosphere)
        {
            double sea = atmosphere.ComputePressureAtAltitude(0);
            float thick = sea > 0 ? (float)Math.Clamp(atmosphere.ComputePressureAtAltitude(vehicle.GetPositionCce().Length() - body.MeanRadius) / sea, 0, 1) : 0f;
            colour = colour + (air - colour) * thick;
        }
        float scale = Far * Far / 1.5f;
        var each = new float4(Ksa(colour.X) * scale, Ksa(colour.Y) * scale, Ksa(colour.Z) * scale, 1f);
        for (int axis = 0; axis < 6 && data.ForwardLightCount < UboLightingData.MAX_FORWARD_LIGHTS; axis++)
        {
            var where = new float3(axis / 2 == 0 ? 1 : 0, axis / 2 == 1 ? 1 : 0, axis / 2 == 2 ? 1 : 0) * (axis % 2 == 0 ? Far : -Far);
            int slot = data.ForwardLightCount++;
            data.ForwardLightPositionRange[slot] = new float4(where, 100 * Far);
            data.ForwardLightColorSpotOffset[slot] = each;
            data.ForwardLightDirectionSpotScale[slot] = new float4(0f, 0f, 1f, 0f);
        }
    }

    /// <summary>The ambient light under each body's air, from the player's export (menu/Icons/ksp_air.json); a body not
    /// there keeps the grey of space.</summary>
    private static readonly Dictionary<string, float3> AirColours = [];

    // Program.SetCameraUbo: the shaders read depth with the same near clip.
    private static void ClipUbo(IViewport viewport)
    {
        if (Nears.TryGetValue(viewport.GetCamera(), out float near)) CameraData()[viewport.ShaderSlot].NearPlane = near;
    }

    // SubmitFaceCamFillLights: KSA lights an EVA face from its camera; a cabin face has the cabin's own lights,
    // KSP's (port_ksp_parts.py interior(): the space's point lights, two from the sides in a Mk1-3).
    private static void Light()
    {
        if (!FlightHud.Covering) return;
        for (int slot = 0; slot < Page; slot++)
            if (View(slot) is { } view && !Cabin.Contains(view))
                Program.LightSystem.CreateLightInstance(KSA.Rendering.Lighting.Light.CreatePointLight(double3.Zero, 2.5f, new float3(1f, 0.95f, 0.85f), 2f), view);
    }

    private static void Show(IGameViewport view, bool inside)
    {
        view.SetVisible(true);
        view.SetInsideVehicle(inside);
        if (inside) Cabin.Add(view);
        else Cabin.Remove(view);
        if (Pixels > 0) Resize(view, Pixels * Super);
    }

    /// <summary>A face camera's picture to draw shrunk: through a linear sampler, else the game's own.</summary>
    internal static ImTextureRef Picture(IGameViewport view)
    {
        if (view.MainTarget?.ColorImage is not { } image) return view.ImGuiTexture;
        while (Retired.TryPeek(out var old) && Program.FrameNumber - old.Frame > 8) ImGuiBackend.Vulkan.RemoveTexture(Retired.Dequeue().Texture);
        if (Smooth.TryGetValue(view, out var had))
        {
            if (had.Generation == image.Generation) return had.Texture;
            Retired.Enqueue((had.Texture, Program.FrameNumber));
        }
        var texture = ImGuiBackend.Vulkan.AddTexture(Program.LinearClampedSampler, image.ImageView);
        Smooth[view] = (texture, image.Generation);
        return texture;
    }

    private static void Resize(IGameViewport view, int pixels)
    {
        if (view.Size.X == pixels && view.Size.Y == pixels) return;
        view.SetResizeAllowed(true);
        view.RequestResize(new int2(pixels));
        view.SetResizeAllowed(false);
    }

    private static void Stop(IGameViewport view)
    {
        Nears.Remove(view.BaseCamera);
        Faces.Remove(view.BaseCamera);
        Cabin.Remove(view);
        if (!view.Visible) return;
        view.SetVisible(false);
        view.SetInsideVehicle(false);
        if (view.BaseCamera.Following is not null) view.BaseCamera.Unfollow(changeControl: false);
    }

    /// <summary>A camera window made a portrait camera as Program makes its own: 128 px, vehicles and parts only, fixed.</summary>
    private static IGameViewport? Claim()
    {
        if (!ViewportRegistry.TryClaimSecondaryViewport(Holder, out var view)) return null;
        var self = Traverse.Create(view);
        self.Property(nameof(IViewport.Type)).SetValue(ViewportType.CharacterPortrait);
        self.Property(nameof(IViewport.OptionFlags)).SetValue(ViewportOptionFlags.RenderVehicles | ViewportOptionFlags.RenderPartModels);
        self.Property("LightMode").SetValue(ViewportPresets.LightModeFor(ViewportType.CharacterPortrait));
        view.RequestResize(new int2(128));
        view.SetResizeAllowed(false);
        view.SetCameraMode(CameraMode.Fixed);
        view.SetName("Portrait 3");
        return view;
    }
}
