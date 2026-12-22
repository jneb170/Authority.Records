using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

public class AgencyTimeZoneTests
{
    [Fact]
    public void FromConfigValue_ResolvesIanaId()
    {
        var zone = AgencyTimeZone.FromConfigValue("America/New_York");

        // 2026-01-15 12:00 UTC is 07:00 EST (UTC-5) — proves we got Eastern, not the Central default.
        var utc = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(7, TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Hour);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Not/A_Zone")]
    [InlineData("America")] // A folder of the zone database on Linux: refused, never thrown.
    [InlineData("Etc")]
    public void FromConfigValue_FallsBackToCentral_WhenMissingOrUnrecognized(string? value)
    {
        var zone = AgencyTimeZone.FromConfigValue(value);

        // 2026-01-15 12:00 UTC is 06:00 CST (UTC-6) — the default America/Chicago zone.
        var utc = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(6, TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Hour);
    }

    [Fact]
    public void FromConfigValue_AcceptsWindowsId()
    {
        // .NET maps Windows ids to IANA on Linux too, so an agency may store either form.
        var zone = AgencyTimeZone.FromConfigValue("Central Standard Time");

        var utc = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(6, TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Hour);
    }
}

/// <summary>The setting and the records store IANA ids only (#196, question 8).</summary>
public class AgencyTimeZoneIanaIdTests
{
    [Theory]
    [InlineData("America/Chicago", "America/Chicago")]
    [InlineData("  America/Phoenix ", "America/Phoenix")]
    [InlineData("Central Standard Time", "America/Chicago")]
    [InlineData("Mountain Standard Time", "America/Denver")]
    [InlineData("US Mountain Standard Time", "America/Phoenix")]
    public void TryGetIanaId_KeepsIanaIds_AndConvertsWindowsIds(string value, string expected)
    {
        Assert.True(AgencyTimeZone.TryGetIanaId(value, out var ianaId));
        Assert.Equal(expected, ianaId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Not/A_Zone")]
    [InlineData("Central Time")]
    public void TryGetIanaId_RefusesWhatNamesNoZone(string? value)
        => Assert.False(AgencyTimeZone.TryGetIanaId(value, out _));

    [Fact]
    public void IanaId_OfAZoneFoundByItsWindowsId_IsIana()
    {
        Assert.Equal("America/Chicago", AgencyTimeZone.IanaId(AgencyTimeZone.FromConfigValue("Central Standard Time")));
        Assert.Equal("America/Chicago", AgencyTimeZone.IanaId(AgencyTimeZone.FromConfigValue("America/Chicago")));
    }
}
