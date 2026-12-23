using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.UI.Api.Systems;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api.Systems;

/// <summary>
/// Outside systems at the real host (roadmap 1G.0 PR 3, D25, D28, D29): a key made by an administrator, shown once, lets a
/// system ask <c>/api/v1/systems/ping</c>, and opens nothing else; a person's session opens nothing there; every refused call
/// gets one answer; the limits; the audit rows; and the two documents.
/// </summary>
public sealed class SystemsApiTests(SystemsApiHost host) : IClassFixture<SystemsApiHost>
{
    private const string Connections = "/api/v1/interfaces/connections";
    private const string Ping = "/api/v1/systems/ping";

    private static string Keys(Guid connection) => $"{Connections}/{connection}/keys";

    private static async Task<JsonElement> MakeAsync(ApiClient admin, Guid connection, string mode = "Test", params string[] networks) =>
        await JsonAsync(await admin.PostAsync(Keys(connection), new { mode, networks }), HttpStatusCode.Created);

    private static string Secret(JsonElement made) => made.GetProperty("secret").GetString()!;
    private static Guid KeyId(JsonElement made) => made.GetProperty("key").GetProperty("id").GetGuid();

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode status) =>
        Problem.Code(await Problem.ReadAsync(response, status));

    [Fact]
    public async Task A_key_is_made_shown_once_used_replaced_and_revoked()
    {
        var (admin, agency, connection) = await host.WithConnectionAsync();
        using var _ = admin;
        var from = host.NextAddress();

        var empty = await JsonAsync(await admin.GetAsync(Keys(connection)));
        Assert.True(empty.GetProperty("takesKeys").GetBoolean());
        Assert.Equal(["Test", "Live"], empty.GetProperty("canMake").EnumerateArray().Select(m => m.GetString()));

        var made = await MakeAsync(admin, connection, "Test", "127.1.0.0/16");
        var key = made.GetProperty("key");
        Assert.Equal(("Test", "Working", true), (key.GetProperty("mode").GetString(), key.GetProperty("state").GetString(), key.GetProperty("works").GetBoolean()));
        Assert.Equal(["127.1.0.0/16"], key.GetProperty("networks").EnumerateArray().Select(n => n.GetString()));
        var listed = await (await admin.GetAsync(Keys(connection))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(Secret(made)[25..], listed, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", listed, StringComparison.OrdinalIgnoreCase);

        var response = await host.CallAsync(Ping, Secret(made), from);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var answer = await JsonAsync(response);
        Assert.Equal(["keyStopsUtc", "messageTypes", "mode", "receiving", "serverTimeUtc"], answer.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("Test", true), (answer.GetProperty("mode").GetString(), answer.GetProperty("receiving").GetBoolean()));
        Assert.Equal("loopback-test-in", Assert.Single(answer.GetProperty("messageTypes").EnumerateArray()).GetProperty("key").GetString());

        var second = await JsonAsync(await admin.PostAsync($"{Keys(connection)}/{KeyId(made)}/replace", new { }));
        foreach (var working in new[] { made, second })
            Assert.Equal(HttpStatusCode.OK, (await host.CallAsync(Ping, Secret(working), from)).StatusCode);

        var revoked = await JsonAsync(await admin.PostAsync($"{Keys(connection)}/{KeyId(made)}/revoke"));
        Assert.Equal(("Revoked", "Revoked"), (revoked.GetProperty("state").GetString(), revoked.GetProperty("stateLabel").GetString()));
        Assert.Equal("key-invalid", await CodeAsync(await host.CallAsync(Ping, Secret(made), from), HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync(Ping, Secret(second), from)).StatusCode);

        // The door's rows: one for each key let in, and the refusal, in the agency's trail, with no user and never the key.
        var rows = (await host.AuthenticationRowsAsync()).Where(r => r.AgencyId == agency && r.Source == AuditSources.Interface).ToList();
        Assert.Equal([(AuthenticationActions.KeyAccepted, KeyIdentifier(made)), (AuthenticationActions.KeyAccepted, KeyIdentifier(second)), (AuthenticationActions.KeyRefused, KeyIdentifier(made))],
            rows.Select(r => (r.ActionType, JsonDocument.Parse(r.Payload).RootElement.GetProperty("KeyIdentifier").GetString()!)));
        // The key's identifier stands where a person's session does, so a search by it finds all that the key did.
        Assert.All(rows, r => Assert.Equal((null, KeyIdentifier(r), from), (r.UserId, r.SessionId, r.ClientAddress)));
        Assert.DoesNotContain(rows, r => (r.Message + r.Payload).Contains(Secret(made)[25..], StringComparison.Ordinal));
    }

    private static string KeyIdentifier(AuditLogReadModel row) => JsonDocument.Parse(row.Payload).RootElement.GetProperty("KeyIdentifier").GetString()!;
    private static string KeyIdentifier(JsonElement made) => made.GetProperty("key").GetProperty("identifier").GetString()!;

    [Fact]
    public async Task Managing_keys_takes_its_own_permission_in_the_connections_agency_and_a_valid_request()
    {
        var (admin, agency, connection) = await host.WithConnectionAsync();
        using var _ = admin;
        var made = await MakeAsync(admin, connection);
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        using var anonymous = host.NewClient();

        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync(Keys(connection))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(Keys(connection))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Keys(connection))).StatusCode);
        foreach (var (path, body) in new (string, object)[]
                 {
                     (Keys(connection), new { mode = "Live" }), ($"{Keys(connection)}/{KeyId(made)}/replace", new { }), ($"{Keys(connection)}/{KeyId(made)}/revoke", new { }),
                 })
        {
            Assert.Equal("forbidden", await CodeAsync(await auditor.PostAsync(path, body), HttpStatusCode.Forbidden));
            Assert.Equal("not-found", await CodeAsync(await outsider.PostAsync(path, body), HttpStatusCode.NotFound));
            Assert.Equal("antiforgery", await CodeAsync(await admin.SendAsync(HttpMethod.Post, path, body, withToken: false), HttpStatusCode.BadRequest));
        }
        Assert.Equal("not-found", await CodeAsync(await outsider.GetAsync(Keys(connection)), HttpStatusCode.NotFound));

        // A mode left out is a mistake, never the first of the two.
        Assert.Equal("validation", await CodeAsync(await admin.PostAsync(Keys(connection), new { }), HttpStatusCode.BadRequest));
        Assert.Equal("validation", await CodeAsync(await admin.PostAsync(Keys(connection),
            new { mode = "Live", networks = Enumerable.Range(1, 21).Select(i => $"203.0.113.{i}") }), HttpStatusCode.BadRequest));
        Assert.Equal("interface.key.networks", await CodeAsync(await admin.PostAsync(Keys(connection), new { mode = "Live", networks = new[] { "0.0.0.0/0" } }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("interface.key.exists", await CodeAsync(await admin.PostAsync(Keys(connection), new { mode = "Test" }), HttpStatusCode.UnprocessableEntity));
    }

    [Fact]
    public async Task Every_refused_call_gets_the_same_answer()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var working = Secret(await MakeAsync(admin, connection, "Test", "127.51.100.0/24"));
        var waiting = Secret(await MakeAsync(admin, connection, "Live"));
        var unknown = "ar_live_" + new string('0', 16) + "_" + new string('0', 64);

        var answers = new HashSet<string>();
        foreach (var key in new[] { null, "", "a password", unknown, waiting, working, working[..^1] + (working[^1] == '0' ? '1' : '0') })
        {
            var response = await host.CallAsync(Ping, key, host.NextAddress());
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            answers.Add(string.Join("|", body.EnumerateObject().Where(p => p.Name != "traceId").Select(p => $"{p.Name}={p.Value}")));
        }
        Assert.Contains("code=key-invalid", Assert.Single(answers), StringComparison.Ordinal);
        // The right key from the right place is let in.
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync(Ping, working, "127.51.100.77")).StatusCode);
    }

    [Fact]
    public async Task A_key_is_read_from_the_authorization_header_alone()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var key = Secret(await MakeAsync(admin, connection));
        var from = host.NextAddress();

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync($"{Ping}?key={key}&access_token={key}", null, from)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, null, from, change: r => r.Headers.Add("X-Api-Key", key))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, null, from, change: r => r.Headers.Add("Cookie", $"key={key}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, null, from,
            change: r => r.Headers.TryAddWithoutValidation("Authorization", [$"Bearer {key}", $"Bearer {key}"]))).StatusCode);
        foreach (var other in new[] { key, $"Basic {key}", $"Bearer{key}", "Bearer" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, null, host.NextAddress(),
                change: r => r.Headers.TryAddWithoutValidation("Authorization", other))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync(Ping, null, from, change: r => r.Headers.TryAddWithoutValidation("Authorization", $"bearer {key}"))).StatusCode);
    }

    /// <summary>The host's own name aside: a key that crossed the network readable is refused, and its agency is told.</summary>
    [Fact]
    public async Task A_key_is_taken_over_https_only()
    {
        var (admin, agency, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var key = Secret(await MakeAsync(admin, connection));

        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync($"https://records.example{Ping}", key, host.NextAddress())).StatusCode);
        var from = host.NextAddress();
        Assert.Equal("key-invalid", await CodeAsync(await host.CallAsync($"http://records.example{Ping}", key, from), HttpStatusCode.Unauthorized));
        var row = Assert.Single(await host.AuthenticationRowsAsync(), r => r.AgencyId == agency && r.ClientAddress == from);
        Assert.EndsWith("was refused: it did not come over HTTPS.", row.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replacing_a_key_with_a_blank_network_does_not_let_it_call_from_anywhere()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var made = await MakeAsync(admin, connection, "Test", "127.51.100.0/24");
        var replace = $"{Keys(connection)}/{KeyId(made)}/replace";

        Assert.Equal("interface.key.networks", await CodeAsync(await admin.PostAsync(replace, new { networks = new[] { " " } }), HttpStatusCode.UnprocessableEntity));
        var kept = await JsonAsync(await admin.PostAsync(replace, new { }));
        Assert.Equal(["127.51.100.0/24"], kept.GetProperty("key").GetProperty("networks").EnumerateArray().Select(n => n.GetString()));
    }

    [Fact]
    public async Task A_key_opens_no_route_but_the_systems_ones()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var key = Secret(await MakeAsync(admin, connection));
        var from = host.NextAddress();

        foreach (var path in new[]
                 {
                     "/api/v1/auth/me", "/api/v1/incidents", "/api/v1/interfaces/connections", Keys(connection), "/api/v1/audit/logs", "/api/v1/openapi.json",
                     "/api/systems/openapi.json",
                 })
        {
            var response = await host.CallAsync(path, key, from);
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound, $"{path} answered {(int)response.StatusCode} to a key.");
            Assert.DoesNotContain("key-invalid", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        var page = await host.CallAsync("/account/set-password", key, from);
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode); // To sign in, as anybody signed out.
        var photo = await host.CallAsync($"/mugshots/{Guid.NewGuid()}", key, from);
        Assert.NotEqual(HttpStatusCode.OK, photo.StatusCode);
    }

    [Fact]
    public async Task A_persons_session_opens_nothing_on_the_systems_routes_and_is_not_touched_there()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var key = Secret(await MakeAsync(admin, connection));
        var from = host.NextAddress();

        foreach (var path in new[] { Ping, "/api/v1/systems/openapi.json", "/api/v1/systems", "/API/V1/Systems/PING" })
        {
            var response = await SystemsApiHost.CallAsync(admin, path, null, from);
            Assert.Equal("key-invalid", await CodeAsync(response, HttpStatusCode.Unauthorized));
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
        // With both, the key alone says who it is: the answer is the connection's, with no antiforgery token or agency stated.
        admin.StateAgency(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, (await SystemsApiHost.CallAsync(admin, Ping, key, from)).StatusCode);
        admin.StateAgency(null);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Keys(connection))).StatusCode);
    }

    [Fact]
    public async Task An_address_that_is_no_route_asks_for_a_key_first()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var key = Secret(await MakeAsync(admin, connection));
        var from = host.NextAddress();

        foreach (var (path, method) in new[] { ("/api/v1/systems/inbound/none", HttpMethod.Post), ("/api/v1/systems", HttpMethod.Get), ("/api/v1/systems/ping/more", HttpMethod.Get) })
        {
            Assert.Equal("key-invalid", await CodeAsync(await host.CallAsync(path, null, from, method), HttpStatusCode.Unauthorized));
            Assert.Equal("not-found", await CodeAsync(await host.CallAsync(path, key, from, method), HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public async Task Refused_calls_are_limited_by_address_and_a_good_key_there_is_not()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var key = Secret(await MakeAsync(admin, connection));
        var from = host.NextAddress();

        for (var i = 0; i < SystemsApiHost.RefusedPerMinute; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, "not a key", from)).StatusCode);
        var limited = await host.CallAsync(Ping, "not a key", from);
        Assert.Equal("rate-limited", await CodeAsync(limited, HttpStatusCode.TooManyRequests));
        Assert.InRange(limited.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));

        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync(Ping, key, from)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, "not a key", host.NextAddress())).StatusCode);
    }

    [Fact]
    public async Task A_keys_calls_are_limited_and_another_keys_are_not()
    {
        var (admin, agency, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var made = await MakeAsync(admin, connection);
        var key = Secret(made);
        var other = Secret(await MakeAsync(admin, await SystemsApiHost.ConnectionAsync(admin)));
        var from = host.NextAddress();

        // Two windows at most can begin during the calls, so more than two windows' worth is always limited.
        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 2 * SystemsApiHost.RequestsPerMinute + 1; i++)
            answers.Add(await host.CallAsync(Ping, key, from));

        var limited = answers.First(a => a.StatusCode != HttpStatusCode.OK);
        Assert.Equal("rate-limited", await CodeAsync(limited, HttpStatusCode.TooManyRequests));
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync(Ping, other, host.NextAddress())).StatusCode);

        // The agency can see that its system was turned away; those calls do not use up the address's refusals.
        var row = (await host.AuthenticationRowsAsync()).First(r => r.AgencyId == agency && r.ActionType == AuthenticationActions.KeyRefused);
        Assert.Equal((KeyIdentifier(made), from, $"An outside system's call with key {KeyIdentifier(made)} was refused: the key made more calls in a minute than one key may."),
            (row.SessionId, row.ClientAddress, row.Message));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, "not a key", from)).StatusCode);
    }

    [Fact]
    public async Task A_paused_connection_answers_that_it_takes_no_messages_now()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var live = Secret(await MakeAsync(admin, connection, "Live"));
        var from = host.NextAddress();
        await ActAsync("activate");
        Assert.True((await JsonAsync(await host.CallAsync(Ping, live, from))).GetProperty("receiving").GetBoolean());

        await ActAsync("pause");
        var paused = await JsonAsync(await host.CallAsync(Ping, live, from));
        Assert.Equal(("Live", false), (paused.GetProperty("mode").GetString(), paused.GetProperty("receiving").GetBoolean()));

        await ActAsync("retire");
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync(Ping, live, from)).StatusCode);

        async Task ActAsync(string act)
        {
            var version = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}"))).GetProperty("version").GetInt64();
            await JsonAsync(await admin.PostAsync($"{Connections}/{connection}/{act}", new { expectedVersion = version }));
        }
    }

    [Fact]
    public async Task The_systems_routes_have_a_document_of_their_own_for_whoever_holds_a_key()
    {
        var (admin, _, connection) = await host.WithConnectionAsync();
        using var __ = admin;
        var key = Secret(await MakeAsync(admin, connection));

        var app = await JsonAsync(await admin.GetAsync("/api/v1/openapi.json"));
        Assert.DoesNotContain(app.GetProperty("paths").EnumerateObject(), p => p.Name.StartsWith("/api/v1/systems", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("InterfacePingDto", app.GetRawText(), StringComparison.Ordinal);

        var systems = await JsonAsync(await host.CallAsync("/api/v1/systems/openapi.json", key, host.NextAddress()));
        Assert.Equal(["/api/v1/systems/ping", "/api/v1/systems/messages/{type}", "/api/v1/systems/messages/{id}"],
            systems.GetProperty("paths").EnumerateObject().Select(p => p.Name));
        var scheme = Assert.Single(systems.GetProperty("components").GetProperty("securitySchemes").EnumerateObject());
        Assert.Equal("bearer", scheme.Value.GetProperty("scheme").GetString());
        Assert.Equal(scheme.Name, Assert.Single(Assert.Single(systems.GetProperty("security").EnumerateArray()).EnumerateObject()).Name);
    }

    [Fact]
    public async Task A_systems_scope_works_in_its_keys_agency_and_before_its_key_in_none()
    {
        var (admin, agency, connection) = await host.WithConnectionAsync();
        using var _ = admin;
        var (other, _, _) = await host.WithConnectionAsync();
        other.Dispose();
        var accessor = host.Services.GetRequiredService<IHttpContextAccessor>();
        var http = new DefaultHttpContext { Request = { Path = "/api/v1/systems/ping" } };
        accessor.HttpContext = http;
        try
        {
            // Neither everything, as work with no user reads, nor an empty list that a handler could take for the truth.
            await Assert.ThrowsAsync<InvalidOperationException>(ConnectionsSeenAsync);
            http.Features.Set(new InterfaceCall(ApiTestHost.JurisdictionId, agency, connection, Guid.NewGuid(), "00000000000000aa", InterfaceKeyMode.Test, DateTime.UtcNow));
            Assert.Equal([connection], await ConnectionsSeenAsync());

            using var scope = host.Services.CreateScope();
            var tenant = Assert.IsType<SystemsTenantProvider>(scope.ServiceProvider.GetRequiredService<ITenantProvider>());
            Assert.Equal((ApiTestHost.JurisdictionId, agency), (tenant.GetJurisdictionId(), tenant.GetAgencyId()));
            Assert.Throws<InvalidOperationException>(() => tenant.GetUserId());
            Assert.Throws<InvalidOperationException>(() => tenant.SetJurisdictionId(Guid.NewGuid()));
            Assert.IsType<SystemsCurrentUserContext>(scope.ServiceProvider.GetRequiredService<ICurrentUserContext>());
            Assert.Equal(AuditSources.Interface, scope.ServiceProvider.GetRequiredService<IAuditOrigin>().Source);

            // The call's feature means nothing on another route.
            http.Request.Path = "/api/v1/incidents";
            using var elsewhere = host.Services.CreateScope();
            Assert.Null(elsewhere.ServiceProvider.GetRequiredService<IInterfaceCaller>().Call);
        }
        finally
        {
            accessor.HttpContext = null;
        }

        async Task<List<Guid>> ConnectionsSeenAsync()
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.InterfaceConnections.Select(c => c.Id).ToListAsync();
        }
    }
}
