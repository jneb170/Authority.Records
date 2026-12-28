using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Identity;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.3R PR 5c on PostgreSQL: the accounts migration set builds <c>UserAgencyAttributes</c>, one row per person and agency with the
/// marker by its name, and a change of a marker somebody else has replaced is refused.
/// </summary>
public sealed class PostgresUserAffiliationTests
{
    [PostgresFact]
    public async Task The_migration_builds_the_table_and_a_stale_change_is_refused()
    {
        using var database = new PostgresTestDatabase();
        var user = Guid.NewGuid().ToString("D");
        var (north, south) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var accounts = database.CreateAuthContext())
        {
            await accounts.Database.MigrateAsync();
            accounts.UserAgencyAttributes.Add(UserAgencyAttributes.Create(user, north, UserAffiliation.Agency));
            accounts.UserAgencyAttributes.Add(UserAgencyAttributes.Create(user, south, UserAffiliation.NonAgency));
            await accounts.SaveChangesAsync();
        }
        Assert.Equal(["Agency", "NonAgency"],
            database.Query("SELECT \"Affiliation\" FROM auth.\"UserAgencyAttributes\" ORDER BY \"Affiliation\""));

        await using var first = database.CreateAuthContext();
        await using var second = database.CreateAuthContext();
        var changed = await first.UserAgencyAttributes.SingleAsync(a => a.UserId == user && a.AgencyId == north);
        var late = await second.UserAgencyAttributes.SingleAsync(a => a.UserId == user && a.AgencyId == north);
        changed.SetAffiliation(UserAffiliation.NonAgency);
        await first.SaveChangesAsync();
        second.UserAgencyAttributes.Remove(late);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }
}
