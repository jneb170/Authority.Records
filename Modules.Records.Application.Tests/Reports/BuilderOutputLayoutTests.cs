using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Domain.Common;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// How a custom report's file names what ran (roadmap 1.28, D32; 1.7): the output log's filter in words says precisely what
/// ran by the catalog's keys, counts the values of a filter on identifiers rather than naming them, and counts every
/// filter's values rather than being cut when listing them would pass the log's column, saying what ran for the reader;
/// and the age entered on a NIBRS segment that withholds a row (D12).
/// </summary>
public sealed class BuilderOutputLayoutTests
{
    private static readonly DateOnly From = new(2026, 3, 1);
    private static readonly DateOnly To = new(2026, 4, 30);

    private static BuilderPlan Plan(ReportDefinition definition, string? savedName = null, int? version = null, IReadOnlyList<string>? rowFields = null)
    {
        var source = C.Find(definition.Source)!;
        return new BuilderPlan
        {
            Source = source,
            Definition = definition,
            DateField = source.DateField(definition.DateField)!,
            Filters = definition.Filters.ToDictionary(f => f.Field, f => f.Values),
            UnitFilters = new Dictionary<string, BuilderUnits>(),
            CodeGroups = [],
            RowFields = rowFields ?? definition.RowFields,
            NotIncluded = [],
            SavedReportName = savedName,
            SavedReportVersion = version,
            SavedReportId = savedName is null ? null : Guid.NewGuid(),
        };
    }

    [Fact]
    public void The_log_names_a_saved_report_and_what_ran_and_counts_a_filter_on_identifiers()
    {
        var unit = Guid.NewGuid();
        var investigator = Guid.NewGuid();
        var plan = Plan(new ReportDefinition
        {
            Source = C.Cases, Rows = [C.CaseState], Measures = [M.CasesCounted], DateField = C.Opened, SortBy = M.CasesCounted, SortDescending = true,
            Filters = [new ReportFilter(C.AssignedUnit, [unit.ToString("D")]), new ReportFilter(C.Investigator, [investigator.ToString("D"), "none"]),
                new ReportFilter(C.Solvability, ["0", "1"])],
        }, "Open cases by status", 3);

        var described = BuilderOutputLayout.Describe(plan, From, To, ReportComparison.PriorPeriod);

        Assert.Equal("saved report \"Open cases by status\" v3; 2026-03-01 to 2026-04-30; source cases; rows case-state; measures cases; "
            + "dated by opened; assigned-unit 1 value; investigator 2 values; solvability 0,1; sorted by cases desc; compared with the prior period",
            described);
        Assert.DoesNotContain(unit.ToString(), described, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(investigator.ToString(), described, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_list_says_its_columns_and_no_comparison_and_a_long_filter_is_counted_never_cut()
    {
        var zips = Enumerable.Range(0, 50).Select(i => (78700 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var plan = Plan(new ReportDefinition
        {
            Source = C.Offenses, Output = ReportOutput.Rows, RowFields = [C.OffenseCode, C.Zip],
            Filters = [new ReportFilter(C.Zip, zips), new ReportFilter(C.OffenseCode, ["120", "13A"])],
        }, new string('N', 90), 1);

        var described = BuilderOutputLayout.Describe(plan, From, To, ReportComparison.Both);

        Assert.True(described.Length <= RecordOutputs.FilterDescriptionMaxLength, described);
        Assert.StartsWith($"saved report \"{new string('N', BuilderOutputLayout.DescribedNameLength - 1)}…\" v1;", described);
        Assert.Contains("; list of offense-code,zip; dated by occurred; zip 50 values; offense-code 2 values", described);
        Assert.DoesNotContain("compared", described);
    }

    [Fact]
    public void A_definition_too_long_to_list_counts_its_columns_and_measures_then_its_filters()
    {
        var plan = Plan(new ReportDefinition
        {
            Source = C.ArrestCharges, Output = ReportOutput.Rows,
            RowFields = [C.MostSeriousNibrsCode, C.MostSeriousCategory, C.MostSeriousLevel, C.MostSeriousCharge, C.NibrsArrestOffense,
                C.ChargeCategory, C.ChargeLevel, C.NibrsCode, C.Statute, C.ArrestType, C.HundredBlock, C.Charge],
            Filters = [new ReportFilter(C.ChargeLevel, ["F1", "F2", "F3", "FS", "MA", "MB"]), new ReportFilter(C.NibrsArrestOffense, ["120", "13A", "13B"]),
                new ReportFilter(C.MostSeriousCategory, ["violent", "property"]), new ReportFilter(C.ArrestType, ["O", "S", "T"])],
            SortBy = C.MostSeriousNibrsCode, SortDescending = true,
        }, new string('N', 60), 4);

        var described = BuilderOutputLayout.Describe(plan, From, To, ReportComparison.None);

        Assert.True(described.Length <= RecordOutputs.FilterDescriptionMaxLength, described);
        // Past counting the values: the columns counted, the filters named by field.
        Assert.Contains("; list of 12 columns; dated by arrest-date; filters on charge-level,nibrs-arrest-offense,most-serious-category,arrest-type; "
            + "sorted by most-serious-nibrs-code desc", described);

        // Two more filters, and the filters are counted too.
        var more = Plan(plan.Definition with
        {
            Filters = [.. plan.Definition.Filters, new ReportFilter(C.MostSeriousLevel, ["F1"]), new ReportFilter(C.MostSeriousNibrsCode, ["120"])],
        }, new string('N', 60), 4);
        var counted = BuilderOutputLayout.Describe(more, From, To, ReportComparison.None);
        Assert.True(counted.Length <= RecordOutputs.FilterDescriptionMaxLength, counted);
        Assert.Contains("; list of 12 columns; dated by arrest-date; 6 filters; sorted by most-serious-nibrs-code desc", counted);
    }

    [Fact]
    public void A_row_of_a_kind_the_juvenile_tests_do_not_know_is_withheld()
    {
        var row = new BuilderRecord { Fact = new object(), Record = new ReportRecordKey("Incident", Guid.NewGuid(), 1), Unit = "unknown", Date = From };
        Assert.True(new BuilderJuveniles().Withholds(row));
    }

    [Fact]
    public void A_list_says_the_columns_the_reader_got_and_the_sort_the_run_applied()
    {
        // A sharee without reports.officer: the officer column is left out of their list, and a sort by it is not applied.
        var plan = Plan(new ReportDefinition
        {
            Source = C.Citations, Output = ReportOutput.Rows, RowFields = [C.Court, C.Officer], SortBy = C.Officer, SortDescending = true,
        }, rowFields: [C.Court]);

        var described = BuilderOutputLayout.Describe(plan, From, To, ReportComparison.None);
        Assert.Equal("custom report (not saved); 2026-03-01 to 2026-04-30; source citations; list of court (1 column left out); dated by issue-date", described);

        var about = BuilderOutputLayout.RowsAbout(plan, From, To, [], 3, "now");
        Assert.Contains(new ReportDocumentField("Columns", "Court"), about);
        Assert.Contains(new ReportDocumentField("Sorted by", "Issue date, newest first"), about);
    }

    [Theory]
    [InlineData("15", 18, true)]
    [InlineData("17", 18, true)]
    [InlineData("17", 17, false)]
    [InlineData("18", 18, false)]
    [InlineData("1017", 18, true)]
    [InlineData("1520", 18, true)]
    [InlineData("0118", 18, true)]
    [InlineData("1825", 18, false)]
    [InlineData("1617", 17, true)]
    [InlineData("NN", 18, true)]
    [InlineData("NB", 18, true)]
    [InlineData("BB", 18, true)]
    [InlineData("00", 18, false)]
    [InlineData("99", 18, false)]
    [InlineData(null, 18, false)]
    [InlineData("about ten", 18, false)]
    public void An_age_entered_on_a_nibrs_segment_withholds_by_the_youngest_it_allows(string? age, int limit, bool under) =>
        Assert.Equal(under, ExportJuveniles.ReportedAgeUnder(age, limit));
}
