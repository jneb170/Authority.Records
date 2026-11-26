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
