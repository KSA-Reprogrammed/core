using System.Collections.Frozen;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa;

internal readonly record struct EquipmentPart(Part Part, PartKey Key);

/// <summary>
/// Which live native parts carry campaign equipment, per vessel. Rebuilt on the main thread only when
/// the set of such parts changes, then published as an immutable lookup that simulation workers read.
/// </summary>
internal static class EquipmentIndex
{
    private static readonly FrozenDictionary<Vehicle, EquipmentPart[]> Empty =
        new Dictionary<Vehicle, EquipmentPart[]>().ToFrozenDictionary();

    private static List<(Vehicle Vessel, Part Part)> previous = [];
    private static List<(Vehicle Vessel, Part Part)> scratch = [];
    private static volatile FrozenDictionary<Vehicle, EquipmentPart[]> byVessel = Empty;

    internal static FrozenDictionary<Vehicle, EquipmentPart[]> ByVessel => byVessel;

    internal static void Reset()
    {
        previous.Clear();
        byVessel = Empty;
    }

    /// <summary>Reconciles the campaign with the parts that exist right now. Cheap when nothing changed.</summary>
    internal static CampaignState Refresh(CampaignState state)
    {
        var content = CampaignRuntime.Content;
        scratch.Clear();
        foreach (var vessel in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (vessel.IsDisposed) continue;
            foreach (var part in vessel.Parts.Parts)
                if (content.TryEquipment(part.Template.Id, out _)) scratch.Add((vessel, part));
        }
        if (Unchanged() && state.Equipment.Count == scratch.Count) return state;

        var live = new Dictionary<PartKey, string>(scratch.Count);
        var grouped = new Dictionary<Vehicle, List<EquipmentPart>>(ReferenceEqualityComparer.Instance);
        foreach (var (vessel, part) in scratch)
        {
            var key = PartIdentity.GetOrAssign(part);
            live[key] = part.Template.Id;
            if (!grouped.TryGetValue(vessel, out var list)) grouped[vessel] = list = [];
            list.Add(new(part, key));
        }
        byVessel = grouped.ToFrozenDictionary<KeyValuePair<Vehicle, List<EquipmentPart>>, Vehicle, EquipmentPart[]>(
            g => g.Key, g => g.Value.ToArray(), ReferenceEqualityComparer.Instance);
        (previous, scratch) = (scratch, previous);
        return CampaignRules.SyncEquipment(state, content, live);
    }

    private static bool Unchanged()
    {
        if (scratch.Count != previous.Count) return false;
        for (int i = 0; i < scratch.Count; i++)
            if (!ReferenceEquals(scratch[i].Vessel, previous[i].Vessel) || !ReferenceEquals(scratch[i].Part, previous[i].Part))
                return false;
        return true;
    }
}
