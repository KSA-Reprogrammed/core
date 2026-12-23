using System.Collections.Immutable;
using Campaign.Core.Crew;
using Campaign.Core.Resources;

namespace Campaign.Core.Colonies;

/// <summary>
/// The rules of colonies. A colony is not ticked: between two events (a building finished) every rate is steady,
/// so its stocks at any later time are a sum (<see cref="IsruStep"/>, the solver the drills and converters of a
/// vessel use). Any warp gives the same colony. Nothing here is random.
/// </summary>
public static class ColonyRules
{
    private const double Settled = 1 - 1e-9;

    /// <summary>The crew members living at a colony.</summary>
    public static IEnumerable<Kerbal> Colonists(CampaignState state, Colony colony) =>
        state.Crew.Members.Where(k => k.Status == RosterStatus.Assigned && k.Vessel == colony.Berth);

    private static IEnumerable<BuildingType> Finished(Colony colony, ColonySettings settings, double at) =>
        colony.Buildings.Where(b => b.Ready <= at).Select(settings.Kind).OfType<BuildingType>();

    /// <summary>
    /// The finished buildings that have power, in the order they were built: when the generators cannot feed them
    /// all, the last built go dark first.
    /// </summary>
    public static IReadOnlyList<BuildingType> Running(Colony colony, ColonySettings settings, double at)
    {
        var finished = Finished(colony, settings, at).ToList();
        double left = finished.Where(b => b.Power > 0).Sum(b => b.Power);
        var running = new List<BuildingType>();
        foreach (var building in finished)
        {
            if (building.Power < 0 && -building.Power > left + 1e-9) continue;
            if (building.Power < 0) left += building.Power;
            running.Add(building);
        }
        return running;
    }

    /// <summary>kW made, and kW the finished buildings would draw with all of them on.</summary>
    public static (double Made, double Wanted) Power(Colony colony, ColonySettings settings, double at)
    {
        var finished = Finished(colony, settings, at).ToList();
        return (finished.Where(b => b.Power > 0).Sum(b => b.Power), -finished.Where(b => b.Power < 0).Sum(b => b.Power));
    }

    /// <summary>The kg of a resource the colony can hold.</summary>
    public static double Capacity(Colony colony, ColonySettings settings, string resource, double at) =>
        Finished(colony, settings, at).Sum(b => b.Storage?.GetValueOrDefault(resource) ?? 0);

    public static int Housing(Colony colony, ColonySettings settings, double at) => Finished(colony, settings, at).Sum(b => b.Housing);

    /// <summary>The colony's rates at an instant: what makes and takes what, kg a second, the needs of its colonists last.</summary>
    private static List<IsruStep.Unit> Units(Colony colony, ColonySettings settings, int colonists, double at)
    {
        static Dictionary<string, double> Rates(IReadOnlyDictionary<string, double>? perDay, double scale, string? mined = null, double deposit = 1) =>
            (perDay ?? ImmutableDictionary<string, double>.Empty).ToDictionary(r => r.Key, r => r.Value * scale * (r.Key == mined ? deposit : 1));
        double day = 1 / settings.DaySeconds;
        var units = Running(colony, settings, at).Where(b => b.In is { Count: > 0 } || b.Out is { Count: > 0 })
            .Select(b => new IsruStep.Unit(Rates(b.In, day), Rates(b.Out, day, b.Mined, colony.Deposits.GetValueOrDefault(b.Mined ?? "")), 1)).ToList();
        units.AddRange(settings.Needs.Select(n => new IsruStep.Unit(new Dictionary<string, double> { [n.Resource] = n.PerDay * colonists * day }, ImmutableDictionary<string, double>.Empty, colonists > 0 ? 1 : 0)));
        return units;
    }

    private static Dictionary<string, IsruStep.Store> Stores(Colony colony, ColonySettings settings, IEnumerable<IsruStep.Unit> units, double at) =>
        units.SelectMany(u => u.In.Keys.Concat(u.Out.Keys)).Distinct()
            .ToDictionary(r => r, r => new IsruStep.Store(colony.Stock(r), Math.Max(Capacity(colony, settings, r, at) - colony.Stock(r), 0)));

    /// <summary>
    /// One colony at a later time, with <paramref name="colonists"/> living there. <paramref name="died"/>: they
    /// went without a need for longer than can be survived; the colony's needs stop from there.
    /// </summary>
    public static Colony Advance(Colony colony, ColonySettings settings, int colonists, double to, out bool died)
    {
        died = false;
        while (colony.Clock < to)
        {
            double from = colony.Clock;
            double until = colony.Buildings.Where(b => b.Ready > from && b.Ready < to).Select(b => b.Ready).DefaultIfEmpty(to).Min();
            double seconds = until - from;
            var units = Units(colony, settings, died ? 0 : colonists, from);
            var share = IsruStep.Run(units, Stores(colony, settings, units, from), seconds);
            var stocks = colony.Stocks.ToBuilder();
            for (int i = 0; i < units.Count; i++)
            {
                foreach (var (resource, rate) in units[i].Out) stocks[resource] = stocks.GetValueOrDefault(resource) + share[i] * rate * seconds;
                foreach (var (resource, rate) in units[i].In) stocks[resource] = Math.Max(stocks.GetValueOrDefault(resource) - share[i] * rate * seconds, 0);
            }
            var deprived = colony.Deprived.ToBuilder();
            double diedAt = until;
            if (colonists > 0 && !died)
                for (int n = 0; n < settings.Needs.Count; n++)
                {
                    var need = settings.Needs[n];
                    double had = share[units.Count - settings.Needs.Count + n];
                    deprived[need.Resource] = had >= Settled ? 0 : deprived.GetValueOrDefault(need.Resource) + (1 - had) * seconds;
                    if (deprived[need.Resource] < need.DeadHours * 3600) continue;
                    // When within this stretch: it began going without at a steady rate.
                    diedAt = Math.Min(diedAt, Math.Max(from, until - (deprived[need.Resource] - need.DeadHours * 3600) / Math.Max(1 - had, 1e-9)));
                    died = true;
                }
            colony = colony with { Clock = until, Stocks = stocks.ToImmutable(), Deprived = died ? colony.Deprived.Clear() : deprived.ToImmutable() };
            foreach (var done in colony.Buildings.Where(b => b.Ready > from && b.Ready <= until))
                colony = colony.Note(done.Ready, $"{settings.Find(done.Type)?.Name ?? done.Type} finished.");
            if (died) colony = colony.Note(diedAt, "Everyone here died for want of supplies.");
        }
        return colony;
    }

    /// <summary>Every colony at the campaign's time; colonists who went without too long die, as crew die.</summary>
    public static CampaignState Advance(CampaignState state, CampaignContent content)
    {
        if (!content.Colonies.Enabled || state.Colonies.Colonies.IsDefaultOrEmpty) return state;
        foreach (var colony in state.Colonies.Colonies)
        {
            if (colony.Clock >= state.UniverseSeconds) continue;
            var colonists = Colonists(state, colony).Select(k => k.Name).ToList();
            var now = Advance(colony, content.Colonies, colonists.Count, state.UniverseSeconds, out bool died);
            state = state with { Colonies = state.Colonies.With(now) };
            if (died) foreach (string name in colonists) state = CrewRules.Killed(state, content, name);
        }
        return state;
    }

    /// <summary>
    /// Seconds until the colonists go short of each need as things stand (no building finishing, no delivery):
    /// infinity where the stock holds or grows, 0 where they are short already.
    /// </summary>
    public static IReadOnlyDictionary<string, double> Forecast(Colony colony, ColonySettings settings, int colonists)
    {
        var units = Units(colony, settings, colonists, colony.Clock);
        var share = IsruStep.Run(units, Stores(colony, settings, units, colony.Clock), 1);
        var left = new Dictionary<string, double>();
        for (int n = 0; n < settings.Needs.Count; n++)
        {
            string resource = settings.Needs[n].Resource;
            double net = 0;
            for (int i = 0; i < units.Count; i++) net += share[i] * (units[i].Out.GetValueOrDefault(resource) - units[i].In.GetValueOrDefault(resource));
            left[resource] = colonists == 0 || net >= -1e-12 && share[units.Count - settings.Needs.Count + n] >= Settled ? double.PositiveInfinity
                : net >= -1e-12 ? 0 : colony.Stock(resource) / -net;
        }
        return left;
    }

    /// <summary>What each resource gains or loses a day as things stand, kg: what is made less what is used.</summary>
    public static IReadOnlyDictionary<string, double> Rates(Colony colony, ColonySettings settings, int colonists)
    {
        var units = Units(colony, settings, colonists, colony.Clock);
        var share = IsruStep.Run(units, Stores(colony, settings, units, colony.Clock), 1);
        var net = new Dictionary<string, double>();
        for (int i = 0; i < units.Count; i++)
        {
            foreach (var (resource, rate) in units[i].Out) net[resource] = net.GetValueOrDefault(resource) + share[i] * rate * settings.DaySeconds;
            foreach (var (resource, rate) in units[i].In) net[resource] = net.GetValueOrDefault(resource) - share[i] * rate * settings.DaySeconds;
        }
        return net;
    }

    /// <summary>The share of what the colonists use that the colony makes itself, 0 to 1 (1 with no one there).</summary>
    public static double SelfSufficiency(Colony colony, ColonySettings settings, int colonists)
    {
        if (colonists == 0 || settings.Needs.Count == 0) return 1;
        var units = Units(colony, settings, colonists, colony.Clock);
        var share = IsruStep.Run(units, Stores(colony, settings, units, colony.Clock), 1);
        double made = 0, used = 0;
        foreach (var need in settings.Needs)
        {
            double wanted = need.PerDay * colonists / settings.DaySeconds, makes = 0;
            for (int i = 0; i < units.Count - settings.Needs.Count; i++) makes += share[i] * units[i].Out.GetValueOrDefault(need.Resource);
            used += wanted;
            made += Math.Min(makes, wanted);
        }
        return used > 0 ? made / used : 1;
    }

    // ---- What a player does ----

    private static Outcome On(CampaignState state, CampaignContent content, string id, Func<Colony, ColonySettings, (Colony?, string?)> change)
    {
        if (!content.Colonies.Enabled) return new(state, "There are no colonies in this campaign.");
        state = Advance(state, content);
        if (state.Colonies.Find(id) is not { } colony) return new(state, "There is no such colony.");
        var (changed, error) = change(colony, content.Colonies);
        return changed is null ? new(state, error) : new(state with { Colonies = state.Colonies.With(changed) }, null);
    }

    /// <summary>
    /// Founds a colony at a place: builders lay its core there with the materials they brought. What founding
    /// costs (<see cref="Founding"/>) leaves what was brought; the rest is the site's first stock, kept as far as
    /// the finished core can hold it. The core works when it is built. The ground's share of what can be mined
    /// there comes with the place.
    /// </summary>
    public static Outcome Found(CampaignState state, CampaignContent content, string name, string body, double latitude, double longitude,
        IReadOnlyDictionary<string, double> carried, IReadOnlyDictionary<string, double> deposits, int builders = 0, string? variant = null)
    {
        var settings = content.Colonies;
        if (!settings.Enabled) return new(state, "There are no colonies in this campaign.");
        name = (name ?? "").Trim();
        if (name.Length is 0 or > CareerOptions.LongestName || string.IsNullOrEmpty(body) || !(latitude is >= -90 and <= 90) || !(longitude is >= -180 and <= 180))
            return new(state, "A colony needs a name and a place.");
        if (state.Colonies.Colonies.Length >= ColonyBook.Most) return new(state, $"No more than {ColonyBook.Most} colonies.");
        int number = 1;
        while (state.Colonies.Find($"{body}-{number}") is not null) number++;
        double now = state.UniverseSeconds;
        var founding = settings.Founding ?? new Founding();
        if (builders < founding.Builders) return new(state, $"A colony is founded by {founding.Builders} builders; {builders} are aboard.");
        var cost = founding.Cost ?? ImmutableDictionary<string, double>.Empty;
        if (cost.FirstOrDefault(c => carried.GetValueOrDefault(c.Key) < c.Value - 1e-9) is { Key: not null } lacking)
            return new(state, $"The core needs {lacking.Value:0} kg of {lacking.Key}; {carried.GetValueOrDefault(lacking.Key):0} are aboard.");
        carried = carried.Keys.Union(founding.Kit?.Keys ?? []).ToDictionary(r => r, r => carried.GetValueOrDefault(r) - cost.GetValueOrDefault(r) + (founding.Kit?.GetValueOrDefault(r) ?? 0));
        double ready = now + founding.BuildDays * settings.DaySeconds;
        var colony = new Colony($"{body}-{number}", name, body, latitude, longitude, now, now, [new Building(settings.Core, ready, Variant: variant)],
            ImmutableSortedDictionary<string, double>.Empty, deposits.Where(d => d.Value > 0).ToImmutableSortedDictionary(d => d.Key, d => Math.Min(d.Value, 1)),
            ImmutableSortedDictionary<string, double>.Empty, []);
        colony = colony with { Stocks = carried.Where(c => c.Value > 0).ToImmutableSortedDictionary(c => c.Key, c => Math.Min(c.Value, Capacity(colony, settings, c.Key, ready))) };
        return new(state with { Colonies = state.Colonies.With(colony.Note(now, $"{name} founded.")) }, null);
    }

    /// <summary>How far from its core a colony's buildings can stand, m.</summary>
    public const double SiteReach = 1500;
    private const double CoreClear = 40, Gap = 20;

    /// <summary>Why a building of this kind cannot stand so far east and north of the core (m), or null when it can.</summary>
    public static string? Blocked(Colony colony, ColonySettings settings, BuildingType type, double east, double north)
    {
        if (!double.IsFinite(east) || !double.IsFinite(north)) return "That is no place.";
        double far = Math.Sqrt(east * east + north * north);
        if (far > SiteReach) return $"Too far from the core: within {SiteReach:0} m.";
        if (far < CoreClear + type.Footprint) return "Too close to the core.";
        foreach (var b in colony.Buildings)
            if (settings.Kind(b) is { Footprint: > 0 } other
                && Math.Sqrt((b.East - east) * (b.East - east) + (b.North - north) * (b.North - north)) < other.Footprint + type.Footprint + Gap)
                return $"Too close to the {other.Name.ToLowerInvariant()}.";
        return null;
    }

    /// <summary>
    /// Where a building of this kind can stand when nobody chose, in metres east and north of the core: the nearest
    /// free place on rings about it. (0, 0) for a kind that takes no ground of its own.
    /// </summary>
    public static (double East, double North) Spot(Colony colony, ColonySettings settings, BuildingType type)
    {
        if (!(type.Footprint > 0)) return (0, 0);
        for (int ring = 0; ring < 20; ring++)
        {
            double radius = CoreClear + type.Footprint + Gap + ring * 60;
            int around = Math.Max(6, (int)(2 * Math.PI * radius / (2 * type.Footprint + Gap)));
            for (int k = 0; k < around; k++)
            {
                double angle = 2 * Math.PI * k / around, east = radius * Math.Cos(angle), north = radius * Math.Sin(angle);
                if (Blocked(colony, settings, type, east, north) is null) return (east, north);
            }
        }
        return (0, 0);
    }

    /// <summary>
    /// Orders a building: its materials leave the stock now, it is finished after its time. One that takes ground
    /// stands where it is put (metres east and north of the core), or at the next free <see cref="Spot"/>. Built in
    /// the variant named (null: its kind's first).
    /// </summary>
    public static Outcome Order(CampaignState state, CampaignContent content, string colonyId, string type, double? east = null, double? north = null, string? variant = null) => On(state, content, colonyId, (colony, settings) =>
    {
        if (settings.Find(type) is not { } kind || type == settings.Core) return (null, "That cannot be built here.");
        if (variant is not null && kind.Variants?.Any(v => v.Id == variant) != true) return (null, "There is no such look of it.");
        var building = kind.As(variant);
        var cost = building.Cost ?? ImmutableDictionary<string, double>.Empty;
        if (cost.FirstOrDefault(c => colony.Stock(c.Key) < c.Value - 1e-9) is { Key: not null } lacking)
            return (null, $"{building.Name} needs {lacking.Value:0} kg of {lacking.Key}; the colony has {colony.Stock(lacking.Key):0}.");
        var stocks = colony.Stocks.SetItems(cost.Select(c => KeyValuePair.Create(c.Key, Math.Max(colony.Stock(c.Key) - c.Value, 0))));
        double ready = colony.Clock + building.BuildDays * settings.DaySeconds;
        var spot = east is { } e && north is { } n && building.Footprint > 0 ? (e, n) : Spot(colony, settings, building);
        if (building.Footprint > 0 && Blocked(colony, settings, building, spot.Item1, spot.Item2) is { } blocked) return (null, blocked);
        return (colony with { Stocks = stocks, Buildings = colony.Buildings.Add(new Building(type, ready, spot.Item1, spot.Item2, variant)) }, null);
    });

    /// <summary>Puts kg of a resource into the colony's stock (above 0), or takes it out: all of it or nothing.</summary>
    public static Outcome Move(CampaignState state, CampaignContent content, string colonyId, string resource, double kg) => On(state, content, colonyId, (colony, settings) =>
    {
        if (!double.IsFinite(kg) || string.IsNullOrEmpty(resource)) return (null, "That cannot be moved.");
        double stock = colony.Stock(resource), room = Capacity(colony, settings, resource, colony.Clock) - stock;
        if (kg > room + 1e-9) return (null, $"The colony has room for {Math.Max(room, 0):0} kg of {resource}.");
        if (-kg > stock + 1e-9) return (null, $"The colony has {stock:0} kg of {resource}.");
        return (colony with { Stocks = colony.Stocks.SetItem(resource, Math.Max(stock + kg, 0)) }, null);
    });

    /// <summary>
    /// A crew member goes to live at a colony, if it has a bed left: off a vessel standing there (the game's side
    /// sees that it does), or from the space center.
    /// </summary>
    public static Outcome Post(CampaignState state, CampaignContent content, string colonyId, string name)
    {
        if (!content.Colonies.Enabled) return new(state, "There are no colonies in this campaign.");
        state = Advance(state, content);
        if (state.Colonies.Find(colonyId) is not { } colony) return new(state, "There is no such colony.");
        // In a sandbox the crew rules leave the game's own crew alone: one of them is listed as they move in.
        if (state.Mode == CampaignMode.Sandbox && state.Crew.Find(name) is null && name.Length is > 0 and <= CareerOptions.LongestName)
            state = state with { Crew = state.Crew with { Members = state.Crew.Members.Add(CrewRules.Named(content.Crew, name, Gender.Male) with { Hired = true, Status = RosterStatus.Assigned }) } };
        if (state.Crew.Find(name) is not { Hired: true, Status: RosterStatus.Available or RosterStatus.Assigned } kerbal
            || kerbal.Vessel?.StartsWith(Colony.Berths, StringComparison.Ordinal) == true) return new(state, $"{name} is not free to go.");
        if (Colonists(state, colony).Count() >= Housing(colony, content.Colonies, colony.Clock)) return new(state, $"{colony.Name} has no bed left.");
        return new(state with
        {
            Crew = state.Crew.With(kerbal with { Status = RosterStatus.Assigned, Vessel = colony.Berth, Until = 0 }),
            Colonies = state.Colonies.With(colony.Note(colony.Clock, $"{name} moved in."))
        }, null);
    }

    /// <summary>A colonist leaves: aboard a vessel standing there (named), or back to the space center (none).</summary>
    public static Outcome Recall(CampaignState state, CampaignContent content, string name, string? vessel = null)
    {
        state = Advance(state, content);
        if (state.Crew.Find(name) is not { Status: RosterStatus.Assigned } kerbal || state.Colonies.Colonies.FirstOrDefault(c => c.Berth == kerbal.Vessel) is not { } colony)
            return new(state, $"{name} is not at a colony.");
        return new(state with
        {
            Crew = state.Crew.With(vessel is null ? kerbal with { Status = RosterStatus.Available, Vessel = null } : kerbal with { Vessel = vessel }),
            Colonies = state.Colonies.With(colony.Note(colony.Clock, vessel is null ? $"{name} left." : $"{name} left aboard {vessel}."))
        }, null);
    }
}
