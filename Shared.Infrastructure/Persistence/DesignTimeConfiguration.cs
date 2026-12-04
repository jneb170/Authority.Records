using Microsoft.Extensions.Configuration;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Configuration for the EF Core design-time factories (<c>dotnet ef</c>), which work on the PostgreSQL migration sets
/// only (roadmap 1.6D). Sources, lowest to highest precedence:
/// <list type="number">
///   <item><c>appsettings.json</c> / <c>appsettings.{Environment}.json</c> in the working directory.
///   The committed defaults name PostgreSQL databases on <c>localhost</c> with no password; generating a migration
///   never opens them (the runbook's "Migrations").</item>
///   <item>User secrets (Development only). Shared.Infrastructure uses the same
///   <c>UserSecretsId</c> as Modules.Records.UI, so one
///   <c>dotnet user-secrets set "ConnectionStrings:PostgresAppConnection" "..."</c> serves both
///   the running UI and migrations.</item>
///   <item>Environment variables, e.g. <c>ConnectionStrings__PostgresAppConnection</c>.</item>
/// </list>
/// </summary>
internal static class DesignTimeConfiguration
{
    public static IConfiguration Build()
    {
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";

        var builder = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true);

        // Matches the ASP.NET Core host: user secrets are a Development-only source, so a
        // non-Development run (ASPNETCORE_ENVIRONMENT=Production dotnet ef ...) never silently
        // falls back to a developer's local connection.
        if (string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase))
        {
            builder.AddUserSecrets(typeof(DesignTimeConfiguration).Assembly, optional: true);
        }

        return builder
            .AddEnvironmentVariables()   // allows CI/CD to override via env vars
            .Build();
    }

    /// <summary>
    /// The PostgreSQL connection string for one context. SQLite, the tests' database, has no migration set (its schema
    /// comes from the model), so <c>dotnet ef</c> refuses it rather than start a SQLite set beside the PostgreSQL one.
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>DefaultDatabaseProvider</c> names another provider.</exception>
    public static string PostgresConnectionString(IConfiguration configuration, bool isAuth)
    {
        if (DatabaseProviderResolver.Resolve(configuration) != DatabaseProvider.Postgres)
            throw new InvalidOperationException(
                $"dotnet ef works on the PostgreSQL migration sets only; set {DatabaseProviderResolver.ProviderConfigKey}=Postgres " +
                "(or leave it unset). SQLite is the tests' database and builds its schema from the model. " +
                "See the runbook's \"Migrations\" (.claude/skills/production-operations/references/runbook.md).");

        return DatabaseProviderResolver.GetConnectionString(configuration, DatabaseProvider.Postgres, isAuth);
    }
}
