using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The kinds of location and their fields (roadmap 1.12 PR 2) through the real pipeline: saved, read back from the read model,
/// changed by a full save, and left alone by the older form's save (D9); and what an agency may ask of a location (D2).
/// </summary>
public sealed class LocationKindsFlowTests : MasterIndexHarness
{
    private async Task<Guid> PicklistAsync(string type, string value, string label)
    {
        var item = new PicklistItem(JurisdictionId, AgencyA, type, value, label, 1);
        await using var db = CreateDb();
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task SetRequiredAsync(string value, Guid? agencyId = null)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId ?? AgencyA, ConfigurationKeys.LocationRequiredFields, value));
        await db.SaveChangesAsync();
    }

    private async Task<LocationDto> CreateAsync(CreateLocationCommand command)
    {
        var number = await Send(command);
        await using var db = CreateDb();
        var id = await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
        return await ReadAsync(id);
    }

    private async Task<LocationDto> ReadAsync(Guid id) => (await Send(new GetLocationByIdQuery(id)))!;

    [Fact]
    public async Task Each_kind_is_saved_and_read_back_with_all_its_fields()
    {
        var street = await PicklistAsync(PicklistTypes.StreetType, "ST", "St");
        var avenue = await PicklistAsync(PicklistTypes.StreetType, "AVE", "Ave");
        var texas = await PicklistAsync(PicklistTypes.State, "TX", "Texas");

        var address = await CreateAsync(new CreateLocationCommand("K", "Plano", "1520", StreetTypeId: avenue, Kind: LocationKinds.Address,
            AptSuite: "400", UnitType: "ste", County: "Collin", PremiseTypeCode: "05", Floors: 3, PlaceNames: ["City Hall", "The Annex"]));
        Assert.Equal((LocationKinds.Address, "1520 K Ave", "STE", "400", "Collin", "05", 3),
            (address.Kind, address.StreetLine, address.UnitType, address.AptSuite, address.County, address.PremiseTypeCode, address.Floors));
        Assert.Equal(["City Hall", "The Annex"], address.PlaceNames);
        Assert.Equal("City Hall", address.CommonPlaceName);
        Assert.Equal(LocationVerificationStatuses.Unverified, address.VerificationStatus);

        // Its one line is written by the server, whatever the caller sent.
        var corner = await CreateAsync(new CreateLocationCommand("15th", "Plano", StreetTypeId: street, StateId: texas, Zip: "75074",
            Address: "nowhere", Kind: LocationKinds.Intersection, CrossStreetName: "K", CrossStreetTypeId: avenue));
        Assert.Equal((LocationKinds.Intersection, "15th St & K Ave", "15th St & K Ave, Plano, TX 75074", "K", avenue),
            (corner.Kind, corner.StreetLine, corner.Address, corner.CrossStreetName, corner.CrossStreetTypeId));

        var park = await CreateAsync(new CreateLocationCommand("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Haggard Park", "Old City Park"]));
        Assert.Equal((LocationKinds.NamedPlace, "", "Haggard Park"), (park.Kind, park.StreetAddress, park.StreetLine));
        Assert.Equal(["Haggard Park", "Old City Park"], park.PlaceNames);

        var field = await CreateAsync(new CreateLocationCommand("", "", Kind: LocationKinds.DescribedPlace,
            PlaceDescription: "Behind the grain elevator", Coordinates: "33.01, -96.69"));
        Assert.Equal((LocationKinds.DescribedPlace, "Behind the grain elevator"), (field.Kind, field.PlaceDescription));

        var point = await CreateAsync(new CreateLocationCommand("", "", Kind: LocationKinds.CoordinatesOnly,
            Latitude: 33.0198, Longitude: -96.6989, CoordinateSource: "gps", CoordinateAccuracyMeters: 12));
        Assert.Equal((LocationKinds.CoordinatesOnly, "33.0198,-96.6989", "33.0198,-96.6989"), (point.Kind, point.StreetLine, point.Coordinates));
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, 12, null, false),
            (point.Latitude, point.Longitude, point.CoordinateSource, point.CoordinateAccuracyMeters, point.GeocodeQuality, point.CoordinatesUnreadable));

        // The list and a rebuild of the read models give the same.
        await Send(new RebuildReadModelsCommand());
        var listed = (await Send(new GetLocationsPageQuery())).Items;
        foreach (var one in new[] { address, corner, park, field, point })
        {
            var row = Assert.Single(listed, l => l.Id == one.Id);
            Assert.Equal((one.Kind, one.StreetLine, one.CrossStreetName, one.PlaceDescription, one.County, one.UnitType, one.Floors, one.PremiseTypeCode),
                (row.Kind, row.StreetLine, row.CrossStreetName, row.PlaceDescription, row.County, row.UnitType, row.Floors, row.PremiseTypeCode));
            Assert.Equal((one.Latitude, one.Longitude, one.CoordinateSource, one.CoordinateAccuracyMeters), (row.Latitude, row.Longitude, row.CoordinateSource, row.CoordinateAccuracyMeters));
            Assert.Equal(one.PlaceNames, row.PlaceNames);
        }
    }

    [Fact]
    public async Task A_kind_that_lacks_what_it_needs_is_refused_with_the_field()
    {
        var noCross = await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateLocationCommand("15th", "Plano", Kind: LocationKinds.Intersection)));
        Assert.Equal("CrossStreetName", Assert.Single(noCross.Errors).PropertyName);
        var noPoint = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new CreateLocationCommand("", "", Coordinates: "95,10", Kind: LocationKinds.CoordinatesOnly)));
        Assert.Equal("Coordinates", Assert.Single(noPoint.Errors).PropertyName);
        // A caller that names no kind makes a street address, as before.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateLocationCommand("", "Plano")));

        await using var db = CreateDb();
        Assert.Empty(await db.Locations.ToListAsync());
    }

    [Fact]
    public async Task A_full_save_replaces_every_field_and_the_older_forms_save_keeps_those_it_does_not_know()
    {
        var made = await CreateAsync(new CreateLocationCommand("K", "Plano", "1520", Kind: LocationKinds.Address, County: "Collin", Floors: 3,
            PlaceNames: ["City Hall", "The Annex", "Building C"]));

        await Send(Versioned(new UpdateLocationDetailsCommand(made.Id, "K", "Plano", "1522", CommonPlaceName: "Municipal Center")));
        var classic = await ReadAsync(made.Id);
        Assert.Equal(("1522", "Collin", 3), (classic.StreetNumber, classic.County, classic.Floors));
        Assert.Equal(["Municipal Center", "The Annex", "Building C"], classic.PlaceNames);
        Assert.NotEqual(made.Version, classic.Version);

        await Send(Versioned(new SaveLocationCommand(made.Id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: ["The Annex"])));
        var saved = await ReadAsync(made.Id);
        Assert.Equal((LocationKinds.NamedPlace, "", null, null, null), (saved.Kind, saved.StreetAddress, saved.StreetNumber, saved.County, saved.Floors));
        Assert.Equal(["The Annex"], saved.PlaceNames);
        await using var db = CreateDb();
        Assert.Equal("The Annex", Assert.Single(await db.LocationPlaceNames.Where(n => n.LocationId == made.Id).ToListAsync()).Name);

        // It is no street address any more, so the older form may not write over it.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateLocationDetailsCommand(made.Id, "K", "Plano"))));
        Assert.Equal("location.kind-not-address", refused.Code);
    }

    [Fact]
    public async Task A_change_to_the_other_names_alone_moves_the_version_and_a_save_from_the_older_one_is_refused()
    {
        var made = await CreateAsync(new CreateLocationCommand("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Haggard Park"]));
        var stale = Versioned(new SaveLocationCommand(made.Id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: ["Haggard Park"]));

        await Send(Versioned(new SaveLocationCommand(made.Id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: ["Haggard Park", "Old City Park"])));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(stale));
        Assert.Equal(["Haggard Park", "Old City Park"], (await ReadAsync(made.Id)).PlaceNames);

        // A save without a version is refused, and so is one over somebody else's lock.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SaveLocationCommand(made.Id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: ["X"])));
        ActAs(UserB, AgencyB);
        await Send(new AcquireLocationLockCommand(made.Id));
        ActAs(UserA, AgencyA);
        Assert.Equal("record.lock.ownership", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(Versioned(new SaveLocationCommand(made.Id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: ["X"]))))).Code);
    }

    [Fact]
    public async Task Names_are_reordered_added_and_taken_away_in_one_save()
    {
        var made = await CreateAsync(new CreateLocationCommand("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["A", "B", "C"]));

        await Send(Versioned(new SaveLocationCommand(made.Id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: ["C", "B", "A", "D"])));
        Assert.Equal(["C", "B", "A", "D"], (await ReadAsync(made.Id)).PlaceNames);
        await Send(Versioned(new SaveLocationCommand(made.Id, LocationKinds.NamedPlace, City: "Plano", PlaceNames: ["B"])));
        Assert.Equal(["B"], (await ReadAsync(made.Id)).PlaceNames);
    }

    // ---- What an agency asks for (D2) ----

    [Fact]
    public async Task What_the_agency_requires_is_asked_of_a_create_that_says_its_kind_and_of_no_other()
    {
        await SetRequiredAsync("Zip,County,Coordinates");

        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateLocationCommand("K", "Plano", "1520", Kind: LocationKinds.Address)));
        Assert.Equal(["County", "Latitude", "Zip"], refused.Errors.Select(e => e.PropertyName).Order());
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new CreateLocationCommand("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Haggard Park"], Zip: "75074", County: "Collin", Coordinates: "there")));

        await Send(new CreateLocationCommand("K", "Plano", "1520", Zip: "75074", County: "Collin", Coordinates: "33.0198, -96.6989", Kind: LocationKinds.Address));
        // The older form shows neither the county nor the setting; a point has nothing else to give.
        await Send(new CreateLocationCommand("L", "Plano", "1520"));
        await Send(new CreateLocationCommand("", "", Coordinates: "33.0198, -96.6989", Kind: LocationKinds.CoordinatesOnly));

        // The other agency of the region has not asked.
        ActAs(UserB, AgencyB);
        await Send(new CreateLocationCommand("M", "Plano", "1520", Kind: LocationKinds.Address));
    }

    [Fact]
    public async Task A_save_is_asked_for_it_only_when_it_says_where_the_location_is()
    {
        var made = await CreateAsync(new CreateLocationCommand("K", "Plano", "1520"));
        await SetRequiredAsync("Zip,Coordinates");
        SaveLocationCommand Save(string number = "1520", string? zip = null, (double Lat, double Lng)? point = null, string? coordinates = null, string? comments = null) =>
            Versioned(new SaveLocationCommand(made.Id, LocationKinds.Address, "K", "Plano", number, Zip: zip, Coordinates: coordinates, Comments: comments,
                Latitude: point?.Lat, Longitude: point?.Lng));

        // A name or a comment on a location recorded before the agency asked.
        await Send(Save(comments: "Dog in the yard"));
        // The older form, which cannot be told what is missing.
        await Send(Versioned(new UpdateLocationDetailsCommand(made.Id, "K", "Plano", "1521")));

        var moved = await Assert.ThrowsAsync<ValidationException>(() => Send(Save(number: "1522")));
        Assert.Equal(["Latitude", "Zip"], moved.Errors.Select(e => e.PropertyName).Order());
        Assert.Equal("1521", (await ReadAsync(made.Id)).StreetNumber);

        // A new point only: the ZIP code is not asked for with it, and the point may not be taken away again.
        await Send(Save(number: "1521", point: (33.0198, -96.6989)));
        var taken = await Assert.ThrowsAsync<ValidationException>(() => Send(Save(number: "1521")));
        Assert.Equal("Latitude", Assert.Single(taken.Errors).PropertyName);
        await Send(Save(number: "1522", zip: "75074", point: (33.0198, -96.6989)));
        Assert.Equal(("1522", "75074"), ((await ReadAsync(made.Id)).StreetNumber, (await ReadAsync(made.Id)).Zip));
    }

    /// <summary>D10: with the kind, the text is not read. A point given in it alone is refused, never lost, and never clears the one there is.</summary>
    [Theory]
    [InlineData("33.0198,-96.6989")]
    [InlineData("32.7767, -96.797")]
    [InlineData("by the bridge")]
    public async Task A_full_save_refuses_a_point_given_as_text_alone(string text)
    {
        var made = await CreateAsync(new CreateLocationCommand("K", "Plano", "1520", Coordinates: "33.0198, -96.6989"));

        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(Versioned(new SaveLocationCommand(made.Id, LocationKinds.Address, "K", "Plano", "1520", Coordinates: text))));

        Assert.Equal("Coordinates", Assert.Single(refused.Errors).PropertyName);
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Unspecified),
            ((await ReadAsync(made.Id)) is var read ? read.Latitude : null, read.Longitude, read.CoordinateSource));
        // Beside the numbers it says nothing.
        await Send(Versioned(new SaveLocationCommand(made.Id, LocationKinds.Address, "K", "Plano", "1520", Coordinates: text, Latitude: 32.7767, Longitude: -96.797)));
        Assert.Equal("32.7767,-96.797", (await ReadAsync(made.Id)).Coordinates);
    }

    /// <summary>A licence's address is a street address, so the scan never picks an intersection that begins with the same street.</summary>
    [Fact]
    public async Task A_licence_scan_makes_its_own_address_beside_an_intersection_of_the_same_street()
    {
        var corner = await CreateAsync(new CreateLocationCommand("Main St", "Austin", Kind: LocationKinds.Intersection, CrossStreetName: "Elm St"));
        var place = await CreateAsync(new CreateLocationCommand("Main St", "Austin", "123", Kind: LocationKinds.NamedPlace, PlaceNames: ["The mill"]));
        var nameId = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(nameId));

        var street = await Send(new AddLicenseAddressToNameCommand(nameId, "Main St", null, "Austin", null, null, null, null));
        var number = await Send(new AddLicenseAddressToNameCommand(nameId, "123 Main St", null, "Austin", null, null, null, null));

        Assert.True(street.LocationCreated);
        Assert.True(number.LocationCreated);
        Assert.DoesNotContain(street.LocationRecordNumber, new[] { corner.RecordNumber, place.RecordNumber });
        Assert.DoesNotContain(number.LocationRecordNumber, new[] { corner.RecordNumber, place.RecordNumber });
    }
}
