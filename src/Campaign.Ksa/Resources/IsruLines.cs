using System.Globalization;
using Campaign.Core;
using Campaign.Core.Resources;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Resources;

/// <summary>
/// What an ISRU part shows in its window, in every look (UI/PartLines.cs), as KSP's part action window has it: a key
/// to start or stop each drill and converter mode with its load or what stops it, a resource readout at the vessel's
/// place, the biome analysis. One key does what KSP takes two for: starting deploys the part, stopping its last
/// unit folds it again. Main thread.
/// </summary>
internal static class IsruLines
{
    internal static IEnumerable<PartLine> Of(Part part, Vehicle vehicle)
    {
        if (!ResourceRuntime.Catalog.Parts.TryGetValue(part.Template.Id, out var does) || CampaignRuntime.State is not { } state) yield break;
        var key = PartIdentity.GetOrAssign(part);
        var drills = does.Drills ?? [];
        for (int u = 0; u < does.Units; u++)
        {
            int unit = u;
            bool on = state.Isru.IsRunning(key, u);
            string name = u < drills.Length ? "Drill" : does.Converters![u - drills.Length].Name;
            yield return new($"{(on ? "Stop" : "Start")} {(u < drills.Length ? "drilling" : name)}", () => Set(part, does, key, unit, !on));
            if (on) yield return new($"{name}: {Describe(ResourceRuntime.StatusOf(part, u))}");
        }

        if (does.Scanners is not { Length: > 0 } && !does.Analyses) yield break;
        var at = ConditionsMonitor.Now(vehicle);
        string body = at.Body.Id, biome = CampaignRuntime.Content.BiomeAt(body, at.LatitudeDegrees, at.LongitudeDegrees);
        bool landed = at.Contact == Contact.Landed, analysed = state.Isru.IsAnalysed(body, biome);
        foreach (var scanner in does.Scanners ?? [])
        {
            if (!landed && at.AltitudeMeters > scanner.MaxAltitude)
            {
                yield return new($"{scanner.Resource}: out of range");
                continue;
            }
            bool estimate = scanner.NeedsAnalysis && !analysed;
            double share = ResourceRuntime.Map.Abundance(body, scanner.Resource, at.LatitudeDegrees, at.LongitudeDegrees, scanner.Kind, estimate);
            yield return new(string.Create(CultureInfo.InvariantCulture, $"{scanner.Resource}: {(estimate ? "~" : "")}{share * 100:F2}%"));
        }
        if (does.Analyses && landed)
            yield return analysed ? new($"Biome analysed: {Situations.BiomeTitle(biome)}")
                : new($"Analyse {Situations.BiomeTitle(biome)}", () => CampaignRuntime.Enqueue(s => new(s with { Isru = s.Isru.Analyse(body, biome) }, null)));
    }

    private static string Describe(ResourceRuntime.Status? status) => status switch
    {
        null => "starting",
        { Why: { } why } => why,
        { Share: var share } => string.Create(CultureInfo.InvariantCulture, $"{share * 100:F0}% load")
    };

    internal static void Set(Part part, IsruPart does, PartKey key, int unit, bool on)
    {
        string id = part.Template.Id;
        CampaignRuntime.Enqueue(s => new(s with { Isru = s.Isru.SetRunning(key, id, unit, on) }, null));
        if (on) PartAnimations.Move(part, true);
        else if (CampaignRuntime.State is { } state && Enumerable.Range(0, does.Units).All(u => u == unit || !state.Isru.IsRunning(key, u)))
            PartAnimations.Move(part, false);
    }
}
