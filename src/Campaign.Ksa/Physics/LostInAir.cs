using KSA;

namespace Campaign.Ksa;

/// <summary>
/// KSP's rule for vessels left behind in the air: one that is not the vessel flown, neither landed
/// nor afloat, in air over 1 kPa and farther than 25 km from the vessel flown (KSP's packing range in flight) is
/// destroyed with its crew. KSA would otherwise fly each spent stage down through the air step by step, at any warp.
/// Only while a vessel is flown: KSP checks from its flight physics. Main thread, after each simulation step.
/// </summary>
internal static class LostInAir
{
    private const double Pascals = 1000, Range = 25000;
    private static readonly List<(Vehicle Vehicle, double Pascals)> Lost = [];

    internal static void Tick()
    {
        if (Universe.CurrentSystem is not { } system || Program.ControlledVehicle is not { } flown) return;
        var from = flown.GetPositionEcl();
        foreach (var body in system.All.AsSpan())
        {
            if (body is not Vehicle vehicle || vehicle == flown || vehicle.IsDisposed || vehicle.Situation.HasAnyContact()
                || (vehicle.GetPositionEcl() - from).LengthSquared() <= Range * Range || vehicle.Parent.GetPhysicalAtmosphere() is not { } air) continue;
            double altitude = vehicle.GetBarometricAltitude();
            if (altitude >= air.Height) continue;
            double pressure = air.ComputePressureAtAltitude(Math.Max(altitude, 0));
            if (pressure > Pascals) Lost.Add((vehicle, pressure));
        }
        foreach (var (vehicle, pressure) in Lost)
        {
            Log.Info($"{vehicle.Id} was left behind in air at {pressure / 1000:F1} kPa and was destroyed.");
            Universe.DestroyVehicle(vehicle, CrewDisposition.Kill);
        }
        Lost.Clear();
    }
}
