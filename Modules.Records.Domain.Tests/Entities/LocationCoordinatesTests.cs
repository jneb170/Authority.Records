using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A location's point as numbers (roadmap 1.12 PR 3): what a point may be (D4), the text kept in step with it and read from an older
/// caller (D10), and what happens to text that nobody can read (D11, Documents/rulings/1.12.md).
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

    private static (double?, double?, string?, string?) Point(Location l) => (l.Latitude, l.Longitude, l.CoordinateSource, l.Coordinates);

    /// <summary>A location as an older version of the program left it, or as the fill marked it.</summary>
    private static Location Stored(LocationContent content, string? text, bool unreadable = false)
    {
        var location = Create(content);
        typeof(Location).GetProperty(nameof(Location.Coordinates))!.SetValue(location, text);
        typeof(Location).GetProperty(nameof(Location.CoordinatesUnreadable))!.SetValue(location, unreadable);
        location.ClearDomainEvents();
        return location;
    }

    private static void OldFormSaves(Location location, string? coordinates, string? comments = null, Guid? expectedVersion = null) =>
        location.UpdateDetails("K", "Plano", "1520", null, null, null, null, null, null, null, coordinates, null, comments, null, Context, expectedVersion);

    // ---- The numbers (D4) ----

    [Fact]
    public void A_point_is_kept_to_six_decimals_with_its_text_in_step()
    {
        var location = Create(Address with
        {
            Latitude = 33.01980049, Longitude = -96.69890051, CoordinateSource = " geocoder ", GeocodeQuality = "ROOFTOP",
        });

        Assert.Equal((33.0198, -96.698901, CoordinateSources.Geocoder, "33.0198,-96.698901"), Point(location));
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

    /// <summary>What the fill and every save read of a text: nothing is guessed, and a place outside Texas is a place.</summary>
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
    public void A_new_locations_point_can_come_as_text()
    {
        var location = Create(Address with { Coordinates = " 33.019800 , -96.698900 " });

        Assert.Equal((33.0198, -96.6989, CoordinateSources.Unspecified, "33.0198,-96.6989"), Point(location));
        // The numbers decide where both came.
        Assert.Equal(33.0198, Create(WithPoint with { Coordinates = "10,10" }).Latitude);
        Assert.Equal((null, null, null, null), Point(Create(Address with { Coordinates = "  " })));
    }

    [Theory]
    [InlineData("behind the grain elevator")]
    [InlineData("33.0198")]
    [InlineData("95, 10")]
    [InlineData("0, 0")]
    [InlineData("-84.388, 33.749")] // Atlanta, the longitude first.
    public void A_new_location_with_text_that_is_no_point_is_refused(string text) =>
        Assert.Equal("location.coordinates-unreadable", Assert.Throws<DomainException>(() => Create(Address with { Coordinates = text })).Code);

    [Fact]
    public void Legacy_is_no_answer_for_a_new_point()
    {
        Assert.Equal("location.coordinate-source",
            Assert.Throws<DomainException>(() => Create(WithPoint with { CoordinateSource = CoordinateSources.Legacy })).Code);
        // Nobody having said is an answer.
        Assert.Equal(CoordinateSources.Unspecified, Create(WithPoint with { CoordinateSource = null }).CoordinateSource);
    }

    // ---- A whole save (the numbers decide) ----

    [Fact]
    public void A_whole_saves_numbers_replace_the_point_and_its_text()
    {
        var location = Create(WithPoint);
        location.ClearDomainEvents();

        location.Save(Address with { Latitude = 32.7767, Longitude = -96.797, CoordinateSource = CoordinateSources.MapPin }, Context);

        Assert.Equal((32.7767, -96.797, CoordinateSources.MapPin, "32.7767,-96.797"), Point(location));
        Assert.Null(location.CoordinateAccuracyMeters);
        var saved = Assert.IsType<LocationDetailsUpdatedDomainEvent>(Assert.Single(location.DomainEvents));
        Assert.Equal((32.7767, -96.797, CoordinateSources.MapPin, (int?)null, (string?)null),
            (saved.Latitude, saved.Longitude, saved.CoordinateSource, saved.CoordinateAccuracyMeters, saved.GeocodeQuality));

        location.Save(Address, Context);
        Assert.Equal((null, null, null, null), Point(location));
    }

    [Fact]
    public void A_whole_save_that_does_not_say_keeps_the_source_of_the_same_point_only()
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
    public void A_whole_save_with_no_point_keeps_text_nobody_has_read(bool marked)
    {
        var location = Stored(Address, "past the 2nd gate", unreadable: marked);

        location.Save(Address with { Comments = "Dog" }, Context);

        Assert.Equal((null, null, null, "past the 2nd gate"), Point(location));
        Assert.Equal(marked, location.CoordinatesUnreadable);

        location.Save(WithPoint, Context);
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, "33.0198,-96.6989"), Point(location));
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
        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, "33.0198,-96.6989"), Point(location));
    }

    // ---- The old form's save (the text, D10) ----

    [Theory]
    [InlineData("33.0198,-96.6989")]
    [InlineData(" 33.019800, -96.6989000 ")]
    public void The_old_forms_unchanged_text_changes_nothing_of_the_point(string text)
    {
        var location = Create(WithPoint);

        OldFormSaves(location, text, comments: "Call first");

        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, "33.0198,-96.6989"), Point(location));
        Assert.Equal((8, "Call first"), (location.CoordinateAccuracyMeters, location.Comments));
    }

    [Fact]
    public void The_old_forms_new_text_is_read_and_its_blank_clears_the_point()
    {
        var location = Create(WithPoint);

        OldFormSaves(location, "32.7767, -96.797");
        Assert.Equal((32.7767, -96.797, CoordinateSources.Unspecified, "32.7767,-96.797"), Point(location));
        Assert.Null(location.CoordinateAccuracyMeters);

        OldFormSaves(location, " ");
        Assert.Equal((null, null, null, null), Point(location));
    }

    [Theory]
    [InlineData("behind the grain elevator")]
    [InlineData("0,0")]
    [InlineData("NaN,NaN")]
    [InlineData("-84.388,33.749")]
    public void The_old_forms_new_text_that_is_no_point_is_refused_and_changes_nothing(string text)
    {
        var location = Create(WithPoint);

        Assert.Equal("location.coordinates-unreadable", Assert.Throws<DomainException>(() => OldFormSaves(location, text, comments: "x")).Code);

        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, "33.0198,-96.6989"), Point(location));
        Assert.Null(location.Comments);
        // Told against the version it was read with, so a late save is told that first.
        Assert.Throws<RecordVersionConflictException>(() => OldFormSaves(location, text, expectedVersion: Guid.NewGuid()));
    }

    [Fact]
    public void Unreadable_text_sent_back_is_kept_and_a_blank_or_a_point_settles_it()
    {
        var location = Stored(Address, "past the 2nd gate", unreadable: true);

        OldFormSaves(location, "past the 2nd gate", comments: "Dog");
        Assert.Equal((null, null, null, "past the 2nd gate"), Point(location));
        Assert.True(location.CoordinatesUnreadable);

        OldFormSaves(location, "33.0198, -96.6989");
        Assert.False(location.CoordinatesUnreadable);
        Assert.Equal(33.0198, location.Latitude);

        location = Stored(Address, "past the 2nd gate", unreadable: true);
        OldFormSaves(location, null);
        Assert.Equal((null, null, null, null), Point(location));
        Assert.False(location.CoordinatesUnreadable);
    }

    /// <summary>The ruling on question 1: an older version clears or changes only the text, and nobody's save takes that for a wish.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("32.7767, -96.797")]
    public void A_save_that_does_not_touch_text_an_older_version_changed_keeps_the_numbers(string? left)
    {
        var location = Stored(WithPoint, left);

        OldFormSaves(location, left, comments: "Call first");

        Assert.Equal((33.0198, -96.6989, CoordinateSources.Gps, "33.0198,-96.6989"), Point(location));
        Assert.Equal("Call first", location.Comments);
    }

    // ---- The confirmation (D8), the agency's requirement and stored events ----

    [Fact]
    public void What_an_agency_asks_for_is_the_numbers()
    {
        Assert.Empty(LocationRequiredFields.MissingFrom(WithPoint, [LocationRequiredFields.Coordinates]));
        Assert.Equal([LocationRequiredFields.Coordinates],
            LocationRequiredFields.MissingFrom(Address with { Coordinates = "33.0198, -96.6989" }, [LocationRequiredFields.Coordinates]));
    }

    [Fact]
    public void An_event_stored_before_the_numbers_has_none()
    {
        var updated = JsonSerializer.Deserialize<LocationDetailsUpdatedDomainEvent>(
            $$"""{"LocationId":"{{Guid.NewGuid()}}","StreetNumber":"1520","StreetAddress":"K","City":"Plano"}""")!;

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
