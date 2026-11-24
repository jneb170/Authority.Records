using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;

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

    private static LocationDto Location(string? streetLine) =>
        new LocationDto(
            Guid.NewGuid(), 20000, Guid.NewGuid(), "4521", null, "Maple", Guid.NewGuid(), null, "Plano",
            null, null, "75074", null, null, null, null, null, false, null, Guid.NewGuid(), null,
            DateTime.UtcNow, DateTime.UtcNow)
        {
            StreetLine = streetLine,
        };
}
