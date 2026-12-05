using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c, second part: a change to who may see a record releases the lock of a holder who may no longer see
/// it, and every access grant written or ended has an audit row of its own.
/// </summary>
public sealed class RestrictionLockAndGrantAuditTests : MasterIndexHarness
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly Guid Listed = Guid.NewGuid();

    private void As(Guid user, string role)
    {
        ActAs(user, AgencyA);
        ActWith(RolePermissions.For(role));
    }

    /// <summary>UserA's open incident; UserA is its author.</summary>
    private async Task<Guid> IncidentAsync()
    {
        As(UserA, RoleNames.Officer);
        return await CreateIncidentAsync();
    }

    private async Task RestrictAsync(Guid incidentId, string category)
    {
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, category, "Officer-involved shooting."));
    }

    private async Task TakeLockAsync(Guid incidentId, Guid user, string role)
    {
        As(user, role);
        await Send(new AcquireIncidentLockCommand(incidentId));
    }

    private async Task<(Guid? Aggregate, Guid? ReadModel)> HolderAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var aggregate = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.LockedByUserId).SingleAsync();
        var readModel = await db.IncidentReadModels.Where(i => i.Id == incidentId).Select(i => i.IsLocked ? i.LockedByUserId : null).SingleAsync();
        return (aggregate, readModel);
    }

    private async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> RowsAsync(Guid recordId, string eventType)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == recordId && a.EventType == eventType)
            .ToListAsync();
    }

    [Fact]
    public async Task Marking_a_record_releases_the_lock_of_a_holder_who_may_no_longer_see_it()
    {
        UserRoles[Officer] = RoleNames.Officer;
        var incidentId = await IncidentAsync();
        // Opening the report for editing is not taking part in it: the officer holds its lock and no grant.
        await TakeLockAsync(incidentId, Officer, RoleNames.Officer);
        Assert.Equal((Officer, Officer), await HolderAsync(incidentId));

        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        Assert.Equal((null, null), await HolderAsync(incidentId));
        var row = Assert.Single(await RowsAsync(incidentId, "RecordLockReleased"));
        Assert.Equal(Supervisor, row.UserId);
        Assert.Contains(Officer.ToString(), row.Payload);
        await using var db = CreateDb();
        // The lock trail records it as any release, by the user whose change caused it.
        var release = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.AggregateId == incidentId && a.ActionType == "LockReleased");
        Assert.Equal(Supervisor, release.UserId);
    }

    [Fact]
    public async Task A_holder_who_still_sees_the_record_keeps_its_lock()
    {
        UserRoles[UserA] = RoleNames.Officer;
        var incidentId = await IncidentAsync();
        await TakeLockAsync(incidentId, UserA, RoleNames.Officer); // the author

        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        Assert.Equal((UserA, UserA), await HolderAsync(incidentId));
        Assert.Empty(await RowsAsync(incidentId, "RecordLockReleased"));
    }

    [Fact]
    public async Task A_holder_not_known_as_a_user_of_the_agency_loses_the_lock()
    {
        // Not in UserRoles: an inactive user, or one who left the agency, is answered as seeing nothing.
        var stranger = Guid.NewGuid();
        var incidentId = await IncidentAsync();
        await TakeLockAsync(incidentId, stranger, RoleNames.Supervisor);

        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        Assert.Equal((null, null), await HolderAsync(incidentId));
    }

    [Fact]
    public async Task Taking_a_holder_off_the_access_list_releases_their_lock_and_lifting_the_restriction_does_not_need_to()
    {
        UserRoles[Listed] = RoleNames.Officer;
        UserAgencies[Listed] = AgencyA;
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Listed], []));
        await TakeLockAsync(incidentId, Listed, RoleNames.Officer);
        Assert.Equal((Listed, Listed), await HolderAsync(incidentId));

        // Lifting the restriction ends the list, but the record is then open to every officer: the lock stays.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Review closed."));
        Assert.Equal((Listed, Listed), await HolderAsync(incidentId));

        // Marked again (the supervisor goes on the list, the officer does not), and the officer is not listed: released.
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        Assert.Equal((null, null), await HolderAsync(incidentId));

        // Listed again, they take it again; taking them off the list releases it.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Listed], []));
        await TakeLockAsync(incidentId, Listed, RoleNames.Officer);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [], []));
        Assert.Equal((null, null), await HolderAsync(incidentId));
        Assert.Equal(2, (await RowsAsync(incidentId, "RecordLockReleased")).Count);
    }

    [Fact]
    public async Task Each_grant_written_or_ended_has_an_audit_row_naming_the_user_and_the_part()
    {
        var incidentId = await IncidentAsync();
        var author = Assert.Single((await RowsAsync(incidentId, "RecordAccessGranted")).Where(r => r.Payload!.Contains("\"Author\"")));
        Assert.Contains(UserA.ToString(), author.Payload);
        Assert.Equal(UserA, author.UserId);
        Assert.Equal("Change", author.Category);

        // Marking it puts the supervisor on its list: a grant of its own, by them.
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        var listed = Assert.Single((await RowsAsync(incidentId, "RecordAccessGranted")).Where(r => r.Payload!.Contains("\"AccessList\"")));
        Assert.Contains(Supervisor.ToString(), listed.Payload);
        Assert.Equal(Supervisor, listed.UserId);

        // Emptying the list ends it.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [], []));
        var ended = Assert.Single(await RowsAsync(incidentId, "RecordAccessGrantEnded"));
        Assert.Contains(Supervisor.ToString(), ended.Payload);
        Assert.Contains("\"AccessList\"", ended.Payload);
        Assert.Equal(Supervisor, ended.UserId);
    }

    [Fact]
    public async Task A_rebuild_that_restores_grants_writes_one_row_per_agency_counting_them()
    {
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        await using (var db = CreateDb())
        {
            db.Set<RecordAccessGrant>().RemoveRange(await db.Set<RecordAccessGrant>().Where(g => g.RecordId == incidentId).ToListAsync());
            await db.SaveChangesAsync();
        }

        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await new RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);

        await using var after = CreateDb();
        Assert.True(await after.RecordAccessGrants.AnyAsync(g => g.RecordId == incidentId && g.Reason == RecordAccessReason.Author));
        var restored = await after.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.EventType == "RecordAccessGrantsRestored" && a.AgencyId == AgencyA)
            .ToListAsync();
        Assert.NotEmpty(restored);
        Assert.Contains(restored, r => r.Payload!.Contains("\"Author\"") && r.Payload.Contains("\"AccessList\""));
        // Not a row per grant: the rebuild restores, it gives nobody anything new.
        Assert.DoesNotContain(await RowsAsync(incidentId, "RecordAccessGranted"), r => r.UserId == null);
    }
}
