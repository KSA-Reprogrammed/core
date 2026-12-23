using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// The crew's side of science. A character on EVA carries what its own instruments gather (the game's EVA vessel holds
/// its suit's drive) and, within reach of another vessel's science parts, takes that vessel's data or stores its own
/// there; boarding brings everything carried aboard. A scientist on EVA cleans used sample instruments. Laboratories
/// say in their part's window what they analyse and clean the vessel's used instruments.
/// </summary>
internal static class CrewScience
{
    /// <summary>How close a character must be to a science part's hull to handle its data (m): the game's own reach for boarding.</summary>
    internal const double Reach = 1;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(KittenEva), nameof(KittenEva.BoardVehicle)),
            postfix: new HarmonyMethod(typeof(CrewScience), nameof(AfterBoard)));
        UI.PartLines.Add(Lines);
    }

    // The character is gone with this call, and its suit's drive with the next look at the parts: what it carries
    // goes aboard now. What finds no room is lost, and said so.
    private static void AfterBoard(KittenEva __instance, Vehicle host, CrewSeatResult __result)
    {
        if (__result != CrewSeatResult.Seated || CampaignRuntime.State is not { } state
            || !EquipmentIndex.ByVessel.TryGetValue(__instance, out var suit)) return;
        var keys = suit.Select(p => p.Key).ToArray();
        if (!keys.Any(k => state.Equipment.TryGetValue(k, out var e) && e.HoldsData)) return;
        var aboard = EquipmentIndex.ByVessel.TryGetValue(host, out var parts) ? parts.Select(p => p.Key) : [];
        CampaignRuntime.ApplyNow(s =>
        {
            var outcome = CampaignRules.Transfer(s, CampaignRuntime.Content, keys, aboard);
            double lost = keys.Sum(k => outcome.State.Equipment.TryGetValue(k, out var e) ? e.StoredMb : 0);
            if (lost > VesselSimulation.DataEpsilon)
                TimedAlert.CreateWarning($"{__instance.Id} boarded {host.Id}: no room aboard for {lost:0.##} MB of science, lost.", 10);
            return new(outcome.State, null);
        });
    }

    // ---- On EVA ---------------------------------------------------------------------------------------------------

    /// <summary>The character on EVA the player controls, its suit's parts, and the nearest other vessel with a science part within reach.</summary>
    internal static (KittenEva Walker, EquipmentPart[] Suit, Vehicle Vessel, EquipmentPart[] Parts)? Near()
    {
        if (Program.ControlledVehicle is not KittenEva { IsControllable: true } walker
            || !EquipmentIndex.ByVessel.TryGetValue(walker, out var suit)) return null;
        (Vehicle, EquipmentPart[])? best = null;
        double nearest = Reach;
        foreach (var (vessel, parts) in EquipmentIndex.ByVessel)
        {
            if (vessel is KittenEva || vessel.IsDisposed) continue;
            foreach (var part in parts)
                if (Distance(walker, vessel, part.Part) is var distance && distance < nearest) (nearest, best) = (distance, (vessel, parts));
        }
        return best is { } near ? (walker, suit, near.Item1, near.Item2) : null;
    }

    /// <summary>How far a character is from a vessel's part (m): from the nearest point of the part's box.</summary>
    internal static double Distance(KittenEva walker, Vehicle vessel, Part part)
    {
        var at = vessel.CenterOfMassAsmb + (walker.GetPositionEcl() - vessel.GetPositionEcl()).Transform(doubleQuat.Inverse(vessel.Body2Cce));
        var (min, max) = part.BoundingBoxVehicleAsmb;
        return (at - double3.Min(double3.Max(at, min), max)).Length();
    }

    /// <summary>Whether this crew member may clean used sample instruments on EVA: one whose trait resets experiments.</summary>
    internal static bool Cleans(CampaignState state, string name) =>
        state.Crew.Find(name) is { } kerbal && Core.Crew.CrewRules.Has(CampaignRuntime.Content, kerbal, "ScienceResetSkill");

    internal static void Take(EquipmentPart[] suit, EquipmentPart[] parts) =>
        CampaignRuntime.Enqueue(s => CampaignRules.Transfer(s, CampaignRuntime.Content, [.. parts.Select(p => p.Key)], suit.Select(p => p.Key)));

    internal static void Store(EquipmentPart[] suit, EquipmentPart[] parts) =>
        CampaignRuntime.Enqueue(s => CampaignRules.Transfer(s, CampaignRuntime.Content, [.. suit.Select(p => p.Key)], parts.Select(p => p.Key)));

    internal static void Clean(EquipmentPart[] parts) =>
        CampaignRuntime.Enqueue(s => CampaignRules.Clean(s, parts.Select(p => p.Key)));

    private static (double Files, double Samples) Held(CampaignState state, IEnumerable<EquipmentPart> parts)
    {
        var content = CampaignRuntime.Content;
        double files = 0, samples = 0;
        foreach (var part in parts)
            if (state.Equipment.TryGetValue(part.Key, out var e))
                (files, samples) = (files + VesselSimulation.Stored(content, e, false), samples + VesselSimulation.Stored(content, e, true));
        return (files, samples);
    }

    private static bool Used(CampaignState state, IEnumerable<EquipmentPart> parts) =>
        parts.Any(p => state.Equipment.TryGetValue(p.Key, out var e) && e.Instruments.Values.Any(i => i.SampleUsedMb > 0));

    private static string Amount(double files, double samples) =>
        string.Join(", ", new[] { files > VesselSimulation.DataEpsilon ? $"{files:0.##} MB of files" : "",
            samples > VesselSimulation.DataEpsilon ? $"{samples / DriveDefinition.MbPerSampleSlot:0.#} samples" : "" }.Where(t => t.Length > 0));

    internal static void Draw()
    {
        if (!Program.IsLoaded || CampaignRuntime.State is not { } state || Near() is not { } near) return;
        var (walker, suit, vessel, parts) = near;
        var (theirFiles, theirSamples) = Held(state, parts);
        var (myFiles, mySamples) = Held(state, suit);
        bool take = theirFiles + theirSamples > VesselSimulation.DataEpsilon;
        bool store = myFiles + mySamples > VesselSimulation.DataEpsilon && parts.Any(p =>
            CampaignRuntime.Content.TryEquipment(p.Part.Template.Id, out var d) && d.Drive is { Private: false });
        bool clean = Cleans(state, walker.Id) && Used(state, parts);
        if (!take && !store && !clean) return;

        float2 size = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(size.X * 0.5f, size.Y * 0.74f), ImGuiCond.Always, new float2(0.5f, 0.5f));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse;
        if (ImGui.Begin("Crew science##KsaReprogrammedCrew", flags))
        {
            ImGui.Text(vessel.Id);
            if (take && ImGui.Button($"Take data ({Amount(theirFiles, theirSamples)})")) Take(suit, parts);
            if (store && ImGui.Button($"Store data ({Amount(myFiles, mySamples)})")) Store(suit, parts);
            if (clean && ImGui.Button("Clean used experiments")) Clean(parts);
        }
        ImGui.End();
    }

    // ---- Laboratories ---------------------------------------------------------------------------------------------

    private static IEnumerable<UI.PartLine> Lines(Part part, Vehicle vehicle)
    {
        if (CampaignRuntime.State is not { } state || !PartIdentity.TryGet(part, out var key)
            || !state.Equipment.TryGetValue(key, out var equipment)
            || !CampaignRuntime.Content.TryEquipment(equipment.PartId, out var definition) || definition.Lab is not { } lab
            || !EquipmentIndex.ByVessel.TryGetValue(vehicle, out var parts)) yield break;
        var researchers = (ConditionsMonitor.Sample(vehicle)?.Aboard ?? []).Where(c => c.Part == key && c.Trait == lab.Researcher).ToList();
        yield return new(equipment.Lab switch
        {
            LabStatus.Analysing => $"Laboratory: analysing samples, {lab.Rate(researchers.Select(r => r.Level)) * 1000:0.#} kB/s",
            LabStatus.NoResearcher => "Laboratory: needs a researcher in this part",
            LabStatus.NoPower => "Laboratory: no power",
            LabStatus.NoRoom => "Laboratory: no room for the files it makes",
            _ => "Laboratory: no sample to analyse"
        });
        if (researchers.Count > 0)
            yield return new("Researchers: " + string.Join(", ", researchers.Select(r => $"{r.Name} (level {r.Level})")));
        double files = equipment.Analysed.Values.Sum();
        if (files > VesselSimulation.DataEpsilon) yield return new($"Analysed: {files:0.##} MB to send");
        if (Used(state, parts)) yield return new("Clean used experiments", () => Clean(parts), researchers.Count > 0);
    }
}
