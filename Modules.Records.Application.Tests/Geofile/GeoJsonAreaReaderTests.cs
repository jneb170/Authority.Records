using System.Text;
using Modules.Records.Application.Geofile;

namespace Modules.Records.Application.Tests.Geofile;

/// <summary>
/// The GeoJSON import (roadmap 1.12, D16): what a GIS writes is read, each feature with a fault is refused by its number and the others stay,
/// and a file that is not in degrees, names no such property or holds too much is refused whole.
/// </summary>
public sealed class GeoJsonAreaReaderTests
{
    private static readonly AreaPropertyNames Names = new("BEAT", "NAME", "DISTRICT");

    private static string Square(double west, double south, double size = 0.1) => FormattableString.Invariant(
        $"[[[{west},{south}],[{west + size},{south}],[{west + size},{south + size}],[{west},{south + size}],[{west},{south}]]]");

    private static string Feature(string properties, string? geometry = null) =>
        $$$"""{"type":"Feature","properties":{{{properties}}},"geometry":{{{geometry ?? Polygon(Square(-96.8, 33))}}} }""";

    private static string Beat(string code, string? geometry = null) => Feature($$"""{"BEAT":"{{code}}","NAME":"Beat {{code}}","DISTRICT":"D1"}""", geometry);

    private static string Polygon(string coordinates) => $$$"""{"type":"Polygon","coordinates":{{{coordinates}}} }""";

    private static AreaFileContent Read(string text, AreaPropertyNames? names = null) => GeoJsonAreaReader.Read(Encoding.UTF8.GetBytes(text), names ?? Names);

    private static AreaFileContent ReadFeatures(params string[] features) => Read(Collection(features));

    private static string Collection(params string[] features) => $$"""{"type":"FeatureCollection","features":[{{string.Join(',', features)}}]}""";

    /// <summary>A file from before RFC 7946, which names its coordinate system.</summary>
    private static string WithCrs(string name) =>
        Collection(Beat("101")).Replace("\"features\"", "\"crs\":{\"type\":\"name\",\"properties\":{\"name\":\"" + name + "\"}},\"features\"");

    private static AreaImportRefusedException Refused(Action act)
    {
        var refused = Assert.Throws<AreaImportRefusedException>(act);
        Assert.Equal("area.import-refused", refused.Code);
        return refused;
    }

    /// <summary>The message a feature is refused with, beside one that is read.</summary>
    private static string Problem(string feature)
    {
        var content = ReadFeatures(Beat("OK"), feature);
        Assert.Equal("OK", Assert.Single(content.Areas).Code);
        var problem = Assert.Single(content.Refused);
        Assert.Equal(2, problem.Number);
        return problem.Message;
    }

    [Fact]
    public void Areas_are_read_with_their_code_name_parent_shape_and_box()
    {
        var content = ReadFeatures(Beat("101"), Feature("""{"beat":102.0,"NAME":null}""", $$"""{"type":"MultiPolygon","coordinates":[{{Square(-96.7, 33)}},{{Square(-96.5, 33)}}]}"""));

        Assert.Empty(content.Refused);
        Assert.Empty(content.AddressRanges);
        Assert.Equal([("101", "Beat 101", "D1"), ("102", null, null)], content.Areas.Select(a => (a.Code, a.Name, a.ParentCode)));
        Assert.Equal((33d, -96.7, -96.4), (content.Areas[1].Box!.South, content.Areas[1].Box!.West, Math.Round(content.Areas[1].Box!.East, 6)));
        Assert.True(AreaShape.Parse(content.Areas[0].GeometryJson!).Contains(33.05, -96.75));
        Assert.Equal(2, AreaShape.Parse(content.Areas[1].GeometryJson!).Polygons.Count);
    }

    [Theory]
    [InlineData("""{"BEAT":" 101 "}""", "101")]
    [InlineData("""{"BEAT":101}""", "101")]
    [InlineData("""{"BEAT":101.0}""", "101")]
    [InlineData("""{"BEAT":10.5}""", "10.5")]
    [InlineData("""{"BEAT":"007"}""", "007")]
    public void A_code_is_kept_as_the_file_writes_it_and_a_whole_number_without_a_fraction(string properties, string code) =>
        Assert.Equal(code, Assert.Single(Read(Collection(Feature(properties)), new("BEAT", null, null)).Areas).Code);

    [Fact]
    public void Points_are_rounded_to_a_centimeter_and_a_height_and_a_point_drawn_twice_are_left_out()
    {
        var content = ReadFeatures(Beat("101", Polygon(
            "[[[-96.80000000012,33,120.5],[-96.7,33,120],[-96.7,33,120],[-96.7,33.1,119],[-96.8,33.1,119],[-96.8,33,120.5]]]")));

        Assert.Equal("""{"type":"MultiPolygon","coordinates":[[[[-96.8,33],[-96.7,33],[-96.7,33.1],[-96.8,33.1],[-96.8,33]]]]}""", Assert.Single(content.Areas).GeometryJson);
    }

    [Fact]
    public void A_file_with_a_byte_order_mark_and_one_that_says_it_is_wgs_84_are_read()
    {
        var file = WithCrs("urn:ogc:def:crs:OGC:1.3:CRS84");
        Assert.Single(GeoJsonAreaReader.Read((byte[])[0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(file)], Names).Areas);
        Assert.Single(Read(Collection(Beat("101")).Replace("\"features\"", "\"crs\":null,\"features\"")).Areas);
    }

    [Theory]
    [InlineData("urn:ogc:def:crs:EPSG::2276")]
    [InlineData("EPSG:3857")]
    [InlineData("")]
    public void A_file_that_says_it_is_in_another_system_is_refused_whole(string crs)
    {
        var file = WithCrs(crs);
        var refused = Refused(() => Read(file));
        Assert.Contains("WGS 84", refused.Message, StringComparison.Ordinal);
        Assert.Empty(refused.Problems);
    }

    [Fact]
    public void Coordinates_in_feet_or_with_their_axes_swapped_out_of_range_are_refused()
    {
        // Texas North Central, in feet.
        Assert.Contains("degrees", Problem(Beat("102", Polygon("[[[2508000,7100000],[2509000,7100000],[2509000,7101000],[2508000,7100000]]]"))), StringComparison.Ordinal);
        // Latitude first: -96.8 is no latitude.
        Assert.Contains("longitude first", Problem(Beat("102", Polygon("[[[33,-96.8],[33.1,-96.8],[33.1,-96.7],[33,-96.8]]]"))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null", "no shape")]
    [InlineData("""{"type":"Point","coordinates":[-96.8,33]}""", "not a polygon")]
    [InlineData("""{"type":"Polygon","coordinates":[]}""", "no coordinates")]
    [InlineData("""{"type":"Polygon"}""", "no coordinates")]
    [InlineData("""{"type":"MultiPolygon","coordinates":[[]]}""", "no line round it")]
    [InlineData("""{"type":"Polygon","coordinates":[[[-96.8,33],[-96.7,33],[-96.7,33.1],[-96.8,33.1]]]}""", "not closed")]
    [InlineData("""{"type":"Polygon","coordinates":[[[-96.8,33],[-96.7,33],[-96.8,33]]]}""", "fewer than four")]
    [InlineData("""{"type":"Polygon","coordinates":[[]]}""", "fewer than four")]
    [InlineData("""{"type":"Polygon","coordinates":[[["-96.8",33],[-96.7,33],[-96.7,33.1],[-96.8,33]]]}""", "not written as GeoJSON")]
    [InlineData("""{"type":"Polygon","coordinates":[[[-96.8,33],[-96.7,33.1],[-96.7,33],[-96.8,33.1],[-96.8,33]]]}""", "crosses itself")]
    [InlineData("""{"type":"Polygon","coordinates":[[[-96.8,1e999],[-96.7,33],[-96.7,33.1],[-96.8,1e999]]]}""", "")]
    public void A_shape_with_a_fault_is_refused_by_its_number_and_the_others_are_read(string geometry, string says) =>
        Assert.Contains(says, Problem(Beat("102", geometry)), StringComparison.Ordinal);

    [Fact]
    public void A_feature_without_a_usable_code_or_name_is_refused()
    {
        Assert.Contains("no code", Problem(Feature("""{"NAME":"Beat 102"}""")), StringComparison.Ordinal);
        Assert.Contains("no code", Problem(Feature("""{"BEAT":"  ","NAME":"Beat 102"}""")), StringComparison.Ordinal);
        Assert.Contains("longer than 20", Problem(Beat(new string('1', 21))), StringComparison.Ordinal);
        Assert.Contains("longer than 100", Problem(Feature($$"""{"BEAT":"102","NAME":"{{new string('n', 101)}}"}""")), StringComparison.Ordinal);
        Assert.Contains("parent area", Problem(Feature($$"""{"BEAT":"102","NAME":"n","DISTRICT":"{{new string('d', 21)}}"}""")), StringComparison.Ordinal);
        // A character that draws nothing.
        Assert.NotEmpty(Problem(Feature("""{"BEAT":"10\u202E2","NAME":"n"}""")));
        Assert.NotEmpty(Problem("null"));
    }

    [Fact]
    public void Every_feature_of_a_code_used_twice_is_refused_whatever_its_case()
    {
        var content = ReadFeatures(Beat("a1"), Beat("101"), Beat("A1"));

        Assert.Equal("101", Assert.Single(content.Areas).Code);
        Assert.Equal([1, 3], content.Refused.Select(r => r.Number));
        Assert.All(content.Refused, r => Assert.Contains("on 2 features", r.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_part_of_an_area_refused_for_its_shape_or_name_takes_the_other_parts_with_it()
    {
        var content = ReadFeatures(
            Beat("5"), Beat("101"), Beat("5", Polygon("[[[-96.8,33],[-96.7,33],[-96.7,33.1],[-96.8,33.1]]]")),
            Beat("6"), Feature($$"""{"BEAT":6,"NAME":"{{new string('n', 101)}}"}"""));

        Assert.Equal("101", Assert.Single(content.Areas).Code);
        Assert.Equal([1, 3, 4, 5], content.Refused.Select(r => r.Number));
        Assert.Contains("on 2 features", content.Refused[0].Message, StringComparison.Ordinal);
        Assert.Contains("not closed", content.Refused[1].Message, StringComparison.Ordinal);
        Assert.Contains("on 2 features", content.Refused[2].Message, StringComparison.Ordinal);
        Assert.Contains("longer than 100", content.Refused[3].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_in_another_encoding_is_refused_whole_and_no_name_is_lost_unsaid()
    {
        var file = Collection(Feature("""{"BEAT":"101","NAME":"Peña","DISTRICT":"Cañón"}"""));

        Assert.Equal(("Peña", "Cañón"), (Assert.Single(Read(file).Areas).Name, Read(file).Areas[0].ParentCode));
        Assert.Contains("UTF-8", Refused(() => GeoJsonAreaReader.Read(Encoding.Latin1.GetBytes(file), Names)).Message, StringComparison.Ordinal);
        Assert.Contains("UTF-8", Refused(() => GeoJsonAreaReader.Read((byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes(file)], Names)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_hole_is_inside_its_polygon_and_two_parts_written_as_one_are_refused()
    {
        static string Ring(string square) => square[1..^1];
        var outer = Ring(Square(-96.8, 33));

        var area = Assert.Single(ReadFeatures(Beat("101", Polygon($"[{outer},{Ring(Square(-96.78, 33.02, 0.02))}]"))).Areas);
        Assert.False(AreaShape.Parse(area.GeometryJson!).Contains(33.03, -96.77));
        // A hole that starts on the line round it.
        Assert.Single(ReadFeatures(Beat("101", Polygon($"[{outer},[[-96.8,33.05],[-96.78,33.04],[-96.78,33.06],[-96.8,33.05]]]"))).Areas);
        Assert.Contains("lies outside", Problem(Beat("102", Polygon($"[{outer},{Ring(Square(-96.5, 33))}]"))), StringComparison.Ordinal);
        Assert.Contains("lies outside", Problem(Beat("102", Polygon($"[{outer},[[-96.8,33.05],[-96.82,33.04],[-96.82,33.06],[-96.8,33.05]]]"))), StringComparison.Ordinal);
        // The whole polygon as its own hole would hold no point; one whose corners are all on the line round it is a hole like another.
        Assert.Contains("the whole of it", Problem(Beat("102", Polygon($"[{outer},{outer}]"))), StringComparison.Ordinal);
        Assert.Single(ReadFeatures(Beat("101", Polygon($"[{outer},[[-96.75,33],[-96.7,33.05],[-96.8,33.05],[-96.75,33]]]"))).Areas);
        // One that rounding to a centimeter leaves nothing of: the message says so, since a GIS may show no fault.
        Assert.Contains("less than a centimeter", Problem(Beat("102", Polygon($"[{outer},[[-96.75,33.05],[-96.74999999,33.05],[-96.75,33.05000001],[-96.75,33.05]]]"))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_property_no_feature_has_is_a_mistyped_name_and_refuses_the_file()
    {
        var file = Collection(Beat("101"), Beat("102"));

        Assert.Contains("for the code", Refused(() => Read(file, new("BEATS", null, null))).Message, StringComparison.Ordinal);
        Assert.Contains("for the name", Refused(() => Read(file, new("BEAT", "TITLE", null))).Message, StringComparison.Ordinal);
        Assert.Contains("for the parent", Refused(() => Read(file, new("BEAT", null, "SECTOR"))).Message, StringComparison.Ordinal);
        // The message, which may be logged, does not repeat what was typed or what the file holds.
        Assert.DoesNotContain("BEATS", Refused(() => Read(file, new("BEATS", null, null))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"type":"Feature"}""")]
    [InlineData("""{"type":"FeatureCollection"}""")]
    [InlineData("""{"type":"FeatureCollection","features":[]}""")]
    [InlineData("""{"type":"Topology","features":[]}""")]
    [InlineData("""{"type":"FeatureCollection","features":[""")]
    public void A_file_that_is_no_collection_of_features_is_refused(string text) => Refused(() => Read(text));

    [Fact]
    public void When_every_feature_is_refused_the_answer_says_what_was_wrong_with_each()
    {
        var refused = Refused(() => ReadFeatures(Beat("101", "null"), Beat("102", """{"type":"Point","coordinates":[1,2]}""")));

        Assert.Equal([1, 2], refused.Problems.Select(p => p.Number));
        Assert.DoesNotContain("101", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_with_more_areas_or_points_than_a_version_holds_is_refused_whole()
    {
        var areas = Enumerable.Range(1, AreaFileLimits.MaxAreas + 1).Select(n => Beat($"{n}")).ToArray();
        Assert.Equal(AreaFileLimits.MaxAreas, ReadFeatures(areas[..^1]).Areas.Count);
        Assert.Contains("2,000", Refused(() => ReadFeatures(areas)).Message, StringComparison.Ordinal);

        // The points of a feature that is refused anyway count too.
        var points = string.Join(',', Enumerable.Range(0, AreaFileLimits.MaxVertices).Select(n => FormattableString.Invariant($"[{-96 + n / 1e6},{33 + n % 2 / 10.0}]")));
        Assert.Contains("100,000", Refused(() => ReadFeatures(Beat("OK"), Beat("102", Polygon($"[[{points}]]")))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Lines_without_points_count_toward_the_most_a_file_holds()
    {
        var empty = string.Join(',', Enumerable.Repeat("[[]]", AreaFileLimits.MaxVertices / 4 + 1));

        Assert.Contains("100,000", Refused(() => ReadFeatures(Beat("101"), Beat("102", $$"""{"type":"MultiPolygon","coordinates":[{{empty}}]}"""))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"BEAT":"\uD800"}""")]
    [InlineData("""{"BEAT":"101","NAME":"\uD83D."}""")]
    [InlineData("""{"BEAT":"101","NAME":"\uDE00\uD83D"}""")]
    [InlineData("""{"BEAT":"101","NAME":"\uD83D\u0041"}""")]
    [InlineData("""{"BEAT":"101","NAME":"\\\uD83D"}""")]
    [InlineData("""{"BEAT":"101","\udc00 and more":1}""")]
    public void Half_of_an_escaped_character_anywhere_refuses_the_file(string properties) =>
        Assert.Contains("half of an escaped character", Refused(() => ReadFeatures(Beat("102"), Feature(properties))).Message, StringComparison.Ordinal);

    [Fact]
    public void Whole_escaped_characters_and_an_escaped_backslash_are_read()
    {
        var area = Assert.Single(ReadFeatures(Feature("""{"BEAT":"1","NAME":"\uD83D\uDE00 \\uD83D \u00f1","DISTRICT":"D1"}""")).Areas);

        Assert.Equal("😀 \\uD83D ñ", area.Name);
    }

    [Fact]
    public void A_file_made_to_be_slow_ends()
    {
        // Two million names that cannot be read: throwing for each took minutes.
        var halves = string.Join(',', Enumerable.Repeat("\"\\ud800\":0", 1_800_000));
        Assert.Contains("half of an escaped", Refused(() => ReadFeatures(Feature("{" + halves + "}"))).Message, StringComparison.Ordinal);

        // A line of thousands of sides that lie beside each other along both axes is checked, and a file of several is given up: the limit
        // is one for the file.
        var tangled = Enumerable.Range(1, 3).Select(n => Beat($"{n}", Polygon(Zigzag(12_000)))).ToArray();
        Assert.Single(ReadFeatures(tangled[0]).Areas);
        Assert.Contains("too tangled", Refused(() => ReadFeatures(tangled)).Message, StringComparison.Ordinal);
    }

    /// <summary>One line that goes to and fro between two corners, each time a little to the right, and closes round the outside.</summary>
    private static string Zigzag(int points) => "[[" + string.Join(',', Enumerable.Range(0, points)
        .Select(n => FormattableString.Invariant($"[{-96 + n % 2 + n * 1e-6},{33 + n % 2 - n * 1e-6}]"))
        .Append("[-94,32]").Append("[-96.5,32]").Append("[-96.5,33]").Append("[-96,33]")) + "]]";

    [Fact]
    public void A_reading_given_up_stops()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => GeoJsonAreaReader.Read(Encoding.UTF8.GetBytes(Collection(Beat("101"))), Names, cancelled.Token));

        // While the file is read, too, and not only before.
        using var soon = new CancellationTokenSource();
        var budget = new AreaCheckBudget(soon.Token);
        budget.Spend(1);
        soon.Cancel();
        Assert.Throws<OperationCanceledException>(() => budget.Spend(1));
    }
}
