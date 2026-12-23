using System.Collections.Concurrent;
using System.Text.Json;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Owns the live campaign. The state is an immutable snapshot swapped on the main thread at one safe
/// point (after the game has published a simulation step); workers and the UI only ever read a snapshot.
/// </summary>
internal static class CampaignRuntime
{
    internal sealed record Settings(CampaignMode NewGameMode = CampaignMode.Campaign, Tracking.Transit TrackingTransition = Tracking.Transit.Fly,
        LinkView LinkView = LinkView.Path, PanelOptions? Panel = null);

    private static readonly JsonSerializerOptions SettingsJson = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    internal static Settings kept = new();
    private static string keptPath = "";

    /// <summary>How the tracking station's view gets there and back; a change is written to settings.json at once.</summary>
    internal static Tracking.Transit TrackingTransition
    {
        get => kept.TrackingTransition;
        set
        {
            if (value == kept.TrackingTransition) return;
            Keep(kept with { TrackingTransition = value });
        }
    }

    /// <summary>Which links the map shows (RelayMap); kept like the rest.</summary>
    internal static LinkView LinkView
    {
        get => kept.LinkView;
        set
        {
            if (value != kept.LinkView) Keep(kept with { LinkView = value });
        }
    }

    /// <summary>How the vessel panel is set up (its size, screen effects, colours, typeface, pointer); kept like the rest.</summary>
    internal static PanelOptions Panel
    {
        get => kept.Panel ?? DefaultPanel;
        set
        {
            if (value != Panel) Keep(kept with { Panel = value });
        }
    }
    private static readonly PanelOptions DefaultPanel = new();

    private static void Keep(Settings settings)
    {
        kept = settings;
        try { if (keptPath.Length > 0) File.WriteAllText(keptPath, JsonSerializer.Serialize(kept, SettingsJson)); }
        catch (Exception e) { Log.Error($"campaign.json not written: {e.Message}"); }
    }

    /// <summary>
    /// The settings as kept. A value this build no longer knows (a choice since renamed) costs only the entry it
    /// is in, which goes back to its default; a file that cannot be read at all costs the settings, never the mod.
    /// </summary>
    private static Settings? ReadSettings(string path)
    {
        try
        {
            var kept = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            while (kept is not null)
                try { return kept.Deserialize<Settings>(SettingsJson); }
                catch (JsonException e) when (e.Path?.TrimStart('$', '.').Split('.', '[')[0] is { Length: > 0 } entry && kept.Remove(entry))
                {
                    Log.Error($"settings.json: {entry} not understood, back to its default.");
                }
        }
        catch (Exception e) { Log.Error($"settings.json not read: {e.Message}"); }
        return null;
    }

    private static readonly ConcurrentQueue<Func<CampaignState, Outcome>> Commands = new();
    private static volatile CampaignState? state;
    private static volatile string fault = "";
    private static bool contentCheckedAgainstGame;

    private static volatile CampaignContent content = null!;
    private static CampaignContent installedContent = null!;
    /// <summary>The rules before they follow the system in play: the installed ones, or a scenario's.</summary>
    private static CampaignContent rules = null!;

    internal static CampaignContent Content => content;
    internal static CampaignMode NewGameMode { get; set; }

    /// <summary>The live campaign, or null when the loaded universe carries none (a save made without the mod).</summary>
    internal static CampaignState? State => state;

    /// <summary>Non-empty once the campaign simulation has stopped itself after an internal error.</summary>
    internal static string Fault => fault;

    /// <summary>The most recent refusal or confirmation, for the campaign window.</summary>
    internal static string Notice { get; private set; } = "";
    internal static void Say(string notice) => Notice = notice;

    internal static void Initialize(string modDirectory)
    {
        var campaign = CampaignContent.Load(File.ReadAllText(Path.Combine(modDirectory, "campaign.json")));
        content = rules = installedContent = ShippedContent = campaign.WithAchievements(Milestones.MilestoneInstallation.Load(modDirectory));
        Contracts.ContractRuntime.Load(modDirectory);
        var settings = new Settings();
        string settingsPath = keptPath = ModFolders.Setting("campaign.json");
        if (File.Exists(settingsPath)) settings = ReadSettings(settingsPath) ?? settings;
        kept = settings;
        NewGameMode = settings.NewGameMode;
    }

    /// <summary>The content shipped with the mod, whatever a test session runs with.</summary>
    internal static CampaignContent ShippedContent { get; private set; } = null!;

    /// <summary>Scenario seam: replace the installed content for the whole session. Before any universe exists.</summary>
    internal static void UseContent(CampaignContent replacement) => content = rules = installedContent = KspBiomes.Attach(replacement);

    /// <summary>Scenario seam: run with different rule numbers, or pass null to return to the installed content. Main thread.</summary>
    internal static void OverrideContent(CampaignContent? replacement)
    {
        content = rules = replacement is null ? installedContent : KspBiomes.Attach(replacement);
        if (replacement is null) AdoptHome();
        else content = UnderSignalRules(rules);
        OrbitEvents.Reset();
    }

    /// <summary>
    /// What the size of the system in play makes of every range, before the player's own signal rules. The game's
    /// network is held to it as well (<see cref="GameNetwork"/>).
    /// </summary>
    internal static double SystemRangeScale { get; private set; } = 1;
    private static (float Range, float Station) signalRules = (1, 1);

    /// <summary>Rules sized for the system, under the game's signal rules as the player has them now.</summary>
    private static CampaignContent UnderSignalRules(CampaignContent sized)
    {
        var comms = Universe.Rules.Comms;
        SystemRangeScale = sized.Link.RangeScale;
        signalRules = (comms.RangeScale, comms.GroundStationScale);
        return sized.WithSignalScales(comms.RangeScale, comms.GroundStationScale);
    }

    /// <summary>The player changed the game's signal rules (its range or ground station scale): the link follows. Main thread.</summary>
    internal static void FollowSignalRules()
    {
        var comms = Universe.Rules.Comms;
        if ((comms.RangeScale, comms.GroundStationScale) == signalRules) return;
        if (ReferenceEquals(rules, installedContent)) AdoptHome();
        else content = UnderSignalRules(rules);
        OrbitEvents.Reset();
    }

    /// <summary>A new game asked for from a menu: a new campaign of that mode, whatever the settings say. Main thread only.</summary>
    internal static void StartNew(CampaignMode mode)
    {
        NewGameMode = mode;
        StartNew();
    }

    /// <summary>What a menu chose for the careers started from now on (none: the usual), and the funds they start with.</summary>
    internal static CareerOptions? NextOptions { get; set; }
    internal static double? NextFunds { get; set; }

    /// <summary>A new universe starts a new campaign.</summary>
    internal static void StartNew()
    {
        AdoptHome();
        ActionGroups.Groups.Loaded.Clear();  // a new universe's vehicles are not the last one's, whatever their names
        Replace(CampaignState.New(Content, NewGameMode, Universe.GetElapsedSeconds(), NextOptions, NextFunds));
    }

    /// <summary>The rules follow the home body and the size of the system in play: Kerbin in the Kerbol system. They carry the mods' biome maps.</summary>
    private static void AdoptHome()
    {
        content = UnderSignalRules(Universe.CurrentSystem?.HomeBody is { } home ? rules.ForHome(home.Id, Physics.PhysicsRuntime.Active.World) : rules);
        content = Colonies.ColonyRuntime.Attach(Strategies.StrategyRuntime.Attach(Crew.CrewRuntime.Attach(Contracts.ContractRuntime.Attach(KspBiomes.Attach(content)))));
    }

    /// <summary>Installs the campaign restored from a save (or none). Main thread only.</summary>
    internal static void Replace(CampaignState? restored)
    {
        Milestones.MilestoneRuntime.Reset(restored);
        AdoptHome();
        Commands.Clear();
        SimulationBridge.Reset();
        EquipmentIndex.Reset();
        OrbitEvents.Reset();
        ConditionsMonitor.Reset();
        Missions.Reset();
        Contracts.ContractRuntime.Reset();
        Crew.CrewRuntime.Reset();
        Colonies.ColonyRuntime.Reset();
        Resources.ResourceRuntime.Reset();
        Resources.ProcessRuntime.Reset();
        Resources.VesselWork.Reset();
        Crew.StressRuntime.Reset();
        Observation.ScanRuntime.Reset();
        Observation.MapPicture.Reset();
        Notice = "";
        state = restored;
    }

    /// <summary>Re-indexes equipment against the parts that exist right now. Main thread only.</summary>
    internal static void RefreshEquipment()
    {
        if (state is not { } current || Universe.CurrentSystem is null) return;
        state = current = EquipmentIndex.Refresh(current);
        ConditionsMonitor.Refresh(current);
    }

    /// <summary>Queues a player command; it is applied at the next safe point. Callable from any thread.</summary>
    internal static void Enqueue(Func<CampaignState, Outcome> command) => Commands.Enqueue(command);

    /// <summary>
    /// Applies a command at once, for a game event that cannot wait for the next safe point (the parts it reads are
    /// about to go). Main thread only.
    /// </summary>
    internal static void ApplyNow(Func<CampaignState, Outcome> command)
    {
        if (state is not { } current) return;
        try
        {
            var outcome = command(current);
            state = outcome.State;
            if (outcome.Error is { } error) TimedAlert.CreateWarning(Notice = error);
        }
        catch (Exception e) { Fail("main thread", e); }
    }

    internal static void SetInstrument(PartKey part, string experimentId, bool enabled) =>
        Enqueue(s => CampaignRules.SetInstrumentEnabled(s, part, experimentId, enabled));

    internal static void SetTransmitter(PartKey part, bool enabled) =>
        Enqueue(s => CampaignRules.SetTransmitterEnabled(s, Content, part, enabled));

    internal static void SetSetup(Vehicle vessel, PartKey part, int slot, string experimentId) => Enqueue(s =>
        ConditionsMonitor.Sample(vessel) is { } conditions
            ? CampaignRules.SetSetup(s, Content, part, slot, experimentId, conditions)
            : new(s, "That vessel is not ready yet."));

    internal static void Recover(Vehicle vessel) => Enqueue(s =>
    {
        if (!EquipmentIndex.ByVessel.TryGetValue(vessel, out var parts) || ConditionsMonitor.Sample(vessel) is not { } conditions)
            return new(s, "That vessel no longer exists.");
        var outcome = CampaignRules.Recover(s, Content, parts.Select(p => p.Key), conditions);
        if (outcome.Ok) Notice = $"Recovered {outcome.State.ScienceEarned - s.ScienceEarned:0.0} science from {vessel.Id}.";
        return outcome with { State = Milestones.MilestoneRuntime.ScienceCommitted(s, outcome.State, vessel.Id, conditions.Aboard.Count > 0) };
    });

    internal static void Purchase(string nodeId) => Enqueue(s =>
    {
        var outcome = CampaignRules.Purchase(s, Content, nodeId);
        if (outcome.Ok) Notice = $"Researched {Content.Node(nodeId).Title}.";
        return outcome;
    });

    internal static void UpgradeFacility(string facilityId) => Enqueue(s =>
    {
        var outcome = CampaignRules.UpgradeFacility(s, Content, facilityId);
        if (outcome.Ok && Content.TryFacility(facilityId, out var facility))
            Notice = $"{facility.Title} is now level {outcome.State.FacilityLevel(facilityId)}.";
        return outcome;
    });

    /// <summary>
    /// Switches the running campaign between career rules and sandbox (every part and experiment available,
    /// no research). Research and science are kept either way; what was built in sandbox stays built.
    /// </summary>
    internal static void SetMode(CampaignMode mode) => Enqueue(s =>
    {
        if (s.Mode != mode) Notice = mode == CampaignMode.Sandbox ? "Sandbox: every part is available." : "Back to the campaign's research.";
        return new(s with { Mode = mode }, null);
    });

    internal static void SetLinkOverride(LinkOverride value) => Enqueue(s => new(s with { LinkOverride = value }, null));

    internal static void Fail(string context, Exception e)
    {
        if (fault.Length > 0) return;
        fault = $"Science simulation stopped ({context}): {e.Message}";
        Log.Error(fault + Environment.NewLine + e);
    }

    /// <summary>
    /// Main thread, immediately after the game applied a simulation step: fold in what the step produced
    /// and reconcile equipment with the parts that now exist.
    /// </summary>
    internal static void PublishStep()
    {
        if (!Program.IsLoaded || Universe.CurrentSystem is null || state is not { } current) return;
        try
        {
            if (!contentCheckedAgainstGame)
            {
                contentCheckedAgainstGame = true;
                CheckContentAgainstGame();
            }
            state = EquipmentIndex.Refresh(SimulationBridge.CommitPublished(current));
        }
        catch (Exception e) { Fail("main thread", e); }
    }

    /// <summary>Main thread, same safe point: apply queued player commands, then bound the next step.</summary>
    internal static void ApplyCommands()
    {
        if (!Program.IsLoaded || Universe.CurrentSystem is null) return;
        var current = state;
        if (current is null)
        {
            Commands.Clear();
            PartPalette.Sync(null);
            return;
        }
        try
        {
            while (Commands.TryDequeue(out var command))
            {
                var outcome = command(current);
                current = outcome.State;
                if (outcome.Error is { } error)
                {
                    Notice = error;
                    TimedAlert.CreateWarning(error);
                }
            }
            state = current = PartAnimations.Sync(current);
            PartPalette.Sync(current);
            ConditionsMonitor.Refresh(current);
            if (fault.Length == 0) StepLimiter.Apply(current);
        }
        catch (Exception e) { Fail("main thread", e); }
    }

    private static void CheckContentAgainstGame()
    {
        var missing = Content.TechNodes.SelectMany(n => n.Parts).Where(id => FindPart(id) is null).Take(5).ToArray();
        if (missing.Length > 0)
            throw new ContentException("campaign.json references parts this game build does not have: " + string.Join(", ", missing));
    }

    private static readonly ConcurrentDictionary<string, PartTemplate?> PartTemplates = new(StringComparer.Ordinal);

    /// <summary>The native template for a part id, or null. The game's lookup throws for unknown ids, so results are cached.</summary>
    internal static PartTemplate? FindPart(string partId) => PartTemplates.GetOrAdd(partId, static id =>
    {
        try { return ModLibrary.Get<PartTemplate>(id); }
        catch (NullReferenceException) { return null; }
    });

    internal static string PartName(string partId) =>
        FindPart(partId) is { DisplayName: { Length: > 0 } name } ? name : partId;
}

internal static class Log
{
    internal static void Info(string message) => Console.WriteLine("[ScienceCampaign] " + message);
    internal static void Error(string message) => Console.Error.WriteLine("[ScienceCampaign] " + message);
}
