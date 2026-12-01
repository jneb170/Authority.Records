using System.Text.Json;
using MediatR;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Tests.Audit;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// The contract types every report shares (roadmap 1.21, PR 2): the parameters' shape and fixed limits (D34), that a run's
/// audit row keeps every parameter whole (D30), and what a result says about its run.
/// </summary>
public sealed class ReportContractTests
{
    private static readonly ReportParametersValidator Validator = new();

    private static ReportParameters January => new() { From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 1, 31) };

    // --- The parameters (D34) ----------------------------------------------------------------------------------

    [Fact]
    public void A_period_by_its_days_or_a_relative_period_is_accepted()
    {
        Assert.True(Validator.Validate(January).IsValid);
        Assert.True(Validator.Validate(new ReportParameters { Relative = ReportRelativePeriod.Last28Days }).IsValid);
        Assert.True(Validator.Validate(January with { To = January.From }).IsValid);
    }

    [Fact]
    public void A_period_needs_its_days_or_a_relative_period_but_not_both()
    {
        Assert.Contains(Validator.Validate(new ReportParameters()).Errors, e => e.PropertyName == nameof(ReportParameters.From));
        Assert.Contains(Validator.Validate(new ReportParameters { From = new DateOnly(2026, 1, 1) }).Errors,
            e => e.PropertyName == nameof(ReportParameters.To));
        Assert.Contains(Validator.Validate(January with { Relative = ReportRelativePeriod.YearToDate }).Errors,
            e => e.PropertyName == nameof(ReportParameters.Relative));
    }

    [Fact]
    public void A_period_ending_before_it_starts_is_refused()
        => Assert.Contains(Validator.Validate(January with { To = new DateOnly(2025, 12, 31) }).Errors,
            e => e.PropertyName == nameof(ReportParameters.To) && e.ErrorMessage.Contains("before"));

    [Theory]
    [InlineData("2016-01-01", "2025-12-31", true)]
    [InlineData("2016-01-01", "2026-01-01", false)]
    [InlineData("2016-02-29", "2026-02-27", true)]
    [InlineData("2016-02-29", "2026-02-28", false)]
    public void A_period_covers_at_most_ten_years(string from, string to, bool accepted)
    {
        var result = Validator.Validate(new ReportParameters { From = DateOnly.Parse(from), To = DateOnly.Parse(to) });
        Assert.Equal(accepted, result.IsValid);
        if (!accepted)
            Assert.Contains("at most 10 years", Assert.Single(result.Errors).ErrorMessage);
    }

    [Fact]
    public void Too_many_areas_codes_or_units_are_refused()
    {
        Assert.False(Validator.Validate(January with { Areas = Many(ReportLimits.MaxAreas + 1, "7870") }).IsValid);
        Assert.False(Validator.Validate(January with { Codes = Many(ReportLimits.MaxCodes + 1, "13") }).IsValid);
        Assert.False(Validator.Validate(January with
        {
            OwningUnitIds = Enumerable.Range(0, ReportLimits.MaxOwningUnits + 1).Select(_ => Guid.NewGuid()).ToList(),
        }).IsValid);
    }

    [Fact]
    public void A_blank_or_overlong_area_or_code_and_an_empty_unit_are_refused()
    {
        Assert.False(Validator.Validate(January with { Areas = [" "] }).IsValid);
        Assert.False(Validator.Validate(January with { Areas = [new string('A', ReportLimits.MaxAreaLength + 1)] }).IsValid);
        Assert.False(Validator.Validate(January with { Codes = [""] }).IsValid);
        Assert.False(Validator.Validate(January with { Codes = [new string('1', ReportLimits.MaxCodeLength + 1)] }).IsValid);
        Assert.False(Validator.Validate(January with { OwningUnitIds = [Guid.Empty] }).IsValid);
    }

    [Fact]
    public void A_missing_list_is_refused_not_thrown_on()
    {
        // A body can send null for a list: each is refused as a validation error, never a crash on its count.
        Assert.Contains(Validator.Validate(January with { Areas = null! }).Errors, e => e.PropertyName == nameof(ReportParameters.Areas));
        Assert.Contains(Validator.Validate(January with { Codes = null! }).Errors, e => e.PropertyName == nameof(ReportParameters.Codes));
        Assert.Contains(Validator.Validate(January with { OwningUnitIds = null! }).Errors,
            e => e.PropertyName == nameof(ReportParameters.OwningUnitIds));
    }

    [Fact]
    public void A_period_near_the_end_of_the_calendar_is_refused_without_throwing()
        // A run would group and compare past the calendar's end (PR 4): refused as a validation error, never a 500.
        => Assert.False(Validator.Validate(new ReportParameters { From = new DateOnly(9995, 1, 1), To = new DateOnly(9999, 12, 31) }).IsValid);

    [Fact]
    public void A_choice_outside_its_list_is_refused()
    {
        Assert.False(Validator.Validate(January with { Comparison = (ReportComparison)42 }).IsValid);
        Assert.False(Validator.Validate(January with { Grouping = (ReportPeriodGrouping)42 }).IsValid);
        Assert.False(Validator.Validate(January with { DateBasis = (ReportDateBasis)42 }).IsValid);
        Assert.False(Validator.Validate(new ReportParameters { Relative = (ReportRelativePeriod)42 }).IsValid);
    }

    // --- The audit row (D30) -----------------------------------------------------------------------------------

    [Fact]
    public void The_largest_parameters_accepted_are_kept_whole_on_the_audit_row()
    {
        // "Every parameter, precisely enough to run it again": the row's criteria are cut to a note of their length past
        // 4,000 characters, and to 50 items a list, so the limits must keep them under both.
        var largest = new ReportParameters
        {
            From = new DateOnly(2016, 1, 1),
            To = new DateOnly(2025, 12, 31),
            Grouping = ReportPeriodGrouping.TwentyEightDays,
            Comparison = ReportComparison.Both,
            DateBasis = ReportDateBasis.Occurred,
            Areas = Enumerable.Range(0, ReportLimits.MaxAreas).Select(i => $"{i:00}".PadRight(ReportLimits.MaxAreaLength, 'x')).ToList(),
            Codes = Enumerable.Range(0, ReportLimits.MaxCodes).Select(i => $"{i:00}".PadRight(ReportLimits.MaxCodeLength, 'C')).ToList(),
            OwningUnitIds = Enumerable.Range(0, ReportLimits.MaxOwningUnits).Select(_ => Guid.NewGuid()).ToList(),
        };
        Assert.True(Validator.Validate(largest).IsValid);

        var json = AuditCriteria.Serialize(new SampleStandardRunQuery(new string('k', 64), largest), new NoAuditIdentifierTokenizer());

        using var criteria = JsonDocument.Parse(json);
        Assert.False(criteria.RootElement.TryGetProperty("Truncated", out _), json);
        var kept = criteria.RootElement.GetProperty("Parameters");
        Assert.Equal(largest.Areas, kept.GetProperty("Areas").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(largest.Codes, kept.GetProperty("Codes").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(largest.OwningUnitIds, kept.GetProperty("OwningUnitIds").EnumerateArray().Select(u => u.GetGuid()));
        Assert.Equal("2016-01-01", kept.GetProperty("From").GetString());
        Assert.Equal("TwentyEightDays", kept.GetProperty("Grouping").GetString());
        Assert.Equal("Both", kept.GetProperty("Comparison").GetString());
    }

    [Fact]
    public void A_report_run_with_the_parameters_meets_every_audit_coverage_rule()
    {
        // No request takes the parameters yet (1.21 PR 4 adds them), so the coverage theories cannot reach them: these are
        // the rules each Report request will be held to.
        var coverage = new RequestAuditCoverageTests();
        coverage.Every_request_declares_how_it_is_audited(typeof(SampleStandardRunQuery));
        coverage.Reports_say_what_they_ran_and_name_no_record(typeof(SampleStandardRunQuery));
        coverage.Identifiers_and_secrets_never_reach_the_audit_trail(typeof(SampleStandardRunQuery));
        coverage.Typed_search_text_is_masked_as_free_text(typeof(SampleStandardRunQuery));
        coverage.Every_text_of_a_search_is_masked_or_kept_on_purpose(typeof(SampleStandardRunQuery));
        coverage.No_identifier_reaches_the_criteria_at_any_depth_in_any_assembly(typeof(SampleStandardRunQuery));
    }

    // --- The result ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_result_tells_its_audit_row_what_ran_and_counts_every_cell_with_the_suppressed_apart()
    {
        var asOf = new DateTime(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);
        var result = new ReportResult
        {
            Metadata = new ReportMetadata
            {
                DefinitionKey = "offenses-by-period-and-area",
                DefinitionVersion = 2,
                Title = "Offenses by period and area",
                Audience = ReportAudience.Public,
                AsOfUtc = asOf,
                From = new DateOnly(2026, 1, 1),
                To = new DateOnly(2026, 1, 31),
                RecordsCounted = 57,
            },
            Measures = [new("offenses", "Offenses", "Offense")],
            Columns = [new("2026-01", "January 2026"), new("2026-02", "February 2026")],
            Rows =
            [
                new("violent", "Violent crime", [new("offenses", "2026-01", 4), new("offenses", "2026-02", null) { Suppressed = true }]),
                new("property", "Property crime", [new("offenses", "2026-01", 30), new("offenses", "2026-02", 23)]),
            ],
            Total = new("total", "Total", [new("offenses", "2026-01", 34), new("offenses", "2026-02", null) { Suppressed = true }]),
        };

        Assert.Equal(
            new AuditReportSummary("offenses-by-period-and-area", null, 2, ReportAudience.Public, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31),
                asOf, 57, Cells: 6, CellsSuppressed: 2),
            result.GetAuditReportSummary());
    }

    [Fact]
    public void A_saved_reports_run_names_the_saved_report_and_its_version()
    {
        // D30: "the saved report's id and version", on the row itself, whatever the request that ran it carries.
        var id = Guid.NewGuid();
        var result = new ReportResult
        {
            Metadata = new ReportMetadata
            {
                SavedReportId = id, DefinitionVersion = 4, Title = "Burglaries by beat", AsOfUtc = DateTime.UtcNow,
                From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 1, 31),
            },
        };

        var summary = result.GetAuditReportSummary();
        Assert.Equal(((string?)null, (Guid?)id, (int?)4), (summary.DefinitionKey, summary.SavedReportId, summary.DefinitionVersion));
    }

    [Fact]
    public void A_result_without_a_total_counts_only_its_rows()
    {
        var result = new ReportResult
        {
            Metadata = new ReportMetadata { Title = "Daily", AsOfUtc = DateTime.UtcNow, From = new DateOnly(2026, 11, 29), To = new DateOnly(2026, 11, 29) },
            Rows = [new("a", "A", [new("incidents.entered", null, 3)])],
        };

        var summary = result.GetAuditReportSummary();
        Assert.Equal((1, 0, ReportAudience.Internal, (string?)null), (summary.Cells, summary.CellsSuppressed, summary.Audience, summary.DefinitionKey));
    }

    [Fact]
    public void The_choices_travel_as_their_names()
    {
        // New routes, so strings from the start (the http-api-conventions skill, "Contracts").
        var json = JsonSerializer.Serialize(January with
        {
            Comparison = ReportComparison.SamePeriodLastYear,
            Grouping = ReportPeriodGrouping.FiscalYear,
            DateBasis = ReportDateBasis.Entered,
        });
        Assert.Contains("\"Comparison\":\"SamePeriodLastYear\"", json);
        Assert.Contains("\"Grouping\":\"FiscalYear\"", json);
        Assert.Contains("\"DateBasis\":\"Entered\"", json);
        Assert.Contains("\"Internal\"", JsonSerializer.Serialize(ReportAudience.Internal));
        Assert.Equal(ReportRelativePeriod.YearToDate, JsonSerializer.Deserialize<ReportRelativePeriod>("\"YearToDate\""));
    }

    private static List<string> Many(int count, string prefix) => Enumerable.Range(0, count).Select(i => $"{prefix}{i}").ToList();
}

/// <summary>A standard report's run as 1.21 PR 4 will shape it: the report's key and the shared parameters.</summary>
[Audited(AuditKind.Report)]
public sealed record SampleStandardRunQuery([property: AuditKeep] string Key, ReportParameters Parameters) : IRequest<ReportResult>;
