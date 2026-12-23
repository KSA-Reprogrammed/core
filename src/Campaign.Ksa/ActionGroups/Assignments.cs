using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.ActionGroups;

/// <summary>
/// Which groups each part's actions are in, where the player changed them from the part's defaults. Kept on the part,
/// and carried wherever KSA carries the part: into its saved form (<see cref="PartInstance"/>) when the game saves a
/// craft, takes an undo step or saves the world, and back onto the part made from it; a copied part (symmetry,
/// duplicate) takes its source's. Craft folders and save folders hold them beside the game's own files, in
/// action-groups.json, by each part's place in its saved tree (and, in a world save, by vehicle, with the groups
/// this mod keeps on: Gear, Brakes, Abort, Custom). A game without this mod reads its files as ever.
/// </summary>
internal static class Assignments
{
    private const string FileName = "action-groups.json";

    private static readonly ConditionalWeakTable<object, Dictionary<string, int>> Changed = [];

    private sealed record Saved(int On, Dictionary<uint, Dictionary<string, int>> Parts);

    /// <summary>The groups an action of a part is in.</summary>
    internal static int Of(Part part, PartAction action) =>
        Changed.TryGetValue(part, out var changed) && changed.TryGetValue(action.Id, out int groups) ? groups : action.Default;

    /// <summary>The part has actions out of their default groups.</summary>
    internal static bool Changes(Part part) => Changed.TryGetValue(part, out var changed) && changed.Count > 0;

    /// <summary>Puts an action in these groups, on the part and on each part that mirrors it, as KSP maps actions to symmetry.</summary>
    internal static void Set(Part part, PartAction action, int groups)
    {
        foreach (var each in WithMirrors(part))
        {
            var changed = Changed.GetValue(each, static _ => []);
            if (groups == action.Default) changed.Remove(action.Id);
            else changed[action.Id] = groups;
        }
    }

    /// <summary>Every action of the part, and of its mirrors, back in its default groups.</summary>
    internal static void Reset(Part part)
    {
        foreach (var each in WithMirrors(part)) Changed.Remove(each);
    }

    internal static IEnumerable<Part> WithMirrors(Part part)
    {
        var seen = new HashSet<Part> { part };
        yield return part;
        if (part.SymmetryLink is not { } link) yield break;
        foreach (var symmetry in link.Symmetries)
            foreach (var other in symmetry.Parts)
                if (seen.Add(other)) yield return other;
    }

    internal static void Install(Harmony harmony)
    {
        var previous = typeof(EditorSnapshot).GetNestedType("PreviousTransforms", System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("this game's editor snapshot is not the one the action groups know");
        harmony.Patch(AccessTools.Method(typeof(Part), "GetReferenceWithChildren", [typeof(uint).MakeByRefType(), typeof(PartInstance), typeof(bool), previous]),
            postfix: new HarmonyMethod(typeof(Assignments), nameof(AfterSave)));
        harmony.Patch(AccessTools.Constructor(typeof(Part), [typeof(string), typeof(PartTemplate), typeof(PartInstance), typeof(TransformDataReference<SubPartTemplate>),
            typeof(Part), typeof(TransformReference), typeof(int), typeof(int), typeof(int), typeof(Part), typeof(bool)]),
            postfix: new HarmonyMethod(typeof(Assignments), nameof(AfterMade)));
        harmony.Patch(AccessTools.Method(typeof(VehicleSaveData), nameof(VehicleSaveData.WriteTo), [typeof(DirectoryInfo)]),
            postfix: new HarmonyMethod(typeof(Assignments), nameof(AfterCraftWrite)));
        harmony.Patch(AccessTools.Method(typeof(VehicleSaveData), nameof(VehicleSaveData.LoadFrom), [typeof(UncompressedVehicleSave)]),
            postfix: new HarmonyMethod(typeof(Assignments), nameof(AfterCraftRead)));
        harmony.Patch(AccessTools.Method(typeof(UniverseData), nameof(UniverseData.WriteTo), [typeof(DirectoryInfo)]),
            postfix: new HarmonyMethod(typeof(Assignments), nameof(AfterWorldWrite)));
        harmony.Patch(AccessTools.Method(typeof(UniverseData), nameof(UniverseData.LoadFrom), [typeof(UncompressedSave)]),
            postfix: new HarmonyMethod(typeof(Assignments), nameof(AfterWorldRead)));
    }

    private static void Copy(object from, object to)
    {
        if (Changed.TryGetValue(from, out var changed) && changed.Count > 0) Changed.AddOrUpdate(to, new Dictionary<string, int>(changed));
    }

    private static void AfterSave(Part __instance, PartInstance __result) => Copy(__instance, __result);

    private static void AfterMade(Part __instance, PartInstance? inInstance, Part? boundsSource)
    {
        if (inInstance is not null) Copy(inInstance, __instance);
        else if (boundsSource is not null) Copy(boundsSource, __instance);
    }

    private static void AfterCraftWrite(VehicleSaveData __instance, DirectoryInfo directory)
    {
        var all = new Dictionary<string, Saved>();
        if (Collect(__instance.RootPartInstance, 0) is { } saved) all[""] = saved;
        Write(directory, all);
    }

    private static void AfterCraftRead(VehicleSaveData __result, UncompressedVehicleSave uncompressedSave)
    {
        if (Read(uncompressedSave.Directory).TryGetValue("", out var saved)) Attach(__result.RootPartInstance, saved);
    }

    private static void AfterWorldWrite(UniverseData __instance, DirectoryInfo directory)
    {
        var all = new Dictionary<string, Saved>();
        foreach (var system in __instance.CelestialSystems)
            foreach (var vehicle in system.Vehicles)
            {
                int on = Universe.CurrentSystem is { } current && current.All.TryGet(vehicle.Id, out Vehicle? live) && live is not null ? Groups.Kept(live)
                    : Groups.Loaded.GetValueOrDefault(vehicle.Id);
                if (Collect(vehicle.RootPartInstance, on) is { } saved) all[vehicle.Id] = saved;
            }
        Write(directory, all);
    }

    private static void AfterWorldRead(UniverseData __result, UncompressedSave uncompressedSave)
    {
        Groups.Loaded.Clear();
        var all = Read(uncompressedSave.Directory);
        foreach (var system in __result.CelestialSystems)
            foreach (var vehicle in system.Vehicles)
                if (all.TryGetValue(vehicle.Id, out var saved))
                {
                    Attach(vehicle.RootPartInstance, saved);
                    if (saved.On != 0) Groups.Loaded[vehicle.Id] = saved.On;
                }
    }

    private static Saved? Collect(PartInstance? root, int on)
    {
        var parts = new Dictionary<uint, Dictionary<string, int>>();
        Walk(root, instance =>
        {
            if (Changed.TryGetValue(instance, out var changed) && changed.Count > 0) parts[instance.LocalInstanceId] = changed;
        });
        return parts.Count > 0 || on != 0 ? new Saved(on, parts) : null;
    }

    private static void Attach(PartInstance? root, Saved saved) => Walk(root, instance =>
    {
        if (saved.Parts.TryGetValue(instance.LocalInstanceId, out var changed)) Changed.AddOrUpdate(instance, new Dictionary<string, int>(changed));
    });

    private static void Walk(PartInstance? instance, Action<PartInstance> each)
    {
        if (instance is null) return;
        each(instance);
        foreach (var child in instance.Children ?? []) Walk(child, each);
    }

    private static void Write(DirectoryInfo directory, Dictionary<string, Saved> all)
    {
        string path = Path.Combine(directory.FullName, FileName);
        try
        {
            if (all.Count > 0) File.WriteAllText(path, JsonSerializer.Serialize(all));
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException e) { Log.Error($"action groups not saved in {directory.Name}: {e.Message}"); }
    }

    private static Dictionary<string, Saved> Read(DirectoryInfo directory)
    {
        string path = Path.Combine(directory.FullName, FileName);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Saved>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException)
        {
            Log.Error($"action groups of {directory.Name} not read, defaults kept: {e.Message}");
            return [];
        }
    }
}
