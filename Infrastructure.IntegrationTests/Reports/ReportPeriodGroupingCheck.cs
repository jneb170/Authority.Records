using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// Every period grouping of D3 (day, week, month, 28 days, quarter, year, fiscal year), run as SQL over stored fact dates
/// and compared with the same rule in memory, under the default settings and two others. Run on SQLite by
/// <see cref="ReportPeriodGroupingTests"/> and on PostgreSQL by <c>PostgresReportFactsTests</c>, so a grouping that
/// translated differently on one provider fails.
/// </summary>
internal static class ReportPeriodGroupingCheck
{
    /// <summary>
    /// Days on both sides of a year end, of the default 28-day anchor (4 January 2026), of a leap day, of a fiscal year's
    /// start in October and July, and of each weekday.
    /// </summary>
    public static readonly IReadOnlyList<DateOnly> Dates =
        Enumerable.Range(0, 60).Select(i => new DateOnly(2025, 12, 1).AddDays(i))
            .Concat(Enumerable.Range(0, 10).Select(i => new DateOnly(2024, 2, 25).AddDays(i)))
            .Concat(Enumerable.Range(0, 10).Select(i => new DateOnly(2026, 6, 26).AddDays(i)))
            .Concat(Enumerable.Range(0, 10).Select(i => new DateOnly(2026, 9, 26).AddDays(i)))
            .Concat([new DateOnly(2001, 1, 1), new DateOnly(2035, 12, 31)])
            .ToList();

    public static IEnumerable<ReportSettings> Settings()
    {
        var texas = StateProfile.FromConfigValue("TX");
        ReportSettings With(DayOfWeek weekStart, int fiscalStart, DateOnly anchor) =>
            new(texas, weekStart, fiscalStart, anchor, 5, ReportSettingValues.HundredBlock, [], ReportSettingValues.ToTheHour,
                ReportSettingValues.AnotherUser, ConfigurationKeys.DefaultBlotterMarking);

        yield return With(DayOfWeek.Sunday, 10, new DateOnly(2026, 1, 4));
        yield return With(DayOfWeek.Monday, 7, new DateOnly(2026, 3, 2));
        yield return With(DayOfWeek.Saturday, 1, new DateOnly(2025, 12, 13));
    }

    public static async Task AssertEveryGroupingAsync(Func<AppDbContext> createContext, Guid jurisdictionId, Guid agencyId)
    {
        await using (var seed = createContext())
        {
            seed.IncidentFacts.AddRange(Dates.Select(d => Row(jurisdictionId, agencyId, d)));
            await seed.SaveChangesAsync();
        }

        await using var db = createContext();
        foreach (var settings in Settings())
        {
            foreach (var grouping in Enum.GetValues<ReportPeriodGrouping>())
            {
                var key = ReportPeriodKeys.Of<IncidentFact>(grouping, settings, f => f.OccurredYear, f => f.OccurredMonth, f => f.OccurredDay);
                var counted = (await db.IncidentFacts.IgnoreQueryFilters()
                        .Where(f => f.AgencyId == agencyId)
                        .GroupBy(key)
                        .Select(g => new { g.Key, Count = g.Count() })
                        .ToListAsync())
                    .OrderBy(g => g.Key)
                    .Select(g => (g.Key, g.Count))
                    .ToList();
                var expected = Dates
                    .GroupBy(d => ReportPeriodKeys.KeyOf(grouping, settings, d))
                    .OrderBy(g => g.Key)
                    .Select(g => (g.Key, g.Count()))
                    .ToList();
                Assert.True(expected.SequenceEqual(counted), $"{grouping} ({settings.WeekStartsOn}, FY {settings.FiscalYearStartMonth}, anchor {settings.PeriodAnchorDate}) grouped differently in SQL.");

                foreach (var date in Dates)
                    AssertInItsPeriod(grouping, settings, date);
            }
        }
    }

    /// <summary>The key's period starts where the grouping says, and the date falls inside it.</summary>
    private static void AssertInItsPeriod(ReportPeriodGrouping grouping, ReportSettings settings, DateOnly date)
    {
        var first = ReportPeriodKeys.FirstDayOf(grouping, settings, ReportPeriodKeys.KeyOf(grouping, settings, date));
        var next = grouping switch
        {
            ReportPeriodGrouping.Day => first.AddDays(1),
            ReportPeriodGrouping.Week => first.AddDays(7),
            ReportPeriodGrouping.TwentyEightDays => first.AddDays(28),
            ReportPeriodGrouping.Month => first.AddMonths(1),
            ReportPeriodGrouping.Quarter => first.AddMonths(3),
            ReportPeriodGrouping.Year or ReportPeriodGrouping.FiscalYear => first.AddYears(1),
            _ => throw new ArgumentOutOfRangeException(nameof(grouping)),
        };
        Assert.True(first <= date && date < next, $"{date} is not in the {grouping} period starting {first}.");
        switch (grouping)
        {
            case ReportPeriodGrouping.Week:
                Assert.Equal(settings.WeekStartsOn, first.DayOfWeek);
                break;
            case ReportPeriodGrouping.TwentyEightDays:
                Assert.Equal(0, ((first.DayNumber - settings.PeriodAnchorDate.DayNumber) % 28 + 28) % 28);
                break;
            case ReportPeriodGrouping.Quarter:
                Assert.Equal(1, first.Day);
                Assert.Contains(first.Month, new[] { 1, 4, 7, 10 });
                break;
            case ReportPeriodGrouping.FiscalYear:
                Assert.Equal((settings.FiscalYearStartMonth, 1), (first.Month, first.Day));
                break;
        }
    }

    private static IncidentFact Row(Guid jurisdictionId, Guid agencyId, DateOnly date)
    {
        var instant = DateTime.SpecifyKind(date.ToDateTime(new TimeOnly(12, 0)), DateTimeKind.Utc);
        return new IncidentFact
        {
            IncidentId = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Status = "Open",
            ReviewStatus = ReviewStatuses.NotRequired,
            OccurredDate = date,
            OccurredYear = date.Year,
            OccurredMonth = date.Month,
            OccurredDay = date.DayNumber,
            OccurredHour = 12,
            OccurredAtUtc = instant,
            EnteredDate = date,
            EnteredYear = date.Year,
            EnteredMonth = date.Month,
            EnteredDay = date.DayNumber,
            EnteredHour = 12,
            EnteredAtUtc = instant,
            ApprovedDate = date,
            ApprovedYear = date.Year,
            ApprovedMonth = date.Month,
            ApprovedDay = date.DayNumber,
            ApprovedHour = 12,
            ApprovedAtUtc = instant,
        };
    }
}

/// <summary>Every period grouping on SQLite (the PostgreSQL run is <c>PostgresReportFactsTests</c>).</summary>
public sealed class ReportPeriodGroupingTests
{
    [Fact]
    public async Task Every_grouping_translates_on_sqlite_and_agrees_with_the_rule_in_memory()
    {
        var jurisdictionId = Guid.NewGuid();
        var agencyId = Guid.NewGuid();
        using var factory = new TestInfrastructure.SqliteTestDbContextFactory(jurisdictionId);
        await ReportPeriodGroupingCheck.AssertEveryGroupingAsync(() => factory.CreateContext(), jurisdictionId, agencyId);
    }

    [Theory]
    [InlineData("2026-12-01", ReportPeriodGrouping.Week, "2026-11-29")]
    [InlineData("2026-12-01", ReportPeriodGrouping.Month, "2026-12-01")]
    [InlineData("2026-12-01", ReportPeriodGrouping.Quarter, "2026-10-01")]
    [InlineData("2026-12-01", ReportPeriodGrouping.FiscalYear, "2026-10-01")]
    [InlineData("2026-09-30", ReportPeriodGrouping.FiscalYear, "2025-10-01")]
    [InlineData("2026-01-03", ReportPeriodGrouping.TwentyEightDays, "2025-12-07")]
    [InlineData("2026-01-04", ReportPeriodGrouping.TwentyEightDays, "2026-01-04")]
    [InlineData("2026-01-31", ReportPeriodGrouping.TwentyEightDays, "2026-01-04")]
    [InlineData("2026-02-01", ReportPeriodGrouping.TwentyEightDays, "2026-02-01")]
    public void The_default_settings_place_a_date_where_a_texas_agency_expects(string date, ReportPeriodGrouping grouping, string firstDay)
    {
        // Sunday weeks, an October fiscal year (Texas), and 28-day periods from Sunday 4 January 2026.
        var settings = ReportPeriodGroupingCheck.Settings().First();
        var day = DateOnly.Parse(date);
        Assert.Equal(DateOnly.Parse(firstDay), ReportPeriodKeys.FirstDayOf(grouping, settings, ReportPeriodKeys.KeyOf(grouping, settings, day)));
    }
}
