using System.Text.Json;

namespace Campaign.Core.Crew;

/// <summary>The roster's place in a save: one element, absent while there is no one to remember.</summary>
public static class CrewSave
{
    public static JsonElement? Encode(CrewRoster roster) =>
        roster == CrewRoster.Empty || (roster.Members.IsEmpty && !roster.Mustered && roster.Drawn == 0) ? null
            : JsonSerializer.SerializeToElement(roster, CampaignContent.JsonOptions);

    /// <summary>Throws <see cref="SaveException"/> when the element is not a roster this version can read.</summary>
    public static CrewRoster Decode(JsonElement? element)
    {
        if (element is not { ValueKind: not JsonValueKind.Null } json) return CrewRoster.Empty;
        CrewRoster roster;
        try { roster = json.Deserialize<CrewRoster>(CampaignContent.JsonOptions) ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new SaveException("The save's crew cannot be read: " + e.Message); }

        static void Require(bool condition, string what) { if (!condition) throw new SaveException("The save's crew is damaged: " + what); }
        static bool Share(double value) => value is >= 0 and <= 1;
        Require(!roster.Members.IsDefault && roster.Drawn >= 0, "the list.");
        Require(roster.Members.All(k => k is { Name.Length: > 0, Trait.Length: > 0, Career.IsDefault: false, Flight.IsDefault: false }
            && Share(k.Courage) && Share(k.Stupidity) && double.IsFinite(k.Until) && Enum.IsDefined(k.Status) && Enum.IsDefined(k.Gender)
            && k.Career.Concat(k.Flight).All(e => e is { Type.Length: > 0, Body: not null, Flight: >= 0 })), "a crew member.");
        Require(roster.Members.Select(k => k.Name).Distinct(StringComparer.Ordinal).Count() == roster.Members.Length, "a name is there twice.");
        return roster;
    }
}
