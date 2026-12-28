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
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using DomainCaseQueue = Modules.Records.Application.Cases.Queries.GetCases.CaseQueue;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, D33: the list exports (1.7) go through <c>WhereVisibleTo</c>, so a restricted record is absent from the
/// incident, arrest, citation and case exports of a user who may not see it, as from the lists, and is not counted among
/// the rows an export withholds either (a count would say it exists). One test per restriction: Juvenile, computed, and
/// Sensitive and Internal, which a person applies (PR 4c) and which are stored the same way.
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
        var arrestNumber = await Send(new CreateArrestCommand(nameId, arrestedAt, [], NextIncidentNumber("AR-"), incidentId));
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

    /// <summary>Marks the records Sensitive or Internal as a person does (PR 4c): through the ledger, as their author.</summary>
    private async Task MarkAsync(Records records, RecordRestrictions restriction)
    {
        var (user, agency, permissions) = Acting;
        ActAs(UserA, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer).Append(Permissions.RecordRestrict).ToHashSet(StringComparer.Ordinal));
        foreach (var (id, type) in new[]
                 {
                     (records.IncidentId, RestrictableRecordTypes.Incident),
                     (records.ArrestId, RestrictableRecordTypes.Arrest),
                     (records.CitationId, RestrictableRecordTypes.Citation),
                 })
            await Send(new RestrictRecordCommand(type, id, restriction.ToString(), "Under review."));
        ActAs(user, agency);
        ActWith(permissions);

        await using var db = CreateDb();
        foreach (var id in new[] { records.IncidentId, records.ArrestId, records.CitationId })
            Assert.Equal(restriction, (await db.RestrictedRecords.SingleAsync(r => r.RecordId == id)).Flags);
    }

    private async Task<(CsvExport Incidents, CsvExport Arrests, CsvExport Citations, CsvExport Cases)> ExportAllAsync() => (
        await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery())),
        await Send(new ExportArrestListCommand(new GetArrestsPageQuery())),
        await Send(new ExportCitationListCommand(new GetCitationsPageQuery())),
        await Send(new ExportCaseListCommand(new GetCasesQuery(DomainCaseQueue.Open))));

    private static bool Holds(CsvExport export, Guid id) => export.Records.Any(r => r.Id == id);

    private async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> OpenedRowsAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.EventType == Modules.Records.Application.Common.Audit.IRestrictedRecordAccessLog.Opened)
            .ToListAsync();
    }

    /// <summary>
    /// Sensitive: a supervisor holds <c>restricted.sensitive</c>. Internal: a supervisor does not hold
    /// <c>restricted.internal</c> (Command does), so only those who took part export it. Sealed (1.20) is never applied before 1.20.
    /// </summary>
    [Theory]
    [InlineData(RecordRestrictions.Sensitive, true)]
    [InlineData(RecordRestrictions.Internal, false)]
    public async Task A_record_restricted_by_a_person_is_absent_from_every_export_of_a_user_who_may_not_see_it(
        RecordRestrictions restriction, bool supervisorQualifies)
    {
        var records = await RecordsAsync(suspectAge: 34);
        await MarkAsync(records, restriction);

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

        // Nothing restricted was exported, so nothing was opened (D22).
        Assert.Empty(await OpenedRowsAsync());

        // A supervisor: every one of them if they qualify for the category, as on the lists; none if not. Each export that
        // holds one writes its open row (D22), naming it.
        ActAs(Holder, AgencyA);
        ActWith(Exporting(RoleNames.Supervisor));
        var all = await ExportAllAsync();
        Assert.Equal(supervisorQualifies, Holds(all.Incidents, records.IncidentId));
        Assert.Equal(supervisorQualifies, Holds(all.Arrests, records.ArrestId));
        Assert.Equal(supervisorQualifies, Holds(all.Citations, records.CitationId));
        Assert.Equal(supervisorQualifies, Holds(all.Cases, records.CaseId));
        var opened = await OpenedRowsAsync();
        Assert.Equal(supervisorQualifies ? 4 : 0, opened.Count);
        if (supervisorQualifies)
        {
            Assert.Contains(opened, r => r.RequestName == nameof(ExportIncidentListCommand) && r.AggregateId == records.IncidentId);
            Assert.Contains(opened, r => r.RequestName == nameof(ExportArrestListCommand) && r.AggregateId == records.ArrestId);
            Assert.Contains(opened, r => r.RequestName == nameof(ExportCitationListCommand) && r.AggregateId == records.CitationId);
            Assert.Contains(opened, r => r.RequestName == nameof(ExportCaseListCommand) && r.AggregateId == records.CaseId);
        }

        // The officer who wrote them took part in each of them, and exports them.
        ActAs(UserA, AgencyA);
        ActWith(Exporting(RoleNames.Officer));
        var own = await ExportAllAsync();
        Assert.True(Holds(own.Incidents, records.IncidentId));
        Assert.True(Holds(own.Arrests, records.ArrestId));
        Assert.True(Holds(own.Citations, records.CitationId));
    }

    /// <summary>
    /// 3.3 D15: an export is for use inside the agency, so a record under an order of nondisclosure stays in it, and the file says that
    /// what it holds is not for the public. A reader the agency keeps such records from gets a file that neither holds nor mentions it.
    /// </summary>
    [Fact]
    public async Task An_export_that_holds_a_record_under_an_order_of_nondisclosure_says_it_is_not_for_the_public()
    {
        const string marking = "Under a court order restricting disclosure";
        static bool Says(CsvExport export) => System.Text.Encoding.UTF8.GetString(export.Content).Contains(marking, StringComparison.Ordinal);
        var records = await RecordsAsync(suspectAge: 34);
        ActAs(Outsider, AgencyA);
        ActWith(Exporting(RoleNames.Officer));
        var before = await ExportAllAsync();
        Assert.DoesNotContain(true, new[] { Says(before.Incidents), Says(before.Arrests), Says(before.Citations), Says(before.Cases) });

        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, records.IncidentId);
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, records.ArrestId);
        var after = await ExportAllAsync();

        Assert.True(Holds(after.Incidents, records.IncidentId) && Says(after.Incidents));
        Assert.Contains($"({CourtOrderKinds.FindAny(CourtOrderKinds.TexasNondisclosure)!.Authority})", System.Text.Encoding.UTF8.GetString(after.Incidents.Content), StringComparison.Ordinal);
        Assert.True(Holds(after.Arrests, records.ArrestId) && Says(after.Arrests));
        // A case is under its report's order; the citation is under none.
        Assert.True(Holds(after.Cases, records.CaseId) && Says(after.Cases));
        Assert.True(Holds(after.Citations, records.CitationId) && !Says(after.Citations));

        ActAs(UserA, AgencyA);
        ActWith(null);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        foreach (var user in new[] { Outsider, UserA }) // UserA wrote them
        {
            ActAs(user, AgencyA);
            ActWith(Exporting(RoleNames.Officer));
            var kept = await ExportAllAsync();
            Assert.Equal(0, kept.Incidents.RowCount + kept.Arrests.RowCount + kept.Cases.RowCount);
            Assert.Equal(0, kept.Incidents.WithheldCount + kept.Arrests.WithheldCount + kept.Cases.WithheldCount);
            Assert.DoesNotContain(true, new[] { Says(kept.Incidents), Says(kept.Arrests), Says(kept.Citations), Says(kept.Cases) });
        }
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
