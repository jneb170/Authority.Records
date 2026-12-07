using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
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

    private static readonly Guid Detective = Guid.NewGuid();
    private static readonly Guid TaskWorker = Guid.NewGuid();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<ICaseAssigneeDirectory>(new Detectives());

    /// <summary>The detective and the task worker may hold cases in agency A; nobody else does.</summary>
    private sealed class Detectives : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(userId == Detective || userId == TaskWorker);
    }

    private void As(Guid user, string role)
    {
        ActAs(user, AgencyA);
        // A supervisor here also supervises cases, which the default role set (1.3 PR 6) gave the investigations supervisor.
        ActWith(role == RoleNames.Supervisor
            ? RolePermissions.For(role).Union(RolePermissions.For(RoleNames.InvestigationsSupervisor)).ToHashSet(StringComparer.Ordinal)
            : RolePermissions.For(role));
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
    public async Task Lifting_the_last_restriction_releases_a_listed_holders_lock_when_the_record_is_also_Juvenile()
    {
        UserRoles[Listed] = RoleNames.Officer;
        UserAgencies[Listed] = AgencyA;
        UserAgencies[Supervisor] = AgencyA;
        var incidentId = await IncidentAsync();
        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [Supervisor, Listed], []));

        // The author adds a juvenile suspect: the report is Juvenile as well.
        As(UserA, RoleNames.Officer);
        var juvenile = await CreateNameAsync("MINOR", "JO" + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.Date.AddYears(-15));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await TakeLockAsync(incidentId, Listed, RoleNames.Officer);
        Assert.Equal((Listed, Listed), await HolderAsync(incidentId));

        // Lifting Sensitive ends the list, and with it the officer's sight of a juvenile record: their lock goes.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Review closed."));
        Assert.Equal((null, null), await HolderAsync(incidentId));
        Assert.Single(await RowsAsync(incidentId, "RecordLockReleased"));
    }

    [Fact]
    public async Task Opening_a_narrative_for_editing_and_changing_nothing_is_no_part_in_the_report()
    {
        var other = Guid.NewGuid();
        var incidentId = await IncidentAsync();
        As(UserA, RoleNames.Officer);
        var number = await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Initial", "Text."));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.Narratives.IgnoreQueryFilters().Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();

        // Another officer presses Edit on the narrative and cancels.
        As(other, RoleNames.Officer);
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(new ReleaseNarrativeLockCommand(narrativeId));

        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        await using (var check = CreateDb())
            Assert.False(await check.RecordAccessGrants.AnyAsync(g => g.RecordId == incidentId && g.UserId == other));
        As(other, RoleNames.Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        // The author, who wrote it, still sees it.
        As(UserA, RoleNames.Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
    }

    [Theory]
    [InlineData(RestrictableRecordTypes.Arrest)]
    [InlineData(RestrictableRecordTypes.Citation)]
    public async Task Marking_an_arrest_or_a_citation_releases_the_lock_of_a_holder_who_may_no_longer_see_it(string recordType)
    {
        UserRoles[Officer] = RoleNames.Officer;
        As(UserA, RoleNames.Officer);
        Guid recordId;
        if (recordType == RestrictableRecordTypes.Arrest)
        {
            var name = await CreateNameAsync("HELD", "ARR" + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.Date.AddYears(-30));
            var number = await Send(new CreateArrestCommand(name, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [], "AR-" + Random.Shared.Next(100000, 999999)));
            await using var db = CreateDb();
            recordId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
        }
        else
        {
            var number = await Send(new CreateCitationCommand("Held citation", DateTime.UtcNow.Date.AddDays(-1), [], "CT-" + Random.Shared.Next(100000, 999999)));
            await using var db = CreateDb();
            recordId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
        }
        As(Officer, RoleNames.Officer);
        if (recordType == RestrictableRecordTypes.Arrest)
            await Send(new AcquireArrestLockCommand(recordId));
        else
            await Send(new AcquireCitationLockCommand(recordId));
        Assert.Equal(Officer, await HolderOfAsync(recordType, recordId));

        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(recordType, recordId, RestrictionCategories.Sensitive, "Officer-involved shooting."));

        Assert.Null(await HolderOfAsync(recordType, recordId));
        var row = Assert.Single(await RowsAsync(recordId, "RecordLockReleased"));
        Assert.Equal(Supervisor, row.UserId);
        Assert.Contains(Officer.ToString(), row.Payload);
    }

    private async Task<Guid?> HolderOfAsync(string recordType, Guid recordId)
    {
        await using var db = CreateDb();
        return recordType == RestrictableRecordTypes.Arrest
            ? await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == recordId).Select(a => a.LockedByUserId).SingleAsync()
            : await db.Citations.IgnoreQueryFilters().Where(c => c.Id == recordId).Select(c => c.LockedByUserId).SingleAsync();
    }

    [Fact]
    public async Task A_contributor_and_an_investigator_each_get_a_grant_row_of_their_own_when_the_record_is_restricted()
    {
        var contributor = Guid.NewGuid();
        UserRoles[contributor] = RoleNames.Officer;
        UserAgencies[contributor] = AgencyA;
        UserRoles[Detective] = RoleNames.Officer;
        UserAgencies[Detective] = AgencyA;
        var incidentId = await IncidentAsync();

        // Another officer took part before it was restricted: a narrative of theirs is on the report.
        As(contributor, RoleNames.Officer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Supplement", "Seen at the scene."));
        // And a case is open with a detective assigned.
        As(Supervisor, RoleNames.Supervisor);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await Send(new AssignCaseCommand(caseId, Detective, null, "Follow up."));

        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        var granted = await RowsAsync(incidentId, "RecordAccessGranted");
        Assert.Single(granted.Where(r => r.Payload!.Contains("\"Contributor\"") && r.Payload.Contains(contributor.ToString())));
        Assert.Single(granted.Where(r => r.Payload!.Contains("\"Investigator\"") && r.Payload.Contains(Detective.ToString())));
    }

    [Fact]
    public async Task A_case_tasks_assignee_gets_a_grant_row_of_their_own_and_cancelling_the_task_ends_it()
    {
        UserRoles[TaskWorker] = RoleNames.Officer;
        UserAgencies[TaskWorker] = AgencyA;
        var incidentId = await IncidentAsync();

        As(Supervisor, RoleNames.Supervisor);
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var taskId = await Send(new AssignCaseTaskCommand(caseId, "WitnessInterview", "Interview the neighbour.", TaskWorker,
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7)));

        await RestrictAsync(incidentId, RestrictionCategories.Sensitive);

        var granted = Assert.Single((await RowsAsync(incidentId, "RecordAccessGranted")).Where(r => r.Payload!.Contains("\"TaskAssignee\"")));
        Assert.Contains(TaskWorker.ToString(), granted.Payload);

        As(Supervisor, RoleNames.Supervisor);
        await Send(new CancelCaseTaskCommand(taskId, "No longer needed."));
        var ended = Assert.Single((await RowsAsync(incidentId, "RecordAccessGrantEnded")).Where(r => r.Payload!.Contains("\"TaskAssignee\"")));
        Assert.Contains(TaskWorker.ToString(), ended.Payload);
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

        // An audit reader who may not see the record reads who, when and what, never whose sight it was.
        As(Guid.NewGuid(), RoleNames.Admin);
        var viewed = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => r.AggregateId == incidentId && r.ActionType.StartsWith("RecordAccessGrant", StringComparison.Ordinal))
            .ToList();
        // The author's parts (author, and contributor for the save that created it), the supervisor's place on the list, its end.
        Assert.Contains(viewed, r => r.ActionType == "RecordAccessGrantEnded");
        Assert.True(viewed.Count >= 3, $"{viewed.Count} grant rows");
        Assert.All(viewed, r =>
        {
            Assert.True(r.RecordRestricted);
            Assert.Equal(string.Empty, r.Payload);
        });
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
