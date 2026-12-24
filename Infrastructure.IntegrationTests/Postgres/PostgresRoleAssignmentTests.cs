using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Exceptions;
using Shared.Infrastructure.Identity;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3R PR 5b on PostgreSQL: the accounts migration set builds <c>RoleAssignments</c>, its days stay the agency's calendar
/// days and its instants UTC, and two administrators' changes of one assignment cannot both be made.
/// </summary>
public sealed class PostgresRoleAssignmentTests
{
    private static readonly DateOnly Monday = new(2026, 12, 14);
    private static readonly DateTime Now = new(2026, 12, 14, 18, 30, 0, DateTimeKind.Utc);
    private static readonly Guid By = Guid.NewGuid();

    [PostgresFact]
    public async Task The_migration_builds_the_table_and_an_assignment_reads_back_as_it_was_given()
    {
        using var database = new PostgresTestDatabase();
        var agency = Guid.NewGuid();
        var user = Guid.NewGuid().ToString("D");
        // The longest key a role can have (R1).
        var key = new string('k', Modules.Records.Domain.Entities.AgencyRole.KeyMaxLength);
        await using (var accounts = database.CreateAuthContext())
        {
            await accounts.Database.MigrateAsync();
            accounts.RoleAssignments.Add(RoleAssignment.Give(user, agency, key, Monday, Monday.AddDays(6), Monday, By, Now));
            accounts.RoleAssignments.Add(RoleAssignment.Give(user, agency, RoleNames.Supervisor, Monday.AddDays(1), null, Monday, By, Now));
            await accounts.SaveChangesAsync();
        }

        await using (var accounts = database.CreateAuthContext())
        {
            var kept = await accounts.RoleAssignments.AsNoTracking().Where(a => a.UserId == user && a.AgencyId == agency)
                .OrderBy(a => a.StartsOn).ToListAsync();
            Assert.Equal([(key, Monday, (DateOnly?)Monday.AddDays(6)), (RoleNames.Supervisor, Monday.AddDays(1), null)],
                kept.Select(a => (a.RoleKey, a.StartsOn, a.EndsOn)));
            Assert.All(kept, a => Assert.Equal((Now, DateTimeKind.Utc, 1L), (a.AssignedAtUtc, a.AssignedAtUtc.Kind, a.Version)));
        }

        Assert.Equal(["IX_RoleAssignments_AgencyId_RoleKey", "IX_RoleAssignments_UserId_AgencyId", "PK_RoleAssignments"],
            database.Query("SELECT indexname FROM pg_indexes WHERE schemaname = 'auth' AND tablename = 'RoleAssignments' ORDER BY indexname"));
        Assert.Equal(["date", "date"], database.Query(
            "SELECT data_type FROM information_schema.columns WHERE table_schema = 'auth' AND table_name = 'RoleAssignments' AND column_name IN ('StartsOn', 'EndsOn')"));
    }

    [PostgresFact]
    public async Task Of_two_changes_made_from_the_same_version_one_is_refused()
    {
        using var database = new PostgresTestDatabase();
        var given = RoleAssignment.Give(Guid.NewGuid().ToString("D"), Guid.NewGuid(), RoleNames.Supervisor, Monday, null, Monday, By, Now);
        await using (var accounts = database.CreateAuthContext())
        {
            await accounts.Database.MigrateAsync();
            accounts.RoleAssignments.Add(given);
            await accounts.SaveChangesAsync();
        }

        await using var first = database.CreateAuthContext();
        await using var second = database.CreateAuthContext();
        var ended = await first.RoleAssignments.SingleAsync(a => a.Id == given.Id);
        var revoked = await second.RoleAssignments.SingleAsync(a => a.Id == given.Id);
        ended.End(Monday.AddDays(3), Monday, By, Now);
        revoked.Revoke(Monday, By, Now);
        await second.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => first.SaveChangesAsync());

        await using var check = database.CreateAuthContext();
        var kept = await check.RoleAssignments.AsNoTracking().SingleAsync(a => a.Id == given.Id);
        // Revoked today, so today is its last day, and nothing of the other change is there.
        Assert.Equal((Monday, Now, null, 2L), (kept.EndsOn, kept.RevokedAtUtc, kept.EndedAtUtc, kept.Version));
    }
}
