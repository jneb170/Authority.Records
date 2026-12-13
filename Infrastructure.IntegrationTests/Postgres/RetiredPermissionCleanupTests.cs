using System.Text.Json;
using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The start-up step of classic A3b (the owner's ruling of 13 December, about 15:34) that drops the retired
/// <c>demo.test-data</c> from every role an agency edited that stores it, on SQLite and on a real PostgreSQL, with the production
/// row MAC interceptor and key ring: such a role loses it, at any scope, its other grants kept as stored; a role without it,
/// one that follows its default and a deleted one are left alone; each role changed gets a change row by the system, MAC'd
/// and sealed without a break; and the step runs once.
/// </summary>
public sealed class RetiredPermissionCleanupTests
{
    private const string Retired = "demo.test-data";
    private const string RoleChanged = "AgencyRolePermissionsChanged";
    private static readonly Guid OtherJurisdiction = Guid.NewGuid();

    [Fact]
    public void The_retired_permission_is_in_no_catalogue_default_or_legacy_set()
    {
        Assert.Contains(Retired, Permissions.Retired);
        Assert.DoesNotContain(Retired, Permissions.All);
        Assert.DoesNotContain(PermissionCatalog.AgencyPermissions, p => p.Permission == Retired);
        Assert.All(RoleNames.All, role => Assert.DoesNotContain(Retired, RolePermissions.For(role)));
        Assert.All(RoleNames.All, role => Assert.DoesNotContain(Retired, RolePermissions.Legacy(role)));
    }

    [Fact]
    public async Task On_SQLite_edited_roles_lose_the_retired_permission_once_and_each_is_audited()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        await DropsOnceAndAuditsEachAsync(h);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_edited_roles_lose_the_retired_permission_once_and_each_is_audited()
    {
        using var records = new PostgresTestDatabase();
        using var accounts = new PostgresTestDatabase();
        await using var h = await AuditIntegrityHarness.PostgresAsync(
            records.ConnectionString, accounts.ConnectionString, () => ValueTask.CompletedTask);
        await DropsOnceAndAuditsEachAsync(h);
    }

    private static async Task DropsOnceAndAuditsEachAsync(AuditIntegrityHarness h)
    {
        var jurisdiction = AuditIntegrityHarness.Jurisdiction;
        await h.StartAllAsync();
        var adminDefaults = RoleGrants.StoredDefaults(RoleNames.Admin).ToArray();

        // An edited Admin role that kept it, with records.export taken off; in another jurisdiction, a Supervisor role holding
        // it at unit scope (stored by hand) beside a narrower grant and a name this release does not know.
        var editedAgency = Guid.NewGuid();
        var edited = await EditAsync(h, jurisdiction, editedAgency, RoleNames.Admin,
            [.. adminDefaults.Where(p => p != Permissions.RecordsExport), Retired]);
        var scopedAgency = Guid.NewGuid();
        var scoped = await EditAsync(h, OtherJurisdiction, scopedAgency, RoleNames.Supervisor,
            ["incident.read@unit", $"{Retired}@unit", "unknown.permission"]);
        // An Admin role that is its default together with it: without it, it follows the default from then on.
        var defaultAgency = Guid.NewGuid();
        var followsAfter = await EditAsync(h, jurisdiction, defaultAgency, RoleNames.Admin, [.. adminDefaults, Retired]);
        // Left alone: an edited role without it, a role following its default, and a deleted role with it.
        var without = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Command, ["audit.read", "incident.read"]);
        var following = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Admin, adminDefaults);
        var deleted = await EditAsync(h, jurisdiction, Guid.NewGuid(), RoleNames.Admin, [.. adminDefaults, Retired], delete: true);

        var before = await StoredAsync(h);
        Assert.Null(before[following]);
        var rowsBefore = await RoleChangeRowsAsync(h);

        await RunStepAsync(h);

        var after = await StoredAsync(h);
        Assert.Equal(string.Join(' ', before[edited]!.Split(' ').Where(g => g != Retired)), after[edited]);
        Assert.Equal("incident.read@unit unknown.permission", after[scoped]);
        Assert.Null(after[followsAfter]);
        foreach (var untouched in new[] { without, following, deleted })
            Assert.Equal(before[untouched], after[untouched]);

        // One change row for each role changed, as a change on the Roles page is shaped, by the system, in the role's agency
        // and jurisdiction, MAC'd at write.
        var added = (await RoleChangeRowsAsync(h)).Where(a => rowsBefore.All(b => b.Id != a.Id)).ToList();
        Assert.Equal(new[] { edited, scoped, followsAfter }.Order(), added.Select(a => a.AggregateId).Order());
        foreach (var (role, agency, inJurisdiction, removed) in new[]
                 {
                     (edited, editedAgency, jurisdiction, Retired), (scoped, scopedAgency, OtherJurisdiction, $"{Retired}@unit"),
                     (followsAfter, defaultAgency, jurisdiction, Retired),
                 })
        {
            var row = added.Single(a => a.AggregateId == role);
            Assert.Equal((inJurisdiction, agency, (Guid?)null), (row.JurisdictionId, row.AgencyId!.Value, row.UserId));
            Assert.Equal((AuditCategories.Change, AuditOutcomes.Succeeded, AuditSources.System), (row.Category, row.Outcome, row.Source));
            Assert.NotNull(row.RowMac);
            using var payload = JsonDocument.Parse(row.Payload);
            Assert.Empty(payload.RootElement.GetProperty("Added").EnumerateArray());
            Assert.Equal([removed], payload.RootElement.GetProperty("Removed").EnumerateArray().Select(e => e.GetString()));
        }

        // Sealed without a break: the rows were written by the application, not inserted behind it.
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
        await using (var db = h.RawRecords())
            Assert.True(await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == RetiredPermissionCleanup.StepKey));

        // Once: run again, it changes nothing.
        await RunStepAsync(h);
        Assert.Equal(added.Count + rowsBefore.Count, (await RoleChangeRowsAsync(h)).Count);
        Assert.Equal(after, await StoredAsync(h));
    }

    /// <summary>Runs the step as start-up does; it logs a failure rather than throw, so a test fails on one.</summary>
    private static async Task RunStepAsync(AuditIntegrityHarness h)
    {
        var logger = new FailureLogger();
        await RetiredPermissionCleanup.RunAsync(h.Services, logger);
        Assert.Empty(logger.Failures);
    }

    private sealed class FailureLogger : ILogger
    {
        public List<string> Failures { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                Failures.Add($"{formatter(state, exception)} {exception}");
        }
    }

    /// <summary>A change to a role as the Roles page makes one: through a records context, its change row MAC'd.</summary>
    private static async Task<Guid> EditAsync(
        AuditIntegrityHarness h, Guid jurisdiction, Guid agency, string roleName, IEnumerable<string> permissions, bool delete = false)
    {
        await using var scope = h.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdiction);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = AgencyRole.Create(jurisdiction, agency, roleName);
        db.AgencyRoles.Add(row);
        row.SetPermissions(permissions.ToArray(), RoleGrants.StoredDefaults(roleName).ToArray());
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
}
