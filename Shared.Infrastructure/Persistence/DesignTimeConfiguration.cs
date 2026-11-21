using Microsoft.Extensions.Configuration;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Configuration for the EF Core design-time factories (<c>dotnet ef</c>).
/// Sources, lowest to highest precedence:
/// <list type="number">
///   <item><c>appsettings.json</c> / <c>appsettings.{Environment}.json</c> in the working directory.
///   The committed default is a secret-free SQL Server connection (Windows integrated security
///   on <c>localhost</c>).</item>
///   <item>User secrets (Development only). Shared.Infrastructure uses the same
///   <c>UserSecretsId</c> as Modules.Records.UI, so one
///   <c>dotnet user-secrets set "ConnectionStrings:DefaultConnection" "..."</c> serves both
///   the running UI and migrations.</item>
///   <item>Environment variables, e.g. <c>ConnectionStrings__DefaultConnection</c>.</item>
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
        // non-Development run (e.g. update-db.ps1 -Environment Production) never silently
        // falls back to a developer's local connection.
        if (string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase))
        {
            builder.AddUserSecrets(typeof(DesignTimeConfiguration).Assembly, optional: true);
        }

        return builder
            .AddEnvironmentVariables()   // allows CI/CD to override via env vars
            .Build();
    }
}
