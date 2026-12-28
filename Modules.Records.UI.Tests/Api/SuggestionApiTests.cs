using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The review queue over HTTP (roadmap 1G.0 PR 5b) against the real host: a dispatch file's calls suggest reports, a supervisor reads,
/// accepts, rejects and undoes them, the refusals and their codes, an existing report linked to its call, and the drafts started by themselves (D17).
/// </summary>
public sealed class SuggestionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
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
    public async Task With_the_agencys_choice_on_a_draft_waits_for_the_officer_and_the_rest_says_why_not()
    {
        var (agency, admin, connection) = await DispatchAsync(officerFrom: "badge");
        using var _ = admin;
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/crosswalks/agency-officer/entries",
            new { theirValue = "412", disposition = "MapTo", ourValue = account.UserId.ToString("D") }));
        Assert.True((await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.InterfaceCallDrafts}", new { value = "On" })).IsSuccessStatusCode);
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
    public async Task A_connection_set_to_accept_by_itself_corrects_the_report_and_says_that_nobody_did()
    {
        var (agency, admin, connection) = await DispatchAsync();
        using var _ = admin;
        var path = $"{Connections}/{connection}/automatic-acceptance";
        async Task<JsonElement> ShownAsync() => await JsonAsync(await admin.GetAsync($"{Connections}/{connection}"));
        var before = await ShownAsync();
        Assert.Equal((true, false), (before.GetProperty("canAcceptAutomatically").GetBoolean(), before.GetProperty("acceptsAutomatically").GetBoolean()));
        var version = before.GetProperty("version").GetInt64();

        // Turning it on takes the right to turn a connection on, the version read and the token.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        foreach (var client in new[] { officer, auditor })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync(path, new { on = true, expectedVersion = version })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PutAsync(path, new { on = true, expectedVersion = version })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsync(path, new { on = true, expectedVersion = version - 1 })).StatusCode);
        Assert.False((await admin.Http.PutAsync(path, System.Net.Http.Json.JsonContent.Create(new { on = true, expectedVersion = version }))).IsSuccessStatusCode);
        Assert.False((await ShownAsync()).GetProperty("acceptsAutomatically").GetBoolean());
        var on = await JsonAsync(await admin.PutAsync(path, new { on = true, expectedVersion = version }));
        Assert.True(on.GetProperty("acceptsAutomatically").GetBoolean());
        var history = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/history"))).EnumerateArray().First();
        Assert.Equal(("AutomaticAcceptance", "Set to accept incoming data automatically."), (history.GetProperty("kind").GetString(), history.GetProperty("summary").GetString()));

        await ImportAsync(admin, connection, "26-0001,1,2026-01-05T14:05,THEFT,1 Oak St,,,");
        var call = (await JsonAsync(await officer.GetAsync("/api/v1/calls"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var report = (await JsonAsync(await officer.PostAsync($"/api/v1/calls/{call}/reports", new { description = "Started from the call" }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        await ImportAsync(admin, connection, "26-0001,2,2026-01-05T13:45,THEFT,1 Oak St,,,");
        await host.MakeCallDraftsAsync();

        var corrected = await JsonAsync(await officer.GetAsync($"{Incidents}/{report}"));
        Assert.Equal(("2026-01-05T19:45:00Z", "Started from the call"),
            (corrected.GetProperty("reportedOn").GetString(), corrected.GetProperty("details").GetProperty("description").GetString()));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        Assert.Empty(await ItemsAsync(supervisor));
        var item = (await ItemsAsync(supervisor, "?view=Accepted")).Single();
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (item.GetProperty("answeredBy").ValueKind, item.GetProperty("draftedFor").ValueKind));
        var source = (await JsonAsync(await officer.GetAsync($"{Incidents}/{report}/sources"))).EnumerateArray().Single();
        Assert.Equal((false, JsonValueKind.Null, "ReportedOn"),
            (source.GetProperty("madeReport").GetBoolean(), source.GetProperty("acceptedBy").ValueKind, source.GetProperty("fields").EnumerateArray().Single().GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{Suggestions}/{Id(item)}/undo", new { })).StatusCode);
        Assert.Equal("2026-01-05T20:05:00Z", (await JsonAsync(await officer.GetAsync($"{Incidents}/{report}"))).GetProperty("reportedOn").GetString());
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
