using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Roadmap 1.3, D22: a prosecutor filing's packet is an export of its case's incident, so exporting it opens a restricted
/// incident (a row naming it), and asking for it when the incident is hidden is a refused attempt (a row naming the filing).
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task A_filing_packet_of_a_restricted_incident_is_an_open_for_its_investigator_and_a_refused_attempt_for_another()
    {
        var s = await FilingSetupAsync();
        var filingId = await StartFilingAsync(s);
        await using (var db = CreateDb())
        {
            // Sensitive, as 4c's ledger will store it.
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(
                s.Incident.Id, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        // The case's investigator holds a grant on its incident and exports the packet.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        Assert.NotNull(await Send(new ExportFilingPacketCommand(filingId, null)));

        // Another investigator, who took no part and does not qualify, is told the filing is not found.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketCommand(filingId, null)));

        await DrainRefusalChecksAsync();
        await using var check = CreateDb();
        var rows = await check.AuditLogReadModels.AsNoTracking().IgnoreQueryFilters()
            .Where(a => a.EventType == IRestrictedRecordAccessLog.Opened || a.EventType == IRestrictedRecordAccessLog.Refused)
            .ToListAsync();
        var opened = Assert.Single(rows, r => r.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.Equal(DetectiveA, opened.UserId);
        Assert.Equal(nameof(AuditKind.Export), opened.Category);
        Assert.Contains(nameof(RecordAccessReason.Investigator), opened.Payload);
        var refused = Assert.Single(rows, r => r.EventType == IRestrictedRecordAccessLog.Refused);
        Assert.Equal(DetectiveB, refused.UserId);
        Assert.Equal(AuditSubjects.CaseFiling, refused.RecordType);
        Assert.Equal(filingId, refused.AggregateId);
    }
}
