namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// The hot-spot layer's grid (roadmap 2.8): square cells of a chosen side in metres, laid over latitude and longitude. A cell
/// is a row of latitude and a column of longitude: the rows are the same height everywhere, and the columns are as wide
/// as the cell is tall at one reference latitude: the agency's map starting point, or, where it has set none, the middle of
/// the location index. Neither depends on what is counted, so a point falls in the same cell whichever kinds of record the
/// request asks for. Away from the reference latitude a cell is a little narrower or wider than its side: a degree of latitude
/// (about 111 km) changes its width by about one percent. A cell is a grid of its own and not an area of the
/// agency's: a count is of the records inside it, never of a street or a house.
/// </summary>
public static class HotSpotGrid
{
    /// <summary>Metres in a degree of latitude (a sphere of 6,371 km): the same at every latitude to within about half a percent.</summary>
    public const double MetersPerDegree = 111_194.93;

    /// <summary>The widest latitude a reference may have: beyond it a cell's width in longitude is not a useful size.</summary>
    private const double MaxReferenceLatitude = 80;

    /// <summary>A coordinate pair the map can place: latitude within ±90 and longitude within ±180, both finite.</summary>
    public static bool IsPlaceable(double latitude, double longitude) =>
        double.IsFinite(latitude) && double.IsFinite(longitude) && Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180;

    /// <summary>The cell a point falls in.</summary>
    public static (long Row, long Column) CellOf(double latitude, double longitude, int cellMeters, double referenceLatitude)
    {
        var (latStep, lngStep) = Steps(cellMeters, referenceLatitude);
        return ((long)Math.Floor(latitude / latStep), (long)Math.Floor(longitude / lngStep));
    }

    /// <summary>The south, west, north and east edges of a cell, in degrees, to six decimal places (about 10 cm).</summary>
    public static (double South, double West, double North, double East) Bounds(long row, long column, int cellMeters, double referenceLatitude)
    {
        var (latStep, lngStep) = Steps(cellMeters, referenceLatitude);
        return (
            Math.Round(row * latStep, 6),
            Math.Round(column * lngStep, 6),
            Math.Round((row + 1) * latStep, 6),
            Math.Round((column + 1) * lngStep, 6));
    }

    private static (double LatStep, double LngStep) Steps(int cellMeters, double referenceLatitude)
    {
        var reference = Math.Clamp(referenceLatitude, -MaxReferenceLatitude, MaxReferenceLatitude);
        var latStep = cellMeters / MetersPerDegree;
        var lngStep = latStep / Math.Cos(reference * Math.PI / 180);
        return (latStep, lngStep);
    }
}
