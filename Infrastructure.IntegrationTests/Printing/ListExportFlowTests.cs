using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// The CSV exports (1.7) through the real pipeline on SQLite: an export holds exactly the rows the list query
/// returns for the same filter and sort, never an identifier, withholds juveniles, is refused (and the refusal
/// logged) above the agency's row cap, and is recorded in the output log and the audit trail.
/// </summary>
public sealed class ListExportFlowTests : MasterIndexHarness
{
    private static string Text(CsvExport export)
    {
        var bytes = export.Content;
        Assert.True(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "UTF-8 byte-order mark");
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    }

    private static string[] Lines(CsvExport export) => Text(export).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public async Task A_name_export_holds_the_lists_rows_without_identifiers_or_juveniles()
    {
        var adult = await CreateNameAsync("Exportadult", "Ann", new DateTime(1980, 4, 2), ssn: "123-45-6789", dl: "TX12345678");
        await CreateNameAsync("Exportadult", "Ben", new DateTime(1990, 6, 3));
        var child = await CreateNameAsync("Exportchild", "Cal", DateTime.Today.AddYears(-9));
        await CreateNameAsync("Unrelated", "Dee", new DateTime(1970, 1, 1));

        var query = new GetNamesPageQuery(new NameSearchCriteria(NameContains: "export"), NameListSortFields.FirstName, SortDescending: false);
        var listed = await Send(query);
        var export = await Send(new ExportNameListCommand(query));

        Assert.Equal(3, listed.TotalCount);
        Assert.Equal(2, export.RowCount);
        Assert.Equal(1, export.WithheldCount);
        Assert.Equal(
            listed.Items.Where(n => n.Id != child).Select(n => n.Id),
            export.Records.Select(r => r.Id));
        Assert.All(export.Records, r => Assert.Equal("Name", r.RecordType));

        var text = Text(export);
        var lines = Lines(export);
        Assert.Equal("Record,Type,Last or business name,First name,Date of birth,Age", lines[0]);
        Assert.Contains(",Exportadult,Ann,1980-04-02,", lines[1]);
        Assert.DoesNotContain("6789", text);
        Assert.DoesNotContain("TX12345678", text);
        Assert.DoesNotContain("Exportchild", text);
        Assert.Contains("1 row for persons under", text);
        Assert.Contains($"Output {export.OutputNumber}.", lines[^1]);
        Assert.Contains(ConfigurationKeys.PrintInternalCopyLine, lines[^1]);
        Assert.Contains(ConfigurationKeys.DefaultPrintMarking, lines[^1]);
        Assert.EndsWith(".csv", export.FileName);
        Assert.StartsWith("names-", export.FileName);

        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(RecordOutputs.NameList, output.OutputType);
        Assert.Equal(2, output.RowCount);
        Assert.Equal(1, output.WithheldCount);
        Assert.Contains("name contains \"export\"", output.FilterDescription);
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Exported");
        Assert.Equal(AgencyA, audit.AgencyId);
        // Prepared when its save wrote this row; the export's access row then confirmed it as handed over (1.4).
        Assert.Contains("Name list export prepared (CSV, 2 rows, 1 juvenile row withheld", audit.Message);
        Assert.Equal(RecordOutputs.Completed, output.Outcome);
        Assert.Contains(adult.ToString(), string.Join(",", export.Records.Select(r => r.Id)));
    }

    [Fact]
    public async Task A_licence_search_is_logged_as_a_licence_search_never_its_number()
    {
        await CreateNameAsync("Licenceheld", "Eve", new DateTime(1985, 1, 1), dl: "TX99887766");
        var export = await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(DriversLicenseNumber: "TX99887766"))));

        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Contains("driver license search", output.FilterDescription);
        Assert.DoesNotContain("99887766", output.FilterDescription);
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Exported");
        Assert.DoesNotContain("99887766", audit.Message);
        Assert.DoesNotContain("99887766", audit.Payload);
        Assert.Equal(1, export.RowCount);
    }

    [Fact]
    public async Task A_date_typed_in_the_name_is_logged_as_a_date_of_birth_search_never_the_date()
    {
        await CreateNameAsync("Datetyped", "Eve", new DateTime(1985, 1, 7));
        var export = await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(NameContains: "Datetyped 1/7/1985"))));

        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Contains("name contains \"Datetyped [date of birth]\"", output.FilterDescription);
        Assert.Contains("date of birth search", output.FilterDescription);
        Assert.DoesNotContain("1/7/1985", output.FilterDescription);
        Assert.Equal(1, export.RowCount);
    }

    [Fact]
    public async Task An_export_over_the_agencys_cap_is_refused_and_the_refusal_logged()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.ExportMaxRows, "100"));
            await db.SaveChangesAsync();
        }
        for (var i = 0; i < 101; i++)
            await CreateLocationAsync($"Cap St {i}");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportLocationListCommand(new GetLocationsPageQuery())));
        Assert.Contains("101 rows", refused.Message);
        Assert.DoesNotContain("at least", refused.Message);
        Assert.Contains("100", refused.Message);

        await using var read = CreateDb();
        var output = await read.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(RecordOutputs.Refused, output.Outcome);
        Assert.Equal(101, output.RowCount);
        Assert.Single(await read.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.ActionType == "ExportRefused").ToListAsync());

        // 1.4: the refusal's own change row is not a change that went through, so the access row does not say one was saved.
        var access = await read.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.Category == AuditCategories.Of(AuditKind.Export));
        Assert.Equal(AuditOutcomes.Rejected, access.Outcome);
        Assert.DoesNotContain(Modules.Records.Application.Common.Audit.AuditMessages.ChangesCommitted, access.Message);
        Assert.DoesNotContain("ChangesCommitted", access.Payload);
        Assert.Equal(RecordOutputs.Refused, output.Outcome);
    }

    [Fact]
    public async Task A_location_export_reads_every_page()
    {
        for (var i = 0; i < 205; i++)
            await CreateLocationAsync($"Paged Ave {i}");

        var export = await Send(new ExportLocationListCommand(new GetLocationsPageQuery(PageNumber: 3, PageSize: 5)));

        Assert.Equal(205, export.RowCount);
        Assert.Equal(205, export.Records.Select(r => r.Id).Distinct().Count());
        Assert.Equal(205 + 2, Lines(export).Length); // header, rows, the output note
    }

    [Fact]
    public async Task An_incident_export_is_the_agencys_own_list()
    {
        await CreateIncidentAsync(number: "26-EXP001");
        await CreateIncidentAsync(number: "=HYPERLINK(\"x\")");
        ActAs(UserB, AgencyB);
        await CreateIncidentAsync(number: "26-OTHER9");
        ActAs(UserA, AgencyA);

        var query = new GetIncidentsPageQuery(SortField: IncidentListSortFields.IncidentNum, SortDescending: false);
        var listed = await Send(query);
        var export = await Send(new ExportIncidentListCommand(query));

        Assert.Equal(listed.Page.Items.Select(i => i.Id), export.Records.Select(r => r.Id));
        var text = Text(export);
        Assert.Contains("26-EXP001", text);
        Assert.DoesNotContain("26-OTHER9", text);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", text); // neutralised and quoted
    }

    [Fact]
    public async Task An_incident_export_leaves_out_the_arrests_column_for_a_reader_who_cannot_read_arrests()
    {
        // Roadmap 1.3 (QA): the count is withheld from such a reader, so the file leaves the column out rather than
        // print 0, which would say the incident has no arrests.
        await CreateIncidentAsync(number: "26-EXPNOARR");
        var query = new GetIncidentsPageQuery();

        Assert.Contains("Arrests", Lines(await Send(new ExportIncidentListCommand(query)))[0].Split(','));

        ActWith(Modules.Records.Application.Abstractions.RolePermissions.For(Modules.Records.Application.Abstractions.RoleNames.Supervisor)
            .Where(p => p != Modules.Records.Application.Abstractions.Permissions.ArrestRead).ToHashSet());
        var lines = Lines(await Send(new ExportIncidentListCommand(query)));
        ActWith(null);

        Assert.Equal(["Record", "Incident number", "Description", "Status", "Occurred from", "Occurred to", "Reported on", "Created"], lines[0].Split(','));
        var row = lines.Single(l => l.Contains("26-EXPNOARR")).Split(',');
        Assert.Equal(8, row.Length);
    }

    [Fact]
    public async Task An_arrest_export_withholds_a_juvenile_suspect_by_the_age_at_arrest()
    {
        var adultName = await CreateNameAsync("Arrestadult", "Fay", new DateTime(1990, 1, 1));
        var youngName = await CreateNameAsync("Arrestyoung", "Gus", new DateTime(2010, 6, 1));
        await using (var db = CreateDb())
        {
            var adult = new Arrest(JurisdictionId, AgencyA, adultName, new DateTime(2025, 3, 1, 10, 0, 0), "AR-1", null);
            // Fifteen at the arrest, an adult now: an arrest is withheld by the age at the arrest.
            var young = new Arrest(JurisdictionId, AgencyA, youngName, new DateTime(2025, 7, 1, 10, 0, 0), "AR-2", null);
            db.Arrests.AddRange(adult, young);
            await db.SaveChangesAsync();
        }

        var listed = await Send(new GetArrestsPageQuery());
        var export = await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));

        Assert.Equal(2, listed.TotalCount);
        // These arrests have no snapshot of the person, so the linked name's date of birth decides.
        Assert.All(listed.Items, a => Assert.Null(a.AtTimeOfName?.DateOfBirth));
        Assert.Equal(1, export.RowCount);
        Assert.Equal(1, export.WithheldCount);
        Assert.Contains("AR-1", Text(export));
        Assert.DoesNotContain("AR-2", Text(export));
    }

    [Fact]
    public async Task An_export_needs_the_lists_own_read_permission_as_well()
    {
        await CreateLocationAsync("Perm St");
        ActWith(new HashSet<string> { Modules.Records.Application.Abstractions.Permissions.RecordsExport });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ExportLocationListCommand(new GetLocationsPageQuery())));

        ActWith(new HashSet<string> { Modules.Records.Application.Abstractions.Permissions.LocationRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ExportLocationListCommand(new GetLocationsPageQuery())));

        ActWith(new HashSet<string>
        {
            Modules.Records.Application.Abstractions.Permissions.RecordsExport,
            Modules.Records.Application.Abstractions.Permissions.LocationRead,
        });
        Assert.Equal(1, (await Send(new ExportLocationListCommand(new GetLocationsPageQuery()))).RowCount);
        ActWith(null);
    }

    [Fact]
    public async Task An_arrest_is_withheld_when_the_suspect_was_a_juvenile_at_the_conduct_though_an_adult_at_arrest()
    {
        // Seventeen (an adult in Texas) at the arrest, sixteen when the incident occurred: a child for this conduct.
        var dob = DateTime.Today.AddYears(-17).AddDays(-20);
        var nameId = await CreateNameAsync("Conductdate", "Hal", dob);
        var incidentId = await CreateIncidentAsync(number: "26-CONDUCT1");
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            var context = new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA);
            incident.AcquireLock(context, TimeSpan.FromMinutes(5));
            incident.UpdateDetails(incident.Details, DateTime.SpecifyKind(DateTime.Today.AddDays(-40), DateTimeKind.Utc), context);
            db.Arrests.Add(new Arrest(JurisdictionId, AgencyA, nameId, DateTime.Today.AddDays(-1).AddHours(9), "AR-CONDUCT", incidentId));
            await db.SaveChangesAsync();
        }

        var export = await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));

        Assert.Equal(0, export.RowCount);
        Assert.Equal(1, export.WithheldCount);
    }

    [Fact]
    public async Task A_juvenile_is_withheld_though_the_exporter_cannot_read_names_or_incidents()
    {
        // A protective check does not get weaker because the caller sees less: the linked name's date of birth and the
        // incident's occurred date still decide, though this exporter holds neither name.read nor incident.read.
        var youngName = await CreateNameAsync("Hiddenyoung", "Jo", new DateTime(2010, 6, 1));
        var adultName = await CreateNameAsync("Shownadult", "Pat", new DateTime(1980, 2, 3));
        var dob = DateTime.Today.AddYears(-17).AddDays(-20);
        var conductName = await CreateNameAsync("Hiddenconduct", "Kit", dob);
        var incidentId = await CreateIncidentAsync(number: "26-HIDDEN1");
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            var context = new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA);
            incident.AcquireLock(context, TimeSpan.FromMinutes(5));
            incident.UpdateDetails(incident.Details, DateTime.SpecifyKind(DateTime.Today.AddDays(-40), DateTimeKind.Utc), context);
            db.Arrests.AddRange(
                new Arrest(JurisdictionId, AgencyA, youngName, new DateTime(2025, 7, 1, 10, 0, 0), "AR-HIDDEN1", null),
                new Arrest(JurisdictionId, AgencyA, conductName, DateTime.Today.AddDays(-1).AddHours(9), "AR-HIDDEN2", incidentId),
                new Arrest(JurisdictionId, AgencyA, adultName, DateTime.Today.AddDays(-1).AddHours(9), "AR-SHOWN", incidentId));
            await db.SaveChangesAsync();
        }

        ActWith(new HashSet<string>
        {
            Modules.Records.Application.Abstractions.Permissions.RecordsExport,
            Modules.Records.Application.Abstractions.Permissions.ArrestRead,
        });
        var listed = await Send(new GetArrestsPageQuery());
        var export = await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));
        ActWith(null);

        // The rows carry no copy of the person's date of birth, nor (for this reader) the primary incident: only the
        // records the exporter cannot read know them.
        Assert.Equal(3, listed.TotalCount);
        Assert.All(listed.Items, a => Assert.Null(a.AtTimeOfName?.DateOfBirth));
        Assert.All(listed.Items, a => Assert.Null(a.PrimaryIncidentId));
        Assert.Equal(1, export.RowCount);
        Assert.Equal(2, export.WithheldCount);
        var text = Text(export);
        Assert.Contains("AR-SHOWN", text);
        Assert.DoesNotContain("AR-HIDDEN", text);
        // The dates only decided: no date of birth, incident number or occurred date is in the file.
        Assert.DoesNotContain("1980-02-03", text);
        Assert.DoesNotContain("26-HIDDEN1", text);
        Assert.DoesNotContain(DateTime.Today.AddDays(-40).ToString("yyyy-MM-dd"), text);
    }

    [Fact]
    public async Task The_agencys_adult_age_decides_who_is_withheld()
    {
        await CreateNameAsync("Ageboundary", "Ivy", DateTime.Today.AddYears(-17).AddDays(-30));
        var query = new GetNamesPageQuery(new NameSearchCriteria(NameContains: "ageboundary"));

        // Texas by default: 17 is an adult.
        Assert.Equal(1, (await Send(new ExportNameListCommand(query))).RowCount);

        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AdultCriminalAge, "18"));
            await db.SaveChangesAsync();
        }
        var withheld = await Send(new ExportNameListCommand(query));
        Assert.Equal(0, withheld.RowCount);
        Assert.Equal(1, withheld.WithheldCount);
    }

    [Fact]
    public async Task A_citation_export_holds_the_lists_rows()
    {
        await using (var db = CreateDb())
        {
            db.Citations.AddRange(
                new Citation(JurisdictionId, AgencyA, "Speeding 45 in a 30", new DateTime(2026, 3, 4, 14, 5, 0), "CT-0001"),
                new Citation(JurisdictionId, AgencyA, "Expired registration", new DateTime(2026, 3, 5, 9, 0, 0), "CT-0002"));
            await db.SaveChangesAsync();
        }

        var query = new Modules.Records.Application.Citations.Queries.GetCitationsPage.GetCitationsPageQuery();
        var listed = await Send(query);
        var export = await Send(new ExportCitationListCommand(query));

        Assert.Equal(listed.Items.Select(c => c.Id), export.Records.Select(r => r.Id));
        var lines = Lines(export);
        Assert.Equal("Record,Citation number,Description,Issue date,Status", lines[0]);
        Assert.Contains(lines, l => l.Contains(",CT-0001,Speeding 45 in a 30,2026-03-04,Pending"));
    }

    [Fact]
    public async Task A_case_export_holds_the_queues_rows()
    {
        var incidentId = await CreateIncidentAsync(number: "26-CASE001");
        await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(incidentId));

        var query = new Modules.Records.Application.Cases.Queries.GetCases.GetCasesQuery(
            Modules.Records.Application.Cases.Queries.GetCases.CaseQueue.Open);
        var listed = await Send(query);
        var export = await Send(new ExportCaseListCommand(query));

        Assert.Equal(listed.Select(c => c.Id), export.Records.Select(r => r.Id));
        Assert.All(export.Records, r => Assert.Equal("Case", r.RecordType));
        var lines = Lines(export);
        Assert.StartsWith("Incident record,Incident number,Summary,Status,", lines[0]);
        Assert.Contains(lines, l => l.Contains(",26-CASE001,"));
        Assert.DoesNotContain(lines, l => l.Contains("at most"));

        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(RecordOutputs.CaseList, output.OutputType);
        Assert.Contains("queue \"Open\"", output.FilterDescription);
    }

    [Fact]
    public async Task A_case_export_of_the_all_queue_or_an_unknown_queue_is_refused_by_validation()
    {
        foreach (var queue in new[] { Modules.Records.Application.Cases.Queries.GetCases.CaseQueue.All, (Modules.Records.Application.Cases.Queries.GetCases.CaseQueue)99 })
            await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new ExportCaseListCommand(
                new Modules.Records.Application.Cases.Queries.GetCases.GetCasesQuery(queue))));

        await using var db = CreateDb();
        Assert.Empty(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task An_export_is_audited_with_every_record_it_holds()
    {
        for (var i = 0; i < 3; i++)
            await CreateLocationAsync($"Audit Way {i}");

        var export = await Send(new ExportLocationListCommand(new GetLocationsPageQuery()));

        // 1.4: the export's own access row, beside 1.7's "Exported" change row, lists every exported record.
        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects)
            .SingleAsync(a => a.Category == AuditCategories.Of(AuditKind.Export));
        Assert.Equal(nameof(ExportLocationListCommand), row.RequestName);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal(3, row.SubjectCount);
        Assert.Equal(export.Records.Select(r => r.Id).Order(), row.Subjects.Select(s => s.RecordId!.Value).Order());
    }

    [Fact]
    public async Task An_export_refused_by_the_lists_own_query_is_audited_as_that_export()
    {
        await CreateLocationAsync("Denied St");
        ActWith(new HashSet<string> { Modules.Records.Application.Abstractions.Permissions.RecordsExport });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ExportLocationListCommand(new GetLocationsPageQuery())));
        ActWith(null);

        // The page query the export sends refused it; the row is the export's, not the inner query's (1.4, D4).
        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.Category != AuditCategories.Change);
        Assert.Equal(nameof(ExportLocationListCommand), row.RequestName);
        Assert.Equal(AuditCategories.Of(AuditKind.Export), row.Category);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
    }
}
