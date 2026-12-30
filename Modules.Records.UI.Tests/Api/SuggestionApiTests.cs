using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Interfaces;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The review queue over HTTP (roadmap 1G.0 PR 5b) against the real host: a dispatch file's calls suggest reports, a supervisor reads,
/// accepts, rejects and undoes them, the refusals and their codes, an existing report linked to its call, and the drafts started by themselves (D17).
/// </summary>
public sealed partial class SuggestionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Connections = "/api/v1/interfaces/connections", Suggestions = "/api/v1/suggestions", Incidents = "/api/v1/incidents";
    private const string Caller = "Quillfeather Marisol", Remark = "Zanzibarred query result";

    private static readonly object[] Lines =
    [
        new { to = "call-number", change = "Copy", from = new[] { "no" } },
        new { to = "update-sequence", change = "Copy", from = new[] { "seq" } },
        new { to = "received-at", change = "DateTime", from = new[] { "received" }, pattern = "Iso8601" },
        new { to = "type-received", change = "Copy", from = new[] { "type" } },
        new { to = "type-received-code", change = "Crosswalk", from = new[] { "type" } },
        new { to = "address", change = "Copy", from = new[] { "address" } },
        new { to = "disposition-code", change = "Crosswalk", from = new[] { "dispo" } },
        new { to = "caller-name", change = "Copy", from = new[] { "caller" } },
        new { to = "remarks", change = "Copy", from = new[] { "remarks" } },
    ];

    /// <summary>An agency with a live dispatch connection, and its administrator. The connection reads <paramref name="officerFrom"/> as our officer, when given.</summary>
    private async Task<(Guid Agency, ApiClient Admin, Guid Connection)> DispatchAsync(string? officerFrom = null)
    {
        var agency = Guid.NewGuid();
        var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var id = (await JsonAsync(await admin.PostAsync(Connections, new { connectorKey = "cad-file-import", name = $"Dispatch {Guid.NewGuid():N}"[..20] }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var draft = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/mappings", new { messageTypeKey = "call-for-service", messageTypeVersion = 1 }),
            HttpStatusCode.Created);
        var mapping = $"{Connections}/{id}/mappings/{draft.GetProperty("version").GetProperty("id").GetGuid()}";
        static long Revision(JsonElement m) => m.GetProperty("version").GetProperty("revision").GetInt64();
        object[] lines = officerFrom is null ? Lines : [.. Lines, new { to = "officer", change = "Crosswalk", from = new[] { officerFrom } }];
        var saved = await JsonAsync(await admin.PutAsync($"{mapping}/lines", new { lines, expectedRevision = Revision(draft) }));
        await JsonAsync(await admin.PostAsync($"{mapping}/put-live", new { expectedRevision = Revision(saved) }));
        foreach (var (list, theirs, ours) in new[] { ("call-type", "THEFT", "general"), ("call-disposition", "RPT", "report-needed") })
            await JsonAsync(await admin.PutAsync($"{Connections}/{id}/crosswalks/{list}/entries", new { theirValue = theirs, disposition = "MapTo", ourValue = ours }));
        await MoveAsync(admin, id, "start-testing");
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        await MoveAsync(second, id, "activate");
        return (agency, admin, id);
    }

    private static async Task MoveAsync(ApiClient client, Guid id, string to)
    {
        var version = (await JsonAsync(await client.GetAsync($"{Connections}/{id}"))).GetProperty("version").GetInt64();
        Assert.True((await client.PostAsync($"{Connections}/{id}/{to}", new { expectedVersion = version })).IsSuccessStatusCode);
    }

    private const string Header = "no,seq,received,type,address,dispo,caller,remarks";

    private Task ImportAsync(ApiClient admin, Guid connection, params string[] rows) => ImportFileAsync(admin, connection, [Header, .. rows]);

    private async Task ImportFileAsync(ApiClient admin, Guid connection, params string[] rows)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Connections}/{connection}/files")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(string.Join("\n", rows) + "\n")),
        };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        request.Headers.Add("RequestVerificationToken", admin.AntiforgeryToken);
        await JsonAsync(await admin.Http.SendAsync(request), HttpStatusCode.Accepted);
        await host.ProcessInterfaceMessagesAsync();
    }

    private static string Needed(string number) => $"{number},1,2026-01-05T14:05,THEFT,77 Vellichor Ave,RPT,{Caller},{Remark}";

    private static async Task<JsonElement[]> ItemsAsync(ApiClient client, string query = "") =>
        (await JsonAsync(await client.GetAsync(Suggestions + query))).GetProperty("items").EnumerateArray().ToArray();

    private static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();

    [Fact]
    public async Task A_supervisor_reads_the_queue_accepts_one_rejects_one_and_undoes_the_accept()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        await ImportAsync(admin, connection, Needed("26-0001"), Needed("26-0002"));
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);

        var counts = await JsonAsync(await supervisor.GetAsync($"{Suggestions}/counts"));
        Assert.Equal((2, 0), (counts.GetProperty("open").GetInt32(), counts.GetProperty("withheld").GetInt32()));
        var items = await ItemsAsync(supervisor);
        var first = items.Single(i => i.GetProperty("callNumber").GetString() == "26-0001");
        Assert.Equal(("NewReport", "Waiting", 1), (first.GetProperty("kind").GetString(), first.GetProperty("status").GetString(), first.GetProperty("revision").GetInt32()));
        var path = $"{Suggestions}/{Id(first)}";
        var shown = await JsonAsync(await supervisor.GetAsync(path));
        Assert.Contains(shown.GetProperty("values").EnumerateArray(), v => v.GetProperty("field").GetString() == "address" && v.GetProperty("value").GetString() == "77 Vellichor Ave");
        Assert.Equal(["NoReportNeeded", "AlreadyReported", "DuplicateCall", "OtherAgency", "WrongInformation"], shown.GetProperty("rejectionReasons").EnumerateArray().Select(r => r.GetString()));

        var stale = await supervisor.PostAsync($"{path}/accept", new { revision = 7 });
        Assert.Equal("concurrency", (await JsonAsync(stale, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        var accepted = await JsonAsync(await supervisor.PostAsync($"{path}/accept", new { revision = 1, values = new { callNumber = "26-0001/A" } }));
        var incident = accepted.GetProperty("incidentId").GetGuid();
        var report = await JsonAsync(await supervisor.GetAsync($"{Incidents}/{incident}"));
        Assert.Equal(("26-0001/A", accepted.GetProperty("recordNumber").GetInt64()),
            (report.GetProperty("details").GetProperty("cfsNum").GetString(), report.GetProperty("recordNumber").GetInt64()));
        // Pressed again it answers the same; for somebody else it was answered.
        Assert.Equal(incident, (await JsonAsync(await supervisor.PostAsync($"{path}/accept", new { revision = 1 }))).GetProperty("incidentId").GetGuid());
        var late = await JsonAsync(await admin.PostAsync($"{path}/reject", new { revision = 1, reason = "NoReportNeeded" }), HttpStatusCode.Conflict);
        Assert.Equal(("interface.suggestion.answered", "Answered meanwhile"), (late.GetProperty("code").GetString(), late.GetProperty("title").GetString()));

        var source = (await JsonAsync(await supervisor.GetAsync($"{Incidents}/{incident}/sources"))).EnumerateArray().Single();
        Assert.Equal((true, connection, Id(first)), (source.GetProperty("madeReport").GetBoolean(), source.GetProperty("connectionId").GetGuid(), source.GetProperty("suggestionId").GetGuid()));

        var other = $"{Suggestions}/{Id(items.Single(i => i.GetProperty("callNumber").GetString() == "26-0002"))}";
        Assert.Equal(HttpStatusCode.BadRequest, (await supervisor.PostAsync($"{other}/reject", new { revision = 1, reason = "Boredom" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{other}/reject", new { revision = 1, reason = "DuplicateCall" })).StatusCode);
        Assert.Empty(await ItemsAsync(supervisor));
        Assert.Equal("DuplicateCall", (await ItemsAsync(supervisor, "?view=Rejected")).Single().GetProperty("rejection").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{path}/undo", new { })).StatusCode);
        Assert.True((await JsonAsync(await supervisor.GetAsync($"{Incidents}/{incident}"))).GetProperty("isDeleted").GetBoolean());
        Assert.Equal("interface.suggestion.not-accepted",
            (await JsonAsync(await admin.PostAsync($"{path}/undo", new { }), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());

        // Neither the queue nor a suggestion says who called or what they said (D11), and the audit trail holds none of it.
        Assert.DoesNotContain("Quillfeather", shown.GetRawText() + first.GetRawText());
        Assert.DoesNotContain("Zanzibarred", shown.GetRawText() + first.GetRawText());
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Contains(rows, r => r.RequestName == "GetSuggestionQuery" && r.RecordType == "InterfaceSuggestion");
        Assert.Contains(rows, r => r.ActionType == "SuggestionAccepted" && r.Payload.Contains(incident.ToString(), StringComparison.OrdinalIgnoreCase));
        foreach (var secret in new[] { "Quillfeather", "Zanzibarred", "Vellichor" })
            Assert.Equal(0, await host.AuditRowsContainingAsync(secret));
    }

    [Fact]
    public async Task With_the_connections_rule_on_a_draft_waits_for_the_officer_and_the_rest_says_why_not()
    {
        var (agency, admin, connection) = await DispatchAsync(officerFrom: "badge");
        using var _ = admin;
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/crosswalks/agency-officer/entries",
            new { theirValue = "412", disposition = "MapTo", ourValue = account.UserId.ToString("D") }));
        // The agency's setting of before is retired: each connection has its own rule for it.
        Assert.False((await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.InterfaceCallDrafts}", new { value = "On" })).IsSuccessStatusCode);
        Assert.Equal("Set", (await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/acceptance/report-draft", new { position = "On", expectedRevision = 0 })))
            .GetProperty("outcome").GetString());
        // A day old: a call of last winter gets none.
        string Call(string number, string badge) =>
            string.Create(CultureInfo.InvariantCulture, $"{number},1,{DateTime.UtcNow.AddDays(-1):yyyy-MM-dd'T'HH:mm},THEFT,77 Vellichor Ave,RPT,{Caller},{Remark},{badge}");
        await ImportFileAsync(admin, connection, Header + ",badge", Call("26-0001", "412"), Call("26-0002", ""));

        Assert.Equal(2, await host.MakeCallDraftsAsync());

        // The officer finds it on their Home, and it is theirs to write.
        using var officer = await host.SignedInAsync(account);
        var draft = (await JsonAsync(await officer.GetAsync("/api/v1/me/recent-work"))).GetProperty("drafts").EnumerateArray().Single();
        var incident = draft.GetProperty("recordId").GetGuid();
        Assert.Equal("FromCall", draft.GetProperty("activity").GetString());
        var report = await JsonAsync(await officer.GetAsync($"{Incidents}/{incident}"));
        Assert.Equal(("26-0001", Guid.Empty), (report.GetProperty("details").GetProperty("cfsNum").GetString(), report.GetProperty("createdBy").GetGuid()));
        Assert.True((await officer.PostAsync($"{Incidents}/{incident}/lock", new { })).IsSuccessStatusCode);

        // Its supervisor reads whose it is, that nobody accepted it, and why the other call has none.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var accepted = (await ItemsAsync(supervisor, "?view=Accepted")).Single();
        Assert.Equal((account.DisplayName, JsonValueKind.Null), (accepted.GetProperty("draftedFor").GetString(), accepted.GetProperty("answeredBy").ValueKind));
        var source = (await JsonAsync(await supervisor.GetAsync($"{Incidents}/{incident}/sources"))).EnumerateArray().Single();
        Assert.Equal((account.DisplayName, JsonValueKind.Null), (source.GetProperty("draftedFor").GetString(), source.GetProperty("acceptedBy").ValueKind));
        var waiting = (await ItemsAsync(supervisor)).Single();
        Assert.Equal(("26-0002", "OfficerNotMatched"), (waiting.GetProperty("callNumber").GetString(), waiting.GetProperty("noDraft").GetString()));
        foreach (var secret in new[] { "Quillfeather", "Zanzibarred", "Vellichor" })
            Assert.Equal(0, await host.AuditRowsContainingAsync(secret));
    }

    [Fact]
    public async Task A_connection_set_to_accept_corrections_corrects_the_report_and_says_that_nobody_did()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        var path = $"{Connections}/{connection}/acceptance";
        var before = await JsonAsync(await admin.GetAsync(path));
        var kinds = before.GetProperty("kinds").EnumerateArray().ToList();
        Assert.Equal(["report-draft", "report-correction"], kinds.Select(k => k.GetProperty("kind").GetString()));
        Assert.All(kinds, k => Assert.Equal(("Off", 0, JsonValueKind.Null), (k.GetProperty("position").GetString(), k.GetProperty("revision").GetInt32(), k.GetProperty("proposal").ValueKind)));
        Assert.Equal((false, false, JsonValueKind.Null),
            (before.GetProperty("stopped").GetBoolean(), before.GetProperty("retired").GetBoolean(), before.GetProperty("stoppedUtc").ValueKind));
        var option = kinds[1].GetProperty("options").EnumerateArray().Single();
        Assert.Equal(("largest-time-change-hours", 24, 1, 72),
            (option.GetProperty("key").GetString(), option.GetProperty("value").GetInt32(), option.GetProperty("minimum").GetInt32(), option.GetProperty("maximum").GetInt32()));
        // The checkbox of before and its route are gone.
        Assert.False((await JsonAsync(await admin.GetAsync($"{Connections}/{connection}"))).TryGetProperty("acceptsAutomatically", out var _));
        Assert.False((await admin.PutAsync($"{Connections}/{connection}/automatic-acceptance", new { on = true, expectedVersion = 1 })).IsSuccessStatusCode);

        // Setting a rule takes the right to turn a connection on, the rule's revision as read and the token.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var corrections = $"{path}/report-correction";
        foreach (var client in new[] { officer, auditor })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync(corrections, new { position = "On", expectedRevision = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PutAsync(corrections, new { position = "On", expectedRevision = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(path)).StatusCode);
        Assert.Equal("concurrency",
            (await JsonAsync(await admin.PutAsync(corrections, new { position = "On", expectedRevision = 1 }), HttpStatusCode.Conflict)).GetProperty("code").GetString());
        Assert.False((await admin.Http.PutAsync(corrections, System.Net.Http.Json.JsonContent.Create(new { position = "On", expectedRevision = 0 }))).IsSuccessStatusCode);
        Assert.False((await admin.PutAsync(corrections, new { expectedRevision = 0 })).IsSuccessStatusCode);
        foreach (var (kind, body, code) in new (string, object, string)[]
                 {
                     ("report-place", new { position = "On", expectedRevision = 0 }, "interface.acceptance.kind"),
                     ("report-correction", new { position = "On", options = new Dictionary<string, int> { ["largest-time-change-hours"] = 73 }, expectedRevision = 0 }, "interface.acceptance.options"),
                     ("report-correction", new { position = "On", options = new Dictionary<string, int> { ["anything"] = 1 }, expectedRevision = 0 }, "interface.acceptance.options"),
                 })
            Assert.Equal(code,
                (await JsonAsync(await admin.PutAsync($"{path}/{kind}", body), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        Assert.All((await JsonAsync(await admin.GetAsync(path))).GetProperty("kinds").EnumerateArray(), k => Assert.Equal("Off", k.GetProperty("position").GetString()));

        var on = await JsonAsync(await admin.PutAsync(corrections, new { position = "On", expectedRevision = 0 }));
        var rule = on.GetProperty("acceptance").GetProperty("kinds")[1];
        Assert.Equal(("Set", "On", 1), (on.GetProperty("outcome").GetString(), rule.GetProperty("position").GetString(), rule.GetProperty("revision").GetInt32()));
        Assert.Equal(JsonValueKind.String, rule.GetProperty("changedBy").ValueKind);
        var history = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/history"))).EnumerateArray().First();
        Assert.Equal(("AutomaticAcceptance", "Dispatch's corrections to reports: set to accept clean ones automatically (largest change of a time 24 hours)."),
            (history.GetProperty("kind").GetString(), history.GetProperty("summary").GetString()));

        await ImportAsync(admin, connection, "26-0001,1,2026-01-05T14:05,THEFT,1 Oak St,,,");
        var call = (await JsonAsync(await officer.GetAsync("/api/v1/calls"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var report = (await JsonAsync(await officer.PostAsync($"/api/v1/calls/{call}/reports", new { description = "Started from the call" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        await ImportAsync(admin, connection, "26-0001,2,2026-01-05T13:45,THEFT,1 Oak St,,,");
        await host.MakeCallDraftsAsync();

        // Nothing of it waits (a reason it was left for would show here), and the report says what dispatch now says.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        Assert.Empty((await ItemsAsync(supervisor)).Select(i => i.GetRawText()));
        var corrected = await JsonAsync(await officer.GetAsync($"{Incidents}/{report}"));
        Assert.Equal(("2026-01-05T19:45:00Z", "Started from the call"),
            (corrected.GetProperty("reportedOn").GetString(), corrected.GetProperty("details").GetProperty("description").GetString()));
        var item = (await ItemsAsync(supervisor, "?view=Accepted")).Single();
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (item.GetProperty("answeredBy").ValueKind, item.GetProperty("draftedFor").ValueKind));
        var source = (await JsonAsync(await officer.GetAsync($"{Incidents}/{report}/sources"))).EnumerateArray().Single();
        Assert.Equal((false, JsonValueKind.Null, "ReportedOn"),
            (source.GetProperty("madeReport").GetBoolean(), source.GetProperty("acceptedBy").ValueKind, source.GetProperty("fields").EnumerateArray().Single().GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{Suggestions}/{Id(item)}/undo", new { })).StatusCode);
        Assert.Equal("2026-01-05T20:05:00Z", (await JsonAsync(await officer.GetAsync($"{Incidents}/{report}"))).GetProperty("reportedOn").GetString());
    }

    [Fact]
    public async Task The_start_up_step_runs_with_nobody_signed_in_and_takes_a_checkbox_cleared_on_the_release_before()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        var path = $"{Connections}/{connection}/acceptance";
        foreach (var kind in new[] { "report-draft", "report-correction" })
            Assert.Equal("Set", (await JsonAsync(await admin.PutAsync($"{path}/{kind}", new { position = "On", expectedRevision = 0 }))).GetProperty("outcome").GetString());
        // After a rollback the release before clears its checkbox: it writes the column and knows no rule.
        await host.WriteOlderAcceptanceColumnAsync(connection, accepts: false);

        // The real host's user context throws where nobody is signed in, and the step asks for nobody.
        using var logs = new DemoDatasetSeedTests.CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(logging => logging.AddProvider(logs));
        Assert.Equal(1, await AcceptanceCarryOver.RunAsync(host.Services, loggers.CreateLogger("carry-over")));
        // Its one line says that it did something; a connection it could not read or save would be a second.
        Assert.StartsWith("Connections whose choice for automatic acceptance was changed", Assert.Single(logs.Warnings));

        var shown = await JsonAsync(await admin.GetAsync(path));
        Assert.All(shown.GetProperty("kinds").EnumerateArray(), k => Assert.Equal("Off", k.GetProperty("position").GetString()));
        var history = await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/history"));
        Assert.Contains(history.EnumerateArray(),
            h => h.GetProperty("changedBy").GetString() == "The system" && h.GetProperty("kind").GetString() == "AutomaticAcceptance");
        // The two agree now: a second start writes nothing.
        Assert.Equal(0, await AcceptanceCarryOver.RunAsync(host.Services, loggers.CreateLogger("carry-over")));
    }

    [Fact]
    public async Task With_a_second_person_required_a_rule_that_accepts_more_waits_for_somebody_else()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        var path = $"{Connections}/{connection}/acceptance";
        Assert.True((await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.InterfaceSecondPersonActivates}", new { value = "On" })).IsSuccessStatusCode);

        var proposed = await JsonAsync(await admin.PutAsync($"{path}/report-draft", new { position = "On", expectedRevision = 0 }));
        var drafts = proposed.GetProperty("acceptance").GetProperty("kinds")[0];
        Assert.Equal(("Proposed", "Off", 1, true, "On"),
            (proposed.GetProperty("outcome").GetString(), drafts.GetProperty("position").GetString(), drafts.GetProperty("revision").GetInt32(),
                drafts.GetProperty("proposal").GetProperty("proposedByMe").GetBoolean(), drafts.GetProperty("proposal").GetProperty("position").GetString()));
        Assert.True(proposed.GetProperty("acceptance").GetProperty("secondPersonRequired").GetBoolean());
        // Not the proposer's to confirm.
        Assert.Equal("interface.second-person",
            (await JsonAsync(await admin.PostAsync($"{path}/report-draft/confirm", new { expectedRevision = 1 }), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());

        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var seen = (await JsonAsync(await second.GetAsync(path))).GetProperty("kinds")[0].GetProperty("proposal");
        Assert.Equal((false, false), (seen.GetProperty("proposedByMe").GetBoolean(), seen.GetProperty("matchingChanged").GetBoolean()));
        Assert.Equal("concurrency",
            (await JsonAsync(await second.PostAsync($"{path}/report-draft/confirm", new { expectedRevision = 0 }), HttpStatusCode.Conflict)).GetProperty("code").GetString());
        var confirmed = (await JsonAsync(await second.PostAsync($"{path}/report-draft/confirm", new { expectedRevision = 1 }))).GetProperty("kinds")[0];
        Assert.Equal(("On", 2, JsonValueKind.Null),
            (confirmed.GetProperty("position").GetString(), confirmed.GetProperty("revision").GetInt32(), confirmed.GetProperty("proposal").ValueKind));
        Assert.Equal("interface.acceptance.no-proposal",
            (await JsonAsync(await second.PostAsync($"{path}/report-draft/confirm", new { expectedRevision = 2 }), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());

        // The other kind, proposed and taken back by somebody else; "a person decides" needs no second person.
        await JsonAsync(await admin.PutAsync($"{path}/report-correction", new { position = "On", expectedRevision = 0 }));
        var back = (await JsonAsync(await second.DeleteAsync($"{path}/report-correction/proposal?expectedRevision=1"))).GetProperty("kinds")[1];
        Assert.Equal(("Off", 2, JsonValueKind.Null), (back.GetProperty("position").GetString(), back.GetProperty("revision").GetInt32(), back.GetProperty("proposal").ValueKind));
        Assert.Equal("Set",
            (await JsonAsync(await admin.PutAsync($"{path}/report-draft", new { position = "Off", expectedRevision = 2 }))).GetProperty("outcome").GetString());
        // Nothing was carried over here, so there is no note to put away, and saying so changes nothing.
        var shown = await JsonAsync(await admin.PostAsync($"{path}/carried-over-note/put-away", new { }));
        Assert.All(shown.GetProperty("kinds").EnumerateArray(), k => Assert.Equal(("Off", JsonValueKind.Null), (k.GetProperty("position").GetString(), k.GetProperty("carriedOverFrom").ValueKind)));
        var history = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/history"))).EnumerateArray().Take(5).Select(h => h.GetProperty("summary").GetString()).ToList();
        Assert.Equal(
            [
                "Draft reports from calls: set to a person decides.",
                "Dispatch's corrections to reports: the proposal that waited for a second person was taken back.",
                "Dispatch's corrections to reports: accept clean ones automatically (largest change of a time 24 hours) proposed; it waits for a second person.",
                "Draft reports from calls: set to accept clean ones automatically, confirmed as it was proposed.",
                "Draft reports from calls: accept clean ones automatically proposed; it waits for a second person.",
            ], history);
    }

    [Fact]
    public async Task The_limits_are_set_and_proposed_over_http_and_a_stop_is_shown_and_started_again()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        var path = $"{Connections}/{connection}/acceptance";

        // As a new connection has them, with their bounds; nothing is stopped.
        var shown = await JsonAsync(await admin.GetAsync(path));
        var limits = shown.GetProperty("limits");
        Assert.Equal((30, 5, 1000, 3, 1, 10, 20, 5, 0, JsonValueKind.Null, JsonValueKind.Null),
            (limits.GetProperty("hourlyLimit").GetInt32(), limits.GetProperty("hourlyMinimum").GetInt32(), limits.GetProperty("hourlyMaximum").GetInt32(),
                limits.GetProperty("overruledLimit").GetInt32(), limits.GetProperty("overruledMinimum").GetInt32(), limits.GetProperty("overruledMaximum").GetInt32(),
                limits.GetProperty("overruledOfLatest").GetInt32(), limits.GetProperty("errorsInARow").GetInt32(), limits.GetProperty("revision").GetInt32(),
                limits.GetProperty("proposal").ValueKind, shown.GetProperty("stop").ValueKind));

        // No second person required: a higher limit holds at once. A number out of its bounds or left out is refused on its field.
        var set = await JsonAsync(await admin.PutAsync($"{path}/limits", new { hourlyLimit = 400, overruledLimit = 2, expectedRevision = 0 }));
        Assert.Equal(("Set", 400, 2, 1),
            (set.GetProperty("outcome").GetString(), set.GetProperty("acceptance").GetProperty("limits").GetProperty("hourlyLimit").GetInt32(),
                set.GetProperty("acceptance").GetProperty("limits").GetProperty("overruledLimit").GetInt32(),
                set.GetProperty("acceptance").GetProperty("limits").GetProperty("revision").GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"{path}/limits", new { hourlyLimit = 1001, overruledLimit = 2, expectedRevision = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"{path}/limits", new { overruledLimit = 2, expectedRevision = 1 })).StatusCode);
        Assert.Equal("concurrency",
            (await JsonAsync(await admin.PutAsync($"{path}/limits", new { hourlyLimit = 40, overruledLimit = 2, expectedRevision = 0 }), HttpStatusCode.Conflict)).GetProperty("code").GetString());

        // With a second person required, the same person's higher limit waits for somebody else.
        Assert.True((await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.InterfaceSecondPersonActivates}", new { value = "On" })).IsSuccessStatusCode);
        var proposed = await JsonAsync(await admin.PutAsync($"{path}/limits", new { hourlyLimit = 500, overruledLimit = 2, expectedRevision = 1 }));
        var waiting = proposed.GetProperty("acceptance").GetProperty("limits");
        Assert.Equal(("Proposed", 400, 500, true),
            (proposed.GetProperty("outcome").GetString(), waiting.GetProperty("hourlyLimit").GetInt32(),
                waiting.GetProperty("proposal").GetProperty("hourlyLimit").GetInt32(), waiting.GetProperty("proposal").GetProperty("proposedByMe").GetBoolean()));
        Assert.Equal("interface.second-person",
            (await JsonAsync(await admin.PostAsync($"{path}/limits/confirm", new { expectedRevision = 2 }), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var confirmed = (await JsonAsync(await second.PostAsync($"{path}/limits/confirm", new { expectedRevision = 2 }))).GetProperty("limits");
        Assert.Equal((500, 3, JsonValueKind.Null),
            (confirmed.GetProperty("hourlyLimit").GetInt32(), confirmed.GetProperty("revision").GetInt32(), confirmed.GetProperty("proposal").ValueKind));
        await JsonAsync(await admin.PutAsync($"{path}/limits", new { hourlyLimit = 600, overruledLimit = 2, expectedRevision = 3 }));
        var back = (await JsonAsync(await second.DeleteAsync($"{path}/limits/proposal?expectedRevision=4"))).GetProperty("limits");
        Assert.Equal((500, JsonValueKind.Null), (back.GetProperty("hourlyLimit").GetInt32(), back.GetProperty("proposal").ValueKind));
        Assert.Equal("interface.acceptance.no-proposal",
            (await JsonAsync(await second.DeleteAsync($"{path}/limits/proposal?expectedRevision=5"), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());

        // Nothing is stopped, so there is nothing to start again.
        Assert.Equal("interface.acceptance.not-stopped",
            (await JsonAsync(await admin.PostAsync($"{path}/resume", new { reason = "CauseFixed" }), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());

        // Drafts on (proposed and confirmed), then a new matching put live with nothing said: acceptance stops, and the page is told why.
        await JsonAsync(await admin.PutAsync($"{path}/report-draft", new { position = "On", expectedRevision = 0 }));
        await JsonAsync(await second.PostAsync($"{path}/report-draft/confirm", new { expectedRevision = 1 }));
        var draft = await JsonAsync(await admin.PostAsync($"{Connections}/{connection}/mappings", new { messageTypeKey = "call-for-service", messageTypeVersion = 1 }),
            HttpStatusCode.Created);
        var mapping = $"{Connections}/{connection}/mappings/{draft.GetProperty("version").GetProperty("id").GetGuid()}";
        static long Revision(JsonElement m) => m.GetProperty("version").GetProperty("revision").GetInt64();
        var saved = await JsonAsync(await admin.PutAsync($"{mapping}/lines", new { lines = Lines, expectedRevision = Revision(draft) }));
        await JsonAsync(await second.PostAsync($"{mapping}/put-live", new { expectedRevision = Revision(saved) }));
        shown = await JsonAsync(await admin.GetAsync(path));
        var stop = shown.GetProperty("stop");
        Assert.Equal((true, "MappingChanged", false, 0, 5),
            (shown.GetProperty("stopped").GetBoolean(), stop.GetProperty("reason").GetString(), stop.GetProperty("agreementDue").GetBoolean(),
                stop.GetProperty("leftWaiting").GetInt32(), stop.GetProperty("resumeReasons").GetArrayLength()));

        // Started again by one person, with a reason of the list and no other.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"{path}/resume", new { reason = "BecauseISaySo" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"{path}/resume", new { })).StatusCode);
        var again = await JsonAsync(await admin.PostAsync($"{path}/resume", new { reason = "MappingChecked" }));
        var started = again.GetProperty("acceptance");
        // Nothing came while it was stopped, so there is nothing to confirm.
        Assert.Equal(JsonValueKind.Null, again.GetProperty("batch").ValueKind);
        Assert.Equal((false, JsonValueKind.Null), (started.GetProperty("stopped").GetBoolean(), started.GetProperty("stop").ValueKind));
        var history = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/history"))).EnumerateArray().Take(2).Select(h => h.GetProperty("summary").GetString()).ToList();
        Assert.Equal("Automatic acceptance started again: the new matching was checked against real messages.", history[0]);
        Assert.StartsWith("Automatic acceptance stopped: a new matching of", history[1]);

        // And with "acceptance goes on" said, the next version stops nothing.
        draft = await JsonAsync(await admin.PostAsync($"{Connections}/{connection}/mappings", new { messageTypeKey = "call-for-service", messageTypeVersion = 1 }),
            HttpStatusCode.Created);
        mapping = $"{Connections}/{connection}/mappings/{draft.GetProperty("version").GetProperty("id").GetGuid()}";
        saved = await JsonAsync(await admin.PutAsync($"{mapping}/lines", new { lines = Lines, expectedRevision = Revision(draft) }));
        await JsonAsync(await second.PostAsync($"{mapping}/put-live", new { expectedRevision = Revision(saved), acceptanceGoesOn = true }));
        Assert.False((await JsonAsync(await admin.GetAsync(path))).GetProperty("stopped").GetBoolean());

        // Someone who may set the matching but not turn a connection on reads the limits and changes nothing.
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        foreach (var refused in new[]
                 {
                     await reader.PutAsync($"{path}/limits", new { hourlyLimit = 40, overruledLimit = 2, expectedRevision = 5 }),
                     await reader.PostAsync($"{path}/limits/confirm", new { expectedRevision = 5 }),
                     await reader.DeleteAsync($"{path}/limits/proposal?expectedRevision=5"),
                     await reader.PostAsync($"{path}/resume", new { reason = "CauseFixed" }),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("0")]
    public async Task The_queue_is_not_asked_for_a_kind_this_release_cannot_read(string kind)
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));

        var refused = await JsonAsync(await supervisor.GetAsync($"{Suggestions}?kind={kind}"), HttpStatusCode.BadRequest);

        Assert.True(refused.GetProperty("errors").TryGetProperty("Kind", out var _));
    }

    [Fact]
    public async Task A_change_needs_the_version_read_and_names_who_holds_the_report()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        await ImportAsync(admin, connection, "26-0001,1,2026-01-05T14:05,THEFT,1 Oak St,,,");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var call = (await JsonAsync(await officer.GetAsync("/api/v1/calls"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var report = (await JsonAsync(await officer.PostAsync($"/api/v1/calls/{call}/reports", new { description = "Started from the call" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        await ImportAsync(admin, connection, "26-0001,2,2026-01-05T13:45,THEFT,1 Oak St,,,");

        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var item = Assert.Single(await ItemsAsync(supervisor, $"?callId={call}&kind=ReportChange"));
        var path = $"{Suggestions}/{Id(item)}";
        var version = (await JsonAsync(await supervisor.GetAsync(path))).GetProperty("report").GetProperty("version").GetGuid();
        var missing = await JsonAsync(await supervisor.PostAsync($"{path}/accept", new { revision = 1 }), HttpStatusCode.BadRequest);
        Assert.True(missing.GetProperty("errors").TryGetProperty("ExpectedVersion", out var _));

        Assert.True((await officer.PostAsync($"{Incidents}/{report}/lock", new { })).IsSuccessStatusCode);
        var locked = await JsonAsync(await supervisor.PostAsync($"{path}/accept", new { revision = 1, expectedVersion = version }), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", locked.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(locked.GetProperty("lockedBy").GetProperty("displayName").GetString()));
        Assert.Equal("Locked", (await JsonAsync(await supervisor.GetAsync(path))).GetProperty("suggestion").GetProperty("lastRefusal").GetString());

        Assert.True((await officer.DeleteAsync($"{Incidents}/{report}/lock")).IsSuccessStatusCode);
        version = (await JsonAsync(await supervisor.GetAsync(path))).GetProperty("report").GetProperty("version").GetGuid();
        Assert.Equal(report, (await JsonAsync(await supervisor.PostAsync($"{path}/accept", new { revision = 1, expectedVersion = version }))).GetProperty("incidentId").GetGuid());
        Assert.Equal("2026-01-05T19:45:00Z", (await JsonAsync(await officer.GetAsync($"{Incidents}/{report}"))).GetProperty("reportedOn").GetString());
    }

    [Fact]
    public async Task The_queue_is_closed_to_other_roles_and_agencies_and_needs_the_token()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        await ImportAsync(admin, connection, Needed("26-0001"));
        var path = $"{Suggestions}/{Id(Assert.Single(await ItemsAsync(admin)))}";

        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        foreach (var address in new[] { Suggestions, $"{Suggestions}/counts", path })
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(address)).StatusCode);
        foreach (var act in new[] { "accept", "reject", "undo" })
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"{path}/{act}", new { revision = 1, reason = "NoReportNeeded" })).StatusCode);

        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        Assert.Empty(await ItemsAsync(elsewhere));
        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.GetAsync(path)).StatusCode);
        foreach (var act in new[] { "accept", "reject", "undo" })
            Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.PostAsync($"{path}/{act}", new { revision = 1, reason = "NoReportNeeded" })).StatusCode);

        using var bare = new HttpRequestMessage(HttpMethod.Post, $"{path}/accept") { Content = new StringContent("{\"revision\":1}", Encoding.UTF8, "application/json") };
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Http.SendAsync(bare)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{Suggestions}?view=Everything")).StatusCode);
        Assert.Single(await ItemsAsync(admin));
    }

    [Fact]
    public async Task A_report_with_the_calls_number_is_linked_to_the_call()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        await ImportAsync(admin, connection, Needed("26-0001"));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var call = (await JsonAsync(await officer.GetAsync("/api/v1/calls"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        async Task<Guid> WriteAsync(string number) => (await JsonAsync(
            await officer.PostAsync(Incidents, new { cfsNum = number }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var links = $"/api/v1/calls/{call}/links";

        var other = await JsonAsync(await officer.PostAsync(links, new { incidentId = await WriteAsync("26-0009") }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("call.link.other-number", other.GetProperty("code").GetString());
        var report = await WriteAsync("26-0001");
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync(links, new { incidentId = report })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync(links, new { incidentId = report })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.PostAsync(links, new { incidentId = Guid.NewGuid() })).StatusCode);
        Assert.Equal([report], (await JsonAsync(await officer.GetAsync($"/api/v1/calls/{call}"))).GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("incidentId").GetGuid()));
        Assert.Empty(await ItemsAsync(admin));
        Assert.Empty((await JsonAsync(await officer.GetAsync($"{Incidents}/{report}/sources"))).EnumerateArray());
    }
}
