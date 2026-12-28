using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Saved;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// The custom report builder (roadmap 1.28 PR 7, <c>Documents/specs/1.21-reports.md</c>, D22 to D26) through the real
/// pipeline on SQLite, over a fixture whose figures can be counted by hand: real records, so visibility is the lists' own
/// rule (D10), and fact rows written here. Every figure is checked with its drill-down, which lists what it counted (D19).
/// </summary>
public sealed partial class ReportBuilderTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Analyst = RolePermissions.For(RoleNames.Analyst);
    // A sergeant who also supervises cases: the default role set (1.3 PR 6) moved case supervision to the investigations
    // supervisor, and the two together hold what the patrol supervisor held before.
    private static readonly IReadOnlySet<string> Supervisor =
        RolePermissions.For(RoleNames.Supervisor).Union(RolePermissions.For(RoleNames.InvestigationsSupervisor)).ToHashSet(StringComparer.Ordinal);
    private static readonly ReportParameters Spring = new() { From = new DateOnly(2026, 3, 1), To = new DateOnly(2026, 4, 30) };

    private static ReportDefinition OffensesByCategory => new()
    {
        Source = C.Offenses,
        Rows = [C.FbiCategory],
        Columns = "period",
        Grouping = ReportPeriodGrouping.Month,
        Measures = [M.Offenses, M.IncidentsDistinct],
    };

    // ---- Running a definition (D22 to D24) -------------------------------------------------------------------------

    [Fact]
    public async Task A_definition_counts_what_each_reader_may_open_and_drills_down_to_the_same_rows()
    {
        var f = await FixtureAsync();

        ActWith(Analyst);
        var result = await Send(new RunReportDefinitionQuery(OffensesByCategory, Spring));
        Assert.Equal(["202603", "202604", "total"], result.Columns.Select(c => c.Key));
        Assert.Equal([NibrsOffenseGroups.Violent, NibrsOffenseGroups.Property, NibrsOffenseGroups.Other], result.Rows.Select(r => r.Key));
        // Violent: the robbery (March) and the aggravated assault (April); the juvenile-restricted assault is not counted (D10).
        Assert.Equal([1m, 1m, 1m, 1m, 2m, 2m], Values(result, NibrsOffenseGroups.Violent));
        Assert.Equal([1m, 1m, 0m, 0m, 1m, 1m], Values(result, NibrsOffenseGroups.Property));
        Assert.Equal([1m, 1m, 0m, 0m, 1m, 1m], Values(result, NibrsOffenseGroups.Other));
        // The total counts each offense once: four offenses on three incidents (the other agency's never).
        Assert.Equal([3m, 2m, 1m, 1m, 4m, 3m], result.Total!.Cells.Select(c => c.Value));
        Assert.Null(result.Metadata.DefinitionKey);
        Assert.Null(result.Metadata.SavedReportId);
        Assert.Equal("Custom report: Offenses", result.Metadata.Title);
        Assert.Equal(3, result.Metadata.RecordsCounted);
        Assert.Contains(result.Metadata.HowCounted, n => n.Measure == M.Offenses && n.Text.Contains("Dated by when the offense occurred"));
        Assert.Contains("Counts include only the records you may open.", result.Metadata.Captions);

        var violent = await Send(new GetReportCellRowsQuery(
            new ReportReference(Definition: OffensesByCategory), Spring, new ReportCellReference(M.Offenses, NibrsOffenseGroups.Violent, "total")));
        Assert.Equal(2, violent.TotalCount);
        Assert.Equal([f.I1, f.I3], violent.Items.Select(i => i.RecordId));
        Assert.Equal(["120 Robbery", "13A Aggravated Assault"], violent.Items.Select(i => i.Detail));

        // A holder of restricted.juvenile counts the restricted incident's assault, and its drill-down agrees.
        ActWith(Supervisor);
        var holder = await Send(new RunReportDefinitionQuery(OffensesByCategory, Spring));
        Assert.Equal(2m, Row(holder, NibrsOffenseGroups.Other).Cells[^2].Value);
        var other = await Send(new GetReportCellRowsQuery(
            new ReportReference(Definition: OffensesByCategory), Spring, new ReportCellReference(M.Offenses, NibrsOffenseGroups.Other, null)));
        Assert.Equal([f.I5, f.I1], other.Items.Select(i => i.RecordId));

        // Two dimensions: each row is a pair of values, and a drill-down into one names the pair.
        ActWith(Analyst);
        var byCategoryAndZip = OffensesByCategory with { Rows = [C.FbiCategory, C.Zip] };
        var pairs = await Send(new RunReportDefinitionQuery(byCategoryAndZip, Spring));
        var violentDowntown = NibrsOffenseGroups.Violent + "|78701";
        Assert.Contains(violentDowntown, pairs.Rows.Select(r => r.Key));
        Assert.Equal(1m, Row(pairs, violentDowntown).Cells[^2].Value);
        var drilled = await Send(new GetReportCellRowsQuery(
            new ReportReference(Definition: byCategoryAndZip), Spring, new ReportCellReference(M.Offenses, violentDowntown, "total")));
        Assert.Equal([f.I1], drilled.Items.Select(i => i.RecordId));
        Assert.Equal(["120 Robbery"], drilled.Items.Select(i => i.Detail));
    }

    [Fact]
    public async Task A_record_with_two_weapons_is_in_both_rows_and_counted_once_in_the_total()
    {
        var f = await FixtureAsync();
        ActWith(Analyst);
        var byWeapon = new ReportDefinition { Source = C.Offenses, Rows = [C.Weapon], Measures = [M.Offenses] };

        var result = await Send(new RunReportDefinitionQuery(byWeapon, Spring));
        // The aggravated assault (knife and hands) is in two rows; the robbery (handgun) and the assault (hands) in one each.
        Assert.Equal(1m, Row(result, "firearm").Cells.Single().Value);
        Assert.Equal(1m, Row(result, "knife").Cells.Single().Value);
        Assert.Equal(2m, Row(result, "personal").Cells.Single().Value);
        Assert.Equal(1m, Row(result, "none").Cells.Single().Value);
        Assert.Equal(4m, result.Total!.Cells.Single().Value);
        Assert.True(result.Metadata.RowsOverlap);
        Assert.Contains(result.Metadata.Captions, c => c.Contains("add up to more than the total"));

        var total = await Send(new GetReportCellRowsQuery(new ReportReference(Definition: byWeapon), Spring, new ReportCellReference(M.Offenses, null, null)));
        Assert.Equal(4, total.TotalCount);
        Assert.Equal(4, total.Items.Count);
        Assert.All(total.Items, i => Assert.Equal(1, i.Counted));
        Assert.Contains(total.Items, i => i.RecordId == f.I3);

        // Incidents by weapon: the assault's incident is in two rows, but stands for its one offense in the total's list.
        var incidents = byWeapon with { Measures = [M.IncidentsDistinct] };
        var distinct = await Send(new GetReportCellRowsQuery(new ReportReference(Definition: incidents), Spring, new ReportCellReference(M.IncidentsDistinct, null, null)));
        Assert.Equal(3, distinct.TotalCount);
        Assert.Equal(1, distinct.Items.Single(i => i.RecordId == f.I3).Counted);
        Assert.Equal(2, distinct.Items.Single(i => i.RecordId == f.I1).Counted);
    }

    [Fact]
    public async Task Filters_narrow_by_codes_areas_units_and_let_unfounded_offenses_in_only_when_asked()
    {
        var f = await FixtureAsync();
        ActWith(Analyst);
        var count = new ReportDefinition { Source = C.Offenses, Measures = [M.Offenses] };

        async Task<decimal?> Count(params ReportFilter[] filters) =>
            (await Send(new RunReportDefinitionQuery(count with { Filters = filters }, Spring))).Rows.Single().Cells.Single().Value;

        Assert.Equal(4m, await Count());
        Assert.Equal(2m, await Count(new ReportFilter(C.OffenseCode, ["120", "13A"])));
        // A ZIP code as typed with its four digits is the area the facts keep (D6).
        Assert.Equal(2m, await Count(new ReportFilter(C.Zip, ["78701-1234"])));
        Assert.Equal(3m, await Count(new ReportFilter(C.OwningUnit, [f.Patrol.ToString("D")])));
        // The unit filter takes the units beneath it.
        Assert.Equal(3m, await Count(new ReportFilter(C.OwningUnit, [f.Division.ToString("D")])));
        Assert.Equal(1m, await Count(new ReportFilter(C.OwningUnit, [ReportFieldDefinition.None])));
        Assert.Equal(4m, await Count(new ReportFilter(C.OwningUnit, [f.Patrol.ToString("D"), ReportFieldDefinition.None])));
        Assert.Equal(1m, await Count(new ReportFilter(C.Attempted, ["attempted"])));

        // D2: the unfounded rape is left out unless a filter asks for it, and then the output says so.
        var withUnfounded = await Send(new RunReportDefinitionQuery(count with { Filters = [new ReportFilter(C.Unfounded, ["yes", "no"])] }, Spring));
        Assert.Equal(5m, withUnfounded.Rows.Single().Cells.Single().Value);
        Assert.Contains(withUnfounded.Metadata.Captions, c => c.Contains("Unfounded offenses are included"));
        Assert.Equal(1m, await Count(new ReportFilter(C.Unfounded, ["yes"])));
    }

    [Fact]
    public async Task A_field_derived_from_another_record_reads_it_through_the_readers_visible_set()
    {
        var f = await FixtureAsync();
        var linked = new ReportDefinition { Source = C.Arrests, Rows = [C.LinkedIncident], Measures = [M.Arrests] };

        // The second arrest is linked to the juvenile-restricted incident: for a reader who cannot open it, not linked (D23).
        ActWith(Analyst);
        var analyst = await Send(new RunReportDefinitionQuery(linked, Spring));
        Assert.Equal(1m, Row(analyst, "yes").Cells.Single().Value);
        Assert.Equal(1m, Row(analyst, "no").Cells.Single().Value);
        ActWith(Supervisor);
        var supervisor = await Send(new RunReportDefinitionQuery(linked, Spring));
        Assert.Equal(2m, Row(supervisor, "yes").Cells.Single().Value);

        // Cleared through an arrest the reader may open (D7): the robbery's incident, by the first arrest.
        ActWith(Analyst);
        var cleared = await Send(new RunReportDefinitionQuery(new ReportDefinition { Source = C.Incidents, Rows = [C.Cleared], Measures = [M.IncidentsCounted] }, Spring));
        Assert.Equal(1m, Row(cleared, "arrest").Cells.Single().Value);
        Assert.Equal(1m, Row(cleared, "exceptional").Cells.Single().Value);
        Assert.Equal(1m, Row(cleared, "not-cleared").Cells.Single().Value);

        // Once that arrest is juvenile-restricted, a colleague who cannot open it (who neither holds restricted.juvenile
        // nor took part in it) reads the incident as not cleared (D7); a holder of restricted.juvenile still reads it as
        // cleared by arrest.
        await using (var db = CreateDb())
        {
            var clearing = await db.ClearanceFacts.IgnoreQueryFilters().Where(c => c.IncidentId == f.I1).Select(c => c.SourceId).SingleAsync();
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(clearing, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Analyst);
        var byCleared = new ReportDefinition { Source = C.Incidents, Rows = [C.Cleared], Measures = [M.IncidentsCounted] };
        var hidden = await Send(new RunReportDefinitionQuery(byCleared, Spring));
        Assert.DoesNotContain("arrest", hidden.Rows.Select(r => r.Key));
        Assert.Equal(2m, Row(hidden, "not-cleared").Cells.Single().Value);
        ActWith(Supervisor);
        Assert.Equal(1m, Row(await Send(new RunReportDefinitionQuery(byCleared, Spring)), "arrest").Cells.Single().Value);
    }

    [Fact]
    public async Task A_dimension_or_filter_the_reader_may_not_use_is_refused_naming_the_permission()
    {
        await FixtureAsync();
        ActWith(Without(Analyst, Permissions.LocationRead));
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            Send(new RunReportDefinitionQuery(OffensesByCategory with { Rows = [C.Zip] }, Spring)));
        Assert.Equal(Permissions.LocationRead, refused.Permission);
        refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            Send(new RunReportDefinitionQuery(OffensesByCategory with { Filters = [new ReportFilter(C.City, ["Austin"])] }, Spring)));
        Assert.Equal(Permissions.LocationRead, refused.Permission);

        // Running a definition that is not saved is building (reports.build).
        ActWith(Officer);
        refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new RunReportDefinitionQuery(OffensesByCategory, Spring)));
        Assert.Equal(Permissions.ReportsBuild, refused.Permission);

        // An unknown field is refused before anything runs (D24).
        ActWith(Analyst);
        var invalid = await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new RunReportDefinitionQuery(OffensesByCategory with { Rows = ["victim-name"] }, Spring)));
        Assert.Contains(invalid.Errors, e => e.PropertyName == "Definition.Rows");
    }

    public static TheoryData<string, string, string> FieldsNeedingMore()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var source in C.Sources)
        {
            foreach (var field in source.Fields.Where(f => f.Needs.Count > 0 && (f.Uses & (ReportFieldUses.Dimension | ReportFieldUses.Filter)) != 0))
            {
                foreach (var permission in field.Needs)
                    data.Add(source.Key, field.Key, permission);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(FieldsNeedingMore))]
    public async Task Every_field_that_needs_a_permission_is_refused_without_it(string source, string field, string permission)
    {
        // Every permission but the one the field needs (D23, D25); the refusal names it before the facts are even read.
        var everything = Permissions.All.ToHashSet(StringComparer.Ordinal);
        ActWith(Without(everything, permission));
        var definition = C.Find(source)!;
        var use = definition.Field(field)!;
        var report = new ReportDefinition
        {
            Source = source,
            Measures = [definition.Measures[0]],
            Rows = use.Uses.HasFlag(ReportFieldUses.Dimension) ? [field] : [],
            Filters = use.Uses.HasFlag(ReportFieldUses.Dimension) ? [] : [new ReportFilter(field, [use.Values?[0].Key ?? "yes"])],
        };
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new RunReportDefinitionQuery(report, Spring)));
        Assert.Equal(permission, refused.Permission);
    }

    [Fact]
    public async Task A_texas_field_is_refused_outside_texas_and_offered_in_it()
    {
        await FixtureAsync();
        ActWith(null);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        ActWith(Analyst);
        var dps = new ReportDefinition { Source = C.ArrestCharges, Rows = [C.DpsCode], Measures = [M.ArrestCharges] };
        var invalid = await Assert.ThrowsAsync<ValidationException>(() => Send(new RunReportDefinitionQuery(dps, Spring)));
        Assert.Contains(invalid.Errors, e => e.ErrorMessage.Contains("DPS offense code"));
        var catalog = await Send(new GetReportCatalogQuery());
        Assert.DoesNotContain(catalog.Sources.Single(s => s.Key == C.ArrestCharges).Fields, x => x.Key == C.DpsCode);

        ActWith(null);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX"));
        ActWith(Analyst);
        var texas = await Send(new RunReportDefinitionQuery(dps, Spring));
        Assert.Equal(3m, texas.Total!.Cells.Single().Value);
        Assert.Contains((await Send(new GetReportCatalogQuery())).Sources.Single(s => s.Key == C.ArrestCharges).Fields, x => x.Key == C.DpsCode);
    }

    [Fact]
    public async Task The_catalog_lists_the_sources_and_fields_a_builder_may_use()
    {
        ActWith(Officer);
        Assert.Empty((await Send(new GetReportCatalogQuery())).Sources);

        ActWith(Without(Analyst, Permissions.ArrestRead));
        var catalog = await Send(new GetReportCatalogQuery());
        Assert.DoesNotContain(catalog.Sources, s => s.Key is C.Arrests or C.ArrestCharges);
        var citations = catalog.Sources.Single(s => s.Key == C.Citations);
        Assert.DoesNotContain(citations.Fields, x => x.Key == C.Officer); // reports.officer
        ActWith(Supervisor);
        Assert.Contains((await Send(new GetReportCatalogQuery())).Sources.Single(s => s.Key == C.Citations).Fields, x => x.Key == C.Officer && x.ByNameOnly);
    }

    [Fact]
    public async Task Cases_are_counted_by_the_date_chosen_with_their_median_age_now()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
        var cases = new ReportDefinition { Source = C.Cases, Rows = [C.CaseState], Measures = [M.CasesCounted, M.CasesMedianAge] };

        var result = await Send(new RunReportDefinitionQuery(cases, new ReportParameters { From = today.AddDays(-200), To = today }));
        Assert.Equal([nameof(CaseStatus.Unassigned), nameof(CaseStatus.Active), nameof(CaseStatus.Closed)], result.Rows.Select(r => r.Key));
        Assert.Equal([1m, 40m], Row(result, nameof(CaseStatus.Unassigned)).Cells.Select(c => c.Value));
        Assert.Equal([1m, 10m], Row(result, nameof(CaseStatus.Active)).Cells.Select(c => c.Value));
        // A closed case is counted, and has no age.
        Assert.Equal([1m, null], Row(result, nameof(CaseStatus.Closed)).Cells.Select(c => c.Value));
        Assert.Contains(result.Metadata.HowCounted, n => n.Text.Contains("Dated by the date the case was opened"));

        var closed = await Send(new RunReportDefinitionQuery(cases with { DateField = C.Closed }, new ReportParameters { From = today.AddDays(-7), To = today }));
        Assert.Equal([nameof(CaseStatus.Closed)], closed.Rows.Select(r => r.Key));

        // A suspended case is not open (D9): it has no open age, and its own band, as the standard case report keeps it apart.
        var suspendedId = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(f.I5));
        await using (var db = CreateDb())
        {
            var number = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == f.I5).Select(i => i.RecordNumber).SingleAsync();
            await db.CaseFacts.IgnoreQueryFilters().Where(c => c.CaseId == suspendedId).ExecuteDeleteAsync();
            db.CaseFacts.Add(Case(suspendedId, f.I5, number, CaseStatus.Suspended, today.AddDays(-60)) with
            {
                AssignedUnitId = f.Patrol, AssignedDate = today.AddDays(-50), AssignedDay = today.AddDays(-50).DayNumber, StatusChangedDate = today.AddDays(-5),
            });
            await db.SaveChangesAsync();
        }
        var withSuspended = await Send(new RunReportDefinitionQuery(cases, new ReportParameters { From = today.AddDays(-200), To = today }));
        Assert.Equal([1m, null], Row(withSuspended, nameof(CaseStatus.Suspended)).Cells.Select(c => c.Value));
        // The median of the open cases only: 10 and 40 days, never the suspended case's 50.
        Assert.Equal([4m, 25m], withSuspended.Total!.Cells.Select(c => c.Value));
        var bands = await Send(new RunReportDefinitionQuery(
            new ReportDefinition { Source = C.Cases, Rows = [C.CaseAge], Measures = [M.CasesCounted] }, new ReportParameters { From = today.AddDays(-200), To = today }));
        Assert.Equal(1m, Row(bands, "0-30").Cells.Single().Value);
        Assert.Equal(1m, Row(bands, "31-60").Cells.Single().Value);
        Assert.Equal(1m, Row(bands, "suspended").Cells.Single().Value);
        Assert.Equal(1m, Row(bands, "closed").Cells.Single().Value);
    }

    [Fact]
    public async Task Victims_are_counted_once_each_with_their_incidents_once_and_a_victims_list_shows_no_address()
    {
        var f = await FixtureAsync();
        await using (var db = CreateDb())
        {
            var numbers = await db.Incidents.IgnoreQueryFilters().ToDictionaryAsync(i => i.Id, i => i.RecordNumber);
            VictimFact Victim(Guid incident, string code, DateOnly occurred) => new()
            {
                IncidentId = incident, VictimId = Guid.NewGuid(), JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = numbers[incident],
                Status = nameof(RecordStatus.Open), OccurredDate = occurred, OccurredYear = occurred.Year, OccurredMonth = occurred.Month,
                OccurredDay = occurred.DayNumber, OccurredHour = 12, EnteredDate = occurred, EnteredYear = occurred.Year, EnteredMonth = occurred.Month,
                EnteredDay = occurred.DayNumber, ApprovedDate = occurred, ApprovedYear = occurred.Year, ApprovedMonth = occurred.Month,
                ApprovedDay = occurred.DayNumber, OffenseCode = code, FbiCategory = NibrsOffenseGroups.CategoryOf(code),
                CrimeAgainst = NibrsOffenseGroups.CrimeAgainstOf(code) ?? string.Empty, VictimType = "I", AgeBand = ReportAgeBands.From25To34,
            };
            db.VictimFacts.AddRange(
                Victim(f.I1, "120", new DateOnly(2026, 3, 15)),
                Victim(f.I3, "13A", new DateOnly(2026, 4, 1)),
                Victim(f.I3, "13A", new DateOnly(2026, 4, 1)),
                // The juvenile-restricted incident's victim: not counted for a reader without restricted.juvenile (D10).
                Victim(f.I5, "13B", new DateOnly(2026, 3, 10)));
            await db.SaveChangesAsync();
        }

        ActWith(Analyst);
        var victims = new ReportDefinition { Source = C.Victims, Rows = [C.VictimType], Measures = [M.Victims, M.VictimIncidents] };
        var result = await Send(new RunReportDefinitionQuery(victims, Spring));
        Assert.Equal([3m, 2m], Values(result, "I"));
        var drilled = await Send(new GetReportCellRowsQuery(new ReportReference(Definition: victims), Spring, new ReportCellReference(M.Victims, "I", null)));
        Assert.Equal([f.I1, f.I3, f.I3], drilled.Items.Select(i => i.RecordId).OrderBy(id => id == f.I1 ? 0 : 1));

        // A victim's row never carries an address (D12): the list offers the area and the hundred block only.
        var list = new ReportDefinition { Source = C.Victims, Output = ReportOutput.Rows, RowFields = [C.OffenseCode, C.Address] };
        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new GetReportRowsQuery(new ReportReference(Definition: list), Spring)));
        Assert.Contains(refused.Errors, e => e.ErrorMessage.Contains("\"address\""));
        var page = await Send(new GetReportRowsQuery(new ReportReference(Definition: list with { RowFields = [C.OffenseCode, C.HundredBlock] }), Spring));
        Assert.Equal(3, page.TotalCount);
    }

    [Fact]
    public async Task A_level_filter_matches_the_level_as_the_rows_hold_it_in_any_state()
    {
        await FixtureAsync();
        // As a Texas agency's builder writes them: the DPS level code of each charge.
        await using (var db = CreateDb())
            await db.ArrestChargeFacts.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(c => c.Level, "F2"));
        ActWith(Analyst);
        var byLevel = new ReportDefinition
        {
            Source = C.ArrestCharges, Rows = [C.ChargeLevel], Measures = [M.ArrestCharges], Filters = [new ReportFilter(C.ChargeLevel, ["f2"])],
        };
        var texas = await Send(new RunReportDefinitionQuery(byLevel, Spring));
        Assert.Equal(["F2"], texas.Rows.Select(r => r.Key));
        Assert.Equal(3m, texas.Total!.Cells.Single().Value);

        // Outside Texas a charge's level is its name, "Felony" or "Misdemeanor", and a filter takes it in any case.
        ActWith(null);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await using (var db = CreateDb())
            await db.ArrestChargeFacts.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(c => c.Level, "Felony"));
        ActWith(Analyst);
        var elsewhere = await Send(new RunReportDefinitionQuery(
            byLevel with { Filters = [new ReportFilter(C.ChargeLevel, ["FELONY", "misdemeanor"])] }, Spring));
        Assert.Equal(["Felony"], elsewhere.Rows.Select(r => r.Key));
        Assert.Equal(3m, elsewhere.Total!.Cells.Single().Value);
        // A Texas level is refused there, not counted as nothing.
        var texasLevel = await Assert.ThrowsAsync<ValidationException>(() => Send(new RunReportDefinitionQuery(byLevel, Spring)));
        Assert.Contains(texasLevel.Errors, e => e.ErrorMessage.Contains("Texas offense level"));
    }

    // ---- Row-level output (D23, D31) --------------------------------------------------------------------------------

    [Fact]
    public async Task A_list_of_records_pages_its_rows_and_leaves_out_a_column_the_reader_may_not_see()
    {
        var f = await FixtureAsync();
        var list = new ReportDefinition
        {
            Source = C.Offenses, Output = ReportOutput.Rows, RowFields = [C.OffenseCode, C.Zip, C.Address], SortBy = BuilderRows.DateSort,
        };

        ActWith(Analyst);
        var page = await Send(new GetReportRowsQuery(new ReportReference(Definition: list), Spring, PageSize: 2));
        Assert.Equal(4, page.TotalCount);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal([C.OffenseCode, C.Zip, C.Address], page.Columns.Select(c => c.Key));
        Assert.Equal(f.I1, page.Items[0].RecordId);
        Assert.Equal(f.Number1, page.Items[0].Number);
        Assert.Equal(["120 Robbery", "78701"], page.Items[0].Values.Take(2));
        Assert.Equal("100 Congress, Austin", page.Items[0].Values[2]);
        Assert.DoesNotContain("Apt", page.Items[0].Values[2]);
        var last = await Send(new GetReportRowsQuery(new ReportReference(Definition: list), Spring, PageNumber: 9, PageSize: 2));
        Assert.Equal(2, last.PageNumber);
        Assert.Equal(["13A Aggravated Assault", "No location", "No location"], last.Items[^1].Values);
        // Sorted by one of its columns rather than the date.
        var byCode = await Send(new GetReportRowsQuery(new ReportReference(Definition: list with { SortBy = C.OffenseCode, SortDescending = true }), Spring));
        Assert.Equal(["220", "13B", "13A", "120"], byCode.Items.Select(i => i.Values[0].Split(' ')[0]));

        // Without location.read the place columns are left out and named (D11), not refused.
        ActWith(Without(Analyst, Permissions.LocationRead));
        var narrow = await Send(new GetReportRowsQuery(new ReportReference(Definition: list), Spring));
        Assert.Equal([C.OffenseCode], narrow.Columns.Select(c => c.Key));
        Assert.Equal(2, narrow.NotIncluded.Count);
        Assert.All(narrow.NotIncluded, n => Assert.Contains(Permissions.LocationRead, n.Reason));

        // A table has cells, not rows; a list of records has rows, not cells.
        ActWith(Analyst);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetReportRowsQuery(new ReportReference(Definition: OffensesByCategory), Spring)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new RunReportDefinitionQuery(list, Spring)));
    }

    // ---- Saved reports and sharing (D25) ------------------------------------------------------------------------------

    [Fact]
    public async Task A_saved_report_runs_for_whoever_it_is_shared_with_under_their_own_visibility()
    {
        var f = await FixtureAsync();
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        var saved = await Send(new SaveReportCommand(null, null, "Offenses by category", "By month", OffensesByCategory));
        Assert.True(saved.IsMine);
        Assert.True(saved.MayChange);
        Assert.Equal(ReportSharing.Private, saved.Sharing);

        var owner = await Send(new RunSavedReportQuery(saved.Id, Spring));
        Assert.Equal(saved.Id, owner.Metadata.SavedReportId);
        Assert.Equal(1, owner.Metadata.DefinitionVersion);
        Assert.Equal("Offenses by category", owner.Metadata.Title);
        Assert.Equal(5m, owner.Total!.Cells[^2].Value);

        // Private: not found for a colleague, even in the same unit.
        ActAs(f.PatrolOfficer, AgencyA);
        ActWith(Officer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RunSavedReportQuery(saved.Id, Spring)));

        // Shared with the division: a member of a unit beneath it runs it, under their own visibility (no juvenile restriction).
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        var shared = await Send(new ShareReportCommand(saved.Id, saved.Version, ReportSharing.Units, [f.Division]));
        Assert.Equal([f.Division], shared.SharedUnitIds);
        ActAs(f.PatrolOfficer, AgencyA);
        ActWith(Officer);
        var colleague = await Send(new RunSavedReportQuery(saved.Id, Spring));
        Assert.Equal(4m, colleague.Total!.Cells[^2].Value);
        var mine = await Send(new GetSavedReportsQuery());
        Assert.Empty(mine.Mine);
        Assert.Equal([saved.Id], mine.SharedWithMe.Select(r => r.Id));
        Assert.Empty(mine.Others);
        // Somebody outside the division does not find it.
        ActAs(Guid.NewGuid(), AgencyA);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RunSavedReportQuery(saved.Id, Spring)));

        // Shared with the agency: anyone there may run it; another agency's user never finds it.
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        await Send(new ShareReportCommand(saved.Id, shared.Version, ReportSharing.Agency, []));
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Officer);
        Assert.NotNull(await Send(new RunSavedReportQuery(saved.Id, Spring)));
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RunSavedReportQuery(saved.Id, Spring)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetSavedReportQuery(saved.Id)));
    }

    [Fact]
    public async Task A_shared_report_is_refused_to_a_reader_without_a_filters_permission_and_leaves_out_a_column()
    {
        await FixtureAsync();
        ActWith(Supervisor);
        var byOfficer = await Send(new SaveReportCommand(null, null, "Citations by officer", null, new ReportDefinition
        {
            Source = C.Citations, Rows = [C.Officer], Measures = [M.Citations],
        }));
        var list = await Send(new SaveReportCommand(null, null, "Arrests listed", null, new ReportDefinition
        {
            Source = C.Arrests, Output = ReportOutput.Rows, RowFields = [C.MostSeriousCharge, C.HundredBlock],
        }));
        await Send(new ShareReportCommand(byOfficer.Id, byOfficer.Version, ReportSharing.Agency, []));
        await Send(new ShareReportCommand(list.Id, list.Version, ReportSharing.Agency, []));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Without(Officer, Permissions.LocationRead));
        var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(new RunSavedReportQuery(byOfficer.Id, Spring)));
        Assert.Equal(Permissions.ReportsOfficer, refused.Permission);
        var rows = await Send(new GetReportRowsQuery(new ReportReference(SavedReportId: list.Id), Spring));
        Assert.Equal([C.MostSeriousCharge], rows.Columns.Select(c => c.Key));
        Assert.Contains(rows.NotIncluded, n => n.What.Contains("hundred block"));
        // The arrests of 5 and 20 March; the juvenile's in May is outside the period.
        Assert.Equal(2, rows.TotalCount);
    }

    [Fact]
    public async Task A_report_read_withholds_filter_values_its_reader_may_not_use_and_offers_no_change_they_could_not_save()
    {
        await FixtureAsync();
        ActWith(Supervisor);
        var byDimension = await Send(new SaveReportCommand(null, null, "Citations by officer", null, new ReportDefinition
        {
            Source = C.Citations, Rows = [C.Officer], Measures = [M.Citations],
        }));
        var byFilter = await Send(new SaveReportCommand(null, null, "One officer's citations", null, new ReportDefinition
        {
            Source = C.Citations, Columns = SavedReports.PeriodDimension, Measures = [M.Citations],
            Filters = [new ReportFilter(C.Officer, ["badge:4471"])],
        }));
        Assert.True(byDimension.MayChange);
        Assert.Equal(["badge:4471"], Assert.Single(byFilter.Definition.Filters).Values);

        // The owner, since their role lost reports.officer: the filter's values are withheld and named, and neither report
        // offers a change, which the save would refuse (the dimension needs the permission too).
        ActWith(Without(Supervisor, Permissions.ReportsOfficer));
        var dimensionRead = await Send(new GetSavedReportQuery(byDimension.Id));
        Assert.Empty(dimensionRead.NotIncluded);
        Assert.False(dimensionRead.MayChange);
        Assert.True(dimensionRead.MayUnshareOrDelete);
        var filterRead = await Send(new GetSavedReportQuery(byFilter.Id));
        Assert.Empty(Assert.Single(filterRead.Definition.Filters).Values);
        Assert.Equal(C.Officer, filterRead.Definition.Filters[0].Field);
        Assert.Equal($"needs {Permissions.ReportsOfficer}", Assert.Single(filterRead.NotIncluded).Reason);
        Assert.False(filterRead.MayChange);

        // A filter on a field the catalog no longer has keeps no values for anyone: what it held cannot be judged.
        var (agency, owner) = (Acting.AgencyId, Acting.UserId);
        Guid retired;
        await using (var db = CreateDb())
        {
            var report = SavedReport.Create(JurisdictionId, agency, owner, "Retired field", null, new SavedReportDefinition
            {
                Source = C.Citations, Measures = [M.Citations], Output = nameof(ReportOutput.Table),
                Filters = [new SavedReportFilter("retired-field", ["badge:4471"])],
            });
            db.SavedReports.Add(report);
            await db.SaveChangesAsync();
            retired = report.Id;
        }
        ActWith(Supervisor);
        var retiredRead = await Send(new GetSavedReportQuery(retired));
        Assert.Empty(Assert.Single(retiredRead.Definition.Filters).Values);
        Assert.Single(retiredRead.NotIncluded);
        Assert.False(retiredRead.MayChange);
    }

    [Fact]
    public async Task Only_the_owner_changes_a_report_at_the_version_read_and_an_administrator_may_unshare_or_delete_it()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var saved = await Send(new SaveReportCommand(null, null, "Burglary", null, OffensesByCategory));
        var changed = await Send(new SaveReportCommand(saved.Id, saved.Version, "Burglary by week", "Weekly",
            OffensesByCategory with { Grouping = ReportPeriodGrouping.Week }));
        Assert.NotEqual(saved.Version, changed.Version);
        Assert.Equal(ReportPeriodGrouping.Week, changed.Definition.Grouping);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new SaveReportCommand(saved.Id, saved.Version, "Stale", null, OffensesByCategory)));
        var shared = await Send(new ShareReportCommand(saved.Id, changed.Version, ReportSharing.Agency, []));

        // A colleague who may build saves a copy; they cannot change the original.
        ActAs(f.PatrolOfficer, AgencyA);
        ActWith(Analyst);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new SaveReportCommand(saved.Id, shared.Version, "Mine now", null, OffensesByCategory)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeleteReportCommand(saved.Id, shared.Version)));
        var copy = await Send(new SaveReportCommand(null, null, "Burglary (copy)", null, shared.Definition));
        Assert.True(copy.IsMine);

        // An administrator (admin.config) may make it private or delete it, but not share it on.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.ReportsRun, Permissions.AdminConfig, Permissions.IncidentRead });
        // The administrator sees what is shared with everyone as anyone does, and the agency's private reports apart.
        var listed = await Send(new GetSavedReportsQuery());
        Assert.Contains(listed.SharedWithMe, r => r.Id == saved.Id);
        Assert.Equal([copy.Id], listed.Others.Select(r => r.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ShareReportCommand(saved.Id, shared.Version, ReportSharing.Agency, [])));
        var unshared = await Send(new ShareReportCommand(saved.Id, shared.Version, ReportSharing.Private, []));
        Assert.False(unshared.IsMine);
        await Send(new DeleteReportCommand(saved.Id, unshared.Version));

        // A deleted report no longer runs, for its owner either; its change rows name the report, not a record.
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RunSavedReportQuery(saved.Id, Spring)));
        await using var db = CreateDb();
        var named = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AggregateId == saved.Id).OrderBy(a => a.AggregateVersion).ToListAsync();
        var rows = named.Where(r => r.Category == AuditCategories.Change).ToList();
        Assert.Equal(["Created", "Updated", "Shared", "Shared", "Deleted"], rows.Select(r => r.ActionType));
        Assert.All(named, r => Assert.Equal("SavedReport", r.RecordType));
        Assert.Contains("by an administrator", rows[^1].Message);
        // Each refused change names the report too (roadmap 1.4, #500); none reads as a change that happened.
        var refused = named.Where(r => r.Category == AuditCategories.Command).ToList();
        Assert.NotEmpty(refused);
        Assert.All(refused, r => Assert.NotEqual(AuditOutcomes.Succeeded, r.Outcome));
        Assert.Equal(named.Count, rows.Count + refused.Count);
    }

    // ---- Code groups (D26) --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_code_group_filters_and_groups_offenses_and_a_deleted_one_stops_its_reports()
    {
        await FixtureAsync();
        ActWith(Analyst);
        var violent = await Send(new SaveReportCodeGroupCommand(null, null, "Our violent", ReportCodeGroupKind.Nibrs, ["120", "13A", "09A"]));
        var assaults = await Send(new SaveReportCodeGroupCommand(null, null, "Assaults", ReportCodeGroupKind.Nibrs, ["13A", "13B"]));
        var groups = new ReportFilter(C.CodeGroup, [violent.Id.ToString("D"), assaults.Id.ToString("D")]);

        var result = await Send(new RunReportDefinitionQuery(
            new ReportDefinition { Source = C.Offenses, Rows = [C.CodeGroup], Measures = [M.Offenses], Filters = [groups] }, Spring));
        Assert.Equal(2m, Row(result, violent.Id.ToString("D")).Cells.Single().Value);
        Assert.Equal(2m, Row(result, assaults.Id.ToString("D")).Cells.Single().Value);
        Assert.Equal("Our violent", Row(result, violent.Id.ToString("D")).Label);
        // The aggravated assault is in both groups: counted once in the total, and the output lists each group's codes.
        Assert.Equal(3m, result.Total!.Cells.Single().Value);
        Assert.Contains(result.Metadata.Captions, c => c.Contains("\"Assaults\"") && c.Contains("13A, 13B"));

        // A group a colleague keeps private is not one another builder may name.
        ActAs(Guid.NewGuid(), AgencyA);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new RunReportDefinitionQuery(
            new ReportDefinition { Source = C.Offenses, Measures = [M.Offenses], Filters = [groups] }, Spring)));

        // A saved report that uses a deleted group no longer runs, and says why.
        ActAs(UserA, AgencyA);
        var saved = await Send(new SaveReportCommand(null, null, "Violent", null,
            new ReportDefinition { Source = C.Offenses, Measures = [M.Offenses], Filters = [new ReportFilter(C.CodeGroup, [violent.Id.ToString("D")])] }));
        await Send(new DeleteReportCodeGroupCommand(violent.Id, violent.Version));
        var stopped = await Assert.ThrowsAsync<ValidationException>(() => Send(new RunSavedReportQuery(saved.Id, Spring)));
        Assert.Contains(stopped.Errors, e => e.ErrorMessage.Contains("no longer exists"));

        // A NIBRS group never matches what the source cannot: a DPS group is a Texas list of charges.
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new SaveReportCodeGroupCommand(null, null, "Bad", ReportCodeGroupKind.Nibrs, ["999"])));
    }

    [Fact]
    public async Task Before_the_first_fill_a_builder_run_says_the_figures_are_being_prepared()
    {
        await FixtureAsync(complete: false);
        ActWith(Analyst);
        await Assert.ThrowsAsync<ReportFactsBuildingException>(() => Send(new RunReportDefinitionQuery(OffensesByCategory, Spring)));
    }

    // ---- Fixture -----------------------------------------------------------------------------------------------------

    private sealed record Fixture(Guid I1, Guid I2, Guid I3, Guid I5, string Number1, Guid Division, Guid Patrol, Guid PatrolOfficer);

    /// <summary>
    /// <list type="bullet">
    /// <item>I1 (15 March 2026, ZIP 78701, Patrol): a robbery with a handgun and a simple assault by hands; cleared by the
    /// first arrest, which is linked to it;</item>
    /// <item>I2 (31 March, ZIP 78702, Patrol): an attempted burglary, no weapon, cleared exceptionally on 15 April;</item>
    /// <item>I3 (1 April, no location, no unit): an aggravated assault with a knife and hands, and an unfounded rape;</item>
    /// <item>I5 (10 March, juvenile-restricted): a simple assault;</item>
    /// <item>one incident of the second agency;</item>
    /// <item>arrests on 5 March (robbery, linked to I1) and 20 March (no charge, linked to I5), and a juvenile's in May;</item>
    /// <item>cases: one active assigned 10 days ago, one unassigned opened 40 days ago, one closed yesterday;</item>
    /// <item>units: a division and Patrol beneath it, whose officer is assigned there.</item>
    /// </list>
    /// </summary>
    private async Task<Fixture> FixtureAsync(bool complete = true)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
        var division = OrgUnit.Create(JurisdictionId, AgencyA, "Field Operations", null, OrgUnitKind.Division, null, null);
        var patrol = OrgUnit.Create(JurisdictionId, AgencyA, "Patrol", null, OrgUnitKind.Unit, null, division);
        var patrolOfficer = Guid.NewGuid();
        await using (var db = CreateDb())
        {
            db.OrgUnits.AddRange(division, patrol);
            var personnel = Personnel.Create(JurisdictionId, AgencyA, patrolOfficer);
            personnel.Assign(patrol, AssignmentPosition.Member, AssignmentKind.Primary, null, today.AddDays(-30), null, UserA, DateTime.UtcNow);
            db.Personnel.Add(personnel);
            await db.SaveChangesAsync();
        }

        var central = await CreateLocationAsync("Congress", "Austin");
        var east = await CreateLocationAsync("Chicon", "Austin");
        var i1 = await CreateIncidentAsync();
        var i2 = await CreateIncidentAsync();
        var i3 = await CreateIncidentAsync();
        var colleague = Guid.NewGuid();
        ActAs(colleague, AgencyA);
        var i5 = await CreateIncidentAsync();
        var youngId = await CreateNameAsync("YOUNG", "SAM", DateTime.UtcNow.Date.AddYears(-14));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, i5, youngId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        ActAs(UserA, AgencyA);
        ActAs(UserB, AgencyB);
        var iB = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);

        var robbery = Charge.FromDpsList(JurisdictionId, AgencyA, "13990001", "ROBBERY", "F2", "29.02", OffenseLevel.SecondDegreeFelony, 1, new DateOnly(2019, 9, 1));
        robbery.ApplyNibrsMapping(NibrsMappingKind.Reportable, ["120"], "120");
        var person = await CreateNameAsync("ARRESTED", "PERSON", new DateTime(1990, 1, 1));
        Guid a1, a2, young;
        await using (var db = CreateDb())
        {
            db.Charges.Add(robbery);
            await db.SaveChangesAsync();
        }
        a1 = await ArrestAsync(person);
        a2 = await ArrestAsync(person);
        young = await ArrestAsync(person);
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, i1, a1, UserA));
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, i5, a2, UserA));
            await db.SaveChangesAsync();
        }
        var k1 = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(i1));
        var k2 = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(i2));
        var k3 = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(i3));

        await using (var db = CreateDb())
        {
            await db.IncidentFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.OffenseFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ClearanceFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ArrestFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ArrestChargeFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.CaseFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ReportFactAreas.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ReportFactsQueue.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ReportFactsStates.IgnoreQueryFilters().ExecuteDeleteAsync();

            var numbers = await db.Incidents.IgnoreQueryFilters().ToDictionaryAsync(i => i.Id, i => i.RecordNumber);
            var arrestNumbers = await db.Arrests.ToDictionaryAsync(a => a.Id, a => a.RecordNumber);
            long N(Guid id) => numbers[id];
            var mar15 = new DateOnly(2026, 3, 15);
            var mar31 = new DateOnly(2026, 3, 31);
            var apr1 = new DateOnly(2026, 4, 1);
            db.IncidentFacts.AddRange(
                Incident(i1, N(i1), mar15, central, "78701", patrol.Id),
                Incident(i2, N(i2), mar31, east, "78702", patrol.Id) with { ExceptionalClearance = "A", ExceptionalClearanceDate = new DateOnly(2026, 4, 15) },
                Incident(i3, N(i3), apr1, null, null, null),
                Incident(i5, N(i5), new DateOnly(2026, 3, 10), central, "78701", null),
                Incident(iB, N(iB), mar15, central, "78701", null) with { AgencyId = AgencyB });
            db.OffenseFacts.AddRange(
                Offense(i1, N(i1), "120", mar15, central, "78701", patrol.Id) with { Weapons = "12" },
                Offense(i1, N(i1), "13B", mar15, central, "78701", patrol.Id) with { Weapons = "40" },
                Offense(i2, N(i2), "220", mar31, east, "78702", patrol.Id) with { Attempted = true },
                Offense(i3, N(i3), "13A", apr1, null, null, null) with { Weapons = "20 40" },
                Offense(i3, N(i3), "11A", apr1, null, null, null) with { Unfounded = true },
                Offense(i5, N(i5), "13B", new DateOnly(2026, 3, 10), central, "78701", null),
                Offense(iB, N(iB), "120", mar15, central, "78701", null) with { AgencyId = AgencyB });
            db.ClearanceFacts.Add(new ClearanceFact
            {
                IncidentId = i1, SourceId = a1, SourceType = ReportFactRecordTypes.Arrest, JurisdictionId = JurisdictionId, AgencyId = AgencyA,
                ClearedDate = new DateOnly(2026, 3, 5), ClearedYear = 2026, ClearedMonth = 3, ClearedDay = new DateOnly(2026, 3, 5).DayNumber,
            });
            db.ArrestFacts.AddRange(
                Arrest<ArrestFact>(a1, arrestNumbers[a1], new DateOnly(2026, 3, 5), robbery.Id, person, "F2", "120"),
                Arrest<ArrestFact>(a2, arrestNumbers[a2], new DateOnly(2026, 3, 20), null, person, null, null),
                Arrest<ArrestFact>(young, arrestNumbers[young], new DateOnly(2026, 5, 10), robbery.Id, null, "F2", "120") with { AgeBand = ReportAgeBands.From10To17 });
            db.ArrestChargeFacts.AddRange(
                Arrest<ArrestChargeFact>(a1, arrestNumbers[a1], new DateOnly(2026, 3, 5), robbery.Id, person, "F2", "120") with { ChargeId = robbery.Id, DpsOffenseCode = "13990001" },
                Arrest<ArrestChargeFact>(a2, arrestNumbers[a2], new DateOnly(2026, 3, 20), robbery.Id, person, "F2", "120") with { ChargeId = robbery.Id, DpsOffenseCode = "13990001" },
                Arrest<ArrestChargeFact>(a2, arrestNumbers[a2], new DateOnly(2026, 3, 20), robbery.Id, person, "F2", "120") with { ChargeId = Guid.NewGuid(), DpsOffenseCode = null, NibrsCode = "23H" });
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(young, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Juvenile, DateTime.UtcNow));
            db.CaseFacts.AddRange(
                Case(k1, i1, N(i1), CaseStatus.Active, today.AddDays(-20)) with
                {
                    AssignedUnitId = patrol.Id, AssignedDate = today.AddDays(-10), AssignedDay = today.AddDays(-10).DayNumber, FirstActivityDate = today.AddDays(-8),
                },
                Case(k2, i2, N(i2), CaseStatus.Unassigned, today.AddDays(-40)),
                Case(k3, i3, N(i3), CaseStatus.Closed, today.AddDays(-100)) with { ClosedDate = today.AddDays(-1), ClosedDay = today.AddDays(-1).DayNumber });

            var state = new ReportFactsState(JurisdictionId, AgencyA, DateTime.UtcNow, ReportFactBuilder.Version);
            if (complete)
                state.CompleteFirstFill(DateTime.UtcNow);
            db.ReportFactsStates.Add(state);
            await db.SaveChangesAsync();
            var number1 = await db.Incidents.Where(i => i.Id == i1).Select(i => i.IncidentNum).SingleAsync();
            return new Fixture(i1, i2, i3, i5, number1, division.Id, patrol.Id, patrolOfficer);
        }
    }

    private async Task<Guid> ArrestAsync(Guid person)
    {
        var recordNumber = await Send(new Modules.Records.Application.Arrests.Commands.CreateArrest.CreateArrestCommand(
            person, new DateTime(2026, 3, 5, 10, 0, 0), [], "AR-" + Guid.NewGuid().ToString("N")[..8]));
        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.RecordNumber == recordNumber);
        arrest.Open(new Modules.Records.Domain.Common.Implementations.UserModificationContext(Acting.UserId),
            new Modules.Records.Domain.Common.Policies.DefaultLifecyclePolicy<Arrest>(new Modules.Records.Domain.Common.Policies.DefaultClosePolicy<Arrest>()));
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private IncidentFact Incident(Guid id, long number, DateOnly occurred, Guid? location, string? zip, Guid? unit) => new()
    {
        IncidentId = id, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, OwningUnitId = unit,
        Status = nameof(RecordStatus.Open), ReviewStatus = ReviewStatuses.NotRequired,
        OccurredDate = occurred, OccurredYear = occurred.Year, OccurredMonth = occurred.Month, OccurredDay = occurred.DayNumber, OccurredHour = 12,
        EnteredDate = occurred, EnteredYear = occurred.Year, EnteredMonth = occurred.Month, EnteredDay = occurred.DayNumber,
        ApprovedDate = occurred, ApprovedYear = occurred.Year, ApprovedMonth = occurred.Month, ApprovedDay = occurred.DayNumber,
        LocationId = location, AreaZip = zip, AreaCity = location is null ? null : "AUSTIN", HasGroupAOffense = true,
    };

    private OffenseFact Offense(Guid incident, long number, string code, DateOnly occurred, Guid? location, string? zip, Guid? unit) => new()
    {
        IncidentId = incident, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open), OwningUnitId = unit,
        OccurredDate = occurred, OccurredYear = occurred.Year, OccurredMonth = occurred.Month, OccurredDay = occurred.DayNumber, OccurredHour = 12,
        EnteredDate = occurred, EnteredYear = occurred.Year, EnteredMonth = occurred.Month, EnteredDay = occurred.DayNumber,
        ApprovedDate = occurred, ApprovedYear = occurred.Year, ApprovedMonth = occurred.Month, ApprovedDay = occurred.DayNumber,
        LocationId = location, AreaZip = zip, AreaCity = location is null ? null : "AUSTIN",
        OffenseCode = code, FbiCategory = NibrsOffenseGroups.CategoryOf(code), CrimeAgainst = NibrsOffenseGroups.CrimeAgainstOf(code) ?? string.Empty,
    };

    private T Arrest<T>(Guid id, long number, DateOnly date, Guid? charge, Guid? person, string? level, string? nibrs) where T : ArrestFactColumns, new() => new()
    {
        ArrestId = id, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
        ArrestDate = date, ArrestYear = date.Year, ArrestMonth = date.Month, ArrestDay = date.DayNumber, ArrestHour = 10,
        MostSeriousChargeId = charge, MostSeriousLevel = level, MostSeriousNibrsCode = nibrs, NibrsArrestOffenseCode = nibrs,
        PersonNameId = person, AgeBand = ReportAgeBands.From35To44,
    };

    private CaseFact Case(Guid id, Guid incident, long number, CaseStatus status, DateOnly opened) => new()
    {
        CaseId = id, IncidentId = incident, JurisdictionId = JurisdictionId, AgencyId = AgencyA, IncidentRecordNumber = number,
        Status = status.ToString(), OpenedDate = opened, OpenedYear = opened.Year, OpenedMonth = opened.Month, OpenedDay = opened.DayNumber,
        StatusChangedDate = opened,
    };

    private static ReportRow Row(ReportResult result, string key) => result.Rows.Single(r => r.Key == key);

    private static IEnumerable<decimal?> Values(ReportResult result, string row) => Row(result, row).Cells.Select(c => c.Value);

    private static IReadOnlySet<string> Without(IReadOnlySet<string> held, string permission) =>
        held.Where(p => p != permission).ToHashSet(StringComparer.Ordinal);
}
