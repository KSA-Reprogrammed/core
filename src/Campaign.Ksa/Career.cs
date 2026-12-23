using System.Globalization;
using Campaign.Core;

namespace Campaign.Ksa;

/// <summary>
/// The career's money and space center, for other mods of this project that carry no reference to this one (the
/// space center itself is in the editor mod, Vab.Ksa): they find this class by name and call its methods, so
/// their names and shapes are a contract. Every answer is for the campaign of the universe now loaded; with none,
/// <see cref="Active"/> is false and nothing else means anything.
/// </summary>
public static class Career
{
    /// <summary>The hall the craft in the editor is being built in, and where it will launch from: their levels limit it.</summary>
    internal static string Hall { get; private set; } = "vab";
    internal static string Pad => Hall == "sph" ? "runway" : "launchpad";

    public static bool Active() => CampaignRuntime.State is not null;
    public static bool Sandbox() => CampaignRuntime.State?.Mode == CampaignMode.Sandbox;
    public static double Funds() => CampaignRuntime.State?.Funds ?? 0;
    public static double Reputation() => CampaignRuntime.State?.Reputation ?? 0;
    public static double Science() => CampaignRuntime.State?.ScienceBalance ?? 0;

    /// <summary>What the craft in the editor would cost to launch; 0 with no editor open, or in sandbox.</summary>
    public static double CraftCost() => Economy.EditorCost();

    /// <summary>The level a building is at, from 1; 0 for one the campaign does not know.</summary>
    public static int Level(string facility) =>
        CampaignRuntime.State is { } state && CampaignRuntime.Content.TryFacility(facility, out _) ? state.FacilityLevel(facility) : 0;

    /// <summary>Funds its next level costs; not a number when there is none.</summary>
    public static double UpgradeCost(string facility) =>
        CampaignRuntime.State is { } state ? CampaignRules.UpgradeCost(state, CampaignRuntime.Content, facility) : double.NaN;

    /// <summary>The agency's name and its flag (the id of a picture), as chosen when the career started; "" for none.</summary>
    public static string Agency() => CampaignRuntime.State?.Options.Agency ?? "";
    public static string Flag() => CampaignRuntime.State?.Options.Flag ?? "";

    /// <summary>What a building allows at a level, in words ("30 parts"); nothing for one that limits nothing.</summary>
    public static string Allows(string facility, int level)
    {
        if (!CampaignRuntime.Content.TryFacility(facility, out var known) || known.Limit == FacilityLimit.None) return "";
        double limit = known.LimitAt(level);
        string amount = limit.ToString("#,0.#", CultureInfo.InvariantCulture);
        return known.Limit switch
        {
            FacilityLimit.PartCount => double.IsInfinity(limit) ? "Vehicles of any number of parts" : $"Vehicles of up to {amount} parts",
            FacilityLimit.PatchesAhead => limit == 0 ? "Orbits only, no burn planned"
                : double.IsInfinity(limit) ? "Any number of orbit changes ahead; asteroids and comets tracked" : $"Burns planned, {amount} orbit changes ahead",
            FacilityLimit.ActiveStrategies => $"{(double.IsInfinity(limit) ? "Any number of" : amount)} strategies at once, committed up to {(known.Levels < 2 || level >= known.Levels ? 100 : (level - 1) / (double)(known.Levels - 1) < 0.3 ? 25 : 60)}%",
            FacilityLimit.LaunchMassTonnes => double.IsInfinity(limit) ? "Vehicles of any mass" : $"Vehicles of up to {amount} t",
            _ => double.IsInfinity(limit) ? "All research" : $"Research up to {amount} science a node",
        };
    }

    public static void Upgrade(string facility) => CampaignRuntime.UpgradeFacility(facility);

    /// <summary>Any level, in sandbox only.</summary>
    public static void SetLevel(string facility, int level) =>
        CampaignRuntime.Enqueue(s => CampaignRules.SetFacilityLevel(s, CampaignRuntime.Content, facility, level));

    // ---- For a main menu (the KSAMainMenu mod, in this project's fork of it): a new game is starting.

    /// <summary>Funds a career starts with when nothing else is chosen.</summary>
    public static double DefaultStartingFunds() => CampaignRuntime.Content.Economy.StartingFunds;

    /// <summary>
    /// The player's choices for the careers started from now on, made before <see cref="SetProgression"/>: the
    /// agency's name and flag, the funds to start with, how well contracts and milestones pay and what buildings cost (1: as the
    /// campaign has it), and whether buildings limit what is built, launched and researched.
    /// </summary>
    public static void Configure(string agency, string flag, double startingFunds, double fundsRewards, double facilityPrices, bool facilityLimits)
    {
        CampaignRuntime.NextOptions = new CareerOptions(agency, flag, fundsRewards, facilityPrices, facilityLimits);
        CampaignRuntime.NextFunds = startingFunds;
    }

    /// <summary>The game that is starting is a career (science, funds, a space center to build), or a sandbox.</summary>
    public static void SetProgression(bool career) => CampaignRuntime.StartNew(career ? CampaignMode.Campaign : CampaignMode.Sandbox);

    /// <summary>The universe was put back to its start without being loaded anew: the campaign starts anew with it.</summary>
    public static void StartNewGame() => CampaignRuntime.StartNew();

    /// <summary>A main menu is over the game: no window of the career belongs on it.</summary>
    internal static bool MenuOpen
    {
        get
        {
            if (!menuSought)
            {
                menuSought = true;
                menuOpen = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "KSAMainMenu")
                    ?.GetType("KSAMainMenu.Menu")?.GetProperty("IsOpen")?.GetGetMethod()?.CreateDelegate<Func<bool>>();
            }
            return menuOpen?.Invoke() ?? false;
        }
    }

    private static bool menuSought;
    private static Func<bool>? menuOpen;

    /// <summary>Told by the space center when an editor opens in one of its halls.</summary>
    public static void Enter(string hall) => Hall = hall;
}
