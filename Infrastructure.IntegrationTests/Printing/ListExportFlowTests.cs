using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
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
        Assert.Contains("1 rows for persons under", text);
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
        Assert.Contains("Name list exported (CSV, 2 rows, 1 juvenile rows withheld", audit.Message);
        Assert.Contains(adult.ToString(), string.Join(",", export.Records.Select(r => r.Id)));
    }

    [Fact]
    public async Task A_licence_search_is_logged_as_a_licence_search_never_its_number()
    {
        await CreateNameAsync("Licenceheld", "Eve", new DateTime(1985, 1, 1), dl: "TX99887766");
        var export = await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(DriversLicenseNumber: "TX99887766"))));

        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Contains("driver licence search", output.FilterDescription);
        Assert.DoesNotContain("99887766", output.FilterDescription);
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Exported");
        Assert.DoesNotContain("99887766", audit.Message);
        Assert.DoesNotContain("99887766", audit.Payload);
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
        Assert.Contains("100", refused.Message);

        await using var read = CreateDb();
        var output = await read.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(RecordOutputs.Refused, output.Outcome);
        Assert.Equal(101, output.RowCount);
        Assert.Single(await read.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.ActionType == "ExportRefused").ToListAsync());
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
}
