using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>When two agency numbers are the same one (roadmap 3.10), and a row of the list of numbers in use.</summary>
public class RecordNumberKeyTests
{
    [Theory]
    [InlineData("26-a7", "26-A7")]
    [InlineData(" \t26-A7\r\n", "26-A7")]
    [InlineData("\u00a026-A7\u00a0", "26-A7")]
    // A blank inside a number is part of it, and only a to z are folded: the database does the same, whatever its language.
    [InlineData("26 A7", "26 A7")]
    [InlineData("26-é", "26-é")]
    public void Letter_case_and_blanks_around_a_number_make_no_difference(string typed, string key) => Assert.Equal(key, RecordNumberKey.Of(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\u00a0")]
    public void No_number_has_no_key(string? typed) => Assert.Null(RecordNumberKey.Of(typed));

    [Theory]
    [InlineData("26-000123", true)]
    [InlineData("TX/26 #é_7 ", true)]
    [InlineData(null, true)]
    [InlineData("26-000123\u200b", false)]
    [InlineData("\u200326-000123", false)]
    [InlineData("26\u00a0000123", false)]
    [InlineData("26-\t000123", false)]
    [InlineData("26-\u202e000123", false)]
    [InlineData("26-000123\ufe0f", false)]
    public void A_number_with_a_character_that_does_not_show_is_not_plain(string? typed, bool plain) => Assert.Equal(plain, RecordNumberKey.IsPlain(typed));

    [Fact]
    public void A_row_takes_a_number_as_it_is_compared_and_asks_to_hold_it()
    {
        var row = new RecordNumberInUse(Guid.NewGuid(), Guid.NewGuid(), InvolvementOwnerTypes.Arrest, Guid.NewGuid(), "26-A7");
        row.Renumber("26-A8");

        Assert.Equal(("26-A8", RecordNumberInUse.Holder), (row.Number, row.Occurrence));
        Assert.Throws<ArgumentException>(() => row.Renumber("26-a8"));
        Assert.Throws<ArgumentException>(() => row.Renumber(""));
        Assert.Throws<ArgumentException>(() => new RecordNumberInUse(Guid.NewGuid(), Guid.NewGuid(), "Warrant", Guid.NewGuid(), "26-A7"));
    }
}
