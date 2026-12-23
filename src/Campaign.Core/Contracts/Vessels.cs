using System.Collections.Frozen;

namespace Campaign.Core.Contracts;

/// <summary>Tags for what a vessel is fitted with, besides part ids, as the game side counts them.</summary>
public static class Fitting
{
    /// <summary>Docking ports, the free ones (nothing docked to them) and the docked ones.</summary>
    public const string Ports = "@ports", FreePorts = "@ports-free", DockedPorts = "@ports-docked";
    /// <summary>What makes electricity: solar panels and generators.</summary>
    public const string Power = "@power";
    public const string Wheels = "@wheels";

    public static readonly IReadOnlyDictionary<string, int> None = FrozenDictionary<string, int>.Empty;
    public static readonly IReadOnlyDictionary<string, Stock> NoStock = FrozenDictionary<string, Stock>.Empty;
}

/// <summary>What a vessel is. KSP has the player set it; here it is told from the vessel (<see cref="VesselKinds"/>).</summary>
public enum VesselKind { Rover, Station, Base }

public static class VesselKinds
{
    /// <summary>
    /// A rover stands on wheels (three or more) on the ground; a station orbits with a docking port and room for crew;
    /// a base stands on the ground with room for crew and its own power, and is no rover.
    /// </summary>
    public static bool IsA(this Sighting v, VesselKind kind) => kind switch
    {
        VesselKind.Rover => v.Situation == FlightSituation.Landed && v.Count(Fitting.Wheels) >= 3,
        VesselKind.Station => v.Situation == FlightSituation.Orbiting && v.Count(Fitting.Ports) > 0 && v.CrewCapacity > 0,
        VesselKind.Base => v.Situation == FlightSituation.Landed && v.CrewCapacity > 0 && v.Count(Fitting.Power) > 0 && v.Count(Fitting.Wheels) < 3,
        _ => false
    };

    public static string Describe(VesselKind kind) => kind switch
    {
        VesselKind.Rover => "A rover: on the ground, on three wheels or more",
        VesselKind.Station => "A station: in orbit, with a docking port and room for crew",
        _ => "A base: on the ground, with room for crew and power of its own"
    };
}

/// <summary>
/// The vessel a contract is about, picked from those flying when it is taken: of a kind, at a body ("@home", or the
/// contract's own body with "@contract"), in a situation, among those remembered under a name (<see cref="SameVessel.Define"/>),
/// with so much crew or spare room, a free docking port, short of any of <c>Short</c> (under <see cref="Full"/> of its room
/// for it), with less room than <c>Under</c> says for each resource named.
/// </summary>
public sealed record VesselQuery(VesselKind? Kind = null, string? Body = null, FlightSituation? Situation = null, string? From = null,
    int? MinCrew = null, int? MaxCrew = null, int? MaxSpareSeats = null, bool FreePort = false,
    IReadOnlyList<string>? Short = null, IReadOnlyDictionary<string, double>? Under = null)
{
    public const string ContractBody = "@contract";
    /// <summary>Below this share of its room, a vessel is short of a resource.</summary>
    public const double Full = 0.89;

    public bool Matches(Sighting v, ContractBook book, string home, string? contractBody)
    {
        string? body = Body == ContractBody ? contractBody : Body;
        if (body is not null && (body == Scene.HomeToken ? home : body) != v.Body) return false;
        if (Kind is { } kind && !v.IsA(kind)) return false;
        if (Situation is { } situation && v.Situation != situation) return false;
        if (From is not null && !(book.Defined.GetValueOrDefault(From)?.Any(v.Is) ?? false)) return false;
        if (v.Crew < (MinCrew ?? 0) || v.Crew > (MaxCrew ?? int.MaxValue) || v.CrewCapacity - v.Crew > (MaxSpareSeats ?? int.MaxValue)) return false;
        if (FreePort && v.Count(Fitting.FreePorts) == 0) return false;
        if (Short is { Count: > 0 } shortOf && !shortOf.Any(r => v.Resources.TryGetValue(r, out var s) && s.Capacity > 0 && s.Amount < Full * s.Capacity))
            return false;
        return Under is null || Under.All(u => v.Resources.GetValueOrDefault(u.Key).Capacity < u.Value);
    }

    public IEnumerable<string> Problems()
    {
        if (Kind is { } k && !Enum.IsDefined(k) || Situation is { } s && !Enum.IsDefined(s)) yield return "A vessel query names a kind or situation that does not exist.";
    }
}

/// <summary>
/// A place a contract sends to, fixed when it is taken: on its body (none: the contract's, or the target's), at the
/// target vessel (<c>AtTarget</c>), within <c>MinMeters</c> to <c>MaxMeters</c> of an earlier site (<c>Near</c>), or anywhere.
/// </summary>
public sealed record SiteDefinition(string? Body = null, bool AtTarget = false, int? Near = null, double MinMeters = 0, double MaxMeters = 0)
{
    public IEnumerable<string> Problems(int index)
    {
        if (Near is { } near && (near < 0 || near >= index)) yield return "A site is near one that does not come before it.";
        if (!(MinMeters >= 0 && MaxMeters >= MinMeters)) yield return "A site's distances are out of range.";
    }
}

/// <summary>Places on a body's surface: distances, directions and the random sites contracts send to.</summary>
public static class Geo
{
    private const double Rad = Math.PI / 180;

    /// <summary>Along the ground, on a sphere of this radius, in metres.</summary>
    public static double Distance(double radius, double lat1, double lon1, double lat2, double lon2)
    {
        double a = Math.Sin((lat2 - lat1) * Rad / 2), b = Math.Sin((lon2 - lon1) * Rad / 2);
        double h = a * a + Math.Cos(lat1 * Rad) * Math.Cos(lat2 * Rad) * b * b;
        return 2 * radius * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>The direction to go, degrees from north, east positive.</summary>
    public static double Bearing(double lat1, double lon1, double lat2, double lon2)
    {
        double y = Math.Sin((lon2 - lon1) * Rad) * Math.Cos(lat2 * Rad);
        double x = Math.Cos(lat1 * Rad) * Math.Sin(lat2 * Rad) - Math.Sin(lat1 * Rad) * Math.Cos(lat2 * Rad) * Math.Cos((lon2 - lon1) * Rad);
        return (Math.Atan2(y, x) / Rad + 360) % 360;
    }

    /// <summary>The place this far along the ground in that direction.</summary>
    public static (double Lat, double Lon) Travel(double radius, double lat, double lon, double bearing, double meters)
    {
        double d = meters / radius, p = lat * Rad, t = bearing * Rad;
        double lat2 = Math.Asin(Math.Sin(p) * Math.Cos(d) + Math.Cos(p) * Math.Sin(d) * Math.Cos(t));
        double lon2 = lon * Rad + Math.Atan2(Math.Sin(t) * Math.Sin(d) * Math.Cos(p), Math.Cos(d) - Math.Sin(p) * Math.Sin(lat2));
        return (lat2 / Rad, (lon2 / Rad + 540) % 360 - 180);
    }

    /// <summary>"1.2 km NE" from here to there.</summary>
    public static string Way(double radius, double lat1, double lon1, double lat2, double lon2)
    {
        string[] points = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        return Length(Distance(radius, lat1, lon1, lat2, lon2)) + " " + points[(int)Math.Round(Bearing(lat1, lon1, lat2, lon2) / 45) % 8];
    }

    public static string Length(double meters) => meters >= 10000 ? $"{meters / 1000:0} km" : meters >= 1000 ? $"{meters / 1000:0.0} km" : $"{meters:0} m";
    public static string Place(double lat, double lon) => $"{Math.Abs(lat):0.00}°{(lat >= 0 ? "N" : "S")} {Math.Abs(lon):0.00}°{(lon >= 0 ? "E" : "W")}";
    public static string SiteName(int site) => site < Letters.Length ? Letters[site] : (site + 1).ToString();
    private static readonly string[] Letters = ["Alpha", "Beta", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel"];
}

/// <summary>
/// Makes a contract taken out of its pack form: the target vessel picked and named, its sites placed, and whatever
/// the objectives take from the target (seats, crew, what it lacks) written in. Pure; the same contract, state and
/// seed give the same result.
/// </summary>
public static class ContractBinding
{
    public static bool Needs(ContractDefinition c) => c.Target is not null || c.Sites is { Count: > 0 };

    /// <summary>The vessels this contract could be about: matching its query and not the target of another one running.</summary>
    public static IEnumerable<Sighting> Candidates(ContractDefinition c, CampaignState state, CampaignContent content, IReadOnlyList<Sighting> fleet)
    {
        if (c.Target is not { } query) return [];
        var taken = state.Contracts.Active.Select(a => a.Own?.TargetVessel).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return fleet.Where(v => !taken.Contains(v.Vessel) && query.Matches(v, state.Contracts, content.HomeBody, c.Body));
    }

    /// <summary>The contract fitted to its target and sites, or null when it has a target and none is flying.</summary>
    public static ContractDefinition? Bind(ContractDefinition c, CampaignState state, CampaignContent content, IReadOnlyList<Sighting> fleet)
    {
        Sighting? target = null;
        if (c.Target is not null && (target = Candidates(c, state, content, fleet).FirstOrDefault()) is null) return null;
        var random = new Random(Seed(c.Id, state.UniverseSeconds));
        var sites = new List<(string Body, double Lat, double Lon)>();
        foreach (var site in c.Sites ?? [])
        {
            string body = site.Body ?? c.Body ?? target?.Body ?? content.HomeBody;
            body = body == Scene.HomeToken ? content.HomeBody : body;
            double radius = content.Contracts.TryBody(body, out var world) ? world.RadiusMeters : target?.BodyRadius ?? 1;
            if (site.AtTarget && target is not null) sites.Add((target.Body, target.Latitude, target.Longitude));
            else if (site.Near is { } near && near < sites.Count)
            {
                var from = sites[near];
                var (lat, lon) = Geo.Travel(radius, from.Lat, from.Lon, random.NextDouble() * 360,
                    site.MinMeters + random.NextDouble() * (site.MaxMeters - site.MinMeters));
                sites.Add((from.Body, lat, lon));
            }
            else sites.Add((body, Math.Asin(2 * random.NextDouble() - 1) * 180 / Math.PI, random.NextDouble() * 360 - 180));
        }
        string Text(string text)
        {
            if (target is null || !text.Contains('{')) return text;
            text = text.Replace(ContractDefinition.TargetName, target.Vessel).Replace("{body}", target.Body)
                .Replace("{seats}", target.CrewCapacity.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var (resource, stock) in target.Resources)
                text = text.Replace("{room:" + resource + "}", Math.Ceiling(Math.Max(0, stock.Capacity - stock.Amount)).ToString("0", System.Globalization.CultureInfo.InvariantCulture));
            return text;
        }
        var crew = target is null ? [] : state.Crew.Members.Where(k => k.Vessel is { } v && target.Is(v) && k.Status == global::Campaign.Core.Crew.RosterStatus.Assigned)
            .Select(k => k.Name).ToList();

        Objective Fit(Objective o)
        {
            o = o.Title.Contains('{') ? o with { Title = Text(o.Title) } : o;
            return o switch
            {
                SameVessel g => g with { Parts = [.. g.Parts.Select(Fit)], Vessel = Pin(g.Vessel) },
                Group g => g with { Parts = [.. g.Parts.Select(Fit)] },
                VisitSite v when v.Site < sites.Count => v with { Body = sites[v.Site].Body, Latitude = sites[v.Site].Lat, Longitude = sites[v.Site].Lon },
                Docked d => d with { With = Pin(d.With) },
                Lost l => l with { Vessel = Pin(l.Vessel) },
                Crew k when target is not null && k.Seats == "min" => k with { Min = Math.Max(k.Min, target.CrewCapacity), Seats = null },
                Crew k when target is not null && k.Seats == "max" => k with { Max = Math.Max(k.Min, target.CrewCapacity), Seats = null },
                Carry r when r.Room && target is not null => r with
                {
                    Min = Math.Ceiling(target.Resources.TryGetValue(r.Resource, out var s) ? Math.Max(0, s.Capacity - s.Amount) : 0), Room = false
                },
                CrewHome h when h.OfTarget => h with { Names = crew, OfTarget = false },
                _ => o
            };
        }
        string? Pin(string? vessel) => vessel == ContractDefinition.TargetToken ? target?.Vessel : vessel;

        return c with
        {
            Title = Text(c.Title),
            Synopsis = Text(c.Synopsis),
            Body = c.Body == VesselQuery.ContractBody ? target?.Body : c.Body,
            Goal = Fit(c.Goal),
            TargetVessel = target?.Vessel,
            Sites = null
        };
    }

    private static int Seed(string id, double now)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (char ch in id + "|" + now.ToString("R", System.Globalization.CultureInfo.InvariantCulture)) hash = (hash ^ ch) * 16777619;
            return (int)hash;
        }
    }
}
