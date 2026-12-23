using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>Wires the campaign into the game; all behaviour lives in the classes it installs.</summary>
public sealed class CampaignMod
{
    private const string HarmonyId = "KsaReprogrammed.Campaign";
    private static string initializationError = "";
    private Harmony? harmony;

    public void Initialize()
    {
        try
        {
            string directory = ModFolders.Content;
            CampaignRuntime.Initialize(directory);
            harmony = new Harmony(HarmonyId);
            DebugMode.Install(harmony);
            TextureBudget.Install(harmony);
            TexturePaths.Install(harmony);
            PackedSounds.Install(harmony);
            ThumbnailPace.Install(harmony);
            DescriptorBudget.Install(harmony);
            KsaShared.TessellationBudget.Install(harmony);
            ClutterShaders.Install(harmony);
            ProfilerRoom.Install(harmony);
            Physics.PhysicsRuntime.Install(harmony, directory);
            KspAtmospheres.Install(harmony);
            KerbolSky.Install(harmony);
            MoonsOfMoons.Install(harmony);
            MinimisedWindow.Install(harmony);
            harmony.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.ApplyVehicleSolvers)),
                postfix: new HarmonyMethod(typeof(CampaignMod), nameof(AfterSimulationStep)));
            SaveIntegration.Install(harmony);
            // Ported generators (RTGs, fuel cells, clamps) must produce before any mod consumer draws in UpdateModules
            // (SimulationBridge, VesselWork/ISRU/processes, ReactionWheels, Tyres).
            Generators.Install(harmony, directory);
            SimulationBridge.Install(harmony);
            LaunchGuard.Install(harmony);
            Launch.LaunchSite.Install(harmony, directory);
            Launch.Revert.Install(harmony);
            UI.GamePopups.Install(harmony, directory);
            Ksc.KscOverlay.Folder = Path.Combine(directory, "ksc");
            Economy.Install(harmony);
            Crew.CrewRuntime.Install(harmony, directory);
            Colonies.ColonyRuntime.Install(harmony, directory);
            Strategies.StrategyRuntime.Install(directory);
            Missions.Install(harmony);
            Milestones.MilestoneRuntime.Install(harmony);
            Contracts.ContractRuntime.Install(harmony);
            Tracking.TrackingStation.Install(harmony, directory);
            Flight.FlightHud.Install(harmony, directory);
            Tracking.TrackingGates.Install(harmony);
            Tracking.OrbitLines.Install(harmony);
            GameNetwork.Install(harmony);
            Faces.Install(harmony, directory);
            UI.PartTips.PartTipBridge.Install();
            PortedParachutes.Install(harmony);
            Physics.PassiveFins.Install(harmony, directory);
            ReactionWheels.Install(harmony, directory);
            Docking.Install(harmony, directory);
            Interiors.Install(harmony);
            Crew.IvaAnimation.Install(harmony, directory);
            UI.PartLines.Install(harmony);
            Crew.Autopilot.Install(harmony, directory);
            Crew.Repack.Install();
            CrewScience.Install(harmony);
            Resources.ResourceRuntime.Install(harmony, directory);
            Resources.ProcessRuntime.Install(harmony, directory);
            Crew.StressRuntime.Install(harmony, directory);
            BeltLoss.Install(harmony);
            Reentry.Install(harmony, directory);
            Fairings.Install(harmony, directory);
            Shrouds.Install(harmony, directory);
            SubPartPoses.Install(harmony);
            Tyres.Install(harmony, directory);
            ActionGroups.Groups.Install(harmony);
            MirrorSymmetry.Install(harmony);
            Flags.Install(harmony, directory);
            Observation.ObservationWindow.Install(directory);
            Observation.Telescope.TelescopeView.Install(harmony, directory);
            Observation.Telescope.TelescopePanel.Install(directory);
            Observation.Telescope.Gallery.Install(harmony);
            Log.Info($"initialized: {CampaignRuntime.Content.Experiments.Count} experiment(s), {CampaignRuntime.Content.TechNodes.Count} tech node(s), new games start in {CampaignRuntime.NewGameMode} mode.");
        }
        catch (Exception e)
        {
            // A broken install must not take the game down; stay inert and say why in the window.
            harmony?.UnpatchAll(HarmonyId);
            harmony = null;
            initializationError = e.Message;
            Log.Error("initialization failed; the mod is inactive. " + e);
        }
    }

    // The one main-thread safe point: the game has just applied every vessel's step results.
    private static void AfterSimulationStep()
    {
        CraftImport.BuildNew();
        ReactionWheels.Refresh();
        Docking.Tick();
        LostInAir.Tick();
        CampaignRuntime.PublishStep();
        Observation.ScanRuntime.Tick();
        Milestones.MilestoneRuntime.Tick();
        Contracts.ContractRuntime.Tick();
        Crew.CrewRuntime.Tick();
        Crew.StressRuntime.Tick();
        Colonies.ColonyRuntime.Tick();
        Tracking.TrackingGates.Tick();
        CampaignRuntime.ApplyCommands();
        Launch.Revert.Tick();
        Colonies.Terraform.Follow(CampaignRuntime.State);
        Colonies.ColonySite.Follow(CampaignRuntime.State);
        Resources.ResourceRuntime.Refresh();
        Resources.ProcessRuntime.Refresh();
        Missions.Tick();
    }

    // What is drawn each frame, in this order.
    private static readonly Action[] Windows =
    [
        UI.VesselPanel.Draw, UI.TechGraph.Draw, Launch.LaunchSite.Draw, Contracts.MissionControl.Draw, Milestones.MilestonesBoard.Draw,
        Crew.AstronautComplex.Draw, Strategies.Administration.Draw, FlagPole.Draw, Tracking.TrackingStation.Draw,
        () => Flight.FlightHud.Draw(shown: !Observation.Telescope.TelescopeView.Active), UI.HeatReadout.Draw, UI.PartTips.PartTipBridge.Draw,
        UI.Debrief.Draw, Flags.Draw, CrewScience.Draw, Contracts.SiteMarkers.Draw, RelayMap.Draw,
        Observation.PlanetOverlay.Draw, Observation.ObservationWindow.Draw, Colonies.ColonyCenter.Draw, Colonies.ColonyBoard.Draw,
        () => Milestones.MilestoneToasts.Draw(frameSeconds), ActionGroups.Groups.Keys, Tyres.Pose
    ];
    private static readonly HashSet<(Action Window, Type Error)> Told = [];
    private static double frameSeconds;

    public void Draw(double dt)
    {
        DebugMode.Keys();
        // Under the main menu, none of the career's windows.
        if (Career.MenuOpen)
        {
            Flight.FlightHud.Draw(shown: false);
            Tyres.Pose();
            return;
        }
        // The campaign's debug window only when ticked; otherwise the problems it would show are the game's own warnings.
        if (DebugMode.CampaignWindow) UI.CampaignWindow.Draw(initializationError);
        else UI.CampaignWindow.Warn(initializationError);
        if (initializationError.Length > 0) return;
        frameSeconds = dt;
        foreach (var window in Windows)
            try { window(); }
            catch (Exception e)
            {
                // The others are still drawn, and the log says where it failed, once. The loader's own catch would do neither.
                if (Told.Add((window, e.GetType()))) Log.Error("a window could not be drawn. " + e);
            }
    }

    public void OnFrame(double currentPlayerTime, double dtPlayer)
    {
        Tracking.TrackingStation.OnFrame();
    }

    public void Unload()
    {
        harmony?.UnpatchAll(HarmonyId);
    }
}
