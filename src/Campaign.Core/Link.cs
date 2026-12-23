namespace Campaign.Core;

public readonly record struct Vector3d(double X, double Y, double Z)
{
    public static Vector3d operator -(Vector3d a, Vector3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3d operator *(Vector3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public double LengthSquared => Dot(this, this);
    public double Length => Math.Sqrt(LengthSquared);
}

public readonly record struct Sphere(Vector3d Center, double Radius);

/// <summary>Whether the straight way between two places is open, with no body in it: the game's own test, brought by whoever asks.</summary>
public delegate bool Sight(Vector3d from, Vector3d to);

/// <summary>
/// A vessel's link at one instant: whether anything is in the way, and how far its receiver is. The receiver is
/// the home body, or a relay whose relay antenna has <c>PeerPower</c> and whose own way home keeps <c>Upstream</c>
/// of the signal.
/// </summary>
public readonly record struct LinkState(bool LineOfSight, double DistanceMeters, double PeerPower = 0, double Upstream = 1)
{
    public bool ViaRelay => PeerPower > 0;
    /// <summary>Unobstructed and at zero distance: every transmitter is in range.</summary>
    public static LinkState Clear => new(true, 0);
    public static LinkState Blocked => new(false, double.PositiveInfinity);
}

/// <summary>What a vessel's antennas achieve over a link: why not, or how far, how strong and how fast.</summary>
public readonly record struct LinkQuality(TransmissionStatus Status, double MaxRangeMeters, double Strength, double MbPerSecond)
{
    public bool Connected => Status == TransmissionStatus.Sending;
}

/// <summary>
/// The link model, the game's own signal rules with what data needs on top. A vessel reaches as far as its
/// strongest antenna alone (antennas do not add up); two ends are in range within the root of their powers'
/// product, and in sight when no body stands between them. On top: signal strength, which falls with distance and
/// sets the data rate. The home end is the home body's station, or its whole surface where it has none; relays
/// are <see cref="RelayRules"/>'s.
/// </summary>
public static class LinkRules
{
    /// <summary>The power a set of antennas links with: that of the strongest.</summary>
    public static double Strongest(IEnumerable<TransmitterDefinition> antennas)
    {
        double strongest = 0;
        foreach (var antenna in antennas) strongest = Math.Max(strongest, antenna.AntennaPower);
        return strongest;
    }

    /// <summary>How far two ends of these powers reach each other (CommNet's range model).</summary>
    public static double Range(LinkSettings settings, double power, double peerPower) =>
        Math.Sqrt(power * peerPower) * settings.RangeScale;

    /// <summary>How far antennas of this power reach the receiver of a link.</summary>
    public static double Range(LinkSettings settings, double power, LinkState link) =>
        Range(settings, power, link.ViaRelay ? link.PeerPower : settings.HomeAntennaPower);

    /// <summary>Range of a set of antennas to the home body.</summary>
    public static double MaxRangeMeters(LinkSettings settings, IReadOnlyCollection<TransmitterDefinition> antennas) =>
        Range(settings, Strongest(antennas), settings.HomeAntennaPower);

    /// <summary>What is left of the signal at the home end of a link, for antennas of this power: 0 when not connected.</summary>
    public static double Strength(LinkSettings settings, double power, LinkState link) =>
        link.LineOfSight ? Strength(link.DistanceMeters, Range(settings, power, link)) * link.Upstream : 0;

    /// <summary>Signal strength from 1 next to the receiver down to 0 at maximum range.</summary>
    public static double Strength(double distanceMeters, double maxRangeMeters)
    {
        if (!(maxRangeMeters > 0)) return 0;
        double x = Math.Clamp(1 - distanceMeters / maxRangeMeters, 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>
    /// What the given switched-on antennas achieve together. They reach as far as the strongest; the rate is the
    /// geometric mean of their rates (adding a slow antenna to a fast one does not help), reduced by signal strength.
    /// <c>Sending</c> means connected; whether anything is actually sent is up to the caller.
    /// </summary>
    public static LinkQuality Quality(LinkSettings settings, IReadOnlyCollection<TransmitterDefinition> antennas, LinkState link)
    {
        if (antennas.Count == 0) return new(TransmissionStatus.Disabled, 0, 0, 0);
        double power = Strongest(antennas), range = Range(settings, power, link);
        if (!link.LineOfSight) return new(TransmissionStatus.NoLink, range, 0, 0);
        double strength = Strength(settings, power, link);
        if (link.DistanceMeters > range || strength <= 0) return new(TransmissionStatus.OutOfRange, range, 0, 0);
        double meanRate = Math.Exp(antennas.Sum(a => Math.Log(a.MbPerSecond)) / antennas.Count);
        return new(TransmissionStatus.Sending, range, strength, meanRate * Math.Pow(strength, settings.SignalExponent));
    }

    /// <param name="vessel">Vessel position.</param>
    /// <param name="home">The home body.</param>
    /// <param name="open">The view past every body that could be in the way, the home one included.</param>
    /// <param name="station">Where on the home body its one station is; without one, the body receives anywhere on its surface.</param>
    public static LinkState Evaluate(Vector3d vessel, Sphere home, Sight open, Vector3d? station = null)
    {
        Vector3d end;
        double distance;
        if (station is { } at) (end, distance) = (at, (at - vessel).Length);
        else
        {
            var toHome = home.Center - vessel;
            double centerDistance = toHome.Length;
            distance = Math.Max(0, centerDistance - home.Radius);
            if (centerDistance <= home.Radius) return new(true, 0); // On or inside the receiver sphere.
            // The path ends where it meets the home surface, so the home body never hides itself.
            end = vessel + toHome * (distance / centerDistance);
        }
        return new(open(vessel, end), distance);
    }
}
