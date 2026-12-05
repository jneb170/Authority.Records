using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Configuration;
using Shared.Infrastructure;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Persistence;

/// <summary>
/// Each migration set's snapshot matches the model, for both databases on PostgreSQL, the one provider with migrations
/// since the cutover (roadmap 1.6D, PR 6), so a
/// snapshot merged by hand, or a model change with no migration, fails here rather than at the next
/// <c>dotnet ef migrations add</c> (the CI form of <c>dotnet ef migrations has-pending-model-changes</c>). No server is
/// needed: the check compares the snapshot with the model and never connects.
/// </summary>
public sealed class MigrationSetModelTests
{
    [Theory]
    [InlineData(DatabaseProvider.Postgres)]
    public void The_records_migrations_match_the_model(DatabaseProvider provider)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(options, provider, isAuth: false, Configuration());

        using var app = new AppDbContext(
            options.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());

        Assert.NotEmpty(app.Database.GetMigrations());
        Assert.False(app.Database.HasPendingModelChanges(),
            $"The {provider} migration set for the records database no longer matches the model. Add a migration, or regenerate the " +
            "snapshot by the runbook's Migrations section; never merge a snapshot by hand.");
    }

    [Theory]
    [InlineData(DatabaseProvider.Postgres)]
    public void The_accounts_migrations_match_the_model(DatabaseProvider provider)
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>();
        DependencyInjection.ConfigureProvider(options, provider, isAuth: true, Configuration());

        using var auth = new AuthDbContext(options.Options);

        Assert.NotEmpty(auth.Database.GetMigrations());
        Assert.False(auth.Database.HasPendingModelChanges(),
            $"The {provider} migration set for the accounts database no longer matches the model.");
    }

    // The account import (LegacyAuthImport) copies auth.db only into databases that hold no row once migrated. A row a
    // migration inserts (HasData, InsertData, or an INSERT in raw SQL) would make the cutover skip the import and leave the
    // seeder to replace every account, with the deploy still green (access review of 1.6D PR 6). Until PR 8 removes the
    // import, reference rows come from the seeder; delete this test with LegacyAuthImport.
    //
    // One kind of INSERT cannot do that: an INSERT ... SELECT that copies from rows an agency stored, in a table no
    // migration fills. It writes nothing into a new database. Each is named below with the table it reads from, and
    // RestrictedJuvenileGrantTests.A_new_database_holds_no_row_in_any_table_once_migrated proves the import's own
    // condition on a real PostgreSQL, whatever a migration's SQL says: once migrated, a new database holds no row.
    private static readonly IReadOnlyDictionary<string, string> InsertsThatCopyStoredRows = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // The audit row for each edited role that gains restricted.juvenile (roadmap 1.3, RestrictedJuvenileGrant).
        ["AddRecordRestrictions"] = "FROM \"AgencyRoles\"",
        // The audit row for each stored print-section list moved to its key of sections left out (#424, PrintSectionsAsExclusionsStep).
        ["PrintSectionsAsExclusions"] = "FROM \"AgencyConfigurations\"",
        // The audit row for each edited Admin or Command role given what its default gained (roadmap 1.21 PR 4, EditedRoleGrant).
        ["GrantNewPermissionsToEditedRoles"] = "FROM \"AgencyRoles\"",
        // The audit row for each Stolen or Recovered vehicle-role item switched off (roadmap 1.9 D24, RetiredVehicleRolesOff).
        ["SwitchOffRetiredVehicleRoles"] = "FROM \"PicklistItems\"",
        // The audit row for each edited role that deletes arrests and gains arrest.approve (roadmap 1.1 PR 7, ArrestReviewData).
        ["AddArrestReview"] = "FROM \"AgencyRoles\"",
    };

    private static bool CopiesStoredRowsOnly(string migrationId, string sql) =>
        InsertsThatCopyStoredRows.TryGetValue(migrationId[(migrationId.IndexOf('_') + 1)..], out var source)
        && sql.Contains(source, StringComparison.Ordinal)
        && sql.Contains("SELECT", StringComparison.OrdinalIgnoreCase)
        && !sql.Contains("VALUES", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Neither_migration_set_inserts_a_row_while_the_account_import_exists()
    {
        _ = typeof(LegacyAuthImport);

        var appOptions = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(appOptions, DatabaseProvider.Postgres, isAuth: false, Configuration());
        var authOptions = new DbContextOptionsBuilder<AuthDbContext>();
        DependencyInjection.ConfigureProvider(authOptions, DatabaseProvider.Postgres, isAuth: true, Configuration());

        using var app = new AppDbContext(
            appOptions.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());
        using var auth = new AuthDbContext(authOptions.Options);

        var found = new List<string>();
        foreach (DbContext context in new DbContext[] { app, auth })
        {
            var name = context.GetType().Name;
            found.AddRange(context.GetService<IDesignTimeModel>().Model.GetEntityTypes()
                .Where(e => e.GetSeedData().Any())
                .Select(e => $"{name}: HasData on {e.DisplayName()}"));

            var migrations = context.GetService<IMigrationsAssembly>();
            foreach (var (id, type) in migrations.Migrations)
            {
                var operations = migrations.CreateMigration(type, context.Database.ProviderName!).UpOperations;
                found.AddRange(operations.OfType<InsertDataOperation>().Select(o => $"{name}: {id} inserts into {o.Table}"));
                found.AddRange(operations.OfType<SqlOperation>()
                    .Where(o => o.Sql.Contains("INSERT", StringComparison.OrdinalIgnoreCase) && !CopiesStoredRowsOnly(id, o.Sql))
                    .Select(_ => $"{name}: {id} has an INSERT in its SQL"));
            }
        }

        Assert.True(found.Count == 0,
            "A migration would insert rows, so the 1.6D account import would never run: " + string.Join("; ", found));
    }

    private static IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
            [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAuthConnectionStringName}"] = "Data Source=:memory:",
            // Never opened.
            [$"ConnectionStrings:{DatabaseProviderResolver.PostgresAppConnectionStringName}"] = "Host=unused;Database=unused_app",
            [$"ConnectionStrings:{DatabaseProviderResolver.PostgresAuthConnectionStringName}"] = "Host=unused;Database=unused_auth",
        })
        .Build();
}
