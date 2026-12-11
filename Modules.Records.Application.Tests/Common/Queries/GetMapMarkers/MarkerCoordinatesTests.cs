using Modules.Records.Application.Common.Queries.GetMapMarkers;

namespace Modules.Records.Application.Tests.Common.Queries.GetMapMarkers;

/// <summary>
/// The parsing of a location's stored coordinates the analytics map and hot spots share (roadmap 1.21, D21). Its tests
/// were the classic home map's handler tests, removed with that map in classic retirement A1b.
/// </summary>
public sealed class MarkerCoordinatesTests
{
    [Theory]
    [InlineData("39.0,-95.0", 39.0, -95.0)]
    [InlineData(" 30.2672 , -97.7431 ", 30.2672, -97.7431)]
    [InlineData("1e1,2", 10.0, 2.0)]
    public void Reads_latitude_then_longitude_split_on_the_first_comma(string text, double latitude, double longitude)
    {
        Assert.True(MarkerCoordinates.TryParse(text, out var lat, out var lng));
        Assert.Equal((latitude, longitude), (lat, lng));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("39.0")]
    [InlineData("north,west")]
    [InlineData("39.0,-95.0,12")]
    [InlineData("39,0;-95,0")]
    public void Refuses_text_that_is_not_two_numbers(string? text)
    {
        Assert.False(MarkerCoordinates.TryParse(text, out _, out _));
    }

    [Fact]
    public void Checks_no_range_so_an_impossible_point_still_parses()
    {
        // The area map's "Coordinates are valid" item: not enforced here (roadmap 1.12 PR 3 adds the ranges).
        Assert.True(MarkerCoordinates.TryParse("123.0,-400.0", out var lat, out var lng));
        Assert.Equal((123.0, -400.0), (lat, lng));
    }
}
