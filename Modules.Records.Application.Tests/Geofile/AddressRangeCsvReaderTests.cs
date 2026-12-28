using System.Text;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Geofile;

/// <summary>
/// The address range import (roadmap 1.12, D16): a dispatch center's table is read line by line, a line with a fault is refused by the number a
/// spreadsheet shows, and a table that would put addresses in the wrong area is refused whole.
/// </summary>
public sealed class AddressRangeCsvReaderTests
{
    private const string Header = "PreDirection,StreetName,StreetType,PostDirection,FromNumber,ToNumber,Side,City,Zip,AreaCode";

    private static AreaFileContent Read(params string[] lines) => AddressRangeCsvReader.Read(Encoding.UTF8.GetBytes(string.Join("\r\n", lines)));

    private static string Refused(params string[] lines) => Assert.Throws<AreaImportRefusedException>(() => Read(lines)).Message;

    /// <summary>The message the third line is refused with, beside one that is read.</summary>
    private static string Problem(string line)
    {
        var content = Read(Header, ",OK,St,,1,99,Both,Plano,75074,OK", line);
        Assert.Equal("OK", Assert.Single(content.Areas).Code);
        var problem = Assert.Single(content.Refused);
        Assert.Equal(3, problem.Number);
        return problem.Message;
    }

    [Fact]
    public void A_line_is_the_numbers_of_a_street_in_an_area_with_the_keys_a_location_is_matched_by()
    {
        var content = Read(Header, "E,15th,Street,,1000,1899,odd,Plano,75074-1234,101", "East,15th,St,,1000,1898,E,PLANO,75074,102");

        Assert.Empty(content.Refused);
        Assert.Equal([("101", null, null), ("102", null, null)], content.Areas.Select(a => (a.Code, a.Name, a.ParentCode)));
        Assert.All(content.Areas, a => Assert.True(a is { GeometryJson: null, Box: null }));
        var (odd, even) = (content.AddressRanges[0], content.AddressRanges[1]);
        Assert.Equal((1000, 1899, AddressRangeSides.Odd, "Plano", "75074", "101"), (odd.FromNumber, odd.ToNumber, odd.Side, odd.City, odd.Zip, odd.AreaCode));
        Assert.Equal(AddressRangeSides.Even, even.Side);
        // "E 15th Street" and "East 15th St" are one street, by the location index's own key.
        Assert.Equal(odd.StreetKey, even.StreetKey);
        Assert.Equal(LocationMatchKeyBuilder.Street("E", "15th", "St", null), odd.StreetKey);
        Assert.Equal(odd.CityKey, even.CityKey);
    }

    [Fact]
    public void Columns_are_known_in_any_order_case_and_spacing_and_names_and_parents_are_read()
    {
        var content = Read("area code,Area name,Parent code,zip,SIDE,to number,from_number,street name", "101,Downtown,D1,75074,Both,99,1,Main", "101,,,75074,Both,199,100,Main");

        Assert.Equal([("101", "Downtown", "D1")], content.Areas.Select(a => (a.Code, a.Name!, a.ParentCode!)));
        Assert.Equal([(1, 99), (100, 199)], content.AddressRanges.Select(r => (r.FromNumber, r.ToNumber)));
    }

    [Theory]
    [InlineData("StreetName,FromNumber,ToNumber,Side,AreaCode", "City or Zip")]
    [InlineData("StreetName,FromNumber,ToNumber,City,AreaCode", "Side")]
    [InlineData("StreetName,FromNumber,ToNumber,Side,City,AreaCode,Remarks", "Column 7")]
    [InlineData("StreetName,FromNumber,ToNumber,Side,Zip,AreaCode,Zip+4", "Column 7")]
    [InlineData("StreetName,FromNumber,ToNumber,Side,City,AreaCode_2", "Column 6")]
    [InlineData("StreetName,StreetName,FromNumber,ToNumber,Side,City,AreaCode", "twice")]
    [InlineData("101,Main,1,99", "Column 1")]
    public void A_table_without_a_column_it_needs_or_with_one_not_known_is_refused_whole(string header, string says)
    {
        var message = Refused(header, "Main,1,99,Both,Plano,101");
        Assert.Contains(says, message, StringComparison.Ordinal);
        // What the file wrote is not repeated: the message may be logged.
        Assert.DoesNotContain("Remarks", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(",,St,,1,99,Both,Plano,75074,102", "names no street")]
    [InlineData(",--,St,,1,99,Both,Plano,75074,102", "no letter or digit")]
    [InlineData(",Main,St,,,99,Both,Plano,75074,102", "whole numbers")]
    [InlineData(",Main,St,,1A,99,Both,Plano,75074,102", "whole numbers")]
    [InlineData(",Main,St,,-1,99,Both,Plano,75074,102", "whole numbers")]
    [InlineData(",Main,St,,1,9999999999,Both,Plano,75074,102", "whole numbers")]
    [InlineData(",Main,St,,99,1,Both,Plano,75074,102", "lower than its first")]
    [InlineData(",Main,St,,1,99,Left,Plano,75074,102", "Odd, Even or Both")]
    [InlineData(",Main,St,,1,99,,Plano,75074,102", "Odd, Even or Both")]
    [InlineData(",Main,St,,2,2,Odd,Plano,75074,102", "not on the side")]
    [InlineData(",Main,St,,1,99,Both,,,102", "neither a city nor a ZIP")]
    [InlineData(",Main,St,,1,99,Both,Plano,7574,102", "ZIP code")]
    [InlineData(",Main,St,,1,99,Both,Plano,75074,", "names no area")]
    [InlineData(",Main,St,,1,99,Both,Plano,75074,123456789012345678901", "longer than 20")]
    [InlineData(",Main,St,,1,99,Both,Plano,102", "9 fields")]
    [InlineData(",Main,St,,1,99,Both,Plano,75074,102,extra", "11 fields")]
    [InlineData(",\"Ma\"\"in\",St,,1,99,Both,Plano,75074,102", "quotation mark")]
    [InlineData(",Ma\u202Ein,St,,1,99,Both,Plano,75074,102", "draws nothing")]
    public void A_line_with_a_fault_is_refused_by_its_number_and_the_others_are_read(string line, string says) =>
        Assert.Contains(says, Problem(line), StringComparison.Ordinal);

    [Theory]
    // Beside each other, on the two sides, in two towns, or on two streets of one name.
    [InlineData(",Main,St,,1,99,Both,Plano,75074,101", ",Main,St,,100,199,Both,Plano,75074,102", false)]
    [InlineData(",Main,St,,1,99,Odd,Plano,75074,101", ",Main,St,,2,98,Even,Plano,75074,102", false)]
    [InlineData(",Main,St,,1,99,Both,Plano,,101", ",Main,St,,1,99,Both,Allen,,102", false)]
    [InlineData(",Main,St,,1,99,Both,,75074,101", ",Main,St,,1,99,Both,,75013,102", false)]
    // One says the town and the other the ZIP code: perhaps two towns.
    [InlineData(",Main,St,,1,99,Both,Plano,,101", ",Main,St,,1,99,Both,,75074,102", false)]
    [InlineData("N,Main,St,,1,99,Both,Plano,75074,101", "S,Main,St,,1,99,Both,Plano,75074,102", false)]
    // The one number both hold is on the other side.
    [InlineData(",Main,St,,1,100,Odd,Plano,75074,101", ",Main,St,,100,199,Both,Plano,75074,102", false)]
    // One area said twice is no quarrel.
    [InlineData(",Main,St,,1,99,Both,Plano,75074,101", ",Main,St,,50,199,Both,Plano,75074,101", false)]
    // In two areas at once.
    [InlineData(",Main,St,,1,99,Both,Plano,75074,101", ",Main,Street,,99,199,Both,Plano,75074,102", true)]
    [InlineData(",Main,St,,1,99,Odd,Plano,75074,101", ",Main,St,,51,199,Both,,75074,102", true)]
    [InlineData(",Main,St,,1,999,Both,PLANO,75074,101", ",Main,St,,500,500,Even,Plano,,102", true)]
    public void Numbers_two_lines_put_in_different_areas_are_taken_from_neither(string one, string other, bool refused)
    {
        var content = Read(Header, one, other, ",Elm,St,,1,99,Both,Plano,75074,103");

        Assert.Equal(refused ? [2, 3] : Array.Empty<int>(), content.Refused.Select(r => r.Number));
        Assert.Equal(refused ? 1 : 3, content.AddressRanges.Count);
        if (refused)
            Assert.Contains("line 3 puts in another area", content.Refused[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_area_named_two_ways_keeps_the_first_and_one_spelling_of_its_code()
    {
        var content = Read(Header + ",AreaName,ParentCode", ",Main,St,,1,99,Both,Plano,75074,a1,Downtown,D1", ",Elm,St,,1,99,Both,Plano,75074,A1,downtown,D1", ",Oak,St,,1,99,Both,Plano,75074,A1,Downtown,d1");

        Assert.Equal(3, Assert.Single(content.Refused).Number);
        Assert.Contains("another name than line 2", content.Refused[0].Message, StringComparison.Ordinal);
        Assert.Equal(("a1", "Downtown"), (Assert.Single(content.Areas).Code, content.Areas[0].Name));
        Assert.All(content.AddressRanges, r => Assert.Equal("a1", r.AreaCode));
    }

    [Fact]
    public void A_line_refused_for_the_name_of_its_area_still_says_that_anothers_numbers_may_be_wrong()
    {
        var content = Read(Header + ",AreaName", ",Elm,St,,1,99,Both,Plano,75074,B,North", ",Main,St,,1,99,Both,Plano,75074,B,Nrth", ",Main,St,,1,99,Both,Plano,75074,A,South");

        Assert.Equal([3, 4], content.Refused.Select(r => r.Number));
        Assert.All(content.Refused, r => Assert.Contains("puts in another area", r.Message, StringComparison.Ordinal));
        Assert.Equal("Elm", Assert.Single(content.AddressRanges).StreetName);
    }

    [Fact]
    public void Empty_columns_a_spreadsheet_writes_after_the_last_are_passed_over_and_one_with_something_in_it_is_not()
    {
        var content = Read(
            Header + ",, ,", ",Main,St,,1,99,Both,Plano,75074,101,,,", ",Elm,St,,1,99,Both,Plano,75074,101", ",Oak,St,,1,99,Both,Plano,75074,101,see map,,",
            ",Ash,St,,1,99,Both,Plano,75074,101,");

        Assert.Equal(["Main", "Elm"], content.AddressRanges.Select(r => r.StreetName));
        Assert.Equal([4, 5], content.Refused.Select(r => r.Number));
        Assert.Contains("a column that the header does not name", content.Refused[0].Message, StringComparison.Ordinal);
        Assert.Contains("11 fields and the header has 13", content.Refused[1].Message, StringComparison.Ordinal);
        // One between two that have names is not passed over: what stands in it may have been a direction.
        Assert.Contains("Column 2", Refused("StreetName,,FromNumber,ToNumber,Side,City,AreaCode", "Main,,1,99,Both,Plano,101"), StringComparison.Ordinal);
    }

    [Fact]
    public void Quoted_fields_blank_lines_and_line_breaks_keep_the_numbers_a_spreadsheet_shows()
    {
        var content = AddressRangeCsvReader.Read((byte[])[0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(
            Header + "\n\n,\"Main\",St,,1,99,Both,\"Plano\",75074,101\n,,,,,,,,,\n,\"Elm\nwood\",St,,1,99,Both,Plano,75074,101\n,Oak,St,,5,1,Both,Plano,75074,101")]);

        Assert.Equal("Main", content.AddressRanges[0].StreetName);
        // The header is 1, the blank lines are 2 and 4, and the street written on two lines is one row, 5.
        Assert.Equal([5, 6], content.Refused.Select(r => r.Number));
    }

    [Fact]
    public void A_table_that_cannot_be_read_as_one_is_refused()
    {
        Assert.Contains("empty", Refused(""), StringComparison.Ordinal);
        Assert.Contains("no line", Refused(Header), StringComparison.Ordinal);
        Assert.Contains("never closed", Refused(Header, ",\"Main,St,,1,99,Both,Plano,75074,101"), StringComparison.Ordinal);
        Assert.Contains("UTF-8", Assert.Throws<AreaImportRefusedException>(() => AddressRangeCsvReader.Read([0x50, 0xE9, 0x2C])).Message, StringComparison.Ordinal);
        var refused = Assert.Throws<AreaImportRefusedException>(() => Read(Header, ",Main,St,,9,1,Both,Plano,75074,101"));
        Assert.Equal(2, Assert.Single(refused.Problems).Number);
    }

    [Fact]
    public void A_table_at_the_limit_is_read_and_one_line_more_is_refused()
    {
        var lines = Enumerable.Range(0, AreaFileLimits.MaxAddressRanges)
            .Select(n => $",Street {n / 50},St,,{n % 50 * 100},{n % 50 * 100 + 99},Both,Plano,75074,{n % 1500}").Prepend(Header).ToList();

        Assert.Equal(AreaFileLimits.MaxAddressRanges, Read([.. lines]).AddressRanges.Count);
        Assert.Contains("50,000", Refused([.. lines, ",Main,St,,1,99,Both,Plano,75074,101"]), StringComparison.Ordinal);
        Assert.Contains("2,000", Refused([Header, .. Enumerable.Range(0, AreaFileLimits.MaxAreas + 1).Select(n => $",Main,St,,{n},{n},Both,Plano,75074,A{n}")]), StringComparison.Ordinal);
    }

    [Fact]
    public void Ranges_piled_on_one_street_end_the_check_instead_of_the_server()
    {
        var lines = Enumerable.Range(0, 20_000).Select(_ => ",Main,St,,1,999999,Both,Plano,75074,101").Prepend(Header).ToArray();

        Assert.Contains("too many ranges", Refused(lines), StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_of_nothing_but_quotation_marks_or_commas_is_read_once_through_and_can_be_given_up()
    {
        // Two million marks: looking at the field again at each one would take hours, and this test would not end.
        var marks = new string('"', 2_000_000);
        Assert.Contains("Column 1 of the header", Refused("x" + marks), StringComparison.Ordinal);
        Assert.Contains("first and last numbers", Problem($",Main,St,,x{marks},99,Both,Plano,75074,101"), StringComparison.Ordinal);

        var commas = new string(',', 2_000_000);
        Assert.Contains("2,000,001 columns", Refused("x" + commas + "x"), StringComparison.Ordinal);
        Assert.Contains("Column 1 of the header", Refused("x" + commas), StringComparison.Ordinal);
        Assert.Contains("2,000,001 fields and the header has 10", Problem("x" + commas), StringComparison.Ordinal);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => AddressRangeCsvReader.Read(Encoding.UTF8.GetBytes("x" + marks), cancelled.Token));
    }

    [Fact]
    public void A_mark_inside_a_word_is_a_letter_of_it_and_one_after_spaces_opens_a_quoted_field()
    {
        Assert.Contains("quotation mark", Problem(",Ma\"in\",St,,1,99,Both,Plano,75074,101"), StringComparison.Ordinal);
        Assert.Equal("Main, North", Assert.Single(Read(Header, ",  \"Main, North\",St,,1,99,Both,Plano,75074,101").AddressRanges).StreetName);
    }
}
