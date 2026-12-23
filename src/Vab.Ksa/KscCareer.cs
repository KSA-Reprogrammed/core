using Brutal.Numerics;
using KSA;
using System.Reflection;

namespace Vab.Ksa;

/// <summary>
/// The career of the science mod (Campaign.Ksa, another mod of this project, there or not), as far as the space
/// center deals with it: funds, and the buildings' levels, which the career owns, sells and saves with the game.
/// This mod carries no reference to that one: its Career class is found by name, and each of its methods bound
/// once. Without that mod, or with one that has no such class, <see cref="Active"/> is false and the buildings'
/// levels stay this mod's own, free.
/// </summary>
internal static class KscCareer
{
    private static bool sought, found;
    internal static Func<bool>? active, sandbox;
    internal static Func<double>? funds, reputation, science, craftCost;
    private static Func<string, int>? level;
    private static Func<string, double>? upgradeCost;
    private static Func<string, int, string>? allows;
    private static Action<string>? upgrade, enter;
    private static Action<string, int>? setLevel;

    private static bool Found
    {
        get
        {
            if (sought) return found;
            sought = true;
            Type? career = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Campaign.Ksa")?.GetType("Campaign.Ksa.Career");
            T? Bound<T>(string name) where T : Delegate =>
                career?.GetMethod(name, BindingFlags.Public | BindingFlags.Static) is { } method ? (T?)Delegate.CreateDelegate(typeof(T), method, throwOnBindFailure: false) : null;
            active = Bound<Func<bool>>("Active");
            sandbox = Bound<Func<bool>>("Sandbox");
            funds = Bound<Func<double>>("Funds");
            reputation = Bound<Func<double>>("Reputation");
            science = Bound<Func<double>>("Science");
            level = Bound<Func<string, int>>("Level");
            upgradeCost = Bound<Func<string, double>>("UpgradeCost");
            allows = Bound<Func<string, int, string>>("Allows");
            upgrade = Bound<Action<string>>("Upgrade");
            enter = Bound<Action<string>>("Enter");
            setLevel = Bound<Action<string, int>>("SetLevel");
            craftCost = Bound<Func<double>>("CraftCost");  // Newer careers only: without it, craft show no price.
            found = active != null && sandbox != null && funds != null && reputation != null && science != null && level != null
                && upgradeCost != null && allows != null && upgrade != null && enter != null && setLevel != null;
            if (career != null && !found) Log.Error("space center: the science mod's career is not the one this mod knows; buildings keep their own, free levels.");
            return found;
        }
    }

    private static bool menuSought;
    private static Func<bool>? menuOpen;

    /// <summary>A main menu (the KSAMainMenu mod) is over the game: the space center's window and marks stay away.</summary>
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

    /// <summary>A campaign is running in the universe now loaded.</summary>
    internal static bool Active => Found && active!();
    internal static bool Sandbox => sandbox!();
    internal static double Funds => funds!();
    internal static double Reputation => reputation!();
    internal static double Science => science!();
    /// <summary>What the craft in the editor would cost to launch; 0 where the career does not say.</summary>
    internal static double CraftCost => craftCost?.Invoke() ?? 0;
    /// <summary>The level the career has a building at, from 1; 0 for one it does not know.</summary>
    internal static int Level(string id) => level!(id);
    /// <summary>Funds its next level costs; not a number when there is none.</summary>
    internal static double UpgradeCost(string id) => upgradeCost!(id);
    internal static string Allows(string id, int at) => allows!(id, at);
    internal static void Upgrade(string id) => upgrade!(id);
    internal static void SetLevel(string id, int to) => setLevel!(id, to);
    private static bool launchSought;
    private static Action<string, Celestial, Func<double3>, Action<Vehicle>, Action<string, PartTree>>? launch;

    /// <summary>
    /// The career's launch dialog for a pad or a runway (Campaign.Ksa.Launch.LaunchSite.Open, found by name): the site's
    /// id and body, where vessels are put there, how a vessel is flown and how the editor of a hall opens on a craft.
    /// Null with a career that has none.
    /// </summary>
    internal static Action<string, Celestial, Func<double3>, Action<Vehicle>, Action<string, PartTree>>? Launch
    {
        get
        {
            if (!launchSought)
            {
                launchSought = true;
                launch = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Campaign.Ksa")
                    ?.GetType("Campaign.Ksa.Launch.LaunchSite")?.GetMethod("Open", BindingFlags.Public | BindingFlags.Static)
                    ?.CreateDelegate<Action<string, Celestial, Func<double3>, Action<Vehicle>, Action<string, PartTree>>>();
            }
            return Active ? launch : null;
        }
    }

    /// <summary>An editor opens in this hall: the career holds what is built there to the hall's level.</summary>
    internal static void Enter(string hall)
    {
        if (Found) enter!(hall);
    }
}
