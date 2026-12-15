using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The vehicle record (roadmap 1.9, PR 2a) through the real pipeline: what another agency of the jurisdiction
/// sees, unidentified vehicles kept to their agency, the last-identifier rule, NCIC codes with the NIEM fallback,
/// VIN warnings and their audited override, the required-fields setting, plates, locks, delete and restore, the
/// rebuild, and no VIN or plate in an event or audit row.
/// </summary>
public sealed class VehicleIndexFlowTests : MasterIndexHarness
{
    private const string Vin = "1HGCM82633A004352";
    private const string BadCheckDigitVin = "1HGCM82643A004352";

    private static VehicleDetailsInput Accord(string? vin = Vin) => new()
    {
        VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known,
        Vin = vin,
        ModelYear = 2003,
        MakeCode = "HOND",
        Model = "Accord",
        StyleCode = "4D",
        PrimaryColorCode = "SIL",
        VehicleTypeCode = VehicleTypes.Automobile
    };

    private static VehiclePlateInput Plate(string number = "ABC1234", string? state = "TX", string? sourceType = null, Guid? sourceId = null) =>
        new(number, state, state is null, 2027, false, null, null, null, sourceType, sourceId);

    private async Task AddPicklistCodeAsync(Guid agencyId, string type, string code, string label)
    {
        await using var db = CreateDb();
        db.PicklistItems.Add(new PicklistItem(JurisdictionId, agencyId, type, code, label, 1));
        await db.SaveChangesAsync();
    }

    private async Task AddStatesAsync()
    {
        foreach (var agency in new[] { AgencyA, AgencyB })
            await AddPicklistCodeAsync(agency, PicklistTypes.State, "TX", "Texas");
    }

    private async Task SetAsync(Guid agencyId, string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId, key, value));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AnotherAgency_SeesTheVehicleAndItsPlates_ButNotWhoEnteredIt()
    {
        await AddStatesAsync();
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord(), Plate()));
        var own = await Send(new GetVehicleByIdQuery(created.Id));
        Assert.True(own!.EnteredByYourAgency);
        Assert.Equal(UserA, own.CreatedBy);
        Assert.Equal(UserA, Assert.Single(own.Plates).RecordedByUserId);
        Assert.Contains("HONDA", own.MakeLabel); // the NIEM table's label when the agency has loaded none

        ActAs(UserB, AgencyB);
        var seen = await Send(new GetVehicleByIdQuery(created.Id));
        Assert.NotNull(seen);
        Assert.Equal(Vin, seen.Vin);
        Assert.False(seen.EnteredByYourAgency);
        Assert.Null(seen.CreatedBy);
        Assert.Null(seen.CreatedAtUtc);
        var plate = Assert.Single(seen.Plates);
        Assert.Equal("ABC1234", plate.Number);
        Assert.False(plate.RecordedByYourAgency);
        Assert.Null(plate.RecordedByUserId);
        Assert.Equal(1, (await Send(new GetVehiclesPageQuery())).TotalCount);
        Assert.Equal(created.RecordNumber, (await Send(new GetVehicleByRecordNumberQuery(created.RecordNumber)))!.RecordNumber);
    }

    [Fact]
    public async Task TheReportAVehicleWasCreatedFrom_MustBeTheAgencysOwn_AndIsShownOnlyToIt()
    {
        ActAs(UserB, AgencyB);
        var otherIncident = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateVehicleCommand(
            Accord(), CreatedFromOwnerType: InvolvementOwnerTypes.Incident, CreatedFromOwnerId: otherIncident)));
        var created = await Send(new CreateVehicleCommand(
            Accord(), CreatedFromOwnerType: InvolvementOwnerTypes.Incident, CreatedFromOwnerId: incident));

        var own = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.Equal(InvolvementOwnerTypes.Incident, own.CreatedFromOwnerType);
        Assert.Equal(incident, own.CreatedFromOwnerId);

        ActAs(UserB, AgencyB);
        var seen = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.Null(seen.CreatedFromOwnerType); // not even the type (D20)
        Assert.Null(seen.CreatedFromOwnerId);
    }

    [Fact]
    public async Task UnidentifiedVehicle_IsItsAgencysOnly()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord(vin: null) with { PrimaryColorCode = "RED" }));

        Assert.False((await Send(new GetVehicleByIdQuery(created.Id)))!.IsIdentified);
        Assert.Equal(1, (await Send(new GetVehiclesPageQuery(IdentifiedOnly: false))).TotalCount);

        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetVehicleByIdQuery(created.Id)));
        Assert.Equal(0, (await Send(new GetVehiclesPageQuery(IdentifiedOnly: false))).TotalCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AcquireVehicleLockCommand(created.Id)));
    }

    [Fact]
    public async Task OnlyTheEnteringAgency_MayRemoveTheLastIdentifier_AndNotOnceAnotherAgencyHasRecordedOnIt()
    {
        await AddStatesAsync();
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord(vin: null)))));

        var plateId = (await Send(new RecordVehiclePlateCommand(created.Id, Plate("XYZ987")))).PlateId;
        ActAs(UserA, AgencyA);
        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord(vin: null)))); // still identified by B's plate
        await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveVehiclePlateCommand(created.Id, plateId)));

        Assert.True((await Send(new GetVehicleByIdQuery(created.Id)))!.IsIdentified);
    }

    [Fact]
    public async Task TheEnteringAgency_MayMakeItsOwnVehicleUnidentified()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));

        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord(vin: null))));

        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetVehicleByIdQuery(created.Id)));
    }

    [Fact]
    public async Task Codes_ComeFromTheAgencyTable_OrTheNiemTableWhenNoneIsLoaded()
    {
        ActAs(UserA, AgencyA);
        // No make table loaded: a NIEM code is accepted and an invented one refused.
        await Send(new CreateVehicleCommand(Accord()));
        await Assert.ThrowsAsync<DomainException>(() => Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788") with { MakeCode = "ZZZZ" })));

        // Agency B loaded its own table: only its codes count.
        await AddPicklistCodeAsync(AgencyB, PicklistTypes.VehicleMake, "TOYT", "Toyota");
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<DomainException>(() => Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788"))));
        var toyota = await Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788") with { MakeCode = "toyt" }));
        Assert.Equal("Toyota", (await Send(new GetVehicleByIdQuery(toyota.Id)))!.MakeLabel);
    }

    [Fact]
    public async Task AVinThatFailsItsCheckDigit_NeedsAReason_WhichIsAuditedWithoutTheVin()
    {
        ActAs(UserA, AgencyA);
        var refused = await Assert.ThrowsAsync<VinWarningsException>(() => Send(new CreateVehicleCommand(Accord(BadCheckDigitVin))));
        Assert.Equal([VinWarningCodes.CheckDigit], refused.Warnings);
        Assert.DoesNotContain(BadCheckDigitVin, refused.Message);

        var created = await Send(new CreateVehicleCommand(Accord(BadCheckDigitVin), VinOverrideReason: "Read twice from the dash plate"));

        Assert.Equal([VinWarningCodes.CheckDigit], (await Send(new GetVehicleByIdQuery(created.Id)))!.VinWarnings);
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.SingleAsync(a => a.EventType == VehicleVinOverrideAudit.EventType);
        Assert.Equal(created.Id, audit.AggregateId);
        Assert.Contains(VinWarningCodes.CheckDigit, audit.Payload);
        Assert.DoesNotContain(BadCheckDigitVin, audit.Payload);
        Assert.Null(audit.AgencyId);

        // Keeping that VIN on a later save needs no new reason and writes no new override row.
        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord(BadCheckDigitVin) with { Model = "Accord EX" })));
        Assert.Equal(1, await db.AuditLogReadModels.CountAsync(a => a.EventType == VehicleVinOverrideAudit.EventType));
    }

    [Fact]
    public async Task RequiredFields_ApplyOnCreate_AndOnUpdateOnlyToWhatTheSaveClears()
    {
        await SetAsync(AgencyB, ConfigurationKeys.VehicleRequiredFields, "Make,Plate");
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord() with { MakeCode = null }));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<DomainException>(() => Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788"))));
        // A's vehicle has no make or plate: B may still correct its colour.
        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord() with { MakeCode = null, PrimaryColorCode = "BLK" })));

        ActAs(UserA, AgencyA);
        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord() with { PrimaryColorCode = "BLK" })));
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<DomainException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord() with { MakeCode = null, PrimaryColorCode = "BLK" }))));
    }

    [Fact]
    public async Task AVehicleWithNothingToDescribeIt_IsRefused()
    {
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<DomainException>(() => Send(new CreateVehicleCommand(new VehicleDetailsInput())));
        await Send(new CreateVehicleCommand(new VehicleDetailsInput { ModelCode = "CAM" })); // an NCIC model code describes it

        // Nor may removing its only plate leave a vehicle with nothing (D9's floor).
        var plateOnly = await Send(new CreateVehicleCommand(new VehicleDetailsInput(), Plate(state: null)));
        var plate = Assert.Single((await Send(new GetVehicleByIdQuery(plateOnly.Id)))!.Plates);
        await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveVehiclePlateCommand(plateOnly.Id, plate.Id)));
        Assert.False(Assert.Single((await Send(new GetVehicleByIdQuery(plateOnly.Id)))!.Plates).IsRemoved);
    }

    [Fact]
    public async Task ARequiredPlate_CannotBeEndedOrRemovedWhenItIsTheLastCurrentOne()
    {
        await AddStatesAsync();
        await SetAsync(AgencyA, ConfigurationKeys.VehicleRequiredFields, "Plate");
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord(), Plate("OLD123")));
        var old = Assert.Single((await Send(new GetVehicleByIdQuery(created.Id)))!.Plates);

        await Assert.ThrowsAsync<DomainException>(
            () => Send(new EndVehiclePlateCommand(created.Id, old.Id, DateTime.UtcNow.Date.AddDays(-1))));
        await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveVehiclePlateCommand(created.Id, old.Id)));

        // With the new plate recorded first, the old one comes off.
        await Send(new RecordVehiclePlateCommand(created.Id, Plate("NEW456")));
        await Send(new EndVehiclePlateCommand(created.Id, old.Id, DateTime.UtcNow.Date.AddDays(-1)));

        // Agency B requires no plate, so it may end A's last current plate (D9: B's setting, not A's).
        var current = (await Send(new GetVehicleByIdQuery(created.Id)))!.Plates.Single(p => p.IsCurrent);
        ActAs(UserB, AgencyB);
        await Send(new EndVehiclePlateCommand(created.Id, current.Id, DateTime.UtcNow.Date.AddDays(-1)));
    }

    [Fact]
    public async Task AVinOverrideReason_MayNotRepeatTheVin()
    {
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new CreateVehicleCommand(
            Accord(BadCheckDigitVin), VinOverrideReason: $"Read from the door jamb as {BadCheckDigitVin.ToLowerInvariant()[..8]}-{BadCheckDigitVin[8..]}")));
        var created = await Send(new CreateVehicleCommand(Accord(BadCheckDigitVin), VinOverrideReason: "Read from the door jamb"));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(
            created.Id, Accord("1HGCM82633A00435"), VinOverrideReason: "Typed 1HGCM82633A00435 from the title"))));

        // Nor the VIN it replaces, which only the handler knows.
        var oldVin = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(
            created.Id, Accord("1HGCM82633A00435"), VinOverrideReason: $"Was {BadCheckDigitVin} on the dash plate"))));
        Assert.Equal("vehicle.reason.vin", oldVin.Code);
    }

    [Fact]
    public async Task APlateChange_DoesNotMoveTheVersion_EvenWhenItIdentifiesTheVehicle()
    {
        await AddStatesAsync();
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            PrimaryColorCode = "RED", VehicleTypeCode = VehicleTypes.Truck
        }));
        var read = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.False(read.IsIdentified);

        // The screen read the vehicle, then recorded a plate by its own request: the vehicle is now identified,
        // and the save of the details the screen began with is still accepted.
        var plateId = (await Send(new RecordVehiclePlateCommand(created.Id, Plate("TRK100")))).PlateId;
        var afterPlate = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.True(afterPlate.IsIdentified);
        Assert.Equal(read.Version, afterPlate.Version);
        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, new VehicleDetailsInput
        {
            PrimaryColorCode = "RED", VehicleTypeCode = VehicleTypes.Truck, Model = "Box truck"
        }, ExpectedVersion: read.Version)));

        // Removing the plate again leaves the version of that save alone too.
        var saved = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.NotEqual(read.Version, saved.Version);
        await Send(new RemoveVehiclePlateCommand(created.Id, plateId));
        Assert.Equal(saved.Version, (await Send(new GetVehicleByIdQuery(created.Id)))!.Version);
    }

    [Fact]
    public async Task TheList_FiltersAndSorts()
    {
        ActAs(UserA, AgencyA);
        var accord = await Send(new CreateVehicleCommand(Accord()));
        var truck = await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1M8GDM9AXKP042788", ModelYear = 2019, MakeCode = "FORD",
            Model = "F-150 Lariat", StyleCode = "PK", PrimaryColorCode = "BLU", SecondaryColorCode = "SIL",
            VehicleTypeCode = VehicleTypes.Truck
        }));

        async Task<IReadOnlyList<Guid>> Ids(GetVehiclesPageQuery query) =>
            (await Send(query)).Items.Select(i => i.Id).ToList();

        Assert.Equal([truck.Id], await Ids(new GetVehiclesPageQuery(MakeCode: "ford")));
        Assert.Equal([truck.Id], await Ids(new GetVehiclesPageQuery(StyleCode: "PK")));
        Assert.Equal([truck.Id, accord.Id], await Ids(new GetVehiclesPageQuery(ColorCode: "SIL"))); // either colour
        Assert.Equal([truck.Id], await Ids(new GetVehiclesPageQuery(VehicleTypeCode: VehicleTypes.Truck)));
        Assert.Equal([accord.Id], await Ids(new GetVehiclesPageQuery(ModelYearFrom: 2000, ModelYearTo: 2010)));
        Assert.Equal([truck.Id], await Ids(new GetVehiclesPageQuery(Model: "lariat")));

        Assert.Equal([accord.Id, truck.Id], await Ids(new GetVehiclesPageQuery(SortBy: VehicleListSorts.RecordNumber, SortDescending: false)));
        Assert.Equal([accord.Id, truck.Id], await Ids(new GetVehiclesPageQuery(SortBy: VehicleListSorts.Make, SortDescending: true)));
        Assert.Equal([accord.Id, truck.Id], await Ids(new GetVehiclesPageQuery(SortBy: VehicleListSorts.ModelYear, SortDescending: false)));
        Assert.Equal([truck.Id, accord.Id], await Ids(new GetVehiclesPageQuery(SortBy: VehicleListSorts.Updated, SortDescending: true)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new GetVehiclesPageQuery(SortBy: "Vin")));
    }

    [Fact]
    public async Task AnExpiredLock_ShowsAsFree_ByTheHoldersAgencysTimeout()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));
        await Send(new AcquireVehicleLockCommand(created.Id));
        await using (var db = CreateDb())
        {
            await db.Vehicles.Where(v => v.Id == created.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.LockedAtUtc, DateTime.UtcNow.AddHours(-5)));
        }

        // The read model still says locked until the sweep runs; what B reads says free, as acquiring would find.
        ActAs(UserB, AgencyB);
        Assert.False(Assert.Single((await Send(new GetVehiclesPageQuery())).Items).IsLocked);
        Assert.False((await Send(new GetVehicleByIdQuery(created.Id)))!.IsLocked);
        await Send(new AcquireVehicleLockCommand(created.Id));
    }

    [Fact]
    public async Task Plates_RecordEndAndRemove_AndARemovedPlateIsTheRecordingAgencysOnly()
    {
        await AddStatesAsync();
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord(), Plate("OLD123")));
        var oldPlate = Assert.Single((await Send(new GetVehicleByIdQuery(created.Id)))!.Plates);

        await Send(new EndVehiclePlateCommand(created.Id, oldPlate.Id, DateTime.UtcNow.Date.AddDays(-1)));
        var newPlate = (await Send(new RecordVehiclePlateCommand(created.Id, Plate("new-456")))).PlateId;
        var wrong = (await Send(new RecordVehiclePlateCommand(created.Id, Plate("TYPO99")))).PlateId;
        await Send(new RemoveVehiclePlateCommand(created.Id, wrong));

        var own = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.Equal(3, own.Plates.Count);
        Assert.True(own.Plates.Single(p => p.Id == wrong).IsRemoved);
        Assert.True(own.Plates.Single(p => p.Id == newPlate).IsCurrent);
        Assert.False(own.Plates.Single(p => p.Id == oldPlate.Id).IsCurrent);

        await using (var db = CreateDb())
        {
            var row = await db.VehicleReadModels.SingleAsync(r => r.Id == created.Id);
            Assert.Equal("NEW456", row.CurrentPlateNumber);
        }

        ActAs(UserB, AgencyB);
        var seen = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.Equal(2, seen.Plates.Count);
        Assert.DoesNotContain(seen.Plates, p => p.Id == wrong);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new EndVehiclePlateCommand(created.Id, wrong, DateTime.UtcNow.Date)));
    }

    [Fact]
    public async Task APlate_NeedsAStateFromTheAgencyList_OrAPostalCodeWhenItHasNone_OrSaysItIsUnknown()
    {
        // Agency A has loaded no states: a US postal code stands in for the list, as the NIEM table does for makes.
        ActAs(UserA, AgencyA);
        await Send(new CreateVehicleCommand(Accord(), Plate()));
        await Assert.ThrowsAsync<DomainException>(
            () => Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788"), Plate("XYZ789", state: "ZZ"))));

        // Agency B has a list, so only its active states are accepted.
        await AddPicklistCodeAsync(AgencyB, PicklistTypes.State, "OK", "Oklahoma");
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<DomainException>(
            () => Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788"), Plate("XYZ789"))));
        await Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788"), Plate("XYZ789", state: "OK")));

        ActAs(UserA, AgencyA);
        var unknown = await Send(new CreateVehicleCommand(Accord(null), Plate("UNK111", state: null)));
        Assert.Null(Assert.Single((await Send(new GetVehicleByIdQuery(unknown.Id)))!.Plates).StateCode);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Send(new RecordVehiclePlateCommand(unknown.Id, Plate() with { StateCode = null, StateUnknown = false })));
    }

    [Fact]
    public async Task APlatesSourceReport_MustBeTheUsersAgencys_AndIsShownOnlyToIt()
    {
        await AddStatesAsync();
        ActAs(UserB, AgencyB);
        var otherIncident = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var created = await Send(new CreateVehicleCommand(Accord()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RecordVehiclePlateCommand(created.Id,
            Plate(sourceType: InvolvementOwnerTypes.Incident, sourceId: otherIncident))));
        await Send(new RecordVehiclePlateCommand(created.Id, Plate(sourceType: InvolvementOwnerTypes.Incident, sourceId: incident)));

        var own = Assert.Single((await Send(new GetVehicleByIdQuery(created.Id)))!.Plates);
        Assert.Equal(InvolvementOwnerTypes.Incident, own.SourceOwnerType);
        Assert.Equal(incident, own.SourceOwnerId);

        ActAs(UserB, AgencyB);
        var seen = Assert.Single((await Send(new GetVehicleByIdQuery(created.Id)))!.Plates);
        Assert.Null(seen.SourceOwnerType); // not even the type (D20)
        Assert.Null(seen.SourceOwnerId);
    }

    [Fact]
    public async Task LockedByAnotherAgencysUser_RefusesTheSaveAndTheDelete()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));
        await Send(new AcquireVehicleLockCommand(created.Id));
        Assert.True((await Send(new GetVehicleByIdQuery(created.Id)))!.IsLocked);
        Assert.True(Assert.Single((await Send(new GetVehiclesPageQuery())).Items).IsLocked);

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord() with { Model = "Civic" }))));
        await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteVehicleCommand(created.Id)));

        ActAs(UserA, AgencyA);
        await Send(new ReleaseVehicleLockCommand(created.Id));
        await using var db = CreateDb();
        Assert.False((await db.VehicleReadModels.SingleAsync(r => r.Id == created.Id)).IsLocked);
    }

    [Fact]
    public async Task TakeOverAndRenew_WithinTheHoldersAgencyOnly()
    {
        var colleague = Guid.NewGuid();
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));
        await Send(new AcquireVehicleLockCommand(created.Id));
        await Send(new RenewVehicleLockCommand(created.Id));

        // Another agency may not take over a live lock: only the holder's agency can (shared record).
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Send(new TakeOverVehicleLockCommand(created.Id, "Officer went off shift")));

        // A colleague in the holder's agency may not renew it, but may take it over with a reason.
        ActAs(colleague, AgencyA);
        await Assert.ThrowsAsync<DomainException>(() => Send(new RenewVehicleLockCommand(created.Id)));
        await Send(new TakeOverVehicleLockCommand(created.Id, "Officer went off shift"));

        var seen = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.Equal(colleague, seen.LockedByUserId);
        await using var db = CreateDb();
        Assert.Equal(AgencyA, (await db.Vehicles.SingleAsync(v => v.Id == created.Id)).LockedByAgencyId);
        Assert.Equal(colleague, (await db.VehicleReadModels.SingleAsync(r => r.Id == created.Id)).LockedByUserId);
    }

    [Fact]
    public async Task ASaveOverANewerVersion_IsRefused()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));
        var read = (await Send(new GetVehicleByIdQuery(created.Id)))!;
        Assert.NotEqual(Guid.Empty, read.Version);

        ActAs(UserB, AgencyB);
        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord() with { Model = "Civic" }, ExpectedVersion: read.Version)));

        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.RecordVersionConflictException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord() with { Model = "Accord EX" }, ExpectedVersion: read.Version))));
        // A stale save is told so before it is asked for a VIN override reason it could not use.
        await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.RecordVersionConflictException>(
            () => Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord(BadCheckDigitVin), ExpectedVersion: read.Version))));
        Assert.Equal("Civic", (await Send(new GetVehicleByIdQuery(created.Id)))!.Model);
    }

    [Fact]
    public async Task DeleteAndRestore_HideAndShowTheVehicle()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));
        await Send(new AcquireVehicleLockCommand(created.Id));

        await Send(new SoftDeleteVehicleCommand(created.Id));
        Assert.Null(await Send(new GetVehicleByIdQuery(created.Id)));
        Assert.Equal(0, (await Send(new GetVehiclesPageQuery())).TotalCount);

        await Send(new RestoreVehicleCommand(created.Id));
        var restored = await Send(new GetVehicleByIdQuery(created.Id));
        Assert.NotNull(restored);
        Assert.False(restored.IsLocked);
        Assert.Equal(1, (await Send(new GetVehiclesPageQuery())).TotalCount);
    }

    [Fact]
    public async Task Rebuild_KeepsEveryAgencysVehicles()
    {
        await AddStatesAsync();
        ActAs(UserB, AgencyB);
        var unidentified = await Send(new CreateVehicleCommand(Accord(vin: null)));
        ActAs(UserA, AgencyA);
        var accord = await Send(new CreateVehicleCommand(Accord(), Plate()));
        var deleted = await Send(new CreateVehicleCommand(Accord("1M8GDM9AXKP042788")));
        await Send(new SoftDeleteVehicleCommand(deleted.Id));

        await using (var lost = CreateDb())
            await lost.VehicleReadModels.IgnoreQueryFilters().ExecuteDeleteAsync();

        var result = await Send(new RebuildReadModelsCommand());

        Assert.Equal(2, result.VehiclesRebuilt);
        await using var db = CreateDb();
        var ids = await db.VehicleReadModels.IgnoreQueryFilters().Select(r => r.Id).ToListAsync();
        Assert.Contains(unidentified.Id, ids);
        Assert.Contains(accord.Id, ids);
        Assert.DoesNotContain(deleted.Id, ids);
        var row = await db.VehicleReadModels.SingleAsync(r => r.Id == accord.Id);
        Assert.Equal(Vin, row.Vin);
        Assert.Equal("ABC1234", row.CurrentPlateNumber);
    }

    [Fact]
    public async Task AReplayedCreateAfterDelete_DoesNotBringTheRowBack()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));
        await Send(new SoftDeleteVehicleCommand(created.Id));

        await Publish(new Modules.Records.Domain.DomainEvents.VehicleCreatedDomainEvent(created.Id, JurisdictionId));

        await using var db = CreateDb();
        Assert.False(await db.VehicleReadModels.IgnoreQueryFilters().AnyAsync(r => r.Id == created.Id));
    }

    [Fact]
    public async Task NoVinPlateOrOwnerAppliedNumber_ReachesTheOutboxOrTheAuditLog()
    {
        await AddStatesAsync();
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord() with { OwnerAppliedNumber = "TXDL12345678" }, Plate("ZZZ999")));
        var plate = (await Send(new RecordVehiclePlateCommand(created.Id, Plate("QQQ111")))).PlateId;
        await Send(new RemoveVehiclePlateCommand(created.Id, plate));
        await Send(Versioned(new UpdateVehicleDetailsCommand(created.Id, Accord("1M8GDM9AXKP042788") with { OwnerAppliedNumber = "TXDL12345678" })));

        await using var db = CreateDb();
        var payloads = string.Join("\n",
            (await db.OutboxMessages.Select(o => o.Content).ToListAsync())
                .Concat(await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => a.Payload + " " + a.Message).ToListAsync()));
        foreach (var secret in new[] { Vin, "1M8GDM9AXKP042788", "ZZZ999", "QQQ111", "TXDL12345678" })
            Assert.DoesNotContain(secret, payloads, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PlateChanges_AreAuditedAsTheVehicles()
    {
        await AddStatesAsync();
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord()));
        var plate = (await Send(new RecordVehiclePlateCommand(created.Id, Plate("QQQ111")))).PlateId;
        await Send(new EndVehiclePlateCommand(created.Id, plate, DateTime.UtcNow.Date.AddDays(-1)));
        await Send(new RemoveVehiclePlateCommand(created.Id, plate));

        await using var db = CreateDb();
        var actions = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == created.Id && a.RecordType == "Vehicle")
            .Select(a => a.ActionType)
            .ToListAsync();
        Assert.Contains("PlateRecorded", actions);
        Assert.Contains("PlateEnded", actions);
        Assert.Contains("PlateRemoved", actions);
    }

    [Fact]
    public async Task UnidentifiedVehicleAudit_StaysInItsAgency()
    {
        ActAs(UserA, AgencyA);
        var created = await Send(new CreateVehicleCommand(Accord(vin: null)));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == created.Id).ToListAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(AgencyA, r.AgencyId));
    }
}
