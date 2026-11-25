using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// <see cref="LocalTimeEntry"/> and the stored-time readers of <see cref="AgencyLocalTime"/> (#134 step 4). In 2026
/// Central time springs forward on 8 March (02:00 CST becomes 03:00 CDT) and falls back on 1 November (02:00 CDT
/// becomes 01:00 CST); America/Phoenix has no daylight saving.
/// </summary>
public class LocalTimeEntryTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly TimeZoneInfo Phoenix = TimeZoneInfo.FindSystemTimeZoneById("America/Phoenix");

    private static DateTime Local(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Unspecified);
    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static readonly LocalTimeEntryPolicy Defaults = LocalTimeEntryPolicy.Default;

    [Fact]
    public void Default_Policy_AsksAboutAmbiguousTimes_AndRefusesNonexistentOnes()
    {
        Assert.Equal(AmbiguousLocalTimeModes.Ask, Defaults.Ambiguous);
        Assert.Equal(NonexistentLocalTimeModes.Reject, Defaults.Nonexistent);
    }

    [Theory]
    [InlineData(null, null, AmbiguousLocalTimeModes.Ask, NonexistentLocalTimeModes.Reject)]
    [InlineData(" AssumeDaylight ", "ShiftForward", AmbiguousLocalTimeModes.AssumeDaylight, NonexistentLocalTimeModes.ShiftForward)]
    [InlineData("bogus", "shiftforward", AmbiguousLocalTimeModes.Ask, NonexistentLocalTimeModes.Reject)]
    public void Policy_FromConfigValues_FallsBackToTheDefaults(string? ambiguous, string? nonexistent, string expectedAmbiguous, string expectedNonexistent)
    {
        var policy = LocalTimeEntryPolicy.FromConfigValues(ambiguous, nonexistent);

        Assert.Equal((expectedAmbiguous, expectedNonexistent), (policy.Ambiguous, policy.Nonexistent));
    }

    [Fact]
    public void Resolve_AnOrdinaryTime_IsExact()
    {
        var read = LocalTimeEntry.Resolve(Local(7, 4, 14, 30), Chicago, choice: null, Defaults);

        Assert.True(read.IsResolved);
        Assert.Equal(LocalTimeEntryProblem.None, read.Problem);
        Assert.Equal(Utc(7, 4, 19, 30), read.Time!.Value.Utc);
        Assert.Equal(-300, read.Time.Value.OffsetMinutes);
    }

    [Fact]
    public void Resolve_TheRepeatedFallBackHour_NeedsTheUsersChoice_WhenTheAgencyAsks()
    {
        var read = LocalTimeEntry.Resolve(Local(11, 1, 1, 30), Chicago, choice: null, Defaults);

        Assert.False(read.IsResolved);
        Assert.Equal(LocalTimeEntryProblem.NeedsChoice, read.Problem);
        Assert.Null(read.Time);
        Assert.Contains("01:30 CDT", read.Message);
        Assert.Contains("01:30 CST", read.Message);
    }

    [Theory]
    [InlineData(AmbiguousTimeChoice.Daylight, 6, -300)]
    [InlineData(AmbiguousTimeChoice.Standard, 7, -360)]
    public void Resolve_TheRepeatedFallBackHour_TakesTheUsersChoice(AmbiguousTimeChoice choice, int utcHour, int offset)
    {
        var read = LocalTimeEntry.Resolve(Local(11, 1, 1, 30), Chicago, choice, Defaults);

        Assert.True(read.IsResolved);
        Assert.Equal(Utc(11, 1, utcHour, 30), read.Time!.Value.Utc);
        Assert.Equal(offset, read.Time.Value.OffsetMinutes);
        Assert.Equal(Local(11, 1, 1, 30), read.Time.Value.Local);
    }

    [Theory]
    [InlineData(AmbiguousLocalTimeModes.AssumeDaylight, -300)]
    [InlineData(AmbiguousLocalTimeModes.AssumeStandard, -360)]
    public void Resolve_TheRepeatedFallBackHour_TakesTheAgencysAssumption(string mode, int offset)
    {
        var policy = new LocalTimeEntryPolicy(mode, NonexistentLocalTimeModes.Reject);

        var read = LocalTimeEntry.Resolve(Local(11, 1, 1, 30), Chicago, choice: null, policy);

        Assert.True(read.IsResolved);
        Assert.Equal(offset, read.Time!.Value.OffsetMinutes);
    }

    [Fact]
    public void Resolve_AChoice_IsIgnored_WhenTheTimeIsNotAmbiguous()
    {
        var read = LocalTimeEntry.Resolve(Local(7, 4, 1, 30), Chicago, AmbiguousTimeChoice.Standard, Defaults);

        Assert.Equal(-300, read.Time!.Value.OffsetMinutes);
    }

    [Fact]
    public void Resolve_TheSpringForwardGap_IsRefused_WithTheTimeAfterTheGapSuggested()
    {
        var read = LocalTimeEntry.Resolve(Local(3, 8, 2, 30), Chicago, choice: null, Defaults);

        Assert.False(read.IsResolved);
        Assert.Equal(LocalTimeEntryProblem.Nonexistent, read.Problem);
        Assert.Equal(Local(3, 8, 3, 30), read.Suggested!.Value.Local);
        Assert.Contains("02:30 does not exist on 8 March 2026", read.Message);
        Assert.Contains("03:30 CDT", read.Message);
    }

    [Fact]
    public void Resolve_TheSpringForwardGap_IsShiftedForward_WhenTheAgencySaysSo()
    {
        var policy = new LocalTimeEntryPolicy(AmbiguousLocalTimeModes.Ask, NonexistentLocalTimeModes.ShiftForward);

        var read = LocalTimeEntry.Resolve(Local(3, 8, 2, 30), Chicago, choice: null, policy);

        Assert.True(read.IsResolved);
        Assert.Equal(Utc(3, 8, 8, 30), read.Time!.Value.Utc);
        Assert.Equal(Local(3, 8, 3, 30), read.Time.Value.Local);
    }

    [Theory]
    [InlineData(3, 8, 2, 30)]
    [InlineData(11, 1, 1, 30)]
    public void Resolve_InAZoneWithNoDaylightSaving_NeverAsks(int month, int day, int hour, int minute)
    {
        var read = LocalTimeEntry.Resolve(Local(month, day, hour, minute), Phoenix, choice: null, Defaults);

        Assert.True(read.IsResolved);
        Assert.Equal(-420, read.Time!.Value.OffsetMinutes);
        Assert.Empty(LocalTimeEntry.AmbiguousOptions(Local(month, day, hour, minute), Phoenix));
    }

    [Fact]
    public void AmbiguousOptions_ListTheFirstThenTheSecondOccurrence()
    {
        var options = LocalTimeEntry.AmbiguousOptions(Local(11, 1, 1, 30), Chicago);

        Assert.Equal(2, options.Count);
        Assert.Equal((AmbiguousTimeChoice.Daylight, "01:30 CDT"), (options[0].Choice, options[0].Label));
        Assert.Equal((AmbiguousTimeChoice.Standard, "01:30 CST"), (options[1].Choice, options[1].Label));
    }

    [Theory]
    [InlineData(null, TimeDisplayFormats.Hour24, "HH:mm", "MM/dd/yyyy HH:mm")]
    [InlineData("bogus", TimeDisplayFormats.Hour24, "HH:mm", "MM/dd/yyyy HH:mm")]
    [InlineData(" 12h ", TimeDisplayFormats.Hour12, "h:mm tt", "MM/dd/yyyy h:mm tt")]
    [InlineData("24h", TimeDisplayFormats.Hour24, "HH:mm", "MM/dd/yyyy HH:mm")]
    public void TimeDisplayFormats_DefaultToA24HourClock(string? value, string normalized, string time, string dateTime)
    {
        Assert.Equal(normalized, TimeDisplayFormats.Normalize(value));
        Assert.Equal(time, TimeDisplayFormats.TimePattern(value));
        Assert.Equal(dateTime, TimeDisplayFormats.DateTimePattern(value));
        Assert.Equal(normalized, LocalTimeEntryPolicy.FromConfigValues(null, null, value).TimeDisplay);
    }

    [Fact]
    public void Default_Policy_WritesTimesOnA24HourClock()
        => Assert.Equal("HH:mm", Defaults.TimePattern);

    [Fact]
    public void Resolve_WritesItsPrompts_OnTheAgencys12HourClock()
    {
        var policy = LocalTimeEntryPolicy.FromConfigValues(null, null, TimeDisplayFormats.Hour12);

        var gap = LocalTimeEntry.Resolve(Local(3, 8, 2, 30), Chicago, choice: null, policy);
        Assert.Contains("2:30 AM does not exist on 8 March 2026", gap.Message);
        Assert.Contains("3:30 AM CDT", gap.Message);

        var twice = LocalTimeEntry.Resolve(Local(11, 1, 1, 30), Chicago, choice: null, policy);
        Assert.Contains("1:30 AM on 1 November 2026 happened twice", twice.Message);
        Assert.Contains("1:30 AM CDT (the first) or 1:30 AM CST (the second)", twice.Message);

        var options = LocalTimeEntry.AmbiguousOptions(Local(11, 1, 1, 30), Chicago, policy.TimePattern);
        Assert.Equal(("1:30 AM CDT", "the first 1:30 AM, before the clocks went back"), (options[0].Label, options[0].Description));
    }

    [Fact]
    public void FromStored_RebuildsTheTimeAsEntered_WhateverTheAgencyZoneIsNow()
    {
        var stored = AgencyLocalTime.FromStored(new DateTime(2026, 7, 4, 19, 30, 0, DateTimeKind.Unspecified), -300, "America/Chicago");

        Assert.NotNull(stored);
        Assert.Equal(Local(7, 4, 14, 30), stored!.Value.Local);
        Assert.Equal(DateTimeKind.Utc, stored.Value.Utc.Kind);
        Assert.Equal("CDT", stored.Value.ZoneLabel);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void FromStored_IsNull_UntilTheRowIsBackfilled(bool hasUtc, bool hasOffset)
    {
        Assert.Null(AgencyLocalTime.FromStored(hasUtc ? Utc(7, 4, 19, 30) : null, hasOffset ? (short)-300 : null, "America/Chicago"));
    }

    [Fact]
    public void ZoneLabel_ComesFromTheStoredOffset_InTheRepeatedHour()
    {
        var first = AgencyLocalTime.FromStored(Utc(11, 1, 6, 30), -300, "America/Chicago")!.Value;
        var second = AgencyLocalTime.FromStored(Utc(11, 1, 7, 30), -360, "America/Chicago")!.Value;

        Assert.Equal(("CDT", "CST"), (first.ZoneLabel, second.ZoneLabel));
        Assert.Equal(first.Local, second.Local);
    }

    [Theory]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData(null)]
    public void ZoneLabel_IsTheOffset_WhenTheZoneIsUnknownHere(string? zoneId)
    {
        var stored = AgencyLocalTime.FromStored(Utc(7, 4, 19, 30), -300, zoneId)!.Value;

        Assert.Equal("UTC-05:00", stored.ZoneLabel);
    }

    [Fact]
    public void ChoiceIn_GivesTheAnswerThatReadsTheInstantBack()
    {
        var first = AgencyLocalTime.FromUtc(Utc(11, 1, 6, 30), Chicago);
        var second = AgencyLocalTime.FromUtc(Utc(11, 1, 7, 30), Chicago);
        var ordinary = AgencyLocalTime.FromUtc(Utc(7, 4, 19, 30), Chicago);

        Assert.Equal(AmbiguousTimeChoice.Daylight, first.ChoiceIn(Chicago));
        Assert.Equal(AmbiguousTimeChoice.Standard, second.ChoiceIn(Chicago));
        Assert.Null(ordinary.ChoiceIn(Chicago));
        Assert.Equal(first.Utc, LocalTimeEntry.Resolve(first.Local, Chicago, first.ChoiceIn(Chicago), Defaults).Time!.Value.Utc);
        Assert.Equal(second.Utc, LocalTimeEntry.Resolve(second.Local, Chicago, second.ChoiceIn(Chicago), Defaults).Time!.Value.Utc);
    }
}
