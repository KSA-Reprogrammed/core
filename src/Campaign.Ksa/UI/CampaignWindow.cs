using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>
/// The campaign's debug window: the career's state by tab, and the sandbox switch. Drawn only when ticked (DebugMode,
/// Alt+F12); open or closed, never collapsed: its close box unticks it.
/// </summary>
internal static class CampaignWindow
{
    private static readonly float4 Warning = new(1f, 0.72f, 0.25f, 1f);
    private static readonly float4 Good = new(0.45f, 0.9f, 0.55f, 1f);

    internal static void Draw(string initializationError)
    {
        if (!Program.IsLoaded) return;
        ImGui.SetNextWindowPos(new float2(1200, 110), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(760, 620), ImGuiCond.FirstUseEver);
        bool visible = ImGui.Begin("Science Campaign", ref DebugMode.CampaignWindow, ImGuiWindowFlags.NoCollapse);
        try
        {
            if (!visible) return;
            if (initializationError.Length > 0)
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(Warning, "The campaign mod could not start: " + initializationError);
                ImGui.PopTextWrapPos();
                return;
            }
            if (CampaignRuntime.State is not { } state)
            {
                ImGui.TextWrapped("This universe has no campaign (it was saved without the mod). Science and launch restrictions are inactive; start a new game to begin a campaign.");
                DrawMessages();
                return;
            }

            ImGui.Text($"Science {state.ScienceBalance:0.0} available | {state.ScienceEarned:0.0} earned");
            if (CampaignRuntime.Content.Economy.Facilities.Count > 0 && !(state.Mode == CampaignMode.Sandbox))
                ImGui.Text($"Funds {state.Funds.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture)} | Reputation {state.Reputation:0}");
            ImGui.SameLine();
            bool sandbox = state.Mode == CampaignMode.Sandbox;
            if (ImGui.Checkbox("Sandbox (all parts)", ref sandbox))
                CampaignRuntime.SetMode(sandbox ? CampaignMode.Sandbox : CampaignMode.Campaign);
            ImGui.SameLine();
            if (ImGui.Button(TechGraph.Visible ? "Close research chart" : "Research chart")) TechGraph.Visible = !TechGraph.Visible;
            ImGui.SameLine();
            if (ImGui.Button($"Flags ({state.Flags.Length})")) Flags.ListVisible = !Flags.ListVisible;
            ImGui.SameLine();
            int unread = state.Milestones.Unseen;
            string badge = unread > 0 ? $" (+{unread})" : "";
            if (unread > 0) ImGui.PushStyleColor(ImGuiCol.Text, in Warning);
            if (ImGui.Button($"Milestones ({state.Milestones.Entries.Length}){badge}"))
            {
                if (Milestones.MilestonesBoard.Visible) Milestones.MilestonesBoard.Close();
                else Milestones.MilestonesBoard.Open();
            }
            if (unread > 0) ImGui.PopStyleColor();
            DrawMessages();
            if (!ImGui.BeginTabBar("CampaignTabs")) return;
            if (ImGui.BeginTabItem("Mission")) { DrawMission(state); ImGui.EndTabItem(); }
            if (CampaignRuntime.Content.Contracts.Packs.Count > 0 && ImGui.BeginTabItem("Contracts")) { Contracts.MissionControl.DrawList(state); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Research")) { DrawResearch(state); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Archive")) { DrawArchive(state); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Milestones"))
            {
                Milestones.MilestonesBoard.Compact(state, CampaignRuntime.Content);
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        finally { ImGui.End(); }
    }

    private static string warned = "";

    /// <summary>
    /// While this window is not drawn: the problems it shows that the game says nowhere else (the
    /// mod could not start, the science simulation stopped), each once as the game's own warning.
    /// </summary>
    internal static void Warn(string initializationError)
    {
        bool failed = initializationError.Length > 0;
        string problem = failed ? initializationError : CampaignRuntime.Fault;
        if (problem.Length == 0 || problem == warned || !Program.IsLoaded) return;
        warned = problem;
        TimedAlert.CreateWarning(failed ? "The campaign mod could not start: " + problem : problem, 10);
    }

    private static void DrawMessages()
    {
        ImGui.PushTextWrapPos(0);
        if (CampaignRuntime.Fault.Length > 0) ImGui.TextColored(Warning, CampaignRuntime.Fault);
        if (SaveIntegration.Error.Length > 0) ImGui.TextColored(Warning, SaveIntegration.Error);
        if (LaunchGuard.LastRefusal.Length > 0) ImGui.TextColored(Warning, LaunchGuard.LastRefusal);
        if (CampaignRuntime.Notice.Length > 0) ImGui.TextDisabled(CampaignRuntime.Notice);
        ImGui.PopTextWrapPos();
    }

    private static void DrawMission(CampaignState state)
    {
        var content = CampaignRuntime.Content;
        if (state.LinkOverride != LinkOverride.None)
            ImGui.TextColored(Warning, $"Test override active: every vessel is {(state.LinkOverride == LinkOverride.Linked ? "linked" : "unlinked")}.");

        bool any = false;
        foreach (var (vessel, parts) in EquipmentIndex.ByVessel)
        {
            if (vessel.IsDisposed || ConditionsMonitor.Sample(vessel) is not { } conditions) continue;
            any = true;
            ImGui.PushID(vessel.Id);
            var situation = Situations.Classify(content.Body(conditions.Body.Id), conditions);
            string biome = content.BiomeAt(conditions.Body.Id, conditions.LatitudeDegrees, conditions.LongitudeDegrees);
            ImGui.SeparatorText($"{vessel.Id}{(ReferenceEquals(vessel, Program.ControlledVehicle) ? " (controlled)" : "")} | {conditions.Body.Id}: {situation.Title()}{(biome.Length > 0 ? ", " + Situations.BiomeTitle(biome) : "")}");

            var (capacity, charge) = NativeCircuit.Read(vessel, parts[0].Part);
            ImGui.Text($"Battery {charge:0} / {capacity:0} J");
            DrawLink(state, content, parts, conditions);
            DrawStorage(state, content, vessel, parts, conditions);

            bool atHome = state.Mode == CampaignMode.Sandbox || CampaignRules.AtHome(content, conditions);
            foreach (var part in parts)
            {
                if (!state.Equipment.TryGetValue(part.Key, out var equipment)
                    || !content.TryEquipment(equipment.PartId, out var definition)) continue;
                if (equipment.Instruments.IsEmpty && definition.Slots is null && definition.Transmitter is null) continue; // Storage only.
                ImGui.PushID((int)part.Part.InstanceId);
                ImGui.Text(part.Part.DisplayName is { Length: > 0 } name ? name : CampaignRuntime.PartName(equipment.PartId));
                ImGui.Indent();
                foreach (var (id, instrument) in equipment.Instruments)
                    DrawInstrument(state, content, part.Key, content.Experiment(id), instrument, conditions);
                if (definition.Slots is { } slots) DrawSlots(state, content, vessel, part.Key, equipment, slots, atHome);
                if (definition.Transmitter is { } transmitter) DrawTransmitter(content, part, equipment, transmitter);
                ImGui.Unindent();
                ImGui.PopID();
            }
            ImGui.PopID();
        }
        if (!any) ImGui.TextDisabled("No vessel carries science equipment.");
    }

    private static void DrawLink(CampaignState state, CampaignContent content, EquipmentPart[] parts, VesselConditions conditions)
    {
        var antennas = new List<TransmitterDefinition>();
        bool carried = false;
        foreach (var part in parts)
            if (state.Equipment.TryGetValue(part.Key, out var equipment) && content.TryEquipment(equipment.PartId, out var definition)
                && definition.Transmitter is { } transmitter)
            {
                carried = true;
                if (equipment.TransmitterEnabled) antennas.Add(transmitter);
            }
        if (!carried)
        {
            ImGui.TextColored(Warning, "No antenna: data stays on board until the vessel is recovered.");
            return;
        }
        var quality = LinkRules.Quality(Relays.Settings, antennas, conditions.Link);
        string range = $"range {quality.MaxRangeMeters / 1000:N0} km", to = conditions.Link.ViaRelay ? "Link by relay" : "Link to home";
        switch (quality.Status)
        {
            case TransmissionStatus.Sending:
                ImGui.Text($"{to}: signal {quality.Strength:P0}, {quality.MbPerSecond * 1000:0.###} kB/s | {conditions.Link.DistanceMeters / 1000:N0} km of {range}");
                break;
            case TransmissionStatus.NoLink: ImGui.TextColored(Warning, "Link to home: hidden behind a body"); break;
            case TransmissionStatus.OutOfRange: ImGui.TextColored(Warning, $"Link to home: out of range ({conditions.Link.DistanceMeters / 1000:N0} km, {range})"); break;
            default: ImGui.TextDisabled("Link to home: every antenna is switched off"); break;
        }
    }

    /// <summary>"larger drive on ..." for each part whose storage grows with the node: one line, counted, when many.</summary>
    internal static IEnumerable<string> DriveUpgrades(CampaignContent content, string node)
    {
        var parts = content.Equipment.Where(e => e.Drive?.Upgrades?.Any(u => u.Node == node) == true).Select(e => CampaignRuntime.PartName(e.PartId)).ToList();
        if (parts.Count > 0) yield return parts.Count <= 3 ? "larger drive on " + string.Join(", ", parts) : $"larger drives on {parts.Count} parts";
    }

    private static void DrawStorage(CampaignState state, CampaignContent content, Vehicle vessel, EquipmentPart[] parts, VesselConditions conditions)
    {
        double files = 0, fileCapacity = 0, samples = 0, sampleCapacity = 0;
        foreach (var part in parts)
        {
            if (!state.Equipment.TryGetValue(part.Key, out var equipment) || !content.TryEquipment(equipment.PartId, out var definition)) continue;
            files += VesselSimulation.Stored(content, equipment, samples: false);
            samples += VesselSimulation.Stored(content, equipment, samples: true);
            var (data, sampleMb) = definition.Drive?.Capacity(state.UnlockedNodes, state.Mode) ?? (0, 0);
            fileCapacity += data;
            sampleCapacity += sampleMb;
        }
        ImGui.Text($"Storage: files {files:0.###} / {fileCapacity:0.###} MB | samples {samples / DriveDefinition.MbPerSampleSlot:0.##} / {sampleCapacity / DriveDefinition.MbPerSampleSlot:0} slots");
        if (CampaignRules.AtHome(content, conditions) && files + samples > VesselSimulation.DataEpsilon)
        {
            ImGui.SameLine();
            if (ImGui.Button("Recover data")) CampaignRuntime.Recover(vessel);
        }
        // The game's own recovery, with what it would pay said before it is asked for.
        if (vessel.CanRecover)
        {
            string paid = state.Mode == CampaignMode.Sandbox ? ""
                : $": +{Economy.Refund(vessel).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture)} funds ({Economy.RecoveryShare(vessel):P0})";
            if (ImGui.Button($"Recover vessel{paid}##{vessel.Id}")) vessel.Recover();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Ends the flight: crew and data come home, and the vessel pays back its parts and remaining propellant.\nAll of it within 10 km of a launch pad, less the farther away it came down.");
        }
    }

    private static void DrawInstrument(CampaignState state, CampaignContent content, PartKey key, ExperimentDefinition experiment,
        InstrumentState instrument, VesselConditions conditions)
    {
        ImGui.PushID(experiment.Id);
        if (ImGui.Button(instrument.Enabled ? "Stop" : "Start")) CampaignRuntime.SetInstrument(key, experiment.Id, !instrument.Enabled);
        ImGui.SameLine();
        ImGui.Text($"{experiment.Title} | {content.Joules(experiment.EcPerSecond):0.##} W | {Describe(instrument.Status, instrument.Enabled)}");
        if (content.SubjectFor(experiment, conditions, out var obstacle) is { } subject)
        {
            double value = content.SubjectValue(subject);
            double remaining = VesselSimulation.RemainingToCollect(content, state, subject);
            ImGui.ProgressBar((float)Math.Clamp(1 - remaining / experiment.DataMb, 0, 1), new float2(220, 0));
            ImGui.SameLine();
            ImGui.Text($"{state.Credited(subject):0.0#} / {value:0.0#} science here{(experiment.IsSample ? " (sample: needs recovery)" : "")}");
        }
        else
            ImGui.TextDisabled(obstacle == CollectionStatus.Requirement
                ? $"Needs an orbit inclined {experiment.MinInclination ?? 0:0}-{experiment.MaxInclination ?? 180:0} degrees."
                : "Works: " + string.Join(", ", content.Rules(experiment).Select(r => r.Situation.Title())) + BodyNote(experiment));
        ImGui.PopID();
    }

    private static string BodyNote(ExperimentDefinition experiment) => experiment.Bodies switch
    {
        BodyFilter.Atmospheric => "; bodies with an atmosphere only",
        BodyFilter.NotStar => "; not at a star",
        _ => ""
    };

    private static void DrawSlots(CampaignState state, CampaignContent content, Vehicle vessel, PartKey key,
        EquipmentState equipment, SlotDefinition slots, bool atHome)
    {
        int count = CampaignContent.SlotCount(slots, state.UnlockedNodes, state.Mode);
        for (int slot = 0; slot < count; slot++)
        {
            string current = slot < equipment.Setups.Length ? equipment.Setups[slot] : "";
            ImGui.BeginDisabled(!atHome);
            ImGui.SetNextItemWidth(260);
            if (ImGui.BeginCombo($"Slot {slot + 1}", current.Length > 0 ? content.Experiment(current).Title : "Empty"))
            {
                if (ImGui.Selectable("Empty", current.Length == 0)) CampaignRuntime.SetSetup(vessel, key, slot, "");
                foreach (var setup in content.Group(slots.Group).Setups)
                {
                    if (!CampaignRules.SetupAvailable(state, setup)) continue;
                    if (ImGui.Selectable(content.Experiment(setup.ExperimentId).Title, setup.ExperimentId == current))
                        CampaignRuntime.SetSetup(vessel, key, slot, setup.ExperimentId);
                }
                ImGui.EndCombo();
            }
            ImGui.EndDisabled();
        }
        if (!atHome) ImGui.TextDisabled($"Slots can be changed on the ground at {content.HomeBody}.");
    }

    private static void DrawTransmitter(CampaignContent content, EquipmentPart part, EquipmentState equipment, TransmitterDefinition transmitter)
    {
        // A deployable antenna is extended or not, and separately transmitting or not; only an extended one can transmit.
        var deployment = PartAnimations.DeploymentOf(part.Part);
        if (deployment is { } stands)
        {
            bool moving = stands is not (KeyframeAnimationModule.DeploymentState.Retracted or KeyframeAnimationModule.DeploymentState.Deployed);
            ImGui.BeginDisabled(moving);
            if (ImGui.Button(stands switch
                {
                    KeyframeAnimationModule.DeploymentState.Retracted => "Extend",
                    KeyframeAnimationModule.DeploymentState.Deployed => "Retract",
                    KeyframeAnimationModule.DeploymentState.Deploying => "Extending...",
                    KeyframeAnimationModule.DeploymentState.Retracting => "Retracting...",
                    _ => "Broken"
                }))
                PartAnimations.Move(part.Part, stands == KeyframeAnimationModule.DeploymentState.Retracted);
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        bool ready = deployment is null or KeyframeAnimationModule.DeploymentState.Deployed;
        if (ready)
        {
            bool transmit = equipment.TransmitterEnabled;
            if (ImGui.Checkbox("Transmit", ref transmit)) CampaignRuntime.SetTransmitter(part.Key, transmit);
            ImGui.SameLine();
        }
        string status = ready ? Describe(equipment.Transmission, equipment.TransmitterEnabled) : "Not extended";
        ImGui.Text($"Antenna {transmitter.MbPerSecond * 1000:0.###} kB/s | {content.Joules(transmitter.EcPerSecond * content.Link.ActiveEcFactor):0.##} W sending | {status} | sent {equipment.TransmittedMb:0.###} MB");
    }

    private static void DrawResearch(CampaignState state)
    {
        var content = CampaignRuntime.Content;
        foreach (var node in content.TechNodes)
        {
            if (content.IsEmpty(node)) continue;  // nothing to research there
            var status = CampaignRules.Status(state, content, node);
            ImGui.PushID(node.Id);
            ImGui.SeparatorText(node.Title);
            switch (status)
            {
                case NodeStatus.Purchased: ImGui.TextColored(Good, "Researched"); break;
                case NodeStatus.Available: ImGui.Text($"Cost {node.ScienceCost:0.#} science"); break;
                case NodeStatus.InsufficientScience: ImGui.TextColored(Warning, $"Cost {node.ScienceCost:0.#} science; {node.ScienceCost - state.ScienceBalance:0.#} more needed"); break;
                default:
                    ImGui.TextDisabled($"Cost {node.ScienceCost:0.#} science; requires "
                        + string.Join(node.AnyPrerequisite ? " or " : " and ", node.Prerequisites.Select(p => content.Node(p).Title)));
                    break;
            }
            if (status != NodeStatus.Purchased && state.Mode == CampaignMode.Campaign)
            {
                ImGui.SameLine();
                ImGui.BeginDisabled(status != NodeStatus.Available);
                if (ImGui.Button("Research")) CampaignRuntime.Purchase(node.Id);
                ImGui.EndDisabled();
            }
            ImGui.PushTextWrapPos(0);
            if (node.Parts.Count > 0)
                ImGui.TextDisabled(node.Parts.Count <= 8
                    ? "Parts: " + string.Join(", ", node.Parts.Select(CampaignRuntime.PartName))
                    : $"Parts: {node.Parts.Count}");
            var extras = content.SetupGroups.SelectMany(g => g.Setups).Where(s => s.Node == node.Id)
                .Select(s => content.Experiment(s.ExperimentId).Title)
                .Concat(content.Equipment.Where(e => e.Slots?.Upgrades?.Any(u => u.Node == node.Id) == true)
                    .Select(e => "extra slot on " + CampaignRuntime.PartName(e.PartId)))
                .Concat(DriveUpgrades(content, node.Id))
                .Distinct().ToArray();
            if (extras.Length > 0) ImGui.TextDisabled("Also unlocks: " + string.Join(", ", extras));
            ImGui.PopTextWrapPos();
            ImGui.PopID();
        }
    }

    private static void DrawArchive(CampaignState state)
    {
        var content = CampaignRuntime.Content;
        if (state.CreditedScience.IsEmpty)
        {
            ImGui.TextDisabled("No science delivered yet.");
            return;
        }
        if (!ImGui.BeginTable("Archive", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH)) return;
        ImGui.TableSetupColumn("Experiment");
        ImGui.TableSetupColumn("Where");
        ImGui.TableSetupColumn("Science");
        ImGui.TableHeadersRow();
        foreach (var (subject, credited) in state.CreditedScience)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.Text(content.Experiment(subject.ExperimentId).Title);
            ImGui.TableNextColumn(); ImGui.Text($"{subject.BodyId}, {subject.Situation.Title()}{(subject.Biome.Length > 0 ? ", " + Situations.BiomeTitle(subject.Biome) : "")}");
            ImGui.TableNextColumn(); ImGui.Text($"{credited:0.0#} / {content.SubjectValue(subject):0.0#}");
        }
        ImGui.EndTable();
    }

    private static string Describe(CollectionStatus status, bool enabled) => status switch
    {
        CollectionStatus.Running => "Running",
        CollectionStatus.WrongSituation => "Waiting: cannot run here",
        CollectionStatus.Requirement => "Waiting: orbit requirement not met",
        CollectionStatus.SubjectComplete => "Waiting: nothing left to learn here",
        CollectionStatus.DriveFull => "Waiting: storage full",
        CollectionStatus.NoPower => "Waiting: no power",
        CollectionStatus.Depleted => "Sample used up",
        CollectionStatus.NoCrew => "Waiting: needs crew aboard",
        CollectionStatus.Locked => "Waiting: a building is not yet at the level it needs",
        _ => enabled ? "Starting" : "Stopped"
    };

    private static string Describe(TransmissionStatus status, bool enabled) => status switch
    {
        TransmissionStatus.Sending => "Sending",
        TransmissionStatus.NoLink => "Home is hidden",
        TransmissionStatus.OutOfRange => "Out of range",
        TransmissionStatus.NoData => "Idle: nothing to send",
        TransmissionStatus.NoPower => "No power",
        _ => enabled ? "Starting" : "Off"
    };
}
