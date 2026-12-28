using System.Reflection;
using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The kinds of location and the fields they brought (roadmap 1.12 PR 2): what each kind needs and refuses (D2, D3), the list of
/// names (D6), and what a change does to a person's confirmation (D8).
/// </summary>
public sealed class LocationKindTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly TestModificationContext Context = new(Guid.NewGuid(), false);

    private static readonly LocationContent Address = new() { StreetNumber = "1520", StreetAddress = "K", City = "Plano" };
    private static readonly LocationContent Intersection = new()
    {
        Kind = LocationKinds.Intersection, StreetAddress = "15th", CrossStreetName = "K", City = "Plano",
    };
    private static readonly LocationContent Named = new() { Kind = LocationKinds.NamedPlace, PlaceNames = ["Haggard Park"], City = "Plano" };
    private static readonly LocationContent Described = new()
    {
        Kind = LocationKinds.DescribedPlace, PlaceDescription = "Behind the grain elevator", City = "Plano",
    };
    private static readonly LocationContent Point = new() { Kind = LocationKinds.CoordinatesOnly, Latitude = 33.0198, Longitude = -96.6989 };

    private static Location Create(LocationContent content) => new LocationFactory().Create(Jurisdiction, content);

    private static string[] Fields(LocationContent content) => [.. LocationRules.Check(content).Select(p => p.Field).Distinct()];

    public static TheoryData<string> Kinds => [.. LocationKinds.All];

    private static LocationContent Valid(string kind) => kind switch
    {
        LocationKinds.Address => Address,
        LocationKinds.Intersection => Intersection,
        LocationKinds.NamedPlace => Named,
        LocationKinds.DescribedPlace => Described,
        _ => Point,
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void The_factory_makes_each_kind(string kind)
    {
        var location = Create(Valid(kind));

        Assert.Equal(kind, location.Kind);
        Assert.Equal(Jurisdiction, location.JurisdictionId);
        Assert.Equal(LocationVerificationStatuses.Unverified, location.VerificationStatus);
        var created = Assert.IsType<LocationCreatedDomainEvent>(Assert.Single(location.DomainEvents));
        Assert.Equal(kind, created.Kind);
        // The street and the city are columns no row may leave null (D2), so a kind without them has them empty.
        Assert.NotNull(location.StreetAddress);
        Assert.NotNull(location.City);
    }

    [Fact]
    public void The_locations_it_was_said_to_differ_from_are_kept_with_the_create_or_the_save()
    {
        Guid[] others = [Guid.NewGuid(), Guid.NewGuid()];
        var location = Create(Address);
        location.ConfirmDifferentFrom([]);
        var before = Assert.IsType<LocationCreatedDomainEvent>(Assert.Single(location.DomainEvents));
        Assert.Null(before.ConfirmedDifferentFrom);

        var version = location.Version;
        location.ConfirmDifferentFrom(others);
        // One change still: the same event, completed.
        var created = Assert.IsType<LocationCreatedDomainEvent>(Assert.Single(location.DomainEvents));
        Assert.Equal((before.EventId, version), (created.EventId, location.Version));
        Assert.Equal(others, created.ConfirmedDifferentFrom);

        location.ClearDomainEvents();
        // Nothing is said of a location that nobody is saving.
        Assert.Throws<InvalidOperationException>(() => location.ConfirmDifferentFrom(others));
        location.Save(Address with { StreetNumber = "1522" }, Context);
        location.ConfirmDifferentFrom(others);
        Assert.Equal(others, Assert.IsType<LocationDetailsUpdatedDomainEvent>(location.DomainEvents.Last()).ConfirmedDifferentFrom);

        location.ClearDomainEvents();
        location.SoftDelete(Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => location.ConfirmDifferentFrom(others));
    }

    [Fact]
    public void A_location_is_made_by_the_factory_only() =>
        Assert.Empty(typeof(Location).GetConstructors(BindingFlags.Public | BindingFlags.Instance));

    [Fact]
    public void What_each_kind_needs_is_refused_by_field_when_it_is_missing()
    {
        Assert.Equal(["StreetAddress", "City"], Fields(new LocationContent()));
        Assert.Equal(["StreetAddress", "CrossStreetName", "City"], Fields(new LocationContent { Kind = LocationKinds.Intersection }));
        Assert.Equal(["PlaceNames", "City"], Fields(new LocationContent { Kind = LocationKinds.NamedPlace }));
        Assert.Equal(["PlaceDescription", "City"], Fields(new LocationContent { Kind = LocationKinds.DescribedPlace }));
        Assert.Equal(["Latitude"], Fields(new LocationContent { Kind = LocationKinds.CoordinatesOnly }));
        Assert.Equal(["Kind"], Fields(new LocationContent { Kind = "Corner" }));
        // Spaces are nothing.
        Assert.Equal(["StreetAddress", "City"], Fields(new LocationContent { StreetAddress = "  ", City = " " }));
        Assert.Equal(["PlaceNames"], Fields(Named with { PlaceNames = ["  "] }));
    }

    [Fact]
    public void What_a_kind_cannot_have_is_refused()
    {
        Assert.Equal(["StreetNumber"], Fields(Intersection with { StreetNumber = "100" }));
        Assert.Equal(["AptSuite"], Fields(Intersection with { AptSuite = "4B" }));
        Assert.Equal(["UnitType"], Fields(Intersection with { UnitType = "APT" }));
        foreach (var other in new[] { Address, Named, Described, Point })
        {
            Assert.Equal(["CrossStreetName"], Fields(other with { CrossStreetName = "K" }));
            Assert.Equal(["CrossStreetName"], Fields(other with { CrossStreetTypeId = Guid.NewGuid() }));
        }
        Assert.Equal(["StreetAddress"], Fields(Point with { StreetAddress = "K" }));
        Assert.Equal(["StreetAddress"], Fields(Point with { StreetNumber = "1520" }));
        Assert.Equal(["AptSuite"], Fields(Point with { AptSuite = "4B" }));
        // A number or a direction with no street is no address.
        Assert.Equal(["StreetAddress"], Fields(Named with { StreetNumber = "1520" }));
        Assert.Equal(["StreetAddress"], Fields(Described with { PreDirectionId = Guid.NewGuid() }));
    }

    [Fact]
    public void A_place_may_have_a_street_names_and_a_description_too()
    {
        Assert.Empty(LocationRules.Check(Named with { StreetNumber = "901", StreetAddress = "15th", AptSuite = "2", UnitType = "BLDG" }));
        Assert.Empty(LocationRules.Check(Described with { StreetAddress = "15th", PlaceNames = ["The old mill"] }));
        Assert.Empty(LocationRules.Check(Intersection with { PlaceNames = ["Five Points"], PlaceDescription = "The north-east corner" }));
        Assert.Empty(LocationRules.Check(Address with { PlaceNames = ["City Hall"], PlaceDescription = "Loading dock" }));
        Assert.Empty(LocationRules.Check(Point with { City = "Plano", County = "Collin", PlaceNames = ["Mile marker 12"] }));
    }

    [Theory]
    [InlineData("33.0198, -96.6989", true)]
    [InlineData("33.0198,-96.6989", true)]
    [InlineData("-90,-180", true)]
    [InlineData("-90,180", false)] // South and east, where only a swapped pair lands.
    [InlineData("0,0", false)]
    [InlineData("abc", false)]
    [InlineData("33.0198", false)]
    [InlineData("33.0198 -96.6989", false)]
    [InlineData("NaN,NaN", false)]
    [InlineData("Infinity,0", false)]
    [InlineData("95,10", false)]
    [InlineData("10,-181", false)]
    [InlineData("", false)]
    public void Coordinates_a_location_rests_on_must_be_a_point(string text, bool isPoint)
    {
        Assert.Equal(isPoint, GeoCoordinates.TryReadPoint(text, out _, out _));
        // Text with no numbers is named by its own field; without it, the field is the latitude.
        Assert.Equal(isPoint ? [] : [text.Length > 0 ? "Coordinates" : "Latitude"], Fields(Sent(Point with { Latitude = null, Longitude = null })));
        Assert.Equal(isPoint ? [] : ["City"], Fields(Sent(Named with { City = "" })));
        Assert.Equal(isPoint ? [] : ["City"], Fields(Sent(Described with { City = "" })));
        // One that rests on its city, or on its street, is the aggregate's to refuse (LocationCoordinatesTests).
        Assert.Empty(LocationRules.Check(Sent(Named)));
        Assert.Empty(LocationRules.Check(Sent(Address)));

        LocationContent Sent(LocationContent content) => (content with { Coordinates = text }).WithPointRead();
    }

    [Fact]
    public void The_new_fields_have_their_own_limits()
    {
        Assert.Equal(["UnitType"], Fields(Address with { UnitType = "PENTHOUSE", AptSuite = "1" }));
        Assert.Equal(["PremiseTypeCode"], Fields(Address with { PremiseTypeCode = "99" }));
        Assert.Equal(["Floors"], Fields(Address with { Floors = 201 }));
        Assert.Equal(["Floors"], Fields(Address with { Floors = -1 }));
        Assert.Equal(["County"], Fields(Address with { County = new string('c', 101) }));
        Assert.Equal(["PlaceDescription"], Fields(Described with { PlaceDescription = new string('d', 501) }));
        Assert.Equal(["CrossStreetName"], Fields(Intersection with { CrossStreetName = new string('k', 201) }));
        Assert.Equal(["PlaceNames"], Fields(Named with { PlaceNames = [new string('n', 251)] }));
        Assert.Equal(["PlaceNames"], Fields(Named with { PlaceNames = [.. Enumerable.Range(1, 11).Select(i => $"Name {i}")] }));
        Assert.Empty(LocationRules.Check(Address with
        {
            UnitType = "ste", AptSuite = "400", PremiseTypeCode = "20", Floors = 200, County = new string('c', 100),
            PlaceNames = [.. Enumerable.Range(1, 10).Select(i => $"Name {i}")],
        }));
    }

    [Fact]
    public void The_record_refuses_what_the_rules_refuse_whoever_asks()
    {
        var refused = Assert.Throws<DomainException>(() => Create(Intersection with { CrossStreetName = null }));
        Assert.Equal("location.cross-street", refused.Code);

        var location = Create(Address);
        Assert.Throws<DomainException>(() => location.Save(Point with { Latitude = 95 }, Context));
        Assert.Equal(LocationKinds.Address, location.Kind);
        Assert.Equal("K", location.StreetAddress);
    }

    [Fact]
    public void A_save_replaces_everything_and_says_so()
    {
        var crossType = Guid.NewGuid();
        var location = Create(Address with { County = "Collin", UnitType = "STE", AptSuite = "400", Floors = 3, PlaceNames = ["City Hall"] });
        location.ClearDomainEvents();

        location.Save(Intersection with { Kind = " intersection ", StreetAddress = " 15th ", CrossStreetTypeId = crossType }, Context);

        Assert.Equal(LocationKinds.Intersection, location.Kind);
        Assert.Equal(("15th", "K", crossType), (location.StreetAddress, location.CrossStreetName, location.CrossStreetTypeId));
        Assert.Null(location.StreetNumber);
        Assert.Null(location.County);
        Assert.Null(location.UnitType);
        Assert.Null(location.Floors);
        Assert.Null(location.CommonPlaceName);
        Assert.Empty(location.AllPlaceNames);
        var saved = Assert.IsType<LocationDetailsUpdatedDomainEvent>(Assert.Single(location.DomainEvents));
        Assert.Equal((LocationKinds.Intersection, "K", crossType), (saved.Kind, saved.CrossStreetName, saved.CrossStreetTypeId));
        Assert.Empty(saved.PlaceNames!);
    }

    [Fact]
    public void A_save_made_from_an_older_version_is_refused_and_changes_nothing()
    {
        var location = Create(Address);

        Assert.Throws<RecordVersionConflictException>(() => location.Save(Address with { PlaceNames = ["City Hall"] }, Context, Guid.NewGuid()));

        Assert.Empty(location.AllPlaceNames);
        location.Save(Address with { PlaceNames = ["City Hall"] }, Context, location.ContentVersion);
        Assert.Equal(["City Hall"], location.AllPlaceNames);
    }

    // ---- The names (D6) ----

    [Fact]
    public void The_first_name_is_the_common_place_name_and_each_is_kept_once()
    {
        var location = Create(Named with { PlaceNames = [" Haggard Park ", "", "Old City Park", "HAGGARD PARK"] });

        Assert.Equal(["Haggard Park", "Old City Park"], location.AllPlaceNames);
        Assert.Equal("Haggard Park", location.CommonPlaceName);
        Assert.Equal([0, 1], location.PlaceNames.Select(n => n.SortOrder));
        Assert.All(location.PlaceNames, n => Assert.Equal((location.Id, Jurisdiction), (n.LocationId, n.JurisdictionId)));
    }

    [Fact]
    public void A_change_to_the_other_names_alone_is_a_change_of_the_record()
    {
        var location = Create(Named);
        var version = location.ContentVersion;

        location.Save(Named, Context);
        Assert.Equal(version, location.ContentVersion);

        location.Save(Named with { PlaceNames = ["Haggard Park", "Old City Park"] }, Context);
        Assert.NotEqual(version, location.ContentVersion);
    }

    [Fact]
    public void Names_are_changed_in_place_so_that_an_unchanged_save_writes_nothing()
    {
        var location = Create(Named with { PlaceNames = ["A", "B", "C"] });
        var rows = location.PlaceNames.ToList();

        location.Save(Named with { PlaceNames = ["A", "C"] }, Context);

        Assert.Equal(["A", "C"], location.AllPlaceNames);
        Assert.Equal(rows.Take(2), location.PlaceNames);
    }

    [Fact]
    public void A_street_address_forms_save_replaces_the_first_name_only()
    {
        var location = Create(Address with { PlaceNames = ["City Hall", "The Annex", "Building C"] });

        UpdateDetails(location, commonPlaceName: "Municipal Center");
        Assert.Equal(["Municipal Center", "The Annex", "Building C"], location.AllPlaceNames);

        // Named what another already is: once, and first.
        UpdateDetails(location, commonPlaceName: "building c");
        Assert.Equal(["building c", "The Annex"], location.AllPlaceNames);

        // Blanked: the next becomes the first.
        UpdateDetails(location, commonPlaceName: "");
        Assert.Equal(["The Annex"], location.AllPlaceNames);
        Assert.Equal("The Annex", location.CommonPlaceName);
        UpdateDetails(location, commonPlaceName: null);
        Assert.Empty(location.AllPlaceNames);
        Assert.Null(location.CommonPlaceName);
    }

    [Fact]
    public void A_location_with_one_name_and_no_rows_has_that_name()
    {
        // One saved before the rows came, or by an older version of the program since: the column is what it wrote.
        Assert.Equal(["City Hall"], LocationPlaceName.List("City Hall", []));
        Assert.Equal(["New name", "The Annex"], LocationPlaceName.List("New name", [(1, "The Annex"), (0, "Old name")]));
        Assert.Equal(["The Annex"], LocationPlaceName.List(null, [(0, "Old name"), (1, "The Annex")]));
        Assert.Empty(LocationPlaceName.List(" ", []));
    }

    // ---- The street address form's save (D9) ----

    private static void UpdateDetails(
        Location location, string street = "K", string city = "Plano", string? number = "1520", string? commonPlaceName = null,
        string? coordinates = null, string? comments = null, string? address = null, string? zip = null, string? unit = "") =>
        location.UpdateDetails(street, city, number, null, null, null, null, null, zip, unit == "" ? location.AptSuite : unit, coordinates, commonPlaceName, comments, address, Context);

    [Fact]
    public void A_street_address_forms_save_leaves_what_it_does_not_know()
    {
        var location = Create(Address with
        {
            UnitType = "STE", AptSuite = "400", County = "Collin", PlaceDescription = "Loading dock", PremiseTypeCode = "05", Floors = 3,
        });

        UpdateDetails(location, street: "L", comments: "Call first");

        Assert.Equal(("L", "Call first"), (location.StreetAddress, location.Comments));
        Assert.Equal(("STE", "Collin", "Loading dock", "05", 3),
            (location.UnitType, location.County, location.PlaceDescription, location.PremiseTypeCode, location.Floors));
        var saved = location.DomainEvents.OfType<LocationDetailsUpdatedDomainEvent>().Single();
        Assert.Equal(("STE", "Collin", "Loading dock", "05", 3),
            (saved.UnitType, saved.County, saved.PlaceDescription, saved.PremiseTypeCode, saved.Floors));
    }

    /// <summary>The form's box can hold the type too, and the form does not show the one that is saved: "STE Ste 200" would print.</summary>
    [Theory]
    [InlineData(" 400 ", "STE")]
    [InlineData("Ste 200", null)]
    [InlineData(null, null)]
    public void A_street_address_forms_save_keeps_the_units_type_only_with_its_number(string? unit, string? type)
    {
        var location = Create(Address with { UnitType = "STE", AptSuite = "400" });

        UpdateDetails(location, unit: unit);

        Assert.Equal((type, unit), (location.UnitType, location.AptSuite));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_street_address_forms_save_refuses_every_other_kind(string kind)
    {
        var location = Create(Valid(kind));
        if (kind == LocationKinds.Address)
        {
            UpdateDetails(location);
            return;
        }

        var refused = Assert.Throws<DomainException>(() => UpdateDetails(location));

        Assert.Equal("location.kind-not-address", refused.Code);
        Assert.Equal(kind, location.Kind);
    }

    // ---- Verification (D8) ----

    private static Location Verified(LocationContent content)
    {
        var location = Create(content);
        location.Verify(Context);
        location.ClearDomainEvents();
        return location;
    }

    [Fact]
    public void A_person_verifies_a_location_of_any_kind_and_nothing_else_about_it_changes()
    {
        foreach (var content in new[] { Address, Intersection, Named, Described, Point })
        {
            var location = Create(content);
            var before = location.Content() with { PlaceNames = [] };
            Assert.Equal((LocationVerificationStatuses.Unverified, null, null), (location.VerificationStatus, location.VerifiedAtUtc, location.VerifiedByUserId));

            var asked = DateTime.UtcNow;
            location.Verify(Context);

            Assert.Equal((LocationVerificationStatuses.Verified, Context.UserId), (location.VerificationStatus, location.VerifiedByUserId));
            Assert.InRange(location.VerifiedAtUtc!.Value, asked, DateTime.UtcNow);
            Assert.Equal(before, location.Content() with { PlaceNames = [] });
            var verified = Assert.IsType<LocationVerifiedDomainEvent>(location.DomainEvents.Last());
            Assert.Equal((location.Id, Context.UserId), (verified.LocationId, verified.VerifiedByUserId));
        }
    }

    [Fact]
    public void Verifying_again_says_who_confirmed_it_last()
    {
        var location = Verified(Address);
        var first = location.VerifiedAtUtc;
        var other = new TestModificationContext(Guid.NewGuid(), false);

        location.Verify(other);

        Assert.Equal((LocationVerificationStatuses.Verified, other.UserId), (location.VerificationStatus, location.VerifiedByUserId));
        Assert.True(location.VerifiedAtUtc >= first);
    }

    [Fact]
    public void A_location_somebody_else_is_editing_or_has_changed_is_not_verified()
    {
        var locked = Create(Address);
        locked.AcquireLock(new TestModificationContext(Guid.NewGuid(), false), TimeSpan.FromMinutes(15), Guid.NewGuid());
        Assert.ThrowsAny<DomainException>(() => locked.Verify(Context));

        var changed = Create(Address);
        Assert.ThrowsAny<DomainException>(() => changed.Verify(Context, expectedVersion: Guid.NewGuid()));

        Assert.All([locked, changed], l => Assert.Equal((LocationVerificationStatuses.Unverified, null), (l.VerificationStatus, l.VerifiedAtUtc)));
        Assert.All([locked, changed], l => Assert.DoesNotContain(l.DomainEvents, e => e is LocationVerifiedDomainEvent));
    }

    private static bool StaysVerified(LocationContent before, LocationContent after)
    {
        var location = Verified(before);
        location.Save(after, Context);
        var verified = location.VerificationStatus == LocationVerificationStatuses.Verified;
        Assert.Equal(verified, location.VerifiedAtUtc is not null);
        Assert.Equal(verified, location.VerifiedByUserId is not null);
        Assert.Equal(location.VerificationStatus, location.DomainEvents.OfType<LocationDetailsUpdatedDomainEvent>().Single().VerificationStatus);
        return verified;
    }

    [Fact]
    public void A_change_to_where_it_is_clears_the_confirmation()
    {
        Assert.False(StaysVerified(Address, Address with { StreetNumber = "1522" }));
        Assert.False(StaysVerified(Address, Address with { StreetAddress = "L" }));
        Assert.False(StaysVerified(Address, Address with { StreetTypeId = Guid.NewGuid() }));
        Assert.False(StaysVerified(Address, Address with { AptSuite = "4B" }));
        Assert.False(StaysVerified(Address, Address with { City = "Allen" }));
        Assert.False(StaysVerified(Address, Address with { County = "Collin" }));
        Assert.False(StaysVerified(Address, Address with { StateId = Guid.NewGuid() }));
        Assert.False(StaysVerified(Address, Address with { Zip = "75074" }));
        Assert.False(StaysVerified(Address, Address with { Latitude = 33.0198, Longitude = -96.6989 }));
        Assert.False(StaysVerified(Address, Address with { Address = "1520 K Ave, Plano, TX" }));
        Assert.False(StaysVerified(Address, Address with { Kind = LocationKinds.NamedPlace, PlaceNames = ["City Hall"] }));
        Assert.False(StaysVerified(Intersection, Intersection with { CrossStreetName = "L" }));
        Assert.False(StaysVerified(Described, Described with { PlaceDescription = "Behind the water tower" }));
        Assert.False(StaysVerified(Named, Named with { PlaceNames = ["Russell Creek Park", "Haggard Park"] }));
        Assert.False(StaysVerified(Point, Point with { Latitude = 33.0199 }));

        var classic = Verified(Address);
        UpdateDetails(classic, zip: "75074");
        Assert.Equal(LocationVerificationStatuses.Unverified, classic.VerificationStatus);
        Assert.Null(classic.VerifiedByUserId);
    }

    [Fact]
    public void Any_other_change_keeps_it()
    {
        Assert.True(StaysVerified(Address, Address));
        Assert.True(StaysVerified(Address, Address with { Comments = "Dog", PremiseTypeCode = "20", Floors = 2, PlaceNames = ["The blue house"] }));
        Assert.True(StaysVerified(Address, Address with { StreetNumber = " 1520 " }));
        Assert.True(StaysVerified(Named, Named with { PlaceNames = ["Haggard Park", "Old City Park"] }));
        // The same point to six decimals, and the same point from another source.
        Assert.True(StaysVerified(Point, Point with { Latitude = 33.01980000001 }));
        Assert.True(StaysVerified(Point, Point with { CoordinateSource = CoordinateSources.MapPin, CoordinateAccuracyMeters = 5 }));
        // An intersection's line is its two streets again, as the picklists label them today.
        Assert.True(StaysVerified(
            Intersection with { Address = "15th St & K Ave, Plano, TX" }, Intersection with { Address = "15th Street & K Avenue, Plano, TX" }));

        var classic = Verified(Address);
        UpdateDetails(classic, commonPlaceName: "City Hall", comments: "Call first");
        Assert.Equal(LocationVerificationStatuses.Verified, classic.VerificationStatus);
    }

    // ---- Events stored before the fields came ----

    [Fact]
    public void An_event_stored_before_the_kinds_reads_as_a_street_address()
    {
        var id = Guid.NewGuid();
        var created = JsonSerializer.Deserialize<LocationCreatedDomainEvent>(
            $$"""{"LocationId":"{{id}}","JurisdictionId":"{{Jurisdiction}}","CommonPlaceName":null,"StreetAddress":"K","City":"Plano","StateId":null}""")!;
        var updated = JsonSerializer.Deserialize<LocationDetailsUpdatedDomainEvent>(
            $$"""{"LocationId":"{{id}}","StreetNumber":"1520","StreetAddress":"K","City":"Plano"}""")!;

        Assert.Equal((id, LocationKinds.Address, LocationKinds.Address), (created.LocationId, created.Kind, updated.Kind));
        Assert.Null(created.PlaceNames);
        Assert.Equal(LocationVerificationStatuses.Unverified, updated.VerificationStatus);
    }

    // ---- What an agency asks for (D2) ----

    [Theory]
    [InlineData("None", "")]
    [InlineData("none", "")]
    [InlineData("coordinates, zip", "Zip,Coordinates")]
    [InlineData("County", "County")]
    public void The_required_fields_setting_is_read_without_regard_to_case_or_order(string value, string expected)
    {
        Assert.True(LocationRequiredFields.TryParse(value, out var codes, out _));
        Assert.Equal(expected, string.Join(',', codes));
    }

    [Fact]
    public void What_an_agency_asks_for_is_missing_until_it_can_be_read()
    {
        Assert.False(LocationRequiredFields.TryParse("Zip,Shoes", out _, out _));
        Assert.False(LocationRequiredFields.TryParse(" ", out _, out _));
        Assert.Empty(LocationRequiredFields.FromSetting(null));
        Assert.Empty(LocationRequiredFields.FromSetting("Shoes"));

        Assert.Equal(["Zip", "County", "Coordinates"], LocationRequiredFields.MissingFrom(Address, LocationRequiredFields.All));
        Assert.Equal(["Coordinates"], LocationRequiredFields.MissingFrom(
            Address with { Zip = "75074", County = "Collin", Coordinates = "somewhere" }, LocationRequiredFields.All));
        Assert.Empty(LocationRequiredFields.MissingFrom(Point, LocationRequiredFields.All));
    }

    private sealed class TestModificationContext(Guid userId, bool canOverrideLocks) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks { get; } = canOverrideLocks;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
