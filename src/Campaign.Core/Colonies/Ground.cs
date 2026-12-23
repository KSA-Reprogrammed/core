using System.Collections.Immutable;
using System.Text.Json;

namespace Campaign.Core.Colonies;

/// <summary>
/// A rectangle of a body's ground levelled for a building: a plane touching the body's curve at its middle,
/// <paramref name="HalfLength"/> metres each way along <paramref name="Heading"/> (degrees, east of north) and
/// <paramref name="HalfWidth"/> across, at <paramref name="Height"/> metres over the body's mean radius, easing
/// into the land over <paramref name="Margin"/> more. Angles in degrees.
/// </summary>
public sealed record GradedArea(string Body, double Latitude, double Longitude, double Heading, double Height, double HalfLength, double HalfWidth, double Margin)
{
    /// <summary>The most a campaign keeps: each is a pass over the body's terrain every frame.</summary>
    public const int Most = 64;

    public bool IsValid => Body is { Length: > 0 } && Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180
        && double.IsFinite(Heading) && double.IsFinite(Height) && HalfLength is > 0 and < 1e5 && HalfWidth is > 0 and < 1e5 && Margin is > 0 and < 1e5;
}

/// <summary>The levelled ground's place in a save: one element, absent while there is none.</summary>
public static class GroundSave
{
    public static JsonElement? Encode(ImmutableArray<GradedArea> ground) =>
        ground.IsDefaultOrEmpty ? null : JsonSerializer.SerializeToElement(ground, CampaignContent.JsonOptions);

    /// <summary>Throws <see cref="SaveException"/> when the element is not levelled ground this version can read.</summary>
    public static ImmutableArray<GradedArea> Decode(JsonElement? element)
    {
        if (element is not { ValueKind: not JsonValueKind.Null } json) return [];
        ImmutableArray<GradedArea> ground;
        try { ground = json.Deserialize<ImmutableArray<GradedArea>>(CampaignContent.JsonOptions); }
        catch (JsonException e) { throw new SaveException("The save's levelled ground cannot be read: " + e.Message); }
        if (ground.IsDefault || ground.Length > GradedArea.Most || ground.Any(a => a is not { IsValid: true }))
            throw new SaveException("The save's levelled ground is damaged.");
        return ground;
    }
}
