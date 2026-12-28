using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Driver licence scan to prefill (roadmap 2.1) through the real pipeline: the scan maps to the
/// agency's own picklist rows, a name created from it still goes through the duplicate check on
/// create, and the card's address is added to the name from the location index.
/// </summary>
public sealed class DriversLicenseScanFlowTests : MasterIndexHarness
{
    private const string Lf = "\n";

    /// <summary>A version 10 Texas licence for an invented person, as a wedge scanner types it.</summary>
    private static string Scan(string number = "41872256", string last = "SAMPLE", string street = "123 MAIN ST") =>
        "@" + Lf + "\u001e" + "\r" + "ANSI 636015100001DL00310240"
        + "DLDAQ" + number + Lf + "DCS" + last + Lf + "DACJOHN" + Lf + "DADQUINCY" + Lf
        + "DBB01311990" + Lf + "DBA04152030" + Lf + "DBD04152022" + Lf + "DBC1" + Lf + "DAYBRO" + Lf
        + "DAZBLK" + Lf + "DAU070 IN" + Lf + "DAG" + street + Lf + "DAIAUSTIN" + Lf + "DAJTX" + Lf
        + "DAK787011234  " + Lf + "DCGUSA" + Lf + "DDEN" + Lf + "DDFN" + Lf + "DDGN" + "\r";

    private async Task<Guid> SeedStateAsync(string code, string label)
    {
        await using var db = CreateDb();
        var item = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.State, code, label, 1);
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private static CreateNameCommand FromScan(DriversLicenseScanDto s) =>
        new(NameTypes.Person, s.LastName!, s.FirstName, s.MiddleName, s.SexId, s.RaceId, s.DateOfBirth,
            s.DriversLicenseNumber, s.DriversLicenseStateId, s.HeightInches, s.WeightLbs, s.HairColorId,
            s.EyeColorId, s.SuffixId, null, null, null, null, false, null);

    [Fact]
    public async Task Scan_MapsToTheAgencysOwnPicklistRows()
    {
        var male = await RoleAsync(PicklistTypes.Sex, "M");
        var brown = await RoleAsync(PicklistTypes.EyeColor, "BRO");
        var black = await RoleAsync(PicklistTypes.HairColor, "BLK");
        var texas = await SeedStateAsync("TX", "Texas");

        var scan = await Send(new ReadDriversLicenseScanQuery(Scan()));

        Assert.True(scan.Success, scan.Error);
        Assert.Equal(("SAMPLE", "JOHN", "QUINCY"), (scan.LastName, scan.FirstName, scan.MiddleName));
        Assert.Equal(new DateTime(1990, 1, 31), scan.DateOfBirth);
        Assert.Equal(male, scan.SexId);
        Assert.Equal(brown, scan.EyeColorId);
        Assert.Equal(black, scan.HairColorId);
        Assert.Equal(texas, scan.DriversLicenseStateId);
        Assert.Equal("41872256", scan.DriversLicenseNumber);
        Assert.Equal(70, scan.HeightInches);
        Assert.Equal(texas, scan.Address!.StateId);
    }

    [Fact]
    public async Task AnotherAgencysPicklist_IsNotUsed()
    {
        await RoleAsync(PicklistTypes.Sex, "M"); // agency A's rows

        ActAs(UserB, AgencyB);
        var scan = await Send(new ReadDriversLicenseScanQuery(Scan()));

        Assert.True(scan.Success);
        Assert.Null(scan.SexId);
        Assert.Contains("M is not an active choice", Assert.Single(scan.Fields, f => f.Label == "Sex").Note);
    }

    [Fact]
    public async Task UnusableScan_ComesBackAsAReason_NotAnError()
    {
        var scan = await Send(new ReadDriversLicenseScanQuery("not a barcode at all"));

        Assert.False(scan.Success);
        Assert.Equal(AamvaBarcodeParser.NotALicenseMessage, scan.Error);
    }

    [Fact]
    public async Task NameCreatedFromAScan_StillGoesThroughTheDuplicateCheck()
    {
        await RoleAsync(PicklistTypes.Sex, "M");
        await SeedStateAsync("TX", "Texas");
        var first = await Send(FromScan(await Send(new ReadDriversLicenseScanQuery(Scan()))));

        // The same card scanned again for a new record: the same licence, state and name block.
        var again = await Send(new ReadDriversLicenseScanQuery(Scan()));
        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(FromScan(again)));

        Assert.True(refused.IsBlocked);
        Assert.Equal(first.RecordNumber, Assert.Single(refused.Matches).Candidate.RecordNumber);
    }

    [Fact]
    public async Task LicenceAddress_IsAddedFromTheLocationIndex_AsOfTheIssueDate_WithNoType()
    {
        var texas = await SeedStateAsync("TX", "Texas");
        var nameId = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(nameId));

        var result = await Send(new AddLicenseAddressToNameCommand(
            nameId, "123 Main St", "Apt 4", "Austin", texas, "78701-1234", null, new DateTime(2022, 4, 15)));

        Assert.True(result.LocationCreated);
        await using var db = CreateDb();
        var location = await db.Locations.SingleAsync(l => l.RecordNumber == result.LocationRecordNumber);
        Assert.Equal(("123", "Austin", "Apt 4", "78701-1234", texas), (location.StreetNumber, location.City, location.AptSuite, location.Zip, location.StateId));
        var name = await db.Names.Include(n => n.Addresses).SingleAsync(n => n.Id == nameId);
        var address = Assert.Single(name.Addresses);
        Assert.Equal(result.AddressId, address.Id);
        Assert.Equal(location.Id, address.LocationId);
        Assert.Null(address.AddressTypeId);
        Assert.Equal(new DateTime(2022, 4, 15), address.FromDate);
        Assert.Null(address.ToDate);
    }

    [Fact]
    public async Task LicenceAddress_AlreadyInTheIndex_IsReused()
    {
        var first = await CreateNameAsync("Sample", "John");
        var second = await CreateNameAsync("Sample", "Jane");
        await Send(new AcquireNameLockCommand(first));
        await Send(new AcquireNameLockCommand(second));

        var a = await Send(new AddLicenseAddressToNameCommand(first, "123 Main St", null, "Austin", null, "78701", null, null));
        var b = await Send(new AddLicenseAddressToNameCommand(second, "123  MAIN ST", null, "AUSTIN", null, "78701-1234", null, null));
        var elsewhere = await Send(new AddLicenseAddressToNameCommand(second, "125 Main St", null, "Austin", null, "78701", null, null));

        Assert.True(a.LocationCreated);
        Assert.False(b.LocationCreated);
        Assert.Equal(a.LocationRecordNumber, b.LocationRecordNumber);
        Assert.True(elsewhere.LocationCreated);
        await using var db = CreateDb();
        Assert.Equal(2, await db.Locations.CountAsync());
    }

    [Fact]
    public async Task LicenceAddress_IsFoundInTheIndex_HoweverItWasWritten_AndNeverWhereSomethingDiffers()
    {
        // Roadmap 1.12, D12: the location matcher's strong rule, with nobody to ask.
        var name = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(name));
        var street = await RoleAsync(PicklistTypes.StreetType, "St");
        async Task<bool> AddsAsync(string line, string? unit, string city, string? zip) =>
            (await Send(new AddLicenseAddressToNameCommand(name, line, unit, city, null, zip, null, null))).LocationCreated;

        await Send(new CreateLocationCommand("Main", "Austin", "123", StreetTypeId: street, Zip: "78701", AptSuite: "Apt 4"));
        Assert.False(await AddsAsync("123 MAIN STREET", "#4", "AUSTIN", "78701-1234"));
        Assert.False(await AddsAsync("123 Main St.", "4", "Austin", null));

        // A place of another kind, another unit, another ZIP code, and the city that another town's name stands for.
        await Send(new CreateLocationCommand("Elm St", "Austin", "9", Kind: LocationKinds.NamedPlace, PlaceNames: ["The Annex"]));
        Assert.True(await AddsAsync("9 Elm St", null, "Austin", null));
        Assert.True(await AddsAsync("123 Main St", null, "Austin", "78701"));
        Assert.True(await AddsAsync("123 Main St", "Ste 4", "Austin", "78701"));
        Assert.True(await AddsAsync("123 Main St", "Apt 4", "Austin", "78745"));
        Assert.True(await AddsAsync("123 Main St", "Apt 4", "Rollingwood", "78701"));

        // A deleted location is nobody's address, though this user could restore it.
        await using (var db = CreateDb())
        {
            var gone = await db.Locations.Where(l => l.Zip == "78745").Select(l => l.Id).SingleAsync();
            await Send(new SoftDeleteLocationCommand(gone));
        }
        Assert.True(await AddsAsync("123 Main St", "Apt 4", "Austin", "78745"));
    }

    [Fact]
    public async Task LicenceAddress_IsRefused_WhileAnotherUserHoldsTheNamesLock()
    {
        var nameId = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(nameId));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<DomainException>(() => Send(
            new AddLicenseAddressToNameCommand(nameId, "123 Main St", null, "Austin", null, null, null, null)));

        await using var db = CreateDb();
        Assert.Equal(0, await db.Locations.CountAsync());
    }

    /// <summary>1.25 PR 12b: the card's capitals are put into ordinary case by the handler, so every caller's address is
    /// cased alike, not only the page's.</summary>
    [Fact]
    public async Task LicenceAddress_InTheCardsCapitals_IsStoredInOrdinaryCase()
    {
        var texas = await SeedStateAsync("TX", "Texas");
        var nameId = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(nameId));

        var result = await Send(new AddLicenseAddressToNameCommand(nameId, "123 MAIN ST", "APT 4", "AUSTIN", texas, "78701", null, null));

        await using var db = CreateDb();
        var location = await db.Locations.SingleAsync(l => l.RecordNumber == result.LocationRecordNumber);
        // With no street-type picklist seeded, the type stays in the street name, cased with it.
        Assert.Equal(("123", "Main St", "Austin", "Apt 4"), (location.StreetNumber, location.StreetAddress, location.City, location.AptSuite));

        // A line already in mixed case is someone's typing, kept as typed ("Apt 4B", "DeSoto"), not cased again.
        var typed = await Send(new AddLicenseAddressToNameCommand(nameId, "456 Elm St", "Apt 4B", "DeSoto", texas, "75115", null, null));
        var typedLocation = await db.Locations.SingleAsync(l => l.RecordNumber == typed.LocationRecordNumber);
        Assert.Equal(("456", "Elm St", "DeSoto", "Apt 4B"),
            (typedLocation.StreetNumber, typedLocation.StreetAddress, typedLocation.City, typedLocation.AptSuite));
    }

    /// <summary>1.25 PR 12b: the state and country are the agency's own active picklist items, as the scan maps the card's
    /// codes; they were taken from the client unchecked.</summary>
    [Fact]
    public async Task LicenceAddress_WithAStateOrCountryNotTheAgencysChoice_IsRefused()
    {
        var nameId = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(nameId));
        Guid theirs;
        await using (var seed = CreateDb())
        {
            var item = new PicklistItem(JurisdictionId, AgencyB, PicklistTypes.State, "OK", "Oklahoma", 1);
            seed.PicklistItems.Add(item);
            await seed.SaveChangesAsync();
            theirs = item.Id;
        }

        foreach (var (command, field) in new[]
                 {
                     (new AddLicenseAddressToNameCommand(nameId, "123 Main St", null, "Austin", theirs, null, null, null), "state"),
                     (new AddLicenseAddressToNameCommand(nameId, "123 Main St", null, "Austin", Guid.NewGuid(), null, null, null), "state"),
                     (new AddLicenseAddressToNameCommand(nameId, "123 Main St", null, "Austin", null, null, Guid.NewGuid(), null), "country"),
                 })
            Assert.Contains(field, (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(command))).Message);

        await using var db = CreateDb();
        Assert.Equal(0, await db.Locations.CountAsync());
    }

    [Fact]
    public async Task LicenceAddress_WithAFutureIssueDate_IsRefused()
    {
        var nameId = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(nameId));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(
            new AddLicenseAddressToNameCommand(nameId, "123 Main St", null, "Austin", null, null, null, DateTime.UtcNow.AddDays(3))));
    }
}
