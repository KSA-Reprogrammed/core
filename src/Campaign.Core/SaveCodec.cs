using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core;

/// <summary>Where a physical part lives in the native save that carries this campaign snapshot.</summary>
public readonly record struct PartLocation(string VesselId, uint LocalInstanceId);

/// <summary>
/// One campaign snapshot as stored inside a native save: the state, a per-save generation identity,
/// and the native location of every part that owns campaign state.
/// </summary>
public sealed record CampaignSave(Guid GenerationId, CampaignState State,
    ImmutableSortedDictionary<PartKey, PartLocation> Locations)
{
    /// <summary>What reading it changed to fit the installed content (a newer or another release): said, never silent.</summary>
    public IReadOnlyList<string> Repairs { get; init; } = [];
}

/// <summary>A campaign snapshot that cannot be read. The message is shown to the player; the file is never modified.</summary>
public sealed class SaveException(string message) : Exception(message);

/// <summary>
/// Versioned, deterministic serialization of <see cref="CampaignSave"/>. The stored shape is deliberately
/// separate from the in-memory records so refactoring the rules cannot silently change the save format.
/// </summary>
public static class SaveCodec
{
    public const int SchemaVersion = 3;
    /// <summary>Still read: the schema before money and the space center's levels, which then start as in a new campaign.</summary>
    public const int OldestSchemaVersion = 2;
    public const int MaximumBytes = 4 * 1024 * 1024;
    private const double Tolerance = 1e-6;

    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32
    };

    private sealed class SaveDto
    {
        public required int SchemaVersion { get; init; }
        public required Guid CampaignId { get; init; }
        public required Guid GenerationId { get; init; }
        public required string Mode { get; init; }
        public required double UniverseSeconds { get; init; }
        public required SortedDictionary<string, double> CreditedScience { get; init; }
        public required double ScienceSpent { get; init; }
        public required string[] UnlockedNodes { get; init; }
        public required string LinkOverride { get; init; }
        public required EquipmentDto[] Equipment { get; init; }
        // Since schema 3.
        public double? Funds { get; init; }
        public double? Reputation { get; init; }
        public SortedDictionary<string, int>? Facilities { get; init; }
        // The player's choices for the career; a save without them has the usual ones.
        public OptionsDto? Options { get; init; }
        // Planted flags; none when absent.
        public FlagDto[]? Flags { get; init; }
        // Contracts: science they paid, and their book (Contracts/ContractSave.cs); nothing when absent.
        public double? ScienceBonus { get; init; }
        public JsonElement? Contracts { get; init; }
        public JsonElement? Milestones { get; init; }
        public JsonElement? Crew { get; init; }
        public SortedDictionary<string, double>? Strategies { get; init; }
        // What is known of each body's surface (Observation/Knowledge.cs); nothing when absent.
        public SortedDictionary<string, string>? Observation { get; init; }
        // Running drills and converters, analysed biomes (Resources/IsruSave.cs); nothing when absent.
        public JsonElement? Isru { get; init; }
        // Ground levelled for buildings (Colonies/Ground.cs); none when absent.
        public JsonElement? Ground { get; init; }
        // The colonies founded (Colonies/Colonies.cs); none when absent.
        public JsonElement? Colonies { get; init; }
        // Stress of the crew under way (Crew/Stress.cs); nobody stressed when absent.
        public JsonElement? Stress { get; init; }
    }

    private sealed class FlagDto
    {
        public required string Name { get; init; }
        public required string Body { get; init; }
        public required double Latitude { get; init; }
        public required double Longitude { get; init; }
        public required double Radius { get; init; }
        public required double Heading { get; init; }
        public required double UniverseSeconds { get; init; }
        public required string Picture { get; init; }
        public required string PlantedBy { get; init; }
    }

    private sealed class OptionsDto
    {
        public required string Agency { get; init; }
        public required string Flag { get; init; }
        public required double FundsRewards { get; init; }
        public required double FacilityPrices { get; init; }
        public required bool FacilityLimits { get; init; }
    }

    private sealed class EquipmentDto
    {
        public required Guid Part { get; init; }
        public required string PartId { get; init; }
        public required string VesselId { get; init; }
        public required uint LocalInstanceId { get; init; }
        public required InstrumentDto[] Instruments { get; init; }
        public required string[] Setups { get; init; }
        public required bool TransmitterEnabled { get; init; }
        public required string Transmission { get; init; }
        public required SortedDictionary<string, double> Drive { get; init; }
        public required int DriveResets { get; init; }
        public required double CollectedMb { get; init; }
        public required double TransmittedMb { get; init; }
        public required double EnergyConsumedJoules { get; init; }
        // A scanner switched on; off when absent.
        public bool? ScannerEnabled { get; init; }
        // Files a laboratory made of samples; none when absent.
        public SortedDictionary<string, double>? Analysed { get; init; }
    }

    private sealed class InstrumentDto
    {
        public required string Experiment { get; init; }
        public required bool Enabled { get; init; }
        public required string Status { get; init; }
        public required double SampleUsedMb { get; init; }
    }

    public static byte[] Encode(CampaignSave save)
    {
        var state = save.State;
        if (save.GenerationId == Guid.Empty) throw new SaveException("Campaign snapshot has no generation identity.");
        if (state.Equipment.Keys.Any(k => !save.Locations.ContainsKey(k)))
            throw new SaveException("Cannot save the campaign: a science part is not owned by a saved native part.");
        if (save.Locations.Keys.Count(k => !state.Isru.Parts.ContainsKey(k)) != state.Equipment.Count)
            throw new SaveException("Cannot save the campaign: a native location is recorded for a part with no science equipment.");

        var dto = new SaveDto
        {
            SchemaVersion = SchemaVersion,
            CampaignId = state.CampaignId,
            GenerationId = save.GenerationId,
            Mode = state.Mode.ToString(),
            UniverseSeconds = state.UniverseSeconds,
            CreditedScience = Keyed(state.CreditedScience),
            ScienceSpent = state.ScienceSpent,
            UnlockedNodes = [.. state.UnlockedNodes],
            LinkOverride = state.LinkOverride.ToString(),
            Funds = state.Funds,
            Reputation = state.Reputation,
            Facilities = new(state.Facilities, StringComparer.Ordinal),
            Options = state.Options == CareerOptions.Default ? null : new OptionsDto
            {
                Agency = state.Options.Agency,
                Flag = state.Options.Flag,
                FundsRewards = state.Options.FundsRewards,
                FacilityPrices = state.Options.FacilityPrices,
                FacilityLimits = state.Options.FacilityLimits
            },
            Flags = state.Flags.IsDefaultOrEmpty ? null : [.. state.Flags.Select(f => new FlagDto
            {
                Name = f.Name, Body = f.Body, Latitude = f.Latitude, Longitude = f.Longitude, Radius = f.Radius,
                Heading = f.Heading, UniverseSeconds = f.UniverseSeconds, Picture = f.Picture, PlantedBy = f.PlantedBy
            })],
            ScienceBonus = state.ScienceBonus == 0 ? null : state.ScienceBonus,
            Contracts = Contracts.ContractSave.Encode(state.Contracts),
            Milestones = Milestones.MilestoneSave.Encode(state.Milestones),
            Crew = Crew.CrewSave.Encode(state.Crew),
            Strategies = state.Strategies.IsEmpty ? null : new(state.Strategies, StringComparer.Ordinal),
            Equipment = [.. state.Equipment.Select(e => new EquipmentDto
            {
                Part = e.Key.Value,
                PartId = e.Value.PartId,
                VesselId = save.Locations[e.Key].VesselId,
                LocalInstanceId = save.Locations[e.Key].LocalInstanceId,
                Instruments = [.. e.Value.Instruments.Select(i => new InstrumentDto
                {
                    Experiment = i.Key,
                    Enabled = i.Value.Enabled,
                    Status = i.Value.Status.ToString(),
                    SampleUsedMb = i.Value.SampleUsedMb
                })],
                Setups = [.. e.Value.Setups],
                TransmitterEnabled = e.Value.TransmitterEnabled,
                Transmission = e.Value.Transmission.ToString(),
                Drive = Keyed(e.Value.Drive),
                DriveResets = e.Value.DriveResets,
                CollectedMb = e.Value.CollectedMb,
                TransmittedMb = e.Value.TransmittedMb,
                EnergyConsumedJoules = e.Value.EnergyConsumedJoules,
                ScannerEnabled = e.Value.ScannerEnabled ? true : null,
                Analysed = e.Value.Analysed.IsEmpty ? null : Keyed(e.Value.Analysed)
            })],
            Observation = state.Knowledge.Encode(),
            Isru = Resources.IsruSave.Encode(state.Isru, save.Locations),
            Ground = Colonies.GroundSave.Encode(state.Ground),
            Colonies = Core.Colonies.ColonySave.Encode(state.Colonies),
            Stress = Crew.StressSave.Encode(state.Stress)
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(dto, Options);
        if (bytes.Length > MaximumBytes) throw new SaveException("Campaign snapshot exceeds the size limit.");
        return bytes;
    }

    /// <summary>
    /// Reads and fully validates a snapshot. Throws <see cref="SaveException"/> on damage: a broken shape, an invalid
    /// amount, an identity missing or used twice. What only no longer fits the installed content (a part, subject,
    /// experiment, slot or building a newer release changed) is fitted to it instead, each change in
    /// <see cref="CampaignSave.Repairs"/>: an update never costs a career.
    /// </summary>
    public static CampaignSave Decode(ReadOnlySpan<byte> bytes, CampaignContent content)
    {
        if (bytes.Length > MaximumBytes) throw new SaveException("Campaign snapshot exceeds the size limit.");
        SaveDto dto;
        try
        {
            var reader = new Utf8JsonReader(bytes);
            using (var document = JsonDocument.ParseValue(ref reader))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty(nameof(SaveDto.SchemaVersion), out var version)
                    || version.ValueKind != JsonValueKind.Number
                    || !version.TryGetInt32(out int schema))
                    throw new SaveException("Campaign snapshot has no schema version.");
                if (schema < OldestSchemaVersion || schema > SchemaVersion)
                    throw new SaveException($"Unsupported campaign save schema {schema}; this version reads schema {OldestSchemaVersion} to {SchemaVersion}. The save was left untouched.");
            }
            dto = JsonSerializer.Deserialize<SaveDto>(bytes, Options) ?? throw new SaveException("Campaign snapshot is empty.");
        }
        catch (JsonException e) { throw new SaveException("Campaign snapshot is corrupt: " + e.Message); }

        static void Require(bool condition, string problem)
        {
            if (!condition) throw new SaveException("Campaign snapshot is invalid: " + problem);
        }
        static bool Amount(double x) => double.IsFinite(x) && x >= 0;
        // Enum.TryParse alone also accepts numbers and comma lists; only the exact name is a valid save value.
        static bool Named<T>(string? text, out T value) where T : struct, Enum =>
            Enum.TryParse(text, out value) && Enum.IsDefined(value) && value.ToString() == text;

        Require(dto.CampaignId != Guid.Empty && dto.GenerationId != Guid.Empty, "missing identity.");
        Require(Named(dto.Mode, out CampaignMode mode), $"unknown mode '{dto.Mode}'.");
        Require(Named(dto.LinkOverride, out LinkOverride linkOverride), $"unknown link override '{dto.LinkOverride}'.");
        Require(Amount(dto.UniverseSeconds) && Amount(dto.ScienceSpent), "invalid time or spending.");
        Require(dto.CreditedScience is not null && dto.UnlockedNodes is not null && dto.Equipment is not null, "missing section.");

        var repairs = new List<string>();
        var credited = ImmutableSortedDictionary.CreateBuilder<SubjectId, double>();
        foreach (var entry in dto.CreditedScience!)
        {
            var subject = ParseSubject(entry.Key);
            Require(Amount(entry.Value), $"credit for '{entry.Key}' is not a valid amount.");
            if (!content.IsValidSubject(subject))
            {
                repairs.Add($"credit for '{entry.Key}' dropped: not in the installed content.");
                continue;
            }
            double cap = content.SubjectValue(subject);
            if (entry.Value > cap + Tolerance) repairs.Add($"credit for '{entry.Key}' cut to its cap of {cap:0.###}.");
            credited[subject] = Math.Min(entry.Value, cap);
        }

        var unlocked = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string id in dto.UnlockedNodes!)
        {
            Require(id is not null, "a research node has no name.");
            Require(!content.TryNode(id!, out _) || unlocked.Add(id!), $"research node '{id}' is listed twice.");
        }
        // The tree can be another than the one the campaign was saved with (the shipped one, an exported one): a node
        // it does not have is dropped, so is one left without its prerequisite, and what it starts with is owned.
        unlocked.UnionWith(content.InitialNodes);
        var owned = unlocked.ToImmutable();
        while (true)
        {
            var researched = content.Researched(owned);
            var kept = owned.Where(id => CampaignRules.PrerequisitesMet(content.Node(id), researched)).ToImmutableSortedSet(StringComparer.Ordinal);
            if (kept.Count == owned.Count) break;
            owned = kept;
        }
        // Spending is not re-derived from node costs: a later balance change must not invalidate old saves.
        Require(Amount(dto.ScienceBonus ?? 0), "invalid science bonus.");
        // Credits dropped or cut above can leave more spent than earned: nothing is owed, nothing is left to spend.
        double earned = credited.Values.Sum() + (dto.ScienceBonus ?? 0), spent = dto.ScienceSpent;
        if (spent > earned + Tolerance)
        {
            repairs.Add($"science spent cut from {spent:0.##} to the {earned:0.##} earned.");
            spent = earned;
        }

        // Schema 2 knew no money: such a campaign gets what a new one starts with, and its buildings their first level.
        bool moneyless = dto.SchemaVersion < 3;
        Require(moneyless ? dto.Funds is null && dto.Reputation is null && dto.Facilities is null
            : dto.Funds is not null && dto.Reputation is not null && dto.Facilities is not null, "money and buildings do not fit the schema.");
        double funds = dto.Funds ?? content.Economy.StartingFunds, reputation = dto.Reputation ?? 0;
        // Either can be below nothing: a failed contract's penalty is owed in full.
        Require(double.IsFinite(funds) && double.IsFinite(reputation), "invalid funds or reputation.");
        reputation = content.Economy.Standing(reputation, 0);
        var levels = CampaignState.NoFacilities.ToBuilder();
        foreach (var level in dto.Facilities ?? [])
        {
            Require(level.Key is not null && level.Value >= 1, $"facility '{level.Key}' has no level {level.Value}.");
            if (!content.TryFacility(level.Key!, out var facility))
            {
                repairs.Add($"facility '{level.Key}' dropped: not in the installed content.");
                continue;
            }
            int kept = Math.Min(level.Value, facility.Levels);
            if (kept < level.Value) repairs.Add($"facility '{level.Key}' down to its top level {kept}.");
            if (kept > 1) levels[level.Key!] = kept;
        }

        var options = dto.Options is { } picked
            ? new CareerOptions(picked.Agency, picked.Flag, picked.FundsRewards, picked.FacilityPrices, picked.FacilityLimits)
            : CareerOptions.Default;
        Require(options.Agency is not null && options.Flag is not null && options.IsValid, "career options out of range.");

        var flags = (dto.Flags ?? []).Select(f => f is null ? null
            : new PlantedFlag(f.Name, f.Body, f.Latitude, f.Longitude, f.Radius, f.Heading, f.UniverseSeconds, f.Picture, f.PlantedBy)).ToArray();
        Require(flags.Length <= PlantedFlag.Most && flags.All(f => f is { IsValid: true }), "a planted flag is invalid.");

        var equipment = ImmutableSortedDictionary.CreateBuilder<PartKey, EquipmentState>();
        var locations = ImmutableSortedDictionary.CreateBuilder<PartKey, PartLocation>();
        var usedLocations = new HashSet<PartLocation>();
        foreach (var e in dto.Equipment!)
        {
            Require(e is not null && e.Part != Guid.Empty && !string.IsNullOrWhiteSpace(e.VesselId) && e.PartId is not null, "equipment entry without identity.");
            var key = new PartKey(e!.Part);
            Require(Named(e.Transmission, out TransmissionStatus transmission), "unknown transmitter status.");
            Require(Amount(e.CollectedMb) && Amount(e.TransmittedMb) && Amount(e.EnergyConsumedJoules) && e.DriveResets >= 0, "invalid equipment totals.");
            Require(e.Drive is not null && e.Instruments is not null && e.Setups is not null, "equipment with a missing section.");
            if (!content.TryEquipment(e.PartId!, out var known))
            {
                repairs.Add($"science of a '{e.PartId}' dropped: that part carries none in the installed content.");
                continue;
            }
            bool transmitter = e.TransmitterEnabled && known.Transmitter is not null, scanner = e.ScannerEnabled == true && known.Scanner is not null;
            if (transmitter != e.TransmitterEnabled || scanner != (e.ScannerEnabled == true))
                repairs.Add($"a '{e.PartId}' switched off what it no longer has (transmitter or scanner).");

            // Slot choices: within what any research could give the part, from its group, no experiment twice. A slot
            // or a choice the installed content no longer offers is emptied.
            var offered = known.Slots is { } slots ? content.Group(slots.Group).Setups.Select(s => s.ExperimentId).ToHashSet(StringComparer.Ordinal) : [];
            int most = known.Slots is null ? 0 : CampaignContent.MaxSlotCount(known.Slots);
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            var setups = new List<string>();
            foreach (string? setup in e.Setups!)
            {
                Require(setup is not null && (setup.Length == 0 || !chosen.Contains(setup)), $"slot choice '{setup}' is not valid for '{e.PartId}'.");
                if (setups.Count >= most)
                {
                    repairs.Add($"a '{e.PartId}' dropped a slot the installed content does not give it.");
                    continue;
                }
                bool kept = setup!.Length == 0 || offered.Contains(setup);
                if (!kept) repairs.Add($"a '{e.PartId}' emptied its slot choice '{setup}': not offered by the installed content.");
                setups.Add(kept ? setup : "");
                if (kept && setup.Length > 0) chosen.Add(setup);
            }

            // Instruments: exactly the built-in experiments plus the chosen ones; one not carried any more goes, one
            // new to the part comes as a new one.
            var expected = new HashSet<string>(known.Experiments ?? [], StringComparer.Ordinal);
            expected.UnionWith(chosen);
            var instruments = EquipmentState.NoInstruments.ToBuilder();
            foreach (var i in e.Instruments!)
            {
                Require(i?.Experiment is not null && !instruments.ContainsKey(i.Experiment), $"'{e.PartId}' lists an instrument twice or without its experiment.");
                Require(Named(i!.Status, out CollectionStatus status), "unknown instrument status.");
                Require(Amount(i.SampleUsedMb), "an instrument used a negative amount of sample material.");
                if (!expected.Contains(i.Experiment))
                {
                    repairs.Add($"a '{e.PartId}' dropped its '{i.Experiment}' instrument: no longer carried.");
                    continue;
                }
                var experiment = content.Experiment(i.Experiment);
                double used = Math.Min(i.SampleUsedMb, experiment.SampleRuns * experiment.DataMb);
                if (i.SampleUsedMb > used + Tolerance) repairs.Add($"a '{e.PartId}' had its {i.Experiment} sample use cut to what it holds now.");
                instruments[i.Experiment] = new InstrumentState(i.Enabled, status, used);
            }
            foreach (string missing in expected.Where(id => !instruments.ContainsKey(id)))
            {
                repairs.Add($"a '{e.PartId}' gained its '{missing}' instrument.");
                instruments[missing] = new InstrumentState();
            }

            // Stored data: a subject the installed content no longer has goes. Data above what the drive holds now is
            // kept (the drive takes no more until it is emptied); a part with no drive any more keeps none.
            var drive = ImmutableSortedDictionary.CreateBuilder<SubjectId, double>();
            foreach (var file in e.Drive!)
            {
                var subject = ParseSubject(file.Key);
                Require(Amount(file.Value), "invalid stored data.");
                if (!content.IsValidSubject(subject))
                {
                    repairs.Add($"stored data '{file.Key}' dropped: not in the installed content.");
                    continue;
                }
                if (file.Value > 0) drive[subject] = file.Value;
            }
            var analysed = ImmutableSortedDictionary.CreateBuilder<SubjectId, double>();
            foreach (var file in e.Analysed ?? [])
            {
                var subject = ParseSubject(file.Key);
                Require(Amount(file.Value), "invalid stored data.");
                if (!content.IsValidSubject(subject) || !content.Experiment(subject.ExperimentId).IsSample)
                {
                    repairs.Add($"analysed data '{file.Key}' dropped: not of a sample in the installed content.");
                    continue;
                }
                if (file.Value > 0) analysed[subject] = file.Value;
            }
            if (known.Drive is null && (drive.Count > 0 || analysed.Count > 0))
            {
                repairs.Add($"the data on a '{e.PartId}' dropped: that part has no drive in the installed content.");
                drive.Clear();
                analysed.Clear();
            }

            var location = new PartLocation(e.VesselId, e.LocalInstanceId);
            Require(!equipment.ContainsKey(key), "a part identity is used twice.");
            Require(usedLocations.Add(location), "two science parts claim the same native part.");
            equipment[key] = new EquipmentState
            {
                PartId = e.PartId!,
                Instruments = instruments.ToImmutable(),
                Setups = [.. setups],
                TransmitterEnabled = transmitter,
                Transmission = transmission,
                Drive = drive.ToImmutable(),
                Analysed = analysed.ToImmutable(),
                DriveResets = e.DriveResets,
                CollectedMb = e.CollectedMb,
                TransmittedMb = e.TransmittedMb,
                EnergyConsumedJoules = e.EnergyConsumedJoules,
                ScannerEnabled = scanner
            };
            locations[key] = location;
        }

        // A strategy the installed content no longer has is dropped: its file can be taken out of a career.
        Require(dto.Strategies is null || dto.Strategies.All(s => s.Key is not null && s.Value > 0 && s.Value <= 1), "a strategy's commitment is out of range.");
        var strategies = (dto.Strategies ?? []).Where(s => content.Strategies.TryGet(s.Key, out _))
            .ToImmutableSortedDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);

        return new CampaignSave(dto.GenerationId, new CampaignState
        {
            CampaignId = dto.CampaignId,
            Mode = mode,
            UniverseSeconds = dto.UniverseSeconds,
            CreditedScience = credited.ToImmutable(),
            ScienceSpent = spent,
            UnlockedNodes = owned,
            LinkOverride = linkOverride,
            Funds = funds,
            Reputation = reputation,
            Facilities = levels.ToImmutable(),
            Options = options,
            Flags = [.. flags.Select(f => f!)],
            ScienceBonus = dto.ScienceBonus ?? 0,
            Contracts = Contracts.ContractSave.Decode(dto.Contracts, content),
            Milestones = Milestones.MilestoneSave.Decode(dto.Milestones),
            Crew = Crew.CrewSave.Decode(dto.Crew),
            Strategies = strategies,
            Knowledge = Observation.Knowledge.Decode(dto.Observation),
            Isru = Resources.IsruSave.Decode(dto.Isru, locations),
            Ground = Colonies.GroundSave.Decode(dto.Ground),
            Colonies = Colonies.ColonySave.Decode(dto.Colonies),
            Stress = Crew.StressSave.Decode(dto.Stress),
            Equipment = equipment.ToImmutable()
        }, locations.ToImmutable()) { Repairs = repairs };
    }

    private static SortedDictionary<string, double> Keyed(ImmutableSortedDictionary<SubjectId, double> values)
    {
        var result = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var value in values) result[value.Key.ToString()] = value.Value;
        return result;
    }

    private static SubjectId ParseSubject(string text)
    {
        try { return SubjectId.Parse(text); }
        catch (FormatException e) { throw new SaveException("Campaign snapshot is invalid: " + e.Message); }
    }
}
