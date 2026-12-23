using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class SaveCodecTests
{
    private static readonly Guid Generation = new("11111111-2222-3333-4444-555555555555");

    /// <summary>
    /// A save exercising every field. Equipment order in the JSON follows the keys: 0 = probe (two slots),
    /// 1 = antenna, 2 = canister (samples), 3 = capsule (files and samples).
    /// </summary>
    private static CampaignSave RichSave()
    {
        var state = NewState() with { UniverseSeconds = 12345.678, LinkOverride = LinkOverride.Blocked };
        state = state.WithCredit(TempLow, 10).WithCredit(MagSpace, 2.5).WithCredit(TempMunLow, 1.0 / 3).WithCredit(GooKerbin, 15);
        state = CampaignRules.Purchase(state, Content, "science").State;

        var probe = Part("probe") with
        {
            Setups = ["rad", "spectro"],
            Instruments = EquipmentState.NoInstruments
                .Add("rad", new InstrumentState(true, CollectionStatus.Running))
                .Add("spectro", new InstrumentState()),
            CollectedMb = 7.25,
            EnergyConsumedJoules = 1234.5
        };
        probe = probe.WithData(TempLow, 1.5).WithData(SpectroTropics, 2);
        var antenna = Part("antenna") with { Transmission = TransmissionStatus.NoLink, TransmittedMb = 5.75 };
        var canister = Part("canister") with
        {
            Instruments = EquipmentState.NoInstruments.Add("goo", new InstrumentState(true, CollectionStatus.Depleted, 300)),
            DriveResets = 2
        };
        canister = canister.WithData(GooMun, 300);
        var capsule = Part("capsule") with
        {
            Instruments = EquipmentState.NoInstruments.Add("baro", new InstrumentState(false, CollectionStatus.DriveFull))
        };
        capsule = capsule.WithData(TempMunLow, 0.1).WithData(BaroLanded, 2).WithData(GooSun, 512);

        state = state.With(KeyA, probe).With(KeyB, antenna).With(KeyC, canister).With(KeyD, capsule);
        var locations = ImmutableSortedDictionary.CreateRange(new[]
        {
            KeyValuePair.Create(KeyA, new PartLocation("vessel-1", 10)),
            KeyValuePair.Create(KeyB, new PartLocation("vessel-1", 11)),
            KeyValuePair.Create(KeyC, new PartLocation("vessel-2", 10)),
            KeyValuePair.Create(KeyD, new PartLocation("vessel-2", 11))
        });
        return new CampaignSave(Generation, state, locations);
    }

    private static byte[] Mutate(Action<JsonNode> change)
    {
        var node = JsonNode.Parse(SaveCodec.Encode(RichSave()))!;
        change(node);
        return Encoding.UTF8.GetBytes(node.ToJsonString());
    }

    private static JsonNode Equipment(JsonNode root, int index) => root["Equipment"]![index]!;
    private static JsonNode Instrument(JsonNode root, int part, int index) => Equipment(root, part)["Instruments"]![index]!;

    private static void Refused(byte[] bytes, params string[] fragments)
    {
        var e = Assert.Throws<SaveException>(() => SaveCodec.Decode(bytes, Content));
        foreach (string fragment in fragments) Assert.Contains(fragment, e.Message);
    }

    /// <summary>Read, fitted to the installed content, and the change said.</summary>
    private static CampaignState Repaired(byte[] bytes, string fragment)
    {
        var save = SaveCodec.Decode(bytes, Content);
        Assert.Contains(save.Repairs, r => r.Contains(fragment));
        return save.State;
    }

    // ---- Round trip ----------------------------------------------------------------------------------------

    [Fact]
    public void RoundTripReproducesState()
    {
        var save = RichSave();
        byte[] bytes = SaveCodec.Encode(save);
        var decoded = SaveCodec.Decode(bytes, Content);

        Assert.Equal(bytes, SaveCodec.Encode(decoded));
        Assert.Equal(Generation, decoded.GenerationId);
        Assert.Equal(save.Locations, decoded.Locations);
        Assert.Equal(save.State.CampaignId, decoded.State.CampaignId);
        Assert.Equal(CampaignMode.Campaign, decoded.State.Mode);
        Assert.Equal(12345.678, decoded.State.UniverseSeconds);
        Assert.Equal(LinkOverride.Blocked, decoded.State.LinkOverride);
        Assert.Equal(save.State.CreditedScience, decoded.State.CreditedScience);
        Assert.Equal(1.0 / 3, decoded.State.Credited(TempMunLow));
        Assert.Equal(10, decoded.State.ScienceSpent);
        Assert.Equal(save.State.UnlockedNodes, decoded.State.UnlockedNodes);
        Assert.Equal(save.State.Equipment.Keys, decoded.State.Equipment.Keys);
        foreach (var (key, expected) in save.State.Equipment) AssertSameEquipment(expected, decoded.State.Equipment[key]);
    }

    [Fact]
    public void PlantedFlagsRoundTrip()
    {
        var save = RichSave();
        var flag = new PlantedFlag("  First on the Mun  ", "Mun", -1.25, 33.5, 200_012.75, 270, 4567.5, "KSP/default", "Ada Starling");
        var planted = CampaignRules.PlantFlag(save.State, flag);
        Assert.True(planted.Ok);
        var decoded = SaveCodec.Decode(SaveCodec.Encode(save with { State = planted.State }), Content);
        Assert.Equal(flag with { Name = "First on the Mun" }, Assert.Single(decoded.State.Flags));
        Assert.False(CampaignRules.PlantFlag(save.State, flag with { Latitude = 91 }).Ok);
        Assert.Null(JsonNode.Parse(SaveCodec.Encode(save))!["Flags"]);
    }

    [Fact]
    public void SubjectKeysUseTheTextForm()
    {
        var root = JsonNode.Parse(SaveCodec.Encode(RichSave()))!;
        Assert.NotNull(root["CreditedScience"]!["temp@Kerbin@InSpaceLow@"]);
        Assert.NotNull(Equipment(root, 0)["Drive"]!["spectro@Kerbin@Space@Tropics"]);
        Assert.Equal(SaveCodec.SchemaVersion, root["SchemaVersion"]!.GetValue<int>());
    }

    [Fact]
    public void SandboxRoundTrips()
    {
        var state = NewState(CampaignMode.Sandbox);
        var decoded = SaveCodec.Decode(SaveCodec.Encode(new(Generation, state, Locations(state))), Content);
        Assert.Equal(CampaignMode.Sandbox, decoded.State.Mode);
        Assert.Empty(decoded.State.Equipment);
    }

    [Fact]
    public void SimulatedStateRoundTrips()
    {
        var state = NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("probe", "rad")).With(KeyC, Part("antenna"));
        (state, _) = Advance(state, InOrbit(linkDistance: 7e5), 37, 13, new Metered(0.9));
        var decoded = SaveCodec.Decode(SaveCodec.Encode(new(Generation, state, Locations(state))), Content);
        foreach (var (key, expected) in state.Equipment) AssertSameEquipment(expected, decoded.State.Equipment[key]);
        Assert.Equal(state.CreditedScience, decoded.State.CreditedScience);
    }

    [Fact]
    public void EncodingIsDeterministic()
    {
        var save = RichSave();
        Assert.Equal(SaveCodec.Encode(save), SaveCodec.Encode(save));
        var reordered = save with
        {
            State = save.State with
            {
                Equipment = ImmutableSortedDictionary.CreateRange(save.State.Equipment.Reverse()),
                CreditedScience = ImmutableSortedDictionary.CreateRange(save.State.CreditedScience.Reverse())
            }
        };
        Assert.Equal(SaveCodec.Encode(save), SaveCodec.Encode(reordered));
    }

    [Fact]
    public void DecodedCopyIsIndependentOfOriginal()
    {
        var save = RichSave();
        byte[] bytes = SaveCodec.Encode(save);
        byte[] snapshot = [.. bytes];
        var decoded = SaveCodec.Decode(bytes, Content);
        Array.Fill(bytes, (byte)' ');
        Assert.Equal(snapshot, SaveCodec.Encode(decoded));
    }

    [Fact]
    public void ZeroDriveEntriesAreDropped()
    {
        var decoded = SaveCodec.Decode(Mutate(n => Equipment(n, 3)["Drive"]![TempMunLow.ToString()] = 0), Content);
        Assert.False(decoded.State.Equipment[KeyD].Drive.ContainsKey(TempMunLow));
    }

    [Fact]
    public void CreditWithinToleranceIsClampedToCap()
    {
        var decoded = SaveCodec.Decode(Mutate(n => n["CreditedScience"]![TempLow.ToString()] = 10 + 1e-7), Content);
        Assert.Equal(10, decoded.State.Credited(TempLow));
    }

    [Fact]
    public void SameLocalIdOnAnotherVesselIsFine() =>
        Assert.Equal(4, SaveCodec.Decode(SaveCodec.Encode(RichSave()), Content).Locations.Count);

    [Fact]
    public void FewerSetupsThanSlotsAreAccepted()
    {
        var decoded = SaveCodec.Decode(Mutate(n =>
        {
            Equipment(n, 0)["Setups"] = new JsonArray("rad");
            Equipment(n, 0)["Instruments"]!.AsArray().RemoveAt(1);
        }), Content);
        Assert.Equal(["rad"], decoded.State.Equipment[KeyA].Setups.ToArray());
    }

    // ---- Structure -----------------------------------------------------------------------------------------

    [Fact]
    public void WrongSchemaVersionNamesTheNumber() => Refused(Mutate(n => n["SchemaVersion"] = 1), "schema 1", "reads schema 2");

    [Fact]
    public void SchemaVersionOfWrongTypeRefused() => Refused(Mutate(n => n["SchemaVersion"] = "2"), "no schema version");

    [Fact]
    public void MissingSchemaVersionRefused() => Refused(Mutate(n => n.AsObject().Remove("SchemaVersion")), "no schema version");

    [Fact]
    public void MissingMemberRefused() => Refused(Mutate(n => n.AsObject().Remove("LinkOverride")), "corrupt", "LinkOverride");

    [Fact]
    public void MissingNestedMemberRefused() => Refused(Mutate(n => Equipment(n, 0).AsObject().Remove("DriveResets")), "corrupt", "DriveResets");

    [Fact]
    public void MissingInstrumentMemberRefused() => Refused(Mutate(n => Instrument(n, 0, 0).AsObject().Remove("SampleUsedMb")), "corrupt", "SampleUsedMb");

    [Fact]
    public void UnknownMemberRefused() => Refused(Mutate(n => n["Cheats"] = true), "corrupt", "Cheats");

    [Fact]
    public void UnknownNestedMemberRefused() => Refused(Mutate(n => Equipment(n, 1)["Colour"] = "red"), "corrupt", "Colour");

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"SchemaVersion\":2,")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    public void GarbageRefused(string text) => Refused(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void BinaryGarbageRefused() => Refused([0xFF, 0x00, 0x13, 0x37, 0xC0]);

    [Fact]
    public void EmptyRefused() => Refused([]);

    [Fact]
    public void OversizeRefused() => Refused(new byte[SaveCodec.MaximumBytes + 1], "size limit");

    [Fact]
    public void NaNRefused()
    {
        string json = Encoding.UTF8.GetString(SaveCodec.Encode(RichSave()));
        Refused(Encoding.UTF8.GetBytes(json.Replace("\"UniverseSeconds\":12345.678", "\"UniverseSeconds\":NaN")), "corrupt");
        Refused(Encoding.UTF8.GetBytes(json.Replace("\"UniverseSeconds\":12345.678", "\"UniverseSeconds\":\"NaN\"")), "corrupt");
    }

    // ---- One test per validation rule ----------------------------------------------------------------------

    [Fact]
    public void EmptyCampaignIdRefused() => Refused(Mutate(n => n["CampaignId"] = Guid.Empty.ToString()), "missing identity");

    [Fact]
    public void EmptyGenerationRefused() => Refused(Mutate(n => n["GenerationId"] = Guid.Empty.ToString()), "missing identity");

    [Theory]
    [InlineData("Hardcore")]
    [InlineData("campaign")]
    [InlineData("1")]
    public void UnknownModeRefused(string mode) => Refused(Mutate(n => n["Mode"] = mode), $"unknown mode '{mode}'");

    [Theory]
    [InlineData("Sometimes")]
    [InlineData("None,Linked")]
    public void UnknownLinkOverrideRefused(string text) => Refused(Mutate(n => n["LinkOverride"] = text), "unknown link override");

    [Fact]
    public void NegativeTimeRefused() => Refused(Mutate(n => n["UniverseSeconds"] = -1), "invalid time or spending");

    [Fact]
    public void NegativeSpendingRefused() => Refused(Mutate(n => n["ScienceSpent"] = -0.5), "invalid time or spending");

    [Theory]
    [InlineData("CreditedScience")]
    [InlineData("UnlockedNodes")]
    [InlineData("Equipment")]
    public void NullSectionRefused(string section) => Refused(Mutate(n => n[section] = null), "missing section");

    [Theory]
    [InlineData("no-separators")]
    [InlineData("temp@Kerbin@Orbiting@")]
    [InlineData("temp@Kerbin@InSpaceLow@Biomes@x")]
    public void MalformedCreditKeyRefused(string key) => Refused(Mutate(n => n["CreditedScience"]![key] = 1), "Invalid subject");

    [Theory]
    [InlineData("ghost@Kerbin@InSpaceLow@")]
    [InlineData("temp@Kerbin@FlyingHigh@")]
    [InlineData("temp@Kerbin@SrfLanded@")]
    [InlineData("temp@Kerbin@InSpaceLow@Tropics")]
    public void CreditForUnknownSubjectDropped(string key) =>
        Assert.Equal(RichSave().State.CreditedScience, Repaired(Mutate(n => n["CreditedScience"]![key] = 1), $"credit for '{key}' dropped").CreditedScience);

    [Fact]
    public void NegativeCreditRefused() =>
        Refused(Mutate(n => n["CreditedScience"]![TempMunLow.ToString()] = -1), "is not a valid amount");

    [Fact]
    public void CreditAboveCapCut() =>
        Assert.Equal(Content.SubjectValue(TempMunLow), Repaired(Mutate(n => n["CreditedScience"]![TempMunLow.ToString()] = 30.5), "cut to its cap").CreditedScience[TempMunLow]);

    [Fact]
    public void UnknownNodeDropped() =>
        Assert.DoesNotContain("ghost", SaveCodec.Decode(Mutate(n => n["UnlockedNodes"]!.AsArray().Add("ghost")), Content).State.UnlockedNodes);

    [Fact]
    public void DuplicateNodeRefused() => Refused(Mutate(n => n["UnlockedNodes"]!.AsArray().Add("start")), "listed twice");

    [Fact]
    public void MissingInitialNodeOwnedAgain() =>
        Assert.Contains("start", SaveCodec.Decode(Mutate(n => n["UnlockedNodes"] = new JsonArray("science")), Content).State.UnlockedNodes);

    [Fact]
    public void NodeWithoutAllPrerequisitesDropped() =>
        Assert.Equal(["science", "start"], SaveCodec.Decode(Mutate(n => n["UnlockedNodes"] = new JsonArray("start", "science", "advanced")), Content).State.UnlockedNodes);

    [Fact]
    public void AnyPrerequisiteNodeWithOneBranchAccepted()
    {
        var decoded = SaveCodec.Decode(Mutate(n => n["UnlockedNodes"] = new JsonArray("either", "science", "start")), Content);
        Assert.Contains("either", decoded.State.UnlockedNodes);
    }

    [Fact]
    public void AnyPrerequisiteNodeWithNoBranchDropped() =>
        Assert.Equal(["start"], SaveCodec.Decode(Mutate(n =>
        {
            n["UnlockedNodes"] = new JsonArray("either", "start");
            Equipment(n, 0)["Setups"] = new JsonArray("rad");
            Equipment(n, 0)["Instruments"]!.AsArray().RemoveAt(1);
        }), Content).State.UnlockedNodes);

    [Fact]
    public void SpendingAboveEarnedCut()
    {
        var state = Repaired(Mutate(n => n["ScienceSpent"] = 1000), "science spent cut");
        Assert.Equal(state.CreditedScience.Values.Sum() + state.ScienceBonus, state.ScienceSpent, 9);
    }

    [Fact]
    public void NullEquipmentEntryRefused() => Refused(Mutate(n => n["Equipment"]!.AsArray().Add(null)), "without identity");

    [Fact]
    public void EmptyPartGuidRefused() => Refused(Mutate(n => Equipment(n, 0)["Part"] = Guid.Empty.ToString()), "without identity");

    [Fact]
    public void BlankVesselIdRefused() => Refused(Mutate(n => Equipment(n, 0)["VesselId"] = " "), "without identity");

    [Theory]
    [InlineData("tank")]
    [InlineData("mystery")]
    public void PartWithoutEquipmentDropped(string partId)
    {
        var save = SaveCodec.Decode(Mutate(n => Equipment(n, 1)["PartId"] = partId), Content);
        Assert.Contains(save.Repairs, r => r.Contains($"science of a '{partId}' dropped"));
        Assert.Equal([KeyA, KeyC, KeyD], save.State.Equipment.Keys);
        Assert.Equal([KeyA, KeyC, KeyD], save.Locations.Keys);
    }

    [Theory]
    [InlineData("Shouting")]
    [InlineData("sending")]
    [InlineData("3")]
    public void UnknownTransmissionRefused(string text) => Refused(Mutate(n => Equipment(n, 1)["Transmission"] = text), "unknown transmitter status");

    [Theory]
    [InlineData("CollectedMb", -1)]
    [InlineData("TransmittedMb", -0.001)]
    [InlineData("EnergyConsumedJoules", -1)]
    [InlineData("DriveResets", -1)]
    public void NegativeTotalsRefused(string member, double value) =>
        Refused(Mutate(n => Equipment(n, 0)[member] = member == "DriveResets" ? (int)value : value), "invalid equipment totals");

    [Theory]
    [InlineData("Drive")]
    [InlineData("Instruments")]
    [InlineData("Setups")]
    public void NullEquipmentSectionRefused(string section) => Refused(Mutate(n => Equipment(n, 0)[section] = null), "equipment with a missing section");

    [Fact]
    public void TransmitterOnPartWithoutOneSwitchedOff() =>
        Assert.False(Repaired(Mutate(n => Equipment(n, 3)["TransmitterEnabled"] = true), "switched off what it no longer has").Equipment[KeyD].TransmitterEnabled);

    [Fact]
    public void TooManySetupsTrimmed() =>
        Assert.Equal(["rad", "spectro"], Repaired(Mutate(n => Equipment(n, 0)["Setups"] = new JsonArray("rad", "spectro", "")), "dropped a slot").Equipment[KeyA].Setups.ToArray());

    [Fact]
    public void SetupsOnPartWithoutSlotsTrimmed() =>
        Assert.Empty(Repaired(Mutate(n => Equipment(n, 3)["Setups"] = new JsonArray("")), "dropped a slot").Equipment[KeyD].Setups);

    [Theory]
    [InlineData("temp")]
    [InlineData("goo")]
    public void SetupChoiceNotOfferedEmptied(string second)
    {
        var probe = Repaired(Mutate(n => Equipment(n, 0)["Setups"] = new JsonArray("rad", second)), $"emptied its slot choice '{second}'").Equipment[KeyA];
        Assert.Equal(["rad", ""], probe.Setups.ToArray());
        Assert.Equal(["rad"], probe.Instruments.Keys);
    }

    [Fact]
    public void SetupChoiceTwiceRefused() =>
        Refused(Mutate(n => Equipment(n, 0)["Setups"] = new JsonArray("rad", "rad")), "slot choice 'rad' is not valid for 'probe'");

    [Fact]
    public void NullSetupChoiceRefused() =>
        Refused(Mutate(n => Equipment(n, 0)["Setups"] = new JsonArray("rad", null)), "is not valid for 'probe'");

    [Fact]
    public void InstrumentNotCarriedDropped()
    {
        var probe = Repaired(Mutate(n => Instrument(n, 0, 1)["Experiment"] = "temp"), "'probe' dropped its 'temp' instrument").Equipment[KeyA];
        Assert.Equal(new InstrumentState(), probe.Instruments["spectro"]);
        Assert.Equal(["rad", "spectro"], probe.Instruments.Keys);
    }

    [Fact]
    public void InstrumentForEmptySlotDropped() =>
        Assert.Equal(["rad"], Repaired(Mutate(n => Equipment(n, 0)["Setups"] = new JsonArray("rad", "")), "'probe' dropped its 'spectro' instrument").Equipment[KeyA].Instruments.Keys);

    [Fact]
    public void DuplicateInstrumentRefused() =>
        Refused(Mutate(n => Instrument(n, 0, 1)["Experiment"] = "rad"), "'probe' lists an instrument twice");

    [Fact]
    public void NullInstrumentRefused() =>
        Refused(Mutate(n => Equipment(n, 1)["Instruments"]!.AsArray().Add(null)), "without its experiment");

    [Theory]
    [InlineData("Flying")]
    [InlineData("running")]
    [InlineData("99")]
    public void UnknownInstrumentStatusRefused(string text) =>
        Refused(Mutate(n => Instrument(n, 0, 0)["Status"] = text), "unknown instrument status");

    [Fact]
    public void NegativeSampleUseRefused() =>
        Refused(Mutate(n => Instrument(n, 2, 0)["SampleUsedMb"] = -1), "negative amount of sample material");

    [Fact]
    public void SampleUseAboveWhatItHasCut()
    {
        var goo = Content.Experiment("goo");
        Assert.Equal(goo.SampleRuns * goo.DataMb, Repaired(Mutate(n => Instrument(n, 2, 0)["SampleUsedMb"] = 1024.1), "sample use cut").Equipment[KeyC].Instruments["goo"].SampleUsedMb);
    }

    [Fact]
    public void SampleUseOnFileExperimentCut() =>
        Assert.Equal(0, Repaired(Mutate(n => Instrument(n, 0, 0)["SampleUsedMb"] = 0.5), "sample use cut").Equipment[KeyA].Instruments["rad"].SampleUsedMb);

    [Fact]
    public void MissingInstrumentAdded() =>
        Assert.Equal(new InstrumentState(), Repaired(Mutate(n => Equipment(n, 0)["Instruments"]!.AsArray().RemoveAt(1)), "'probe' gained its 'spectro' instrument").Equipment[KeyA].Instruments["spectro"]);

    [Fact]
    public void MissingBuiltInInstrumentAdded() =>
        Assert.Equal(new InstrumentState(), Repaired(Mutate(n => Equipment(n, 3)["Instruments"]!.AsArray().RemoveAt(0)), "'capsule' gained its 'baro' instrument").Equipment[KeyD].Instruments["baro"]);

    [Fact]
    public void MalformedDriveKeyRefused() => Refused(Mutate(n => Equipment(n, 3)["Drive"]!["temp@Kerbin"] = 1), "Invalid subject");

    [Fact]
    public void DriveSubjectNotInContentDropped() =>
        Assert.Equal(RichSave().State.Equipment[KeyD].Drive, Repaired(Mutate(n => Equipment(n, 3)["Drive"]!["temp@Kerbin@FlyingHigh@"] = 1), "stored data 'temp@Kerbin@FlyingHigh@' dropped").Equipment[KeyD].Drive);

    [Fact]
    public void NegativeStoredDataRefused() =>
        Refused(Mutate(n => Equipment(n, 3)["Drive"]![TempMunLow.ToString()] = -1), "invalid stored data");

    [Fact]
    public void FilesAboveCapacityKept() =>
        Assert.Equal(3.5, SaveCodec.Decode(Mutate(n => Equipment(n, 0)["Drive"]![TempLow.ToString()] = 3.5), Content).State.Equipment[KeyA].Drive[TempLow]);

    [Fact]
    public void SamplesAboveCapacityKept() =>
        Assert.Equal(800, SaveCodec.Decode(Mutate(n => Equipment(n, 2)["Drive"]![GooKerbin.ToString()] = 800), Content).State.Equipment[KeyC].Drive[GooKerbin]);

    [Fact]
    public void SamplesInFileSpaceKept() =>
        Assert.Equal(1, SaveCodec.Decode(Mutate(n => Equipment(n, 0)["Drive"]![GooKerbin.ToString()] = 1), Content).State.Equipment[KeyA].Drive[GooKerbin]);

    [Fact]
    public void DataOnPartWithoutDriveDropped() =>
        Assert.Empty(Repaired(Mutate(n => Equipment(n, 1)["Drive"]![TempLow.ToString()] = 1), "has no drive").Equipment[KeyB].Drive);

    [Fact]
    public void DuplicatePartIdentityRefused() =>
        Refused(Mutate(n => Equipment(n, 1)["Part"] = Equipment(n, 0)["Part"]!.GetValue<string>()), "identity is used twice");

    [Fact]
    public void DuplicateNativeLocationRefused() =>
        Refused(Mutate(n => Equipment(n, 1)["LocalInstanceId"] = 10), "same native part");

    // ---- Encode guards -------------------------------------------------------------------------------------

    [Fact]
    public void EncodeRefusesEquipmentWithoutLocation()
    {
        var save = RichSave();
        var e = Assert.Throws<SaveException>(() => SaveCodec.Encode(save with { Locations = save.Locations.Remove(KeyB) }));
        Assert.Contains("not owned by a saved native part", e.Message);
    }

    [Fact]
    public void EncodeRefusesLocationForUnknownPart()
    {
        var save = RichSave();
        var e = Assert.Throws<SaveException>(() => SaveCodec.Encode(save with { Locations = save.Locations.Add(PartKey.New(), new("vessel-9", 1)) }));
        Assert.Contains("no science equipment", e.Message);
    }

    [Fact]
    public void EncodeRefusesEmptyGeneration()
    {
        var e = Assert.Throws<SaveException>(() => SaveCodec.Encode(RichSave() with { GenerationId = Guid.Empty }));
        Assert.Contains("generation", e.Message);
    }
}
