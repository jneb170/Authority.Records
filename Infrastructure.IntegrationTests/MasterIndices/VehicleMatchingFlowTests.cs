using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Vehicle matching and search (roadmap 1.9, PR 2b) through the real pipeline: search before create, the two
/// duplicate settings on create and on a VIN change (D10), cross-references, the plate pattern and VIN searches, and
/// what another agency, a removed plate and a deleted vehicle never show.
/// </summary>
public sealed class VehicleMatchingFlowTests : MasterIndexHarness
{
    private const string Vin = "1HGCM82633A004352";
    private const string OtherVin = "1M8GDM9AXKP042788";

    private static VehicleDetailsInput Accord(string? vin = Vin, string make = "HOND", int year = 2003) => new()
    {
        VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known,
        Vin = vin,
        ModelYear = year,
        MakeCode = make,
        Model = "Accord",
        PrimaryColorCode = "SIL",
        VehicleTypeCode = VehicleTypes.Automobile
    };

    private static VehiclePlateInput Plate(string number = "ABC1234", string? state = "TX", bool current = true) =>
        new(number, state, state is null, 2027, false, null, null, current ? null : DateTime.UtcNow.Date.AddDays(-30), null, null);

    private async Task SetAsync(Guid agencyId, string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId, key, value));
        await db.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<string>> OverrideAuditActionsAsync()
    {
        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels
            .Where(a => a.EventType == VehicleDuplicateOverrideAudit.EventType)
            .Select(a => a.Payload)
            .ToListAsync();
        return rows.Select(p => JsonDocument.Parse(p!).RootElement.GetProperty("Action").GetString()!).ToList();
    }

    [Fact]
    public async Task ASecondVehicleWithAnIndexedVin_IsRefused_AndTheExistingOneOffered()
    {
        ActAs(UserA, AgencyA);
        var existing = await Send(new CreateVehicleCommand(Accord()));

        ActAs(UserB, AgencyB);
        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(() => Send(new CreateVehicleCommand(Accord())));
        Assert.True(refused.Blocked);
        Assert.Equal(existing.Id, Assert.Single(refused.Matches).VehicleId);
        Assert.DoesNotContain(Vin, refused.Message);

        // Under Block no review or reason gets past it.
        await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(() => Send(new CreateVehicleCommand(
            Accord(), ReviewedMatchVehicleIds: [existing.Id], NotDuplicateReason: "A different car")));
    }

    [Fact]
    public async Task AnIndexedVin_WithADifferentMake_NeedsAReviewAndAReason_EvenUnderBlock()
    {
        ActAs(UserA, AgencyA);
        var existing = await Send(new CreateVehicleCommand(Accord()));

        var unreviewed = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(new CreateVehicleCommand(Accord(make: "TOYT"))));
        Assert.False(unreviewed.Blocked);
        Assert.True(unreviewed.ReasonRequired);
        Assert.True(Assert.Single(unreviewed.Matches).HasConflicts);

        var noReason = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(new CreateVehicleCommand(Accord(make: "TOYT"), ReviewedMatchVehicleIds: [existing.Id])));
        Assert.True(noReason.ReasonMissing);

        var created = await Send(new CreateVehicleCommand(Accord(make: "TOYT"),
            ReviewedMatchVehicleIds: [existing.Id], NotDuplicateReason: "Cloned VIN on a stolen car"));
        Assert.Equal(existing.Id, Assert.Single(created.CrossReferences).VehicleId);
        Assert.Equal([VehicleDuplicateOverrideAudit.Actions.Created], await OverrideAuditActionsAsync());
    }

    [Fact]
    public async Task UnderRequireReason_AnIndexedVin_IsAllowedWithAReason()
    {
        await SetAsync(AgencyB, ConfigurationKeys.VehicleDuplicateVinMatch, VehicleDuplicateVinMatchModes.RequireReason);
        ActAs(UserA, AgencyA);
        var existing = await Send(new CreateVehicleCommand(Accord()));

        ActAs(UserB, AgencyB);
        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(() => Send(new CreateVehicleCommand(Accord())));
        Assert.False(refused.Blocked);
        Assert.True(refused.VinIndexed);

        await Send(new CreateVehicleCommand(Accord(), ReviewedMatchVehicleIds: [existing.Id], NotDuplicateReason: "Title shows a rebuilt vehicle"));
        await using var db = CreateDb();
        var payload = await db.AuditLogReadModels.Where(a => a.EventType == VehicleDuplicateOverrideAudit.EventType).Select(a => a.Payload).SingleAsync();
        Assert.Contains("\"VIN\"", payload);
        Assert.Contains("rebuilt", payload);
        Assert.DoesNotContain(Vin, payload);
    }

    [Fact]
    public async Task ACurrentPlateMatch_StopsTheCreateUntilReviewed_UnderConfirm_AndNotUnderAdvise()
    {
        ActAs(UserA, AgencyA);
        var existing = await Send(new CreateVehicleCommand(Accord(null), Plate()));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD", year: 2019) with { Model = "F150" }, Plate())));
        Assert.False(refused.ReasonRequired);
        var match = Assert.Single(refused.Matches);
        Assert.Equal(MatchStrength.Strong, match.Strength);
        Assert.Contains(match.Evidence, e => e.Code == VehicleMatchEvidence.SamePlateCurrent.Code);

        await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD", year: 2019), Plate(),
            ReviewedMatchVehicleIds: [existing.Id]));

        await SetAsync(AgencyB, ConfigurationKeys.VehicleDuplicateMatch, VehicleDuplicateMatchModes.Advise);
        ActAs(UserB, AgencyB);
        var advised = await Send(new CreateVehicleCommand(Accord(null, make: "CHEV", year: 2012), Plate()));
        Assert.Equal(2, advised.CrossReferences.Count);
        Assert.Equal(2, (await OverrideAuditActionsAsync()).Count);
    }

    [Fact]
    public async Task UnderRequireReason_AStrongMatch_NeedsAReason_WhichMayNotRepeatTheVin()
    {
        await SetAsync(AgencyA, ConfigurationKeys.VehicleDuplicateMatch, VehicleDuplicateMatchModes.RequireReason);
        ActAs(UserA, AgencyA);
        var existing = await Send(new CreateVehicleCommand(Accord(null), Plate()));

        var noReason = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(() => Send(new CreateVehicleCommand(
            Accord(OtherVin, make: "FORD"), Plate(), ReviewedMatchVehicleIds: [existing.Id])));
        Assert.True(noReason.ReasonMissing);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new CreateVehicleCommand(
            Accord(OtherVin, make: "FORD"), Plate(), ReviewedMatchVehicleIds: [existing.Id], NotDuplicateReason: $"VIN {OtherVin} differs")));
        await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD"), Plate(),
            ReviewedMatchVehicleIds: [existing.Id], NotDuplicateReason: "Plate transferred to the new truck"));
    }

    [Fact]
    public async Task ASaveThatSetsAnIndexedVin_IsRefused_AndOtherSavesAreNotMatched()
    {
        ActAs(UserA, AgencyA);
        var first = await Send(new CreateVehicleCommand(Accord(), Plate()));
        var second = await Send(new CreateVehicleCommand(Accord(null, make: "FORD"), Plate("XYZ987")));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(second.Id, Accord(make: "HOND")))));
        Assert.True(refused.Blocked);
        Assert.Equal(first.Id, Assert.Single(refused.Matches).VehicleId);

        // A save that leaves the VIN alone is never stopped by a match, but still lists what it matches.
        await Send(new RecordVehiclePlateCommand(second.Id, Plate("ABC1234") with { StateUnknown = false }));
        var saved = await Send(Versioned(new UpdateVehicleDetailsCommand(second.Id, Accord(null, make: "FORD") with { Model = "F150" })));
        Assert.Contains(saved.CrossReferences, c => c.VehicleId == first.Id);
    }

    [Fact]
    public async Task FindMatches_ShowsOnlyWhatTheCallerMaySee()
    {
        ActAs(UserA, AgencyA);
        var shared = await Send(new CreateVehicleCommand(Accord(), Plate()));
        var deleted = await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD"), Plate("XYZ987")));
        await Send(new SoftDeleteVehicleCommand(deleted.Id));
        var removed = await Send(new CreateVehicleCommand(Accord(null, make: "CHEV"), Plate("RMV555")));
        var removedPlate = Assert.Single((await Send(new GetVehicleByIdQuery(removed.Id)))!.Plates);
        await Send(new RemoveVehiclePlateCommand(removed.Id, removedPlate.Id)); // A's only now (D1)

        ActAs(UserB, AgencyB);
        Assert.Equal(shared.Id, Assert.Single(await Send(new FindVehicleMatchesQuery(Vin: Vin))).VehicleId);
        Assert.Equal(shared.Id, Assert.Single(await Send(new FindVehicleMatchesQuery(PlateNumber: "abc-1234", PlateStateCode: "TX"))).VehicleId);
        Assert.Empty(await Send(new FindVehicleMatchesQuery(Vin: OtherVin)));
        Assert.Empty(await Send(new FindVehicleMatchesQuery(PlateNumber: "XYZ987")));
        Assert.Empty(await Send(new FindVehicleMatchesQuery(PlateNumber: "RMV555")));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new FindVehicleMatchesQuery(PlateNumber: "AB")));

        Assert.Null(await Send(new GetVehicleCrossReferencesQuery(deleted.Id)));
        Assert.Null(await Send(new GetVehicleCrossReferencesQuery(removed.Id)));
    }

    [Fact]
    public async Task CrossReferences_AndAPlateRecord_ListTheOtherVehiclesWithThatPlate()
    {
        ActAs(UserA, AgencyA);
        var first = await Send(new CreateVehicleCommand(Accord(), Plate()));
        var second = await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD", year: 2019)));

        var recorded = await Send(new RecordVehiclePlateCommand(second.Id, Plate()));
        var reference = Assert.Single(recorded.CrossReferences);
        Assert.Equal(first.Id, reference.VehicleId);
        Assert.True(reference.HasConflicts); // a different make and year: the plate moved, or one entry is wrong
        Assert.Equal(MatchStrength.Supporting, reference.Strength); // scored against the whole vehicle, its VIN included

        // Two different conforming VINs are two vehicles, so as cross-references they are listed with the conflict, at
        // supporting strength, never as possible duplicates.
        var back = Assert.Single((await Send(new GetVehicleCrossReferencesQuery(first.Id)))!);
        Assert.Equal(second.Id, back.VehicleId);
        Assert.Equal(MatchStrength.Supporting, back.Strength);
        Assert.True(back.HasConflicts);
    }

    [Fact]
    public async Task APlateCurrentOnAVehicleWithAnotherVin_IsListed_ButNeverStopsTheCreate()
    {
        ActAs(UserA, AgencyA);
        var first = await Send(new CreateVehicleCommand(Accord(), Plate()));

        // The plate moved to a new car (D4): the create goes through under Confirm and says where else the plate is.
        ActAs(UserB, AgencyB);
        var created = await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD", year: 2019), Plate()));
        var reference = Assert.Single(created.CrossReferences);
        Assert.Equal(first.Id, reference.VehicleId);
        Assert.Equal(MatchStrength.Supporting, reference.Strength);
        Assert.True(reference.HasConflicts);
        Assert.Contains(reference.Evidence, e => e.Code == VehicleMatchEvidence.SamePlateCurrent.Code);

        Assert.Equal(created.Id, Assert.Single((await Send(new GetVehicleCrossReferencesQuery(first.Id)))!).VehicleId);
        Assert.Contains(await Send(new FindVehicleMatchesQuery(Vin: OtherVin, PlateNumber: "ABC1234", PlateStateCode: "TX")),
            c => c.VehicleId == first.Id);
        Assert.Empty(await OverrideAuditActionsAsync());
    }

    [Fact]
    public async Task APlateOnAVehicleOfAnotherMakeOrYear_IsStillListed_EvenWhenItsEvidenceIsWeak()
    {
        ActAs(UserA, AgencyA);
        var past = await Send(new CreateVehicleCommand(Accord(null, make: "FORD", year: 2019), Plate(current: false)));
        var unknownState = await Send(new CreateVehicleCommand(Accord(null, make: "FORD", year: 2019), Plate("XYZ9876", state: null),
            ReviewedMatchVehicleIds: [past.Id]));

        // A Honda 2003 with no VIN takes both plates: the Fords are other cars, but the plates were theirs.
        var honda = await Send(new CreateVehicleCommand(Accord(null)));
        var onPast = await Send(new RecordVehiclePlateCommand(honda.Id, Plate()));
        var reference = Assert.Single(onPast.CrossReferences);
        Assert.Equal(past.Id, reference.VehicleId);
        Assert.Equal(MatchStrength.Supporting, reference.Strength);
        Assert.True(reference.HasConflicts);
        Assert.Equal(unknownState.Id, Assert.Single((await Send(new RecordVehiclePlateCommand(honda.Id, Plate("XYZ9876")))).CrossReferences).VehicleId);
        Assert.Equal(2, (await Send(new GetVehicleCrossReferencesQuery(honda.Id)))!.Count);
    }

    [Fact]
    public async Task AMakeOrYearChange_MeetsTheVinRuleAgain_SoBlockCannotBeWalkedAround()
    {
        ActAs(UserA, AgencyA);
        var first = await Send(new CreateVehicleCommand(Accord()));
        var clone = await Send(new CreateVehicleCommand(Accord(make: "TOYT"),
            ReviewedMatchVehicleIds: [first.Id], NotDuplicateReason: "Cloned VIN on a stolen car"));

        // Saving the make that lifts the contradiction leaves two vehicles with one conforming VIN: refused.
        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(clone.Id, Accord(make: "HOND")))));
        Assert.True(refused.Blocked);
        Assert.Equal(first.Id, Assert.Single(refused.Matches).VehicleId);
        Assert.DoesNotContain("adding", refused.Message);

        // A correction that leaves the two told apart, of either vehicle, is not asked about again.
        await Send(Versioned(new UpdateVehicleDetailsCommand(clone.Id, Accord(make: "TOYT", year: 2004))));
        await Send(Versioned(new UpdateVehicleDetailsCommand(first.Id, Accord(year: 2004))));

        // A year that lifts the contradiction is refused as a make is.
        var older = await Send(new CreateVehicleCommand(Accord(year: 2010),
            ReviewedMatchVehicleIds: [first.Id, clone.Id], NotDuplicateReason: "Rebuilt title, another car"));
        var byYear = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(older.Id, Accord(year: 2005)))));
        Assert.True(byYear.Blocked);
        Assert.Equal(first.Id, Assert.Single(byYear.Matches).VehicleId);

        // A change to anything else is not matched.
        await Send(Versioned(new UpdateVehicleDetailsCommand(clone.Id, Accord(make: "TOYT", year: 2004) with { Model = "Camry" })));
        Assert.Equal([VehicleDuplicateOverrideAudit.Actions.Created, VehicleDuplicateOverrideAudit.Actions.Created],
            await OverrideAuditActionsAsync());
    }

    [Fact]
    public async Task RestoringAVehicle_WhoseVinAnotherHasSince_IsRefusedUnderBlock()
    {
        ActAs(UserA, AgencyA);
        var first = await Send(new CreateVehicleCommand(Accord()));
        await Send(new SoftDeleteVehicleCommand(first.Id));
        var second = await Send(new CreateVehicleCommand(Accord()));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(() => Send(new RestoreVehicleCommand(first.Id)));
        Assert.True(refused.Blocked);
        Assert.Equal(second.Id, Assert.Single(refused.Matches).VehicleId);

        // Once the other is gone, the restore goes through.
        await Send(new SoftDeleteVehicleCommand(second.Id));
        await Send(new RestoreVehicleCommand(first.Id));
        Assert.NotNull(await Send(new GetVehicleByIdQuery(first.Id)));
        Assert.Empty(await OverrideAuditActionsAsync());
    }

    [Fact]
    public async Task UnderRequireReason_ARestoreBesideAVehicleWithItsVin_NeedsAReviewAndAReason_AndIsAudited()
    {
        await SetAsync(AgencyA, ConfigurationKeys.VehicleDuplicateVinMatch, VehicleDuplicateVinMatchModes.RequireReason);
        ActAs(UserA, AgencyA);
        var first = await Send(new CreateVehicleCommand(Accord()));
        await Send(new SoftDeleteVehicleCommand(first.Id));
        var second = await Send(new CreateVehicleCommand(Accord()));

        var unreviewed = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(() => Send(new RestoreVehicleCommand(first.Id)));
        Assert.False(unreviewed.Blocked);
        Assert.True(unreviewed.ReasonRequired);
        Assert.Equal(second.Id, Assert.Single(unreviewed.Matches).VehicleId);
        await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(new RestoreVehicleCommand(first.Id, ReviewedMatchVehicleIds: [second.Id])));

        await Send(new RestoreVehicleCommand(first.Id, [second.Id], "Rebuilt title; both records are kept"));
        Assert.Equal([VehicleDuplicateOverrideAudit.Actions.Restored], await OverrideAuditActionsAsync());
    }

    [Fact]
    public async Task AReason_IsReadAsWords_SoAShortNumberInsideAWordOrADate_IsNotRefused()
    {
        ActAs(UserA, AgencyA);
        var rental = await Send(new CreateVehicleCommand(Accord(null) with { OwnerAppliedNumber = "RENT" }, Plate("AB01234")));
        var fleet = await Send(new CreateVehicleCommand(Accord(null, make: "FORD") with { OwnerAppliedNumber = "5202" }, Plate("AB01234"),
            ReviewedMatchVehicleIds: [rental.Id]));

        ActAs(UserB, AgencyB);
        var chevy = await Send(new CreateVehicleCommand(Accord(null, make: "CHEV"), Plate("AB01234"),
            ReviewedMatchVehicleIds: [rental.Id, fleet.Id], NotDuplicateReason: "A different car; its title is dated 4/5/2021"));

        // The plate's other reading is still refused.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CreateVehicleCommand(Accord(null, make: "DODG"), Plate("AB01234"),
            ReviewedMatchVehicleIds: [rental.Id, fleet.Id, chevy.Id], NotDuplicateReason: "Plate ABO 1234 moved from the rental")));
        Assert.Equal("vehicle.reason.number", refused.Code);

        // Figures written next to each other do not make up a VIN's serial either: the Honda's VIN ends 004352.
        ActAs(UserA, AgencyA);
        var honda = await Send(new CreateVehicleCommand(Accord()));
        await Send(new CreateVehicleCommand(Accord(make: "TOYT"), ReviewedMatchVehicleIds: [honda.Id],
            NotDuplicateReason: "Bought it in 2004, 352 miles on it"));
    }

    [Fact]
    public async Task AVinSavedPastAMatch_UnderRequireReason_IsAuditedAsAVinChange()
    {
        await SetAsync(AgencyA, ConfigurationKeys.VehicleDuplicateVinMatch, VehicleDuplicateVinMatchModes.RequireReason);
        ActAs(UserA, AgencyA);
        var first = await Send(new CreateVehicleCommand(Accord()));
        var second = await Send(new CreateVehicleCommand(Accord(null, make: "FORD"), Plate("XYZ987")));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(second.Id, Accord()))));
        Assert.False(refused.Blocked);
        Assert.True(refused.ReasonRequired);
        await Send(Versioned(new UpdateVehicleDetailsCommand(second.Id, Accord(),
            ReviewedMatchVehicleIds: [first.Id], NotDuplicateReason: "Rebuilt title; both records are kept")));

        Assert.Equal([VehicleDuplicateOverrideAudit.Actions.VinChanged], await OverrideAuditActionsAsync());
        await using var db = CreateDb();
        var payload = JsonDocument.Parse((await db.AuditLogReadModels
            .Where(a => a.EventType == VehicleDuplicateOverrideAudit.EventType).Select(a => a.Payload).SingleAsync())!).RootElement;
        Assert.Equal(1, payload.GetProperty("MatchCount").GetInt32());
        Assert.Equal(first.Id, payload.GetProperty("Matches")[0].GetProperty("VehicleId").GetGuid());
    }

    [Fact]
    public async Task AReason_RepeatingAnotherAgencysRemovedPlate_IsTakenOnASaveAndARestore_AsANumberTheVehicleNeverHad()
    {
        ActAs(UserA, AgencyA);
        var vehicle = (await Send(new CreateVehicleCommand(Accord(), Plate()))).Id;
        var wrong = (await Send(new RecordVehiclePlateCommand(vehicle, Plate("WRNG42")))).PlateId;
        await Send(new RemoveVehiclePlateCommand(vehicle, wrong));
        const string reason = "Plate WRNG42 was a typo on the first report";
        var black = Accord() with { PrimaryColorCode = "BLK" };

        // A recorded the plate and still sees it, removed: A's reason may not repeat it.
        Assert.Equal("vehicle.reason.number", (await Assert.ThrowsAsync<DomainException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, black, NotDuplicateReason: reason))))).Code);

        // B never sees it: refusing the reason would confirm it, so the save takes it.
        ActAs(UserB, AgencyB);
        await Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, black, NotDuplicateReason: reason)));

        // The same on a restore.
        ActAs(UserA, AgencyA);
        await Send(new SoftDeleteVehicleCommand(vehicle));
        Assert.Equal("vehicle.reason.number", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new RestoreVehicleCommand(vehicle, NotDuplicateReason: reason)))).Code);
        ActAs(UserB, AgencyB);
        await Send(new RestoreVehicleCommand(vehicle, NotDuplicateReason: reason));
        // A plate B sees is still refused.
        Assert.Equal("vehicle.reason.number", (await Assert.ThrowsAsync<DomainException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, Accord(), NotDuplicateReason: "Plate ABC1234 was a typo"))))).Code);
    }

    [Fact]
    public async Task AReason_MayNotRepeatAPlate_OrTheMatchedVehiclesVin()
    {
        ActAs(UserA, AgencyA);
        var existing = await Send(new CreateVehicleCommand(Accord(), Plate()));

        ActAs(UserB, AgencyB);
        foreach (var reason in new[]
                 {
                     "Plate ABC-1234 moved from the Honda",
                     $"The Honda is {Vin.ToLowerInvariant()}",
                     $"The Honda reads {Vin.Replace('0', 'O')} on its title", // the other reading of a VIN
                     "Last eight of the Honda: 3A004352",                     // its serial part
                     "Plate ＡＢＣ１２３４ moved from the Honda",              // in full-width characters
                 })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CreateVehicleCommand(
                Accord(null, make: "FORD"), Plate(), ReviewedMatchVehicleIds: [existing.Id], NotDuplicateReason: reason)));
            Assert.Equal("vehicle.reason.number", refused.Code);
            Assert.DoesNotContain("1234", refused.Message);
        }

        await Send(new CreateVehicleCommand(Accord(null, make: "FORD"), Plate(),
            ReviewedMatchVehicleIds: [existing.Id], NotDuplicateReason: "The plate moved from the Honda"));
        await using var db = CreateDb();
        var audit = string.Join("\n", await db.AuditLogReadModels.Select(a => a.Payload + " " + a.Message).ToListAsync());
        Assert.DoesNotContain("ABC1234", audit);
        Assert.DoesNotContain("ABC-1234", audit);
        Assert.DoesNotContain(Vin, audit);
    }

    [Fact]
    public async Task PlateSearch_TakesAPattern_CurrentAndPastPlates_ButNeverRemovedOnesOrDeletedVehicles()
    {
        ActAs(UserA, AgencyA);
        var current = await Send(new CreateVehicleCommand(Accord(), Plate("ABC1234")));
        var past = await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD"), Plate("ABX1299", current: false)));
        var other = await Send(new CreateVehicleCommand(Accord(null, make: "CHEV"), Plate("ABC1234", state: "OK") with { StateUnknown = false }));
        var deleted = await Send(new CreateVehicleCommand(Accord(null, make: "DODG"), Plate("ABZ1200")));
        await Send(new SoftDeleteVehicleCommand(deleted.Id));
        var withRemoved = await Send(new CreateVehicleCommand(Accord("2T1BURHE8JC123456", make: "TOYT"), Plate("ABQ1211")));
        await Send(new RemoveVehiclePlateCommand(withRemoved.Id, Assert.Single((await Send(new GetVehicleByIdQuery(withRemoved.Id)))!.Plates).Id));

        ActAs(UserB, AgencyB);
        var found = await Send(new SearchVehiclesByPlateQuery("ab?12*"));
        Assert.Equal(new[] { other.Id, past.Id, current.Id }.OrderBy(i => i), found.Items.Select(i => i.Id).OrderBy(i => i));
        Assert.Equal(3, found.TotalCount);

        Assert.Equal(current.Id, Assert.Single((await Send(new SearchVehiclesByPlateQuery("ABC 1234", "TX"))).Items).Id);

        // A plate whose state was not known still fits a search by state: it may be that state's.
        ActAs(UserA, AgencyA);
        var unknownState = await Send(new CreateVehicleCommand(Accord(null, make: "BUIC"), Plate("ABK1255", state: null)));
        ActAs(UserB, AgencyB);
        Assert.Contains(unknownState.Id, (await Send(new SearchVehiclesByPlateQuery("ABK1255", "TX"))).Items.Select(i => i.Id));
        Assert.Empty((await Send(new SearchVehiclesByPlateQuery("ABZ1200"))).Items);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SearchVehiclesByPlateQuery("A?C*")));
    }

    [Fact]
    public async Task VinSearch_TakesTheWholeVinOrItsLastCharacters()
    {
        ActAs(UserA, AgencyA);
        var accord = await Send(new CreateVehicleCommand(Accord()));
        await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD")));
        var deleted = await Send(new CreateVehicleCommand(Accord("2T1BURHE4JC004352", make: "TOYT")));
        await Send(new SoftDeleteVehicleCommand(deleted.Id));

        ActAs(UserB, AgencyB);
        Assert.Equal(accord.Id, Assert.Single((await Send(new SearchVehiclesByVinQuery(Vin.ToLowerInvariant()))).Items).Id);
        Assert.Equal(accord.Id, Assert.Single((await Send(new SearchVehiclesByVinQuery("004352"))).Items).Id);
        Assert.Empty((await Send(new SearchVehiclesByVinQuery("A004352X"))).Items);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SearchVehiclesByVinQuery("4352")));

        // A VIN may be as short as five characters (an old serial or hull number); searched whole, it is found.
        ActAs(UserA, AgencyA);
        var hull = await Send(new CreateVehicleCommand(Accord("KB417", make: "TOYT"), VinOverrideReason: "Hull number of a kit car"));
        ActAs(UserB, AgencyB);
        Assert.Equal(hull.Id, Assert.Single((await Send(new SearchVehiclesByVinQuery("kb-417"))).Items).Id);
    }

    [Fact]
    public async Task NoVinOrPlate_ReachesTheOverrideAuditOrARefusal()
    {
        ActAs(UserA, AgencyA);
        var existing = await Send(new CreateVehicleCommand(Accord(null), Plate()));
        var refused = await Assert.ThrowsAsync<PossibleDuplicateVehicleException>(
            () => Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD"), Plate())));
        await Send(new CreateVehicleCommand(Accord(OtherVin, make: "FORD"), Plate(), ReviewedMatchVehicleIds: [existing.Id]));

        await using var db = CreateDb();
        var audit = string.Join("\n", await db.AuditLogReadModels.Select(a => a.Payload + " " + a.Message).ToListAsync());
        foreach (var secret in new[] { OtherVin, "ABC1234" })
        {
            Assert.DoesNotContain(secret, refused.Message);
            Assert.DoesNotContain(secret, audit);
        }
    }
}
