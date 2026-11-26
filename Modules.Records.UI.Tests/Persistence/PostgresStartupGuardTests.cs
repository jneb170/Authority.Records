using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Modules.Records.UI.Tests.Persistence;

/// <summary>
/// Roadmap 1.6D, while it is in progress: the PostgreSQL provider exists and is tested, but the host has
/// no startup path for it yet (nothing creates or migrates its databases). Starting anyway would run
/// the startup repairs and the demo seeder against a database with no tables, so the host must stop.
/// The step that adds the startup path replaces this test with ones that start the host on PostgreSQL.
/// </summary>
public sealed class PostgresStartupGuardTests
{
    [Fact]
    public void TheHost_RefusesToStartOnPostgres_AndSaysWhy()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("DefaultDatabaseProvider", "Postgres");
            // Never opened: the host stops before it touches a database.
            builder.UseSetting("ConnectionStrings:PostgresAppConnection", "Host=127.0.0.1;Port=1;Database=none");
            builder.UseSetting("ConnectionStrings:PostgresAuthConnection", "Host=127.0.0.1;Port=1;Database=none");
            builder.UseSetting("Demo:Enabled", "false");
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        });

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var message = (error as InvalidOperationException ?? error.InnerException ?? error).Message;
        Assert.Contains("DefaultDatabaseProvider=Postgres cannot start this host yet", message);
        Assert.Contains("Documents/specs/1.6D-postgresql.md", message);
    }
}
