using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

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
        // A blank number takes the agency's next one, which a save then cannot change (Correct incident number does).
        var number = incident.GetProperty("details").GetProperty("incidentNum").GetString();
        Assert.False(string.IsNullOrWhiteSpace(number));
        Assert.Equal(officer.UserId, incident.GetProperty("createdBy").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock/renew")).StatusCode);

        var occurredOn = new DateTimeOffset(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6));
        var saved = await client.SaveAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = number,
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
        Assert.Equal(number, details.GetProperty("incidentNum").GetString());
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
        var page = await (await client.GetAsync($"/api/v1/incidents?incidentNum={Uri.EscapeDataString(number!)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Contains(page.GetProperty("page").GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);
        var found = await (await client.GetAsync($"/api/v1/incidents/search?q={Uri.EscapeDataString(number!)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Contains(Items(found), i => i.GetProperty("id").GetGuid() == id);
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

        var response = await client.PostAsync("/api/v1/incidents", new
        {
            description = new string('x', 501),
            cfsNum = new string('9', 31),
            incidentNum = new string('1', 451),
            localNum = new string('2', 31),
        });

        var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        var errors = problem.GetProperty("errors");
        // The property names and messages CreateIncidentCommandValidator gives the UI.
        Assert.Equal("Description must not exceed 500 characters.", errors.GetProperty("Details.Description")[0].GetString());
        Assert.Equal("CFSNum must not exceed 30 characters.", errors.GetProperty("Details.CFSNum")[0].GetString());
        Assert.Equal("IncidentNum must not exceed 450 characters.", errors.GetProperty("Details.IncidentNum")[0].GetString());
        Assert.Equal("LocalNum must not exceed 30 characters.", errors.GetProperty("Details.LocalNum")[0].GetString());
    }

    [Fact]
    public async Task Save_WithTooLongNumbers_Returns400WithTheValidatorsFieldErrors()
    {
        // The columns stop at 30 characters (450 for the incident number); a client is not behind the page's inputs, so the validator checks, not the database.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var id = await CreateIncidentAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        var response = await client.SaveAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = new string('1', 451),
            localNum = new string('2', 31),
            cfsNum = new string('3', 31),
        });

        var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        var errors = problem.GetProperty("errors");
        Assert.Equal("IncidentNum must not exceed 450 characters.", errors.GetProperty("Details.IncidentNum")[0].GetString());
        Assert.Equal("LocalNum must not exceed 30 characters.", errors.GetProperty("Details.LocalNum")[0].GetString());
        Assert.Equal("CFSNum must not exceed 30 characters.", errors.GetProperty("Details.CFSNum")[0].GetString());

        // An agency's numbering format may make a longer incident number than the page's other numbers; a report created
        // with one saves with it.
        const string longNumber = "PLANO-POLICE-INCIDENT-2026-000123";
        var longId = (await JsonAsync(await client.PostAsync("/api/v1/incidents", new { incidentNum = longNumber }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var longSave = await client.SaveAsync($"/api/v1/incidents/{longId}", new { incidentNum = longNumber, description = "Saved" });
        Assert.Equal(HttpStatusCode.OK, longSave.StatusCode);

        // The description's limit is the domain's, a refusal the incident page shows at the field.
        var number = (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString();
        var description = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = number,
            description = new string('x', 50_001),
        }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.description.length", Problem.Code(description));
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
    public async Task RoleThatHoldsWriteWithoutRead_HoldsNeither_AndItsWritesAre403()
    {
        // D34 (roadmap 1.3 PR 6): a role stored with incident.write but not incident.read (around the Roles page, which
        // refuses one) holds no incident.write until it is fixed, so its writes are refused as its reads are.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).ToArray());
        var writer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(writer);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/incidents", new { description = "write-only" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/incidents")).StatusCode);
    }

    [Fact]
    public async Task AnotherAgencysIncident_IsNotFound_NotData()
    {
        var officerA = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        var officerB = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB); // same jurisdiction
        using var clientA = await host.SignedInAsync(officerA);
        var marker = $"Agency A only {Guid.NewGuid():N}";
        var id = await CreateIncidentAsync(clientA, marker);
        using var clientB = await host.SignedInAsync(officerB);

        foreach (var response in new[]
                 {
                     await clientB.GetAsync($"/api/v1/incidents/{id}"),
                     await clientB.GetAsync($"/api/v1/incidents/{id}/narratives"),
                     await clientB.GetAsync($"/api/v1/incidents/{id}/charges"),
                     await clientB.PostAsync($"/api/v1/incidents/{id}/lock"),
                     await clientB.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum = "stolen" }),
                     await clientB.PostAsync($"/api/v1/incidents/{id}/narratives", new { title = "t", content = "c" }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain("Agency A only", problem.GetRawText());
        }

        // The search finds it for agency A, and agency B's search does not count it, let alone list it.
        var mine = await (await clientA.GetAsync($"/api/v1/incidents/search?q={Uri.EscapeDataString(marker)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(id, Assert.Single(Items(mine)).GetProperty("id").GetGuid());
        var theirs = await (await clientB.GetAsync($"/api/v1/incidents/search?q={Uri.EscapeDataString(marker)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(0, theirs.GetProperty("page").GetProperty("totalCount").GetInt32());
        Assert.Empty(Items(theirs));
    }

    [Fact]
    public async Task ALocationOutsideTheJurisdiction_IsRefusedAsAnUnknownOne_OnASaveAndANewReport()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        async Task<Guid> PlaceAsync(string street)
        {
            var made = await client.PostAsync("/api/v1/locations", new { streetNumber = "100", streetAddress = $"{street}{Guid.NewGuid():N}", city = "Plano" });
            return (await JsonAsync(made, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        }
        var own = await PlaceAsync("Own");
        var elsewhere = await PlaceAsync("Elsewhere");
        await host.MoveLocationOutOfTheJurisdictionAsync(elsewhere);

        var id = await CreateIncidentAsync(client);
        var number = (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString();
        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum = number, description = "Kept", locationId = own })).StatusCode);

        // The report's own two requests that take a place (POST /incidents takes none; accepting a suggestion: AcceptSuggestionTests).
        foreach (var save in new Func<Guid, Task<HttpResponseMessage>>[]
                 {
                     place => client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum = number, description = "Not kept", locationId = place }),
                     place => client.PostAsync("/api/v1/incidents/start", new { startKey = Guid.NewGuid(), description = "Not kept", place = new { locationId = place } }),
                 })
        {
            // Nothing in the answer tells a location of other agencies from one that does not exist.
            var refused = await Problem.ReadAsync(await save(elsewhere), HttpStatusCode.UnprocessableEntity);
            var unknown = await Problem.ReadAsync(await save(Guid.NewGuid()), HttpStatusCode.UnprocessableEntity);
            Assert.Equal("Linked location not found.", refused.GetProperty("detail").GetString());
            Assert.Equal(WithoutTrace(unknown), WithoutTrace(refused));
        }

        var kept = await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"));
        Assert.Equal((own, "Kept"), (kept.GetProperty("locationId").GetGuid(), kept.GetProperty("details").GetProperty("description").GetString()));

        static string WithoutTrace(JsonElement problem) =>
            string.Join("; ", problem.EnumerateObject().Where(p => p.Name != "traceId").Select(p => $"{p.Name}={p.Value.GetRawText()}"));
    }

    [Fact]
    public async Task Search_ReturnsPagesInTheListsShape_NewestFirst()
    {
        // An agency of its own, so the totals count only this test's incidents.
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        using var client = await host.SignedInAsync(officer);
        var marker = $"paging {Guid.NewGuid():N}";
        var created = new List<Guid>();
        for (var i = 0; i < 3; i++)
            created.Add(await CreateIncidentAsync(client, $"{marker} {i}"));
        await CreateIncidentAsync(client, "does not match");

        var first = await (await client.GetAsync($"/api/v1/incidents/search?q={Uri.EscapeDataString(marker)}&pageSize=2")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var second = await (await client.GetAsync($"/api/v1/incidents/search?q={Uri.EscapeDataString(marker)}&page=2&pageSize=2")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);

        var page = first.GetProperty("page");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, page.GetProperty("pageNumber").GetInt32());
        Assert.Equal(2, page.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, page.GetProperty("totalPages").GetInt32());
        Assert.Equal(0, first.GetProperty("hiddenArchivedCount").GetInt32());
        Assert.Equal(2, second.GetProperty("page").GetProperty("pageNumber").GetInt32());

        var ids = Items(first).Concat(Items(second)).Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(Enumerable.Reverse(created), ids);

        // No page size is the list's default page, and an empty q lists the agency's newest incidents.
        var defaults = await (await client.GetAsync($"/api/v1/incidents/search?q={Uri.EscapeDataString(marker)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(Modules.Records.Application.Common.Paging.ListPaging.DefaultPageSize, defaults.GetProperty("page").GetProperty("pageSize").GetInt32());
        foreach (var empty in new[] { "/api/v1/incidents/search", "/api/v1/incidents/search?q=", "/api/v1/incidents/search?q=%20%20" })
        {
            var all = await (await client.GetAsync(empty)).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
            Assert.Equal(4, all.GetProperty("page").GetProperty("totalCount").GetInt32());
            Assert.Equal(created[^1], Items(all).Skip(1).First().GetProperty("id").GetGuid());
        }
    }

    [Theory]
    [InlineData("pageSize=201", "PageSize")]
    [InlineData("pageSize=100000", "PageSize")]
    [InlineData("pageSize=0", "PageSize")]
    [InlineData("page=0", "PageNumber")]
    public async Task Search_WithAPageOutsideTheLimit_Is400ValidationProblem(string paging, string field)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var problem = await Problem.ReadAsync(await client.GetAsync($"/api/v1/incidents/search?q=x&{paging}"), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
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
    /// are the HTTP providers, which read the session's agency (classic B0), so nothing the Blazor providers read (the
    /// active-agency cookie, the circuit's authentication state) can choose the agency. Pages keep the Blazor providers.
    /// </summary>
    [Theory]
    [InlineData("/api/v1/incidents", typeof(global::Shared.Infrastructure.Identity.HttpTenantProvider), typeof(global::Shared.Infrastructure.Identity.HttpCurrentUserContext))]
    [InlineData("/admin/configurations", typeof(Modules.Records.UI.Services.BlazorTenantProvider), typeof(Modules.Records.UI.Services.BlazorCurrentUserContext))]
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
                     await client.GetAsync($"/api/v1/charges/in-effect?on=2024-06-15&ids={Guid.NewGuid()}"),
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
        var incidentNum = (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString();
        // A draft no one has locked may be saved without the lock, as on the page (DefaultAuthorizationPolicy).
        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum, description = "Draft" })).StatusCode);
        await host.SetIncidentStatusAsync(id, Modules.Records.Domain.Common.RecordStatus.Open);

        var problem = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum, description = "No lock" }), HttpStatusCode.Conflict);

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
        var save = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum = "26-TAKEN" }), HttpStatusCode.Conflict);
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
        Assert.Empty(Items(page));
    }

    [Fact]
    public async Task DemoVisitor_CreateQuota_AppliesThroughTheApi()
    {
        // In production a visitor account has no password: a visitor reaches the API with the cookie "Explore the live
        // demo" set. The password here only gets the test a session; the quota follows the demo principal either way.
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, demoVisitor: true);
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
                     await client.GetAsync($"/api/v1/charges/in-effect?on=2024-06-15&ids={Guid.NewGuid()}"),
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

    /// <summary>
    /// The React charge picker shows the API's order and label (write-flow audit item 6): the charges that cite a statute
    /// first, and <c>citesStatute</c> false on one that cites none, which the picker labels "no statute".
    /// </summary>
    [Fact]
    public async Task ChargeSearch_ListsTheChargesThatCiteAStatuteFirst_AndSaysWhichCiteNone()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var word = $"Qz{Guid.NewGuid():N}";
        // By name alone the charge with no statute would come first.
        var none = await host.AddChargeAsync(agency, $"{word} A without a statute");
        var cited = await host.AddCitationChargeAsync(agency, "PC", "30.02(c)(2)", $"{word} B with a statute");

        var response = await client.GetAsync($"/api/v1/charges?q={word}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var found = (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateArray()
            .Select(c => (c.GetProperty("id").GetGuid(), c.GetProperty("citesStatute").GetBoolean()))
            .ToList();
        Assert.Equal([(cited, true), (none, false)], found);
    }

    [Fact]
    public async Task ChargesInEffect_AnswersForTheAgencysChargesOnly_AndNeedsAtLeastOne()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var chargeId = await host.AddChargeAsync(ApiTestHost.AgencyA, $"In effect {Guid.NewGuid():N}");
        var otherAgencys = await host.AddChargeAsync(ApiTestHost.AgencyB, $"Elsewhere {Guid.NewGuid():N}");

        // A charge with no period is always in effect; another agency's charge is not answered for.
        var response = await client.GetAsync($"/api/v1/charges/in-effect?on=2024-06-15&ids={chargeId}&ids={otherAgencys}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateArray());
        Assert.Equal(chargeId, answer.GetProperty("chargeId").GetGuid());
        Assert.True(answer.GetProperty("inEffect").GetBoolean());

        await Problem.ReadAsync(await client.GetAsync("/api/v1/charges/in-effect?on=2024-06-15"), HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// A saved report's charge filter names its charges (roadmap 1.28, spec Review "PR 8", item 4): the agency's own, an
    /// inactive one too, as a report names them, and never another agency's.
    /// </summary>
    [Fact]
    public async Task ChargeLabels_NameTheAgencysChargesById_InactiveOnesToo_AndNeedAtLeastOne()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var word = $"Labelled {Guid.NewGuid():N}";
        var cited = await host.AddCitationChargeAsync(ApiTestHost.AgencyA, "PC", "31.03", word);
        var retired = await host.AddChargeAsync(ApiTestHost.AgencyA, $"{word} retired", active: false);
        var otherAgencys = await host.AddChargeAsync(ApiTestHost.AgencyB, $"{word} elsewhere");

        var response = await client.GetAsync($"/api/v1/charges/labels?ids={cited}&ids={retired}&ids={otherAgencys}&ids={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var labels = (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateObject()
            .ToDictionary(p => Guid.Parse(p.Name), p => p.Value.GetString());
        Assert.Equal(new Dictionary<Guid, string?> { [cited] = $"{word} (31.03)", [retired] = $"{word} retired" }, labels);

        await Problem.ReadAsync(await client.GetAsync("/api/v1/charges/labels"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ChargesInEffect_IsForbidden_ToARoleItsAgencyTookChargeReadFrom()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.ChargeRead).ToArray());
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);

        var response = await client.GetAsync($"/api/v1/charges/in-effect?on=2024-06-15&ids={Guid.NewGuid()}");
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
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

        // The search answers the list's page, and takes its term and page from the query string.
        static JsonElement Get(JsonElement paths, string path) => paths.GetProperty(path).GetProperty("get");
        static string OkSchema(JsonElement operation) =>
            operation.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetRawText();
        var search = Get(paths, "/api/v1/incidents/search");
        Assert.Equal(OkSchema(Get(paths, "/api/v1/incidents")), OkSchema(search));
        Assert.Contains("IncidentsPage", OkSchema(search));
        // Named after IncidentSearchParameters' properties, as the list's are; query string binding ignores case.
        Assert.Equal(["excludevoidedandarchived", "page", "pagesize", "q"],
            search.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()!.ToLowerInvariant()).Order());
    }

    /// <summary>The incidents on a page from the list or the search (<c>IncidentsPage</c>).</summary>
    private static IEnumerable<JsonElement> Items(JsonElement incidentsPage) =>
        incidentsPage.GetProperty("page").GetProperty("items").EnumerateArray();

    private static async Task<Guid> CreateIncidentAsync(ApiClient client, string description = "Created by a test")
    {
        var response = await client.PostAsync("/api/v1/incidents", new { description });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
    }
}
