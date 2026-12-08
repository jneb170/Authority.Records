using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Postgres;

/// <summary>
/// Roadmap 1.6D, PR 3: the whole host on PostgreSQL. It starts in the Production environment, builds both databases,
/// seeds the demo agency, reports healthy and ready, and a visitor reads and writes through the HTTP API. These replace
/// the guard that stopped the host on PostgreSQL before it had a startup path.
/// </summary>
public sealed class PostgresHostTests(PostgresHost host) : IClassFixture<PostgresHost>
{
    [PostgresFact]
    public async Task TheHost_StartsOnPostgres_AndReportsHealthyAndReady()
    {
        using var client = host.NewClient();

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("Healthy", await health.Content.ReadAsStringAsync());

        // Ready checks both databases and reports pending migrations; there is no PostgreSQL set yet, so none.
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
    }

    [PostgresFact]
    public async Task Startup_CreatesTheMissingAccountsDatabase_AndBuildsBothSchemas()
    {
        var databases = await PostgresTestServer.QueryAsync("postgres",
            $"SELECT datname FROM pg_database WHERE datname IN ('{host.AppDatabase}', '{host.AuthDatabase}') ORDER BY datname");
        Assert.Equal(new[] { host.AppDatabase, host.AuthDatabase }.Order(), databases);

        Assert.NotEmpty(await PostgresTestServer.QueryAsync(host.AppDatabase, "SELECT 1 FROM \"Incidents\" LIMIT 1"));
        Assert.NotEmpty(await PostgresTestServer.QueryAsync(host.AuthDatabase, "SELECT 1 FROM auth.\"AspNetUsers\" LIMIT 1"));
    }

    [PostgresFact]
    public async Task TheDemoSeeder_FillsTheDemoAgency_WithRecordNumbersFromTheSeeds()
    {
        var incidents = await PostgresTestServer.QueryAsync(host.AppDatabase,
            "SELECT min(\"RecordNumber\")::text FROM \"Incidents\"");
        Assert.Equal("10000", incidents.Single());
        var locations = await PostgresTestServer.QueryAsync(host.AppDatabase,
            "SELECT min(\"RecordNumber\")::text FROM \"Locations\"");
        Assert.Equal("20000", locations.Single());
    }

    [PostgresFact]
    public async Task TheDemoAccount_SignsIn_Reads_AndWrites_ThroughTheApi()
    {
        using var client = await SignedInAsDemoAsync();

        var incidents = await client.GetAsync("/api/v1/incidents");
        Assert.Equal(HttpStatusCode.OK, incidents.StatusCode);
        var page = await incidents.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(page.GetProperty("page").GetProperty("totalCount").GetInt32() > 0, page.GetRawText());

        var street = $"Postgres Way {Guid.NewGuid():N}"[..30];
        var created = await client.PostAsync("/api/v1/locations", new { streetNumber = "100", streetAddress = street, city = "Plano", zip = "75074" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var id = location.GetProperty("id").GetGuid();

        var read = await client.GetAsync($"/api/v1/locations/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var body = await read.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(street, body.GetProperty("streetAddress").GetString());
        Assert.True(body.GetProperty("recordNumber").GetInt64() >= 20000);
    }

    [PostgresFact]
    public async Task TheChargeSearch_IgnoresCase_OnPostgres()
    {
        using var client = await SignedInAsDemoAsync();

        var lower = await ChargeIdsAsync(client, "assault");
        Assert.NotEmpty(lower);
        Assert.Equal(lower, await ChargeIdsAsync(client, "ASSAULT"));
        Assert.Equal(lower, await ChargeIdsAsync(client, "AsSaUlT"));
    }

    [PostgresFact]
    public async Task DemoVisitors_AreCreated_AndExpiredOnesRemoved_OnPostgres()
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var template = await users.FindByEmailAsync(DemoUserDefaults.Email);
        Assert.NotNull(template);

        // The visitor's claim is a new row in an identity-keyed table, and the clean-up compares the ISO timestamps
        // in those claims as text inside the query; both are worth seeing on the real server.
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        var options = Options.Create(new DemoVisitorOptions());
        var visitors = new DemoVisitorAccounts(users, scope.ServiceProvider.GetRequiredService<AuthDbContext>(), options, clock,
            NullLogger<DemoVisitorAccounts>.Instance);

        var visitor = await visitors.CreateVisitorAsync(template);
        Assert.NotNull(visitor);
        // The seeder gives the demo account the investigations supervisor's role beside its own (1.3 PR 6), since
        // cases are screened and supervised by that role, and a visitor holds what the demo account holds.
        foreach (var account in new[] { template!, visitor! })
        {
            var roles = await users.GetRolesAsync(account);
            Assert.Contains(DemoUserDefaults.Role, roles);
            Assert.Contains(DemoUserDefaults.CaseRole, roles);
        }
        Assert.Equal(0, await visitors.DeleteExpiredAsync());

        clock.Now += TimeSpan.FromDays(options.Value.RetentionDays + 1);
        Assert.True(await visitors.DeleteExpiredAsync() >= 1);
        Assert.Null(await users.FindByIdAsync(visitor.Id));
    }

    [PostgresFact]
    public async Task ScopedServices_ThatTheCircuitCallsAtOnce_DoNotShareADatabaseContext()
    {
        // A Blazor circuit is one service scope, and the layout and the page call scoped services at the same time
        // (the hotkeys and the Google Maps key both read the jurisdiction's configuration). One context held for the
        // scope was used by two calls at once: SQLite's synchronous I/O never let them overlap, PostgreSQL refused.
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<Modules.Records.Domain.Abstractions.IJurisdictionConfigurationRepository>();
        var jurisdictionId = (await PostgresTestServer.QueryAsync(host.AuthDatabase,
            "SELECT \"Id\"::text FROM auth.\"Jurisdictions\" LIMIT 1")).Single();

        await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => repository.GetByJurisdictionIdAsync(Guid.Parse(jurisdictionId!), CancellationToken.None))));
    }

    /// <summary>
    /// The same for the accounts context, which is scoped too: the directories the handlers read users, agency names,
    /// case assignees and demo accounts through are scoped, so in a circuit two requests at once used to share it. The
    /// smoke crawl on PostgreSQL met this on the home page after a visitor signed in (roadmap 1.6D).
    /// </summary>
    [PostgresFact]
    public async Task TheAccountsDirectories_ThatRequestsCallAtOnce_DoNotShareAnAccountsContext()
    {
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<Modules.Records.Application.Abstractions.IUserDirectory>();
        var agencies = services.GetRequiredService<Modules.Records.Application.Abstractions.IAgencyNameLookup>();
        var assignees = services.GetRequiredService<Modules.Records.Application.Abstractions.ICaseAssigneeDirectory>();
        var demo = services.GetRequiredService<Modules.Records.Application.Abstractions.IDemoAccountDirectory>();
        var agencyId = Guid.Parse((await PostgresTestServer.QueryAsync(host.AuthDatabase,
            "SELECT \"Id\"::text FROM auth.\"Agencies\" LIMIT 1")).Single()!);
        var userId = Guid.Parse((await PostgresTestServer.QueryAsync(host.AuthDatabase,
            "SELECT \"Id\" FROM auth.\"AspNetUsers\" LIMIT 1")).Single()!);

        await Task.WhenAll(Enumerable.Range(0, 10).SelectMany(_ => new Func<Task>[]
        {
            () => users.GetAgencyUsersAsync(agencyId),
            () => users.BelongsToAgencyAsync(userId, agencyId),
            () => agencies.GetNameAsync(agencyId),
            () => assignees.GetAssigneesAsync(agencyId),
            () => assignees.CanHoldCasesAsync(userId, agencyId),
            () => assignees.GetAgencyNameAsync(agencyId),
            () => demo.FindDemoAccountsAsync([userId]),
        }).Select(call => Task.Run(call)));
    }

    // The home page's recent activity and its review queues look names up at once, in one prerender or one circuit.
    [PostgresFact]
    public async Task TheUserLookups_ThatRequestsMakeAtOnce_DoNotShareAnAccountsContext()
    {
        using var scope = host.Services.CreateScope();
        var lookups = scope.ServiceProvider.GetRequiredService<Modules.Records.Application.Abstractions.IUserLookupService>();
        var row = (await PostgresTestServer.QueryAsync(host.AuthDatabase,
            "SELECT \"Id\" || '|' || \"AgencyId\"::text || '|' || \"JurisdictionId\"::text FROM auth.\"AspNetUsers\" " +
            "WHERE \"Email\" = '" + Modules.Records.UI.Demo.DemoUserDefaults.Email + "'")).Single()!.Split('|');
        var (userId, agencyId, jurisdictionId) = (Guid.Parse(row[0]), Guid.Parse(row[1]), Guid.Parse(row[2]));

        var calls = Enumerable.Range(0, 10).SelectMany(_ => new Func<Task<bool>>[]
        {
            async () => await lookups.GetDisplayNameAsync(userId) is { Length: > 0 },
            async () => await lookups.GetAgencyIdAsync(userId) == agencyId,
            async () => (await lookups.GetDisplayNamesAsync([userId])).ContainsKey(userId),
            async () => (await lookups.GetNamesInJurisdictionAsync([userId], jurisdictionId)).ContainsKey(userId),
        }).Select(call => Task.Run(call));

        Assert.All(await Task.WhenAll(calls), Assert.True);
    }

    // The layout's agency context reads its agency and the caller's agencies while an administration page loads its own.
    [PostgresFact]
    public async Task TheAdministrationServices_ThatALayoutAndItsPageCallAtOnce_DoNotShareAnAccountsContext()
    {
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var agencies = services.GetRequiredService<Modules.Records.UI.Services.IAgencyManagementService>();
        var jurisdictions = services.GetRequiredService<Modules.Records.UI.Services.IJurisdictionManagementService>();
        var users = services.GetRequiredService<Modules.Records.UI.Services.IUserManagementService>();
        var row = (await PostgresTestServer.QueryAsync(host.AuthDatabase,
            "SELECT \"Id\" || '|' || \"AgencyId\"::text || '|' || \"JurisdictionId\"::text FROM auth.\"AspNetUsers\" " +
            "WHERE \"Email\" = '" + Modules.Records.UI.Demo.DemoUserDefaults.Email + "'")).Single()!.Split('|');
        var (userId, agencyId, jurisdictionId) = (row[0], Guid.Parse(row[1]), Guid.Parse(row[2]));

        var calls = Enumerable.Range(0, 10).SelectMany(_ => new Func<Task<bool>>[]
        {
            async () => (await agencies.GetByIdAsync(agencyId))?.Id == agencyId,
            async () => (await agencies.GetByJurisdictionAsync(jurisdictionId)).Any(a => a.Id == agencyId),
            async () => (await jurisdictions.GetByIdAsync(jurisdictionId))?.Id == jurisdictionId,
            async () => (await jurisdictions.GetAllAsync()).Any(j => j.Id == jurisdictionId),
            async () => await users.IsDemoAccountAsync(userId),
            async () => (await users.GetByIdAsync(userId))?.Id == userId,
        }).Select(call => Task.Run(call));

        Assert.All(await Task.WhenAll(calls), Assert.True);
    }

    // Index's activity and its review queues section render in one request: on one accounts context the second
    // lookup threw, and the page answered with the error page.
    [PostgresFact]
    public async Task TheHomePage_WithItsActivityAndReviewQueues_Renders()
    {
        using var api = await SignedInAsDemoAsync();

        for (var i = 0; i < 10; i++)
        {
            using var response = await api.GetAsync("/");
            var html = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET / answered {(int)response.StatusCode} on load {i + 1}");
            Assert.Contains("Reports needing you", html); // the review queues section, with what it found
            Assert.DoesNotContain("second operation", html, StringComparison.OrdinalIgnoreCase); // the section shows its error
        }
    }

    private async Task<ApiClient> SignedInAsDemoAsync()
    {
        var client = host.NewClient();
        var response = await client.SignInAsync(new TestAccount(Guid.Empty, DemoUserDefaults.Email, "Demo", null), PostgresHost.DemoPassword);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<List<Guid>> ChargeIdsAsync(ApiClient client, string term)
    {
        var response = await client.GetAsync($"/api/v1/charges?q={Uri.EscapeDataString(term)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var items = json.ValueKind == JsonValueKind.Array ? json : json.GetProperty("items");
        return items.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList();
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
