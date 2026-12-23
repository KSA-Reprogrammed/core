using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Gives physical parts an identity that outlives the game's runtime ids, which are regenerated on every
/// load. The identity rides on the native <see cref="Part"/> object, so it follows the part through staging
/// and docking, and a copied part (a new object) starts without one. Across save/load it is re-attached
/// through the part's position in the native save.
/// </summary>
internal static class PartIdentity
{
    private sealed record Identity(PartKey Key);
    private static readonly ConditionalWeakTable<Part, Identity> Identities = [];

    internal static PartKey GetOrAssign(Part part) => Identities.GetValue(part, static _ => new(PartKey.New())).Key;

    internal static bool TryGet(Part part, out PartKey key)
    {
        bool found = Identities.TryGetValue(part, out var identity);
        key = found ? identity!.Key : default;
        return found;
    }

    /// <summary>Finds where each piece of campaign equipment sits in a native snapshot being saved.</summary>
    internal static ImmutableSortedDictionary<PartKey, PartLocation> Locate(UniverseData native, CampaignState state)
    {
        var runtime = RuntimeParts();
        var locations = ImmutableSortedDictionary.CreateBuilder<PartKey, PartLocation>();
        foreach (var (vesselId, saved) in SavedParts(native))
            if (runtime.TryGetValue(saved.GlobalInstanceId, out var part) && TryGet(part, out var key)
                && (state.Equipment.ContainsKey(key) || state.Isru.Parts.ContainsKey(key)))
                locations[key] = new(vesselId, saved.LocalInstanceId);
        return locations.ToImmutable();
    }

    /// <summary>Checks a snapshot read from disk against the native data it arrived with. Throws <see cref="SaveException"/>.</summary>
    internal static void Validate(UniverseData native, CampaignSave save)
    {
        var saved = SavedParts(native).ToDictionary(p => new PartLocation(p.VesselId, p.Part.LocalInstanceId), p => p.Part);
        foreach (var (key, location) in save.Locations)
            if (!saved.TryGetValue(location, out var part)
                || part.InstanceOf != (save.State.Equipment.TryGetValue(key, out var equipment) ? equipment.PartId : save.State.Isru.Parts[key].PartId))
                throw new SaveException("Campaign snapshot is invalid: science equipment is not attached to its saved native part.");
    }

    /// <summary>After the game rebuilt its parts from a save, re-attach the saved identities to the new objects.</summary>
    internal static void Restore(UniverseData native, CampaignSave save)
    {
        var runtime = RuntimeParts();
        var wanted = save.Locations.ToDictionary(l => l.Value, l => l.Key);
        Identities.Clear();
        int matched = 0;
        foreach (var (vesselId, saved) in SavedParts(native))
            if (wanted.TryGetValue(new(vesselId, saved.LocalInstanceId), out var key))
            {
                if (!runtime.TryGetValue(saved.GlobalInstanceId, out var part))
                    throw new SaveException("A saved science part was not recreated by the game.");
                Identities.Add(part, new(key));
                matched++;
            }
        if (matched != wanted.Count) throw new SaveException("Saved science part identities could not be restored exactly.");
    }

    private static Dictionary<uint, Part> RuntimeParts()
    {
        var parts = new Dictionary<uint, Part>();
        if (Universe.CurrentSystem is { } system)
            foreach (var vessel in system.All.OfType<Vehicle>())
                foreach (var part in vessel.Parts.Parts) parts[part.InstanceId] = part;
        return parts;
    }

    private static IEnumerable<(string VesselId, PartInstance Part)> SavedParts(UniverseData native)
    {
        foreach (var system in native.CelestialSystems)
            foreach (var vessel in system.Vehicles)
                foreach (var part in Descend(vessel.RootPartInstance))
                    yield return (vessel.Id, part);
    }

    private static IEnumerable<PartInstance> Descend(PartInstance? root)
    {
        if (root is null) yield break;
        var stack = new Stack<PartInstance>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var part = stack.Pop();
            yield return part;
            if (part.Children is null) continue;
            foreach (var child in part.Children) stack.Push(child);
        }
    }
}
