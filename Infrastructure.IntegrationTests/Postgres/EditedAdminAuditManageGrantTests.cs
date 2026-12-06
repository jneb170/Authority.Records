using System.Text.Json;
using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The start-up step that gives <c>audit.manage</c> to each Admin role an agency edited (roadmap 1.4, the PR 5c follow-up;
/// the owner's ruling of 6 December), on SQLite and on a real PostgreSQL, with the production row MAC interceptor and key
/// ring: an edited Admin role that lacks it gains it, its other grants kept as stored and its list sorted; a role that holds
/// it, was stripped of it, is not Admin, follows the default, is deleted or whose list cannot take it is left alone; each
/// role changed gets a change row by the system, MAC'd and sealed without a break; and the step runs once, so a role
/// stripped of it afterwards keeps it off.
/// </summary>
public sealed class EditedAdminAuditManageGrantTests
{
    private const string RoleChanged = "AgencyRolePermissionsChanged";
    private static readonly Guid OtherJurisdiction = Guid.NewGuid();
    private static readonly string[] AdminDefaults = RoleGrants.StoredDefaults(RoleNames.Admin).ToArray();
    private static readonly string[] AllButAuditManage = AdminDefaults.Where(p => p != Permissions.AuditManage).ToArray();

    [Fact]
    public void The_step_gives_what_only_the_admin_default_holds_at_agency_scope()
    {
        Assert.Equal("audit.manage", EditedAdminAuditManageGrant.Permission);
        Assert.Contains(EditedAdminAuditManageGrant.Permission, RolePermissions.For(RoleNames.Admin));
        Assert.Equal([RoleNames.Admin], RolePermissions.RolesWith(EditedAdminAuditManageGrant.Permission));
        Assert.DoesNotContain(EditedAdminAuditManageGrant.Permission, RolePermissions.RestrictedAccess);
        Assert.Equal([PermissionScope.Agency], PermissionScopes.AllowedFor(EditedAdminAuditManageGrant.Permission));
    }

    [Fact]
    public async Task On_SQLite_edited_admin_roles_gain_audit_manage_once_and_each_is_audited()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await GrantsOnceAndAuditsEachAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_admin_roles_gain_audit_manage_once_and_each_is_audited()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await GrantsOnceAndAuditsEachAsync(h);
    }

    [Fact]
    public async Task A_new_database_only_marks_the_step_done()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await h.StartAllAsync(recordsDatabaseEmpty: true);

        await RunStepAsync(h);

        await using var db = h.RawRecords();
        Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == EditedAdminAuditManageGrant.StepKey));
        Assert.False(await db.AuditLogReadModels.IgnoreQueryFilters().AnyAsync(a => a.Category == AuditCategories.Change));
    }

    [Fact]
    public async Task On_SQLite_a_failure_part_way_keeps_nothing_and_the_next_start_completes_the_step()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await FailurePartWayKeepsNothingAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_a_failure_part_way_keeps_nothing_and_the_next_start_completes_the_step()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await FailurePartWayKeepsNothingAsync(h);
    }

    private static async Task FailurePartWayKeepsNothingAsync(AuditIntegrityHarness h)
    {
        await h.StartAllAsync();
        var first = await EditAsync(h, AuditIntegrityHarness.Jurisdiction, Guid.NewGuid(), RoleNames.Admin,
            AllButAuditManage.Where(p => p != Permissions.RecordsExport), defaults: AllButAuditManage);
        var second = await EditAsync(h, OtherJurisdiction, Guid.NewGuid(), RoleNames.Admin,
            ["admin.roles", "admin.users", "incident.read"], defaults: AllButAuditManage);
        var before = await StoredAsync(h);
        var rowsBefore = (await RoleChangeRowsAsync(h)).Count;
        int outboxBefore;
        await using (var db = h.RawRecords())
            outboxBefore = await db.OutboxMessages.CountAsync();

        // One jurisdiction's roles are saved, inside the step's transaction; the next jurisdiction's never are.
        await using (var scope = h.Services.CreateAsyncScope())
        {
            var tenant = new FailsOnSecondJurisdiction(scope.ServiceProvider.GetRequiredService<ITenantProvider>());
            await Assert.ThrowsAsync<InvalidOperationException>(() => EditedAdminAuditManageGrant.GrantAsync(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(), tenant, NullLogger.Instance, CancellationToken.None));
            Assert.Equal(2, tenant.Calls);
        }

        // Nothing of it is kept: no grant, no change row, no outbox row, and the step is not marked done.
        Assert.Equal(before, await StoredAsync(h));
        Assert.Equal(rowsBefore, (await RoleChangeRowsAsync(h)).Count);
        await using (var db = h.RawRecords())
        {
            Assert.Equal(outboxBefore, await db.OutboxMessages.CountAsync());
            Assert.False(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == EditedAdminAuditManageGrant.StepKey));
        }

        // The next start does the whole step.
        await RunStepAsync(h);
        var after = await StoredAsync(h);
        Assert.Equal(WithAuditManage(before[first]), after[first]);
        Assert.Equal("admin.roles admin.users audit.manage incident.read", after[second]);
        Assert.Equal(rowsBefore + 2, (await RoleChangeRowsAsync(h)).Count);
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
    }

    [Theory]
    [InlineData("""{"RoleName":"Admin","Added":[],"Removed":["audit.manage"],"FollowsDefault":false}""", true)]
    [InlineData("""{"Added":[],"Removed":["admin.org","audit.manage@unit"]}""", true)]
    [InlineData("""{"added":[],"removed":["audit.manage"]}""", true)]
    [InlineData("""{"Added":["audit.manage"],"Removed":[]}""", false)]
    [InlineData("""{"Added":[],"Removed":["audit.managex","xaudit.manage","audit.read"]}""", false)]
    [InlineData("""{"Added":[],"Removed":"audit.manage"}""", false)]
    [InlineData("Role Admin changed: removed audit.manage", true)]
    [InlineData("not a payload", false)]
    public void A_change_row_names_the_permission_as_removed_only_in_its_removed_list(string payload, bool removed)
        => Assert.Equal(removed, EditedAdminAuditManageGrant.NamesAsRemoved(payload));

    private static async Task GrantsOnceAndAuditsEachAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();

        // Edited on the Roles page before PR 5c, when the default had no audit.manage; records.export was taken off then.
        // Edited again since by its administrator, who lacks audit.manage and so could not give it: admin.org taken off.
        // Neither change row names audit.manage among Removed.
        var editedAgency = Guid.NewGuid();
        var edited = await EditAsync(h, jurisdiction, editedAgency, RoleNames.Admin,
            AllButAuditManage.Where(p => p != Permissions.RecordsExport), defaults: AllButAuditManage);
        await EditAsync(h, jurisdiction, editedAgency, RoleNames.Admin,
            AllButAuditManage.Where(p => p != Permissions.RecordsExport && p != Permissions.AdminOrg));
        // In another jurisdiction, a short list with a narrower scope and a name this release does not know: kept as stored.
        var shortAgency = Guid.NewGuid();
        var shortList = await EditAsync(h, OtherJurisdiction, shortAgency, RoleNames.Admin,
            ["admin.roles", "admin.users", "incident.read@unit", "retired.permission"], defaults: AllButAuditManage);
        // Edited when the default held neither records.export nor audit.manage, to hold records.export: with audit.manage
        // it is today's default, and follows it from then on.
        var allButItAgency = Guid.NewGuid();
        var allButIt = await EditAsync(h, jurisdiction, allButItAgency, RoleNames.Admin, AllButAuditManage,
            defaults: AllButAuditManage.Where(p => p != Permissions.RecordsExport).ToArray());

        // Edited after PR 5c, keeping audit.manage.
        var holding = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Admin,
            AdminDefaults.Where(p => p != Permissions.RecordsExport));
        // Stripped of it on the Roles page after PR 5c: its change row names it among Removed.
        var strippedAgency = Guid.NewGuid();
        var stripped = await EditAsync(h, jurisdiction, strippedAgency, RoleNames.Admin, AdminDefaults.Where(p => p != Permissions.RecordsExport));
        await EditAsync(h, jurisdiction, strippedAgency, RoleNames.Admin,
            AllButAuditManage.Where(p => p != Permissions.RecordsExport));
        // A grant of it at another scope, stored by hand, is a grant of it: never a second one.
        var scoped = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Admin, [.. AllButAuditManage, "audit.manage@unit"], defaults: AllButAuditManage);
        // Not Admin, reset to the default, deleted, or a list too long to take it.
        var command = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Command, ["audit.read", "incident.read"]);
        var resetAgency = Guid.NewGuid();
        var reset = await EditAsync(h, jurisdiction, resetAgency, RoleNames.Admin,
            AllButAuditManage.Where(p => p != Permissions.RecordsExport), defaults: AllButAuditManage);
        await EditAsync(h, jurisdiction, resetAgency, RoleNames.Admin, AdminDefaults);
        var deleted = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Admin,
            AllButAuditManage.Where(p => p != Permissions.RecordsExport), defaults: AllButAuditManage, delete: true);
        var full = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Admin,
            Enumerable.Range(0, 665).Select(n => $"x{n:D4}"), defaults: AllButAuditManage);

        var before = await StoredAsync(h);
        Assert.True(before[full]!.Length + 1 + "audit.manage".Length > AgencyRole.PermissionsMaxLength);
        Assert.Null(before[reset]);
        Assert.DoesNotContain("audit.manage", before[deleted]!.Split(' '));
        var rowsBefore = await RoleChangeRowsAsync(h);

        var log = await RunStepAsync(h);

        // Each role left without it for a reason of its own is named in a warning, for the runbook.
        Assert.Single(log.Warnings, w => w.Contains(stripped.ToString()) && w.Contains("took it off"));
        Assert.Single(log.Warnings, w => w.Contains(scoped.ToString()) && w.Contains("at a scope"));
        Assert.Single(log.Warnings, w => w.Contains(full.ToString()) && w.Contains("cannot take it"));
        foreach (var quiet in new[] { holding, command, reset, deleted })
            Assert.DoesNotContain(log.Warnings, w => w.Contains(quiet.ToString()));

        var after = await StoredAsync(h);
        Assert.Equal(WithAuditManage(before[edited]), after[edited]);
        Assert.Equal("admin.roles admin.users audit.manage incident.read@unit retired.permission", after[shortList]);
        Assert.Null(after[allButIt]);
        foreach (var untouched in new[] { holding, stripped, scoped, command, reset, deleted, full })
            Assert.Equal(before[untouched], after[untouched]);
        Assert.DoesNotContain("audit.manage", after[stripped]!.Split(' '));

        // One change row for each role changed, as a change on the Roles page is shaped, by the system, in the role's
        // agency and jurisdiction, MAC'd at write.
        var added = (await RoleChangeRowsAsync(h)).Where(a => rowsBefore.All(b => b.Id != a.Id)).ToList();
        Assert.Equal(new[] { edited, shortList, allButIt }.Order(), added.Select(a => a.AggregateId).Order());
        foreach (var (role, agency, inJurisdiction) in new[]
                 {
                     (edited, editedAgency, jurisdiction), (shortList, shortAgency, OtherJurisdiction), (allButIt, allButItAgency, jurisdiction),
                 })
        {
            var row = added.Single(a => a.AggregateId == role);
            Assert.Equal(inJurisdiction, row.JurisdictionId);
            Assert.Equal(agency, row.AgencyId);
            Assert.Null(row.UserId);
            Assert.Equal(AuditCategories.Change, row.Category);
            Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
            Assert.Equal(AuditSources.System, row.Source);
            Assert.Equal("Role", row.RecordType);
            Assert.Equal("PermissionsChanged", row.ActionType);
            Assert.NotNull(row.RowMac);
            Assert.StartsWith("Role Admin changed: added audit.manage.", row.Message);
            using var payload = JsonDocument.Parse(row.Payload);
            Assert.Equal(["audit.manage"], payload.RootElement.GetProperty("Added").EnumerateArray().Select(e => e.GetString()));
            Assert.Empty(payload.RootElement.GetProperty("Removed").EnumerateArray());
        }
        Assert.EndsWith("It now follows the default.", added.Single(a => a.AggregateId == allButIt).Message);

        // Sealed without a break: the rows were written by the application, not inserted behind it.
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);

        // The application reads the role as holding it, at agency scope.
        await using (var db = h.RawRecords())
        {
            var role = await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == edited);
            Assert.Equal(PermissionScope.Agency, RoleGrants.Held(role)[Permissions.AuditManage]);
            Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == EditedAdminAuditManageGrant.StepKey));
        }

        // Once: run again, it changes nothing.
        await RunStepAsync(h);
        Assert.Equal(added.Count + rowsBefore.Count, (await RoleChangeRowsAsync(h)).Count);
        Assert.Equal(after, await StoredAsync(h));

        // The agency takes it off again afterwards: no later start gives it back, and were the step's mark lost, the
        // change row would still keep it off.
        await EditAsync(h, jurisdiction, editedAgency, RoleNames.Admin, before[edited]!.Split(' '));
        await RunStepAsync(h);
        Assert.Equal(before[edited], (await StoredAsync(h))[edited]);
        await using (var db = h.RawRecords())
            await db.Set<CompletedDataStep>().Where(s => s.Key == EditedAdminAuditManageGrant.StepKey).ExecuteDeleteAsync();
        await RunStepAsync(h);
        Assert.Equal(before[edited], (await StoredAsync(h))[edited]);
        await using (var db = h.RawRecords())
            Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == EditedAdminAuditManageGrant.StepKey));
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
    }

    /// <summary>Runs the step as start-up does; it logs a failure rather than throw, so a test fails on one.</summary>
    private static async Task<StepLogger> RunStepAsync(AuditIntegrityHarness h)
    {
        var logger = new StepLogger();
        await EditedAdminAuditManageGrant.RunAsync(h.Services, logger);
        Assert.Empty(logger.Failures);
        return logger;
    }

    /// <summary>The scope's tenant provider, which fails the second time a jurisdiction is set: a fault between two saves.</summary>
    private sealed class FailsOnSecondJurisdiction(ITenantProvider inner) : ITenantProvider
    {
        public int Calls { get; private set; }

        public Guid GetJurisdictionId() => inner.GetJurisdictionId();
        public Guid GetAgencyId() => inner.GetAgencyId();
        public Guid GetUserId() => inner.GetUserId();

        public void SetJurisdictionId(Guid jurisdictionId)
        {
            if (++Calls == 2)
                throw new InvalidOperationException("The database went away.");
            inner.SetJurisdictionId(jurisdictionId);
        }
    }

    /// <summary>The step's log: failures, which fail the test, and warnings, which name each role it left alone.</summary>
    private sealed class StepLogger : ILogger
    {
        public List<string> Failures { get; } = [];
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                Failures.Add($"{formatter(state, exception)} {exception}");
            else if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }

    /// <summary>
    /// A change to a role as the Roles page makes one, against <paramref name="defaults"/> (today's by default): through a
    /// records context, its change row MAC'd.
    /// </summary>
    private static async Task<Guid> EditAsync(
        AuditIntegrityHarness h, Guid jurisdiction, Guid agency, string roleName, IEnumerable<string> permissions,
        string[]? defaults = null, bool delete = false)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.AgencyRoles.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.AgencyId == agency && r.RoleName == roleName);
        if (row is null)
        {
            row = AgencyRole.Create(jurisdiction, agency, roleName);
            db.AgencyRoles.Add(row);
        }
        // The default in force when the change was made: an edit from before PR 5c was made against one without audit.manage.
        row.SetPermissions(permissions.ToArray(), defaults ?? RoleGrants.StoredDefaults(roleName).ToArray());
        if (delete)
            row.SoftDelete(Guid.Empty);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private static async Task<Dictionary<Guid, string?>> StoredAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Permissions);
    }

    private static async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> RoleChangeRowsAsync(AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.EventType == RoleChanged).ToListAsync();
    }

    private static string WithAuditManage(string? stored)
        => string.Join(' ', stored!.Split(' ').Append("audit.manage").Order(StringComparer.Ordinal));
}
