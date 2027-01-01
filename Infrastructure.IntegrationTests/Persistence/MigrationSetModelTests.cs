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

    // A new or reset records database must hold no row once migrated (roadmap 1.4 PR 5): the start reads "empty" as the
    // demo's nightly reset and moves the audit chain heads to a new epoch. A row a migration inserts (HasData, InsertData, or
    // an INSERT in raw SQL) would keep the old epoch's heads after every reset, and the new chains would be reported as the
    // old ones deleted. Reference rows a fresh database needs come from the seeder (runbook, "Migrations", rule 2). The accounts
    // database is not checked: nothing decides by whether it is empty since 1.6D PR 8 removed the account import.
    //
    // One kind of INSERT cannot do that: an INSERT ... SELECT that copies from rows an agency stored, in a table no
    // migration fills. It writes nothing into a new database. Each is named below with the table it reads from, and
    // RestrictedJuvenileGrantTests.A_new_database_holds_no_row_in_any_table_once_migrated proves the condition on a real
    // PostgreSQL, whatever a migration's SQL says: once migrated, a new records database holds no row.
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
        // The rule for each connection that accepted by its checkbox or under the agency's retired setting, and the line of the
        // connection's history that says so (roadmap 1G.0 PR 22, automatic acceptance A23 to A25). No audit row.
        ["AddInterfaceAcceptanceRules"] = "FROM \"InterfaceConnections\"",
        // The moment the past values of index records began to be kept, where a record is older than that (roadmap 1.29, D5). No audit row.
        ["AddIndexFacts"] = "FROM \"Names\"",
    };

    private static bool CopiesStoredRowsOnly(string migrationId, string sql) =>
        InsertsThatCopyStoredRows.TryGetValue(migrationId[(migrationId.IndexOf('_') + 1)..], out var source)
        && sql.Contains(source, StringComparison.Ordinal)
        && sql.Contains("SELECT", StringComparison.OrdinalIgnoreCase)
        && !sql.Contains("VALUES", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void The_records_migrations_insert_no_row()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(options, DatabaseProvider.Postgres, isAuth: false, Configuration());

        using var app = new AppDbContext(
            options.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());

        var found = app.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .Where(e => e.GetSeedData().Any())
            .Select(e => $"HasData on {e.DisplayName()}")
            .ToList();

        var migrations = app.GetService<IMigrationsAssembly>();
        foreach (var (id, type) in migrations.Migrations)
        {
            var operations = migrations.CreateMigration(type, app.Database.ProviderName!).UpOperations;
            found.AddRange(operations.OfType<InsertDataOperation>().Select(o => $"{id} inserts into {o.Table}"));
            found.AddRange(operations.OfType<SqlOperation>()
                .Where(o => o.Sql.Contains("INSERT", StringComparison.OrdinalIgnoreCase) && !CopiesStoredRowsOnly(id, o.Sql))
                .Select(_ => $"{id} has an INSERT in its SQL"));
        }

        Assert.True(found.Count == 0,
            "A records migration would insert rows, so a reset records database would not read as empty and the audit chain " +
            "heads would not move to a new epoch: " + string.Join("; ", found));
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
