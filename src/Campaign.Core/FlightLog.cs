namespace Campaign.Core;

/// <summary>One moment of a flight: when (universe seconds), how high over the body's mean radius, how fast over its ground.</summary>
public readonly record struct FlightPoint(double Seconds, double AltitudeMeters, double SpeedMetersPerSecond);

/// <summary>
/// A flight as it was flown, for its debrief: the records (highest, fastest, how far over the ground, where it
/// went) kept from every sample, and a trace of altitude and speed that never grows past
/// <see cref="MaxPoints"/>: when it is full every other point goes and the points are taken half as often, so a
/// ten-minute hop and a ten-day transfer both fill the same chart.
/// </summary>
public sealed class FlightLog(string vessel, double startSeconds)
{
    public const int MaxPoints = 240;
    private const double DegreesToRadians = Math.PI / 180;

    private readonly List<FlightPoint> points = [];
    private readonly List<string> bodies = [];
    private double spacing = 0.5;
    private FlightPoint last;
    private VesselConditions? before;
    private bool flown;

    public string Vessel { get; } = vessel;
    public double StartSeconds { get; } = startSeconds;
    public double EndSeconds { get; private set; } = startSeconds;
    public double DurationSeconds => EndSeconds - StartSeconds;

    public double ApexMeters { get; private set; }
    public string ApexBody { get; private set; } = "";
    public double ApexSeconds { get; private set; } = startSeconds;
    public double TopSpeed { get; private set; }
    /// <summary>The length of the track over the ground, each body's at its mean radius.</summary>
    public double GroundMeters { get; private set; }
    /// <summary>Times it came down to ground or water after being off it.</summary>
    public int Touchdowns { get; private set; }
    /// <summary>The bodies it was at, in the order it reached them.</summary>
    public IReadOnlyList<string> Bodies => bodies;
    /// <summary>The body it left from, for the chart's edge of the air.</summary>
    public BodyFacts Home { get; private set; }
    /// <summary>Whether it ever had something to steer it: a vessel that never had cannot lose control.</summary>
    public bool HadControl { get; set; }

    public void Add(double seconds, VesselConditions at, double speed)
    {
        if (!double.IsFinite(seconds) || !double.IsFinite(at.AltitudeMeters) || !double.IsFinite(speed) || seconds < EndSeconds) return;
        double altitude = Math.Max(at.AltitudeMeters, 0);
        if (bodies.Count == 0) Home = at.Body;
        if (bodies.Count == 0 || bodies[^1] != at.Body.Id) bodies.Add(at.Body.Id);
        if (altitude > ApexMeters || ApexBody.Length == 0) (ApexMeters, ApexBody, ApexSeconds) = (altitude, at.Body.Id, seconds);
        TopSpeed = Math.Max(TopSpeed, speed);
        if (before is { } was && was.Body.Id == at.Body.Id)
        {
            GroundMeters += Arc(was, at) * at.Body.RadiusMeters;
            if (was.Contact == Contact.None && at.Contact != Contact.None && flown) Touchdowns++;
        }
        flown |= at.Contact == Contact.None;
        before = at;
        EndSeconds = seconds;

        last = new(seconds, altitude, speed);
        if (points.Count > 0 && seconds - points[^1].Seconds < spacing) return;
        points.Add(last);
        if (points.Count <= MaxPoints) return;
        for (int i = points.Count - 2; i > 0; i -= 2) points.RemoveAt(i);
        spacing *= 2;
    }

    /// <summary>The trace, oldest first, ending at the last sample taken.</summary>
    public IReadOnlyList<FlightPoint> Trace() =>
        points.Count > 0 && last.Seconds > points[^1].Seconds ? [.. points, last] : points;

    // The angle between two places on a body, by the haversine: steady for the short steps of a flight.
    private static double Arc(VesselConditions a, VesselConditions b)
    {
        double lat1 = a.LatitudeDegrees * DegreesToRadians, lat2 = b.LatitudeDegrees * DegreesToRadians;
        double dLat = lat2 - lat1, dLon = (b.LongitudeDegrees - a.LongitudeDegrees) * DegreesToRadians;
        double h = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}
