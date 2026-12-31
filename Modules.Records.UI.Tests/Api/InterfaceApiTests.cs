using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Identity;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The interface engine's connections over HTTP (roadmap 1G.0 PR 1) against the real host: the connectors offered, a
/// connection made in set-up, renamed, its agreement recorded, moved to test, put live, paused and retired, each change
/// answering the connection with its new version and its history newest first; and the refusals (401, 403 by role, 404 for
/// another agency's connection, 400 without the antiforgery token or a valid body, 409 for a stale version, 422 with the
/// domain's code). The enumerations are strings, and every change is in the audit trail with the connection's name scrubbed.
/// </summary>
public sealed class InterfaceApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Connections = "/api/v1/interfaces/connections";

    private static string Unique() => Guid.NewGuid().ToString("N")[..10];

    private static async Task<JsonElement> CreateAsync(ApiClient client, string name) =>
        await JsonAsync(await client.PostAsync(Connections, new { connectorKey = "loopback", name }), HttpStatusCode.Created);

    private static long Version(JsonElement connection) => connection.GetProperty("version").GetInt64();

    [Fact]
    public async Task A_connection_is_made_in_set_up_tested_put_live_paused_and_retired_with_its_history()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(account);

        var connectors = await JsonAsync(await admin.GetAsync("/api/v1/interfaces/connectors"));
        var loopback = Assert.Single(connectors.EnumerateArray(), c => c.GetProperty("key").GetString() == "loopback");
        Assert.Equal("TestBench", loopback.GetProperty("systemKind").GetString());
        Assert.Equal("Both", loopback.GetProperty("direction").GetString());
        Assert.Equal("InProcess", loopback.GetProperty("transport").GetString());
        Assert.Equal("OwnSystem", loopback.GetProperty("destinationKind").GetString());
        Assert.True(loopback.GetProperty("canGoLive").GetBoolean());
        Assert.False(loopback.GetProperty("needsAgreement").GetBoolean());
        Assert.False(loopback.GetProperty("mapped").GetBoolean());
        Assert.True(Assert.Single(connectors.EnumerateArray(), c => c.GetProperty("key").GetString() == "cad-file-import").GetProperty("mapped").GetBoolean());

        var name = $"Bench {Unique()}";
        var response = await admin.PostAsync(Connections, new { connectorKey = "loopback", name });
        var created = await JsonAsync(response, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal($"{Connections}/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("Setup", created.GetProperty("status").GetString());
        Assert.Equal("Set-up", created.GetProperty("statusLabel").GetString());
        Assert.Equal(["start testing it"], created.GetProperty("beforeLive").EnumerateArray().Select(s => s.GetString()));

        var renamed = await JsonAsync(await admin.PutAsync($"{Connections}/{id}/name", new { name = $"{name} 2", expectedVersion = Version(created) }));
        Assert.Equal($"{name} 2", renamed.GetProperty("name").GetString());
        Assert.True(Version(renamed) > Version(created));

        var agreed = await JsonAsync(await admin.PutAsync($"{Connections}/{id}/agreement", new
        {
            otherParty = "The agency itself", otherPartyOri = "tx0000000", destinationKind = "OwnSystem", kindConfirmedBy = "Pat Records",
            signedOn = "2026-06-01", expectedVersion = Version(renamed),
        }));
        var agreement = agreed.GetProperty("agreement");
        Assert.Equal("TX0000000", agreement.GetProperty("otherPartyOri").GetString());
        Assert.Equal("2029-06-01", agreement.GetProperty("reviewDue").GetString());
        Assert.Equal("OwnSystem", agreement.GetProperty("destinationKind").GetString());

        var testing = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/start-testing", new { expectedVersion = Version(agreed) }));
        Assert.Equal("Test", testing.GetProperty("status").GetString());
        var live = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/activate", new { expectedVersion = Version(testing) }));
        Assert.Equal("Live", live.GetProperty("status").GetString());
        var paused = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/pause", new { expectedVersion = Version(live) }));
        Assert.Equal("Paused", paused.GetProperty("status").GetString());

        // A change sent with a version already passed is a conflict to reload.
        var stale = await admin.PostAsync($"{Connections}/{id}/activate", new { expectedVersion = Version(live) });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));

        var retired = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/retire", new { expectedVersion = Version(paused) }));
        Assert.Equal("Retired", retired.GetProperty("status").GetString());
        var again = await admin.PostAsync($"{Connections}/{id}/activate", new { expectedVersion = Version(retired) });
        Assert.Equal("interface.connection.retired", Problem.Code(await Problem.ReadAsync(again, HttpStatusCode.UnprocessableEntity)));

        Assert.Empty((await JsonAsync(await admin.GetAsync(Connections))).EnumerateArray());
        Assert.Single((await JsonAsync(await admin.GetAsync($"{Connections}?includeRetired=true"))).EnumerateArray());

        var history = (await JsonAsync(await admin.GetAsync($"{Connections}/{id}/history"))).EnumerateArray().ToList();
        Assert.Equal(["StatusChanged", "StatusChanged", "StatusChanged", "StatusChanged", "AgreementChanged", "Renamed", "Created"],
            history.Select(h => h.GetProperty("kind").GetString()));
        Assert.All(history, h => Assert.Equal(account.UserId, h.GetProperty("changedByUserId").GetGuid()));
        Assert.Equal("Paused to retired.", history[0].GetProperty("summary").GetString());

        // Each change is in the audit trail, as administration, naming the connection. Its agreement's values are among the old
        // and new ones alone.
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Equal(["Created", "StatusChanged", "StatusChanged", "StatusChanged", "StatusChanged", "Updated", "Updated"],
            rows.Where(r => r.Category == AuditCategories.Change && r.RecordType == "InterfaceConnection" && r.AggregateId == id)
                .Select(r => r.ActionType).Order(StringComparer.Ordinal));
        Assert.Contains(rows, r => r.RequestName == "ActivateInterfaceConnectionCommand");
        Assert.DoesNotContain(rows, r => r.Message.Contains("TX0000000", StringComparison.Ordinal) || AuditLogValues.WithoutValues(r.Payload).Contains("Pat Records", StringComparison.Ordinal));
        Assert.Single(rows, r => r.Payload.Contains("{\"Field\":\"AgreementKindConfirmedBy\",\"Old\":null,\"New\":\"Pat Records\"}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Connections_are_closed_to_other_roles_and_agencies_and_refuse_what_is_not_valid()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var name = $"Bench {Unique()}";
        var created = await CreateAsync(admin, name);
        var id = created.GetProperty("id").GetGuid();

        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Connections)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/interfaces/connectors")).StatusCode);

        // Officers and records clerks do not hold interface.read (a clerk reviews suggestions, PR 5b); an auditor reads and changes nothing.
        foreach (var client in new[] { officer, records })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync(Connections), HttpStatusCode.Forbidden)));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Connections}/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(Connections, new { connectorKey = "loopback", name = "Mine" })).StatusCode);
        }
        // The counts of each connection's traffic take interface.read too, and name no other agency's connection.
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/interfaces/activity")).StatusCode);
        var activity = Assert.Single((await JsonAsync(await auditor.GetAsync("/api/v1/interfaces/activity"))).EnumerateArray());
        Assert.Equal((id, true, 0), (activity.GetProperty("connectionId").GetGuid(), activity.GetProperty("testMode").GetBoolean(), activity.GetProperty("today").GetInt32()));
        Assert.Empty((await JsonAsync(await outsider.GetAsync("/api/v1/interfaces/activity"))).EnumerateArray());
        Assert.Equal(id, (await JsonAsync(await auditor.GetAsync($"{Connections}/{id}"))).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await auditor.PostAsync($"{Connections}/{id}/start-testing", new { expectedVersion = Version(created) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsync(Connections, new { connectorKey = "loopback", name = "Mine" })).StatusCode);

        // Another agency's administrator: the connection does not exist for them.
        foreach (var path in new[] { $"{Connections}/{id}", $"{Connections}/{id}/history", $"{Connections}/{Guid.NewGuid()}" })
        {
            var response = await outsider.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
            Assert.DoesNotContain(name, body, StringComparison.Ordinal);
        }
        var notTheirs = await outsider.PostAsync($"{Connections}/{id}/retire", new { expectedVersion = Version(created) });
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(notTheirs, HttpStatusCode.NotFound)));
        Assert.DoesNotContain(id, (await JsonAsync(await outsider.GetAsync($"{Connections}?includeRetired=true"))).EnumerateArray()
            .Select(c => c.GetProperty("id").GetGuid()));

        // Antiforgery, validation and an unknown connector, before anything is recorded.
        var withoutToken = await admin.SendAsync(HttpMethod.Post, Connections, new { connectorKey = "loopback", name = "Tokenless" }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));
        var invalid = await Problem.ReadAsync(await admin.PostAsync(Connections, new { connectorKey = "", name = new string('n', 101) }),
            HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        Assert.Equal(["ConnectorKey", "Name"], invalid.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order());
        var unknown = await admin.PostAsync(Connections, new { connectorKey = "no-such-system", name = "Nothing" });
        Assert.Equal("interface.connector.unavailable", Problem.Code(await Problem.ReadAsync(unknown, HttpStatusCode.UnprocessableEntity)));
        var noVersion = await admin.PostAsync($"{Connections}/{id}/start-testing", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noVersion.StatusCode);
        var badOri = await admin.PutAsync($"{Connections}/{id}/agreement", new { otherPartyOri = "TX22", expectedVersion = Version(created) });
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(badOri, HttpStatusCode.BadRequest)));

        Assert.Single((await JsonAsync(await admin.GetAsync(Connections))).EnumerateArray());
        Assert.Equal("Setup", (await JsonAsync(await admin.GetAsync($"{Connections}/{id}"))).GetProperty("status").GetString());
    }

    /// <summary>Roadmap 1G.0 PR 12a: the dry run takes interface.configure and the ledger interface.audit, both of one agency only.</summary>
    [Fact]
    public async Task What_would_be_sent_and_the_ledger_answer_over_HTTP_to_who_may_ask()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var id = (await CreateAsync(admin, $"Bench {Unique()}")).GetProperty("id").GetGuid();
        var asked = $"{Connections}/{id}/would-send?messageType=arrest-for-booking&from=2026-12-01&to=2026-12-31";

        var answer = await JsonAsync(await admin.GetAsync($"{asked}&trigger=Approved"));
        Assert.Equal(("Arrest for booking", "TX-1", 0, 0, 0),
            (answer.GetProperty("messageType").GetString(), answer.GetProperty("releaseTable").GetString(), answer.GetProperty("sent").GetInt32(),
                answer.GetProperty("withheld").GetInt32(), answer.GetProperty("notMatched").GetInt32()));
        Assert.Empty(answer.GetProperty("records").EnumerateArray());

        // An auditor reads what left and sets nothing up; an officer does neither; another agency's connection is not there.
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.GetAsync(asked)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(asked)).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.GetAsync(asked), HttpStatusCode.NotFound)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await admin.GetAsync($"{Connections}/{id}/would-send?messageType=loopback-test&from=2026-12-01&to=2026-12-31"), HttpStatusCode.BadRequest)));
        var dispatch = (await JsonAsync(await admin.PostAsync(Connections, new { connectorKey = "cad-file-import", name = $"Files {Unique()}" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        Assert.Equal("interface.release.not-sent", Problem.Code(await Problem.ReadAsync(
            await admin.GetAsync($"{Connections}/{dispatch}/would-send?messageType=arrest-for-booking&from=2026-12-01&to=2026-12-31"), HttpStatusCode.UnprocessableEntity)));

        // What was sent against what is due (PR 15b): a permission to read the ledger is not enough, since each number of it can tell of a court order.
        var compared = $"{Connections}/{id}/sent-against-due?from=2026-12-01&to=2026-12-31";
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.RecordsSupervisor, agency));
        var report = await JsonAsync(await records.GetAsync(compared));
        Assert.Equal((JsonValueKind.Null, 0, true),
            (report.GetProperty("ruleNumber").ValueKind, report.GetProperty("compared").GetInt32(), report.GetProperty("closedLeftOut").GetBoolean()));
        foreach (var refused in new[] { admin, auditor, officer })
            Assert.Equal(HttpStatusCode.Forbidden, (await refused.GetAsync(compared)).StatusCode);
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await records.GetAsync($"{Connections}/{id}/sent-against-due?from=2026-12-01&to=2027-01-01"), HttpStatusCode.BadRequest)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await records.GetAsync($"{Connections}/{Guid.NewGuid()}/sent-against-due?from=2026-12-01&to=2026-12-31"), HttpStatusCode.NotFound)));

        var ledger = await JsonAsync(await auditor.GetAsync($"/api/v1/interfaces/ledger?connectionId={id}&outcome=Withheld&reason=SealedByOrder&page=1&pageSize=10"));
        Assert.Equal((0, 1, 10), (ledger.GetProperty("totalCount").GetInt32(), ledger.GetProperty("pageNumber").GetInt32(), ledger.GetProperty("pageSize").GetInt32()));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/interfaces/ledger")).StatusCode);

        // The monthly reports to the state are a source of it, and the monitor tells who reads the connections how they stand (PR 16).
        Assert.Equal(0, (await JsonAsync(await auditor.GetAsync("/api/v1/interfaces/ledger?source=StateReports"))).GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await auditor.GetAsync("/api/v1/interfaces/ledger?source=Filings")).StatusCode);
        const string stateReports = "/api/v1/interfaces/state-reports";
        var stands = await JsonAsync(await auditor.GetAsync(stateReports));
        Assert.Equal((0, 0, JsonValueKind.Null, 0), (stands.GetProperty("unfinished").GetArrayLength(), stands.GetProperty("moreUnfinished").GetInt32(),
            stands.GetProperty("lastSent").ValueKind, stands.GetProperty("pastDueMonths").GetArrayLength()));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(stateReports)).StatusCode);

        // Its print is the auditor's too, who holds no records.print.
        const string print = "/api/v1/interfaces/ledger/print";
        using var printed = await auditor.PostAsync(print, new { connectionId = id, outcome = "Withheld", reason = "SealedByOrder", from = "2026-12-01", recipient = "County auditor", source = "Connections" });
        Assert.Equal((HttpStatusCode.OK, "application/pdf"), (printed.StatusCode, printed.Content.Headers.ContentType?.MediaType));
        Assert.StartsWith("Interface-ledger-P-", printed.Content.Headers.ContentDisposition?.FileName, StringComparison.Ordinal);
        Assert.Equal("%PDF"u8.ToArray(), (await printed.Content.ReadAsByteArrayAsync())[..4]);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync(print, new { })).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.PostAsync(print, new { connectionId = id }), HttpStatusCode.NotFound)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await auditor.PostAsync(print, new { from = "2026-12-02", to = "2026-12-01" }), HttpStatusCode.BadRequest)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await auditor.GetAsync("/api/v1/interfaces/ledger?from=2026-12-02&to=2026-12-01"), HttpStatusCode.BadRequest)));
    }

    /// <summary>Roadmap 1G.0 PR 12b: a rule is drafted, put live and turned off over HTTP, by who sets connections up, for its own agency only.</summary>
    [Fact]
    public async Task A_rule_is_drafted_put_live_and_turned_off_over_HTTP_and_each_change_answers_the_rules()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var rules = $"{Connections}/{(await CreateAsync(admin, $"Bench {Unique()}")).GetProperty("id").GetGuid()}/rules";
        var body = new { messageTypeKey = "arrest-for-booking", messageTypeVersion = 1, trigger = "Approved", heldBackFields = new[] { "driver-license-number" } };

        var drafted = Assert.Single((await JsonAsync(await admin.PutAsync($"{rules}/draft", body))).GetProperty("rules").EnumerateArray());
        Assert.Equal(("Draft", 1, "Approved", "driver-license-number"), (drafted.GetProperty("status").GetString(), drafted.GetProperty("number").GetInt32(),
            drafted.GetProperty("trigger").GetString(), Assert.Single(drafted.GetProperty("heldBackFields").EnumerateArray()).GetString()));
        Assert.Equal("interface.rule.draft-open", Problem.Code(await Problem.ReadAsync(await admin.PutAsync($"{rules}/draft", body), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("interface.rule.fields", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync($"{rules}/draft", body with { heldBackFields = ["last-name"] }), HttpStatusCode.UnprocessableEntity)));

        var rule = $"{rules}/{drafted.GetProperty("id").GetGuid()}";
        var revision = new { expectedRevision = drafted.GetProperty("revision").GetInt64() };
        // An auditor reads the rules and changes none; an officer does neither; another agency's connection is not there.
        Assert.Single((await JsonAsync(await auditor.GetAsync(rules))).GetProperty("rules").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsync($"{rule}/put-live", revision)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(rules)).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.PostAsync($"{rule}/put-live", revision), HttpStatusCode.NotFound)));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"{rule}/put-live", new { })).StatusCode);

        var live = Assert.Single((await JsonAsync(await admin.PostAsync($"{rule}/put-live", revision))).GetProperty("rules").EnumerateArray());
        Assert.Equal("Live", live.GetProperty("status").GetString());
        await Problem.ReadAsync(await admin.PostAsync($"{rule}/turn-off", revision), HttpStatusCode.Conflict);
        var off = await JsonAsync(await admin.PostAsync($"{rule}/turn-off", new { expectedRevision = live.GetProperty("revision").GetInt64() }));
        Assert.Equal("TurnedOff", Assert.Single(off.GetProperty("rules").EnumerateArray()).GetProperty("status").GetString());
        Assert.Equal("interface.rule.not-draft", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync($"{rule}/discard", new { expectedRevision = live.GetProperty("revision").GetInt64() + 1 }), HttpStatusCode.UnprocessableEntity)));
    }

    /// <summary>
    /// Roadmap 1G.0 PR 13: how a connection calls out is read with interface.read, its secret stored with interface.keys and never answered, and the other system asked with
    /// interface.configure, for one agency only; and a server that allows no real traffic takes no secret for a real system and calls none.
    /// </summary>
    [Fact]
    public async Task How_a_connection_calls_out_its_secret_and_the_check_answer_over_HTTP_to_who_may_ask()
    {
        const string secret = "kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA";
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var jail = $"{Connections}/" + (await JsonAsync(
            await admin.PostAsync(Connections, new { connectorKey = "jail-https", name = $"Jail {Unique()}" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var sending = await JsonAsync(await auditor.GetAsync($"{jail}/sending"));
        Assert.Equal((true, true, false, JsonValueKind.Null), (sending.GetProperty("callsOut").GetBoolean(), sending.GetProperty("signs").GetBoolean(),
            sending.GetProperty("hasSecret").GetBoolean(), sending.GetProperty("address").ValueKind));
        Assert.Equal([InterfaceSending.TrafficNeeded, InterfaceSending.AddressNeeded, InterfaceSending.SecretNeeded], sending.GetProperty("needs").EnumerateArray().Select(n => n.GetString()));
        Assert.Contains("does not allow real traffic", sending.GetProperty("checkRefusal").GetString());

        var refused = await admin.PutAsync($"{jail}/sending/secret", new { secret });
        Assert.DoesNotContain(secret, await refused.Content.ReadAsStringAsync());
        Assert.Equal("interface.live-traffic-off", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await admin.PutAsync($"{jail}/sending/secret", new { }), HttpStatusCode.BadRequest)));
        Assert.Equal("interface.check", Problem.Code(await Problem.ReadAsync(await admin.PostAsync($"{jail}/check", null), HttpStatusCode.UnprocessableEntity)));

        // An auditor reads and changes nothing; an officer does neither; another agency's connection is not there.
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PutAsync($"{jail}/sending/secret", new { secret })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsync($"{jail}/check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"{jail}/sending")).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.GetAsync($"{jail}/sending"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.PutAsync($"{jail}/sending/secret", new { secret }), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.PostAsync($"{jail}/check", null), HttpStatusCode.NotFound)));

        // The loopback signs nothing.
        var bench = $"{Connections}/{(await CreateAsync(admin, $"Bench {Unique()}")).GetProperty("id").GetGuid()}";
        Assert.Equal("interface.secret.connector", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync($"{bench}/sending/secret", new { secret }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal((false, 0), ((await JsonAsync(await admin.GetAsync($"{bench}/sending"))).GetProperty("signs").GetBoolean(),
            (await JsonAsync(await admin.GetAsync($"{bench}/sending"))).GetProperty("needs").GetArrayLength()));
    }

    /// <summary>
    /// Roadmap 1G.0 PR 12b: how sending stands takes interface.read, "send again" interface.replay and what was sent interface.content, for one agency only; and the list
    /// of records, and sending a record or a period again, are refused to who may not know of court orders, an administrator among them.
    /// </summary>
    [Fact]
    public async Task How_sending_stands_and_send_again_answer_over_HTTP_to_who_may_ask()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        // The records unit works the court orders, so one who administers too may do everything here.
        async Task<TestAccount> BothAsync(Guid of)
        {
            var account = await host.CreateUserAsync(RoleNames.Admin, of);
            using var scope = host.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(account.UserId.ToString()))!, RoleNames.Records)).Succeeded);
            return account;
        }
        var bothAccount = await BothAsync(agency);
        using var both = await host.SignedInAsync(bothAccount);
        using var outsider = await host.SignedInAsync(await BothAsync(Guid.NewGuid()));
        var name = $"Bench {Unique()}";
        var id = (await CreateAsync(admin, name)).GetProperty("id").GetGuid();
        const string Deliveries = "/api/v1/interfaces/deliveries";

        // One that sends nothing by a rule has no place there, though it is asked for.
        Assert.Empty((await JsonAsync(await admin.GetAsync($"{Deliveries}?connectionId={id}"))).GetProperty("connections").EnumerateArray());
        var drafted = Assert.Single((await JsonAsync(await admin.PutAsync($"{Connections}/{id}/rules/draft",
            new { messageTypeKey = "arrest-for-booking", messageTypeVersion = 1, trigger = "Approved", heldBackFields = Array.Empty<string>() }))).GetProperty("rules").EnumerateArray());
        await JsonAsync(await admin.PostAsync($"{Connections}/{id}/rules/{drafted.GetProperty("id").GetGuid()}/put-live", new { expectedRevision = drafted.GetProperty("revision").GetInt64() }));

        var stands = await JsonAsync(await admin.GetAsync($"{Deliveries}?connectionId={id}"));
        var connection = Assert.Single(stands.GetProperty("connections").EnumerateArray());
        Assert.Equal((name, "Setup", JsonValueKind.Null, "The connection is not live, so no record is sent on it."),
            (connection.GetProperty("connectionName").GetString(), connection.GetProperty("status").GetString(), connection.GetProperty("problem").ValueKind,
                connection.GetProperty("sendAgainRefusal").GetString()));
        Assert.Empty((await JsonAsync(await outsider.GetAsync($"{Deliveries}?connectionId={id}"))).GetProperty("connections").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(Deliveries)).StatusCode);

        // An auditor reads the connections and carries no order out: told so, and refused the list whatever there is.
        var told = await JsonAsync(await auditor.GetAsync($"{Deliveries}?connectionId={id}"));
        Assert.True(told.GetProperty("courtOrdersLeftOut").GetBoolean());
        Assert.False(told.GetProperty("mayListRecords").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Assert.Single(told.GetProperty("connections").EnumerateArray()).GetProperty("waiting").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.GetAsync($"{Connections}/{id}/deliveries/records?view=Waiting")).StatusCode);

        var again = $"{Connections}/{id}/send-again";
        var record = new { recordType = "Arrest", recordId = Guid.NewGuid() };
        var period = new { from = "2026-12-01", to = "2026-12-02" };
        foreach (var (route, body) in new (string, object)[] { ("record", record), ("failed", new { cause = "RecordRefused", reasonKey = "0" }), ("period", period) })
        {
            Assert.Equal("interface.send-again.connection", Problem.Code(await Problem.ReadAsync(await both.PostAsync($"{again}/{route}", body), HttpStatusCode.UnprocessableEntity)));
            Assert.Equal(route == "failed" ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.Forbidden, (await admin.PostAsync($"{again}/{route}", body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsync($"{again}/{route}", body)).StatusCode);
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await outsider.PostAsync($"{again}/{route}", body), HttpStatusCode.NotFound)));
            Assert.Equal(HttpStatusCode.BadRequest, (await both.PostAsync($"{again}/{route}", new { })).StatusCode);
        }
        // Which record it was is in no audit row: with no row that it left, the readers of the log would learn that it was held back.
        var asked = (await host.AuditRowsOfAsync(bothAccount.UserId)).Where(r => r.RequestName == nameof(SendInterfaceRecordAgainCommand)).ToList();
        Assert.NotEmpty(asked);
        foreach (var row in asked)
        {
            Assert.DoesNotContain(record.recordId.ToString(), row.AggregateId + row.Message + row.Payload, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(await host.AuditSubjectsAsync(row.Id), s => s.RecordId == record.recordId);
        }
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await both.PostAsync($"{again}/period", period with { to = "2027-02-01" }), HttpStatusCode.BadRequest)));

        var content = $"/api/v1/interfaces/ledger/{Guid.NewGuid()}/content?recordType=Arrest&recordId={Guid.NewGuid()}";
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(content)).StatusCode);
    }

    /// <summary>The reasons and outcomes a screen reads are names: a number would mean another reason once one is put in between.</summary>
    [Fact]
    public void What_the_ledger_and_the_dry_run_say_is_said_by_name()
    {
        var options = host.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;

        Assert.Equal("\"SealedByOrder\"", JsonSerializer.Serialize(InterfaceWithheldReason.SealedByOrder, options));
        Assert.Equal("\"Withheld\"", JsonSerializer.Serialize(InterfaceLedgerOutcome.Withheld, options));
        Assert.Equal("\"NotConfirmed\"", JsonSerializer.Serialize(InterfaceLedgerOutcome.NotConfirmed, options));
        Assert.Equal("\"TurnedOff\"", JsonSerializer.Serialize(InterfaceRuleStatus.TurnedOff, options));
        Assert.Equal("\"CredentialRefused\"", JsonSerializer.Serialize(InterfaceFailureCause.CredentialRefused, options));
        Assert.Equal("\"Waiting\"", JsonSerializer.Serialize(InterfaceDeliveryView.Waiting, options));
        Assert.Equal("\"Approved\"", JsonSerializer.Serialize(ArrestForBookingTrigger.Approved, options));
    }
}
