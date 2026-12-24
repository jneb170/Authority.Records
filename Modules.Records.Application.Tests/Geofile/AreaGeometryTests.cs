using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Tests.Geofile;

/// <summary>
/// Which area holds a point (roadmap 1.12, D15): worked out in the application, the same way for a pin on a shared edge every time, and the check
/// that keeps a shape whose inside cannot be told out of a version.
/// </summary>
public sealed class AreaGeometryTests
{
    private static List<AreaPoint> Ring(params (double Longitude, double Latitude)[] points) =>
        [.. points.Select(p => new AreaPoint(p.Longitude, p.Latitude)), new(points[0].Longitude, points[0].Latitude)];

    private static List<AreaPoint> Square(double west, double south, double size) =>
        Ring((west, south), (west + size, south), (west + size, south + size), (west, south + size));

    private static AreaShape Shape(params List<AreaPoint>[] rings) => new([new AreaPolygon(rings)]);

    private sealed record Beat(string Code, AreaShape Shape);

    private static string? Holding(double latitude, double longitude, params Beat[] beats) =>
        AreaGeometry.FirstHolding(beats, b => b.Code, b => b.Shape, latitude, longitude)?.Code;

    [Fact]
    public void A_point_is_in_a_shape_or_out_of_it_by_latitude_then_longitude()
    {
        var plano = Shape(Square(-96.8, 33.0, 0.1));

        Assert.True(plano.Contains(33.05, -96.75));
        Assert.False(plano.Contains(-96.75, 33.05));
        Assert.False(plano.Contains(33.05, -96.85));
        Assert.False(plano.Contains(33.11, -96.75));
        Assert.Equal(new AreaBox(33.0, -96.8, 33.1, -96.7), plano.Box with { East = Math.Round(plano.Box.East, 6), North = Math.Round(plano.Box.North, 6) });
    }

    [Fact]
    public void A_shape_that_bends_inward_does_not_hold_what_lies_in_the_bend()
    {
        // A "U": the opening is between its arms.
        var u = Shape(Ring((0, 0), (3, 0), (3, 3), (2, 3), (2, 1), (1, 1), (1, 3), (0, 3)));

        Assert.True(u.Contains(2, 0.5));
        Assert.True(u.Contains(2, 2.5));
        Assert.True(u.Contains(0.5, 1.5));
        Assert.False(u.Contains(2, 1.5));
        // Level with a corner, where a careless count of crossings goes wrong.
        Assert.False(u.Contains(1, 5));
        Assert.False(u.Contains(3, -1));
        Assert.False(u.Contains(1, -1));
    }

    [Fact]
    public void A_hole_is_no_part_of_the_area_and_its_edge_is()
    {
        var ring = Shape(Square(0, 0, 10), Square(4, 4, 2));

        Assert.False(ring.Contains(5, 5));
        Assert.True(ring.Contains(4, 5));
        Assert.True(ring.Contains(3, 5));
        // The town in the hole has an area of its own.
        Assert.Equal("ENCLAVE", Holding(5, 5, new Beat("AROUND", ring), new Beat("ENCLAVE", Shape(Square(4, 4, 2)))));
    }

    [Fact]
    public void An_area_of_two_parts_holds_what_is_in_either()
    {
        var parts = new AreaShape([new([Square(0, 0, 1)]), new([Square(5, 5, 1)])]);

        Assert.True(parts.Contains(0.5, 0.5));
        Assert.True(parts.Contains(5.5, 5.5));
        Assert.False(parts.Contains(3, 3));
        Assert.Equal(new AreaBox(0, 0, 6, 6), parts.Box);
    }

    [Fact]
    public void A_point_on_an_edge_two_areas_share_is_in_the_one_whose_code_sorts_first_whatever_the_order()
    {
        var (left, right) = (new Beat("102", Shape(Square(0, 0, 1))), new Beat("101", Shape(Square(1, 0, 1))));

        Assert.Equal("101", Holding(0.5, 1, left, right));
        Assert.Equal("101", Holding(0.5, 1, right, left));
        // The corner both share, too.
        Assert.Equal("101", Holding(0, 1, left, right));
        Assert.Equal("102", Holding(0.5, 0.999, left, right));
        Assert.Null(Holding(0.5, 2.5, left, right));
    }

    [Fact]
    public void Points_along_a_slanted_shared_edge_leave_no_gap_and_a_near_one_is_not_on_it()
    {
        // A road at a slant between two beats, in coordinates as files write them.
        (double, double) south = (-96.7123457, 33.0012346), north = (-96.6987653, 33.0987654);
        var west = new Beat("B", Shape(Ring(south, north, (-96.8, 33.0987654), (-96.8, 33.0012346))));
        var east = new Beat("A", Shape(Ring(south, (-96.6, 33.0012346), (-96.6, 33.0987654), north)));

        for (var i = 0; i <= 1000; i++)
        {
            var latitude = south.Item2 + (north.Item2 - south.Item2) * i / 1000;
            var longitude = south.Item1 + (north.Item1 - south.Item1) * i / 1000;
            Assert.Equal("A", Holding(latitude, longitude, west, east));
            Assert.Equal("B", Holding(latitude, longitude - 0.00001, west, east));
        }
    }

    [Fact]
    public void A_bowtie_crosses_itself_and_a_plain_shape_does_not()
    {
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (2, 2), (2, 0), (0, 2)), new()));
        Assert.False(AreaGeometry.CrossesItself(Square(0, 0, 1), new()));
        Assert.False(AreaGeometry.CrossesItself(Ring((0, 0), (3, 0), (3, 3), (2, 3), (2, 1), (1, 1), (1, 3), (0, 3)), new()));
    }

    [Fact]
    public void A_shape_that_runs_back_over_itself_is_refused_and_one_that_touches_itself_at_a_point_is_not()
    {
        // A spike out and back along one line, with and without points on the way.
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (1, 0), (1, 1), (1, 2), (1, 1), (0, 1)), new()));
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (1, 0), (1, 2), (1, 1), (0, 1)), new()));
        // Two sides on one line for some length, far apart in the ring.
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (4, 0), (4, 1), (3, 1), (3, 0), (2, 0), (2, 1), (0, 1)), new()));
        // Two squares that meet in one corner, drawn in one line.
        Assert.False(AreaGeometry.CrossesItself(Ring((0, 0), (1, 0), (1, 1), (2, 1), (2, 2), (1, 2), (1, 1), (0, 1)), new()));
        // One that comes to the middle of another of its sides and turns back.
        Assert.False(AreaGeometry.CrossesItself(Ring((0, 0), (4, 0), (4, 2), (2, 0), (0, 2)), new()));
        // Points along a straight side are no fault.
        Assert.False(AreaGeometry.CrossesItself(Ring((0, 0), (1, 0), (2, 0), (3, 0), (3, 1), (0, 1)), new()));
    }

    /// <summary>Its points hide none of these: what such a line draws twice would be outside the area, and nothing would say so.</summary>
    [Fact]
    public void A_shape_that_crosses_itself_at_one_of_its_points_is_refused()
    {
        // Two squares that meet in one corner, the line going straight on there; in every order of its points, and the other way round.
        (double, double)[] squares = [(0, 0), (1, 0), (1, 1), (1, 2), (2, 2), (2, 1), (1, 1), (0, 1)];
        for (var first = 0; first < squares.Length; first++)
        {
            (double, double)[] turned = [.. squares[first..], .. squares[..first]];
            Assert.True(AreaGeometry.CrossesItself(Ring(turned), new()));
            Assert.True(AreaGeometry.CrossesItself(Ring([.. turned.Reverse()]), new()));
        }
        // Through the middle of a side, at a point that side does not have.
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (10, 0), (10, 5), (5, 5), (5, 0), (5, -5), (0, -5)), new()));
        // A bowtie with a point where it crosses, once and twice.
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (1, 1), (2, 2), (2, 0), (0, 2)), new()));
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (1, 1), (2, 2), (2, 0), (1, 1), (0, 2)), new()));
        // The square in the middle is drawn twice.
        Assert.True(AreaGeometry.CrossesItself(Ring((0, 0), (2, 0), (2, 1), (1, 1), (1, 3), (3, 3), (3, 1), (2, 1), (2, 2), (1, 2), (0, 2)), new()));
    }

    [Fact]
    public void Many_corners_at_one_point_are_no_crossing_and_one_out_of_turn_is()
    {
        // Petals round one point, drawn one after another; then with two of them in the other order, none lying on another.
        static (double, double) At(double degrees) => (Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));
        var petals = Enumerable.Range(0, 12).SelectMany(n => new[] { (0d, 0d), At(n * 30), At(n * 30 + 20) }).ToArray();

        Assert.False(AreaGeometry.CrossesItself(Ring(petals), new()));
        Assert.True(AreaGeometry.CrossesItself(Ring([.. petals[..3], .. petals[6..9], .. petals[3..6], .. petals[9..]]), new()));
    }

    [Fact]
    public void A_boundary_of_the_most_points_a_file_may_have_is_checked_without_giving_up()
    {
        // A circle with a small wave: no two sides cross.
        var points = new (double, double)[AreaFileLimits.MaxVertices - 1];
        for (var i = 0; i < points.Length; i++)
        {
            var angle = 2 * Math.PI * i / points.Length;
            var radius = 1 + 0.01 * Math.Sin(angle * 40);
            points[i] = (radius * Math.Cos(angle), radius * Math.Sin(angle));
        }

        Assert.False(AreaGeometry.CrossesItself(Ring(points), new()));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => AreaGeometry.CrossesItself(Ring(points), new(cancelled.Token)));
    }

    [Fact]
    public void A_shape_is_stored_and_read_back_as_it_was()
    {
        var shape = new AreaShape([new([Square(-96.8, 33, 0.5), Square(-96.7, 33.1, 0.1)]), new([Square(-90, 30, 1)])]);
        var text = shape.ToGeoJson();
        var back = AreaShape.Parse(text);

        Assert.StartsWith("{\"type\":\"MultiPolygon\",\"coordinates\":[[[[-96.8,33],", text, StringComparison.Ordinal);
        Assert.Equal(text, back.ToGeoJson());
        Assert.Equal(shape.Box, back.Box);
        Assert.Equal([2, 1], AreaShape.Coordinates(text).Select(p => p.Length));
    }

    [Fact]
    public void How_far_a_box_is_from_a_point_is_nothing_inside_it()
    {
        var box = new AreaBox(33, -97, 33.2, -96.5);

        Assert.Equal(0, AreaGeometry.MetersFrom(box, 33.1, -96.7));
        // A degree of latitude is about 111 km.
        Assert.InRange(AreaGeometry.MetersFrom(box, 32, -96.7), 110_000, 112_500);
        // A degree of longitude at 33 north is about 93 km.
        Assert.InRange(AreaGeometry.MetersFrom(box, 33.1, -98), 92_000, 94_500);
    }
}
