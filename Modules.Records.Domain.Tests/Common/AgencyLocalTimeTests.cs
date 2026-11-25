using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// <see cref="AgencyLocalTime"/> at both daylight-saving transitions in Central time and in a zone with no daylight
/// saving (America/Phoenix), as the #134 plan asks. In 2026 Central time springs forward on 8 March (02:00 CST
/// becomes 03:00 CDT) and falls back on 1 November (02:00 CDT becomes 01:00 CST).
/// </summary>
public class AgencyLocalTimeTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly TimeZoneInfo Phoenix = TimeZoneInfo.FindSystemTimeZoneById("America/Phoenix");

    private static DateTime Local(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Unspecified);
    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void FromLocal_InWinterAndSummer_TakesTheOffsetInForce()
    {
        var winter = AgencyLocalTime.FromLocal(Local(1, 15, 10), Chicago);
        var summer = AgencyLocalTime.FromLocal(Local(7, 15, 10), Chicago);

        Assert.Equal(Utc(1, 15, 16), winter.Utc);
        Assert.Equal(-360, winter.OffsetMinutes);
        Assert.Equal(Utc(7, 15, 15), summer.Utc);
        Assert.Equal(-300, summer.OffsetMinutes);
        Assert.Equal("America/Chicago", winter.TimeZoneId);
        Assert.Equal(LocalTimeReading.Exact, winter.Reading);
        Assert.Equal(DateTimeKind.Utc, winter.Utc.Kind);
    }

    [Fact]
    public void SpringForward_TheMinuteBeforeTheGap_IsStandardTime()
    {
        var time = AgencyLocalTime.FromLocal(Local(3, 8, 1, 59), Chicago);

        Assert.Equal(Utc(3, 8, 7, 59), time.Utc);
        Assert.Equal(-360, time.OffsetMinutes);
        Assert.Equal(LocalTimeReading.Exact, time.Reading);
    }

    [Fact]
    public void SpringForward_ATimeInTheGap_MovesForwardAnHour_AndSaysSo()
    {
        var time = AgencyLocalTime.FromLocal(Local(3, 8, 2, 30), Chicago);

        Assert.Equal(LocalTimeReading.Nonexistent, time.Reading);
        Assert.Equal(Utc(3, 8, 8, 30), time.Utc);           // 02:30 read with CST is 03:30 CDT
        Assert.Equal(-300, time.OffsetMinutes);
        Assert.Equal(Local(3, 8, 3, 30), time.Local);
        Assert.True(AgencyLocalTime.IsNonexistent(Local(3, 8, 2, 30), Chicago));
    }

    [Fact]
    public void SpringForward_TheEndOfTheGap_IsDaylightTime()
    {
        var time = AgencyLocalTime.FromLocal(Local(3, 8, 3), Chicago);

        Assert.Equal(Utc(3, 8, 8), time.Utc);
        Assert.Equal(-300, time.OffsetMinutes);
        Assert.Equal(LocalTimeReading.Exact, time.Reading);
    }

    [Fact]
    public void FallBack_TheRepeatedHour_IsStandardTimeByDefault_AndSaysItWasAmbiguous()
    {
        var time = AgencyLocalTime.FromLocal(Local(11, 1, 1, 30), Chicago);

        Assert.Equal(LocalTimeReading.Ambiguous, time.Reading);
        Assert.Equal(Utc(11, 1, 7, 30), time.Utc);           // 01:30 CST, the second occurrence
        Assert.Equal(-360, time.OffsetMinutes);
        Assert.Equal(Local(11, 1, 1, 30), time.Local);
        Assert.True(AgencyLocalTime.IsAmbiguous(Local(11, 1, 1, 30), Chicago));
    }

    [Fact]
    public void FallBack_TheRepeatedHour_CanBeReadAsDaylightTime()
    {
        var time = AgencyLocalTime.FromLocal(Local(11, 1, 1, 30), Chicago, AmbiguousTimeChoice.Daylight);

        Assert.Equal(LocalTimeReading.Ambiguous, time.Reading);
        Assert.Equal(Utc(11, 1, 6, 30), time.Utc);           // 01:30 CDT, the first occurrence
        Assert.Equal(-300, time.OffsetMinutes);
        Assert.Equal(Local(11, 1, 1, 30), time.Local);
    }

    [Fact]
    public void FallBack_EitherSideOfTheRepeatedHour_IsExact()
    {
        var before = AgencyLocalTime.FromLocal(Local(11, 1, 0, 59), Chicago);
        var after = AgencyLocalTime.FromLocal(Local(11, 1, 2), Chicago);

        Assert.Equal((Utc(11, 1, 5, 59), (short)-300, LocalTimeReading.Exact), (before.Utc, before.OffsetMinutes, before.Reading));
        Assert.Equal((Utc(11, 1, 8), (short)-360, LocalTimeReading.Exact), (after.Utc, after.OffsetMinutes, after.Reading));
    }

    [Fact]
    public void FromUtc_InTheRepeatedHour_KeepsTheTwoInstantsApart()
    {
        var first = AgencyLocalTime.FromUtc(Utc(11, 1, 6, 30), Chicago);
        var second = AgencyLocalTime.FromUtc(Utc(11, 1, 7, 30), Chicago);

        Assert.Equal(Local(11, 1, 1, 30), first.Local);
        Assert.Equal(-300, first.OffsetMinutes);
        Assert.Equal(Local(11, 1, 1, 30), second.Local);
        Assert.Equal(-360, second.OffsetMinutes);
        Assert.Equal(LocalTimeReading.Exact, first.Reading);
        Assert.Equal(TimeSpan.FromHours(1), second.Utc - first.Utc);
    }

    [Fact]
    public void FromUtc_AcrossSpringForward_TakesTheOffsetOnEachSide()
    {
        Assert.Equal(-360, AgencyLocalTime.FromUtc(Utc(3, 8, 7, 59), Chicago).OffsetMinutes);
        Assert.Equal(-300, AgencyLocalTime.FromUtc(Utc(3, 8, 8), Chicago).OffsetMinutes);
    }

    [Fact]
    public void FromUtc_ReadsAnUnspecifiedValueAsUtc()
    {
        var time = AgencyLocalTime.FromUtc(new DateTime(2026, 1, 15, 16, 0, 0, DateTimeKind.Unspecified), Chicago);

        Assert.Equal(Utc(1, 15, 16), time.Utc);
        Assert.Equal(Local(1, 15, 10), time.Local);
    }

    [Fact]
    public void FromLocal_IgnoresTheValuesKind()
    {
        var time = AgencyLocalTime.FromLocal(new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc), Chicago);

        Assert.Equal(Utc(1, 15, 16), time.Utc);
    }

    [Theory]
    [InlineData(1, 15)]
    [InlineData(3, 8)]   // Central's spring-forward day
    [InlineData(7, 15)]
    [InlineData(11, 1)]  // Central's fall-back day
    public void Phoenix_HasNoDaylightSaving_SoEveryTimeIsExactAtSevenHoursBehind(int month, int day)
    {
        foreach (var hour in new[] { 0, 1, 2, 3, 12, 23 })
        {
            var time = AgencyLocalTime.FromLocal(Local(month, day, hour, 30), Phoenix);

            Assert.Equal(LocalTimeReading.Exact, time.Reading);
            Assert.Equal(-420, time.OffsetMinutes);
            Assert.Equal(Local(month, day, hour, 30).AddHours(7), DateTime.SpecifyKind(time.Utc, DateTimeKind.Unspecified));
            Assert.Equal("America/Phoenix", time.TimeZoneId);
            Assert.False(AgencyLocalTime.IsAmbiguous(Local(month, day, hour, 30), Phoenix));
            Assert.False(AgencyLocalTime.IsNonexistent(Local(month, day, hour, 30), Phoenix));
        }
    }

    [Fact]
    public void FromUtc_InPhoenix_IsSevenHoursBehind_InSummerToo()
        => Assert.Equal(Local(7, 15, 8), AgencyLocalTime.FromUtc(Utc(7, 15, 15), Phoenix).Local);

    [Fact]
    public void ToDateTimeOffset_CarriesTheWallClockTimeAndOffset()
    {
        var offset = AgencyLocalTime.FromLocal(Local(11, 1, 1, 30), Chicago, AmbiguousTimeChoice.Daylight).ToDateTimeOffset();

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 30, 0, TimeSpan.FromHours(-5)), offset);
        Assert.Equal(Utc(11, 1, 6, 30), offset.UtcDateTime);
    }

    [Fact]
    public void AZoneFoundByItsWindowsId_IsStoredByItsIanaId()
        => Assert.Equal("America/Chicago", AgencyLocalTime.FromLocal(Local(1, 15, 10), AgencyTimeZone.FromConfigValue("Central Standard Time")).TimeZoneId);
}

public class RecordTimeZoneTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly TimeZoneInfo Denver = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");

    [Fact]
    public void Resolve_PrefersTheZoneTheRecordWasEnteredIn()
    {
        Assert.Equal("America/Chicago", RecordTimeZone.Resolve("America/Chicago", Denver)!.Id);
        Assert.Equal("America/Denver", RecordTimeZone.Resolve(null, Denver)!.Id);
        Assert.Equal("America/Denver", RecordTimeZone.Resolve("  ", Denver)!.Id);
        Assert.Null(RecordTimeZone.Resolve(null, null));
        Assert.Equal(Chicago.Id, RecordTimeZone.Resolve(Chicago.Id, null)!.Id);
    }

    [Fact]
    public void Resolve_AStoredZoneThisHostDoesNotKnow_FallsBackToTheAgencyZone_AndReportsIt()
    {
        var unknown = $"Nowhere/{Guid.NewGuid():N}";
        var reported = new List<(string Stored, string Used)>();
        void OnUnknown(string stored, string used) { if (stored == unknown) reported.Add((stored, used)); }
        RecordTimeZone.UnknownStoredZone += OnUnknown;
        try
        {
            Assert.Equal("America/Denver", RecordTimeZone.Resolve(unknown, Denver)!.Id);   // not America/Chicago
            Assert.Equal("America/Chicago", RecordTimeZone.Resolve(unknown, null)!.Id);     // no agency zone: the default
        }
        finally
        {
            RecordTimeZone.UnknownStoredZone -= OnUnknown;
        }

        Assert.Equal([(unknown, "America/Denver"), (unknown, "America/Chicago")], reported);
    }

    [Fact]
    public void Resolve_StillWorks_WhenTheReportThrows()
    {
        var unknown = $"Nowhere/{Guid.NewGuid():N}";
        void Throw(string stored, string used) { if (stored == unknown) throw new InvalidOperationException("logger gone"); }
        RecordTimeZone.UnknownStoredZone += Throw;
        try
        {
            Assert.Equal("America/Denver", RecordTimeZone.Resolve(unknown, Denver)!.Id);
        }
        finally
        {
            RecordTimeZone.UnknownStoredZone -= Throw;
        }
    }

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(0, 0, 1, false)]
    [InlineData(0, 1, 0, false)]
    [InlineData(14, 30, 0, false)]
    public void IsTimeNotEntered_IsMidnightExactly(int hour, int minute, int second, bool expected)
        => Assert.Equal(expected, RecordTimeZone.IsTimeNotEntered(new DateTime(2026, 5, 4, hour, minute, second)));
}
