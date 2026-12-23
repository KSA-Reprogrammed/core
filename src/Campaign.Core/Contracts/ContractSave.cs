using System.Text.Json;

namespace Campaign.Core.Contracts;

/// <summary>
/// The contract book's place in a save: one element, absent while there is nothing to remember. Generated
/// contracts are stored whole, in the pack format; written-out ones by id, and an active one whose pack has since
/// been taken away is dropped on reading.
/// </summary>
public static class ContractSave
{
    private sealed record BookDto(ActiveDto[] Active, SortedDictionary<string, int> Completed, SortedDictionary<string, double> CompletedAt,
        string[] Feats, SortedDictionary<string, string[]> Trips, OfferDto[] Offers, int Drawn, double NextDrawAt,
        SortedDictionary<string, double>? Seen = null, SortedDictionary<string, string[]>? Defined = null, SortedDictionary<string, string>? Merged = null);
    private sealed record ActiveDto(string Id, double AcceptedAt, string[] Done, SortedDictionary<string, double> Since, ContractDefinition? Own = null);
    private sealed record OfferDto(ContractDefinition Definition, double ExpiresAt);

    public static JsonElement? Encode(ContractBook book)
    {
        if (book == ContractBook.Empty || (book.Active.IsEmpty && book.Offers.IsEmpty && book.Completed.IsEmpty && book.Feats.IsEmpty
            && book.Trips.IsEmpty && book.Seen.IsEmpty && book.Drawn == 0 && book.NextDrawAt == 0 && book.Defined.IsEmpty && book.Merged.IsEmpty)) return null;
        var dto = new BookDto(
            [.. book.Active.Select(a => new ActiveDto(a.Id, a.AcceptedAt, [.. a.Progress.Done], new(a.Progress.Since, StringComparer.Ordinal), a.Own))],
            new(book.Completed, StringComparer.Ordinal), new(book.CompletedAt, StringComparer.Ordinal), [.. book.Feats],
            new(book.Trips.ToDictionary(t => t.Key, t => t.Value.ToArray()), StringComparer.Ordinal),
            [.. book.Offers.Select(o => new OfferDto(o.Definition, o.ExpiresAt))], book.Drawn, book.NextDrawAt,
            book.Seen.IsEmpty ? null : new(book.Seen, StringComparer.Ordinal),
            book.Defined.IsEmpty ? null : new(book.Defined.ToDictionary(d => d.Key, d => d.Value.ToArray()), StringComparer.Ordinal),
            book.Merged.IsEmpty ? null : new(book.Merged, StringComparer.Ordinal));
        return JsonSerializer.SerializeToElement(dto, CampaignContent.JsonOptions);
    }

    /// <summary>Throws <see cref="SaveException"/> when the element is not a contract book this version can read.</summary>
    public static ContractBook Decode(JsonElement? element, CampaignContent content)
    {
        if (element is not { ValueKind: not JsonValueKind.Null } json) return ContractBook.Empty;
        BookDto dto;
        try { dto = json.Deserialize<BookDto>(CampaignContent.JsonOptions) ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new SaveException("The save's contracts cannot be read: " + e.Message); }

        static void Require(bool condition, string what) { if (!condition) throw new SaveException("The save's contracts are damaged: " + what); }
        static bool Time(double seconds) => double.IsFinite(seconds) && seconds >= 0;
        Require(dto.Active.All(a => a is { Id.Length: > 0, Done: not null, Since: not null } && Time(a.AcceptedAt) && a.Since.Values.All(Time)
            && (a.Own is null || (a.Own.Id == a.Id && !a.Own.Problems().Any()))), "an active contract.");
        Require(dto.Active.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() == dto.Active.Length, "a contract is active twice.");
        Require(dto.Offers.All(o => o?.Definition is not null && !o.Definition.Problems().Any() && double.IsFinite(o.ExpiresAt)), "an offer.");
        Require(dto.Completed.Values.All(n => n > 0) && dto.CompletedAt.Values.All(Time) && dto.Drawn >= 0 && Time(dto.NextDrawAt), "a count or a time.");
        Require(dto.Feats.Concat(dto.Trips.Values.SelectMany(t => t)).All(IsFeat), "a feat.");

        return new ContractBook
        {
            // A written-out contract whose pack is no longer installed is let go.
            Active = [.. dto.Active.Where(a => a.Own is { } own ? own.Supported(content)
                : content.Contracts.TryGet(a.Id, out var written) && written.Supported(content)).Select(a =>
                new ActiveContract(a.Id, a.AcceptedAt, new(ContractBook.Names(a.Done), ContractProgress.None.Since.AddRange(a.Since)), a.Own))],
            Completed = ContractBook.Empty.Completed.AddRange(dto.Completed),
            CompletedAt = ContractBook.Empty.CompletedAt.AddRange(dto.CompletedAt),
            Feats = ContractBook.Names(dto.Feats),
            Trips = ContractBook.Empty.Trips.AddRange(dto.Trips.Select(t => KeyValuePair.Create(t.Key, ContractBook.Names(t.Value)))),
            Offers = [.. dto.Offers.Where(o => o.Definition.Supported(content)).Select(o => new ContractOffer(o.Definition, o.ExpiresAt))],
            Drawn = dto.Drawn,
            NextDrawAt = dto.NextDrawAt,
            Seen = ContractBook.Empty.Seen.AddRange((dto.Seen ?? []).Where(s => Time(s.Value))),
            Defined = ContractBook.Empty.Defined.AddRange((dto.Defined ?? []).Where(d => d.Value is { Length: > 0 })
                .Select(d => KeyValuePair.Create(d.Key, ContractBook.Names(d.Value)))),
            Merged = ContractBook.Empty.Merged.AddRange((dto.Merged ?? []).Where(m => m.Value is { Length: > 0 } && m.Key != m.Value))
        };
    }

    private static bool IsFeat(string name) =>
        name?.Split(':', 2) is { Length: 2 } parts && Enum.TryParse<Feat>(parts[0], out var feat) && Enum.IsDefined(feat) && parts[1].Length > 0;
}
