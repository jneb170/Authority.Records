using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Locations.Validators;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>A create and a full save are held to the same rules for each kind (roadmap 1.12, D2, D3), each problem on its own field.</summary>
public sealed class SaveLocationCommandValidatorTests
{
    private static readonly SaveLocationCommand Valid = new(Guid.NewGuid(), LocationKinds.Address, "K", "Plano", ExpectedVersion: Guid.NewGuid());

    private static string[] Fields(SaveLocationCommand command) =>
        [.. new SaveLocationCommandValidator().Validate(command).Errors.Select(e => e.PropertyName).Distinct().Order()];

    private static string[] CreateFields(SaveLocationCommand c) =>
        [.. new CreateLocationCommandValidator().Validate(new CreateLocationCommand(
            c.StreetAddress, c.City, c.StreetNumber, Zip: c.Zip, AptSuite: c.AptSuite, Coordinates: c.Coordinates, CommonPlaceName: c.CommonPlaceName,
            Comments: c.Comments, Address: c.Address, Kind: c.Kind, CrossStreetName: c.CrossStreetName, UnitType: c.UnitType, County: c.County,
            PlaceDescription: c.PlaceDescription, PlaceNames: c.PlaceNames, PremiseTypeCode: c.PremiseTypeCode, Floors: c.Floors,
            Latitude: c.Latitude, Longitude: c.Longitude, CoordinateSource: c.CoordinateSource, CoordinateAccuracyMeters: c.CoordinateAccuracyMeters,
            GeocodeQuality: c.GeocodeQuality))
            .Errors.Select(e => e.PropertyName).Distinct().Order()];

    [Fact]
    public void A_save_must_say_the_version_it_was_made_from_and_the_kind()
    {
        Assert.Empty(Fields(Valid));
        Assert.Equal(["ExpectedVersion"], Fields(Valid with { ExpectedVersion = null }));
        // Left out, it could be any kind: a full save clears what it does not send, so it says what it is saving.
        Assert.Equal(["Kind"], Fields(Valid with { Kind = null }));
        Assert.Equal(["Kind"], Fields(Valid with { Kind = "" }));
        Assert.Equal(["Kind"], Fields(Valid with { Kind = "Corner" }));
    }

    [Fact]
    public void The_locations_confirmed_as_other_places_come_with_the_check_that_asked()
    {
        IReadOnlyList<Guid> shown = [Guid.NewGuid()];
        Assert.Empty(Fields(Valid with { CheckMatches = true, ConfirmedDifferentFrom = shown }));
        Assert.Empty(Fields(Valid with { ConfirmedDifferentFrom = [] }));
        Assert.Equal(["ConfirmedDifferentFrom"], Fields(Valid with { ConfirmedDifferentFrom = shown }));
        // No more than are shown.
        Assert.Equal(["ConfirmedDifferentFrom"], Fields(Valid with { CheckMatches = true, ConfirmedDifferentFrom = [.. Enumerable.Range(0, 21).Select(_ => Guid.NewGuid())] }));
    }

    public static TheoryData<string, SaveLocationCommand, string[]> Refused() => new()
    {
        { "address", Valid with { StreetAddress = " ", City = "" }, ["City", "StreetAddress"] },
        { "address with a cross street", Valid with { CrossStreetName = "15th" }, ["CrossStreetName"] },
        { "intersection", Valid with { Kind = LocationKinds.Intersection }, ["CrossStreetName"] },
        { "intersection with a number", Valid with { Kind = LocationKinds.Intersection, CrossStreetName = "15th", StreetNumber = "1" }, ["StreetNumber"] },
        { "described place", Valid with { Kind = LocationKinds.DescribedPlace, StreetAddress = "", City = "" }, ["City", "PlaceDescription"] },
        { "point", Valid with { Kind = LocationKinds.CoordinatesOnly, StreetAddress = "", Coordinates = "95,10" }, ["Coordinates"] },
        { "point as numbers", Valid with { Kind = LocationKinds.CoordinatesOnly, StreetAddress = "", Latitude = 95, Longitude = 10 }, ["Latitude"] },
        { "no point", Valid with { Kind = LocationKinds.CoordinatesOnly, StreetAddress = "" }, ["Latitude"] },
        { "half a point", Valid with { Latitude = 33.0198 }, ["Longitude"] },
        { "point codes", Valid with { Latitude = 33.0198, Longitude = -96.6989, CoordinateSource = "Drone", CoordinateAccuracyMeters = -1, GeocodeQuality = "Good" },
            ["CoordinateAccuracyMeters", "CoordinateSource", "GeocodeQuality"] },
        { "unit type", Valid with { UnitType = "PENTHOUSE", AptSuite = "1" }, ["UnitType"] },
        { "floors", Valid with { Floors = 201 }, ["Floors"] },
        { "premise type", Valid with { PremiseTypeCode = "99" }, ["PremiseTypeCode"] },
        { "eleven names", Valid with { PlaceNames = [.. Enumerable.Range(1, 11).Select(i => $"Name {i}")] }, ["PlaceNames"] },
        { "a long name", Valid with { PlaceNames = ["City Hall", new string('n', 251)] }, ["PlaceNames"] },
        { "lengths", Valid with { Zip = new string('7', 11), Comments = new string('m', 501), County = new string('c', 101), PlaceDescription = new string('d', 501) },
            ["Comments", "County", "PlaceDescription", "Zip"] },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Create_and_save_refuse_the_same_on_the_same_fields(string _, SaveLocationCommand command, string[] fields)
    {
        Assert.Equal(fields, Fields(command));
        Assert.Equal(fields, CreateFields(command));
    }

    /// <summary>
    /// A save names no name where its caller was shown none (a victim's pseudonym, roadmap 1.12): whether that is so, only the
    /// handler can tell, so it refuses the others.
    /// </summary>
    [Fact]
    public void A_named_place_without_a_name_is_refused_here_for_a_create_only()
    {
        var unnamed = Valid with { Kind = LocationKinds.NamedPlace, StreetAddress = "" };

        Assert.Equal(["PlaceNames"], CreateFields(unnamed));
        Assert.Empty(Fields(unnamed));
        Assert.Equal(["City"], Fields(unnamed with { City = "" }));
    }

    /// <summary>A text comes back as it was shown, with a mark that can be longer than the name it stands for; only a save's was shown before.</summary>
    [Fact]
    public void A_text_shown_with_a_name_withheld_is_not_too_long_for_the_mark()
    {
        var marked = "[Withheld]" + new string('m', 500);
        var save = Valid with { Comments = marked, Address = marked, PlaceDescription = marked };

        Assert.Empty(Fields(save));
        Assert.Equal(["Address", "Comments", "PlaceDescription"], CreateFields(save));
        Assert.Equal(["Address", "Comments", "PlaceDescription"], Fields(save with { Comments = marked + "m", Address = marked + "m", PlaceDescription = marked + "m" }));
        UpdateLocationDetailsCommand form = new(Guid.NewGuid(), "K", "Plano", Comments: marked, Address: marked, ExpectedVersion: Guid.NewGuid());
        Assert.Empty(new UpdateLocationDetailsCommandValidator().Validate(form).Errors);
        Assert.Equal("Comments", Assert.Single(new UpdateLocationDetailsCommandValidator().Validate(form with { Comments = marked + "m" }).Errors).PropertyName);
    }

    /// <summary>A new location's point may come as text; a full save's may not, so it is asked for the numbers (D10).</summary>
    [Fact]
    public void Text_alone_is_a_point_for_a_create_only()
    {
        var point = Valid with { Kind = LocationKinds.CoordinatesOnly, StreetAddress = "", Coordinates = "33.0198, -96.6989" };

        Assert.Empty(CreateFields(point));
        Assert.Equal(["Coordinates"], Fields(point));
        Assert.Empty(Fields(point with { Latitude = 33.0198, Longitude = -96.6989 }));
    }

    [Fact]
    public void One_name_sent_the_older_way_names_a_place()
    {
        var park = Valid with { Kind = LocationKinds.NamedPlace, StreetAddress = "", CommonPlaceName = "Haggard Park" };

        Assert.Empty(Fields(park));
        Assert.Empty(CreateFields(park));
    }

    /// <summary>The older field and the list both say what a place is called first, so they may not say two things.</summary>
    [Fact]
    public void The_common_place_name_and_the_first_of_the_names_must_agree()
    {
        Assert.Equal(["PlaceNames"], Fields(Valid with { CommonPlaceName = "City Hall", PlaceNames = ["The Annex", "City Hall"] }));
        Assert.Equal(["PlaceNames"], Fields(Valid with { CommonPlaceName = "City Hall", PlaceNames = [] }));
        Assert.Empty(Fields(Valid with { CommonPlaceName = "City Hall", PlaceNames = [" City Hall ", "The Annex"] }));
        Assert.Empty(Fields(Valid with { PlaceNames = ["The Annex", "City Hall"] }));
    }

    [Fact]
    public void A_create_that_names_no_kind_is_a_street_address()
    {
        var validator = new CreateLocationCommandValidator();

        Assert.True(validator.Validate(new CreateLocationCommand("K", "Plano")).IsValid);
        Assert.Equal(["StreetAddress"], validator.Validate(new CreateLocationCommand("", "Plano", PlaceNames: ["Haggard Park"])).Errors.Select(e => e.PropertyName));
    }
}
