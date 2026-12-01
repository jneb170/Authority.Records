using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The custom report builder's saved reports and code groups (roadmap 1.28, D24 to D26): the definition's shape, versions,
/// sharing and soft delete, each change an event naming the report and never a record.
/// </summary>
public sealed class SavedReportTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();

    private static SavedReportDefinition Offenses => new()
    {
        Source = "offenses",
        Rows = ["fbi-category"],
        Columns = SavedReports.PeriodDimension,
        Grouping = "Month",
        Measures = ["offenses"],
        Filters = [new SavedReportFilter("offense-code", ["220", "120"])],
        Output = SavedReportOutputs.Table,
    };

    private static SavedReport Report(SavedReportDefinition? definition = null) =>
        SavedReport.Create(Jurisdiction, Agency, Owner, "  Burglary by month  ", "  For the CompStat meeting  ", definition ?? Offenses);

    [Fact]
    public void A_new_report_is_private_to_its_owner_with_its_definition_and_raises_its_saved_event()
    {
        var report = Report();

        Assert.Equal("Burglary by month", report.Name);
        Assert.Equal("For the CompStat meeting", report.Description);
        Assert.Equal(Owner, report.OwnerUserId);
        Assert.Equal(ReportSharings.Private, report.Sharing);
        Assert.Empty(report.SharedUnits);
        Assert.Equal("offenses", report.Source);
        Assert.Equal(["fbi-category"], report.Definition.Rows);
        Assert.Equal(["220", "120"], report.Definition.Filters.Single().Values);
        Assert.NotEqual(Guid.Empty, report.ContentVersion);

        var saved = Assert.IsType<SavedReportSavedDomainEvent>(Assert.Single(report.DomainEvents));
        Assert.True(saved.Created);
        Assert.Equal(report.Id, saved.AggregateId);
        Assert.Equal("Burglary by month", saved.ReportName);
        Assert.Equal("offenses", saved.Definition.Source);
    }

    [Fact]
    public void An_update_moves_the_version_and_one_that_changes_nothing_records_nothing()
    {
        var report = Report();
        report.ClearDomainEvents();
        var version = report.ContentVersion;

        report.Update("Burglary by month", "For the CompStat meeting", Offenses);
        Assert.Empty(report.DomainEvents);
        Assert.Equal(version, report.ContentVersion);

        report.Update("Burglary by week", null, Offenses with { Grouping = "Week" });
        Assert.NotEqual(version, report.ContentVersion);
        Assert.Null(report.Description);
        Assert.Equal("Week", report.Definition.Grouping);
        Assert.False(Assert.IsType<SavedReportSavedDomainEvent>(Assert.Single(report.DomainEvents)).Created);
    }

    [Fact]
    public void A_change_against_an_older_version_is_refused_as_a_conflict()
    {
        var report = Report();
        var read = report.ContentVersion;
        report.Share(ReportSharings.Agency, null, byOwner: true);

        Assert.Throws<RecordVersionConflictException>(() => report.EnsureVersion(read));
        report.EnsureVersion(report.ContentVersion);
        report.EnsureVersion(null);
    }

    [Fact]
    public void Sharing_with_units_needs_the_units_and_only_then()
    {
        var report = Report();
        var patrol = Guid.NewGuid();
        var cid = Guid.NewGuid();

        Assert.Equal("report-sharing.units", Assert.Throws<DomainException>(() => report.Share(ReportSharings.Units, [], true)).Code);
        Assert.Equal("report-sharing.units", Assert.Throws<DomainException>(() => report.Share(ReportSharings.Agency, [patrol], true)).Code);
        Assert.Equal("report-sharing.invalid", Assert.Throws<DomainException>(() => report.Share("Everyone", null, true)).Code);

        report.ClearDomainEvents();
        report.Share(ReportSharings.Units, [cid, patrol, patrol], byOwner: true);
        Assert.Equal(ReportSharings.Units, report.Sharing);
        Assert.Equal(new[] { cid, patrol }.Order(), report.SharedUnits);
        var shared = Assert.IsType<SavedReportSharedDomainEvent>(Assert.Single(report.DomainEvents));
        Assert.Equal(2, shared.UnitIds.Count);
        Assert.True(shared.ByOwner);

        // An administrator makes a departed officer's report private: recorded as theirs, not the owner's.
        report.ClearDomainEvents();
        report.Share(ReportSharings.Private, null, byOwner: false);
        Assert.Empty(report.SharedUnits);
        Assert.False(Assert.IsType<SavedReportSharedDomainEvent>(Assert.Single(report.DomainEvents)).ByOwner);
    }

    [Fact]
    public void A_deleted_report_takes_no_further_change()
    {
        var report = Report();
        report.Delete(byOwner: true);

        Assert.True(report.IsDeleted);
        Assert.IsType<SavedReportDeletedDomainEvent>(report.DomainEvents.Last());
        Assert.Equal("saved-report.deleted", Assert.Throws<DomainException>(() => report.Update("x", null, Offenses)).Code);
        Assert.Equal("saved-report.deleted", Assert.Throws<DomainException>(() => report.Share(ReportSharings.Agency, null, true)).Code);
        Assert.Equal("saved-report.deleted", Assert.Throws<DomainException>(() => report.Delete(true)).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_report_has_a_name(string name) =>
        Assert.Equal("saved-report.name", Assert.Throws<DomainException>(() => SavedReport.Create(Jurisdiction, Agency, Owner, name, null, Offenses)).Code);

    [Fact]
    public void The_name_and_description_have_their_lengths()
    {
        Assert.Equal("saved-report.name", Assert.Throws<DomainException>(() =>
            SavedReport.Create(Jurisdiction, Agency, Owner, new string('n', SavedReports.NameMaxLength + 1), null, Offenses)).Code);
        Assert.Equal("saved-report.description", Assert.Throws<DomainException>(() =>
            SavedReport.Create(Jurisdiction, Agency, Owner, "Name", new string('d', SavedReports.DescriptionMaxLength + 1), Offenses)).Code);
    }

    public static TheoryData<string, SavedReportDefinition> Misshapen => new()
    {
        { "no source", Offenses with { Source = " " } },
        { "three dimensions", Offenses with { Rows = ["fbi-category", "zip"], Columns = "status", Grouping = null } },
        { "a dimension twice", Offenses with { Rows = ["zip", "zip"] } },
        { "the columns in the rows", Offenses with { Rows = ["zip"], Columns = "zip", Grouping = null } },
        { "the period as a row", Offenses with { Rows = [SavedReports.PeriodDimension] } },
        { "a period with no grouping", Offenses with { Grouping = null } },
        { "a grouping without a period", Offenses with { Columns = null } },
        { "no measure", Offenses with { Measures = [] } },
        { "seven measures", Offenses with { Measures = ["a", "b", "c", "d", "e", "f", "g"] } },
        { "a measure twice", Offenses with { Measures = ["offenses", "offenses"] } },
        { "a field filtered twice", Offenses with { Filters = [new("zip", ["78701"]), new("zip", ["78702"])] } },
        { "a filter with no value", Offenses with { Filters = [new("zip", [])] } },
        { "a value too long", Offenses with { Filters = [new("zip", [new string('9', SavedReports.FilterValueMaxLength + 1)])] } },
        {
            "values too long together",
            Offenses with { Filters = [new("zip", Enumerable.Range(0, 40).Select(i => $"{i:00}".PadRight(SavedReports.FilterValueMaxLength, '9')).ToList())] }
        },
        { "too many values", Offenses with { Filters = [new("offense-code", Enumerable.Range(0, SavedReports.MaxFilterValues + 1).Select(i => $"C{i}").ToList())] } },
        { "an unknown output", Offenses with { Output = "Pie" } },
        { "row-level columns on a table", Offenses with { RowFields = ["zip"] } },
        { "a list of records with measures", Offenses with { Output = SavedReportOutputs.Rows, RowFields = ["zip"] } },
        { "a list of records with no columns", new SavedReportDefinition { Source = "offenses", Output = SavedReportOutputs.Rows } },
    };

    [Theory]
    [MemberData(nameof(Misshapen))]
    public void A_misshapen_definition_is_never_stored(string what, SavedReportDefinition definition)
    {
        var refused = Assert.Throws<DomainException>(() => Report(definition));
        Assert.True(refused.Code == "saved-report.definition", what);
    }

    [Fact]
    public void A_list_of_records_has_its_columns_and_no_dimensions_or_measures()
    {
        var report = Report(new SavedReportDefinition { Source = "arrests", Output = SavedReportOutputs.Rows, RowFields = ["zip", "arrest-type"] });
        Assert.Equal(["zip", "arrest-type"], report.Definition.RowFields);
        Assert.Empty(report.Definition.Measures);
    }

    // ---- Code groups (D26) ----

    [Fact]
    public void A_code_group_keeps_its_codes_once_sorted_and_upper_cased()
    {
        var group = ReportCodeGroup.Create(Jurisdiction, Agency, Owner, " Our Part 1 ", ReportCodeGroupKinds.Nibrs, ["13a", "09A", " 120 ", "13A"]);

        Assert.Equal("Our Part 1", group.Name);
        Assert.Equal(["09A", "120", "13A"], group.CodeList);
        Assert.Equal(ReportSharings.Private, group.Sharing);
        var saved = Assert.IsType<ReportCodeGroupSavedDomainEvent>(Assert.Single(group.DomainEvents));
        Assert.True(saved.Created);
        Assert.Equal(["09A", "120", "13A"], saved.Codes);
    }

    [Fact]
    public void A_code_group_has_a_kind_codes_and_a_name()
    {
        Assert.Equal("code-group.kind", Assert.Throws<DomainException>(() =>
            ReportCodeGroup.Create(Jurisdiction, Agency, Owner, "Group", "Ucr", ["120"])).Code);
        Assert.Equal("code-group.codes", Assert.Throws<DomainException>(() =>
            ReportCodeGroup.Create(Jurisdiction, Agency, Owner, "Group", ReportCodeGroupKinds.Nibrs, [])).Code);
        Assert.Equal("code-group.codes", Assert.Throws<DomainException>(() =>
            ReportCodeGroup.Create(Jurisdiction, Agency, Owner, "Group", ReportCodeGroupKinds.Nibrs, ["13 A"])).Code);
        Assert.Equal("code-group.name", Assert.Throws<DomainException>(() =>
            ReportCodeGroup.Create(Jurisdiction, Agency, Owner, "", ReportCodeGroupKinds.Nibrs, ["120"])).Code);
    }

    [Fact]
    public void A_code_group_shares_versions_and_deletes_as_a_report_does()
    {
        var group = ReportCodeGroup.Create(Jurisdiction, Agency, Owner, "Quality of life", ReportCodeGroupKinds.Nibrs, ["290"]);
        var read = group.ContentVersion;
        group.ClearDomainEvents();

        group.Update("Quality of life", ["290"]);
        Assert.Empty(group.DomainEvents);
        group.Update("Quality of life", ["290", "35A"]);
        Assert.Throws<RecordVersionConflictException>(() => group.EnsureVersion(read));

        group.Share(ReportSharings.Agency, null, byOwner: true);
        Assert.Equal(ReportSharings.Agency, group.Sharing);
        group.Delete(byOwner: false);
        Assert.True(group.IsDeleted);
        Assert.False(Assert.IsType<ReportCodeGroupDeletedDomainEvent>(group.DomainEvents.Last()).ByOwner);
        Assert.Equal("code-group.deleted", Assert.Throws<DomainException>(() => group.Update("x", ["290"])).Code);
    }
}
