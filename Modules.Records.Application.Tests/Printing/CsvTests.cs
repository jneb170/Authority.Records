using System.Text;
using Modules.Records.Application.Printing.Export;

namespace Modules.Records.Application.Tests.Printing;

/// <summary>The CSV writer (1.7): RFC 4180 quoting, CRLF, a byte-order mark, and no formula injection.</summary>
public sealed class CsvTests
{
    private static string Body(byte[] bytes)
    {
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    }

    [Fact]
    public void Rows_are_comma_separated_and_end_in_CRLF()
    {
        var text = Body(Csv.Write(["A", "B"], [["1", "x"], ["2", null]]));
        Assert.Equal("A,B\r\n1,x\r\n2,\r\n", text);
    }

    [Theory]
    [InlineData("Smith, John", "\"Smith, John\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("Peña", "Peña")]
    public void Fields_are_quoted_when_they_must_be(string value, string expected)
    {
        Assert.Equal(expected, Csv.Field(value));
    }

    [Theory]
    [InlineData("=SUM(A1:A9)", "'=SUM(A1:A9)")]
    [InlineData("+1 555", "'+1 555")]
    [InlineData("-5", "'-5")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("\tlead", "'\tlead")]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    public void A_formula_is_neutralised(string value, string expected)
    {
        Assert.Equal(expected, Csv.Field(value));
    }

    [Fact]
    public void A_numeric_column_keeps_a_negative_figure_a_number_and_still_neutralises_anything_else()
    {
        // A report's percent change is often negative (roadmap 1.21, D32): it must stay a number an analyst can pivot.
        var text = Body(Csv.Write(["Label", "Change"], [["-5", "-20.0"], ["x", "-1+2"], ["y", "=SUM(A1)"], ["z", "n/a"]],
            numericColumns: new HashSet<int> { 1 }));
        Assert.Equal("Label,Change\r\n'-5,-20.0\r\nx,'-1+2\r\ny,'=SUM(A1)\r\nz,n/a\r\n", text);
    }

    [Fact]
    public void Notes_follow_the_rows_in_the_first_column()
    {
        var text = Body(Csv.Write(["A", "B"], [["1", "2"]], ["2 rows withheld, for review"]));
        Assert.EndsWith("1,2\r\n\"2 rows withheld, for review\"\r\n", text);
    }

    [Fact]
    public void A_row_with_the_wrong_number_of_cells_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Csv.Write(["A", "B"], [["1"]]));
    }
}

/// <summary>The juvenile test of the exports (1.7): fail-safe on every known date of birth and date.</summary>
public sealed class ExportJuvenileTests
{
    private static readonly ExportContext Texas = new(TimeZoneInfo.Utc, new DateTime(2026, 11, 26), AdultCriminalAge: 17);

    [Fact]
    public void Any_known_date_of_birth_that_makes_a_juvenile_withholds()
    {
        Assert.True(Texas.WasJuvenile([new DateTime(1990, 1, 1), new DateTime(2010, 1, 1)], [new DateTime(2026, 1, 1)]));
    }

    [Fact]
    public void Any_date_at_which_the_person_was_a_juvenile_withholds()
    {
        Assert.True(Texas.WasJuvenile([new DateTime(2009, 1, 10)], [new DateTime(2026, 2, 1), new DateTime(2026, 1, 5)]));
        Assert.False(Texas.WasJuvenile([new DateTime(2009, 1, 10)], [new DateTime(2026, 2, 1)]));
    }

    [Fact]
    public void A_date_before_the_birth_withholds()
    {
        Assert.True(Texas.WasJuvenile([new DateTime(2023, 1, 1)], [new DateTime(2020, 7, 1)]));
    }

    [Fact]
    public void An_unknown_date_of_birth_or_date_does_not()
    {
        Assert.False(Texas.WasJuvenile([null], [new DateTime(2026, 1, 1)]));
        Assert.False(Texas.WasJuvenile([new DateTime(2015, 1, 1)], [null]));
    }
}
