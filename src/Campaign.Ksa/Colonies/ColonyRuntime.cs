using Campaign.Core;
using Campaign.Core.Colonies;
using KSA;

namespace Campaign.Ksa.Colonies;

/// <summary>
/// The colonies in the game: the settings read from <c>colonies/colonies.json</c> (absent: no
/// colonies, and nothing here does anything), every colony brought to the game's time, time warp made to land on
/// the moment a colony changes (a building finished, a need run out) and stopped when colonists go short, a colony
/// founded where a vessel has landed, and cargo moved between a landed vessel's tanks and a colony's stocks.
/// </summary>
internal static class ColonyRuntime
{
    /// <summary>How far from its colony a landed vessel can still trade cargo with it, m.</summary>
    internal const double Reach = 2500;
    private const long EveryMilliseconds = 250;
    /// <summary>Pieces of ground a body can have levelled at once: each costs the terrain a pass a frame.</summary>
    private const int GroundSpares = 8;

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static readonly Dictionary<string, SubstancePhase?> Phases = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Short = new(StringComparer.Ordinal);
    private static ColonySettings installed = ColonySettings.None;
    private static double next = double.PositiveInfinity, shortAt = double.PositiveInfinity, told = double.NaN;

    /// <summary>Times warp was stopped for a colony gone short.</summary>
    internal static int Stops { get; private set; }

    internal static bool Active => CampaignRuntime.State is not null && CampaignRuntime.Content.Colonies.Enabled;

    internal static void Install(HarmonyLib.Harmony harmony, string modDirectory)
    {
        string file = Path.Combine(modDirectory, "colonies", "colonies.json");
        try
        {
            if (File.Exists(file)) installed = ColonySettings.Load(File.ReadAllText(file));
        }
        catch (ContentException e) { Log.Error("[Colonies] " + e.Message); }
        Log.Info(installed.Enabled ? $"[Colonies] {installed.Buildings.Count} buildings, {installed.Needs.Count} needs." : "[Colonies] no settings: no colonies.");
        // Ground is levelled only where some kind of building stands on it: the spare ground decals are made then.
        if (installed.Enabled && ColonySite.Wanted(installed)) Terraform.Reserve(harmony, GroundSpares);
        if (installed.Enabled) ColonyCenter.Install(harmony);
        // Cargo goes in and out of a vessel's stores within its own step.
        if (installed.Enabled) Resources.VesselWork.Hook(harmony);
        if (installed.Enabled && installed.Buildings.Any(b => !b.LaunchSite && (b.Model is { Length: > 0 } || b.Variants?.Any(v => v.Model is { Length: > 0 }) == true))) SiteStatics.Install(harmony);
    }

    internal static CampaignContent Attach(CampaignContent content) => content.WithColonies(installed);

    internal static void Reset()
    {
        Short.Clear();
        next = shortAt = double.PositiveInfinity;
        told = double.NaN;
    }

    /// <summary>Main thread, after each simulation step and before the queued commands are applied.</summary>
    internal static void Tick()
    {
        if (!Active || CampaignRuntime.State is not { Colonies.Colonies: { IsDefaultOrEmpty: false } colonies } state) return;
        double now = Universe.GetElapsedSeconds();
        // A step never runs past the next change: the colony is worked out again there.
        if (next > now) Universe.LimitNextStep(new UniverseTime(next));
        // The step on its way ends on a shortage: the one after it is planned now, and must not be a warped one.
        if (Universe.GetNextSimStep().NextTime.Seconds() >= shortAt - 1e-6 && Universe.GetSimulationSpeed() > 1)
            Universe.SetSimulationSpeed(1, alert: false);
        if (now < next && Clock.ElapsedMilliseconds < EveryMilliseconds) return;
        Clock.Restart();
        CampaignRuntime.Enqueue(s => new(ColonyRules.Advance(s with { UniverseSeconds = Math.Max(s.UniverseSeconds, now) }, CampaignRuntime.Content), null));
        // Looked at as it will be once that command is applied, so a stop is seen on the step that reaches it.
        state = ColonyRules.Advance(state with { UniverseSeconds = Math.Max(state.UniverseSeconds, now) }, CampaignRuntime.Content);
        colonies = state.Colonies.Colonies;

        var settings = CampaignRuntime.Content.Colonies;
        if (double.IsNaN(told)) told = now;
        next = shortAt = double.PositiveInfinity;
        foreach (var colony in colonies)
        {
            foreach (var line in colony.Log)
                if (line.At > told)
                {
                    TimedAlert.CreateWarning($"{colony.Name}: {line.Text}", 8);
                    if (line.Text.Contains("died")) Universe.SetSimulationSpeed(1, alert: false);
                }
            foreach (var building in colony.Buildings)
                if (building.Ready > now) next = Math.Min(next, building.Ready);
            int colonists = ColonyRules.Colonists(state, colony).Count();
            foreach (var (resource, left) in ColonyRules.Forecast(colony, settings, colonists))
            {
                string key = colony.Id + "|" + resource;
                if (left > 1)
                {
                    Short.Remove(key);
                    if (colony.Clock + left > now) next = Math.Min(next, shortAt = Math.Min(shortAt, colony.Clock + left));
                }
                else if (colonists > 0 && settings.Needs.FirstOrDefault(n => n.Resource == resource) is { } need
                    && colony.Clock + need.DeadHours * 3600 - colony.Deprived.GetValueOrDefault(resource) is var fatal && fatal > now)
                    next = Math.Min(next, fatal);   // a step ends on the moment they die of it
                if (left <= 1 && Short.Add(key))
                {
                    // Out of something they die without: the player gets the clock back.
                    Universe.SetSimulationSpeed(1, alert: false);
                    Stops++;
                    TimedAlert.CreateWarning($"{colony.Name} is out of {Label(resource)}.", 12);
                }
            }
        }
        told = Math.Max(told, state.UniverseSeconds);
    }

    private static readonly Dictionary<string, string> Plain = new(StringComparer.Ordinal)
    {
        ["O2(g)"] = "oxygen", ["LiOH(s)"] = "scrubbers", ["H2O(l)"] = "water", ["Food(s)"] = "food"
    };

    /// <summary>A resource's name as shown: plain words for what colonists live on, else the game's substance without its phase.</summary>
    internal static string Label(string resource) =>
        Plain.TryGetValue(resource, out var plain) ? plain : resource.IndexOf('(') is > 0 and var at ? resource[..at] : resource;

    /// <summary>The colony a landed vessel stands at, if any.</summary>
    internal static Colony? At(Vehicle vessel)
    {
        if (!Active || !Landed(vessel, out var where)) return null;
        foreach (var colony in CampaignRuntime.State!.Colonies.Colonies)
            if (colony.Body == where.Body.Id && Distance(where, colony.Latitude, colony.Longitude) <= Reach) return colony;
        return null;
    }

    /// <summary>A vessel standing at a colony to trade with: the one flown when it is there, else any landed there.</summary>
    internal static Vehicle? Visitor(Colony colony)
    {
        if (Program.ControlledVehicle is { IsDisposed: false } flown and not KittenEva && At(flown)?.Id == colony.Id) return flown;
        if (Universe.CurrentSystem is not { } system) return null;
        foreach (var vessel in system.All.OfType<Vehicle>())
            if (vessel is { IsDisposed: false, HasLaunched: true } and not KittenEva && At(vessel)?.Id == colony.Id) return vessel;
        return null;
    }

    /// <summary>Who is aboard a vessel: any of them can build.</summary>
    internal static List<string> Crew(Vehicle vessel)
    {
        var aboard = new List<string>();
        foreach (var seat in vessel.Crew)
            if (seat.AssignedKittenHash != KeyHash.Zero && Universe.KittenRoster.Find(seat.AssignedKittenHash) is { } kitten) aboard.Add(kitten.Name);
        return aboard;
    }

    internal static int Builders(Vehicle vessel) => Crew(vessel).Count;

    /// <summary>
    /// Why this vessel's crew cannot found a colony (at this point of its body's ground, when one is given), or
    /// null when they can: it stands on the ground, away from any colony, with the builders and the materials
    /// founding takes aboard, and the place is within their reach.
    /// </summary>
    internal static string? Refused(Vehicle vessel, Brutal.Numerics.double3? dirCcf)
    {
        if (!Active) return "There are no colonies in this campaign.";
        if (!Landed(vessel, out var where)) return "Land first: a colony is founded from the ground.";
        if (At(vessel) is { } near) return $"{near.Name} is already here.";
        var founding = CampaignRuntime.Content.Colonies.Founding ?? new Founding();
        if (Builders(vessel) < founding.Builders) return $"Needs {founding.Builders} builders aboard ({Builders(vessel)} now).";
        foreach (var (resource, kg) in founding.Cost ?? new Dictionary<string, double>())
            if (Aboard(vessel, resource) < kg - 1e-6) return $"Needs {kg:0} kg of {Label(resource)} aboard ({Aboard(vessel, resource):0} now).";
        if (dirCcf is { } dir && vessel.Parent is Celestial body)
        {
            var here = vessel.GetPositionCci(Universe.GetElapsedTime()).Transform(body.GetCci2Ccf()).Normalized();
            double away = body.MeanRadius * Math.Acos(Math.Clamp(Brutal.Numerics.double3.Dot(here, dir), -1, 1));
            if (away > founding.Reach) return $"Too far from the vessel: within {founding.Reach:0} m.";
        }
        return null;
    }

    /// <summary>
    /// Founds a colony from this vessel: its builders lay the core at this point of the ground (where the vessel
    /// stands, when none is given) with the materials founding takes, which leave its tanks. The vessel stays a
    /// vessel. Null, or why not.
    /// </summary>
    internal static string? Found(Vehicle vessel, string name, Brutal.Numerics.double3? dirCcf = null, string? variant = null)
    {
        if (Refused(vessel, dirCcf) is { } refused) return refused;
        var settings = CampaignRuntime.Content.Colonies;
        var where = ConditionsMonitor.Now(vessel);
        var (latitude, longitude) = dirCcf is { } dir
            ? (Math.Asin(dir.Z) * 180 / Math.PI, Math.Atan2(dir.Y, dir.X) * 180 / Math.PI) : (where.LatitudeDegrees, where.LongitudeDegrees);
        int builders = Builders(vessel);
        var carried = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (resource, kg) in settings.Founding?.Cost ?? new Dictionary<string, double>())
            carried[resource] = Take(vessel, resource, kg);
        var deposits = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var building in settings.Buildings)
            if (building.Mined is { Length: > 0 } mined)
                deposits[mined] = Resources.ResourceRuntime.Map.Abundance(where.Body.Id, mined, latitude, longitude);
        string body = where.Body.Id;
        CampaignRuntime.Enqueue(s => Told(ColonyRules.Found(s, CampaignRuntime.Content, name, body, latitude, longitude, carried, deposits, builders, variant), $"{name} founded."));
        return null;
    }

    /// <summary>
    /// Moves cargo between a vessel landed at a colony and that colony: kg into the colony, or out of it when
    /// negative, as far as the tanks and the stores allow. What was moved (kg, signed).
    /// </summary>
    internal static double Carry(Vehicle vessel, string resource, double kg)
    {
        if (At(vessel) is not { } colony || !double.IsFinite(kg) || kg == 0) return 0;
        double now = CampaignRuntime.State!.UniverseSeconds;
        double moved = kg > 0
            ? Take(vessel, resource, Math.Min(kg, ColonyRules.Capacity(colony, CampaignRuntime.Content.Colonies, resource, now) - colony.Stock(resource)))
            : -Give(vessel, resource, Math.Min(-kg, colony.Stock(resource)));
        string id = colony.Id;
        if (moved != 0) CampaignRuntime.Enqueue(s => Told(ColonyRules.Move(s, CampaignRuntime.Content, id, resource, moved), null));
        return moved;
    }

    /// <summary>Orders a building, in a variant of its kind (null: the first). One that takes ground gets the next free spot about the core, and that ground levelled.</summary>
    internal static void Order(string colony, string type, double? east = null, double? north = null, string? variant = null) => CampaignRuntime.Enqueue(s =>
    {
        var content = CampaignRuntime.Content;
        if (s.Colonies.Find(colony) is not { } site || content.Colonies.Find(type)?.As(variant) is not { Footprint: > 0 } kind)
            return Told(ColonyRules.Order(s, content, colony, type, variant: variant), null);
        var (e, n) = east is { } pe && north is { } pn ? (pe, pn) : ColonyRules.Spot(site, content.Colonies, kind);
        if (ColonyRules.Blocked(site, content.Colonies, kind, e, n) is { } blocked) return Told(new(s, blocked), null);
        if (!kind.Level) return Told(ColonyRules.Order(s, content, colony, type, e, n, variant), null);
        if (ColonySite.Area(site, kind, e, n) is not { } area) return Told(new(s, $"{kind.Name} needs ground to stand on."), null);
        var levelled = CampaignRules.Grade(s, area);
        return Told(levelled.Ok ? ColonyRules.Order(levelled.State, content, colony, type, e, n, variant) is { Ok: true } ordered ? ordered : new(s, ColonyRules.Order(s, content, colony, type, e, n, variant).Error) : new(s, levelled.Error), null);
    });
    /// <summary>A crew member aboard a vessel standing at a colony moves in: out of their seat, into a bed. Null, or why not.</summary>
    internal static string? MoveIn(Vehicle vessel, string name)
    {
        if (At(vessel) is not { } colony) return "The vessel is not at a colony.";
        if (Universe.KittenRoster.Find(name) is not { } kitten || Seat(vessel, kitten.NameHash) is not { } seat) return $"{name} is not aboard.";
        // Asked first, so nobody leaves their seat for a bed there is not.
        if (ColonyRules.Post(CampaignRuntime.State!, CampaignRuntime.Content, colony.Id, name) is { Ok: false } refused) return refused.Error;
        Vehicle.SetSeatCrew(seat, KeyHash.Zero, vessel.Id, vessel.HasLaunched);
        // No seat on any vessel while living there (CrewRuntime keeps it so in a campaign; a sandbox has only this).
        kitten.Retired = true;
        string id = colony.Id;
        CampaignRuntime.Enqueue(s => Told(ColonyRules.Post(s, CampaignRuntime.Content, id, name), null));
        return null;
    }

    /// <summary>A colonist boards a vessel standing at their colony, in a free seat. Null, or why not.</summary>
    internal static string? Board(Vehicle vessel, string name)
    {
        if (At(vessel) is not { } colony) return "The vessel is not at a colony.";
        if (CampaignRuntime.State!.Crew.Find(name)?.Vessel != colony.Berth || Universe.KittenRoster.Find(name) is not { } kitten) return $"{name} does not live at {colony.Name}.";
        if (Seat(vessel, KeyHash.Zero) is not { } seat) return $"{vessel.Id} has no free seat.";
        // A colonist is kept out of the game's seats (CrewRuntime): let back in for this one.
        kitten.Retired = false;
        if (Vehicle.SetSeatCrew(seat, kitten.NameHash, vessel.Id, vessel.HasLaunched) is var seated && seated != CrewSeatResult.Seated)
        {
            kitten.Retired = true;
            return $"{name} cannot take the seat ({seated}).";
        }
        string id = vessel.Id;
        CampaignRuntime.Enqueue(s => Told(ColonyRules.Recall(s, CampaignRuntime.Content, name, id), null));
        return null;
    }

    /// <summary>The seat of a vessel this one sits in (KeyHash.Zero: a free one), or null.</summary>
    private static IVASeat? Seat(Vehicle vessel, KeyHash who)
    {
        foreach (var seat in vessel.Crew)
            if (seat.AssignedKittenHash == who) return seat;
        return null;
    }

    private static Outcome Told(Outcome outcome, string? notice)
    {
        if ((outcome.Error ?? notice) is { } text) CampaignRuntime.Say(text);
        next = 0;   // worked out again at once
        return outcome;
    }

    private static bool Landed(Vehicle vessel, out VesselConditions where)
    {
        where = ConditionsMonitor.Now(vessel);
        return vessel is { IsDisposed: false } && where.Contact == Contact.Landed;
    }

    private static double Distance(VesselConditions where, double latitude, double longitude)
    {
        const double Rad = Math.PI / 180;
        double a = where.LatitudeDegrees * Rad, b = latitude * Rad, d = (longitude - where.LongitudeDegrees) * Rad;
        return where.Body.RadiusMeters * Math.Acos(Math.Clamp(Math.Sin(a) * Math.Sin(b) + Math.Cos(a) * Math.Cos(b) * Math.Cos(d), -1, 1));
    }

    /// <summary>The phase a vessel's tanks hold a colony resource as, or null when it is the colony's own (metal).</summary>
    internal static SubstancePhase? PhaseOf(string resource)
    {
        if (Phases.TryGetValue(resource, out var phase)) return phase;
        try { phase = SubstanceLibrary.GetSubstancePhaseOrThrow(KeyHash.Make(resource), resource); }
        // Not a substance of the game by that name: one of KSP's resources, held as the ported parts hold it (ore).
        catch (Exception) { phase = Resources.ResourceRuntime.Phase(resource); }
        return Phases[resource] = phase;
    }

    /// <summary>What a vessel's tanks hold of a resource, kg.</summary>
    internal static double Aboard(Vehicle vessel, string resource)
    {
        if (PhaseOf(resource) is not { } phase) return 0;
        double kg = 0;
        foreach (var pair in vessel.Parts.Moles.ModulesAndStates)
            if (ReferenceEquals(pair.Module.SubstancePhase, phase)) kg += pair.State.Mass;
        return kg;
    }

    // What can move is worked out from the stores as they stand and what is already on its way; the stores themselves
    // change in the vessel's own next step (VesselWork.Transfer), where nothing the vessel's update commits can undo it.
    // Without the second, several asks before that step (a paused game) would each see the same stock or room.
    private static double Take(Vehicle vessel, string resource, double most)
    {
        if (PhaseOf(resource) is not { } phase || !(most > 0)) return 0;
        double kg = Math.Min(Aboard(vessel, resource) + Resources.VesselWork.Pending(vessel, phase), most);
        if (kg > 0) Resources.VesselWork.Transfer(vessel, phase, -kg);
        return kg;
    }

    internal static double Give(Vehicle vessel, string resource, double most)
    {
        if (PhaseOf(resource) is not { } phase || !(most > 0)) return 0;
        double room = 0;
        foreach (var pair in vessel.Parts.Moles.ModulesAndStates)
            if (ReferenceEquals(pair.Module.SubstancePhase, phase)) room += Math.Max(pair.Module.GetStoredMass(pair.Module.ContainerVolume) - pair.State.Mass, 0);
        double kg = Math.Min(room - Resources.VesselWork.Pending(vessel, phase), most);
        if (kg > 0) Resources.VesselWork.Transfer(vessel, phase, kg);
        return kg;
    }
}
