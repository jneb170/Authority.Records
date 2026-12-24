using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>Roadmap 1.12, D7 and D12: what makes two locations one place, what only supports it, and what speaks against it.</summary>
public sealed class LocationMatcherTests
{
    private static readonly LocationMatchProfile Address = new()
    {
        StreetNumber = "123", StreetKey = "N MAIN ST", CityKey = "PLANO", State = "TX", Zip5 = "75074",
    };

    private static readonly LocationMatchProfile Corner = new()
    {
        Kind = LocationKinds.Intersection, StreetKey = "15TH ST", CrossStreetKey = "K AVE", CityKey = "PLANO", State = "TX",
    };

    private static readonly LocationMatchProfile Park = new()
    {
        Kind = LocationKinds.NamedPlace, NameKeys = ["HAGGARD PARK", "THE PARK"], CityKey = "PLANO", State = "TX",
    };

    /// <summary>Compares both ways round, since a match is one whichever of the two was recorded first.</summary>
    private static LocationMatchResult Compare(LocationMatchProfile one, LocationMatchProfile other)
    {
        var result = LocationMatcher.Compare(one, other);
        Assert.Equal(result.Evidence, LocationMatcher.Compare(other, one).Evidence);
        return result;
    }

    private static string Codes(LocationMatchResult result) => string.Join(' ', result.Evidence.Select(e => e.Code));

    // ---- Addresses ----

    [Fact]
    public void The_same_address_is_a_strong_match()
    {
        var result = Compare(Address, Address with { });
        Assert.Equal("SAME_ADDRESS", Codes(result));
        Assert.Equal((true, true, false, 60, MatchStrength.Strong), (result.IsCandidate, result.IsStrong, result.HasConflicts, result.Score, result.Strength));
    }

    [Fact]
    public void The_city_or_the_ZIP_code_is_enough_and_what_differs_is_said()
    {
        Assert.Equal("SAME_ADDRESS", Codes(Compare(Address, Address with { Zip5 = null, State = null })));
        Assert.Equal("SAME_ADDRESS DIFFERENT_ZIP", Codes(Compare(Address, Address with { Zip5 = "75023" })));
        // A post office's name for the same ZIP code.
        var otherCity = Compare(Address, Address with { CityKey = "MURPHY" });
        Assert.Equal("SAME_ADDRESS DIFFERENT_CITY", Codes(otherCity));
        Assert.True(otherCity.IsStrong);
        Assert.True(otherCity.HasConflicts);
        // The same street in another town, or in the town of that name in another state.
        Assert.False(Compare(Address, Address with { CityKey = "ALLEN", Zip5 = "75002" }).IsCandidate);
        Assert.False(Compare(Address, Address with { State = "IL", Zip5 = null }).IsCandidate);
    }

    [Theory]
    [InlineData("124", "N MAIN ST")]
    [InlineData("123 B", "N MAIN ST")]
    [InlineData(null, "N MAIN ST")]
    [InlineData("123", "S MAIN ST")]
    [InlineData("123", null)]
    public void Another_number_or_street_is_another_address(string? number, string? street) =>
        Assert.False(Compare(Address, Address with { StreetNumber = number, StreetKey = street }).IsCandidate);

    [Fact]
    public void Two_streets_nobody_named_are_not_the_same_street() =>
        Assert.False(Compare(Address with { StreetKey = null }, Address with { StreetKey = null }).IsCandidate);

    [Fact]
    public void An_address_without_a_number_matches_one_without_a_number()
    {
        var road = Address with { StreetNumber = null, StreetKey = "PO BOX 12" };
        Assert.True(Compare(road, road with { }).IsStrong);
        // On its own a street is no building.
        Assert.False(Compare(road with { UnitKey = "4" }, road with { UnitKey = "5" }).IsCandidate);
    }

    [Fact]
    public void Two_units_of_a_building_and_the_building_itself_are_never_one_location()
    {
        var unit = Address with { UnitKey = "4", UnitType = LocationUnitTypes.Apartment };
        Assert.True(Compare(unit, unit with { }).IsStrong);
        // Nobody said what the number numbers.
        Assert.True(Compare(unit, unit with { UnitType = null }).IsStrong);
        foreach (var other in new[]
                 {
                     unit with { UnitKey = "5" },
                     unit with { UnitType = LocationUnitTypes.Suite },
                     unit with { UnitKey = null, UnitType = null },
                 })
        {
            var result = Compare(unit, other);
            Assert.Equal("SAME_BUILDING", Codes(result));
            Assert.False(result.IsStrong);
        }
        // Nor by a point both have, nor by a name.
        var here = unit with { Latitude = 33.02, Longitude = -96.7, NameKeys = ["THE ANNEX"] };
        Assert.Equal("SAME_BUILDING WITHIN_15_METERS", Codes(Compare(here, here with { UnitKey = "5" })));
    }

    [Fact]
    public void Another_kind_of_place_at_the_address_only_supports()
    {
        var shop = Address with { Kind = LocationKinds.NamedPlace, NameKeys = ["JOES"] };
        Assert.Equal("SAME_STREET_ADDRESS", Codes(Compare(Address, shop)));
        Assert.Equal("SAME_STREET_ADDRESS", Codes(Compare(shop, shop with { NameKeys = ["THE ANNEX"] })));
        Assert.False(Compare(Address, Address with { Kind = LocationKinds.Intersection, StreetNumber = null }).IsCandidate);
    }

    // ---- Intersections ----

    [Fact]
    public void An_intersection_matches_its_two_streets_in_either_order()
    {
        Assert.Equal("SAME_INTERSECTION", Codes(Compare(Corner, Corner with { })));
        var turned = Compare(Corner, Corner with { StreetKey = "K AVE", CrossStreetKey = "15TH ST" });
        Assert.Equal("SAME_INTERSECTION", Codes(turned));
        Assert.True(turned.IsStrong);

        Assert.False(Compare(Corner, Corner with { CrossStreetKey = "L AVE" }).IsCandidate);
        Assert.False(Compare(Corner, Corner with { CrossStreetKey = null }).IsCandidate);
        Assert.False(Compare(Corner, Corner with { CrossStreetKey = "15TH ST" }).IsCandidate);
        Assert.False(Compare(Corner, Corner with { CityKey = "ALLEN" }).IsCandidate);
        // An address on the first street is not the corner.
        Assert.False(Compare(Corner, Corner with { Kind = LocationKinds.Address, CrossStreetKey = null }).IsCandidate);
    }

    // ---- Named places ----

    [Fact]
    public void A_named_place_matches_any_of_its_names_in_its_city()
    {
        var result = Compare(Park, Park with { NameKeys = ["CENTRAL GREEN", "HAGGARD PARK"], Zip5 = "75074" });
        Assert.Equal("SAME_PLACE_NAME_AND_CITY", Codes(result));
        Assert.Equal((true, true), (result.IsStrong, result.ByName));

        Assert.False(Compare(Park, Park with { NameKeys = ["CENTRAL GREEN"] }).IsCandidate);
        Assert.False(Compare(Park, Park with { NameKeys = [] }).IsCandidate);
        Assert.False(Compare(Park, Park with { CityKey = "ALLEN" }).IsCandidate);
        Assert.False(Compare(Park, Park with { State = "IL" }).IsCandidate);
    }

    [Fact]
    public void A_name_only_supports_where_the_city_is_not_the_same_or_the_other_is_no_named_place()
    {
        Assert.Equal("SAME_PLACE_NAME", Codes(Compare(Park with { Zip5 = "75074" }, Park with { Zip5 = "75074", CityKey = null })));
        Assert.Equal("SAME_PLACE_NAME", Codes(Compare(Park, Address with { NameKeys = ["THE PARK"] })));
        // Two addresses are told apart by what says where they are.
        Assert.False(Compare(Address with { NameKeys = ["OFFICE"] }, Address with { StreetNumber = "9", NameKeys = ["OFFICE"] }).IsCandidate);
        // Two shops of one name in one building.
        var shop = Park with { StreetNumber = "1", StreetKey = "ELM ST", UnitKey = "4" };
        Assert.Equal("SAME_BUILDING SAME_PLACE_NAME", Codes(Compare(shop, shop with { UnitKey = "5" })));
    }

    // ---- Coordinates ----

    [Theory]
    // 0.0001 of a degree of latitude is 11.1 meters; of longitude here, 9.3.
    [InlineData(33.0199, -96.6989, true)]
    [InlineData(33.0198, -96.69905, true)]
    [InlineData(33.02, -96.6989, false)]
    [InlineData(33.0199, -96.69905, false)]
    [InlineData(33.0198, -96.6991, false)]
    public void Points_within_15_meters_support_and_never_make_a_match(double latitude, double longitude, bool near)
    {
        var point = new LocationMatchProfile { Kind = LocationKinds.CoordinatesOnly, Latitude = 33.0198, Longitude = -96.6989 };
        var result = Compare(point, point with { Latitude = latitude, Longitude = longitude });
        Assert.Equal(near ? "WITHIN_15_METERS" : "", Codes(result));
        Assert.False(result.IsStrong);
    }

    [Fact]
    public void The_same_point_with_another_address_says_what_differs()
    {
        var here = Address with { Latitude = 33.02, Longitude = -96.7 };
        Assert.Equal("WITHIN_15_METERS DIFFERENT_CITY DIFFERENT_STATE DIFFERENT_ZIP",
            Codes(Compare(here, here with { StreetNumber = "9", CityKey = "ALLEN", State = "OK", Zip5 = "73001" })));
    }

    [Fact]
    public void No_evidence_carries_a_value_and_only_conflicts_count_against()
    {
        Assert.Equal(LocationMatchEvidence.All.Count, LocationMatchEvidence.All.Select(e => e.Code).Distinct().Count());
        Assert.All(LocationMatchEvidence.All, e => Assert.Equal(e.Strength == MatchStrength.Conflict, e.Points < 0));
        Assert.Equal(["SAME_ADDRESS", "SAME_INTERSECTION", "SAME_PLACE_NAME_AND_CITY"],
            LocationMatchEvidence.All.Where(e => e.Strength >= MatchStrength.Strong).Select(e => e.Code));
    }

    // ---- What the profile is made of ----

    [Theory]
    [InlineData("123", "123")]
    [InlineData(" 0123 ", "123")]
    [InlineData("123B", "123 B")]
    [InlineData("123-b", "123 B")]
    [InlineData("123 B", "123 B")]
    [InlineData("1234-1240", "1234 1240")]
    [InlineData("1234 1/2", "1234 1 2")]
    [InlineData("N54W16164", "N 54 W 16164")]
    [InlineData("0", "0")]
    [InlineData("--", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_whole_street_number_is_compared(string? number, string? expected) =>
        Assert.Equal(expected, LocationMatchKeyBuilder.Number(number));

    [Theory]
    [InlineData("STE", "400", "STE")]
    [InlineData(null, "Suite 400", "STE")]
    [InlineData(null, "Bldg 2 Apt 4", "APT")]
    [InlineData(null, "Bldg 2 #4", null)]
    [InlineData(null, "4th Floor", "FL")]
    [InlineData(null, "Trailer", "TRLR")]
    [InlineData(null, "#4", null)]
    [InlineData(null, "Apt No 4", null)]
    // Unit says nothing of what it is.
    [InlineData("UNIT", "4", null)]
    [InlineData(null, "Unit 4", null)]
    [InlineData(null, null, null)]
    public void A_units_type_is_the_recorded_one_or_the_word_beside_its_number(string? type, string? unit, string? expected) =>
        Assert.Equal(expected, LocationMatchKeyBuilder.UnitType(type, unit));

    [Theory]
    [InlineData("75074", "75074")]
    [InlineData(" 75074-1234", "75074")]
    [InlineData("7507", null)]
    [InlineData("K1A 0B1", null)]
    [InlineData(null, null)]
    public void A_ZIP_code_is_compared_by_its_first_five_digits(string? zip, string? expected) =>
        Assert.Equal(expected, LocationMatchProfile.Zip5Of(zip));
}
