using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.UI.Api.Systems;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Interfaces.Keys;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;
using static Modules.Records.UI.Tests.Api.Systems.SystemsMessageHost;

namespace Modules.Records.UI.Tests.Api.Systems;

/// <summary>
/// A system hands its messages in at the real host (roadmap 1G.0 PR 11, D8, D25, D28, D33): a dispatch system connected by our
/// contract alone, from its first test call to live updates; what is refused and with which code; a repeat, and an identifier
/// used twice; what a system learns of its own messages and of nobody else's; the audit rows; the limits; and that no call of
/// one is ever redirected or taken over plain http://.
/// </summary>
public sealed class SystemsMessageTests(SystemsMessageHost host) : IClassFixture<SystemsMessageHost>
{
    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode status) =>
        Problem.Code(await Problem.ReadAsync(response, status));

    private static string Call(string number, int sequence, string type = "THEFT", string? address = "1200 EXAMPLE AVE") => JsonSerializer.Serialize(
        new Dictionary<string, object?>
        {
            ["call-number"] = number, ["update-sequence"] = sequence, ["received-at"] = "2026-12-01T20:41:55-06:00", ["type-received"] = type,
            ["address"] = address, ["officers"] = "4471, 4480", ["primary-officer"] = "4471", ["remarks"] = "VELLICHOR",
        });

    private async Task<(string Status, JsonElement Message)> StatusAsync(string key, Guid id)
    {
        var message = await JsonAsync(await host.CallAsync($"/api/v1/systems/messages/{id}", key, host.NextAddress()));
        return (message.GetProperty("status").GetString()!, message);
    }

    private async Task<Guid> HandedInAsync(string key, string body, string? sourceId = null, HttpStatusCode expected = HttpStatusCode.Accepted) =>
        (await JsonAsync(await host.HandInAsync(key, Json(body), sourceId), expected)).GetProperty("id").GetGuid();

    [Fact]
    public async Task A_dispatch_system_is_connected_by_our_contract_tested_and_its_calls_and_updates_arrive()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var connection = await host.DispatchAsync(admin);
        var testKey = await KeyAsync(admin, connection, "Test");

        // In test, the contract's own example, as JSON and as XML: read, checked, and in no list.
        var accepted = await host.HandInAsync(testKey, Json(SystemsContract.ExampleJson().ToJsonString()), "t-1");
        var receipt = await JsonAsync(accepted, HttpStatusCode.Accepted);
        var first = receipt.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/systems/messages/{first}", accepted.Headers.Location?.OriginalString);
        Assert.Equal(("call-for-service", 1, "Test", false), (receipt.GetProperty("messageType").GetString(), receipt.GetProperty("messageTypeVersion").GetInt32(),
            receipt.GetProperty("mode").GetString(), receipt.GetProperty("alreadyReceived").GetBoolean()));
        var second = (await JsonAsync(await host.HandInAsync(testKey, Body(SystemsContract.ExampleXml(), "application/xml")), HttpStatusCode.Accepted)).GetProperty("id").GetGuid();
        Assert.Equal("Waiting", (await StatusAsync(testKey, first)).Status);
        await host.ProcessInterfaceMessagesAsync();
        Assert.Equal("Tested", (await StatusAsync(testKey, first)).Status);
        Assert.Equal("Tested", (await StatusAsync(testKey, second)).Status);
        Assert.Equal(0, (await JsonAsync(await admin.GetAsync("/api/v1/calls"))).GetProperty("totalCount").GetInt32());

        // Live, with a key of its own: the test one stops with the test.
        var key = await KeyAsync(admin, connection, "Live");
        Assert.Equal("key-invalid", await CodeAsync(await host.HandInAsync(key, Json(Call("26-1", 1))), HttpStatusCode.Unauthorized));
        await host.GoLiveAsync(admin, agency, connection);
        Assert.Equal("key-invalid", await CodeAsync(await host.HandInAsync(testKey, Json(Call("26-1", 1))), HttpStatusCode.Unauthorized));

        // The same message twice is one call.
        var call = await HandedInAsync(key, Call("26-1", 2), "m-1");
        var again = await JsonAsync(await host.HandInAsync(key, Json(Call("26-1", 2)), "m-1"));
        Assert.Equal((call, true), (again.GetProperty("id").GetGuid(), again.GetProperty("alreadyReceived").GetBoolean()));
        await host.ProcessInterfaceMessagesAsync();
        Assert.Equal("Stored", (await StatusAsync(key, call)).Status);
        Assert.Equal("1200 EXAMPLE AVE", await AddressAsync());

        // An update of it is a message of its own; an older one, and the same again with no identifier, change nothing.
        var update = await HandedInAsync(key, Call("26-1", 4, address: "1300 EXAMPLE AVE"), "m-2");
        await host.ProcessInterfaceMessagesAsync();
        var older = await HandedInAsync(key, Call("26-1", 3, address: "9 OLD RD"), "m-3");
        var unnamed = await HandedInAsync(key, Call("26-2", 1));
        var repeated = await HandedInAsync(key, Call("26-2", 1));
        await host.ProcessInterfaceMessagesAsync();
        Assert.Equal(["Stored", "Superseded", "Stored", "Duplicate"], new[]
        {
            (await StatusAsync(key, update)).Status, (await StatusAsync(key, older)).Status, (await StatusAsync(key, unnamed)).Status, (await StatusAsync(key, repeated)).Status,
        });
        Assert.Equal("1300 EXAMPLE AVE", await AddressAsync());

        // A revoked key is refused at once.
        var made = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/keys"))).GetProperty("keys").EnumerateArray()
            .Single(k => k.GetProperty("works").GetBoolean()).GetProperty("id").GetGuid();
        await JsonAsync(await admin.PostAsync($"{Connections}/{connection}/keys/{made}/revoke"));
        Assert.Equal("key-invalid", await CodeAsync(await host.HandInAsync(key, Json(Call("26-3", 1))), HttpStatusCode.Unauthorized));

        async Task<string?> AddressAsync() => (await JsonAsync(await admin.GetAsync("/api/v1/calls"))).GetProperty("items").EnumerateArray()
            .Single(c => c.GetProperty("callNumber").GetString() == "26-1").GetProperty("address").GetString();
    }

    /// <summary>A jail calls back with a key of a connection that we send on (PR 13b). It is told whether its message was good, and never whether the arrest is there.</summary>
    [Fact]
    public async Task A_jail_hands_in_a_custody_status_and_is_told_to_send_again_what_could_not_be_used()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var connection = (await JsonAsync(await admin.PostAsync(Connections, new { connectorKey = "jail-https", name = $"Jail {Guid.NewGuid():N}"[..20] }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await MoveAsync(admin, connection, "start-testing");
        var key = await KeyAsync(admin, connection, "Test");
        var declared = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}"))).GetProperty("connector");
        Assert.Equal((true, false), (declared.GetProperty("takesKeys").GetBoolean(), declared.GetProperty("needsKey").GetBoolean()));

        const string custody = "/api/v1/systems/messages/custody-status";
        async Task<Guid> SendsAsync(HttpContent body) => (await JsonAsync(await host.HandInAsync(key, body, path: custody), HttpStatusCode.Accepted)).GetProperty("id").GetGuid();
        var json = await SendsAsync(Json(SystemsContract.CustodyExampleJson().ToJsonString()));
        var xml = await SendsAsync(Body(SystemsContract.CustodyExampleXml(), "application/xml"));
        var bad = await SendsAsync(Json("""{"record":"Arrest:5d2c9a1077f44a0e9b432f1f6b1e0c33","as-of":"2026-12-01T23:05:00-06:00","status":"gone home"}"""));
        await host.ProcessInterfaceMessagesAsync();

        Assert.Equal(("Tested", "Tested", "Held"), ((await StatusAsync(key, json)).Status, (await StatusAsync(key, xml)).Status, (await StatusAsync(key, bad)).Status));
        var held = await JsonAsync(await host.CallAsync($"/api/v1/systems/messages/{bad}", key, host.NextAddress()));
        Assert.Equal(("ValueNotRead", true), (held.GetProperty("problem").GetString(), held.GetProperty("sendAgain").GetBoolean()));
        // What an arrest is sent with is ours to send, and never a jail's.
        Assert.Equal("message-type-not-allowed", await CodeAsync(await host.HandInAsync(key, Json("{}"), path: "/api/v1/systems/messages/arrest-for-booking"), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task A_held_message_tells_its_sender_what_to_mend_in_fixed_words_and_nothing_of_the_agency()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var connection = await host.DispatchAsync(admin);
        var key = await KeyAsync(admin, connection, "Test");
        var sent = new[]
        {
            ("Unreadable", true, "call-number=26-1"),
            ("Unreadable", true, "[" + Call("26-1", 1) + "," + Call("26-2", 1) + "]"),
            ("RequiredFieldMissing", true, Call("", 1)),
            ("ValueNotRead", true, Call("26-1", 1).Replace("2026-12-01T20:41:55-06:00", "yesterday")),
            ("UnmatchedCode", false, Call("26-1", 1, type: "ZEBRA")),
        };
        var ids = new List<Guid>();
        foreach (var (_, _, body) in sent)
            ids.Add(await HandedInAsync(key, body));

        await host.ProcessInterfaceMessagesAsync();

        for (var i = 0; i < sent.Length; i++)
        {
            var (status, message) = await StatusAsync(key, ids[i]);
            Assert.Equal(("Held", sent[i].Item1, sent[i].Item2),
                (status, message.GetProperty("problem").GetString(), message.GetProperty("sendAgain").GetBoolean()));
            Assert.Equal(["detail", "id", "messageType", "messageTypeVersion", "mode", "problem", "processedUtc", "receivedUtc", "sendAgain", "status"],
                message.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            foreach (var secret in new[] { "ZEBRA", "yesterday", "call-type", "VELLICHOR", "mapping", "crosswalk" })
                Assert.DoesNotContain(secret, message.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task What_the_connection_does_not_take_is_refused_and_stored_nowhere()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var connection = await host.DispatchAsync(admin);
        var key = await KeyAsync(admin, connection, "Live");
        await host.GoLiveAsync(admin, agency, connection);
        var good = Call("26-1", 1);

        // The message's type, whatever the key's own connection takes elsewhere.
        foreach (var type in new[] { "loopback-test-in", "CALL-FOR-SERVICE", "arrest-for-booking", new string('x', 300) })
            Assert.Equal("message-type-not-allowed", await CodeAsync(await host.HandInAsync(key, Json(good), path: $"/api/v1/systems/messages/{type}"), HttpStatusCode.Forbidden));
        // Its form.
        foreach (var contentType in new[] { "text/csv", "text/plain", "application/octet-stream", "application/json; charset=utf-16" })
            Assert.Equal("unsupported-media-type", await CodeAsync(await host.HandInAsync(key, Body(good, contentType)), HttpStatusCode.UnsupportedMediaType));
        var zipped = Json(good);
        zipped.Headers.ContentEncoding.Add("gzip");
        Assert.Equal("unsupported-media-type", await CodeAsync(await host.HandInAsync(key, zipped), HttpStatusCode.UnsupportedMediaType));
        // Its size, said and unsaid; one byte less is taken.
        var most = ReceiveInterfaceMessageCommand.MaxContentBytes;
        Assert.Equal("message-too-large", await CodeAsync(await host.HandInAsync(key, Json(new string(' ', most + 1))), HttpStatusCode.RequestEntityTooLarge));
        Assert.Equal("message-too-large", await CodeAsync(await host.HandInAsync(key, new Unsized(new string(' ', most + 1))), HttpStatusCode.RequestEntityTooLarge));
        await HandedInAsync(key, good + new string(' ', most - good.Length));
        Assert.Equal("interface.message.content", await CodeAsync(await host.HandInAsync(key, Json("")), HttpStatusCode.UnprocessableEntity));
        // Its identifier.
        Assert.Equal("interface.message.source-id", await CodeAsync(await host.HandInAsync(key, Json(good), new string('7', 201)), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("bad-request", await CodeAsync(await host.CallAsync(CallsForService, key, host.NextAddress(), HttpMethod.Post, r =>
        {
            r.Content = Json(good);
            r.Headers.TryAddWithoutValidation("Idempotency-Key", ["m-1", "m-2"]);
        }), HttpStatusCode.BadRequest));
        // Its time: a body that stops coming gives its place back.
        Assert.Equal("message-timeout", await CodeAsync(await host.HandInAsync(key, new Stalled()), HttpStatusCode.RequestTimeout));
        // No key, and a person's session.
        Assert.Equal("key-invalid", await CodeAsync(await host.HandInAsync(null, Json(good)), HttpStatusCode.Unauthorized));
        Assert.Equal("key-invalid", await CodeAsync(await admin.PostAsync(CallsForService, new { }), HttpStatusCode.Unauthorized));

        await MoveAsync(admin, connection, "pause");
        Assert.Equal("connection-paused", await CodeAsync(await host.HandInAsync(key, Json(good), "m-9"), HttpStatusCode.Forbidden));

        // Only the one of the largest size was stored; each refusal the pipeline made is in the agency's trail, with no content.
        var rows = await host.RequestRowsAsync(agency);
        Assert.Single(rows, r => r.Outcome == AuditOutcomes.Succeeded);
        Assert.Contains(rows, r => r.Outcome == AuditOutcomes.Rejected && r.Payload.Contains("connection-paused", StringComparison.Ordinal));
        Assert.All(rows, r => Assert.DoesNotContain("VELLICHOR", r.Message + r.Payload, StringComparison.Ordinal));
        // A refused one names no message, so its connection is all that says where it came in (D33).
        Assert.All(rows, r => Assert.Equal(connection, ConnectionOf(r)));
    }

    private static Guid ConnectionOf(AuditLogReadModel row) => JsonDocument.Parse(row.Payload).RootElement.GetProperty("ConnectionId").GetGuid();

    [Fact]
    public async Task An_identifier_used_for_another_message_is_refused_so_that_no_update_is_lost()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var key = await KeyAsync(admin, await host.DispatchAsync(admin), "Test");
        var first = await HandedInAsync(key, Call("26-1", 1), "26-1");

        var problem = await Problem.ReadAsync(await host.HandInAsync(key, Json(Call("26-1", 2)), "26-1"), HttpStatusCode.Conflict);

        Assert.Equal("message-id-reused", Problem.Code(problem));
        Assert.Equal(first, problem.GetProperty("messageId").GetGuid());
    }

    [Fact]
    public async Task A_system_learns_of_its_own_messages_alone()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var connection = await host.DispatchAsync(admin);
        var testKey = await KeyAsync(admin, connection, "Test");
        var tested = await HandedInAsync(testKey, Call("26-1", 1), "same");
        var liveKey = await KeyAsync(admin, connection, "Live");
        var sisterKey = await KeyAsync(admin, await host.DispatchAsync(admin), "Test");
        var otherKey = await KeyAsync(elsewhere, await host.DispatchAsync(elsewhere), "Test");

        // The agency's other connection, another agency's, and nobody at all: not found, as an id that never was.
        foreach (var (asker, id) in new[] { (sisterKey, tested), (otherKey, tested), (testKey, Guid.NewGuid()) })
            Assert.Equal("not-found", await CodeAsync(await host.CallAsync($"/api/v1/systems/messages/{id}", asker, host.NextAddress()), HttpStatusCode.NotFound));
        // Nor do they share identifiers: the same one is a new message on each.
        Assert.NotEqual(tested, await HandedInAsync(sisterKey, Call("26-1", 9), "same"));
        Assert.NotEqual(tested, await HandedInAsync(otherKey, Call("26-1", 9), "same"));
        // The live key reads no test message.
        await host.GoLiveAsync(admin, agency, connection);
        Assert.Equal("not-found", await CodeAsync(await host.CallAsync($"/api/v1/systems/messages/{tested}", liveKey, host.NextAddress()), HttpStatusCode.NotFound));
        // A person's own routes are no more open to a key than before, and a person reads the message where they always did.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.CallAsync($"/api/v1/interfaces/messages/{tested}", liveKey, host.NextAddress())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/interfaces/messages/{tested}")).StatusCode);

        // Each key's miss is a row of the asker's agency; a system reading of its own message writes none.
        await StatusAsync(sisterKey, await HandedInAsync(sisterKey, Call("26-7", 1)));
        var misses = (await host.RequestRowsAsync(agency)).Where(r => r.RequestName == "GetReceivedMessageStatusQuery").ToList();
        Assert.Equal(3, misses.Count);
        Assert.All(misses, r => Assert.Equal((AuditOutcomes.NotFound, (Guid?)null), (r.Outcome, r.UserId)));
    }

    [Fact]
    public async Task Each_message_received_is_one_access_row_naming_the_key_and_the_message_and_nobody()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var connection = await host.DispatchAsync(admin);
        var key = await KeyAsync(admin, connection, "Test");
        var id = await HandedInAsync(key, Call("26-1", 1), "SOURCE-778899");
        await HandedInAsync(key, Call("26-1", 1), "SOURCE-778899", HttpStatusCode.OK);

        var rows = await host.RequestRowsAsync(agency);

        Assert.Equal(2, rows.Count); // a repeat is received, and answered, too
        foreach (var row in rows)
        {
            Assert.Equal((AuditSources.Interface, null, key.Split('_')[2][..16], AuditOutcomes.Succeeded), (row.Source, row.UserId, row.SessionId, row.Outcome));
            Assert.Equal((AuditSubjects.InterfaceMessage, id), (row.RecordType, row.AggregateId));
            Assert.Equal("Received a message from an outside system (ReceiveInterfaceMessage).", row.Message);
            Assert.NotNull(row.ClientAddress);
            Assert.Equal(connection, ConnectionOf(row));
            var rest = row.Message + row.Payload.Replace(connection.ToString(), "", StringComparison.Ordinal); // its digits are no call's number
            foreach (var secret in new[] { "SOURCE-778899", "26-1", "VELLICHOR", key[25..] })
                Assert.DoesNotContain(secret, rest, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// What a jail says is of an arrest it was sent, and counted beside what was sent it can tell of a line that is kept from the reader for a court
    /// order: so its calls are in the audit log for who carries such orders out and reads their register, and for nobody else.
    /// </summary>
    [Fact]
    public async Task A_jails_calls_are_left_out_of_the_audit_log_for_who_is_not_told_of_court_orders()
    {
        const string custody = "/api/v1/systems/messages/custody-status";
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        // No default role is told of court orders and reads the log: somebody of the records unit who audits is.
        var records = await host.CreateUserAsync(RoleNames.Records, agency);
        await UseAsync(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(records.UserId.ToString()))!, RoleNames.Auditor)).Succeeded);
        });
        using var told = await host.SignedInAsync(records);

        var jail = (await JsonAsync(await admin.PostAsync(Connections, new { connectorKey = "jail-https", name = $"Jail {Guid.NewGuid():N}"[..20] }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await MoveAsync(admin, jail, "start-testing");
        var testKey = await KeyAsync(admin, jail, "Test");
        var good = SystemsContract.CustodyExampleJson().ToJsonString();
        async Task<Guid> SendsAsync(string key, string body) =>
            (await JsonAsync(await host.HandInAsync(key, Json(body), path: custody), HttpStatusCode.Accepted)).GetProperty("id").GetGuid();
        var tested = await SendsAsync(testKey, good);
        var key = await KeyAsync(admin, jail, "Live");
        await LiveAsync(jail);

        var (used, held) = (await SendsAsync(key, good), await SendsAsync(key, """{"record":"Arrest:5d2c9a1077f44a0e9b432f1f6b1e0c33","as-of":"2026-12-01T23:05:00-06:00","status":"gone home"}"""));
        Assert.Equal(HttpStatusCode.Forbidden, (await host.HandInAsync(key, Json("{}"), path: "/api/v1/systems/messages/arrest-for-booking")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.CallAsync($"/api/v1/systems/messages/{Guid.NewGuid()}", key, host.NextAddress())).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.HandInAsync(key, Json(""), path: custody)).StatusCode);

        // A dispatch system's are about nothing of ours, refused ones too.
        var dispatch = await host.DispatchAsync(admin);
        await host.GoLiveAsync(admin, agency, dispatch);
        var dispatchKey = await KeyAsync(admin, dispatch, "Live");
        var call = await HandedInAsync(dispatchKey, Call("26-7", 1));
        Assert.Equal(HttpStatusCode.Forbidden, (await host.HandInAsync(dispatchKey, Json(good), path: custody)).StatusCode);

        async Task<List<(Guid Id, Guid Record, string? Session, string Outcome, string Category)>> LogAsync(ApiClient client) =>
            [.. (await JsonAsync(await client.PostAsync("/api/v1/audit/entries/search", new { source = AuditSources.Interface, pageSize = 200 }))).GetProperty("items").EnumerateArray()
                .Select(i => (i.GetProperty("id").GetGuid(), i.GetProperty("aggregateId").GetGuid(), i.GetProperty("sessionId").GetString(), i.GetProperty("outcome").GetString()!, i.GetProperty("category").GetString()!))];
        static string IdOf(string secret) => secret.Split('_')[2][..16];

        // Before the worker has read it, and after.
        foreach (var read in new[] { false, true })
        {
            if (read)
                await host.ProcessInterfaceMessagesAsync();
            var (all, some) = (await LogAsync(told), await LogAsync(admin));
            Assert.Superset(new HashSet<Guid> { tested, used, held, call }, all.Select(r => r.Record).ToHashSet());
            // Refused: a type it does not take, a message that is not there, and a custody status with nothing in it.
            Assert.Equal(3, all.Count(r => r.Session == IdOf(key) && r.Outcome != AuditOutcomes.Succeeded));

            var ofJail = some.Where(r => r.Session == IdOf(key) && r.Category != AuditCategories.Authentication).ToList();
            // What waits for a person is told to all, as on the messages page.
            Assert.Equal(read ? [held] : [], ofJail.Where(r => r.Outcome == AuditOutcomes.Succeeded).Select(r => r.Record));
            // And what may say that its key is misused, which counts no arrest; not that a custody status was refused.
            Assert.Equal([AuditOutcomes.NotFound, AuditOutcomes.Rejected], ofJail.Select(r => r.Outcome).Where(o => o != AuditOutcomes.Succeeded).Order());
            var kept = all.Where(r => r.Session == IdOf(key) && r.Category != AuditCategories.Authentication && ofJail.All(told => told.Id != r.Id)).ToList();
            Assert.Equal(read ? 2 : 3, kept.Count);
            Assert.Equal(all.Except(kept).Order(), some.Order());
            Assert.Contains(some, r => r.Session == IdOf(key) && r.Category == AuditCategories.Authentication); // that the key works
            Assert.Contains(some, r => r.Record == tested);
            Assert.Contains(some, r => r.Session == IdOf(dispatchKey) && r.Outcome != AuditOutcomes.Succeeded);
        }

        // Nor who looked at it since, which says that there is one.
        await JsonAsync(await told.GetAsync($"/api/v1/interfaces/messages/{used}"));
        async Task<bool> ViewedAsync(ApiClient client) =>
            (await JsonAsync(await client.PostAsync("/api/v1/audit/entries/search", new { userId = records.UserId, pageSize = 200 }))).GetProperty("items").EnumerateArray()
                .Any(i => i.GetProperty("aggregateId").GetGuid() == used);
        Assert.Equal((true, false), (await ViewedAsync(told), await ViewedAsync(admin)));
    }

    private async Task UseAsync(Func<IServiceProvider, Task> use)
    {
        using var scope = host.Services.CreateScope();
        await use(scope.ServiceProvider);
    }

    /// <summary>Live as its row says it: the agreement, address and secret that a jail's connection needs first have tests of their own.</summary>
    private Task LiveAsync(Guid connection) => UseAsync(async services => Assert.Equal(1, await services.GetRequiredService<AppDbContext>()
        .InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection)
        .ExecuteUpdateAsync(set => set.SetProperty(c => c.Status, InterfaceConnectionStatus.Live))));

    [Fact]
    public async Task A_key_has_only_so_many_calls_under_way_at_once()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var connection = await SystemsApiHost.ConnectionAsync(admin);
        var key = await KeyAsync(admin, connection, "Test");
        var other = await KeyAsync(admin, await SystemsApiHost.ConnectionAsync(admin), "Test");
        var keyId = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/keys"))).GetProperty("keys")[0].GetProperty("id").GetGuid();
        var http = new DefaultHttpContext { RequestServices = host.Services };
        http.Features.Set(new InterfaceCall(ApiTestHost.JurisdictionId, agency, connection, keyId, "0", InterfaceKeyMode.Test, DateTime.UtcNow));
        var limiter = host.Services.GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter!;

        var underWay = Enumerable.Range(0, 10).Select(_ => limiter.AttemptAcquire(http)).ToList();
        Assert.All(underWay, lease => Assert.True(lease.IsAcquired));
        var refused = await host.CallAsync("/api/v1/systems/ping", key, host.NextAddress());

        Assert.Equal("rate-limited", await CodeAsync(refused, HttpStatusCode.TooManyRequests));
        Assert.Equal(TimeSpan.FromSeconds(1), refused.Headers.RetryAfter?.Delta);
        var row = Assert.Single(await host.AuthenticationRowsAsync(), r => r.AgencyId == agency && r.ActionType == AuthenticationActions.KeyRefused);
        Assert.EndsWith("was refused: the key had as many calls under way as one key may.", row.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync("/api/v1/systems/ping", other, host.NextAddress())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Connections)).StatusCode);
        foreach (var lease in underWay)
            lease.Dispose();
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync("/api/v1/systems/ping", key, host.NextAddress())).StatusCode);
    }

    /// <summary>Calls a minute do not bound what is stored on the disk that every agency's records are on.</summary>
    [Fact]
    public async Task A_connection_hands_in_a_days_worth_and_no_more()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        const string practice = "/api/v1/systems/messages/loopback-test-in";
        var connection = await SystemsApiHost.ConnectionAsync(admin);
        var key = await KeyAsync(admin, connection, "Test");
        var largest = new string('a', ReceiveInterfaceMessageCommand.MaxContentBytes - InterfaceMessageVolume.RowBytes); // a megabyte with its rows
        for (var i = 0; i < SystemsMessageHost.MegabytesPerDay; i++)
            Assert.Equal(HttpStatusCode.Accepted, (await host.HandInAsync(key, Json(largest), path: practice)).StatusCode);

        var refused = await host.HandInAsync(key, Json(largest), path: practice);

        Assert.Equal("rate-limited", await CodeAsync(refused, HttpStatusCode.TooManyRequests));
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.FromMinutes(1), $"Retry-After was {refused.Headers.RetryAfter}.");
        Assert.Equal(SystemsMessageHost.MegabytesPerDay, (await host.RequestRowsAsync(agency)).Count);
        Assert.Contains(await host.AuthenticationRowsAsync(), r => r.AgencyId == agency
            && r.Message.EndsWith("was refused: its system handed in more in a day than one connection's may.", StringComparison.Ordinal));
        // What became of the ones handed in can still be asked, and another connection has a day's worth of its own.
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync("/api/v1/systems/ping", key, host.NextAddress())).StatusCode);
        var other = await KeyAsync(admin, await SystemsApiHost.ConnectionAsync(admin), "Test");
        Assert.Equal(HttpStatusCode.Accepted, (await host.HandInAsync(other, Json(largest), path: practice)).StatusCode);
    }

    [Fact]
    public async Task A_systems_call_is_never_redirected_and_plain_http_only_from_the_machine_itself()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var key = await KeyAsync(admin, await host.DispatchAsync(admin), "Test");
        const string ping = "/api/v1/systems/ping";

        // A page is sent on to https:// and from www; a system's call is answered where it came, so its key is sent nowhere else.
        Assert.Equal(HttpStatusCode.TemporaryRedirect, (await host.CallAsync("http://records.example/health", null, host.NextOutsideAddress())).StatusCode);
        Assert.Equal(HttpStatusCode.MovedPermanently, (await host.CallAsync("https://www.authorityrecords.dev/health", null, host.NextOutsideAddress())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync($"https://www.authorityrecords.dev{ping}", key, host.NextOutsideAddress())).StatusCode);

        // The name asked for is the caller's own word: from anywhere else, localhost over http:// is refused too.
        Assert.Equal(HttpStatusCode.OK, (await host.CallAsync($"http://127.0.0.1{ping}", key, "127.0.0.1")).StatusCode);
        foreach (var (address, from) in new[]
                 {
                     ("http://records.example", host.NextOutsideAddress()), ("http://localhost", host.NextOutsideAddress()), ("http://127.0.0.1", host.NextOutsideAddress()),
                     ("http://records.example", "127.0.0.1"),
                 })
            Assert.Equal("key-invalid", await CodeAsync(await host.CallAsync($"{address}{ping}", key, from), HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task The_document_publishes_the_call_contract_from_the_message_types_own_fields()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var key = await KeyAsync(admin, await SystemsApiHost.ConnectionAsync(admin), "Test");

        var document = await JsonAsync(await host.CallAsync("/api/v1/systems/openapi.json", key, host.NextAddress()));

        var schema = document.GetProperty("components").GetProperty("schemas").GetProperty(SystemsContract.CallSchema);
        var fields = InterfaceMessageTypes.CallForService.Fields.Where(f => !f.CrosswalkOnly).ToList();
        Assert.Equal(fields.Select(f => f.Key).Concat(["primary-unit", "primary-officer"]), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal(fields.Where(f => f.Required).Select(f => f.Key).Order(StringComparer.Ordinal),
            schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(CallForService.AddressMaxLength, schema.GetProperty("properties").GetProperty("address").GetProperty("maxLength").GetInt32());
        var body = document.GetProperty("paths").GetProperty("/api/v1/systems/messages/{type}").GetProperty("post").GetProperty("requestBody").GetProperty("content");
        Assert.Equal([SystemsContract.CallSchema, SystemsContract.CustodySchema],
            body.GetProperty("application/json").GetProperty("schema").GetProperty("anyOf").EnumerateArray().Select(s => s.GetProperty("$ref").GetString()!.Split('/')[^1]));
        var examples = body.GetProperty("application/json").GetProperty("examples");
        Assert.Equal("26-104533", examples.GetProperty("call-for-service").GetProperty("value").GetProperty("call-number").GetString());
        Assert.Equal("in-custody", examples.GetProperty("custody-status").GetProperty("value").GetProperty("status").GetString());
        // The jail's message from its own type too (PR 13b), with the codes it may give.
        var custody = document.GetProperty("components").GetProperty("schemas").GetProperty(SystemsContract.CustodySchema);
        Assert.Equal(InterfaceMessageTypes.CustodyStatus.Fields.Select(f => f.Key), custody.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal(["as-of", "record"], custody.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(JailCustodyStatuses.All.Select(s => s.Code), custody.GetProperty("properties").GetProperty("status").GetProperty("enum").EnumerateArray().Select(s => s.GetString()));
        // Every route says what any of them can answer.
        var operations = document.GetProperty("paths").EnumerateObject().SelectMany(p => p.Value.EnumerateObject()).ToList();
        Assert.Equal(3, operations.Count);
        Assert.All(operations, o => Assert.All(["401", "429", "503"], status => Assert.True(o.Value.GetProperty("responses").TryGetProperty(status, out _), status)));
        var header = Assert.Single(document.GetProperty("paths").GetProperty("/api/v1/systems/messages/{type}").GetProperty("post").GetProperty("parameters")
            .EnumerateArray(), p => p.GetProperty("in").GetString() == "header");
        Assert.Equal(("Idempotency-Key", 200, false), (header.GetProperty("name").GetString(), header.GetProperty("schema").GetProperty("maxLength").GetInt32(),
            header.TryGetProperty("required", out var required) && required.GetBoolean()));
        // The agency's own words for what a code means are no part of what is sent.
        foreach (var ours in new[] { "about-child", "report-needed", "type-received-code", "crosswalk" })
            Assert.DoesNotContain(ours, schema.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The contract's names are the ones "suggest matches" pairs in one step: each field sent goes to ours of the same name, a code's to
    /// the crosswalk beside it, and nothing that lists several units or officers to a crosswalk of one.
    /// </summary>
    [Fact]
    public void Suggest_matches_pairs_every_field_of_the_contract()
    {
        var item = new InterfaceReadItem(SystemsContract.CallFields.ToDictionary(f => f.Key, string? (f) => f.Kind switch
        {
            InterfaceFieldKind.Instant => "2026-12-01T20:41:55-06:00",
            InterfaceFieldKind.WholeNumber => "3",
            _ => "TEXT",
        }, StringComparer.Ordinal));

        var pairs = InterfaceMappingSuggestions.For(InterfaceMessageTypes.CallForService, [item]).Select(s => (s.From, s.To)).ToHashSet();

        var expected = SystemsContract.CallFields.Where(f => !f.Key.StartsWith("primary-", StringComparison.Ordinal)).Select(f => (f.Key, f.Key)).Concat(
        [
            ("type-received", "type-received-code"), ("type-closed", "type-closed-code"), ("disposition", "disposition-code"),
            ("primary-unit", "unit"), ("primary-officer", "officer"),
        ]).ToHashSet();
        Assert.Equal(expected.Order(), pairs.Order());
    }

    /// <summary>A body that says nothing of its length, as a chunked one.</summary>
    private sealed class Unsized : HttpContent
    {
        private readonly string _text;

        public Unsized(string text)
        {
            _text = text;
            Headers.ContentType = new("application/json");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(Encoding.UTF8.GetBytes(_text)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A body whose beginning arrives, and never its end.</summary>
    private sealed class Stalled : HttpContent
    {
        public Stalled() => Headers.ContentType = new("application/json");

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync("{"u8.ToArray());
            await stream.FlushAsync();
            await Task.Delay(TimeSpan.FromMinutes(5));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
