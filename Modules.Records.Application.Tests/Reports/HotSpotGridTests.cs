using Modules.Records.Application.Reports.Queries;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>The hot-spot grid's cell maths (roadmap 2.8): the same point is always in the same cell, and a cell is its size.</summary>
public sealed class HotSpotGridTests
{
    private const double Austin = 30.2672;

    [Fact]
    public void A_point_is_inside_the_edges_of_the_cell_it_falls_in()
    {
        foreach (var (lat, lng) in new[] { (30.2672, -97.7431), (30.0, -98.0), (29.99999, -97.00001), (-33.8688, 151.2093), (0.0, 0.0) })
        {
            var (row, column) = HotSpotGrid.CellOf(lat, lng, 250, Austin);
            var (south, west, north, east) = HotSpotGrid.Bounds(row, column, 250, Austin);
            Assert.InRange(lat, south - 1e-6, north + 1e-6);
            Assert.InRange(lng, west - 1e-6, east + 1e-6);
        }
    }

    [Fact]
    public void A_cell_is_its_size_tall_everywhere_and_that_wide_at_the_reference_latitude()
    {
        var (row, column) = HotSpotGrid.CellOf(Austin, -97.7431, 500, Austin);
        var (south, west, north, east) = HotSpotGrid.Bounds(row, column, 500, Austin);
        // 500 m of latitude is 0.0044966 degrees; the width in metres at the reference latitude is the same.
        Assert.Equal(500, (north - south) * HotSpotGrid.MetersPerDegree, 0);
        Assert.Equal(500, (east - west) * HotSpotGrid.MetersPerDegree * Math.Cos(Austin * Math.PI / 180), 0);
    }

    [Fact]
    public void Two_points_in_one_cell_share_it_and_a_point_across_the_edge_does_not()
    {
        var (row, column) = HotSpotGrid.CellOf(30.2672, -97.7431, 250, Austin);
        var (south, west, north, east) = HotSpotGrid.Bounds(row, column, 250, Austin);
        var middleLat = (south + north) / 2;
        var middleLng = (west + east) / 2;
        Assert.Equal((row, column), HotSpotGrid.CellOf(middleLat, middleLng, 250, Austin));
        Assert.Equal((row, column), HotSpotGrid.CellOf(middleLat + 0.0001, middleLng - 0.0001, 250, Austin));
        Assert.NotEqual((row, column), HotSpotGrid.CellOf(north + 0.0001, middleLng, 250, Austin));
        Assert.NotEqual((row, column), HotSpotGrid.CellOf(middleLat, east + 0.0001, 250, Austin));
    }

    [Fact]
    public void A_larger_cell_holds_what_a_smaller_one_split()
    {
        Assert.NotEqual(HotSpotGrid.CellOf(30.2672, -97.7431, 100, Austin), HotSpotGrid.CellOf(30.2682, -97.7431, 100, Austin));
        Assert.Equal(HotSpotGrid.CellOf(30.2672, -97.7431, 2000, Austin), HotSpotGrid.CellOf(30.2682, -97.7431, 2000, Austin));
    }

    [Theory]
    [InlineData(30.0, -97.0, true)]
    [InlineData(90.0, 180.0, true)]
    [InlineData(-90.0, -180.0, true)]
    [InlineData(90.1, 0.0, false)]
    [InlineData(0.0, 180.1, false)]
    [InlineData(double.NaN, 0.0, false)]
    [InlineData(0.0, double.PositiveInfinity, false)]
    public void Only_coordinates_the_map_can_place_are_placeable(double latitude, double longitude, bool expected) =>
        Assert.Equal(expected, HotSpotGrid.IsPlaceable(latitude, longitude));

    [Fact]
    public void The_reference_latitude_never_makes_a_cell_of_no_width()
    {
        var (row, column) = HotSpotGrid.CellOf(30, -97, 250, 90);
        var (_, west, _, east) = HotSpotGrid.Bounds(row, column, 250, 90);
        Assert.True(east > west);
        Assert.True(double.IsFinite(east));
    }

    [Theory]
    [InlineData(null, 250)]
    [InlineData("  400 ", 400)]
    [InlineData("99", 250)]
    [InlineData("2001", 250)]
    [InlineData("wide", 250)]
    public void The_cell_size_is_a_whole_number_in_range_otherwise_the_default(string? stored, int expected) =>
        Assert.Equal(expected, HotSpotSettings.CellMeters(stored));

    [Theory]
    [InlineData(null, 28)]
    [InlineData("180", 180)]
    [InlineData("6", 28)]
    [InlineData("181", 28)]
    public void The_window_is_a_whole_number_in_range_otherwise_the_default(string? stored, int expected) =>
        Assert.Equal(expected, HotSpotSettings.WindowDays(stored));

    [Theory]
    [InlineData(null, 5)]
    [InlineData("3", 3)]
    [InlineData("2", 5)]
    [InlineData("0", 5)]
    [InlineData("-4", 5)]
    [InlineData("100", 100)]
    [InlineData("101", 100)]
    [InlineData("150", 100)]
    [InlineData("99999999999999999999", 100)]
    public void The_minimum_count_is_never_below_its_floor(string? stored, int expected) =>
        Assert.Equal(expected, HotSpotSettings.MinimumCount(stored));
}
