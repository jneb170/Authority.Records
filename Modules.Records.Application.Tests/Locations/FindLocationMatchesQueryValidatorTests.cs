using Modules.Records.Application.Locations.Queries.FindLocationMatches;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>What the search for a location's matches takes (roadmap 1.12, D12).</summary>
public sealed class FindLocationMatchesQueryValidatorTests
{
    private static string[] Fields(FindLocationMatchesQuery query) =>
        [.. new FindLocationMatchesQueryValidator().Validate(query).Errors.Select(e => e.PropertyName).Distinct().Order(StringComparer.Ordinal)];

    [Fact]
    public void A_location_as_far_as_it_is_typed_is_enough()
    {
        Assert.Empty(Fields(new(StreetAddress: "Main")));
        Assert.Empty(Fields(new(Kind: "namedplace", PlaceNames: ["Haggard Park"])));
        Assert.Empty(Fields(new(Kind: LocationKinds.CoordinatesOnly, Latitude: 33.02, Longitude: -96.7)));
        Assert.Empty(Fields(new(Kind: LocationKinds.Intersection, StreetAddress: "15th", CrossStreetName: "K", UnitType: "apt")));
    }

    [Fact]
    public void Nothing_to_look_for_and_what_no_location_holds_are_refused()
    {
        Assert.Equal(["StreetAddress"], Fields(new()));
        Assert.Equal(["StreetAddress"], Fields(new(StreetNumber: "123", City: "Plano", StreetAddress: " ", PlaceNames: [" "])));
        Assert.Equal(["Kind", "UnitType"], Fields(new(Kind: "Corner", UnitType: "Desk", StreetAddress: "Main")));
        Assert.Equal(["Longitude"], Fields(new(Latitude: 33.02)));
        Assert.Equal(["Latitude", "StreetAddress"], Fields(new(Longitude: -96.7)));
        Assert.Equal(["Latitude", "Longitude"], Fields(new(Latitude: 91, Longitude: -181)));
        Assert.Equal(["AptSuite", "City", "CrossStreetName", "StreetAddress", "StreetNumber", "Zip"], Fields(new(
            StreetNumber: new string('1', 21), StreetAddress: new string('x', 201), CrossStreetName: new string('x', 201), AptSuite: new string('x', 51),
            City: new string('x', 101), Zip: new string('1', 11))));
        Assert.Equal(["PlaceNames[0]"], Fields(new(PlaceNames: [new string('x', 251)])));
        Assert.Equal(["PlaceNames"], Fields(new(PlaceNames: [.. Enumerable.Range(1, 11).Select(n => $"Name {n}")])));
    }

    [Fact]
    public void A_log_line_says_nothing_of_the_address() =>
        Assert.DoesNotContain("Main", new FindLocationMatchesQuery(StreetNumber: "123", StreetAddress: "Main").ToString());
}
