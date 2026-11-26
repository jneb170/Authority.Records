using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The incident workflow through the HTTP API (roadmap 1.25), end to end over the real host: sign in, create, lock,
/// edit, read back, release; and the refusals the UI gets from the same MediatR requests, as problem details.
/// </summary>
public sealed class IncidentApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_CreatesLocksEditsReadsBackAndReleases()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var created = await client.PostAsync("/api/v1/incidents", new { localNum = "L-1", description = "Theft from a parked car", cfsNum = "CFS-77" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var incident = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var id = incident.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/incidents/{id}", created.Headers.Location?.OriginalString);
        Assert.Equal("Draft", incident.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(incident.GetProperty("details").GetProperty("incidentNum").GetString()));
        Assert.Equal(officer.UserId, incident.GetProperty("createdBy").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock/renew")).StatusCode);

        var occurredOn = new DateTimeOffset(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6));
        var saved = await client.PutAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = "26-API-001",
            localNum = "L-2",
            description = "Theft from a parked car, window broken",
            cfsNum = "CFS-78",
            occurredOn,
            occurredOnTimeZoneId = "America/Chicago",
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var readResponse = await client.GetAsync($"/api/v1/incidents/{id}");
        Assert.True(readResponse.Headers.CacheControl?.NoStore, "Record responses must not be cached.");
        var read = await readResponse.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var details = read.GetProperty("details");
        Assert.Equal("26-API-001", details.GetProperty("incidentNum").GetString());
        Assert.Equal("L-2", details.GetProperty("localNum").GetString());
        Assert.Equal("Theft from a parked car, window broken", details.GetProperty("description").GetString());
        Assert.Equal("CFS-78", details.GetProperty("cfsNum").GetString());
        Assert.Equal(occurredOn.UtcDateTime, read.GetProperty("occurredOn").GetDateTime().ToUniversalTime());
        Assert.True(read.GetProperty("isLocked").GetBoolean());
        Assert.Equal(officer.UserId, read.GetProperty("lockedByUserId").GetGuid());
        Assert.Equal(officer.UserId, read.GetProperty("modifiedBy").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        var released = await (await client.GetAsync($"/api/v1/incidents/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.False(released.GetProperty("isLocked").GetBoolean());

        // Listed and found by the same queries the Incidents list and search use.
        var page = await (await client.GetAsync("/api/v1/incidents?incidentNum=26-API-001")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Contains(page.GetProperty("page").GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);
        var found = await (await client.GetAsync("/api/v1/incidents/search?q=26-API-001")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Contains(found.EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task Officer_AddsAndListsNarratives()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var id = await CreateIncidentAsync(client);

        var added = await client.PostAsync($"/api/v1/incidents/{id}/narratives", new { title = "Initial report", content = "Officer arrived at 14:40." });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var narrative = await added.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Initial report", narrative.GetProperty("title").GetString());

        var list = await (await client.GetAsync($"/api/v1/incidents/{id}/narratives")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Contains(list.EnumerateArray(), n => n.GetProperty("content").GetString() == "Officer arrived at 14:40.");
    }

    [Fact]
    public async Task Create_WithInvalidFields_Returns400WithTheValidatorsFieldErrors()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var response = await client.PostAsync("/api/v1/incidents", new { description = new string('x', 501), cfsNum = new string('9', 31) });

        var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        var errors = problem.GetProperty("errors");
        // The property names and messages CreateIncidentCommandValidator gives the UI.
        Assert.Equal("Description must not exceed 500 characters.", errors.GetProperty("Details.Description")[0].GetString());
        Assert.Equal("CFSNum must not exceed 30 characters.", errors.GetProperty("Details.CFSNum")[0].GetString());
    }

    [Fact]
    public async Task UserWithoutThePermission_Gets403()
    {
        var analyst = await host.CreateUserAsync(RoleNames.Analyst); // reads only
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var officerClient = await host.SignedInAsync(officer);
        var id = await CreateIncidentAsync(officerClient);
        using var client = await host.SignedInAsync(analyst);

        var create = await Problem.ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "x" }), HttpStatusCode.Forbidden);
        var lockIt = await Problem.ReadAsync(await client.PostAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(create));
        Assert.Equal("You don't have permission to do this.", create.GetProperty("detail").GetString());
        Assert.Equal("forbidden", Problem.Code(lockIt));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/incidents/{id}")).StatusCode); // reading is allowed
    }

    [Fact]
    public async Task RoleThatMayWriteButNotRead_StillGetsSuccessForItsWrites_NotA403()
    {
        // An agency may tailor its roles; here its officers may write incidents but not read them.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).ToArray());
        var writer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(writer);

        var created = await client.PostAsync("/api/v1/incidents", new { description = "write-only" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var recordNumber = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("recordNumber").GetInt64();
        Assert.True(recordNumber > 0);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/incidents")).StatusCode);
    }

    [Fact]
    public async Task AnotherAgencysIncident_IsNotFound_NotData()
    {
        var officerA = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        var officerB = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB); // same jurisdiction
        using var clientA = await host.SignedInAsync(officerA);
        var id = await CreateIncidentAsync(clientA, "Agency A only");
        using var clientB = await host.SignedInAsync(officerB);

        foreach (var response in new[]
                 {
                     await clientB.GetAsync($"/api/v1/incidents/{id}"),
                     await clientB.GetAsync($"/api/v1/incidents/{id}/narratives"),
                     await clientB.GetAsync($"/api/v1/incidents/{id}/charges"),
                     await clientB.PostAsync($"/api/v1/incidents/{id}/lock"),
                     await clientB.PutAsync($"/api/v1/incidents/{id}", new { incidentNum = "stolen" }),
                     await clientB.PostAsync($"/api/v1/incidents/{id}/narratives", new { title = "t", content = "c" }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain("Agency A only", problem.GetRawText());
        }

        var list = await (await clientB.GetAsync("/api/v1/incidents/search?q=Agency")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.DoesNotContain(list.EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task TheAgency_ComesFromThePrincipal_NotTheRequest()
    {
        var officerA = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        using var client = await host.SignedInAsync(officerA);
        client.Http.DefaultRequestHeaders.Add("X-Agency-Id", ApiTestHost.AgencyB.ToString());

        var created = await client.PostAsync($"/api/v1/incidents?agencyId={ApiTestHost.AgencyB}",
            new { description = "Where does this go?", agencyId = ApiTestHost.AgencyB, jurisdictionId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var incident = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(ApiTestHost.AgencyA, incident.GetProperty("agencyId").GetGuid());
        Assert.Equal(ApiTestHost.JurisdictionId, incident.GetProperty("jurisdictionId").GetGuid());
    }

    /// <summary>
    /// The host's own container, not a copy of its registrations: within an API request's scope the tenant and user
    /// are the claims-only providers, so nothing the Blazor providers read (the active-agency cookie, the circuit's
    /// authentication state) can choose the agency. Pages keep the Blazor providers.
    /// </summary>
    [Theory]
    [InlineData("/api/v1/incidents", typeof(global::Shared.Infrastructure.Identity.HttpTenantProvider), typeof(global::Shared.Infrastructure.Identity.HttpCurrentUserContext))]
    [InlineData("/incidents/10000", typeof(Modules.Records.UI.Services.BlazorTenantProvider), typeof(Modules.Records.UI.Services.BlazorCurrentUserContext))]
    public void TheHost_ChoosesTheTenantProviderPerRequest(string path, Type tenantType, Type userType)
    {
        using var scope = host.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        accessor.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { Request = { Path = path } };
        try
        {
            Assert.IsType(tenantType, scope.ServiceProvider.GetRequiredService<Modules.Records.Domain.Abstractions.ITenantProvider>());
            Assert.IsType(userType, scope.ServiceProvider.GetRequiredService<ICurrentUserContext>());
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    [Fact]
    public async Task Unauthenticated_Gets401Problem_NotARedirect()
    {
        using var client = host.NewClient();

        foreach (var response in new[]
                 {
                     await client.GetAsync("/api/v1/incidents"),
                     await client.GetAsync($"/api/v1/incidents/{Guid.NewGuid()}"),
                     await client.GetAsync("/api/v1/charges"),
                     await client.GetAsync("/api/v1/auth/me"),
                 })
        {
            Assert.Null(response.Headers.Location);
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
        }
    }

    [Fact]
    public async Task Save_OfAnOpenIncident_WithoutTheLock_Returns409()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var id = await CreateIncidentAsync(client);
        // A draft no one has locked may be saved without the lock, as on the page (DefaultAuthorizationPolicy).
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsync($"/api/v1/incidents/{id}", new { incidentNum = "26-DRAFT" })).StatusCode);
        await host.SetIncidentStatusAsync(id, Modules.Records.Domain.Common.RecordStatus.Open);

        var problem = await Problem.ReadAsync(await client.PutAsync($"/api/v1/incidents/{id}", new { incidentNum = "26-NOLOCK" }), HttpStatusCode.Conflict);

        Assert.Equal("record.lock.required", Problem.Code(problem));
        Assert.False(problem.TryGetProperty("lockedBy", out _));
    }

    [Fact]
    public async Task WhileAnotherUserHoldsTheLock_AcquireAndSaveReturn409NamingTheHolder()
    {
        var holder = await host.CreateUserAsync(RoleNames.Officer);
        var other = await host.CreateUserAsync(RoleNames.Officer);
        using var holderClient = await host.SignedInAsync(holder);
        var id = await CreateIncidentAsync(holderClient);
        Assert.Equal(HttpStatusCode.NoContent, (await holderClient.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        using var client = await host.SignedInAsync(other);

        var acquire = await Problem.ReadAsync(await client.PostAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.Conflict);
        var save = await Problem.ReadAsync(await client.PutAsync($"/api/v1/incidents/{id}", new { incidentNum = "26-TAKEN" }), HttpStatusCode.Conflict);
        var release = await Problem.ReadAsync(await client.DeleteAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.Conflict);

        Assert.Equal("record.locked", Problem.Code(acquire));
        Assert.Equal("record.lock.ownership", Problem.Code(save));
        Assert.Equal("record.lock.release.denied", Problem.Code(release));
        foreach (var problem in new[] { acquire, save, release })
        {
            Assert.Equal(holder.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
            Assert.Equal(holder.DisplayName, problem.GetProperty("lockedBy").GetProperty("displayName").GetString());
            Assert.Contains(holder.DisplayName, problem.GetProperty("detail").GetString());
        }

        var unchanged = await (await client.GetAsync($"/api/v1/incidents/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.NotEqual("26-TAKEN", unchanged.GetProperty("details").GetProperty("incidentNum").GetString());
    }

    [Fact]
    public async Task UnsafeRequest_WithoutTheAntiforgeryToken_IsRefused()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var response = await client.SendAsync(HttpMethod.Post, "/api/v1/incidents", new { description = "csrf" }, withToken: false);
        var forged = await client.Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/incidents")
        {
            Content = JsonContent.Create(new { description = "csrf" }),
            Headers = { { "RequestVerificationToken", "not-a-token" } },
        });

        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(forged, HttpStatusCode.BadRequest)));
        var page = await (await client.GetAsync("/api/v1/incidents/search?q=csrf")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Empty(page.EnumerateArray());
    }

    [Fact]
    public async Task DemoVisitor_CreateQuota_AppliesThroughTheApi()
    {
        // In production a visitor account has no password: a visitor reaches the API with the cookie "Explore the live
        // demo" set. The password here only gets the test a session; the quota follows the demo principal either way.
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, enrolMfa: false, demoVisitor: true);
        using var client = await host.SignedInAsync(visitor);

        for (var i = 0; i < ApiTestHost.DemoCreatesPerWindow; i++)
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/incidents", new { description = $"visitor {i}" })).StatusCode);

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "one too many" }), HttpStatusCode.TooManyRequests);
        Assert.Equal("demo-limit", Problem.Code(problem));
    }

    [Fact]
    public async Task UnknownApiRoute_Is404Problem_NotTheAppsPage()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/no-such-thing"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.GetAsync($"/api/v1/incidents/{Guid.NewGuid()}"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task WrongMethodOrMediaType_HaveTheirOwnCodes()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var wrongMethod = await client.DeleteAsync("/api/v1/incidents");
        var notJson = await client.Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/incidents")
        {
            Content = new StringContent("description=x", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded"),
            Headers = { { "RequestVerificationToken", client.AntiforgeryToken } },
        });

        Assert.Equal("method-not-allowed", Problem.Code(await Problem.ReadAsync(wrongMethod, HttpStatusCode.MethodNotAllowed)));
        Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(notJson, HttpStatusCode.UnsupportedMediaType)));
    }

    [Fact]
    public async Task SuperUser_WithNoAgency_IsForbidden_NotAServerError()
    {
        // Super has no agency or jurisdiction claim and only jurisdiction-level permissions: every API route that would
        // read a tenant is refused by AuthorizationBehavior before its handler asks for one.
        var super = await host.CreateUserAsync(RoleNames.Super);
        using var client = await host.SignedInAsync(super);

        foreach (var response in new[]
                 {
                     await client.GetAsync("/api/v1/incidents"),
                     await client.GetAsync("/api/v1/incidents/search?q=x"),
                     await client.GetAsync($"/api/v1/incidents/{Guid.NewGuid()}"),
                     await client.GetAsync("/api/v1/picklists"),
                     await client.GetAsync("/api/v1/charges"),
                     await client.PostAsync("/api/v1/incidents", new { description = "x" }),
                 })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
        }
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Lookups_ServeThePicklistsAndCharges()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var types = await (await client.GetAsync("/api/v1/picklists")).Content.ReadFromJsonAsync<string[]>(ApiClient.Json);
        Assert.NotNull(types);
        Assert.NotEmpty(types);

        var items = await client.GetAsync($"/api/v1/picklists/{Uri.EscapeDataString(types[0])}");
        Assert.Equal(HttpStatusCode.OK, items.StatusCode);
        Assert.All((await items.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateArray(), i => Assert.True(i.GetProperty("isActive").GetBoolean()));

        var charges = await client.GetAsync("/api/v1/charges?q=theft&citationEligibleOnly=false");
        Assert.Equal(HttpStatusCode.OK, charges.StatusCode);
        Assert.Equal(JsonValueKind.Array, (await charges.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).ValueKind);
    }

    [Fact]
    public async Task OpenApiDocument_RequiresSignInOutsideDevelopment_AndDescribesTheIncidentRoutes()
    {
        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/openapi.json")).StatusCode);

        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var document = await (await client.GetAsync("/api/v1/openapi.json")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);

        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/incidents", out _));
        Assert.True(paths.TryGetProperty("/api/v1/incidents/{id}/lock", out _));
        Assert.True(paths.TryGetProperty("/api/v1/auth/sign-in", out _));
        Assert.DoesNotContain(paths.EnumerateObject(), p => !p.Name.StartsWith("/api/v1/", StringComparison.Ordinal));
    }

    private static async Task<Guid> CreateIncidentAsync(ApiClient client, string description = "Created by a test")
    {
        var response = await client.PostAsync("/api/v1/incidents", new { description });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
    }
}
