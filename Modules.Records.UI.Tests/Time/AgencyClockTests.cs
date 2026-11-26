using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Helpers;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Printing;

namespace Modules.Records.UI.Tests.Time;

/// <summary>
/// Issue #95: the UI used DateTime.ToLocalTime(), i.e. the server's zone (UTC in production). The agency clock
/// never consults the server zone, so these hold on a UTC host (CI, production) as well as on a developer laptop.
/// </summary>
public sealed class AgencyClockTests : IDisposable
{
    // 9:06 PM Central on Sunday 1 Nov 2026 (DST ended that morning, so CST, UTC-6).
    private static readonly DateTime EveningUtc = new(2026, 11, 2, 3, 6, 0, DateTimeKind.Utc);
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public AgencyClockTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _previousCulture;

    [Fact]
    public async Task DefaultsToCentral_WhenAgencyHasNoTimeZone()
    {
        var clock = await CreateClockAsync(timeZoneId: null);

        Assert.Equal("11/01/2026 9:06 PM CST", clock.Format(EveningUtc, "MM/dd/yyyy h:mm tt", withZone: true));
    }

    [Fact]
    public async Task UsesTheAgencyConfiguredZone()
    {
        var clock = await CreateClockAsync("America/New_York");

        Assert.Equal("11/01/2026 10:06 PM EST", clock.Format(EveningUtc, "MM/dd/yyyy h:mm tt", withZone: true));
    }

    [Fact]
    public async Task ShowsDaylightAbbreviation_InSummer()
    {
        var clock = await CreateClockAsync("America/Chicago");

        Assert.Equal("7/1/2026 10:00 AM CDT", clock.Format(new DateTime(2026, 7, 1, 15, 0, 0, DateTimeKind.Utc), "M/d/yyyy h:mm tt", withZone: true));
    }

    [Fact]
    public async Task FallsBackToCentral_ForAnUnknownZone()
    {
        var clock = await CreateClockAsync("Not/AZone");

        Assert.Equal("9:06 PM", clock.Format(EveningUtc, "h:mm tt"));
    }

    [Fact]
    public async Task TreatsUnspecifiedKindAsUtc_AsSqliteMaterializesIt()
    {
        var clock = await CreateClockAsync(null);
        var unspecified = DateTime.SpecifyKind(EveningUtc, DateTimeKind.Unspecified);

        Assert.Equal(new DateTime(2026, 11, 1, 21, 6, 0), clock.ToAgencyTime(unspecified));
    }

    [Fact]
    public async Task Today_RollsOverAtAgencyMidnight_NotUtcMidnight()
    {
        var clock = await CreateClockAsync(null, now: EveningUtc);

        Assert.Equal(new DateTime(2026, 11, 1), clock.Today);
    }

    [Fact]
    public async Task DateTimeLocalInputs_RoundTripThroughAgencyTime()
    {
        var clock = await CreateClockAsync(null);

        var input = DateTimeLocalInputHelper.FormatLocal(EveningUtc, clock);
        Assert.Equal("2026-11-01T21:06", input);

        Assert.True(DateTimeLocalInputHelper.TryParse(input, out var typed));
        var read = clock.ReadEntry(typed, choice: null);
        Assert.True(read.IsResolved);
        Assert.Equal(EveningUtc, read.Time!.Value.Utc);
        Assert.Equal(DateTimeKind.Utc, read.Time!.Value.Utc.Kind);
    }

    [Fact]
    public async Task AuditLogFilterBounds_AreReadInTheAgencyZone_NotTheServerZone()
    {
        // The audit log's From/To inputs bind a datetime-local DateTime (Kind=Unspecified). ToUniversalTime()
        // read it in the server's zone, which on the UTC production host left a Central filter 6 hours off (#134).
        var clock = await CreateClockAsync("America/Chicago");
        var enteredLocal = new DateTime(2026, 11, 1, 21, 6, 0, DateTimeKind.Unspecified);

        var utc = DateTimeLocalInputHelper.ToUtc(enteredLocal, clock);

        Assert.Equal(EveningUtc, utc);
        Assert.Equal(DateTimeKind.Utc, utc!.Value.Kind);
        Assert.Null(DateTimeLocalInputHelper.ToUtc(null, clock));
    }

    [Fact]
    public async Task AuditLogFilterBounds_UseTheConfiguredZone()
    {
        var clock = await CreateClockAsync("America/New_York");

        Assert.Equal(
            new DateTime(2026, 7, 1, 13, 0, 0, DateTimeKind.Utc),
            DateTimeLocalInputHelper.ToUtc(new DateTime(2026, 7, 1, 9, 0, 0), clock));
    }

    /// <summary>
    /// A time skipped when daylight saving starts is moved forward by the length of the gap, as the records read it
    /// (<c>AgencyLocalTime.FromLocal</c>), not by a fixed hour: Lord Howe Island's gap is 30 minutes.
    /// </summary>
    [Theory]
    [InlineData("America/Chicago", 2026, 3, 8, 2, 30, 2026, 3, 8, 8, 30)]           // 02:30 → 03:30 CDT
    [InlineData("Australia/Lord_Howe", 2026, 10, 4, 2, 10, 2026, 10, 3, 15, 40)]    // 02:10 → 02:40 +11:00
    public async Task ToUtc_MovesATimeInTheSpringForwardGap_ByTheLengthOfTheGap(
        string zone, int year, int month, int day, int hour, int minute, int uYear, int uMonth, int uDay, int uHour, int uMinute)
    {
        var clock = await CreateClockAsync(zone);
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);

        var utc = clock.ToUtc(local);

        Assert.Equal(new DateTime(uYear, uMonth, uDay, uHour, uMinute, 0, DateTimeKind.Utc), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Equal(AgencyLocalTime.FromLocal(local, TimeZoneInfo.FindSystemTimeZoneById(zone)).Utc, utc);
    }

    [Theory]
    [InlineData("America/Chicago", 2026, 7, 1, 10, "CDT")]
    [InlineData("America/Chicago", 2026, 12, 1, 10, "CST")]
    [InlineData("America/Chicago", 2026, 3, 8, 3, "CDT")] // the hour after spring-forward
    [InlineData("America/Chicago", 2026, 3, 8, 2, "CDT")] // skipped by spring-forward; ToUtc saves it as 03:00 CDT
    [InlineData("America/Phoenix", 2026, 7, 1, 10, "MST")] // no daylight saving
    public async Task ZoneLabel_NamesTheZoneInForceAtAnAgencyWallClockTime(
        string zone, int year, int month, int day, int hour, string expected)
    {
        var clock = await CreateClockAsync(zone);

        // Arrest and citation times are stored as agency wall-clock time; the label must not convert them again.
        Assert.Equal(expected, clock.ZoneLabel(new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified)));
    }

    [Theory]
    [InlineData(6, "01:30 CDT")] // first 01:30 of the fall-back night
    [InlineData(7, "01:30 CST")] // second 01:30, an hour later
    public async Task Format_NamesTheZoneOfTheInstant_InTheRepeatedFallBackHour(int utcHour, string expected)
    {
        var clock = await CreateClockAsync("America/Chicago");

        Assert.Equal(expected, clock.Format(new DateTime(2026, 11, 1, utcHour, 30, 0, DateTimeKind.Utc), "HH:mm", withZone: true));
    }

    [Fact]
    public async Task FormatsNullAsTheEmptyValue()
    {
        var clock = await CreateClockAsync(null);

        Assert.Equal("—", clock.Format((DateTime?)null, "g", empty: "—"));
    }

    [Theory]
    [InlineData(AmbiguousLocalTimeModes.AssumeDaylight, AmbiguousTimeChoice.Daylight)]
    [InlineData(AmbiguousLocalTimeModes.AssumeStandard, AmbiguousTimeChoice.Standard)]
    public async Task EntryChoice_SendsTheOccurrenceTheScreenAssumed_SoALaterSettingChangeCannotMoveIt(string mode, AmbiguousTimeChoice expected)
    {
        var clock = await CreateClockAsync(null, settings: new() { [ConfigurationKeys.AmbiguousLocalTime] = mode });
        var repeated = new DateTime(2026, 11, 1, 1, 30, 0);

        Assert.Equal(expected, clock.EntryChoice(repeated, choice: null));
        Assert.Equal(AmbiguousTimeChoice.Standard, clock.EntryChoice(repeated, AmbiguousTimeChoice.Standard));
        Assert.Null(clock.EntryChoice(new DateTime(2026, 7, 4, 1, 30, 0), choice: null));
    }

    [Fact]
    public async Task EntryChoice_IsNull_ForAnUnansweredRepeatedHour_WhenTheAgencyAsks()
    {
        var clock = await CreateClockAsync(null);

        Assert.Null(clock.EntryChoice(new DateTime(2026, 11, 1, 1, 30, 0), choice: null));
    }

    // The case screen's "Done on" for an activity or a finished task (#134): its commands take a UTC instant, so the
    // screen reads the typed time under the agency's settings before converting, as the incident screen does.
    [Fact]
    public async Task TryReadEntry_HoldsARepeatedFallBackTime_UntilTheUserChooses_WhenTheAgencyAsks()
    {
        var clock = await CreateClockAsync("America/Chicago");
        var repeated = new DateTime(2026, 11, 1, 1, 30, 0);

        Assert.False(DateTimeLocalInputHelper.TryReadEntry(repeated, choice: null, clock, out _, out var problem));
        Assert.Contains("happened twice", problem);
        Assert.Equal("CDT", DateTimeLocalInputHelper.EntryZoneLabel(repeated, AmbiguousTimeChoice.Daylight, clock));
        Assert.Equal("CST", DateTimeLocalInputHelper.EntryZoneLabel(repeated, AmbiguousTimeChoice.Standard, clock));

        Assert.True(DateTimeLocalInputHelper.TryReadEntry(repeated, AmbiguousTimeChoice.Daylight, clock, out var first, out _));
        Assert.True(DateTimeLocalInputHelper.TryReadEntry(repeated, AmbiguousTimeChoice.Standard, clock, out var second, out var none));
        Assert.Equal(new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc), first);
        Assert.Equal(new DateTime(2026, 11, 1, 7, 30, 0, DateTimeKind.Utc), second);
        Assert.Equal(DateTimeKind.Utc, second.Kind);
        Assert.Null(none);
    }

    [Fact]
    public async Task TryReadEntry_RefusesATimeSkippedBySpringForward_ByDefault()
    {
        var clock = await CreateClockAsync("America/Chicago");

        Assert.False(DateTimeLocalInputHelper.TryReadEntry(new DateTime(2026, 3, 8, 2, 30, 0), null, clock, out _, out var problem));
        Assert.Contains("does not exist", problem);
    }

    [Fact]
    public async Task TryReadEntry_FollowsTheAgencysSettings_WhenItAssumesOrShifts()
    {
        var clock = await CreateClockAsync("America/Chicago", settings: new()
        {
            [ConfigurationKeys.AmbiguousLocalTime] = AmbiguousLocalTimeModes.AssumeStandard,
            [ConfigurationKeys.NonexistentLocalTime] = NonexistentLocalTimeModes.ShiftForward,
        });

        Assert.True(DateTimeLocalInputHelper.TryReadEntry(new DateTime(2026, 11, 1, 1, 30, 0), null, clock, out var repeated, out _));
        Assert.Equal(new DateTime(2026, 11, 1, 7, 30, 0, DateTimeKind.Utc), repeated);
        Assert.True(DateTimeLocalInputHelper.TryReadEntry(new DateTime(2026, 3, 8, 2, 30, 0), null, clock, out var skipped, out _));
        Assert.Equal(new DateTime(2026, 3, 8, 8, 30, 0, DateTimeKind.Utc), skipped);
    }

    [Fact]
    public async Task TryReadEntry_ReadsAnOrdinaryTime_InTheAgencyZone()
    {
        var clock = await CreateClockAsync("America/Chicago");

        Assert.True(DateTimeLocalInputHelper.TryReadEntry(new DateTime(2026, 11, 1, 21, 6, 0), null, clock, out var utc, out _));
        Assert.Equal(EveningUtc, utc);
        Assert.Equal("CST", DateTimeLocalInputHelper.EntryZoneLabel(new DateTime(2026, 11, 1, 21, 6, 0), null, clock));
    }

    private static async Task<AgencyClock> CreateClockAsync(string? timeZoneId, DateTime? now = null, Dictionary<string, string>? settings = null)
    {
        var values = settings ?? new Dictionary<string, string>();
        if (timeZoneId is not null)
            values[ConfigurationKeys.TimeZoneId] = timeZoneId;
        var clock = new AgencyClock(
            new FakeAgencyConfigurationService(values),
            NullLogger<AgencyClock>.Instance,
            new FixedTimeProvider(now ?? EveningUtc));
        await clock.EnsureLoadedAsync();
        return clock;
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }
}
