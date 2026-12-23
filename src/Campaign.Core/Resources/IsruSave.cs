using System.Collections.Immutable;
using System.Text.Json;

namespace Campaign.Core.Resources;

/// <summary>ISRU's place in a save: the map's seed, the running parts where they sit in the native save, and the analysed biomes. Absent while empty.</summary>
public static class IsruSave
{
    private sealed record PartDto(Guid Part, string PartId, string VesselId, uint LocalInstanceId, int Running);
    private sealed record Dto(PartDto[] Parts, string[] Analysed, int Seed);

    /// <summary>A running part whose native part is not in the save (it was just destroyed) is left out.</summary>
    public static JsonElement? Encode(IsruState state, IReadOnlyDictionary<PartKey, PartLocation> locations) =>
        state.Parts.IsEmpty && state.Analysed.IsEmpty && state.Seed == 0 ? null : JsonSerializer.SerializeToElement(new Dto(
            [.. state.Parts.Where(p => locations.ContainsKey(p.Key)).Select(p =>
                new PartDto(p.Key.Value, p.Value.PartId, locations[p.Key].VesselId, locations[p.Key].LocalInstanceId, p.Value.Running))],
            [.. state.Analysed], state.Seed));

    /// <summary>Throws <see cref="SaveException"/> when the element is damaged. Adds the parts' native places to <paramref name="locations"/>.</summary>
    public static IsruState Decode(JsonElement? element, ImmutableSortedDictionary<PartKey, PartLocation>.Builder locations)
    {
        if (element is not { ValueKind: not JsonValueKind.Null } json) return IsruState.Empty;
        Dto dto;
        try { dto = json.Deserialize<Dto>() ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new SaveException("The save's ISRU cannot be read: " + e.Message); }
        if (dto.Parts is null || dto.Analysed is null || dto.Seed < 0 || dto.Analysed.Any(a => string.IsNullOrEmpty(a)))
            throw new SaveException("The save's ISRU is damaged.");
        var parts = ImmutableSortedDictionary.CreateBuilder<PartKey, IsruRun>();
        foreach (var p in dto.Parts)
        {
            var key = new PartKey(p.Part);
            if (p is not { Running: > 0, PartId.Length: > 0, VesselId.Length: > 0 } || p.Part == Guid.Empty || locations.ContainsKey(key))
                throw new SaveException("The save's ISRU is damaged: a running part.");
            parts[key] = new(p.PartId, p.Running);
            locations[key] = new(p.VesselId, p.LocalInstanceId);
        }
        return new(parts.ToImmutable(), ImmutableSortedSet.CreateRange(StringComparer.Ordinal, dto.Analysed)) { Seed = dto.Seed };
    }
}
