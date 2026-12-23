using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Ksa.UI;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Launch;

/// <summary>A saved craft on the list, and what is known of it once it has been read: null until then, or when it cannot be.</summary>
internal sealed class Craft(VehicleSave save, string hall)
{
    internal VehicleSave Save => save;
    internal string Name => save.Id;
    /// <summary>The hall it was saved in, "vab" or "sph"; "" for one saved elsewhere, which either site lists.</summary>
    internal string Hall => hall;
    internal bool Read, Broken;
    internal int Parts, Seats;
    internal double Tonnes, Cost, Across, Tall;
    internal IReadOnlyList<LaunchProblem> Problems = [];
    /// <summary>A part of it is locked or unknown: it cannot launch, as KSP greys its Launch button.</summary>
    internal bool Locked => Broken || Problems.Any(p => p.PartId.Length > 0);
    internal bool Over(string title) => Problems.Any(p => p.Title.StartsWith(title, StringComparison.Ordinal));
}

/// <summary>A question over the dialog, as KSP's pop-ups: a heading, what is wrong, and a button a way out.</summary>
internal sealed record Prompt(string Title, string Text, (string Label, Action Do)[] Buttons);

/// <summary>A seat of the craft picked: the part it is in, and who sits there; "" for no one.</summary>
internal sealed record Seated(string Part, IVASeat Seat, string Kitten);

/// <summary>What the launch dialog shows. Sizes are in interface units, the whole screen.</summary>
internal sealed record LaunchView(string Site, IReadOnlyList<Craft> Crafts, Craft? Chosen, IReadOnlyList<Seated> Seats, IReadOnlyList<string> Free,
    Prompt? Prompt, CampaignState State, float Width, float Height)
{
    internal double Funds => State.Funds;
    internal bool Paid => State.Mode != CampaignMode.Sandbox;
    internal bool CanLaunch => Chosen is { Read: true, Locked: false };
}

/// <summary>
/// The launch pad and the runway of the space center, as KSP's:
/// a click lists the craft saved in the hall that builds for the site (the VAB for the pad, the hangar for the runway),
/// and Launch puts the chosen one there, crewed, once nothing stands in the way: a vessel already on the site
/// (go to it, recover it and go on, or give up), too many parts, too large, too heavy, locked parts, too dear.
/// The space center (the editor mod) opens it through <see cref="Open"/>, found by name, and hands over what only it
/// knows: where the site is, how to fly a vessel and how to open the editor on a craft. <see cref="LaunchKspSkin"/>
/// draws it.
/// </summary>
public static class LaunchSite
{
    internal static bool Visible;

    private static readonly KspLooks<LaunchKspSkin> Skins = new(new LaunchKspSkin(KspTheme.Stock), new LaunchKspSkin(KspTheme.ZTheme));
    private const string HallFile = "hall.txt";
    /// <summary>How near the site's spot a landed vessel counts as standing on it, metres.</summary>
    private const double Near = 80;

    private static string site = "launchpad";
    private static Celestial? body;
    private static Func<double3>? spot;
    private static Action<Vehicle>? fly;
    private static Action<string, PartTree>? edit;
    private static readonly List<Craft> crafts = [];
    private static Craft? chosen;
    private static PartTree? tree;
    private static string treeName = "";
    private static Prompt? prompt;
    private static string? launched;
    // What "clear and proceed" recovered: the launch goes on once these are gone, whatever else comes to rest there.
    private static List<Vehicle>? clearing;
    private static double shownAt = -1, seenAt = -1;

    internal static void Install(Harmony harmony, string directory)
    {
        LaunchKspSkin.Folder = Path.Combine(directory, "launch");
        // A craft saved from the editor remembers the hall it was built in, as a KSP craft file its type.
        harmony.Patch(AccessTools.Method(typeof(UncompressedVehicleSave), nameof(UncompressedVehicleSave.Write)),
            postfix: new HarmonyMethod(typeof(LaunchSite), nameof(AfterSaved)));
    }

    private static void AfterSaved(UncompressedVehicleSave __instance, bool __result)
    {
        if (!__result || Program.Editor is null) return;
        try { File.WriteAllText(Path.Combine(__instance.Directory.FullName, HallFile), Career.Hall); }
        catch (IOException e) { Log.Error($"launch: no hall kept for '{__instance.Id}': {e.Message}"); }
    }

    /// <summary>
    /// Opens the dialog for a site ("launchpad" or "runway") of a body. <paramref name="where"/> is the spot vessels
    /// are put at (ecliptic, now); <paramref name="flyTo"/> takes the camera and controls to a vessel;
    /// <paramref name="editIn"/> opens the editor of a hall ("vab", "sph") on a craft.
    /// </summary>
    public static void Open(string id, Celestial on, Func<double3> where, Action<Vehicle> flyTo, Action<string, PartTree> editIn)
    {
        if (CampaignRuntime.State is null) return;
        (site, body, spot, fly, edit) = (id == "runway" ? "runway" : "launchpad", on, where, flyTo, editIn);
        Career.Enter(Hall);
        List();
        Choose(crafts.FirstOrDefault());
        string hall = site == "runway" ? "Spaceplane Hangar" : "Vehicle Assembly Building";
        prompt = crafts.Count > 0 ? null : new(KspWords.Of("#autoLOC_350956", "No vessels yet"),
            KspWords.Of("#autoLOC_350955", $"Build one in the {hall} first.", hall), [("Cancel", Close)]);
        Visible = true;
    }

    private static string Hall => site == "runway" ? "sph" : "vab";
    private static string SiteName => site == "runway" ? "Runway" : "Launch Pad";

    internal static IReadOnlyList<Craft> Crafts => crafts;
    internal static Prompt? Asked => prompt;

    private static void List()
    {
        crafts.Clear();
        VehicleSaves.Refresh();
        foreach (VehicleSave save in VehicleSaves.AsSpan())
        {
            string hall = "";
            try
            {
                if (save is UncompressedVehicleSave { Directory: { } folder } && File.Exists(Path.Combine(folder.FullName, HallFile)))
                    hall = File.ReadAllText(Path.Combine(folder.FullName, HallFile)).Trim();
            }
            catch (IOException) { /* Unreadable: counted as no hall, so listed everywhere. */ }
            if (hall.Length == 0 || hall == Hall) crafts.Add(new Craft(save, hall));
        }
        Sort();
    }

    /// <summary>What the list is sorted by, as KSP's: 0 name, 1 mass, 2 cost, 3 size; and which way.</summary>
    internal static (int Column, bool Ascending) Sorted { get; private set; } = (0, true);

    internal static void SortBy(int column)
    {
        Sorted = (column, Sorted.Column != column || !Sorted.Ascending);
        Sort();
    }

    private static void Sort()
    {
        static double Key(Craft c, int column) => column switch { 1 => c.Tonnes, 2 => c.Cost, 3 => c.Tall * c.Across, _ => 0 };
        crafts.Sort((a, b) => (Sorted.Ascending ? 1 : -1) * (Key(a, Sorted.Column).CompareTo(Key(b, Sorted.Column)) is not 0 and var by ? by
            : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>What a craft is: its parts, mass, price, size, seats, and what would stop it here.</summary>
    private static void Measure(Craft craft, PartTree parts)
    {
        var (min, max) = parts.ComputeSpawnBoundingBoxAsmb();
        craft.Parts = 0;
        foreach (var part in parts.Parts) if (!part.IsAttachedInternal) craft.Parts++;  // a pod's interior is the pod's
        craft.Seats = parts.Modules.Get<IVASeat>().Length;
        craft.Tonnes = (parts.ComputeInertMassPropertiesAsmb().Props.Mass + parts.ComputePropellantMassPropertiesAsmb().Props.Mass) / 1000.0;
        craft.Cost = CampaignRuntime.State is { } state ? CampaignRules.LaunchCost(state, CampaignRuntime.Content, Economy.Value(parts)) : 0;
        (craft.Across, craft.Tall) = (Math.Max(max.Y - min.Y, max.Z - min.Z), max.X - min.X);
        craft.Problems = LaunchGuard.Check(parts);
        craft.Read = true;
    }

    /// <summary>The craft picked on the list: read whole and kept, its seats filled as KSP's default crew.</summary>
    internal static void Choose(Craft? craft)
    {
        if (craft == chosen && tree != null) return;
        Drop();
        chosen = craft;
        if (craft is null) return;
        tree = craft.Save.Load(Program.MainViewport);
        treeName = craft.Name;
        if (tree is null)
        {
            (craft.Read, craft.Broken) = (true, true);
            return;
        }
        tree.ApplyTankAssignments();
        // A craft saved before its engines had shrouds, or never opened in the editor, gets them here.
        Shrouds.Fit(tree);
        CrewAssignmentWindow.ValidateSeatAssignments(tree, treeName, hasLaunched: false);
        FillSeats();
        Measure(craft, tree);
    }

    /// <summary>Lets go of the craft read for the dialog: its crew are free again.</summary>
    private static void Drop()
    {
        if (tree is null) return;
        Reserve(tree, treeName, "");
        tree.Dispose();
        tree = null;
    }

    // As the game's launch window (RenameCrewReservations): the crew seated in a craft not yet a vessel are held under its name.
    private static void Reserve(PartTree parts, string from, string to)
    {
        foreach (IVASeat seat in parts.Modules.Get<IVASeat>())
            if (seat.AssignedKittenHash != KeyHash.Zero && Universe.KittenRoster.Find(seat.AssignedKittenHash) is { } kitten && kitten.AssignedVehicleId == from)
                kitten.AssignedVehicleId = to;
    }

    internal static void Close()
    {
        Drop();
        (Visible, chosen, prompt, launched, clearing) = (false, null, null, null, null);
        crafts.Clear();
    }

    private static void Ask(string title, string text, params (string, Action)[] buttons) => prompt = new(title, text, buttons);
    private static void Back() => prompt = null;

    /// <summary>The vessels standing on the site: landed within a few tens of metres of its spot.</summary>
    private static List<Vehicle> Standing()
    {
        var there = new List<Vehicle>();
        if (body is null || spot is null || Universe.CurrentSystem is not { } system) return there;
        double3 at = spot();
        foreach (Vehicle v in system.All.OfType<Vehicle>())
            if (v is not KittenEva && !v.IsDisposed && v.Parent == body && v.Situation.HasAnyContact() && (v.GetPositionEcl() - at).LengthSquared() < Near * Near)
                there.Add(v);
        return there;
    }

    /// <summary>Launch: the site clear first, then KSP's pre-flight checks in their order, then the vessel on the site.</summary>
    internal static void Launch()
    {
        if (chosen is not { Read: true, Locked: false } craft || tree is null || CampaignRuntime.State is not { } state) return;
        // Debris on the site is launched over, as KSP has it.
        if (Standing().Where(v => !v.IsDebris).ToList() is { Count: > 0 } there)
        {
            Vehicle first = there[0];
            Ask($"{SiteName} not clear", $"{first.Id} is already on the {SiteName}.",
                ($"Go to {SiteName} on {first.Id}", () => { Close(); fly?.Invoke(first); }),
                ($"Clear the {SiteName} and proceed (Recover {first.Id})", () =>
                {
                    clearing = Standing();
                    foreach (Vehicle v in clearing) v.Recover();
                    prompt = null;
                }),
                ("Abort the launch", Back));
            return;
        }
        if (craft.Problems.FirstOrDefault() is { } problem)
        {
            Ask(problem.Title.Length > 0 ? problem.Title : "Locked or Invalid Parts!", CampaignRules.Describe(craft.Problems, CampaignRuntime.PartName).Replace("Launch refused: ", ""),
                ("Unable to Launch", Back));
            return;
        }
        if (CampaignRules.PayForLaunch(state, CampaignRuntime.Content, Economy.Value(tree)).Error is not null)
        {
            Ask("Not Enough Funds!", KspWords.Of("#autoLOC_250630", "The funds do not cover this launch."), ("Unable to Launch", Back));
            return;
        }
        if (craft.Seats > 0 && Seats(tree).All(seat => seat.Kitten.Length == 0))
        {
            Ask("Warning: No Crew!", "No one is aboard this vessel. Unless it has a probe core, it won't be controllable.", ("Launch anyway", Spawn), ("Cancel", Back));
            return;
        }
        Spawn();
    }

    /// <summary>Puts the chosen craft on the site as a vessel, as the game's launch window does, and follows it once it is there.</summary>
    private static void Spawn()
    {
        prompt = null;
        if (tree is not { } parts || body is not { } on || spot is null || Universe.CurrentSystem is not { } system) return;
        // Where on the body the spot is: its direction in the body's own turning frame, as latitude and longitude.
        double3 dir = (spot() - on.GetPositionEcl()).Transform(doubleQuat.Inverse(on.GetCcf2Cce())).Normalized();
        double latitude = Math.Asin(Math.Clamp(dir.Z, -1, 1)) * 180 / Math.PI, longitude = Math.Atan2(dir.Y, dir.X) * 180 / Math.PI;
        OffsetMassProperties mass = parts.ComputeInertMassPropertiesAsmb() + parts.ComputePropellantMassPropertiesAsmb();
        var (min, max) = parts.ComputeSpawnBoundingBoxAsmb();
        var start = Vehicle.GetInitialKinematicStateForLocation(on, Universe.GetNextSimStep().NextTime, latitude, longitude, min, max,
            double3.Unpack(in mass.Offset), new Random().RandomColor());
        string name = treeName;
        for (int n = 1; system.All.TryGet(name, out Astronomical? _); n++) name = $"{treeName}_{n}";
        Reserve(parts, treeName, name);
        Career.Enter(Hall);
        // The creation event is where the craft is checked once more and paid for (LaunchGuard).
        InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
        {
            System = system, Parent = start.Orbit.Parent, Id = name, Body2Cce = start.Body2Cce, BodyRates = start.BodyRates, Orbit = start.Orbit, Root = parts.Root!,
        });
        Log.Info($"launch: '{name}' to the {site} at {latitude:F4}, {longitude:F4}.");
        (tree, launched, shownAt) = (null, name, ImGui.GetTime());
    }

    internal static void Delete()
    {
        if (chosen is not { } craft) return;
        Ask("Confirmation Needed", KspWords.Of("#autoLOC_483228", "Delete this craft for good?"), ("Delete", () =>
        {
            Drop();
            craft.Save.Delete();
            List();
            chosen = null;
            Choose(crafts.FirstOrDefault());
            prompt = null;
        }), ("Cancel", Back));
    }

    /// <summary>Opens the editor on the chosen craft, in the hall it was built in.</summary>
    internal static void Edit()
    {
        if (chosen is not { } craft || tree is not { } parts || edit is not { } open) return;
        Reserve(parts, treeName, "");
        tree = null;
        string hall = craft.Hall.Length > 0 ? craft.Hall : Hall;
        Close();
        open(hall, parts);
    }

    /// <summary>The seats of a craft, part by part, each with who sits there.</summary>
    private static List<Seated> Seats(PartTree parts)
    {
        var seats = new List<Seated>();
        foreach (IVASeat seat in parts.Modules.Get<IVASeat>())
        {
            Part part = seat.Parent.FullPart;
            seats.Add(new((part.TreeParent ?? part).DisplayName, seat,
                seat.AssignedKittenHash == KeyHash.Zero ? "" : Universe.KittenRoster.Find(seat.AssignedKittenHash)?.Name ?? ""));
        }
        return seats;
    }

    /// <summary>The crew free to fly: alive, in service, in no vessel.</summary>
    private static List<string> Free()
    {
        var free = new List<string>();
        foreach (KittenRosterEntryData kitten in Universe.KittenRoster.Kittens)
            if (!kitten.Kia && !kitten.Retired && !kitten.AssignedToVehicle) free.Add(kitten.Name);
        return free;
    }

    /// <summary>Seats one of the free crew in the first empty seat of the craft picked.</summary>
    internal static void Seat(string name)
    {
        if (tree is null || Universe.KittenRoster.Kittens.FirstOrDefault(k => k.Name == name) is not { } kitten) return;
        foreach (IVASeat seat in tree.Modules.Get<IVASeat>())
            if (seat.AssignedKittenHash == KeyHash.Zero)
            {
                Vehicle.SetSeatCrew(seat, kitten.NameHash, treeName, hasLaunched: false);
                return;
            }
    }

    internal static void Unseat(IVASeat seat)
    {
        if (Universe.KittenRoster.Find(seat.AssignedKittenHash) is { } kitten && kitten.AssignedVehicleId == treeName) kitten.AssignedVehicleId = "";
        seat.AssignedKittenHash = KeyHash.Zero;
    }

    internal static void ClearSeats()
    {
        if (tree is null) return;
        foreach (IVASeat seat in tree.Modules.Get<IVASeat>()) Unseat(seat);
    }

    /// <summary>Every empty seat filled from the free crew, as KSP's Fill; after a clear, its Reset.</summary>
    internal static void FillSeats()
    {
        if (tree is null) return;
        var seats = new List<IVASeat>();
        foreach (IVASeat seat in tree.Modules.Get<IVASeat>()) seats.Add(seat);
        CrewAssignmentWindow.FillSeats(seats, tree, treeName, hasLaunched: false);
    }

    /// <summary>Leaves for the Astronaut Complex, as the button under the free crew does.</summary>
    internal static void ToCrew()
    {
        Close();
        Crew.AstronautComplex.Visible = true;
    }

    /// <summary>What is typed in the search box: the list shows the craft whose name holds it.</summary>
    internal static readonly ImInputString Search = new(64);

    internal static string? OtherSkin => Skins.Other;
    internal static void TurnSkin() => Skins.Turn();

    /// <summary>The slower business of the dialog, a little a frame: a craft of the list read, the site cleared, the new vessel flown.</summary>
    private static void Tick()
    {
        if (launched is { } name)
        {
            if (Universe.CurrentSystem?.All.TryGet(name, out Astronomical? made) == true && made is Vehicle vessel)
            {
                Close();
                fly?.Invoke(vessel);
            }
            // Refused where it would have become a vessel (the guard has said why): back to the list.
            else if (ImGui.GetTime() - shownAt > 3)
            {
                launched = null;
                Choose(chosen);
            }
            return;
        }
        if (clearing is not null)
        {
            // The launch waits for what was recovered to be gone and its debrief read.
            if (clearing.Exists(v => !v.IsDisposed) || Debrief.Current is not null) return;
            clearing = null;
            // What was recovered was paid back: the price is asked of the funds as they are now.
            Launch();
            return;
        }
        if (crafts.Find(c => !c.Read) is not { } craft) return;
        if (craft.Save.Load(Program.MainViewport) is { } parts)
        {
            Measure(craft, parts);
            parts.Dispose();
        }
        else (craft.Read, craft.Broken) = (true, true);
        if (Sorted.Column != 0 && crafts.TrueForAll(c => c.Read)) Sort();
    }

    internal static void Draw()
    {
        if (!Visible || !Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        Tick();
        if (!Visible) return;
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale, width = view.Size.X / unit, height = view.Size.Y / unit;
        Sheet.ToFront(ref seenAt);
        using var sheet = new Sheet("##LaunchSite", view.Pos, view.Size, unit);
        if (!sheet.Open) return;
        // The whole screen is the dialog's, so nothing behind is clicked or dragged.
        ImGui.SetNextItemAllowOverlap();
        sheet.Paint.Hit("site", 0, 0, width, height);
        // Figures as the game's font can set them: a French thousand's narrow space is not in it.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Skins.Current.Draw(sheet.Paint, new LaunchView(site, crafts, chosen, tree is { } parts ? Seats(parts) : [], Free(),
                launched != null ? new("Launching", $"{launched} is rolling out to the {SiteName}.", [])
                : clearing is not null ? new("Clearing", "Recovering what stands there.", []) : prompt, state, width, height));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }
}
