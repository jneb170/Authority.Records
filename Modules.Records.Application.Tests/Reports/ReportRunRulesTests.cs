using FluentValidation.TestHelper;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// The rules a run applies whatever it counts (roadmap 1.21 PR 4): the period and its comparisons (D4), the percent
/// change, medians and percentiles, the measure catalog (D1) and the standard reports' choices (D14 to D18, D24).
/// </summary>
public sealed class ReportRunRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Theory]
    [InlineData(ReportRelativePeriod.Last7Days, "2026-11-25")]
    [InlineData(ReportRelativePeriod.Last28Days, "2026-11-04")]
    [InlineData(ReportRelativePeriod.MonthToDate, "2026-12-01")]
    [InlineData(ReportRelativePeriod.YearToDate, "2026-01-01")]
    public void A_relative_period_ends_today_in_the_agencys_calendar(ReportRelativePeriod relative, string from)
    {
        var period = ReportPeriod.Resolve(new ReportParameters { Relative = relative }, Today);
        Assert.Equal(DateOnly.Parse(from), period.Current.From);
        Assert.Equal(Today, period.Current.To);
        Assert.True(period.Provisional);
    }

    [Fact]
    public void The_comparisons_are_the_prior_period_of_the_same_length_and_the_same_dates_last_year()
    {
        var period = ReportPeriod.Resolve(new ReportParameters
        {
            From = new DateOnly(2024, 2, 1), To = new DateOnly(2024, 2, 29), Comparison = ReportComparison.Both,
        }, Today);

        Assert.Equal(new ReportDateRange(new DateOnly(2024, 1, 3), new DateOnly(2024, 1, 31)), period.Prior);
        // 29 February compares with 28 February (D4).
        Assert.Equal(new ReportDateRange(new DateOnly(2023, 2, 1), new DateOnly(2023, 2, 28)), period.LastYear);
        Assert.False(period.Provisional);
        Assert.Equal(3, period.Ranges.Count);

        var none = ReportPeriod.Resolve(new ReportParameters { From = new DateOnly(2024, 2, 1), To = new DateOnly(2024, 2, 29) }, Today);
        Assert.Null(none.Prior);
        Assert.Null(none.LastYear);
        Assert.Single(none.Ranges);
    }

    [Theory]
    [InlineData(12, 10, 20.0)]
    [InlineData(5, 10, -50.0)]
    [InlineData(2, 1, null)] // "robbery up 100%" from 1 to 2 is not printed
    [InlineData(3, 0, null)] // n/a against 0
    [InlineData(10, 9, null)]
    public void A_percent_change_is_shown_only_against_an_earlier_count_of_ten_or_more(int now, int then, double? change)
    {
        var compared = ReportTable.Compare(now, then);
        Assert.Equal(then, compared.Value);
        Assert.Equal(change is null ? null : (decimal)change, compared.PercentChange);
    }

    [Fact]
    public void Medians_and_percentiles_are_computed_over_the_values_counted()
    {
        Assert.Null(ReportStatistics.Median([]));
        Assert.Equal(3m, ReportStatistics.Median([5m, 1m, 3m]));
        Assert.Equal(2.5m, ReportStatistics.Median([4m, 1m, 3m, 2m]));
        Assert.Equal(9m, ReportStatistics.Percentile(Enumerable.Range(1, 10).Select(i => (decimal)i), 0.9m));
        Assert.Equal(7m, ReportStatistics.Percentile([7m], 0.9m));
    }

    [Fact]
    public void Every_measure_has_one_definition_that_says_how_it_counts()
    {
        Assert.Equal(ReportMeasures.All.Count, ReportMeasures.All.Select(m => m.Key).Distinct().Count());
        Assert.All(ReportMeasures.All, m =>
        {
            Assert.False(string.IsNullOrWhiteSpace(m.HowCounted));
            Assert.Contains("Only records you may open are counted.", m.HowCounted);
            if (m.Kind == MeasureKind.Rate)
            {
                Assert.NotNull(ReportMeasures.Find(m.Numerator));
                Assert.NotNull(ReportMeasures.Find(m.Denominator));
            }
        });
        // The measures the spec's table lists (D1).
        foreach (var key in new[]
                 {
                     "incidents.entered", "incidents.approved", "incidents.distinct", "incidents.open-now", "offenses", "offenses.nibrs-convention",
                     "victims", "arrests", "arrestees", "arrest-charges", "citations", "violations", "citations.needing-correction", "clearances",
                     "clearances.cohort", "cases.open", "cases.opened", "cases.closed", "cases.age", "cases.first-activity",
                 })
            Assert.NotNull(ReportMeasures.Find(key));
    }

    [Fact]
    public void A_counting_note_names_the_date_basis_the_run_chose()
    {
        var offenses = ReportMeasures.Get(ReportMeasures.Offenses);
        Assert.Equal(offenses.HowCounted, offenses.HowCountedFor(null));
        Assert.Equal(offenses.HowCounted, offenses.HowCountedFor(ReportDateBasis.Occurred));
        Assert.Contains("Dated by the date the incident was entered, in the agency's time zone.", offenses.HowCountedFor(ReportDateBasis.Entered));
        Assert.DoesNotContain("occurred", offenses.HowCountedFor(ReportDateBasis.Entered));
        // A measure dated by its own date (the arrest's) keeps it whatever the run chose for offenses.
        var arrests = ReportMeasures.Get(ReportMeasures.Arrests);
        Assert.Equal(arrests.HowCounted, arrests.HowCountedFor(ReportDateBasis.Entered));
    }

    [Fact]
    public void Every_standard_report_offers_only_measures_of_the_catalog()
    {
        Assert.Equal(StandardReports.All.Count, StandardReports.All.Select(r => r.Key).Distinct().Count());
        Assert.All(StandardReports.All.SelectMany(r => r.Measures), m => Assert.NotNull(ReportMeasures.Find(m.Key)));
    }

    [Fact]
    public void A_run_takes_only_the_choices_its_report_offers()
    {
        var validator = new RunStandardReportQueryValidator();
        var spring = new ReportParameters { From = new DateOnly(2026, 3, 1), To = new DateOnly(2026, 4, 30) };

        validator.TestValidate(new RunStandardReportQuery(StandardReports.Offenses, spring)).ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(new RunStandardReportQuery("no-such-report", spring)).ShouldHaveValidationErrorFor(q => q.Key);
        validator.TestValidate(new RunStandardReportQuery(StandardReports.DailyActivity, spring)).ShouldHaveValidationErrorFor(q => q.Key);

        void Refused(string key, ReportParameters parameters, string property) =>
            Assert.Contains(validator.Validate(new RunStandardReportQuery(key, parameters)).Errors, e => e.PropertyName == "Parameters." + property);

        Refused(StandardReports.Offenses, spring with { Rows = ReportDimensions.Officer }, nameof(ReportParameters.Rows));
        Refused(StandardReports.Offenses, spring with { Columns = ReportDimensions.Status }, nameof(ReportParameters.Columns));
        Refused(StandardReports.Offenses, spring with { Measure = ReportMeasures.Arrests }, nameof(ReportParameters.Measure));
        Refused(StandardReports.Offenses, spring with { Split = ReportDimensions.JuvenileAdult }, nameof(ReportParameters.Split));
        Refused(StandardReports.Offenses, spring with { Measure = ReportMeasures.Victims, Split = ReportDimensions.AttemptedCompleted }, nameof(ReportParameters.Split));
        Refused(StandardReports.Offenses, spring with { DateBasis = ReportDateBasis.Approved }, nameof(ReportParameters.DateBasis));
        Refused(StandardReports.Offenses, spring with { Columns = ReportDimensions.Zip, Grouping = ReportPeriodGrouping.Week }, nameof(ReportParameters.Grouping));
        Refused(StandardReports.Offenses, spring with { Codes = ["90Z"] }, nameof(ReportParameters.Codes)); // a Group B code
        Refused(StandardReports.CaseWorkload, spring with { Areas = ["78701"] }, nameof(ReportParameters.Areas));
        Refused(StandardReports.CitationsByOfficer, spring with { Codes = ["120"] }, nameof(ReportParameters.Codes));
        Refused(StandardReports.CaseWorkload, spring with { DateBasis = ReportDateBasis.Occurred }, nameof(ReportParameters.DateBasis));

        validator.TestValidate(new RunStandardReportQuery(StandardReports.ArrestsByCharge, spring with { Codes = ["90Z", "120"] }))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void A_drill_down_asks_for_a_known_report_and_a_page_within_the_limit()
    {
        var validator = new GetReportCellRowsQueryValidator();
        var spring = new ReportParameters { From = new DateOnly(2026, 3, 1), To = new DateOnly(2026, 4, 30) };
        var cell = new ReportCellReference(ReportMeasures.Offenses, null, null);

        validator.TestValidate(new GetReportCellRowsQuery(new ReportReference(StandardReports.Offenses), spring, cell)).ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(new GetReportCellRowsQuery(new ReportReference(StandardReports.Offenses), spring, cell, PageSize: 201))
            .ShouldHaveValidationErrorFor(q => q.PageSize);
        validator.TestValidate(new GetReportCellRowsQuery(new ReportReference("no-such-report"), spring, cell))
            .ShouldHaveValidationErrorFor(q => q.Report.StandardKey);
    }

    [Fact]
    public void Daily_activity_takes_a_date_or_a_window_of_at_most_24_hours()
    {
        var validator = new GetDailyActivityQueryValidator();
        var start = new DateTime(2026, 11, 30, 22, 0, 0);

        validator.TestValidate(new GetDailyActivityQuery()).ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(new GetDailyActivityQuery(Today)).ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(new GetDailyActivityQuery(null, start, start.AddHours(24))).ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(new GetDailyActivityQuery(null, start, start.AddHours(25))).ShouldHaveValidationErrorFor(q => q.To);
        validator.TestValidate(new GetDailyActivityQuery(null, start, start)).ShouldHaveValidationErrorFor(q => q.To);
        validator.TestValidate(new GetDailyActivityQuery(null, start, null)).ShouldHaveValidationErrorFor(nameof(GetDailyActivityQuery.From));
        validator.TestValidate(new GetDailyActivityQuery(Today, start, start.AddHours(8))).ShouldHaveValidationErrorFor(nameof(GetDailyActivityQuery.Date));
    }

    [Fact]
    public async Task A_read_past_the_timeout_is_refused_as_too_large()
    {
        var refused = await Assert.ThrowsAsync<ReportTooLargeException>(() =>
            StandardReportRuns.Guarded<int>(() => throw new InvalidOperationException("The command failed.", new TimeoutException())));
        Assert.Equal(ReportTooLargeException.ErrorCode, refused.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => StandardReportRuns.Guarded<int>(() => throw new InvalidOperationException("Other.")));
    }

    [Theory]
    [InlineData("1899-12-31", "1900-01-31")]
    [InlineData("9999-12-01", "9999-12-31")]
    [InlineData("2199-12-01", "2200-01-31")]
    public void A_period_stays_far_from_the_calendars_ends(string from, string to)
    {
        var result = new ReportParametersValidator().Validate(new ReportParameters { From = DateOnly.Parse(from), To = DateOnly.Parse(to) });
        Assert.False(result.IsValid);
    }

    [Fact]
    public void The_texas_quota_caption_is_cited_for_texas_only()
    {
        Assert.Contains("720.002", Modules.Records.Domain.Common.StateProfile.Texas.TrafficCitationQuotaCaption);
        Assert.Null(Modules.Records.Domain.Common.StateProfile.FromConfigValue("CA").TrafficCitationQuotaCaption);
    }
}
