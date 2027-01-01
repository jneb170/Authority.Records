using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportProperty;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.RestorePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.SoftDeletePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Application.PropertyItems.Queries.FindPropertyMatches;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyCrossReferences;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemById;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// A vehicle-coded property item naming its vehicle record (roadmap 1.9 D24, the property side) through the real
/// pipeline: linking a vehicle the caller can see and refusing one they cannot, one fact in one place, the description
/// lock, no new VIN in a vehicle's serial, a shared item never naming a vehicle only one agency can see, the report's
/// copy taking the vehicle's identity, and the matcher leaving such items to the vehicle index.
/// </summary>
public sealed class PropertyVehicleFlowTests : MasterIndexHarness
{
    private const string Vin = "1HGCM82633A004352";

    private static VehicleDetailsInput Accord(string? vin = Vin) => new()
    {
        VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known,
        Vin = vin,
        ModelYear = 2003,
        MakeCode = "HOND",
        Model = "Accord",
        PrimaryColorCode = "SIL",
        VehicleTypeCode = VehicleTypes.Automobile
    };

    private static PropertyItemDetailsInput Car(Guid? vehicleId, bool identifiable = true) => new()
    {
        PropertyDescriptionCode = "03",
        IsIdentifiable = identifiable,
        SerialNumberState = PropertySerialStates.Unknown,
        Description = "Stolen from the driveway",
        VehicleId = vehicleId
    };

    private static PropertyItemDetailsInput Laptop(string serial = "C02XK1234") => new()
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        Make = "Apple",
        Model = "MacBook Pro",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = serial
    };

    private async Task<Guid> VehicleAsync(VehicleDetailsInput? details = null) =>
        (await Send(new CreateVehicleCommand(details ?? Accord()))).Id;

    private async Task<Guid> ItemAsync(PropertyItemDetailsInput details) => (await Send(new CreatePropertyItemCommand(details))).Id;

    private static HashSet<string> WithoutVehicleRead() => Permissions.All.Where(p => p != Permissions.VehicleRead).ToHashSet();

    [Fact]
    public async Task AnItemNamesAVehicleTheCallerCanSee_AndReadersWhoMayReadVehiclesSeeIt()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(Car(vehicle));

        var own = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.Equal(vehicle, own.VehicleId);
        Assert.Equal(vehicle, own.Vehicle!.Id);
        Assert.Equal(2003, own.Vehicle.ModelYear);
        Assert.Equal("HOND", own.Vehicle.MakeCode);
        Assert.Contains("HONDA", own.Vehicle.MakeLabel);
        Assert.Equal("Accord", own.Vehicle.Model);
        Assert.True(own.Vehicle.RecordNumber > 0);

        // An identified vehicle is the jurisdiction's, so the other agency sees the link too.
        ActAs(UserB, AgencyB);
        var row = Assert.Single((await Send(new GetPropertyItemsPageQuery())).Items, i => i.Id == item);
        Assert.Equal(vehicle, row.VehicleId);
        Assert.Equal("Accord", row.Vehicle!.Model);

        // Without vehicle.read: no vehicle at all, and no error.
        ActWith(WithoutVehicleRead());
        var unread = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.Null(unread.VehicleId);
        Assert.Null(unread.Vehicle);
        var unreadRow = Assert.Single((await Send(new GetPropertyItemsPageQuery())).Items, i => i.Id == item);
        Assert.Null(unreadRow.VehicleId);
        Assert.Null(unreadRow.Vehicle);
    }

    [Fact]
    public async Task AVehicleTheCallerCannotSee_IsRefusedAsNotFound()
    {
        ActAs(UserA, AgencyA);
        var unidentified = await VehicleAsync(Accord(vin: null));
        var deleted = await VehicleAsync(Accord("JH4KA7566MC012345"));
        await Send(new SoftDeleteVehicleCommand(deleted));

        // Another agency's vehicle with no VIN, plate or owner-applied number.
        ActAs(UserB, AgencyB);
        var hidden = await Assert.ThrowsAsync<InvalidOperationException>(() => ItemAsync(Car(unidentified, identifiable: false)));
        Assert.Equal("Vehicle record not found.", hidden.Message);

        ActAs(UserA, AgencyA);
        Assert.Equal("Vehicle record not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => ItemAsync(Car(deleted)))).Message);
        Assert.Equal("Vehicle record not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => ItemAsync(Car(Guid.NewGuid())))).Message);

        // A save naming one is refused the same way, and the item keeps what it had.
        var item = await ItemAsync(Car(null));
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(unidentified, identifiable: false)))));
        ActAs(UserA, AgencyA);
        Assert.Null((await Send(new GetPropertyItemByIdQuery(item)))!.VehicleId);

        // Naming a vehicle needs vehicle.read, as a write that touches another record needs its read.
        var visible = await VehicleAsync(Accord("1G1ZT53826F109149"));
        ActWith(WithoutVehicleRead());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ItemAsync(Car(visible)));
    }

    [Fact]
    public async Task AnItemNamingAVehicle_TakesNoVinOwnerAppliedNumberMakeOrModel_KeyedToTheFields()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();

        var refused = await Assert.ThrowsAsync<ValidationException>(() => ItemAsync(Car(vehicle) with
        {
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = Vin,
            OwnerAppliedNumber = "TX44",
            Make = "Honda",
            Model = "Accord"
        }));
        var fields = refused.Errors.Select(e => e.PropertyName).ToHashSet();
        Assert.Contains("Details.SerialNumberState", fields);
        Assert.Contains("Details.OwnerAppliedNumber", fields);
        Assert.Contains("Details.Make", fields);
        Assert.Contains("Details.Model", fields);
        Assert.All(refused.Errors, e => Assert.DoesNotContain(Vin, e.ErrorMessage));

        // Unknown or None, with no number: accepted.
        await ItemAsync(Car(vehicle) with { SerialNumberState = PropertySerialStates.None });
    }

    [Fact]
    public async Task WhileItNamesAVehicle_TheDescriptionCannotLeaveTheVehicleCodes()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();

        var create = await Assert.ThrowsAsync<ValidationException>(() => ItemAsync(Car(vehicle) with { PropertyDescriptionCode = "38" }));
        Assert.Contains(create.Errors, e => e.PropertyName == "Details.PropertyDescriptionCode");

        var item = await ItemAsync(Car(vehicle));
        var save = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(vehicle) with { PropertyDescriptionCode = "38" }))));
        Assert.Contains(save.Errors, e => e.PropertyName == "Details.PropertyDescriptionCode");

        // A reader who cannot read vehicles was never shown the link: leaving it out keeps it, and the lock holds.
        ActWith(WithoutVehicleRead());
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null) with { Description = "Recovered damaged" })));
        var locked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null) with { PropertyDescriptionCode = "38" }))));
        Assert.Equal(PropertyItemRules.WithheldVehicleMessage, locked.Message);
        ActWith(null);
        var kept = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.Equal(vehicle, kept.VehicleId);
        Assert.Equal("Recovered damaged", kept.Description);

        // Unnaming the vehicle (a reader who can see it) frees the description.
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null) with { PropertyDescriptionCode = "38" })));
        Assert.Null((await Send(new GetPropertyItemByIdQuery(item)))!.VehicleId);
    }

    [Fact]
    public async Task ANewVehicleCodedItem_WithoutAVehicle_TakesNoSerial_ButAnItemEnteredBeforeKeepsIts()
    {
        ActAs(UserA, AgencyA);
        var refused = await Assert.ThrowsAsync<ValidationException>(() => ItemAsync(Car(null) with
        {
            SerialNumberState = PropertySerialStates.Known, SerialNumber = "HIN12345"
        }));
        Assert.Contains(refused.Errors, e => e.PropertyName == "Details.SerialNumberState");

        // An item entered before D24: a truck with its VIN in the serial. No migration touches it.
        var old = await ItemAsync(Laptop(Vin) with { Make = "Honda", Model = "Accord" });
        await using (var db = CreateDb())
            await db.PropertyItems.Where(p => p.Id == old).ExecuteUpdateAsync(u => u.SetProperty(p => p.PropertyDescriptionCode, "37"));

        var saved = await Send(Versioned(new UpdatePropertyItemDetailsCommand(old,
            Laptop(Vin) with { PropertyDescriptionCode = "37", Make = "Honda", Model = "Accord", Color = "Silver" })));
        Assert.Equal([nameof(PropertyItemDetailsInput.Color)], saved.ChangedFields);
        Assert.Equal(Vin, (await Send(new GetPropertyItemByIdQuery(old)))!.SerialNumberNormalized);

        var changed = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdatePropertyItemDetailsCommand(old,
            Laptop("1HGCM82633A009999") with { PropertyDescriptionCode = "37", Make = "Honda", Model = "Accord" }))));
        Assert.Equal("property.serial", changed.Code);
        Assert.DoesNotContain(Vin, changed.Message);
    }

    [Fact]
    public async Task AnItemNamingAnUnidentifiedVehicle_IsNotShared_AndTheVehicleKeepsItsIdentityForASharedItem()
    {
        ActAs(UserA, AgencyA);
        var unidentified = await VehicleAsync(Accord(vin: null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ItemAsync(Car(unidentified, identifiable: true)));
        var own = await ItemAsync(Car(unidentified, identifiable: false));

        // Not identifiable, so the other agency cannot see the item, let alone the vehicle.
        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetPropertyItemByIdQuery(own)));

        // Nor can the entering agency share it while the vehicle is its own only.
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(Versioned(new UpdatePropertyItemDetailsCommand(own, Car(unidentified, identifiable: true)))));

        // A shared item names an identified vehicle; the vehicle cannot then lose its last identifier.
        var vehicle = await VehicleAsync();
        await ItemAsync(Car(vehicle));
        var lose = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, Accord(vin: null)))));
        Assert.Equal("vehicle.identity", lose.Code);
    }

    [Fact]
    public async Task AnotherAgency_LearnsNothingOfAVehicleItCannotSee()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(Car(vehicle));

        // However the vehicle came to be A's only (the guard above refuses the usual way), B reading the shared item
        // gets no vehicle id and no summary, in the item, the list and a rebuilt list.
        await using (var db = CreateDb())
        {
            await db.Vehicles.Where(v => v.Id == vehicle).ExecuteUpdateAsync(u => u.SetProperty(v => v.IsIdentified, false));
            await db.VehicleReadModels.Where(v => v.Id == vehicle).ExecuteUpdateAsync(u => u.SetProperty(v => v.IsIdentified, false));
        }

        ActAs(UserB, AgencyB);
        var seen = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.Null(seen.VehicleId);
        Assert.Null(seen.Vehicle);
        await Send(new RebuildReadModelsCommand());
        var row = Assert.Single((await Send(new GetPropertyItemsPageQuery())).Items, i => i.Id == item);
        Assert.Null(row.VehicleId);
        Assert.Null(row.Vehicle);

        // A's own reader still sees it.
        ActAs(UserA, AgencyA);
        Assert.Equal(vehicle, (await Send(new GetPropertyItemByIdQuery(item)))!.VehicleId);
    }

    [Fact]
    public async Task TheReportsCopy_TakesTheVehiclesIdentity_AtLinkAndRefresh_AndNoVinReachesTheOutboxOrAudit()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(Car(vehicle));
        var incident = await CreateIncidentAsync();
        var stolen = await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7");

        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, stolen, null));
        var copy = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
        Assert.Equal(PropertySerialStates.Known, copy.SerialNumberState);
        Assert.Equal(Vin, copy.SerialNumberAsMarked);
        Assert.Equal("HOND", copy.Make);
        Assert.Equal("Accord", copy.Model);
        Assert.Equal("SIL", copy.Color);

        // The vehicle corrected while the report is open; a refresh takes it as it is now.
        await Send(Versioned(new UpdateVehicleDetailsCommand(vehicle, Accord() with { Model = "Accord EX", PrimaryColorCode = "BLK" })));
        await Send(new RefreshReportPropertyCommand(entry));
        copy = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
        Assert.Equal("Accord EX", copy.Model);
        Assert.Equal("BLK", copy.Color);
        Assert.Equal(Vin, copy.SerialNumberAsMarked);

        await using var db = CreateDb();
        var outbox = await db.OutboxMessages.Select(o => o.Content).ToListAsync();
        Assert.All(outbox, p => Assert.DoesNotContain(Vin, p));
        var audit = await db.AuditLogReadModels.Select(a => a.Payload).ToListAsync();
        Assert.All(audit, p => Assert.DoesNotContain(Vin, p ?? string.Empty));
    }

    [Fact]
    public async Task TheMatcher_SkipsItemsThatNameAVehicle_AsCandidatesAndAsProbes()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var laptop = await ItemAsync(Laptop());
        var twin = await Send(new CreatePropertyItemCommand(Laptop(), [laptop]));
        Assert.Contains(twin.CrossReferences, c => c.PropertyItemId == laptop);

        // As if the twin named a vehicle while it still had a serial (no save can make one now).
        await using (var db = CreateDb())
        {
            await db.PropertyItems.Where(p => p.Id == twin.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.VehicleId, vehicle));
            await db.PropertyItemReadModels.Where(p => p.Id == twin.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.VehicleId, vehicle));
        }

        Assert.DoesNotContain(await Send(new FindPropertyMatchesQuery("C02XK1234")), c => c.PropertyItemId == twin.Id);
        Assert.DoesNotContain(await Send(new GetPropertyCrossReferencesQuery(laptop)) ?? [], c => c.PropertyItemId == twin.Id);
        Assert.Empty(await Send(new GetPropertyCrossReferencesQuery(twin.Id)) ?? []);
    }

    [Fact]
    public async Task ADeletedVehicle_KeepsItsLinkThroughASave_AndShowsAgainWhenRestored()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(Car(vehicle));
        // A vehicle an item names is no longer deleted (1.9 PR 4, D19); one deleted before that guard keeps the link.
        Assert.Equal("vehicle.in-use", (await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteVehicleCommand(vehicle)))).Code);
        await using (var deleting = CreateDb())
        {
            var tracked = await deleting.Vehicles.SingleAsync(v => v.Id == vehicle);
            tracked.SoftDelete(UserA);
            await deleting.SaveChangesAsync();
        }

        // The link is withheld (the vehicle is out of sight), and a save that leaves vehicleId out does not drop it.
        var read = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.Null(read.VehicleId);
        Assert.True(read.VehicleWithheld);
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null) with { Description = "Found burned out" })));
        await using (var db = CreateDb())
            Assert.Equal(vehicle, await db.PropertyItems.Where(p => p.Id == item).Select(p => p.VehicleId).SingleAsync());

        // A report's copy taken meanwhile falls back to the item's own fields.
        var incident = await CreateIncidentAsync();
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null));
        var copy = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
        Assert.Equal(PropertySerialStates.Unknown, copy.SerialNumberState);
        Assert.Null(copy.SerialNumberAsMarked);
        Assert.Null(copy.Make);
        Assert.False(copy.VehicleWithheld);
        Assert.Equal("Found burned out", copy.Description);

        await Send(new RestoreVehicleCommand(vehicle));
        var restored = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.Equal(vehicle, restored.VehicleId);
        Assert.False(restored.VehicleWithheld);
    }

    [Fact]
    public async Task RestoringASharedItem_WhoseVehicleLostItsLastIdentifierWhileItWasDeleted_IsRefused()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync(Accord(vin: null));
        var plate = await Send(new RecordVehiclePlateCommand(vehicle,
            new VehiclePlateInput("ABC1234", "TX", false, 2027, false, null, null, null, null, null)));
        var item = await ItemAsync(Car(vehicle));
        await Send(new SoftDeletePropertyItemCommand(item));

        // A deleted item does not hold the vehicle's identity, so the last plate can go.
        await Send(new RemoveVehiclePlateCommand(vehicle, plate.PlateId));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RestorePropertyItemCommand(item)));
        Assert.Equal(PropertyItemRules.UnsharedVehicleMessage, refused.Message);
        Assert.Null(await Send(new GetPropertyItemByIdQuery(item)));

        // The save gives the same refusal for the same state.
        var other = await ItemAsync(Car(vehicle, identifiable: false));
        var save = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new UpdatePropertyItemDetailsCommand(other, Car(vehicle)))));
        Assert.Equal(PropertyItemRules.UnsharedVehicleMessage, save.Message);

        // To a caller who cannot see the vehicle, the refusal says only that the item names a vehicle they cannot see:
        // another agency restoring the shared item, and the entering agency's reader without vehicle.read sharing one.
        ActAs(UserB, AgencyB);
        var byB = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RestorePropertyItemCommand(item)));
        Assert.Equal(PropertyItemRules.WithheldVehicleMessage, byB.Message);
        ActAs(UserA, AgencyA);
        ActWith(WithoutVehicleRead());
        var unread = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new UpdatePropertyItemDetailsCommand(other, Car(null)))));
        Assert.Equal(PropertyItemRules.WithheldVehicleMessage, unread.Message);
        ActWith(null);
        Assert.False((await Send(new GetPropertyItemByIdQuery(other)))!.IsIdentifiable);
    }

    [Fact]
    public async Task ASaveThatLeavesTheLinkAndTheSharingAlone_DoesNotWriteTheVehicle()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(Car(vehicle));
        async Task<byte[]> RowVersionAsync()
        {
            await using var db = CreateDb();
            return await db.Vehicles.Where(v => v.Id == vehicle).Select(v => v.RowVersion).SingleAsync();
        }
        var before = await RowVersionAsync();

        var none = await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(vehicle))));
        Assert.Empty(none.ChangedFields);
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(vehicle) with { Description = "Keys were in it" })));
        Assert.Equal(before, await RowVersionAsync());

        // Naming it afresh (here: unnamed, then named again) holds it, which moves its token.
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null))));
        Assert.Equal(before, await RowVersionAsync());
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(vehicle))));
        Assert.NotEqual(before, await RowVersionAsync());
    }

    [Fact]
    public async Task AReaderWhoCannotSeeTheVehicle_IsToldItIsWithheld_AndCanChangeOnlyWhatTheLinkDoesNotGovern()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var another = await VehicleAsync(Accord("1G1ZT53826F109149"));
        var item = await ItemAsync(Car(vehicle));

        ActWith(WithoutVehicleRead());
        var read = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.True(read.VehicleWithheld);
        Assert.Null(read.VehicleId);
        Assert.True(Assert.Single((await Send(new GetPropertyItemsPageQuery())).Items, i => i.Id == item).VehicleWithheld);

        foreach (var change in new[]
        {
            Car(null) with { PropertyDescriptionCode = "05" },
            Car(null) with { SerialNumberState = PropertySerialStates.None },
            Car(null) with { VehicleId = another },
        })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new UpdatePropertyItemDetailsCommand(item, change))));
            Assert.Equal(PropertyItemRules.WithheldVehicleMessage, refused.Message);
        }
        // A make, model or number is refused the same way, by the save, with no word of the vehicle.
        foreach (var change in new[]
        {
            Car(null) with { Make = "Honda" },
            Car(null) with { OwnerAppliedNumber = "TX44" },
            Car(null) with { SerialNumberState = PropertySerialStates.Known, SerialNumber = Vin },
        })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new UpdatePropertyItemDetailsCommand(item, change))));
            Assert.Equal(PropertyItemRules.WithheldVehicleMessage, refused.Message);
            Assert.DoesNotContain(Vin, refused.Message);
        }

        // Everything else saves, and the link stays.
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null) with { Color = "Silver", Size = "Full size", Description = "Keys left in it" })));
        ActWith(null);
        var kept = (await Send(new GetPropertyItemByIdQuery(item)))!;
        Assert.Equal(vehicle, kept.VehicleId);
        Assert.Equal("Silver", kept.Color);
        Assert.False(kept.VehicleWithheld);
    }

    [Fact]
    public async Task AStaleSave_ByAReaderWhoCannotSeeTheVehicle_IsAVersionConflict_NotARefusalAboutTheLink()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(Car(vehicle));

        ActWith(WithoutVehicleRead());
        var stale = (await Send(new GetPropertyItemByIdQuery(item)))!.Version;
        // Someone changes the item meanwhile, so the reader's version is old.
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null) with { Color = "Silver" })));

        // The reader's stale body also changes a field the link governs: the save is refused as stale, before the
        // body is checked against the stored item, so the screen offers the reload rather than a refusal it cannot act on.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(null) with { Make = "Honda" }, stale))));
    }

    [Fact]
    public async Task TheReportsCopy_WithholdsTheVehiclesNumbersAndNames_FromAReaderWithoutVehicleRead()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync(Accord() with { OwnerAppliedNumber = "TX-44" });
        var item = await ItemAsync(Car(vehicle));
        var laptop = await ItemAsync(Laptop() with { Color = "Silver" });
        var incident = await CreateIncidentAsync();
        var stolen = await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7");
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, stolen, null));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, stolen, null));

        var seen = (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!.Single(p => p.PropertyItemId == item);
        Assert.False(seen.VehicleWithheld);
        Assert.Equal(Vin, seen.SerialNumberAsMarked);
        Assert.Equal("TX-44", seen.OwnerAppliedNumberAsMarked);
        Assert.Equal("HOND", seen.Make);
        Assert.Equal("SIL", seen.Color);

        ActWith(WithoutVehicleRead());
        var property = (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!;
        var withheld = property.Single(p => p.PropertyItemId == item);
        Assert.True(withheld.VehicleWithheld);
        Assert.Equal(PropertySerialStates.Unknown, withheld.SerialNumberState);
        Assert.Null(withheld.SerialNumberAsMarked);
        Assert.Null(withheld.OwnerAppliedNumberAsMarked);
        Assert.Null(withheld.Make);
        Assert.Null(withheld.Model);
        Assert.Null(withheld.Color);
        // An item's own serial is the property index's, not the vehicle's: still shown.
        var own = property.Single(p => p.PropertyItemId == laptop);
        Assert.False(own.VehicleWithheld);
        Assert.Equal("C02XK1234", own.SerialNumberAsMarked);
        Assert.Equal("Silver", own.Color);
    }

    [Fact]
    public async Task ASaveNamingAVehicle_AndARemovalOfItsLastIdentifier_AtTheSameMoment_Conflict()
    {
        ActAs(UserA, AgencyA);
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(Car(null));
        Guid modifiedBy, contentVersion;
        await using (var db = CreateDb())
        {
            var before = await db.Vehicles.SingleAsync(v => v.Id == vehicle);
            (modifiedBy, contentVersion) = (before.ModifiedBy ?? before.CreatedBy, before.ContentVersion);
        }

        // The vehicle's save has read the vehicle and passed its guard (no item named it yet), but not committed.
        await using var vehicleSave = CreateDb();
        var loaded = await vehicleSave.Vehicles.Include(v => v.Plates).SingleAsync(v => v.Id == vehicle);
        loaded.UpdateDetails(new VehicleDetails { VinState = VehicleVinStates.Unknown, MakeCode = "HOND", Model = "Accord" },
            new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA), DateTime.UtcNow.Date);
        Assert.False(loaded.IsIdentified);

        // Meanwhile a shared item names the vehicle; its save moves the vehicle's concurrency token.
        ActAs(UserB, AgencyB);
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, Car(vehicle))));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => vehicleSave.SaveChangesAsync());

        // The touch changed nothing else of the vehicle: who changed it last, its content version, its VIN.
        await using var after = CreateDb();
        var stored = await after.Vehicles.SingleAsync(v => v.Id == vehicle);
        Assert.Equal(modifiedBy, stored.ModifiedBy ?? stored.CreatedBy);
        Assert.Equal(contentVersion, stored.ContentVersion);
        Assert.Equal(Vin, stored.Vin);
    }
}
