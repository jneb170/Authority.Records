using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Common.Queries.GetRecentActivity;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.RenewIncidentLock;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.ReleaseLocationLock;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Dashboard;

/// <summary>
/// Issue #135: the dashboard feed has a "who" column. Each row names the user who created the
/// record (or last modified it) by display name, never by id or by sign-in email.
/// </summary>
public sealed class RecentActivityActorTests : MasterIndexHarness
{
    [Fact]
    public async Task Feed_NamesTheActingUser()
    {
        UserNames[UserA] = "Pat Officer";
        ActAs(UserA, AgencyA);
        await CreateNameAsync("Smith", "John");

        var feed = await Send(new GetRecentActivityQuery(UserA, JurisdictionId, IncludeAllUsers: true));

        var row = Assert.Single(feed);
        Assert.Equal(UserA, row.ActedByUserId);
        Assert.Equal("Pat Officer", row.ActedBy);
    }

    [Fact]
    public async Task Feed_ShowsNoName_ForAnAccountWithoutOne()
    {
        // The user lookup falls back to the email address when an account has no name.
        UserNames[UserB] = "records.clerk@agency.example";
        ActAs(UserB, AgencyA);
        await CreateNameAsync("Jones", "Mary");
        ActAs(UserA, AgencyA);

        var row = Assert.Single(await Send(new GetRecentActivityQuery(UserA, JurisdictionId, IncludeAllUsers: true)));

        Assert.Equal(UserB, row.ActedByUserId);
        Assert.Null(row.ActedBy);
    }

    [Fact]
    public async Task Feed_ShowsNoName_ForAnUnknownUser()
    {
        ActAs(UserA, AgencyA);
        await CreateNameAsync("Brown", "Ann");

        var row = Assert.Single(await Send(new GetRecentActivityQuery(UserA, JurisdictionId, IncludeAllUsers: true)));

        Assert.Equal(UserA, row.ActedByUserId);
        Assert.Null(row.ActedBy);
    }

    /// <summary>
    /// Taking, renewing, releasing or taking over a lock is not an edit. It used to move the read model's
    /// time without changing its ModifiedBy, so the feed said "Modified by" the previous editor at the
    /// time someone else pressed Modify; the record's own ModifiedBy moved to the lock holder, so a
    /// read-model rebuild named them instead. The time and the person now both describe the last edit.
    /// </summary>
    [Fact]
    public async Task LockActivity_LeavesTheLastEditAsTheActivity()
    {
        ActAs(UserA, AgencyA);
        var incidentId = await CreateIncidentAsync(number: "26-000777");
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new UpdateIncidentDetailsCommand(incidentId,
            new IncidentDetails { IncidentNum = "26-000777", LocalNum = string.Empty, Description = "Edited by user A" }));
        var afterEdit = await AuditStateAsync(incidentId);
        Assert.Equal(UserA, afterEdit.RecordModifiedBy);
        Assert.Equal(UserA, afterEdit.ReadModelModifiedBy);

        await Task.Delay(20); // so a moved timestamp would differ
        await Send(new RenewIncidentLockCommand(incidentId));
        ActAs(UserB, AgencyA);
        await Send(new TakeOverIncidentLockCommand(incidentId, "User A went off shift"));
        await Send(new ReleaseIncidentLockCommand(incidentId));
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new ReleaseIncidentLockCommand(incidentId));

        Assert.Equal(afterEdit, await AuditStateAsync(incidentId));
        var row = Assert.Single(await Send(new GetRecentActivityQuery(UserA, JurisdictionId, IncludeAllUsers: true)));
        Assert.Equal(afterEdit.ReadModelUpdatedAtUtc, row.LastActivityAt);
        Assert.Equal(UserA, row.ActedByUserId);
    }

    [Fact]
    public async Task AnEditAfterTakingALock_IsStillStamped()
    {
        ActAs(UserA, AgencyA);
        var incidentId = await CreateIncidentAsync(number: "26-000778");
        ActAs(UserB, AgencyA);
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new UpdateIncidentDetailsCommand(incidentId,
            new IncidentDetails { IncidentNum = "26-000778", LocalNum = string.Empty, Description = "Edited by user B" }));

        var state = await AuditStateAsync(incidentId);
        Assert.Equal(UserB, state.RecordModifiedBy);
        Assert.Equal(UserB, state.ReadModelModifiedBy);
    }

    /// <summary>
    /// Locations (and narratives) also record the locking user's agency on the lock. That column is part of the
    /// lock too, so pressing Modify, taking over or releasing leaves the location's ModifiedBy and ModifiedAt alone.
    /// </summary>
    [Fact]
    public async Task LocationLockActivity_IsNotAnEdit()
    {
        ActAs(UserA, AgencyA);
        var locationId = await CreateLocationAsync();
        var before = await LocationAuditAsync(locationId);

        await Task.Delay(20); // so a moved timestamp would differ
        await Send(new AcquireLocationLockCommand(locationId));
        ActAs(UserB, AgencyA);
        await Send(new TakeOverLocationLockCommand(locationId, "User A went off shift"));
        await Send(new ReleaseLocationLockCommand(locationId));

        Assert.Equal(before, await LocationAuditAsync(locationId));
    }

    private async Task<(Guid? ModifiedBy, DateTime? ModifiedAt)> LocationAuditAsync(Guid locationId)
    {
        await using var db = CreateDb();
        var location = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == locationId);
        return (location.ModifiedBy, location.ModifiedAt);
    }

    private sealed record AuditState(Guid? RecordModifiedBy, DateTime? RecordModifiedAt, Guid? ReadModelModifiedBy, DateTime ReadModelUpdatedAtUtc);

    private async Task<AuditState> AuditStateAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);
        var readModel = await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incidentId);
        return new AuditState(incident.ModifiedBy, incident.ModifiedAt, readModel.ModifiedBy, readModel.UpdatedAtUtc);
    }
}
