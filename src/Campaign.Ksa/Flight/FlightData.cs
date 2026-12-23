using Brutal.Numerics;
using KSA;

namespace Campaign.Ksa.Flight;

/// <summary>
/// What KSP's flight UI shows, read from KSA's controlled vehicle once a frame: directions in the vehicle's helm frame
/// (KSA: +X forward, +Y right, +Z down, as its own navball's Helm2Screen), speeds as KSP's speed display modes,
/// altitudes, throttle, G load, the stages left (KSA's sequences), the crew aboard.
/// </summary>
internal sealed class FlightData
{
    internal enum SpeedMode { Orbit, Surface, Target }

    internal Vehicle Vehicle = null!;
    /// <summary>The horizon frame's east, north and up in the helm frame (KSP's navball turns with them).</summary>
    internal double3 East, North, Up;
    /// <summary>Directions in the helm frame, or zero when there is none.</summary>
    internal double3 Prograde, Normal, RadialOut, TargetDir;
    internal double Speed, Altitude, Radar, VerticalSpeed, Throttle, Gees, Heading;
    /// <summary>The air's density over the body's at sea level, at most 1, as KSP's atmosphere gauge shows it.</summary>
    internal double Atmosphere;
    /// <summary>The controls held now, -1 to 1 (pitch up, yaw and roll right positive).</summary>
    internal double Pitch, Yaw, Roll;
    /// <summary>KSA's steering keys held (ThrusterMapFlags); 0 when idle.</summary>
    internal ThrusterMapFlags Keys;
    internal bool HasTarget, Landed;

    /// <summary>The vehicle's state this frame, or null outside flight.</summary>
    internal static FlightData? Read(FlightData into, SpeedMode mode)
    {
        if (Program.ControlledVehicle is not { } v || Program.IsEditorOpen) return null;
        ref readonly StateVectors sv = ref v.Orbit.StateVectors;
        double3 r = sv.PositionCci, vel = sv.VelocityCci;
        doubleQuat cci2Helm = v.GetHelm2Cci().Inverse();
        into.Vehicle = v;
        if (VehicleReferenceFrameEx.GetEnu2Cci(r) is { } enu2Cci)
        {
            doubleQuat enu2Helm = doubleQuat.Concatenate(enu2Cci, cci2Helm);
            into.East = double3.UnitX.Transform(enu2Helm);
            into.North = double3.UnitY.Transform(enu2Helm);
            into.Up = double3.UnitZ.Transform(enu2Helm);
        }
        double3 surface = vel - double3.Cross(v.Parent.GetAngularVelocityCci(), r);
        NavigationTarget? target = v.Target is null ? null : NavigationTarget.Create(v.Target, v.TargetPart, v.Parent, sv.StateTime);
        into.HasTarget = target.HasValue;
        double3 shown = mode switch
        {
            SpeedMode.Surface => surface,
            SpeedMode.Target when target is { } t => vel - t.VelocityCci,
            _ => vel,
        };
        into.Speed = shown.Length();
        into.Prograde = Helm(shown, cci2Helm);
        // Radial out: up, less its part along the velocity. Normal: the orbit's own, r x v.
        double3 up = r.Normalized();
        double3 radial = up - vel.Normalized() * double3.Dot(up, vel.Normalized());
        into.RadialOut = Helm(radial, cci2Helm);
        into.Normal = Helm(double3.Cross(r, vel), cci2Helm);
        into.TargetDir = target is { } to ? Helm(to.PositionCci - r, cci2Helm) : double3.Zero;
        into.Altitude = v.GetBarometricAltitude();
        into.Radar = v.GetRadarAltitude();
        into.VerticalSpeed = double3.Dot(vel, up);
        into.Throttle = v.GetManualThrottle();
        into.Gees = v.AccelerationBody.Length() / 9.80665;
        // The heading: where the nose points along the horizon, clockwise from north.
        double3 nose = new(into.East.X, into.North.X, into.Up.X);
        into.Heading = (Math.Atan2(nose.X, nose.Y) * 180 / Math.PI + 360) % 360;
        if (v.Parent.GetPhysicalAtmosphere() is { } air)
        {
            double sl = air.ComputeDensityAtAltitude(0);
            into.Atmosphere = sl > 0 ? Math.Clamp(air.ComputeDensityAtAltitude(into.Altitude) / sl, 0, 1) : 0;
        }
        else into.Atmosphere = 0;
        into.Keys = v.GetThrusterFlags();
        into.Pitch = Axis(into.Keys, ThrusterMapFlags.PitchUp, ThrusterMapFlags.PitchDown);
        into.Yaw = Axis(into.Keys, ThrusterMapFlags.YawRight, ThrusterMapFlags.YawLeft);
        into.Roll = Axis(into.Keys, ThrusterMapFlags.RollRight, ThrusterMapFlags.RollLeft);
        into.Landed = v.Situation is Situation.Landed or Situation.Rolling or Situation.Floating or Situation.Bottomed;
        return into;
    }

    private static double Axis(ThrusterMapFlags keys, ThrusterMapFlags plus, ThrusterMapFlags minus) =>
        ((keys & plus) != 0 ? 1 : 0) - ((keys & minus) != 0 ? 1 : 0);

    private static double3 Helm(double3 cci, doubleQuat cci2Helm)
    {
        double length = cci.Length();
        return length > 1e-9 ? (cci / length).Transform(cci2Helm) : double3.Zero;
    }
}
