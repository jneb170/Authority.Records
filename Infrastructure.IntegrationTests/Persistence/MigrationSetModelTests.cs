using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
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

    private static IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
            [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAuthConnectionStringName}"] = "Data Source=:memory:",
            // Never opened.
            [$"ConnectionStrings:{DatabaseProviderResolver.SqlServerConnectionStringName}"] = "Server=unused;Database=unused;Integrated Security=true;TrustServerCertificate=true",
            [$"ConnectionStrings:{DatabaseProviderResolver.PostgresAppConnectionStringName}"] = "Host=unused;Database=unused_app",
            [$"ConnectionStrings:{DatabaseProviderResolver.PostgresAuthConnectionStringName}"] = "Host=unused;Database=unused_auth",
        })
        .Build();
}
