using Modules.Records.Application.Common.Paging;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Lists;

/// <summary>
/// The remembered rows-per-page on a records list (issue #130): only a size the list offers is
/// trusted from the browser, and each list and user has its own key.
/// </summary>
public sealed class ListPageSizePreferenceTests
{
    [Theory]
    [InlineData("25", 25)]
    [InlineData("50", 50)]
    [InlineData("100", 100)]
    [InlineData(" 100 ", 100)]
    public void Parse_AcceptsTheSizesTheListOffers(string stored, int expected) =>
        Assert.Equal(expected, ListPageSizePreference.Parse(stored));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-25")]
    [InlineData("+25")]
    [InlineData("10")]
    [InlineData("200")]
    [InlineData("5000")]
    [InlineData("25.0")]
    [InlineData("1e2")]
    [InlineData("99999999999999999999")]
    public void Parse_RejectsAnythingElse_SoTheListKeepsItsDefault(string? stored) =>
        Assert.Null(ListPageSizePreference.Parse(stored));

    [Fact]
    public void EverySizeTheListOffers_RoundTrips()
    {
        foreach (var size in ListPaging.PageSizeOptions)
            Assert.Equal(size, ListPageSizePreference.Parse(ListPageSizePreference.Format(size)));
    }

    [Fact]
    public void StorageKey_SeparatesListsAndUsers()
    {
        var keys = new[]
        {
            ListPageSizePreference.StorageKey("incidents", "user-1"),
            ListPageSizePreference.StorageKey("incidents", "user-2"),
            ListPageSizePreference.StorageKey("names", "user-1"),
            ListPageSizePreference.StorageKey("names", null),
        };

        Assert.Equal(keys.Length, keys.Distinct().Count());
        Assert.Equal("ar.list-page-size.names", ListPageSizePreference.StorageKey("names", " "));
    }
}
