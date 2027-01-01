using Modules.Records.Application.History;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Release;

/// <summary>What of a protected person's history is looked for in texts (roadmap 1.29, D17).</summary>
public sealed class EarlierDetailsTests
{
    /// <summary>A field that the history marks as protecting somebody and nothing reads would leave its past values in the open without a word.</summary>
    [Fact]
    public void Every_field_that_protects_is_read_but_the_one_that_no_text_is_searched_for()
    {
        var unread = IndexFactCatalog.Fields.Where(f => f.Protects && !EarlierDetails.Reads(f)).Select(f => f.Key);

        Assert.Equal(["email"], unread);
    }

    [Theory]
    [InlineData("Unknown", "Male", null)]
    [InlineData("LNU", "FNU", null)]
    [InlineData("Doe", "Jane", null)]
    [InlineData("Doe", "Jane", "2")]
    [InlineData("Female", "White", null)]
    [InlineData("?", null, null)]
    [InlineData(" ", null, null)]
    public void A_name_that_stood_for_nobody_is_nobodys(string last, string? first, string? middle) =>
        Assert.True(new EarlierName(last, first, middle).IsNobodys);

    [Theory]
    [InlineData("Garcia", "Maria", "L", "Garcia", "Maria", "L")]
    [InlineData("Child", "Lydia", null, null, "Lydia", null)]
    [InlineData("Unknown", "Maria", null, null, "Maria", null)]
    [InlineData("Doe", "Alma", null, null, "Alma", null)]
    [InlineData("Shirt", "Red", null, "Shirt", "Red", null)]
    public void Only_what_is_somebodys_by_itself_is_looked_for_by_itself(
        string? last, string? first, string? middle, string? expectedLast, string? expectedFirst, string? expectedMiddle)
    {
        var name = new EarlierName(last, first, middle);

        Assert.False(name.IsNobodys);
        Assert.Equal((expectedLast, expectedFirst, expectedMiddle), name.Parts);
    }
}
