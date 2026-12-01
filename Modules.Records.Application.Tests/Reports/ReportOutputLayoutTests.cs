using System.Text;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Standard;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// How a report's figures read in a file (roadmap 1.21 PR 5, D4, D11, D32): a count, a median and a rate in print, n/a for
/// a figure there is none of (never 0), the comparisons with their dates, and the CSV one figure per line.
/// </summary>
public sealed class ReportOutputLayoutTests
{
    [Theory]
    [InlineData(1234, MeasureKind.Count, "1,234")]
    [InlineData(12.5, MeasureKind.Median, "12.5")]
    [InlineData(30, MeasureKind.Percentile90, "30")]
    [InlineData(0.2512, MeasureKind.Rate, "25.1%")]
    public void A_figure_prints_by_its_kind(double value, MeasureKind kind, string printed) =>
        Assert.Equal(printed, ReportOutputLayout.PrintValue((decimal)value, kind));

    [Theory]
    [InlineData(MeasureKind.Count)]
    [InlineData(MeasureKind.Rate)]
    [InlineData(MeasureKind.Median)]
    public void A_figure_there_is_none_of_prints_as_na_never_zero(MeasureKind kind) =>
        Assert.Equal("n/a", ReportOutputLayout.PrintValue(null, kind));

    [Fact]
    public void A_comparison_names_the_dates_it_covers()
    {
        // A period of 61 days: the prior period is the 61 days before it; last year keeps the month and day (D4).
        Assert.Equal("the prior period (12/30/2025 to 02/28/2026) and the same period last year (03/01/2025 to 04/30/2025)",
            ReportOutputLayout.ComparisonLabel(ReportComparison.Both, new DateOnly(2026, 3, 1), new DateOnly(2026, 4, 30)));
        Assert.Equal("the same period last year", ReportOutputLayout.ComparisonLabel(ReportComparison.SamePeriodLastYear, null, null));
    }

    [Fact]
    public void A_csv_holds_one_figure_per_line_with_a_rate_as_its_fraction_and_no_percent_change_under_ten()
    {
        var report = StandardReports.Find(StandardReports.Clearance)!;
        var result = new ReportResult
        {
            Metadata = new ReportMetadata
            {
                Title = report.Title, AsOfUtc = DateTime.UtcNow, From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 3, 31),
                Comparison = ReportComparison.PriorPeriod, Rows = report.DefaultRows, Columns = "none",
            },
            Measures =
            [
                new ReportMeasureColumn(ReportMeasures.Clearances, "Offenses cleared", "Offense"),
                new ReportMeasureColumn(ReportMeasures.ClearancesRate, "Clearance rate", "Offense"),
            ],
            Rows =
            [
                new ReportRow("violent", "Violent crime", [
                    new ReportCell(ReportMeasures.Clearances, null, 12m) { PriorPeriod = new ReportComparisonValue(10m, 20.0m) },
                    new ReportCell(ReportMeasures.ClearancesRate, null, 0.25m),
                ]),
                new ReportRow("property", "Property crime", [
                    new ReportCell(ReportMeasures.Clearances, null, 2m) { PriorPeriod = new ReportComparisonValue(1m, null) },
                    new ReportCell(ReportMeasures.ClearancesRate, null, null),
                ]),
            ],
        };

        var (headers, rows) = ReportOutputLayout.Csv(result, report);

        Assert.Equal(["FBI category", "Measure", "Unit", "Value", "Prior period", "Change from prior period (%)"], headers);
        Assert.Equal(["Violent crime", "Offenses cleared", "Offense", "12", "10", "20.0"], rows[0]);
        Assert.Equal(["Violent crime", "Clearance rate", "Offense", "0.25", "", ""], rows[1]);
        Assert.Equal(["Property crime", "Offenses cleared", "Offense", "2", "1", ""], rows[2]);
        // A rate with nothing below the line is n/a, never 0 (D4).
        Assert.Equal(["Property crime", "Clearance rate", "Offense", "n/a", "", ""], rows[3]);
        var text = Encoding.UTF8.GetString(Csv.Write(headers, rows));
        Assert.StartsWith("﻿FBI category,Measure,Unit,Value,", text);
        Assert.Equal(new HashSet<int> { 3, 4, 5 }, ReportOutputLayout.CsvNumericColumns(headers));
        // A fall is a negative change: still a number in the file, not apostrophe-prefixed text.
        var fall = Encoding.UTF8.GetString(Csv.Write(headers, [["Violent crime", "Offenses cleared", "Offense", "8", "10", "-20.0"]],
            numericColumns: ReportOutputLayout.CsvNumericColumns(headers)));
        Assert.Contains("\r\nViolent crime,Offenses cleared,Offense,8,10,-20.0\r\n", fall);

        Assert.Contains(ReportOutputLayout.RateNote, ReportOutputLayout.Notes(result));
        Assert.Contains(ReportOutputLayout.ChangeNote, ReportOutputLayout.Notes(result));
        var table = Assert.Single(ReportOutputLayout.Tables(result, report));
        Assert.Equal(["FBI category", "Offenses cleared", "Clearance rate"], table.Headers);
        Assert.Equal(["Violent crime", "12\nPrior: 10 (+20.0%)", "25.0%"], table.Rows[0].Cells);
        Assert.Equal(["Property crime", "2\nPrior: 1", "n/a"], table.Rows[1].Cells);
    }

    [Fact]
    public void A_result_whose_figures_carry_no_comparison_says_nothing_of_one_and_figures_at_the_run_print_no_period()
    {
        // Case workload by status, asked to compare: every figure is at the time of the run, so none carries one (D4, D9).
        var report = StandardReports.Find(StandardReports.CaseWorkload)!;
        var result = new ReportResult
        {
            Metadata = new ReportMetadata
            {
                Title = report.Title, DefinitionVersion = 1, AsOfUtc = DateTime.UtcNow, From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 12, 31),
                Comparison = ReportComparison.Both, Rows = report.DefaultRows, Columns = report.DefaultColumns,
            },
            Measures = [new ReportMeasureColumn(ReportMeasures.CasesOpen, "Open cases", "Case")],
            Rows = [new ReportRow("patrol", "Patrol", [new ReportCell(ReportMeasures.CasesOpen, null, 4m)])],
        };

        Assert.Equal(ReportComparison.None, ReportOutputLayout.Compared(result));
        Assert.DoesNotContain(ReportOutputLayout.ChangeNote, ReportOutputLayout.Notes(result));
        var about = ReportOutputLayout.About(result, report, new ReportParameters { Relative = ReportRelativePeriod.YearToDate }, [], "now");
        Assert.DoesNotContain(about, f => f.Label == "Compared with");
        Assert.Contains(new ReportDocumentField("Period", ReportOutputLayout.AtRunTimePeriod), about);
        var (headers, _) = ReportOutputLayout.Csv(result, report);
        Assert.DoesNotContain("Prior period", headers);
        Assert.DoesNotContain("Same period last year", headers);
    }

    [Fact]
    public void The_logs_filter_lists_areas_and_codes_while_they_fit_and_counts_them_rather_than_be_cut()
    {
        // An export's access row keeps no criteria, so the log's filter must say what made the file, whole (D32).
        var report = StandardReports.Find(StandardReports.Offenses)!;
        var result = new ReportResult
        {
            Metadata = new ReportMetadata
            {
                Title = report.Title, DefinitionVersion = 1, AsOfUtc = DateTime.UtcNow, From = new DateOnly(2026, 1, 1), To = new DateOnly(2026, 3, 31),
                Rows = report.DefaultRows, Columns = report.DefaultColumns, Grouping = ReportPeriodGrouping.Month,
            },
        };
        var few = new ReportParameters { Relative = ReportRelativePeriod.YearToDate, Areas = ["78701", "78702"], Codes = ["13A"] };
        Assert.EndsWith("; areas 78701, 78702; codes 13A", ReportOutputLayout.Describe(result, report, few));

        var many = few with
        {
            Areas = Enumerable.Range(0, 30).Select(i => (78700 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList(),
            Codes = ["09A", "09B", "100", "11A", "11B", "11C", "11D", "120", "13A", "13B", "13C", "200", "210", "220", "23A", "23B", "23C",
                "23D", "23E", "23F", "23G", "23H", "240", "250", "26A", "26B", "26C", "26D", "26E", "26F", "26G", "270", "280", "290",
                "35A", "35B", "36A", "36B", "370", "39A", "39B", "39C", "39D", "40A", "40B", "40C", "510", "520", "64A", "64B"],
        };
        var counted = ReportOutputLayout.Describe(result, report, many);
        Assert.True(counted.Length <= Modules.Records.Domain.Common.RecordOutputs.FilterDescriptionMaxLength, counted);
        Assert.EndsWith("; 30 areas; 50 codes", counted);
        Assert.DoesNotContain("\u2026", counted);
    }
}
