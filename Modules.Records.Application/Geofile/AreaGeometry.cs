using System.Text;
using System.Text.Json;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>A point in WGS 84 degrees, in GeoJSON's order.</summary>
public readonly record struct AreaPoint(double Longitude, double Latitude);

/// <summary>A polygon's closed rings, its last point the same as its first: the outer one, then its holes.</summary>
public sealed record AreaPolygon(IReadOnlyList<IReadOnlyList<AreaPoint>> Rings);

/// <summary>
/// An area's shape: one polygon, or several (roadmap 1.12, D15). Whether it holds a point is worked out here and not in the database,
/// because none of those the application runs on has spatial types.
/// </summary>
public sealed class AreaShape
{
    /// <summary>Coordinates are kept to this many decimals of a degree, about a centimeter, as GeoJSON files are written.</summary>
    public const int Decimals = 7;

    public AreaShape(IReadOnlyList<AreaPolygon> polygons)
    {
        Polygons = polygons;
        var points = polygons.SelectMany(p => p.Rings[0]).ToList();
        Box = new AreaBox(points.Min(p => p.Latitude), points.Min(p => p.Longitude), points.Max(p => p.Latitude), points.Max(p => p.Longitude));
    }

    public IReadOnlyList<AreaPolygon> Polygons { get; }

    public AreaBox Box { get; }

    /// <summary>
    /// True for a point inside any of the polygons, outside that polygon's holes, or on an edge. An edge two areas share is in both, so
    /// whoever asks for the area of a point takes the first by code (<see cref="AreaGeometry.FirstHolding"/>).
    /// </summary>
    public bool Contains(double latitude, double longitude)
    {
        var point = new AreaPoint(longitude, latitude);
        return Polygons.Any(p => AreaGeometry.PlaceIn(p.Rings[0], point) switch
        {
            RingPlace.Outside => false,
            RingPlace.OnEdge => true,
            _ => p.Rings.Skip(1).All(hole => AreaGeometry.PlaceIn(hole, point) != RingPlace.Inside),
        });
    }

    /// <summary>The shape as a GeoJSON <c>MultiPolygon</c>: the one form it is stored in.</summary>
    public string ToGeoJson()
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("type", "MultiPolygon");
            json.WriteStartArray("coordinates");
            foreach (var polygon in Polygons)
            {
                json.WriteStartArray();
                foreach (var ring in polygon.Rings)
                {
                    json.WriteStartArray();
                    foreach (var point in ring)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(point.Longitude);
                        json.WriteNumberValue(point.Latitude);
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                json.WriteEndArray();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>A shape as <see cref="ToGeoJson"/> wrote it.</summary>
    public static AreaShape Parse(string geoJson) => new([.. Coordinates(geoJson)
        .Select(polygon => new AreaPolygon([.. polygon.Select(ring => (IReadOnlyList<AreaPoint>)[.. ring.Select(p => new AreaPoint(p[0], p[1]))])]))]);

    /// <summary>The numbers of a stored shape: polygons, their rings, the rings' points, each a longitude and a latitude.</summary>
    public static double[][][][] Coordinates(string geoJson)
    {
        using var json = JsonDocument.Parse(geoJson);
        return json.RootElement.GetProperty("coordinates").Deserialize<double[][][][]>()!;
    }
}

/// <summary>Where a point stands to a ring.</summary>
public enum RingPlace
{
    Outside,
    OnEdge,
    Inside,
}

/// <summary>
/// What checking the shapes of a file may still cost, so that one made to have no end has one. It is one for the whole file: a limit for
/// each line would let a file of many lines have it many times over.
/// </summary>
public sealed class AreaCheckBudget(CancellationToken cancellationToken = default)
{
    /// <summary>Sides compared: some seconds' work, and a thousand for each point of the largest file.</summary>
    public const long Most = 100_000_000;

    private long _spent;

    public void Spend(long comparisons)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((_spent += comparisons) > Most)
            throw new AreaImportRefusedException("The lines of the file's shapes are too tangled to be checked. Simplify the layer in your GIS.");
    }
}

/// <summary>The arithmetic of area shapes (roadmap 1.12, D15, D16), on a flat map of degrees: pure, the same answer every time.</summary>
public static class AreaGeometry
{
    /// <summary>Two points nearer than this in degrees, a tenth of a millimeter, are one: far below what a coordinate is kept to.</summary>
    private const double Same = 1e-9;

    /// <summary>The area that holds a point: of several, as on an edge they share, the one whose code sorts first.</summary>
    public static T? FirstHolding<T>(IEnumerable<T> areas, Func<T, string> codeOf, Func<T, AreaShape> shapeOf, double latitude, double longitude)
        where T : class =>
        areas.OrderBy(codeOf, StringComparer.Ordinal).FirstOrDefault(a => shapeOf(a).Contains(latitude, longitude));

    /// <summary>Even-odd: a line from the point crosses the ring an odd number of times when the point is inside.</summary>
    public static RingPlace PlaceIn(IReadOnlyList<AreaPoint> ring, AreaPoint point)
    {
        var inside = false;
        for (var i = 1; i < ring.Count; i++)
        {
            var (from, to) = (ring[i - 1], ring[i]);
            if (IsOn(from, to, point))
                return RingPlace.OnEdge;
            if (from.Latitude > point.Latitude != to.Latitude > point.Latitude
                && point.Longitude < from.Longitude
                    + (to.Longitude - from.Longitude) * (point.Latitude - from.Latitude) / (to.Latitude - from.Latitude))
                inside = !inside;
        }
        return inside ? RingPlace.Inside : RingPlace.Outside;
    }

    private static bool IsOn(AreaPoint from, AreaPoint to, AreaPoint point) =>
        point.Longitude >= Math.Min(from.Longitude, to.Longitude) - Same && point.Longitude <= Math.Max(from.Longitude, to.Longitude) + Same
        && point.Latitude >= Math.Min(from.Latitude, to.Latitude) - Same && point.Latitude <= Math.Max(from.Latitude, to.Latitude) + Same
        && Side(from, to, point) == 0;

    /// <summary>
    /// Whether a hole lies outside the ring it is in, by the first of its points, or else of the middles of its sides, that is not on the
    /// ring's edge. One that is on the edge all round is the ring again, and leaves nothing: it counts as outside.
    /// </summary>
    public static bool LiesOutside(IReadOnlyList<AreaPoint> ring, IReadOnlyList<AreaPoint> other, AreaCheckBudget budget)
    {
        var middles = ring.Zip(ring.Skip(1), (a, b) => new AreaPoint((a.Longitude + b.Longitude) / 2, (a.Latitude + b.Latitude) / 2));
        foreach (var point in ring.Concat(middles))
        {
            // Placing a point by a side is an eighth of the work of comparing two sides.
            budget.Spend(other.Count / 8 + 1);
            if (PlaceIn(other, point) is var place and not RingPlace.OnEdge)
                return place == RingPlace.Outside;
        }
        return true;
    }

    /// <summary>
    /// True when the ring crosses itself, between its points as a bowtie does or at one of them, or goes back over a line it has drawn. One
    /// that only touches itself at a point does not: no part of it is drawn twice, and which side of it a point is on is still plain.
    /// </summary>
    /// <remarks>
    /// Each side is compared with those it lies beside along one axis, the one along which fewer do, so a real boundary of a hundred
    /// thousand points is checked in one pass.
    /// </remarks>
    public static bool CrossesItself(IReadOnlyList<AreaPoint> ring, AreaCheckBudget budget)
    {
        var sides = ring.Count - 1;
        for (var i = 0; i < sides; i++)
            if (GoesBack(ring[i], ring[i + 1], ring[i + 1 == sides ? 1 : i + 2]))
                return true;

        Func<AreaPoint, double> along = Crowding(ring, p => p.Longitude) <= Crowding(ring, p => p.Latitude) ? p => p.Longitude : p => p.Latitude;
        var starts = new double[sides];
        var ends = new double[sides];
        var order = new int[sides];
        for (var i = 0; i < sides; i++)
        {
            var (one, other) = (along(ring[i]), along(ring[i + 1]));
            (starts[i], ends[i], order[i]) = (Math.Min(one, other), Math.Max(one, other), i);
        }
        Array.Sort((double[])starts.Clone(), order);

        for (var a = 0; a < sides; a++)
        {
            var i = order[a];
            var b = a + 1;
            for (; b < sides && starts[order[b]] <= ends[i] + Same; b++)
            {
                var j = order[b];
                var apart = Math.Abs(i - j);
                if (apart != 1 && apart != sides - 1 && Cross(ring, i, j, budget))
                    return true;
            }
            budget.Spend(b - a);
        }
        return false;
    }

    /// <summary>How many sides, on average, lie beside any one place along the axis.</summary>
    private static double Crowding(IReadOnlyList<AreaPoint> ring, Func<AreaPoint, double> along)
    {
        double length = 0, least = double.MaxValue, most = double.MinValue;
        for (var i = 1; i < ring.Count; i++)
        {
            var at = along(ring[i]);
            length += Math.Abs(at - along(ring[i - 1]));
            (least, most) = (Math.Min(least, at), Math.Max(most, at));
        }
        return most > least ? length / (most - least) : double.MaxValue;
    }

    /// <summary>The line turns round at its middle point and runs back over itself.</summary>
    private static bool GoesBack(AreaPoint from, AreaPoint middle, AreaPoint to)
    {
        var (backLongitude, backLatitude) = (from.Longitude - middle.Longitude, from.Latitude - middle.Latitude);
        var (onLongitude, onLatitude) = (to.Longitude - middle.Longitude, to.Latitude - middle.Latitude);
        if (backLongitude * onLongitude + backLatitude * onLatitude <= 0)
            return false;
        var back = backLongitude * backLongitude + backLatitude * backLatitude;
        var on = onLongitude * onLongitude + onLatitude * onLatitude;
        // How far the nearer end is from the other line.
        return on <= back ? Side(middle, from, to) == 0 : Side(middle, to, from) == 0;
    }

    /// <summary>
    /// Two sides, given by the points they start at, cross or lie on each other for some length, or the ring passes at the start of one
    /// through the other.
    /// </summary>
    private static bool Cross(IReadOnlyList<AreaPoint> ring, int one, int other, AreaCheckBudget budget)
    {
        var (a, b, c, d) = (ring[one], ring[one + 1], ring[other], ring[other + 1]);
        if (Math.Max(a.Longitude, b.Longitude) < Math.Min(c.Longitude, d.Longitude) - Same
            || Math.Max(c.Longitude, d.Longitude) < Math.Min(a.Longitude, b.Longitude) - Same
            || Math.Max(a.Latitude, b.Latitude) < Math.Min(c.Latitude, d.Latitude) - Same
            || Math.Max(c.Latitude, d.Latitude) < Math.Min(a.Latitude, b.Latitude) - Same)
            return false;
        var (cSide, dSide) = (Side(a, b, c), Side(a, b, d));
        if (cSide * dSide > 0)
            return false;
        var (aSide, bSide) = (Side(c, d, a), Side(c, d, b));
        if (aSide * bSide > 0)
            return false;
        if (cSide * dSide < 0 && aSide * bSide < 0)
            return true;
        if ((cSide, dSide, aSide, bSide) == (0, 0, 0, 0))
        {
            // On one line: they share more than a point when they overlap along it.
            Func<AreaPoint, double> along = Math.Abs(b.Longitude - a.Longitude) >= Math.Abs(b.Latitude - a.Latitude) ? p => p.Longitude : p => p.Latitude;
            if (Math.Min(Math.Max(along(a), along(b)), Math.Max(along(c), along(d)))
                - Math.Max(Math.Min(along(a), along(b)), Math.Min(along(c), along(d))) > Same)
                return true;
        }
        // They touch. The points they end at are the starts of the next sides, and are looked at with those.
        budget.Spend(20);
        return (aSide == 0 && PassesThrough(ring, one, other)) || (cSide == 0 && PassesThrough(ring, other, one));
    }

    /// <summary>
    /// The ring goes, at the start of one of its sides, from one side of another to the other. Where both start at that point, it does when
    /// just one of the two lines the second makes there lies between the two the first makes.
    /// </summary>
    private static bool PassesThrough(IReadOnlyList<AreaPoint> ring, int at, int line)
    {
        var (point, start, end) = (ring[at], ring[line], ring[line + 1]);
        if (point == end || !IsOn(start, end, point))
            return false;
        var (before, after) = (Before(at), ring[at + 1]);
        return point == start
            ? IsBetween(point, before, after, Before(line)) != IsBetween(point, before, after, end)
            : Side(start, end, before) * Side(start, end, after) < 0;

        AreaPoint Before(int index) => ring[index == 0 ? ring.Count - 2 : index - 1];
    }

    /// <summary>Seen from a point, and turning left, a third comes after the first and before the second.</summary>
    private static bool IsBetween(AreaPoint from, AreaPoint first, AreaPoint second, AreaPoint third) =>
        Turn(from, first, second) > 0
            ? Turn(from, first, third) > 0 && Turn(from, third, second) > 0
            : !(Turn(from, second, third) >= 0 && Turn(from, third, first) >= 0);

    /// <summary>
    /// 1 when one turns left from the first point to the second, seen from another, -1 for right, 0 when they are on one line with it. In
    /// decimal, which holds the decimals of a coordinate exactly: two lines can leave a point a hair apart.
    /// </summary>
    private static int Turn(AreaPoint from, AreaPoint first, AreaPoint second)
    {
        var (longitude, latitude) = ((decimal)from.Longitude, (decimal)from.Latitude);
        return Math.Sign(((decimal)first.Longitude - longitude) * ((decimal)second.Latitude - latitude)
                         - ((decimal)first.Latitude - latitude) * ((decimal)second.Longitude - longitude));
    }

    /// <summary>Which side of the line through two points a third is on: 1, -1, or 0 when it is on the line.</summary>
    private static int Side(AreaPoint from, AreaPoint to, AreaPoint point)
    {
        var (longitude, latitude) = (to.Longitude - from.Longitude, to.Latitude - from.Latitude);
        var distance = (longitude * (point.Latitude - from.Latitude) - latitude * (point.Longitude - from.Longitude))
                       / Math.Sqrt(longitude * longitude + latitude * latitude);
        return Math.Abs(distance) <= Same ? 0 : Math.Sign(distance);
    }

    /// <summary>How far a box is from a point, in meters: 0 for a point in it.</summary>
    public static double MetersFrom(AreaBox box, double latitude, double longitude)
    {
        const double meters = Reports.Queries.HotSpotGrid.MetersPerDegree;
        var north = (Math.Clamp(latitude, box.South, box.North) - latitude) * meters;
        var east = (Math.Clamp(longitude, box.West, box.East) - longitude) * meters * Math.Cos(latitude * Math.PI / 180);
        return Math.Sqrt(north * north + east * east);
    }
}
