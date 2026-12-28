using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Tests.Geofile;

/// <summary>Which area of a boundary version a place is in (roadmap 1.12, D18): the table of streets first, then the shapes, then why none.</summary>
public sealed class AreaAssignerTests
{
    private static readonly AreaWithShape West = Square("W", -97.0), East = Square("E", -96.9);

    private static AreaWithShape Square(string code, double west) =>
        new(code, new AreaShape([new AreaPolygon([[new(west, 33), new(west + 0.1, 33), new(west + 0.1, 33.1), new(west, 33.1), new(west, 33)]])]));

    /// <summary>1210 Main St, Plano 75074, in the west square, unless said otherwise.</summary>
    private static AreaPlace Place(
        string? street = "MAIN ST", int? number = 1210, string? city = "PLANO", string? zip = "75074", double? latitude = 33.05, double? longitude = -96.95) =>
        new(Guid.Empty, street, number, city, zip, latitude, longitude);

    private static AreaRange Range(
        string code = "R", int from = 1200, int to = 1299, string side = AddressRangeSides.Both, string? city = "PLANO", string? zip = null, string street = "MAIN ST") =>
        new(street, from, to, side, city, zip, code);

    private static AreaPlacement Assign(AreaPlace place, params AreaRange[] ranges) => AreaAssigner.Assign(place, ranges, [West, East]);

    /// <summary>
    /// A name of the place, its description or a comment can hold a protected person's name, so an area must not depend on one. A field
    /// added here must be one that every reader of a location is shown.
    /// </summary>
    [Fact]
    public void Nothing_a_location_is_called_says_which_area_it_is_in() =>
        Assert.Equal(
            // The content version is a random id of a save (roadmap 1.12 PR 6a): a report keeps it, and it says nothing of the place.
            ["CityKey", "ContentVersion", "Latitude", "LocationId", "Longitude", "StateId", "StreetKey", "StreetNumber", "Zip"],
            typeof(AreaPlace).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));

    [Fact]
    public void An_address_range_beats_the_shape_the_point_is_in()
    {
        Assert.Equal(AreaPlacement.ByAddress("R"), Assign(Place(), Range()));
        Assert.True(Assign(Place(), Range()).AddressMatched);
        Assert.Equal(AreaPlacement.ByPoint("W"), Assign(Place()));
        Assert.False(Assign(Place()).AddressMatched);
        // So does one where the location has no point.
        Assert.Equal(AreaPlacement.ByAddress("R"), Assign(Place(latitude: null, longitude: null), Range()));
    }

    [Theory]
    [InlineData(1200, AddressRangeSides.Both, true)]
    [InlineData(1299, AddressRangeSides.Both, true)]
    [InlineData(1199, AddressRangeSides.Both, false)]
    [InlineData(1300, AddressRangeSides.Both, false)]
    [InlineData(1210, AddressRangeSides.Even, true)]
    [InlineData(1210, AddressRangeSides.Odd, false)]
    [InlineData(1211, AddressRangeSides.Even, false)]
    [InlineData(1211, AddressRangeSides.Odd, true)]
    public void A_range_has_the_numbers_from_its_first_to_its_last_on_its_side(int number, string side, bool matched) =>
        Assert.Equal(matched, Assign(Place(number: number), Range(side: side)).AddressMatched);

    [Fact]
    public void A_range_on_another_street_or_a_place_without_a_number_never_matches()
    {
        Assert.Equal(AreaPlacement.ByPoint("W"), Assign(Place(), Range(street: "MAIN AVE")));
        Assert.Equal(AreaPlacement.ByPoint("W"), Assign(Place(number: null), Range(from: 0, to: 9999)));
        Assert.Equal(AreaPlacement.ByPoint("W"), Assign(Place(street: null), Range()));
    }

    /// <summary>What a range and a place both say of the town must agree, and they must both say something.</summary>
    [Theory]
    [InlineData("PLANO", null, "PLANO", "75074", true)]
    [InlineData("PLANO", null, "PLANO", null, true)]
    [InlineData("ALLEN", null, "PLANO", "75074", false)]
    [InlineData(null, "75074", "PLANO", "75074", true)]
    [InlineData(null, "75074", "PLANO", "75074-1234", true)]
    [InlineData(null, "75075", "PLANO", "75074", false)]
    [InlineData(null, "75074", "PLANO", null, false)]
    [InlineData(null, "75074", "PLANO", "7507", false)]
    [InlineData("PLANO", null, null, "75074", false)]
    [InlineData("PLANO", "75074", "PLANO", "75074", true)]
    [InlineData("PLANO", "75074", "PLANO", null, true)]
    [InlineData("PLANO", "75074", null, "75074", true)]
    [InlineData("PLANO", "75075", "PLANO", "75074", false)]
    [InlineData("ALLEN", "75074", "PLANO", "75074", false)]
    public void A_range_in_another_town_never_matches(string? rangeCity, string? rangeZip, string? city, string? zip, bool matched) =>
        Assert.Equal(matched, Assign(Place(city: city, zip: zip), Range(city: rangeCity, zip: rangeZip)).AddressMatched);

    /// <summary>The import takes a line with the city alone and one with the ZIP code alone for the same numbers.</summary>
    [Fact]
    public void Of_ranges_that_put_one_address_in_two_areas_the_one_that_agrees_best_decides()
    {
        var (byCity, byZip, byBoth) = (Range("C"), Range("Z", city: null, zip: "75074"), Range("B", zip: "75074"));

        Assert.Equal(AreaPlacement.ByAddress("Z"), Assign(Place(), byCity, byZip));
        Assert.Equal(AreaPlacement.ByAddress("Z"), Assign(Place(), byZip, byCity));
        Assert.Equal(AreaPlacement.ByAddress("B"), Assign(Place(), byCity, byZip, byBoth));
        Assert.Equal(AreaPlacement.ByAddress("C"), Assign(Place(zip: null), byCity, byZip));
    }

    [Fact]
    public void A_place_that_does_not_say_which_of_two_areas_it_is_in_is_not_guessed_into_one()
    {
        AreaRange one = Range("1", zip: "75074"), other = Range("2", zip: "75075");

        Assert.Equal(AreaPlacement.ByAddress("2"), Assign(Place(zip: "75075"), one, other));
        Assert.Equal(AreaPlacement.ByPoint("W"), Assign(Place(zip: null), one, other));
        Assert.Equal(AreaPlacement.NoCoordinates, Assign(Place(zip: null, latitude: null, longitude: null), one, other));
        // In one area whichever it is.
        Assert.Equal(AreaPlacement.ByAddress("1"), Assign(Place(zip: null), one, Range("1", zip: "75075")));
    }

    [Fact]
    public void A_point_is_in_the_shape_that_holds_it_and_on_a_shared_edge_in_the_first_by_code()
    {
        Assert.Equal(AreaPlacement.ByPoint("E"), Assign(Place(longitude: -96.85)));
        Assert.Equal(AreaPlacement.ByPoint("E"), Assign(Place(longitude: -96.9)));
    }

    [Fact]
    public void A_place_in_no_area_says_whether_that_is_for_want_of_a_point()
    {
        Assert.Equal(AreaPlacement.OutsideAreas, Assign(Place(latitude: 34)));
        Assert.Equal(AreaPlacement.NoCoordinates, Assign(Place(latitude: null, longitude: null)));
        Assert.Null(AreaPlacement.OutsideAreas.AreaCode);
        // A table of streets that does not have it, and no shapes at all.
        Assert.Equal(AreaPlacement.OutsideAreas, AreaAssigner.Assign(Place(number: 5), [Range()], []));
        Assert.Equal(AreaPlacement.NoCoordinates, AreaAssigner.Assign(Place(number: 5, latitude: null, longitude: null), [Range()], []));
    }
}
