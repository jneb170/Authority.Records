using System.Globalization;
using System.Text.Json;
using System.Text.Unicode;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>Which of a feature's properties hold what the import needs, by the names the agency's GIS gave them.</summary>
public sealed record AreaPropertyNames(string Code, string? Name, string? ParentCode);

/// <summary>
/// Reads the areas of an RFC 7946 GeoJSON file (roadmap 1.12, D16): a <c>FeatureCollection</c> of <c>Polygon</c> and <c>MultiPolygon</c>
/// features in WGS 84. A feature with a fault is refused by its number and the rest are read; a file that is no such collection, or holds
/// more than <see cref="AreaFileLimits"/> allows, is refused whole. Nothing is repaired or guessed.
/// </summary>
public static class GeoJsonAreaReader
{
    /// <summary>The names under which files from before RFC 7946 say they are in WGS 84, longitude first.</summary>
    private static readonly HashSet<string> Wgs84 = new(StringComparer.OrdinalIgnoreCase)
    {
        "urn:ogc:def:crs:OGC:1.3:CRS84", "urn:ogc:def:crs:OGC::CRS84", "OGC:CRS84", "CRS84", "http://www.opengis.net/def/crs/OGC/1.3/CRS84",
        "EPSG:4326", "urn:ogc:def:crs:EPSG::4326", "http://www.opengis.net/def/crs/EPSG/0/4326",
    };

    public static AreaFileContent Read(ReadOnlyMemory<byte> content, AreaPropertyNames names, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        using var json = Parse(content);
        if (HasHalfACharacter(content.Span))
            throw new AreaImportRefusedException("A text of the file holds half of an escaped character, which nothing can read. Export the layer from your GIS again.");
        var budget = new AreaCheckBudget(cancellationToken);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "FeatureCollection"
            || !root.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array)
            throw new AreaImportRefusedException("The file is not a GeoJSON feature collection. Export the layer from your GIS as GeoJSON (RFC 7946).");
        if (root.TryGetProperty("crs", out var crs) && crs.ValueKind != JsonValueKind.Null && !IsWgs84(crs))
            throw new AreaImportRefusedException("The file says that its coordinates are not WGS 84. Export it again as WGS 84 (EPSG:4326), in degrees.");
        var count = features.GetArrayLength();
        if (count == 0)
            throw new AreaImportRefusedException("The file holds no feature.");
        if (count > AreaFileLimits.MaxAreas)
            throw new AreaImportRefusedException($"The file holds more than {AreaFileLimits.MaxAreas:N0} features, the most a version can. Merge the parts of each area into one feature, or simplify the layer.");
        RequireProperty(features, names.Code, "code", cancellationToken);
        RequireProperty(features, names.Name, "name", cancellationToken);
        RequireProperty(features, names.ParentCode, "parent area's code", cancellationToken);

        var vertices = 0;
        var read = new List<(int Number, AreaContent Area)>();
        var refused = new List<AreaFileProblem>();
        var uses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var number = 0;
        foreach (var feature in features.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            number++;
            var code = Value(feature, names.Code);
            if (code is not null)
                uses[code] = uses.GetValueOrDefault(code) + 1;
            var (area, problem) = ReadFeature(feature, code, names, ref vertices, budget);
            if (area is null)
                refused.Add(new(number, problem!));
            else
                read.Add((number, area));
        }

        // One area drawn as several features: neither is the area, so none is taken, and the version never lacks a part of one unsaid. A
        // feature refused for another fault counts: it may be the part that would be lacking.
        read.RemoveAll(r =>
        {
            if (uses[r.Area.Code] == 1)
                return false;
            refused.Add(new(r.Number, $"Its code, {r.Area.Code}, is on {uses[r.Area.Code]} features. Merge them into one area in your GIS (\"dissolve\")."));
            return true;
        });

        refused.Sort((a, b) => a.Number.CompareTo(b.Number));
        return read.Count > 0
            ? new([.. read.Select(r => r.Area)], [], refused)
            : throw new AreaImportRefusedException("No area could be read: every feature of the file was refused.", refused);
    }

    private static JsonDocument Parse(ReadOnlyMemory<byte> content)
    {
        // Checked first, because the parser takes other bytes inside a text, and the name or parent they stand in would be left out unsaid.
        if (!Utf8.IsValid(content.Span))
            throw new AreaImportRefusedException("The file is not UTF-8 text, as GeoJSON is. Export the layer again with the encoding UTF-8.");
        try
        {
            return JsonDocument.Parse(content.Span.StartsWith("\uFEFF"u8) ? content[3..] : content);
        }
        catch (JsonException)
        {
            throw new AreaImportRefusedException("The file is not JSON text. Export the layer from your GIS as GeoJSON (RFC 7946).");
        }
    }

    /// <summary>
    /// Whether a text or a name in the file, JSON already, holds one half of a character written in two ("\uD83D" alone). Reading such a one,
    /// or looking up a name beside it, throws, and a file of millions of them would keep the server throwing.
    /// </summary>
    private static bool HasHalfACharacter(ReadOnlySpan<byte> json)
    {
        while (json.IndexOf((byte)'\\') is var at and >= 0)
        {
            json = json[(at + 1)..];
            if (json[0] != 'u')
            {
                json = json[1..];
                continue;
            }
            var unit = Unit(json);
            json = json[5..];
            if (!char.IsSurrogate(unit))
                continue;
            if (!char.IsHighSurrogate(unit) || !json.StartsWith("\\u"u8) || !char.IsLowSurrogate(Unit(json[1..])))
                return true;
            json = json[6..];
        }
        return false;

        static char Unit(ReadOnlySpan<byte> escape) => (char)ushort.Parse(escape[1..5], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }

    private static bool IsWgs84(JsonElement crs) =>
        crs.ValueKind == JsonValueKind.Object && crs.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
        && Text(properties, "name") is { } name && Wgs84.Contains(name.Trim());

    /// <summary>A property nobody has is a mistyped name, which would otherwise refuse every feature or leave every name out unsaid.</summary>
    private static void RequireProperty(JsonElement features, string? property, string what, CancellationToken cancellationToken)
    {
        if (property is null)
            return;
        foreach (var feature in features.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Property(feature, property) is not null)
                return;
        }
        throw new AreaImportRefusedException($"No feature of the file has the property you named for the {what}. Look up its name in your GIS.");
    }

    private static (AreaContent? Area, string? Problem) ReadFeature(
        JsonElement feature, string? code, AreaPropertyNames names, ref int vertices, AreaCheckBudget budget)
    {
        // The shape first, so that the points of a feature refused for its code count toward the most a file may hold.
        var (shape, problem) = ReadShape(feature, ref vertices, budget);
        if (shape is null)
            return (null, problem);
        if (Area.CodeRefusal(code) is { } codeRefusal)
            return (null, codeRefusal);
        var name = names.Name is null ? null : Value(feature, names.Name);
        if (Area.NameRefusal(name) is { } nameRefusal)
            return (null, nameRefusal);
        var parentCode = names.ParentCode is null ? null : Value(feature, names.ParentCode);
        if (parentCode is not null && Area.CodeRefusal(parentCode) is not null)
            return (null, $"The code of its parent area is longer than {Area.CodeMaxLength} characters or holds a character that no code can.");
        return (new(code!, name, parentCode, shape.ToGeoJson(), shape.Box), null);
    }

    private static (AreaShape? Shape, string? Problem) ReadShape(JsonElement feature, ref int vertices, AreaCheckBudget budget)
    {
        if (feature.ValueKind != JsonValueKind.Object || !feature.TryGetProperty("geometry", out var geometry) || geometry.ValueKind != JsonValueKind.Object)
            return (null, "It has no shape.");
        var type = Text(geometry, "type");
        if (type is not ("Polygon" or "MultiPolygon"))
            return (null, "Its shape is not a polygon.");
        if (!geometry.TryGetProperty("coordinates", out var coordinates) || coordinates.ValueKind != JsonValueKind.Array || coordinates.GetArrayLength() == 0)
            return (null, "Its shape has no coordinates.");

        var polygons = new List<AreaPolygon>();
        string? problem = null;
        foreach (var polygon in type == "Polygon" ? [coordinates] : (IEnumerable<JsonElement>)coordinates.EnumerateArray())
        {
            if (polygon.ValueKind != JsonValueKind.Array || polygon.GetArrayLength() == 0)
                return (null, "Its shape has a polygon with no line round it.");
            var rings = new List<IReadOnlyList<AreaPoint>>();
            foreach (var ring in polygon.EnumerateArray())
            {
                // Every point of a refused feature is still counted, so a fault in the first line hides no file that holds too much.
                var (points, ringProblem) = ReadRing(ring, ref vertices);
                problem ??= ringProblem;
                if (problem is null)
                    rings.Add(points);
            }
            if (problem is null)
                polygons.Add(new(rings));
        }
        if (problem is null && polygons.SelectMany(p => p.Rings).Any(r => AreaGeometry.CrossesItself(r, budget)))
            problem = "A line of its shape crosses itself or runs back over itself, points less than a centimeter apart being one. Repair the shape in your GIS.";
        // Two parts written as one polygon: the second would be a hole in nothing, and the area would lack that part unsaid.
        if (problem is null && polygons.Any(p => p.Rings.Skip(1).Any(hole => AreaGeometry.LiesOutside(hole, p.Rings[0], budget))))
            problem = "It has a hole that lies outside it or is the whole of it. Parts of one area that lie apart are written as a MultiPolygon: repair the shape in your GIS.";
        return problem is null ? (new AreaShape(polygons), null) : (null, problem);
    }

    private static (IReadOnlyList<AreaPoint> Points, string? Problem) ReadRing(JsonElement ring, ref int vertices)
    {
        // A line counts as the four points it needs, however few it has, so that a file of millions of empty ones is refused as any too large one.
        vertices += ring.ValueKind == JsonValueKind.Array ? Math.Max(4, ring.GetArrayLength()) : 4;
        if (vertices > AreaFileLimits.MaxVertices)
            throw new AreaImportRefusedException($"The file's shapes have more than {AreaFileLimits.MaxVertices:N0} points, the most a version can. Simplify the layer in your GIS.");
        if (ring.ValueKind != JsonValueKind.Array)
            return ([], "Its shape is not written as GeoJSON writes one.");

        var points = new List<AreaPoint>(ring.GetArrayLength());
        foreach (var position in ring.EnumerateArray())
        {
            if (position.ValueKind != JsonValueKind.Array || position.GetArrayLength() < 2 || !TryNumber(position[0], out var longitude) || !TryNumber(position[1], out var latitude))
                return ([], "Its shape is not written as GeoJSON writes one.");
            // Not a number in degrees: a State Plane export in feet, or a file with its axes swapped.
            if (!(Math.Abs(longitude) <= 180 && Math.Abs(latitude) <= 90))
                return ([], "It has a point that is no longitude and latitude. Export the layer as WGS 84 (EPSG:4326), in degrees, longitude first.");
            var point = new AreaPoint(Math.Round(longitude, AreaShape.Decimals), Math.Round(latitude, AreaShape.Decimals));
            // A point drawn twice adds nothing.
            if (points.Count == 0 || points[^1] != point)
                points.Add(point);
        }
        if (points.Count > 0 && points[0] != points[^1])
            return ([], "A line of its shape is not closed: its last point is not its first.");
        return points.Count < 4 ? ([], "A line of its shape, perhaps of a sliver or a hole too small to see, has fewer than four points, its first counted again as its last and points less than a centimeter apart as one.") : (points, null);
    }

    private static bool TryNumber(JsonElement element, out double number)
    {
        number = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out number);
    }

    /// <summary>A feature's property as text: a number as it is written, without a fraction of nothing ("12.0"). Null when it has none.</summary>
    private static string? Value(JsonElement feature, string property)
    {
        if (Property(feature, property) is not { } value)
            return null;
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.TryGetDecimal(out var number) && number == decimal.Truncate(number)
                ? decimal.Truncate(number).ToString(CultureInfo.InvariantCulture)
                : value.GetRawText(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static JsonElement? Property(JsonElement feature, string property)
    {
        if (feature.ValueKind != JsonValueKind.Object || !feature.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return null;
        if (properties.TryGetProperty(property, out var exact))
            return exact;
        foreach (var one in properties.EnumerateObject())
            if (string.Equals(one.Name, property, StringComparison.OrdinalIgnoreCase))
                return one.Value;
        return null;
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
