using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;

namespace Modules.Records.Application.Tests.CourtOrderRegister;

/// <summary>Who may read a text in the review of a court order (roadmap 1.20 PR 5a, D23).</summary>
public sealed class CourtOrderTextReaderTests
{
    /// <summary>
    /// A kind of text that nobody has said the reader of is shown to nobody, and an order that waits for one could never be carried out. For a new
    /// one, name what the screen that shows it asks besides the record it is on.
    /// </summary>
    [Fact]
    public void Every_kind_of_text_says_what_it_asks_of_its_reader()
    {
        // A kind that is not listed is shown to nobody, and each user's own to-dos (roadmap 4.4) are read by nobody else.
        Assert.Equal(
            CourtOrderStoreCatalog.All.Where(s => s.FreeText.Length > 0 && s.Table != "OwnToDos").Select(s => s.Table).Order(StringComparer.Ordinal),
            CourtOrderTextReading.Asks.Keys.Order(StringComparer.Ordinal));
        Assert.All(CourtOrderTextReading.Asks.Values.SelectMany(p => p), p => Assert.Contains(p, Permissions.All));
    }
}
