using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// What an agency is set up with (roadmap 1.26 and 1.3R PR 9) on a real PostgreSQL built by the migrations: its settings, the default roles
/// it renamed or left out and its units go in as one save, by somebody who works in no agency, and each has its row in the new agency's trail.
/// </summary>
public sealed class PostgresAgencySetupTests
{
    [PostgresFact]
    public async Task A_new_agencys_roles_and_units_are_saved_with_its_defaults()
    {
        using var database = new PostgresTestDatabase();
        await using (var app = database.CreateAppContext())
            await app.Database.MigrateAsync();

        var agencyId = Guid.NewGuid();
        var retiredAt = new DateTime(2026, 12, 31, 14, 0, 0, DateTimeKind.Utc);
        var choices = new AgencySetupChoices("TX", "America/Chicago");
        SetupRole[] roles = [new(RoleNames.Officer, "Deputy"), new(RoleNames.Dispatcher, Retire: true)];
        await using (var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).Options,
            new TestTenantProvider(database.TenantId, Guid.Empty), new TestDomainEventDispatcher()))
        {
            Assert.Empty(await AgencySetupStructure.RefusalsAsync(
                db, database.TenantId, AgencyDefaults.StateOf(choices), roles, [RoleNames.Admin], CancellationToken.None));
            var structure = AgencySetupStructure.Add(db, database.TenantId, agencyId, roles, [new("Patrol", "PAT"), new("Night Patrol")], retiredAt);
            await AgencyDefaults.ApplyAsync(
                db, database.TenantId, agencyId, choices, newAgency: true, CancellationToken.None, "South", "S", structure);
        }

        await using var read = database.CreateAppContext();
        Assert.Equal(
            [(RoleNames.Dispatcher, null, (DateTime?)retiredAt), (RoleNames.Officer, "Deputy", null)],
            (await read.AgencyRoles.IgnoreQueryFilters().Where(r => r.AgencyId == agencyId).ToListAsync())
                .OrderBy(r => r.RoleName, StringComparer.Ordinal).Select(r => (r.RoleName, r.DisplayName, r.RetiredAtUtc)));
        Assert.Equal(
            [("Night Patrol", null), ("Patrol", "PAT")],
            (await read.OrgUnits.IgnoreQueryFilters().Where(u => u.AgencyId == agencyId).ToListAsync())
                .OrderBy(u => u.Name, StringComparer.Ordinal).Select(u => (u.Name, u.Code)));
        Assert.True(await read.AgencyConfigurations.IgnoreQueryFilters().AnyAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.AgencyState));

        var trail = await read.AuditLogReadModels.IgnoreQueryFilters().Where(row => row.AgencyId == agencyId).Select(row => row.Message).ToListAsync();
        Assert.Contains(trail, message => message.Contains("2 unit(s) created. Roles retired: Dispatcher. Roles renamed: Officer.", StringComparison.Ordinal));
        Assert.Contains(trail, message => message.Contains("Night Patrol", StringComparison.Ordinal));
    }
}
