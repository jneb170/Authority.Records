using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A location's point as numbers (roadmap 1.12 PRs 3 and 10): what a point may be (D4), and what happens to text recorded before the numbers
/// that nobody can read (D10, D11, Documents/rulings/1.12.md).
/// </summary>
public sealed class LocationCoordinatesTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly TestModificationContext Context = new(Guid.NewGuid());

    private static readonly LocationContent Address = new() { StreetNumber = "1520", StreetAddress = "K", City = "Plano" };
    private static readonly LocationContent WithPoint = Address with
    {
        Latitude = 33.0198, Longitude = -96.6989, CoordinateSource = CoordinateSources.Gps, CoordinateAccuracyMeters = 8,
    };

    private static Location Create(LocationContent content) => new LocationFactory().Create(Jurisdiction, content);

    private static string[] Fields(LocationContent content) => [.. LocationRules.Check(content).Select(p => p.Field).Distinct()];

    private static (double?, double?, string?, string?) Point(Location l) => (l.Latitude, l.Longitude, l.CoordinateSource, l.LegacyCoordinatesText);

    /// <summary>A location with text recorded before the numbers, as the migration copied it or as the fill marked it.</summary>
    private static Location Stored(LocationContent content, string? text, bool unreadable = false)
    {
        var location = Create(content);
        typeof(Location).GetProperty(nameof(Location.LegacyCoordinatesText))!.SetValue(location, text);
        typeof(Location).GetProperty(nameof(Location.CoordinatesUnreadable))!.SetValue(location, unreadable);
        location.ClearDomainEvents();
        return location;
    }

    // ---- The numbers (D4) ----

    [Fact]
    public void A_point_is_kept_to_six_decimals()
    {
        var location = Create(Address with
        {
            Latitude = 33.01980049, Longitude = -96.69890051, CoordinateSource = " geocoder ", GeocodeQuality = "ROOFTOP",
        });

        Assert.Equal((33.0198, -96.698901, CoordinateSources.Geocoder, null), Point(location));
        Assert.Equal(GeocodeQualities.Rooftop, location.GeocodeQuality);
        Assert.False(location.CoordinatesUnreadable);
        var created = Assert.IsType<LocationCreatedDomainEvent>(Assert.Single(location.DomainEvents));
        Assert.Equal((33.0198, -96.698901, CoordinateSources.Geocoder, GeocodeQualities.Rooftop),
            (created.Latitude, created.Longitude, created.CoordinateSource, created.GeocodeQuality));
    }

    [Fact]
    public void A_point_is_both_numbers_on_the_earth_with_known_codes()
    {
        Assert.Equal(["Longitude"], Fields(Address with { Latitude = 33 }));
        Assert.Equal(["Latitude"], Fields(Address with { Longitude = -96 }));
        Assert.Equal(["Latitude"], Fields(WithPoint with { Latitude = 90.1 }));
        Assert.Equal(["Latitude"], Fields(WithPoint with { Latitude = double.NaN }));
        Assert.Equal(["Longitude"], Fields(WithPoint with { Longitude = -180.5 }));
        Assert.Equal(["Longitude"], Fields(WithPoint with { Longitude = double.PositiveInfinity }));
        // What a device with no position gives, to six decimals.
        Assert.Equal(["Latitude"], Fields(WithPoint with { Latitude = 0, Longitude = 0.0000001 }));
        Assert.Equal(["CoordinateSource"], Fields(WithPoint with { CoordinateSource = "Drone" }));
        Assert.Equal(["CoordinateAccuracyMeters"], Fields(WithPoint with { CoordinateAccuracyMeters = -1 }));
        Assert.Equal(["CoordinateAccuracyMeters"], Fields(WithPoint with { CoordinateAccuracyMeters = LocationRules.MaxCoordinateAccuracyMeters + 1 }));
        Assert.Equal(["GeocodeQuality"], Fields(WithPoint with { GeocodeQuality = "Good" }));
        // Nothing is said of a point that is not there.
        Assert.Equal(["CoordinateSource"], Fields(Address with { CoordinateSource = CoordinateSources.Gps }));
        Assert.Equal(["CoordinateAccuracyMeters"], Fields(Address with { CoordinateAccuracyMeters = 5 }));
        Assert.Equal(["GeocodeQuality"], Fields(Address with { GeocodeQuality = GeocodeQualities.Center }));
        // Guam, American Samoa and the western Aleutians: Texas first, any state.
        Assert.Empty(Fields(WithPoint with { Latitude = 13.444, Longitude = 144.794 }));
        Assert.Empty(Fields(WithPoint with { Latitude = -14.271, Longitude = -170.132 }));
        Assert.Empty(Fields(WithPoint with { Latitude = 52.9, Longitude = 172.9 }));
        // The equator and Greenwich are places; only their crossing is not.
        Assert.Empty(Fields(WithPoint with { Latitude = 0, Longitude = -78.45 }));
    }

    [Fact]
    public void Zero_is_never_written_with_a_minus() =>
        Assert.Equal("0,-78.45", GeoCoordinates.Text(-0.0000001, -78.45));

    [Fact]
    public void A_location_with_no_point_has_no_text_of_one()
    {
        Assert.Equal("33.0198,-96.6989", GeoCoordinates.Text((double?)33.0198, -96.6989));
        Assert.Null(GeoCoordinates.Text(null, null));
        Assert.Null(GeoCoordinates.Text(33.0198, null));
    }

    /// <summary>What the fill reads of a text: nothing is guessed, and a place outside Texas is a place.</summary>
    [Theory]
    [InlineData("33.02,-96.699", "33.02,-96.699")]
    [InlineData("33.02, -96.699", "33.02,-96.699")]
    [InlineData("33.020000, -96.699000", "33.02,-96.699")]
    [InlineData(" 33.0199996 ,-96.6990004 ", "33.02,-96.699")]
    [InlineData("33,-96", "33,-96")]
    [InlineData("13.444,144.794", "13.444,144.794")] // Guam
    [InlineData("-14.271,-170.132", "-14.271,-170.132")] // American Samoa
    [InlineData("52.9,172.9", "52.9,172.9")] // Attu
    [InlineData("-96.699,33.02", null)]
    [InlineData("-84.388,33.749", null)] // Atlanta, the longitude first
    [InlineData("33.02", null)]
    [InlineData("33.02 -96.699", null)]
    [InlineData("33.02,-96.699,12", null)]
    [InlineData("33.02° N, 96.699° W", null)]
    [InlineData("behind the elevator, second row", null)]
    [InlineData("0,0", null)]
    [InlineData("NaN,NaN", null)]
    [InlineData("1e2,5", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_text_is_a_point_or_it_is_not(string? text, string? canonical)
    {
        Assert.Equal(canonical is not null, GeoCoordinates.TryReadPoint(text, out var latitude, out var longitude));
        if (canonical is not null)
            Assert.Equal(canonical, GeoCoordinates.Text(latitude, longitude));
    }

    // ---- A new location ----

    [Fact]
    public void Legacy_is_no_answer_for_a_new_point()
    {
        Assert.Equal("location.coordinate-source",
            Assert.Throws<DomainException>(() => Create(WithPoint with { CoordinateSource = CoordinateSources.Legacy })).Code);
        // Nobody having said is an answer.
        Assert.Equal(CoordinateSources.Unspecified, Create(WithPoint with { CoordinateSource = null }).CoordinateSource);
    }

    // ---- A save ----

    [Fact]
    public void A_saves_numbers_replace_the_point()
    {
        var location = Create(WithPoint);
        location.ClearDomainEvents();

        location.Save(Address with { Latitude = 32.7767, Longitude = -96.797, CoordinateSource = CoordinateSources.MapPin }, Context);

        Assert.Equal((32.7767, -96.797, CoordinateSources.MapPin, null), Point(location));
        Assert.Null(location.CoordinateAccuracyMeters);
        var saved = Assert.IsType<LocationDetailsUpdatedDomainEvent>(Assert.Single(location.DomainEvents));
        Assert.Equal((32.7767, -96.797, CoordinateSources.MapPin, (int?)null, (string?)null),
            (saved.Latitude, saved.Longitude, saved.CoordinateSource, saved.CoordinateAccuracyMeters, saved.GeocodeQuality));

        location.Save(Address, Context);
        Assert.Equal((null, null, null, null), Point(location));
    }

    [Fact]
    public void A_save_that_does_not_say_keeps_the_source_of_the_same_point_only()
    {
        var location = Create(WithPoint);

        location.Save(WithPoint with { CoordinateSource = null }, Context);
        Assert.Equal(CoordinateSources.Gps, location.CoordinateSource);

        location.Save(WithPoint with { CoordinateSource = null, Latitude = 33.02 }, Context);
        Assert.Equal(CoordinateSources.Unspecified, location.CoordinateSource);
    }

    [Fact]
    public void A_legacy_point_stays_legacy_until_it_is_moved()
    {
        var location = Create(WithPoint);
        typeof(Location).GetProperty(nameof(Location.CoordinateSource))!.SetValue(location, CoordinateSources.Legacy);
        var read = WithPoint with { CoordinateSource = CoordinateSources.Legacy };

        location.Save(read with { Comments = "Call first" }, Context);
        Assert.Equal(CoordinateSources.Legacy, location.CoordinateSource);

        Assert.Equal("location.coordinate-source", Assert.Throws<DomainException>(() => location.Save(read with { Latitude = 33.02 }, Context)).Code);
        // A person looked and it is right.
        location.Save(read with { CoordinateSource = CoordinateSources.MapPin }, Context);
        Assert.Equal(CoordinateSources.MapPin, location.CoordinateSource);
        Assert.Equal("location.coordinate-source", Assert.Throws<DomainException>(() => location.Save(read, Context)).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_save_with_no_point_keeps_text_nobody_has_read(bool marked)
    {
        var location = Stored(Address, "past the 2nd gate", unreadable: marked);

        location.Save(Address with { Comments = "Dog" }, Context);

        Assert.Equal((null, null, null, "past the 2nd gate"), Point(location));
        Assert.Equal(marked, location.CoordinatesUnreadable);

        location.Save(WithPoint, Context);
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, null), Point(location));
        Assert.False(location.CoordinatesUnreadable);
    }

    [Fact]
    public void Text_nobody_can_read_is_taken_away_when_asked_and_a_point_never_is()
    {
        var location = Stored(Address, "past the 2nd gate", unreadable: true);

        location.Save(Address, Context, dismissUnreadCoordinates: true);
        Assert.Equal((null, null, null, null), Point(location));
        Assert.False(location.CoordinatesUnreadable);

        location = Stored(Address, "past the 2nd gate", unreadable: true);
        location.Save(WithPoint, Context, dismissUnreadCoordinates: true);
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, null), Point(location));
    }

    /// <summary>The point's text in the old column never comes with it, and a point that is cleared leaves no text behind.</summary>
    [Fact]
    public void Text_left_beside_a_point_goes_with_the_next_save()
    {
        // As a version of the program from before the column leaves it, when somebody gives the point there.
        foreach (var next in new[] { WithPoint, Address })
        {
            var location = Stored(WithPoint, "past the 2nd gate");
            location.Save(next, Context);
            Assert.Null(location.LegacyCoordinatesText);
        }
    }

    [Fact]
    public void Whoever_verified_a_location_stays_named_until_its_unread_text_is_settled()
    {
        var location = Stored(Address, "past the 2nd gate", unreadable: true);
        location.Verify(Context);

        location.Save(Address with { Comments = "Dog" }, Context);
        Assert.Equal(LocationVerificationStatuses.Verified, location.VerificationStatus);
        Assert.Equal("past the 2nd gate", location.DomainEvents.OfType<LocationDetailsUpdatedDomainEvent>().Last().LegacyCoordinatesText);

        location.Save(Address, Context, dismissUnreadCoordinates: true);
        Assert.Equal(LocationVerificationStatuses.Unverified, location.VerificationStatus);
        Assert.Null(location.DomainEvents.OfType<LocationDetailsUpdatedDomainEvent>().Last().LegacyCoordinatesText);
    }

    // ---- The agency's requirement and stored events ----

    [Fact]
    public void What_an_agency_asks_for_is_the_numbers()
    {
        Assert.Empty(LocationRequiredFields.MissingFrom(WithPoint, [LocationRequiredFields.Coordinates]));
        Assert.Equal([LocationRequiredFields.Coordinates],
            LocationRequiredFields.MissingFrom(Address, [LocationRequiredFields.Coordinates]));
    }

    [Fact]
    public void An_event_stored_before_the_numbers_has_none()
    {
        var updated = JsonSerializer.Deserialize<LocationDetailsUpdatedDomainEvent>(
            $$"""{"LocationId":"{{Guid.NewGuid()}}","StreetNumber":"1520","StreetAddress":"K","City":"Plano","Coordinates":"33.0198,-96.6989"}""")!;

        // Its text is not read: every version that wrote the text alone is older than the fill, which has read the location since.
        Assert.Equal((null, null, null), (updated.Latitude, updated.Longitude, updated.CoordinateSource));
    }

    private sealed class TestModificationContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
