using System.Diagnostics;
using Campaign.Core;
using Campaign.Core.Crew;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Crew;

/// <summary>
/// The crew rules at work in the game. The campaign's roster is the one that counts; the game's own list of
/// characters is kept to it: everyone hired has a character there, and no one else can be seated. What the game
/// then does with them (seats, missions, deaths) is read back into the campaign. Settings are crew.json in the
/// mod's crew folder, with names.json beside it when there is one; without crew.json there is no crew system and
/// the game's list is left alone.
/// </summary>
internal static class CrewRuntime
{
    private const int EveryMilliseconds = 250;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static CrewSettings installed = CrewSettings.None;
    private static HashSet<string> hired = new(StringComparer.Ordinal);
    private static int flags = -1;
    private const string ColonyBerth = Core.Colonies.Colony.Berths;
    private static readonly HashSet<string> colonists = new(StringComparer.Ordinal);

    /// <summary>The rules are in play: a career, with crew settings.</summary>
    internal static bool Active => CampaignRuntime.State is { Mode: CampaignMode.Campaign } && CampaignRuntime.Content.Crew.Enabled;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string folder = Path.Combine(modDirectory, "crew"), settings = Path.Combine(folder, "crew.json"), names = Path.Combine(folder, "names.json");
        CrewKspSkin.Folder = folder;
        try
        {
            if (File.Exists(settings)) installed = CrewSettings.Load(File.ReadAllText(settings));
            if (installed.Enabled && File.Exists(names)) installed = installed.WithNames(CrewSettings.LoadNames(File.ReadAllText(names)));
        }
        catch (ContentException e) { Log.Error("[Crew] " + e.Message); }
        Log.Info(installed.Enabled
            ? $"[Crew] {installed.Traits.Count} traits, {installed.Veterans.Count} veterans, {installed.Names.Male.Count + installed.Names.Female.Count} first names."
            : "[Crew] no settings: the game's own crew list is left as it is.");
        if (!installed.Enabled) return;
        // The game makes up new characters when none is free to fly: under these rules, crew is hired.
        harmony.Patch(AccessTools.Method(typeof(KittenRosterData), nameof(KittenRosterData.EnsureAvailableKitten)),
            prefix: new HarmonyMethod(typeof(CrewRuntime), nameof(BeforeEnsure)));
    }

    private static bool BeforeEnsure() => !Active;

    internal static CampaignContent Attach(CampaignContent content) => content.WithCrew(installed);

    internal static void Reset()
    {
        hired = new(StringComparer.Ordinal);
        colonists.Clear();
        flags = -1;
        Autopilot.Forget();
    }

    internal static void Hire(string name) => CampaignRuntime.Enqueue(s => Told(CrewRules.Hire(s, CampaignRuntime.Content, name), $"{name} hired."));
    internal static void Sack(string name) => CampaignRuntime.Enqueue(s => Told(CrewRules.Sack(s, CampaignRuntime.Content, name), $"{name} let go."));
    internal static void Dismiss(string name) => CampaignRuntime.Enqueue(s => CrewRules.Dismiss(s, name));

    private static Outcome Told(Outcome outcome, string notice)
    {
        CampaignRuntime.Say(outcome.Error ?? notice);
        return outcome;
    }

    /// <summary>A vessel is being recovered: its crew comes home. Within the recovery command.</summary>
    internal static CampaignState Recovered(CampaignState state, string vessel) =>
        state.Mode == CampaignMode.Campaign ? CrewRules.Recovered(state, CampaignRuntime.Content, vessel) : state;

    /// <summary>Main thread, after each simulation step and before the queued commands are applied.</summary>
    internal static void Tick()
    {
        if (!Active) Autopilot.Forget();
        if (!Active || CampaignRuntime.State is not { } state || Universe.CurrentSystem is not { } system || Universe.KittenRoster is not { } game
            || Clock.ElapsedMilliseconds < EveryMilliseconds) return;
        Clock.Restart();
        try
        {
            Mirror(state.Crew, game);
            Autopilot.Refresh(state, CampaignRuntime.Content, system);
            // Where the game has each one, and what the vessels with crew are doing.
            var seen = new List<(string Name, bool Dead, string Vessel)>();
            foreach (var member in state.Crew.Members)
                if (member is { Hired: true, Status: not RosterStatus.Dead } && game.Find(member.Name) is { } kitten)
                    seen.Add((member.Name, kitten.Kia, kitten.AssignedVehicleId ?? ""));
            var crewed = seen.Select(s => s.Vessel).ToHashSet(StringComparer.Ordinal);
            var flying = new List<(string Vessel, string Body, Core.Contracts.FlightSituation Situation)>();
            foreach (var vessel in system.All.OfType<Vehicle>())
                if (vessel is { IsDisposed: false, HasLaunched: true } && crewed.Contains(vessel.Id) && Contracts.ContractRuntime.Sight(vessel, state) is var sight)
                    flying.Add((sight.Vessel, sight.Body, sight.Situation));
            CampaignRuntime.Enqueue(s => new(Pass(s, seen, flying), null));
        }
        catch (Exception e) { Log.Error("[Crew] pass skipped: " + e); }
    }

    /// <summary>The game's list kept to the campaign's: a character for each one hired, and no seat for anyone else.</summary>
    private static void Mirror(CrewRoster roster, KittenRosterData game)
    {
        var now = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in roster.Members)
        {
            if (member is not { Hired: true, Status: not RosterStatus.Dead }) continue;
            now.Add(member.Name);
            if (game.Find(member.Name) is not { } kitten) game.Kittens.Add(new KittenRosterEntryData(member.Name, Character(member)));
            // Just hired (or hired again): fit to fly, whatever the list said of that name before.
            // (Not one the game retired for the lifetime radiation dose: that stands.)
            else if (!hired.Contains(member.Name) && !kitten.Kia && !kitten.HasReachedLifetimeDoseLimit) kitten.Retired = false;
            // Living at a colony: no seat on a vessel until recalled.
            bool posted = member.Vessel?.StartsWith(ColonyBerth, StringComparison.Ordinal) == true;
            if (posted ? colonists.Add(member.Name) : colonists.Remove(member.Name))
                if (game.Find(member.Name) is { Kia: false, AssignedToVehicle: false } at) at.Retired = posted;
        }
        foreach (var kitten in game.Kittens)
            if (!now.Contains(kitten.Name) && !kitten.AssignedToVehicle && !kitten.Kia) kitten.Retired = true;
        hired = now;
    }

    /// <summary>The character that plays a crew member: one named after them where a mod has it, any other otherwise, the same each time.</summary>
    private static string Character(Kerbal member)
    {
        // The game keeps its list of characters to itself.
        var all = (AccessTools.Field(typeof(ModLibrary), "AllCharacters")?.GetValue(null) as SerializedCollection<CharacterReference>)
            ?.GetList().Where(c => !c.Test && !c.LoadFailed).ToList();
        if (all is not { Count: > 0 }) return "";
        string first = member.Name.Split(' ')[0];
        var own = all.FirstOrDefault(c => c.Id.Contains(first, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(c => first.Length > 3 && c.Id.Contains(first[..3], StringComparison.OrdinalIgnoreCase) && c.Id.Contains("Ker", StringComparison.OrdinalIgnoreCase));
        return (own ?? all[(KspRandom.Hash(member.Name) & int.MaxValue) % all.Count]).Id;
    }

    /// <summary>One pass over what the game did with the crew, as one campaign command.</summary>
    private static CampaignState Pass(CampaignState state, List<(string Name, bool Dead, string Vessel)> seen,
        List<(string Vessel, string Body, Core.Contracts.FlightSituation Situation)> flying)
    {
        var content = CampaignRuntime.Content;
        state = CrewRules.Tick(state, content);
        foreach (var (name, dead, _) in seen)
            if (dead && state.Crew.Find(name) is { Status: not RosterStatus.Dead })
            {
                state = CrewRules.Killed(state, content, name);
                TimedAlert.CreateWarning($"{name} is dead.");
            }
        foreach (var vessel in seen.Where(s => !s.Dead && s.Vessel.Length > 0).GroupBy(s => s.Vessel, StringComparer.Ordinal))
            state = CrewRules.Aboard(state, vessel.Key, [.. vessel.Select(s => s.Name)]);
        foreach (var (name, dead, vessel) in seen)
            if (!dead && vessel.Length == 0 && state.Crew.Find(name)?.Vessel?.StartsWith(ColonyBerth, StringComparison.Ordinal) != true)
                state = CrewRules.Returned(state, name);
        foreach (var (vessel, body, situation) in flying) state = CrewRules.Observe(state, vessel, body, situation);

        if (flags >= 0)
            for (int i = flags; i < state.Flags.Length; i++) state = CrewRules.LogFor(state, state.Flags[i].PlantedBy, CrewRules.PlantFlag, state.Flags[i].Body);
        flags = state.Flags.Length;
        return state;
    }
}
