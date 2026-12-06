using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c: each audit row names, when it is written, the restrictable record it is about
/// (<c>RestrictedRecordId</c>): its subject, the owner its payload names, the record a part of it was on, or the record a
/// number named. The audit viewer withholds the row's text from a reader who may not see that record, so a row about a
/// narrative keeps the report it was written on after the narrative leaves it, where reading the row's parts again would
/// find no report at all.
/// </summary>
public sealed class AuditRecordStampTests : MasterIndexHarness
{
    private static readonly Guid Supervisor = Guid.NewGuid();

    private void As(Guid user, string role)
    {
        ActAs(user, AgencyA);
        ActWith(RolePermissions.For(role));
    }

    private async Task<(Guid IncidentId, Guid NarrativeId)> ReportWithNarrativeAsync(string title)
    {
        As(UserA, RoleNames.Officer);
        var incidentId = await CreateIncidentAsync();
        var number = await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, title, "Text."));
        await using var db = CreateDb();
        var narrativeId = await db.Narratives.IgnoreQueryFilters().Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
        return (incidentId, narrativeId);
    }

    [Fact]
    public async Task Rows_about_a_record_a_part_of_it_or_its_number_name_the_record_and_others_name_none()
    {
        var (incidentId, narrativeId) = await ReportWithNarrativeAsync("Canvass");
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        As(UserA, RoleNames.Officer);
        Assert.NotNull(await Send(new GetIncidentByRecordNumberQuery(incidentNumber)));
        await using (var db = CreateDb())
        {
            db.OrgUnits.Add(OrgUnit.Create(JurisdictionId, AgencyA, "Patrol " + Guid.NewGuid().ToString("N")[..6], null, OrgUnitKind.Unit, null, null));
            await db.SaveChangesAsync();
        }

        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        // The report's own rows, and the narrative's: its creation (whose payload names no report) and its link.
        var aboutReport = rows.Where(r => r.AggregateId == incidentId).ToList();
        Assert.NotEmpty(aboutReport);
        Assert.All(aboutReport, r => Assert.Equal(incidentId, r.RestrictedRecordId));
        var aboutNarrative = rows.Where(r => r.AggregateId == narrativeId && r.RecordType == "Narrative").ToList();
        Assert.Contains(aboutNarrative, r => !r.Payload.Contains(incidentId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.All(aboutNarrative, r => Assert.Equal(incidentId, r.RestrictedRecordId));

        // The view by number: resolved in the row's agency.
        var byNumber = rows.Where(r => r.RecordType == "Incident" && r.RecordNumber == incidentNumber && r.AggregateId == Guid.Empty).ToList();
        Assert.All(byNumber, r => Assert.Equal(incidentId, r.RestrictedRecordId));

        // A unit is about no record.
        Assert.All(rows.Where(r => r.RecordType == "Unit"), r => Assert.Null(r.RestrictedRecordId));
    }

    [Fact]
    public async Task A_row_about_a_narrative_is_withheld_after_the_narrative_leaves_the_restricted_report_it_was_written_on()
    {
        var (incidentId, narrativeId) = await ReportWithNarrativeAsync("Informant Jones");
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Informant."));

        async Task<IReadOnlyList<AuditLogEntryDto>> NarrativeRowsAsAdminAsync()
        {
            // The administrator reads the audit trail and holds no restricted.sensitive.
            As(Guid.NewGuid(), RoleNames.Admin);
            var result = await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)));
            return result.Items.Where(r => r.AggregateId == narrativeId).ToList();
        }

        var before = await NarrativeRowsAsAdminAsync();
        Assert.NotEmpty(before);
        Assert.All(before, r => Assert.True(r.RecordRestricted, r.ActionType));

        // The narrative leaves the report (its link is gone): nothing the row names now leads to the report.
        await using (var db = CreateDb())
            await db.NarrativeLinks.IgnoreQueryFilters().Where(l => l.NarrativeId == narrativeId).ExecuteDeleteAsync();

        var after = await NarrativeRowsAsAdminAsync();
        Assert.Equal(before.Count, after.Count);
        Assert.All(after, r =>
        {
            Assert.True(r.RecordRestricted, r.ActionType);
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.DoesNotContain("Jones", r.Payload);
        });

        // Its words find nothing for the administrator either, and read in full for a reader who may see the report.
        As(Guid.NewGuid(), RoleNames.Admin);
        Assert.DoesNotContain((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SearchText: "Jones", PageSize: 200)))).Items,
            r => r.AggregateId == narrativeId);
        As(Guid.NewGuid(), RoleNames.Command);
        Assert.Contains((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SearchText: "Jones", PageSize: 200)))).Items,
            r => r.AggregateId == narrativeId && !r.RecordRestricted);
    }
}
