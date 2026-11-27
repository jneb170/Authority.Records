using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// Business days for public records deadlines (roadmap 1.19). The Texas rules are Gov't Code 552.0031 and the holidays
/// of 662.003, read on 2026-11-27; the expected dates are worked out by hand from those rules.
/// </summary>
public sealed class PublicRecordsCalendarTests
{
    private static readonly StateProfile Texas = StateProfile.Texas;
    private static readonly StateProfile Oklahoma = new("OK");

    [Theory]
    [InlineData(2026, 1, 1)]   // New Year's Day
    [InlineData(2026, 1, 19)]  // Martin Luther King, Jr., Day (third Monday) and Confederate Heroes Day
    [InlineData(2026, 2, 16)]  // Presidents' Day
    [InlineData(2026, 3, 2)]   // Texas Independence Day
    [InlineData(2026, 4, 21)]  // San Jacinto Day
    [InlineData(2026, 5, 25)]  // Memorial Day (last Monday)
    [InlineData(2026, 6, 19)]  // Emancipation Day in Texas
    [InlineData(2026, 8, 27)]  // Lyndon Baines Johnson Day
    [InlineData(2026, 9, 7)]   // Labor Day
    [InlineData(2026, 11, 11)] // Veterans Day
    [InlineData(2026, 11, 26)] // Thanksgiving Day (fourth Thursday)
    [InlineData(2026, 11, 27)] // The Friday after Thanksgiving
    [InlineData(2026, 12, 24)]
    [InlineData(2026, 12, 25)]
    [InlineData(2027, 1, 18)]  // Martin Luther King, Jr., Day 2027
    [InlineData(2027, 5, 31)]  // Memorial Day 2027
    [InlineData(2027, 11, 25)] // Thanksgiving Day 2027
    public void Texas_statutory_holidays_are_not_business_days(int year, int month, int day)
    {
        var calendar = new PublicRecordsCalendar(Texas);

        Assert.False(calendar.IsBusinessDay(new DateOnly(year, month, day)));
        Assert.Contains("662.003", calendar.WhyNotBusinessDay(new DateOnly(year, month, day)));
    }

    [Fact]
    public void The_tenth_business_day_after_a_request_received_the_day_before_thanksgiving_is_11_december()
    {
        var calendar = new PublicRecordsCalendar(Texas);
        var received = new DateOnly(2026, 11, 25);

        Assert.Equal(new DateOnly(2026, 12, 11), calendar.AddBusinessDays(received, 10));
        Assert.Equal(new DateOnly(2026, 12, 18), calendar.AddBusinessDays(received, 15));
        Assert.Equal(10, calendar.BusinessDaysUntil(received, new DateOnly(2026, 12, 11)));
    }

    [Fact]
    public void The_day_of_receipt_is_not_counted()
    {
        var calendar = new PublicRecordsCalendar(Texas);
        // Monday 7 December 2026: the first business day after it is Tuesday the 8th.
        Assert.Equal(new DateOnly(2026, 12, 8), calendar.AddBusinessDays(new DateOnly(2026, 12, 7), 1));
        Assert.Equal(new DateOnly(2026, 12, 7), calendar.AddBusinessDays(new DateOnly(2026, 12, 7), 0));
    }

    [Fact]
    public void A_request_received_on_a_weekend_counts_from_the_next_business_day()
    {
        var calendar = new PublicRecordsCalendar(Texas);
        // Saturday 5 December 2026 → Monday 7 is the first business day after it.
        Assert.Equal(new DateOnly(2026, 12, 7), calendar.AddBusinessDays(new DateOnly(2026, 12, 5), 1));
    }

    [Fact]
    public void A_weekend_holiday_is_a_nonbusiness_day_only_on_the_day_the_agency_observes_it()
    {
        // 4 July 2027 is a Sunday; 552.0031(e): the Friday before or the Monday after, if the body observes it then.
        var monday = new DateOnly(2027, 7, 5);
        var friday = new DateOnly(2027, 7, 2);
        Assert.True(new PublicRecordsCalendar(Texas).IsBusinessDay(monday));

        var observedMonday = new PublicRecordsCalendar(Texas, observedHolidayDays: [monday]);
        Assert.False(observedMonday.IsBusinessDay(monday));
        Assert.True(observedMonday.IsBusinessDay(friday));
        Assert.StartsWith("Independence Day observed", observedMonday.WhyNotBusinessDay(monday));

        // The body may observe it on the Friday instead.
        Assert.False(new PublicRecordsCalendar(Texas, observedHolidayDays: [friday]).IsBusinessDay(friday));
    }

    [Fact]
    public void A_day_that_is_not_next_to_a_weekend_holiday_cannot_be_an_observed_day()
    {
        var tuesday = new DateOnly(2027, 7, 6);
        Assert.Null(PublicRecordsCalendar.WeekendHolidayObservedOn(Texas, tuesday));
        Assert.True(new PublicRecordsCalendar(Texas, observedHolidayDays: [tuesday]).IsBusinessDay(tuesday));
        // Friday 31 December 2027 observes New Year's Day 2028, a Saturday.
        Assert.Equal("NewYearsDay", PublicRecordsCalendar.WeekendHolidayObservedOn(Texas, new DateOnly(2027, 12, 31))?.Code);
        Assert.Null(PublicRecordsCalendar.WeekendHolidayObservedOn(Oklahoma, new DateOnly(2027, 7, 5)));
    }

    [Theory]
    [InlineData(OptionalHolidays.GoodFriday, 2026, 4, 3)]
    [InlineData(OptionalHolidays.GoodFriday, 2027, 3, 26)]
    [InlineData(OptionalHolidays.RoshHashanah, 2026, 9, 12)]
    [InlineData(OptionalHolidays.YomKippur, 2026, 9, 21)]
    [InlineData(OptionalHolidays.RoshHashanah, 2027, 10, 2)]
    [InlineData(OptionalHolidays.YomKippur, 2027, 10, 11)]
    public void Optional_holidays_fall_on_their_days_and_count_only_when_observed(string code, int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);
        Assert.Equal(date, OptionalHolidays.DatesIn(code, year)[0]);

        if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            Assert.True(new PublicRecordsCalendar(Texas).IsBusinessDay(date));
        Assert.False(new PublicRecordsCalendar(Texas, [code]).IsBusinessDay(date));
    }

    [Fact]
    public void Rosh_hashanah_is_both_its_days()
    {
        Assert.Equal([new DateOnly(2026, 9, 12), new DateOnly(2026, 9, 13)], OptionalHolidays.DatesIn(OptionalHolidays.RoshHashanah, 2026));
        // 2028's are Thursday 21 and Friday 22 September.
        var calendar = new PublicRecordsCalendar(Texas, [OptionalHolidays.RoshHashanah]);
        Assert.False(calendar.IsBusinessDay(new DateOnly(2028, 9, 21)));
        Assert.False(calendar.IsBusinessDay(new DateOnly(2028, 9, 22)));
    }

    [Fact]
    public void Designated_nonbusiness_days_are_not_business_days()
    {
        var closed = new DateOnly(2026, 12, 9);
        var calendar = new PublicRecordsCalendar(Texas, designatedNonBusinessDays: [closed]);

        Assert.False(calendar.IsBusinessDay(closed));
        Assert.Equal("Designated nonbusiness day", calendar.WhyNotBusinessDay(closed));
        Assert.Equal(new DateOnly(2026, 12, 14), calendar.AddBusinessDays(new DateOnly(2026, 11, 25), 10));
    }

    [Fact]
    public void Outside_texas_only_weekends_and_the_agencys_own_days_count_and_no_optional_holiday_applies()
    {
        var thanksgiving = new DateOnly(2026, 11, 26);
        var calendar = new PublicRecordsCalendar(Oklahoma, [OptionalHolidays.GoodFriday], [new DateOnly(2027, 7, 5)], [thanksgiving]);

        Assert.False(calendar.IsBusinessDay(thanksgiving));
        Assert.Equal("Designated nonbusiness day", calendar.WhyNotBusinessDay(thanksgiving));
        Assert.True(calendar.IsBusinessDay(new DateOnly(2026, 11, 27)));
        Assert.True(calendar.IsBusinessDay(new DateOnly(2026, 4, 3)));
        Assert.True(calendar.IsBusinessDay(new DateOnly(2027, 7, 5)));
        Assert.Empty(Oklahoma.StatutoryPublicRecordsHolidays);
        Assert.Null(Oklahoma.PublicRecordsDecisionBusinessDays);
    }

    [Fact]
    public void Business_days_until_a_past_date_are_negative()
    {
        var calendar = new PublicRecordsCalendar(Texas);
        Assert.Equal(-2, calendar.BusinessDaysUntil(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 8)));
    }

    [Fact]
    public void Nonbusiness_weekdays_name_each_reason()
    {
        var days = new PublicRecordsCalendar(Texas).NonBusinessWeekdays(new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 29));

        Assert.Equal([new DateOnly(2026, 11, 26), new DateOnly(2026, 11, 27)], days.Select(d => d.Date));
        Assert.StartsWith("Thanksgiving Day", days[0].Reason);
    }
}
