using System.Collections.Immutable;
using System.Text.Json;
using Campaign.Core.Contracts;

namespace Campaign.Core.Milestones;

/// <summary>Stable save data for the achievement ledger and trips still in progress.</summary>
public static class MilestoneSave
{
    private sealed record EntryDto(string Kind, string Body, int Tier, double Value, double UniverseSeconds,
        string Vessel, Payout Paid, bool Crewed, string? Id = null, string? Title = null, string? Headline = null,
        string? ObservedBody = null);

    private sealed record BookDto(EntryDto[] Entries, SortedDictionary<string, double> BestRecords,
        SortedDictionary<string, int> RecordTiers, SortedDictionary<string, SortedDictionary<string, string>> Trips, int Unseen);

    public static JsonElement? Encode(MilestoneBook book)
    {
        if (book.Entries.IsEmpty && book.BestRecords.IsEmpty && book.Trips.IsEmpty) return null;
        var trips = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (vessel, trip) in book.Trips)
            trips.Add(vessel, NamedMap(trip.Select(mark => KeyValuePair.Create(mark.Key, mark.Value.ToString()))));
        return JsonSerializer.SerializeToElement(new BookDto(
            [.. book.Entries.Select(e => new EntryDto(e.Kind.ToString(), e.Body, e.Tier, e.Value, e.UniverseSeconds,
                e.Vessel, e.Paid, e.Crewed, e.DefinitionId, e.Title, e.Headline, e.ObservedBody))],
            NamedMap(book.BestRecords), NamedMap(book.RecordTiers),
            trips, book.Unseen), CampaignContent.JsonOptions);
    }

    public static MilestoneBook Decode(JsonElement? element)
    {
        if (element is not { ValueKind: not JsonValueKind.Null } json) return MilestoneBook.Empty;
        BookDto dto;
        try { dto = json.Deserialize<BookDto>(CampaignContent.JsonOptions) ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new SaveException("The save's milestone ledger cannot be read: " + e.Message); }

        static void Require(bool condition, string problem)
        {
            if (!condition) throw new SaveException("The save's milestone ledger is damaged: " + problem);
        }

        static bool Amount(double value) => double.IsFinite(value) && value >= 0;
        var savedEntries = dto.Entries ?? throw new SaveException("The save's milestone ledger is missing its entries.");
        Require(dto.BestRecords is not null && dto.RecordTiers is not null && dto.Trips is not null, "a section is missing.");
        Require(dto.Unseen >= 0 && dto.Unseen <= savedEntries.Length, "invalid unread count.");
        var entries = ImmutableArray.CreateBuilder<MilestoneEntry>(savedEntries.Length);
        var keys = new HashSet<(string, string, int)>();
        foreach (var e in savedEntries)
        {
            Require(e is not null, "an entry is missing.");
            Require(NamedKind(e!.Kind, out var kind), "unknown event.");
            Require(e.Id is null || MilestoneCatalog.ValidId(e.Id), "invalid achievement ID.");
            bool bodyValid = e.Body == "" || !string.IsNullOrWhiteSpace(e.Body);
            if (e.Id is null) bodyValid = kind.IsGlobal() ? e.Body == "" : !string.IsNullOrWhiteSpace(e.Body);
            Require(bodyValid && (e.ObservedBody is null || !string.IsNullOrWhiteSpace(e.ObservedBody)), "invalid body.");
            Require(kind.IsRecord() ? e.Tier > 0 && e.Value > 0 : e.Tier == 0 && e.Value == 0, "invalid tier or value.");
            Require(e.Vessel is not null && Amount(e.Value) && Amount(e.UniverseSeconds) && e.Paid is { IsValid: true },
                "invalid vessel, amount or time.");
            Require(keys.Add((e.Id ?? e.Kind, e.Body, e.Tier)), "duplicate achievement.");
            entries.Add(new(kind, e.Body, e.Tier, e.Value, e.UniverseSeconds, e.Vessel!, e.Paid, e.Crewed, e.Id, e.Title, e.Headline, e.ObservedBody));
        }

        var records = MilestoneBook.Empty.BestRecords.ToBuilder();
        foreach (var (key, value) in dto.BestRecords!)
        {
            Require(ValidRecordKey(key) && Amount(value), "invalid record.");
            records.Add(key, value);
        }
        var tiers = MilestoneBook.Empty.RecordTiers.ToBuilder();
        foreach (var (key, tier) in dto.RecordTiers!)
        {
            Require(ValidRecordKey(key) && tier > 0, "invalid record tier.");
            tiers.Add(key, tier);
        }

        const TripMarks allMarks = TripMarks.Flyby | TripMarks.Orbit | TripMarks.Surface;
        var trips = MilestoneBook.Empty.Trips.ToBuilder();
        foreach (var (vessel, source) in dto.Trips!)
        {
            Require(!string.IsNullOrWhiteSpace(vessel) && source is { Count: > 0 }, "invalid vessel trip.");
            var trip = ImmutableSortedDictionary.CreateBuilder<string, TripMarks>(StringComparer.Ordinal);
            foreach (var (body, name) in source!)
            {
                bool named = Enum.TryParse(name, out TripMarks marks) && marks != TripMarks.None
                    && (marks & ~allMarks) == 0 && marks.ToString() == name;
                Require(!string.IsNullOrWhiteSpace(body) && named, "invalid visit.");
                trip.Add(body, marks);
            }
            trips.Add(vessel, trip.ToImmutable());
        }

        return new()
        {
            Entries = entries.MoveToImmutable(),
            BestRecords = records.ToImmutable(),
            RecordTiers = tiers.ToImmutable(),
            Trips = trips.ToImmutable(),
            Unseen = dto.Unseen
        };
    }

    private static bool NamedKind(string? name, out MilestoneKind kind) =>
        Enum.TryParse(name, out kind) && Enum.IsDefined(kind) && kind.ToString() == name;

    private static bool ValidRecordKey(string key)
    {
        int separator = key.IndexOf(':');
        return separator < 0 ? MilestoneCatalog.ValidId(key)
            : MilestoneCatalog.ValidId(key[..separator]) && !string.IsNullOrWhiteSpace(key[(separator + 1)..]);
    }

    private static SortedDictionary<string, T> NamedMap<T>(IEnumerable<KeyValuePair<string, T>> pairs) =>
        new(pairs.ToDictionary(StringComparer.Ordinal), StringComparer.Ordinal);
}
