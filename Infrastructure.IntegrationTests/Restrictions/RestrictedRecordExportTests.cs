using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using DomainCaseQueue = Modules.Records.Application.Cases.Queries.GetCases.CaseQueue;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, D33: the list exports (1.7) go through <c>WhereVisibleTo</c>, so a restricted record is absent from the
/// incident, arrest, citation and case exports of a user who may not see it, as from the lists, and is not counted among
/// the rows an export withholds either (a count would say it exists). One test per restriction: Juvenile, computed, and
/// Sensitive, which a person applies in PR 4c and is stored the same way (written directly here).
/// </summary>
public sealed class RestrictedRecordExportTests : MasterIndexHarness
{
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid Holder = Guid.NewGuid();

    private static IReadOnlySet<string> Exporting(string role) =>
        new HashSet<string>(RolePermissions.For(role)) { Permissions.RecordsExport };

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    private sealed record Records(Guid IncidentId, Guid ArrestId, Guid CitationId, Guid CaseId);

    /// <summary>
    /// UserA's incident with a suspect of <paramref name="suspectAge"/>, the suspect's arrest, a citation and the incident's
    /// case. Under 17 makes the incident and arrest Juvenile; the citation has no defendant and is never computed Juvenile.
    /// </summary>
    private async Task<Records> RecordsAsync(int suspectAge)
    {
        ActAs(UserA, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer));
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("RIVERA", "JO" + Guid.NewGuid().ToString("N")[..6], YearsAgo(suspectAge));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, suspect));
        var today = DateTime.UtcNow.Date;
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-1);
        var arrestNumber = await Send(new CreateArrestCommand(nameId, arrestedAt, [], "AR-" + Random.Shared.Next(100000, 999999), incidentId));
        var citationNumber = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incidentId));

        await using var db = CreateDb();
        return new Records(
            incidentId,
            await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync(),
            await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == citationNumber).Select(c => c.Id).SingleAsync(),
            caseId);
    }

    /// <summary>Marks the records Sensitive as PR 4c's ledger will: one stored row of flags per record.</summary>
    private async Task MarkSensitiveAsync(Records records)
    {
        await using var db = CreateDb();
        foreach (var (id, type) in new[]
                 {
                     (records.IncidentId, RestrictableRecordTypes.Incident),
                     (records.ArrestId, RestrictableRecordTypes.Arrest),
                     (records.CitationId, RestrictableRecordTypes.Citation),
                 })
        {
            Assert.False(await db.RestrictedRecords.AnyAsync(r => r.RecordId == id));
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(id, JurisdictionId, AgencyA, type, RecordRestrictions.Sensitive, DateTime.UtcNow));
        }
        await db.SaveChangesAsync();
    }

    private async Task<(CsvExport Incidents, CsvExport Arrests, CsvExport Citations, CsvExport Cases)> ExportAllAsync() => (
        await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery())),
        await Send(new ExportArrestListCommand(new GetArrestsPageQuery())),
        await Send(new ExportCitationListCommand(new GetCitationsPageQuery())),
        await Send(new ExportCaseListCommand(new GetCasesQuery(DomainCaseQueue.Open))));

    private static bool Holds(CsvExport export, Guid id) => export.Records.Any(r => r.Id == id);

    [Fact]
    public async Task A_sensitive_record_is_absent_from_every_export_of_a_user_who_may_not_see_it()
    {
        var records = await RecordsAsync(suspectAge: 34);
        await MarkSensitiveAsync(records);

        // An officer, and a records clerk, who holds restricted.juvenile but not restricted.sensitive: absent, not withheld.
        foreach (var role in new[] { RoleNames.Officer, RoleNames.Records })
        {
            ActAs(Outsider, AgencyA);
            ActWith(Exporting(role));
            var (incidents, arrests, citations, cases) = await ExportAllAsync();
            Assert.False(Holds(incidents, records.IncidentId), role);
            Assert.False(Holds(arrests, records.ArrestId), role);
            Assert.False(Holds(citations, records.CitationId), role);
            Assert.False(Holds(cases, records.CaseId), role);
            Assert.Equal(0, incidents.RowCount + arrests.RowCount + citations.RowCount + cases.RowCount);
            Assert.Equal(0, incidents.WithheldCount + arrests.WithheldCount + citations.WithheldCount + cases.WithheldCount);
        }

        // A supervisor, who holds restricted.sensitive: every one of them, as on the lists.
        ActAs(Holder, AgencyA);
        ActWith(Exporting(RoleNames.Supervisor));
        var all = await ExportAllAsync();
        Assert.True(Holds(all.Incidents, records.IncidentId));
        Assert.True(Holds(all.Arrests, records.ArrestId));
        Assert.True(Holds(all.Citations, records.CitationId));
        Assert.True(Holds(all.Cases, records.CaseId));

        // The officer who wrote them took part in each of them, and exports them.
        ActAs(UserA, AgencyA);
        ActWith(Exporting(RoleNames.Officer));
        var own = await ExportAllAsync();
        Assert.True(Holds(own.Incidents, records.IncidentId));
        Assert.True(Holds(own.Arrests, records.ArrestId));
        Assert.True(Holds(own.Citations, records.CitationId));
    }

    [Fact]
    public async Task A_juvenile_record_is_absent_from_the_exports_of_a_user_who_may_not_see_it_and_not_counted_as_withheld()
    {
        var records = await RecordsAsync(suspectAge: 14);
        await using (var db = CreateDb())
        {
            Assert.True(await db.RestrictedRecords.AnyAsync(r => r.RecordId == records.IncidentId && r.Restrictions == (int)RecordRestrictions.Juvenile));
            Assert.True(await db.RestrictedRecords.AnyAsync(r => r.RecordId == records.ArrestId && r.Restrictions == (int)RecordRestrictions.Juvenile));
        }

        ActAs(Outsider, AgencyA);
        ActWith(Exporting(RoleNames.Officer));
        var (incidents, arrests, _, cases) = await ExportAllAsync();
        Assert.False(Holds(incidents, records.IncidentId));
        Assert.False(Holds(cases, records.CaseId));
        Assert.False(Holds(arrests, records.ArrestId));
        // 1.7 withholds a juvenile arrestee's row from every exporter and says how many; a row the exporter cannot see
        // is not among them.
        Assert.Equal(0, arrests.WithheldCount);
        Assert.Equal(0, incidents.RowCount + arrests.RowCount + cases.RowCount);

        // A records clerk (restricted.juvenile) exports the incident and its case; the arrest row is still withheld by
        // 1.7's own rule, and counted, because the clerk sees it.
        ActAs(Holder, AgencyA);
        ActWith(Exporting(RoleNames.Records));
        var held = await ExportAllAsync();
        Assert.True(Holds(held.Incidents, records.IncidentId));
        Assert.True(Holds(held.Cases, records.CaseId));
        Assert.False(Holds(held.Arrests, records.ArrestId));
        Assert.Equal(1, held.Arrests.WithheldCount);
    }
}
