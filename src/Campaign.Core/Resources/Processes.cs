using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core.Resources;

/// <summary>
/// A Kerbalism process every crewed part carries (its ProcessController on crew parts), as it works on the game's
/// own life support. <c>Effect</c> names what it does: <c>Scrubber</c> stands in for the CO2 canisters of the crew it
/// serves, <c>WaterRecycler</c> gives back <c>Recovery</c> of the water they drink. <c>EcPerCrew</c> is KSP's
/// electric charge a second per crew member served.
/// </summary>
public sealed record CrewProcess(string Id, string Title, string Effect, double EcPerCrew, double Recovery = 0)
{
    public const string Scrubber = "Scrubber", WaterRecycler = "WaterRecycler";
}

/// <summary>
/// The crew-part processes, from their own file (content/crew/processes.json). Each crewed part serves up to
/// <c>CrewPerSeat</c> crew members a seat with each process (Kerbalism's capacity). Take the file out and the game's
/// life support runs on its own.
/// </summary>
public sealed record ProcessSettings(IReadOnlyList<CrewProcess> Processes, double CrewPerSeat)
{
    public static readonly ProcessSettings None = new([], 0);

    [JsonIgnore] public bool Enabled => Processes.Count > 0;

    /// <summary>Crew members a vessel's processes serve: their capacity, at most the crew.</summary>
    public double Served(int seats, int crew) => Math.Min(seats * CrewPerSeat, crew);

    /// <summary>Throws <see cref="ContentException"/> when the text is not process settings this version can use.</summary>
    public static ProcessSettings Load(string json)
    {
        ProcessSettings? settings;
        try { settings = JsonSerializer.Deserialize<ProcessSettings>(json, CampaignContent.JsonOptions); }
        catch (JsonException e) { throw new ContentException("Process settings are not valid JSON for this version: " + e.Message); }
        if (settings?.Processes is null) throw new ContentException("Process settings are empty.");
        if (settings.Problems().FirstOrDefault() is { } problem) throw new ContentException("Process settings: " + problem);
        return settings;
    }

    public IEnumerable<string> Problems()
    {
        if (!(CrewPerSeat > 0) || !double.IsFinite(CrewPerSeat)) yield return "needs crew a seat above 0.";
        foreach (var p in Processes)
            if (string.IsNullOrWhiteSpace(p.Id) || p.Effect is not (CrewProcess.Scrubber or CrewProcess.WaterRecycler)
                || !(p.EcPerCrew >= 0) || !double.IsFinite(p.EcPerCrew) || p.Recovery is < 0 or > 1)
                yield return $"process '{p.Id}' needs an id, a known effect (Scrubber, WaterRecycler), EC a crew member and a recovery from 0 to 1.";
        if (Processes.Select(p => p.Id).Distinct().Count() != Processes.Count) yield return "two processes share an id.";
    }
}
