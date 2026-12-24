using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>
/// Issue #135: location chips read "4521 Maple Riverbend" because they joined the number, the street name and
/// the city, leaving out the street type. Every address now comes from <see cref="LocationAddressFormatter"/>.
/// </summary>
public sealed class LocationAddressFormatterTests
{
    [Fact]
    public void StreetLine_IncludesDirectionsAndStreetType()
        => Assert.Equal("4521 N Maple Ave SW", LocationAddressFormatter.StreetLine("4521", "N", "Maple", "Ave", "SW"));

    [Fact]
    public void StreetLine_SkipsMissingParts()
        => Assert.Equal("Maple Ave", LocationAddressFormatter.StreetLine(null, " ", "Maple", "Ave", null));

    [Theory]
    [InlineData("Maple Ave")]
    [InlineData("Maple ave")]
    public void StreetLine_DoesNotRepeatAStreetTypeAlreadyInTheName(string streetName)
        => Assert.Equal($"4521 {streetName}", LocationAddressFormatter.StreetLine("4521", null, streetName, "Ave", null));

    [Fact]
    public void ShortAddress_IsStreetLineAndCity()
        => Assert.Equal("4521 Maple Ave, Plano", LocationAddressFormatter.ShortAddress(Location("4521 Maple Ave")));

    [Fact]
    public void FullAddress_AddsTheZip()
        => Assert.Equal("4521 Maple Ave, Plano 75074", LocationAddressFormatter.FullAddress(Location("4521 Maple Ave")));

    [Fact]
    public void Formats_FallBackToNumberAndStreet_WhenTheStreetLineWasNotResolved()
        => Assert.Equal("4521 Maple, Plano", LocationAddressFormatter.ShortAddress(Location(streetLine: null)));

    // ---- The other kinds (roadmap 1.12) ----

    [Theory]
    [InlineData("15th St", "K Ave", "15th St & K Ave")]
    [InlineData("15th St", " K Ave ", "15th St & K Ave")]
    [InlineData("15th St", null, "15th St")]
    [InlineData("", "K Ave", "K Ave")]
    public void Intersection_IsItsTwoStreets(string street, string? cross, string expected)
        => Assert.Equal(expected, LocationAddressFormatter.Intersection(street, cross));

    [Fact]
    public void Formats_LeadWithWhatSaysWhereAPlaceIs_WhenTheStreetLineWasNotResolved()
    {
        var bare = Location(streetLine: null) with { StreetNumber = null, StreetAddress = "" };

        Assert.Equal("Haggard Park, Plano", LocationAddressFormatter.ShortAddress(
            bare with { Kind = LocationKinds.NamedPlace, CommonPlaceName = "Haggard Park" }));
        // Typed over two lines, it is written on one.
        Assert.Equal("Behind the grain elevator, Plano 75074", LocationAddressFormatter.FullAddress(
            bare with { Kind = LocationKinds.DescribedPlace, PlaceDescription = "Behind the\ngrain  elevator" }));
        Assert.Equal("33.0198, -96.6989", LocationAddressFormatter.ShortAddress(
            bare with { Kind = LocationKinds.CoordinatesOnly, City = "", Coordinates = "33.0198, -96.6989" }));
        Assert.Equal("Maple & Elm, Plano", LocationAddressFormatter.ShortAddress(
            bare with { Kind = LocationKinds.Intersection, StreetAddress = "Maple", CrossStreetName = "Elm" }));
        Assert.Equal("Haggard Park, 901 15th, Plano", LocationAddressFormatter.ShortAddress(
            bare with { Kind = LocationKinds.NamedPlace, CommonPlaceName = "Haggard Park", StreetNumber = "901", StreetAddress = "15th" }));
    }

    /// <summary>A street address with a name is written as it always was: its street. The name is shown beside it where a screen has room.</summary>
    [Fact]
    public void AnAddressWithANameOrDescription_IsItsStreet()
        => Assert.Equal("4521 Maple Ave, Plano", LocationAddressFormatter.ShortAddress(
            Location("4521 Maple Ave") with { CommonPlaceName = "City Hall", PlaceDescription = "Loading dock" }));

    [Theory]
    [InlineData("STE", "400", "STE 400")]
    [InlineData(null, "Apt 4B", "Apt 4B")]
    [InlineData("BLDG", null, "BLDG")]
    [InlineData(" ", " ", null)]
    public void Unit_IsItsTypeAndNumber(string? type, string? number, string? expected)
        => Assert.Equal(expected, LocationAddressFormatter.Unit(type, number));

    private static LocationDto Location(string? streetLine) =>
        new LocationDto(
            Guid.NewGuid(), 20000, Guid.NewGuid(), "4521", null, "Maple", Guid.NewGuid(), null, "Plano",
            null, null, "75074", null, null, null, null, null, false, null, Guid.NewGuid(), null,
            DateTime.UtcNow, DateTime.UtcNow)
        {
            StreetLine = streetLine,
        };
}
