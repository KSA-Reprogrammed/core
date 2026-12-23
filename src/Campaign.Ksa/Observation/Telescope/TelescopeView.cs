using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Observation.Telescope;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Observation.Telescope;

/// <summary>
/// Looking through a telescope: the game's own camera moves to the front of the telescope part
/// and looks along its axis, turned by the servo, at Tarsier's zoom steps; a round field with the targets marked,
/// the sky targets (galaxies) drawn where they are, and a panel to zoom, aim, point the vessel and take the picture.
/// The game's own UI is off meanwhile (its UI toggle brings it back); all of it is drawn before ImGui renders.
/// No camera of its own, nothing at all while closed.
/// </summary>
internal static class TelescopeView
{
    private static Vehicle? vessel;
    private static Part? part;
    private static PartKey key;
    private static TelescopeDefinition? scope;
    private static int zoom;
    private static double servoX, servoY;
    private static bool locked, tracking;
    private static string? selected;
    private static string said = "";
    private static double3 eye, axis, forward, up, right;
    private static double nextAim;
    private static readonly List<Sighting> Sights = [];
    private static bool hidUi, uiWas;
    private static FlightComputerRollMode? rollWas;

    internal static bool Active => vessel is not null;
    internal static int Zoom => zoom;
    internal static double FovDeg => Optics.FovDeg(zoom);
    internal static IReadOnlyList<Sighting> Sightings => Sights;
    internal static Vehicle? Vessel => vessel;
    internal static string? Selected { get => selected; set => selected = value; }
    internal static string Said => said;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        Sky.Load(modDirectory);
        if (AccessTools.Method(typeof(Camera), nameof(Camera.OnFrame)) is { } frame)
            harmony.Patch(frame, prefix: new HarmonyMethod(typeof(TelescopeView), nameof(Steer)) { priority = Priority.Last });
        // Before ImGui renders, whatever the game's UI toggle: the sky targets and the shutter run there.
        if (AccessTools.Method(typeof(Program), "OnDrawUiConsole") is { } console)
            harmony.Patch(console, prefix: new HarmonyMethod(typeof(TelescopeView), nameof(Overlay)));
    }

    /// <summary>The telescopes of a vessel: part, campaign key, definition.</summary>
    internal static IEnumerable<(EquipmentPart Part, TelescopeDefinition Scope)> Scopes(Vehicle of)
    {
        if (CampaignRuntime.State is not { } state || !EquipmentIndex.ByVessel.TryGetValue(of, out var parts)) yield break;
        foreach (var p in parts)
            if (state.Equipment.TryGetValue(p.Key, out var e) && CampaignRuntime.Content.TryEquipment(e.PartId, out var d) && d.Telescope is { } t)
                yield return (p, t);
    }

    internal static void Open(Vehicle of, EquipmentPart p, TelescopeDefinition t)
    {
        (vessel, part, key, scope) = (of, p.Part, p.Key, t);
        zoom = Math.Clamp(zoom, Optics.MinZoom, t.MaxZoom);
        (servoX, servoY, locked, tracking, said) = (0, 0, false, false, "");
        // The game's own UI goes while looking through (as its UI toggle does); the view, its marks and panel stay.
        if (!hidUi) (hidUi, uiWas) = (true, Program.DrawUI);
        Program.DrawUI = false;
        if (Program.GetCameraMode() == CameraMode.Map) Program.SetCameraMode(CameraMode.Orbit);
        Log.Info($"telescope: open on {of.Id}, zoom {zoom} of {t.MaxZoom}");
    }

    internal static void Close()
    {
        if (vessel is null) return;
        Tracking = false;
        vessel = null;
        part = null;
        Program.GetMainCamera()?.SetFieldOfView(GameSettings.Current.FieldOfView);
        if (hidUi) Program.DrawUI = uiWas;
        hidUi = false;
    }

    internal static void ZoomBy(int steps) { if (scope is { } t) zoom = Math.Clamp(zoom + steps, Optics.MinZoom, t.MaxZoom); }

    internal static void Nudge(double dx, double dy)
    {
        locked = false;
        servoX = Math.Clamp(servoX + dx, -Optics.ServoDeg, Optics.ServoDeg);
        servoY = Math.Clamp(servoY + dy, -Optics.ServoDeg, Optics.ServoDeg);
    }

    internal static void Centre() => (servoX, servoY, locked) = (0, 0, false);
    internal static bool Locked { get => locked; set => locked = value; }
    internal static bool Tracking
    {
        get => tracking;
        set
        {
            // The flight computer keeps the roll it had once pointing stops (it holds the attitude it was given).
            if (tracking && !value && vessel is { } v && rollWas is { } roll) CampaignRuntime.Enqueue(s => { v.FlightComputer.RollMode = roll; return new(s, null); });
            if (!value) rollWas = null;
            tracking = value;
            nextAim = 0;
        }
    }

    /// <summary>Where the telescope is and looks, from its part; false once the vessel or part is gone.</summary>
    private static bool Pose()
    {
        if (vessel is not { IsDisposed: false } v || part is not { } p || scope is not { } t || !v.Parts.Parts.Contains(p)) return false;
        doubleQuat partToEcl = doubleQuat.Concatenate(p.Asmb2VehicleAsmb, v.Body2Cce);
        axis = new double3(t.Axis[0], t.Axis[1], t.Axis[2]).Normalized().Transform(partToEcl);
        // Up: the part's axis least along the telescope's, turned with it.
        double3 local = Math.Abs(t.Axis[2]) < 0.9 ? double3.UnitZ : double3.UnitX;
        double3 across = local.Transform(partToEcl);
        double3 u0 = (across - axis * double3.Dot(across, axis)).Normalized();
        double3 r0 = double3.Cross(axis, u0).Normalized();
        var (min, max) = p.BoundingBoxVehicleAsmb;
        eye = v.GetPositionEcl() + (p.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(v.Body2Cce) + axis * ((max - min).Length() + 1);
        if (locked && selected is not null && Sights.FirstOrDefault(s => s.Id == selected) is { Id: not null } aim)
        {
            // The servo follows the target picked, as far as it turns.
            servoX = Math.Clamp(Math.Atan2(double3.Dot(aim.Direction, r0), double3.Dot(aim.Direction, axis)) * 180 / Math.PI, -Optics.ServoDeg, Optics.ServoDeg);
            servoY = Math.Clamp(Math.Atan2(double3.Dot(aim.Direction, u0), double3.Dot(aim.Direction, axis)) * 180 / Math.PI, -Optics.ServoDeg, Optics.ServoDeg);
        }
        forward = (axis + r0 * Math.Tan(servoX * Math.PI / 180) + u0 * Math.Tan(servoY * Math.PI / 180)).Normalized();
        right = double3.Cross(forward, u0).Normalized();
        up = double3.Cross(right, forward).Normalized();
        return true;
    }

    /// <summary>Camera.OnFrame: after the game placed the camera, before the picture is made from it.</summary>
    private static void Steer(Camera __instance)
    {
        if (vessel is null || !ViewportRegistry.IsMainCamera(__instance)) return;
        try
        {
            if (!Pose()) { Close(); return; }
            __instance.PositionEcl = eye;
            __instance.LocalRotation = Camera.LookAtRotation(forward, up);
            if (Math.Abs(__instance.GetFieldOfView() - FovDeg) > FovDeg * 1e-4) __instance.SetFieldOfView((float)FovDeg);
            Sky.Look(eye, forward, FovDeg, vessel.Parent, Sights);
            if (tracking && Universe.GetElapsedSeconds() >= nextAim)
            {
                // At the safe point after a step, as a player command: a flight computer set now would be overwritten
                // by the solve in flight (Vehicle copies the solver's flight computer back when results apply).
                CampaignRuntime.Enqueue(s => { PointVessel(); return new(s, null); });
                nextAim = Universe.GetElapsedSeconds() + 0.5;
            }
        }
        catch (Exception e) { Log.Error("telescope: " + e); Close(); }
    }

    /// <summary>
    /// Turns the vessel so the telescope's axis is on the target picked: the flight computer holds a custom attitude
    /// in the ecliptic frame, the smallest turn from where the vessel is now (it keeps its roll).
    /// </summary>
    internal static void PointVessel()
    {
        if (vessel is not { } v || Turn() is not { } turn) return;
        var fc = v.FlightComputer;
        doubleQuat ctrlToEcl = doubleQuat.Concatenate(doubleQuat.Concatenate(fc.Ctrl2Asmb, v.Body2Cce), turn);
        doubleQuat frameToCci = VehicleReferenceFrameEx.GetEclBody2Cci(((Celestial)v.Parent).GetCce2Cci());
        doubleQuat ctrlToCci = doubleQuat.Concatenate(ctrlToEcl, ((Celestial)v.Parent).GetCce2Cci());
        doubleQuat inFrame = doubleQuat.Concatenate(ctrlToCci, doubleQuat.Inverse(frameToCci));
        // The roll held too: with it free ("any") the computer lines up its own forward axis only, and a telescope
        // looking off that axis would miss by the roll left over.
        rollWas ??= fc.RollMode;
        fc.RollMode = FlightComputerRollMode.Up;
        fc.AttitudeFrame = VehicleReferenceFrame.EclBody;
        fc.CustomAttitudeTarget = VehicleReferenceFrame.EclBody.QuaternionToEulerAngles(inFrame);
        fc.TrackTarget(FlightComputerAttitudeTrackTarget.Custom);
    }

    /// <summary>The smallest turn (ecliptic frame) that puts the telescope's axis on the target picked; null without one.</summary>
    internal static doubleQuat? Turn()
    {
        if (Sights.FirstOrDefault(s => s.Id == selected) is not { Id: not null } aim) return null;
        double3 turnAxis = double3.Cross(axis, aim.Direction);
        return turnAxis.Length() < 1e-12 ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(turnAxis.Normalized(), Sky.Angle(axis, aim.Direction));
    }

    /// <summary>Takes the picture: the science files now, the picture itself over the next frames (<see cref="Gallery"/>).</summary>
    internal static void Capture()
    {
        if (vessel is not { } v || scope is null || Gallery.Busy) return;
        var conditions = ConditionsMonitor.Now(v);
        var content = CampaignRuntime.Content;
        var situation = Situations.Classify(content.Body(conditions.Body.Id), conditions);
        var counted = Sights.Where(s => s.Counts).Select(s => new Seen(s.Id, s.Sky)).ToList();
        var parts = EquipmentIndex.ByVessel.TryGetValue(v, out var ps) ? ps.Select(x => x.Key).ToList() : [key];
        string body = conditions.Body.Id, names = string.Join(", ", Sights.Where(s => s.Counts).Select(s => s.Title));
        PartKey scopeKey = key;
        said = counted.Count == 0 ? "Nothing in the picture: a target must fill 5 % of the view." : $"Picture of {names}.";
        if (counted.Count > 0)
            CampaignRuntime.Enqueue(s =>
            {
                var outcome = TelescopeRules.Capture(s, content, parts, scopeKey, body, situation, counted);
                said = outcome.Error is { } error ? $"Picture of {names}. {error}" : $"Picture of {names}: data stored.";
                return outcome;
            });
        Map(v);
        Gallery.Take(new Gallery.Shot("", Sights.FirstOrDefault(s => s.Counts).Id ?? "", names, v.Id, body, Universe.GetElapsedSeconds(), zoom,
            FovDeg, [.. counted.Select(c => Optics.Subject(Optics.Experiment, body, situation, c.Target).ToString())]));
    }

    /// <summary>
    /// A picture of a body maps the lit ground it shows, where a pixel is at most one map cell: VisualLo in the shared
    /// knowledge (Campaign.Core's Knowledge). Rays across the round field find what each part of the picture shows (the
    /// nearest body, so a nearer one hides what is behind it, the vessel's own body included), each mapping the
    /// ground around it: a disc half in view maps that half. Only at the moment a picture is taken.
    /// </summary>
    private static void Map(Vehicle v)
    {
        Mapped = "";
        if (CampaignRuntime.State?.Knowledge is not { } knowledge || Universe.CurrentSystem is not { } system) return;
        double half = Math.Tan(FovDeg / 2 * Math.PI / 180);
        var seen = new List<(Celestial Body, double3 Centre, Core.Observation.Cap? Light, bool Maps, int Cells)>();
        foreach (var body in system.All.OfType<Celestial>())
        {
            double3 to = body.GetPositionEcl() - eye;
            double distance = to.Length();
            if (distance <= body.MeanRadius) continue;
            double off = Sky.Angle(forward, to / distance), radius = Math.Asin(body.MeanRadius / distance);
            if (off - radius > Math.Atan(half * Math.Sqrt(2))) continue;
            // A star or the vessel's own body only hides what is behind it.
            var star = Universe.BrightestStar(body.GetPositionEcl());
            bool maps = !ReferenceEquals(star, body) && !ReferenceEquals(body, v.Parent);
            Core.Observation.Cap? light = star is not null && maps ? CapAt(body, (star.GetPositionEcl() - body.GetPositionEcl()).Normalized(), 90) : null;
            seen.Add((body, body.GetPositionEcl(), light, maps, 0));
        }
        if (seen.Count == 0) return;
        for (int i = 0; i < MapRays; i++)
            for (int j = 0; j < MapRays; j++)
            {
                double x = (i + 0.5) / MapRays * 2 - 1, y = (j + 0.5) / MapRays * 2 - 1;
                if (x * x + y * y > 1) continue;
                double3 ray = (forward + right * (x * half) + up * (y * half)).Normalized();
                int nearest = -1;
                double at = double.MaxValue;
                for (int k = 0; k < seen.Count; k++)
                {
                    double3 c = seen[k].Centre - eye;
                    double along = double3.Dot(c, ray), r = seen[k].Body.MeanRadius, miss2 = c.LengthSquared() - along * along;
                    if (along <= 0 || miss2 > r * r) continue;
                    double t = along - Math.Sqrt(r * r - miss2);
                    if (t < at) { at = t; nearest = k; }
                }
                if (nearest < 0) continue;
                var (body, centre, light, maps, cells) = seen[nearest];
                if (!maps || Optics.PixelMetres(at, FovDeg) > Core.Observation.Knowledge.CellMetres(body.MeanRadius)) continue;
                double3 normal = (eye + ray * at - centre) / body.MeanRadius;
                // The ground between this ray and the next, wider where it is seen aslant.
                double across = at * 2 * half / MapRays / Math.Max(0.2, -double3.Dot(ray, normal));
                var patch = CapAt(body, normal, across / body.MeanRadius * 180 / Math.PI * 0.75);
                seen[nearest] = (body, centre, light, maps, cells + knowledge.Cover(body.Id, Core.Observation.DataKind.VisualLo, patch, light));
            }
        Mapped = string.Join(", ", seen.Where(s => s.Cells > 0).Select(s => $"{s.Body.Id} +{s.Cells} cells"));
    }

    /// <summary>Rays across the field, each way, when a picture maps the ground (<see cref="Map"/>).</summary>
    private const int MapRays = 64;

    /// <summary>What the last picture mapped, such as "Luna +5120 cells"; empty when nothing.</summary>
    internal static string Mapped { get; private set; } = "";

    private static Core.Observation.Cap CapAt(Celestial body, double3 dirFromCentre, double radiusDeg)
    {
        double3 cce = dirFromCentre.Normalized() * body.MeanRadius;
        return new(body.GetLatitudeFromCce(cce), body.GetLongitudeFromCce(cce), radiusDeg);
    }

    /// <summary>Before ImGui renders: the sky targets in the view, then the round field and the marks over it.</summary>
    private static bool Overlay()
    {
        try
        {
            Gallery.Tick();
            if (vessel is null || Program.MainViewport is not { } viewport) return !Gallery.Busy;
            var list = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
            float2 origin = viewport.Position, size = new(viewport.Size.X, viewport.Size.Y);
            float2 centre = origin + size / 2;
            float half = size.Y / 2;
            double tanHalf = Math.Tan(FovDeg / 2 * Math.PI / 180);
            float2? Screen(double3 dir)
            {
                double z = double3.Dot(dir, forward);
                if (z <= 0) return null;
                return centre + new float2((float)(double3.Dot(dir, right) / z / tanHalf * half), (float)(-double3.Dot(dir, up) / z / tanHalf * half));
            }
            foreach (var s in Sights)
            {
                if (!s.Sky || s.Hidden || s.OffDeg > FovDeg * 2 || Screen(s.Direction) is not { } at) continue;
                if (Sky.Targets.FirstOrDefault(t => t.Id == s.Id) is not { } target || Sky.Picture(target) is not { } picture) continue;
                float w = (float)(Math.Tan(target.RadiusDeg * Math.PI / 180) / tanHalf * half), h = w * 0.75f;
                list.AddImage(picture.Handle, at - new float2(w, h), at + new float2(w, h));
            }
            // While a picture is taken: the view alone, not even the console's lines.
            if (Gallery.Busy) return false;
            Marks(list, centre, half * 0.96f, size, Screen);
            if (!ImGui.GetIO().WantCaptureMouse && ImGui.GetIO().MouseWheel is var wheel && wheel != 0) ZoomBy(wheel > 0 ? 1 : -1);
            TelescopePanel.Draw();
        }
        catch (Exception e) { Log.Error("telescope overlay: " + e); Close(); }
        return true;
    }

    private static void Marks(ImDrawListPtr list, float2 centre, float radius, float2 size, Func<double3, float2?> screen)
    {
        // The field: black beyond the circle, to the corners, in quads round it.
        float corner = (size / 2).Length() + 2;
        const int Pieces = 128;
        for (int i = 0; i < Pieces; i++)
        {
            float a0 = i * MathF.Tau / Pieces, a1 = (i + 1) * MathF.Tau / Pieces;
            var d0 = new float2(MathF.Cos(a0), MathF.Sin(a0));
            var d1 = new float2(MathF.Cos(a1), MathF.Sin(a1));
            list.AddQuadFilled(centre + d0 * radius, centre + d0 * corner, centre + d1 * corner, centre + d1 * radius, 0xFF000000);
        }
        list.AddCircle(centre, radius, 0x60FFFFFF, 256, 1.5f);
        uint ink = 0xA0FFFFFF;
        float g = radius * 0.04f, l = radius * 0.12f;
        list.AddLine(centre + new float2(g, 0), centre + new float2(g + l, 0), ink, 1);
        list.AddLine(centre - new float2(g, 0), centre - new float2(g + l, 0), ink, 1);
        list.AddLine(centre + new float2(0, g), centre + new float2(0, g + l), ink, 1);
        list.AddLine(centre - new float2(0, g), centre - new float2(0, g + l), ink, 1);
        foreach (var s in Sights)
        {
            bool picked = s.Id == selected;
            if (s.OffDeg > FovDeg * 0.75 && !picked) continue;
            uint colour = s.Counts ? 0xFF6CE07A : s.Hidden ? 0x80A0A0A0 : 0xFFE0C070;
            if (screen(s.Direction) is { } at && (at - centre).Length() < radius)
            {
                float r = MathF.Max(8, (float)(Math.Tan(Math.Atan(s.Radius / s.Distance)) / Math.Tan(FovDeg / 2 * Math.PI / 180) * size.Y / 2));
                if (r < radius * 0.9f)
                {
                    float k = r * 0.35f + 4;
                    foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                    {
                        var c = at + new float2(sx * (r + 3), sy * (r + 3));
                        list.AddLine(c, c - new float2(sx * k, 0), colour, picked ? 2 : 1);
                        list.AddLine(c, c - new float2(0, sy * k), colour, picked ? 2 : 1);
                    }
                }
                list.AddText(at + new float2(MathF.Min(r, radius * 0.4f) + 8, -8), colour, s.Title);
            }
            else if (picked)
            {
                // Off the field: an arrow on its rim toward the target, with how far it is.
                double3 d = s.Direction - forward * double3.Dot(s.Direction, forward);
                var way = new float2((float)double3.Dot(d, right), (float)-double3.Dot(d, up));
                if (way.Length() < 1e-9f) continue;
                way /= way.Length();
                var tip = centre + way * (radius - 6);
                var side = new float2(-way.Y, way.X) * 9;
                list.AddTriangleFilled(tip, tip - way * 16 + side, tip - way * 16 - side, colour);
                list.AddText(tip - way * 34 - new float2(20, 8), colour, $"{s.Title} {Angle(s.OffDeg)}");
            }
        }
    }

    internal static string Angle(double deg) => deg >= 1 ? $"{deg:0.#}°" : deg >= 1 / 60.0 ? $"{deg * 60:0.#}′" : $"{deg * 3600:0.#}″";
}
