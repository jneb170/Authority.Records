using Modules.Records.Application.Common;

namespace Modules.Records.Application.Tests.Common;

/// <summary>#134: the zone a command says a time was entered in.</summary>
public sealed class EntryTimeZoneTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("America/Chicago")]
    [InlineData("Central Standard Time")]   // a Windows id with an IANA equivalent, stored as America/Chicago
    public void IsValid_AcceptsNoZone_OrAZoneWithAnIanaId(string? timeZoneId)
        => Assert.True(EntryTimeZone.IsValid(timeZoneId));

    [Theory]
    [InlineData("Not/AZone")]
    [InlineData("Nowhere Standard Time")]
    public void IsValid_RefusesAZoneThisHostDoesNotKnow(string timeZoneId)
        => Assert.False(EntryTimeZone.IsValid(timeZoneId));

    [Fact]
    public void Resolve_UsesTheNamedZone_OrFallsBackWhenNoneIsNamed()
    {
        var denver = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");

        Assert.Equal("America/Chicago", EntryTimeZone.Resolve("America/Chicago", () => denver)!.Id);
        Assert.Same(denver, EntryTimeZone.Resolve(null, () => denver));
    }
}
