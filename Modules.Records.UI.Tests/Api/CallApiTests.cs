using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Calls for service over HTTP (roadmap 1G.0 PR 5a, item 4.6) against the real host: a dispatch file uploaded to a live
/// connection, its calls listed, searched and opened, what the caller said read only by its own route and permission, and a
/// report started from a call; the refusals (413, 415, 422 unreadable or wrong status, 403 by role, 404 across agencies, the
/// antiforgery token); and nothing of the file in the audit trail.
/// </summary>
public sealed class CallApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Connections = "/api/v1/interfaces/connections";
    private const string Calls = "/api/v1/calls";
    private const string Caller = "Quillfeather Marisol", Remark = "Zanzibarred query result", Street = "77 Vellichor Ave";

    private static readonly object[] Lines =
    [
        new { to = "call-number", change = "Copy", from = new[] { "no" } },
        new { to = "received-at", change = "DateTime", from = new[] { "received" }, pattern = "Iso8601" },
        new { to = "type-received", change = "Copy", from = new[] { "type" } },
        new { to = "type-received-code", change = "Crosswalk", from = new[] { "type" } },
        new { to = "address", change = "Copy", from = new[] { "address" } },
        new { to = "caller-name", change = "Copy", from = new[] { "caller" } },
        new { to = "remarks", change = "Copy", from = new[] { "remarks" } },
    ];

    private static byte[] File(params string[] rows) => Encoding.UTF8.GetBytes("no,received,type,address,caller,remarks\n" + string.Join("\n", rows) + "\n");

    private static readonly byte[] Day = File(
        $"26-0001,2026-01-05T14:05,THEFT,{Street},{Caller},{Remark}", "26-0002,2026-01-05T15:00,THEFT,1 Oak St,,", "26-0004,2026-01-05T16:00,RUNAWAY,2 Oak St,,");

    private static async Task<HttpResponseMessage> SendAsync(ApiClient client, string path, byte[] body, string contentType = "text/csv",
        string? contentEncoding = null, bool antiforgery = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (contentEncoding is not null)
            request.Content.Headers.ContentEncoding.Add(contentEncoding);
        if (antiforgery && client.AntiforgeryToken is not null)
            request.Headers.Add("RequestVerificationToken", client.AntiforgeryToken);
        return await client.Http.SendAsync(request);
    }

    /// <summary>A connection to the dispatch file importer, mapped, in test; <paramref name="live"/> puts it live, by a second administrator.</summary>
    private async Task<Guid> DispatchAsync(ApiClient admin, Guid agency, bool live = true)
    {
        var id = (await JsonAsync(await admin.PostAsync(Connections, new { connectorKey = "cad-file-import", name = $"Dispatch {Guid.NewGuid():N}"[..20] }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var draft = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/mappings", new { messageTypeKey = "call-for-service", messageTypeVersion = 1 }),
            HttpStatusCode.Created);
        var mapping = $"{Connections}/{id}/mappings/{draft.GetProperty("version").GetProperty("id").GetGuid()}";
        static long Revision(JsonElement m) => m.GetProperty("version").GetProperty("revision").GetInt64();
        var saved = await JsonAsync(await admin.PutAsync($"{mapping}/lines", new { lines = Lines, expectedRevision = Revision(draft) }));
        await JsonAsync(await admin.PostAsync($"{mapping}/put-live", new { expectedRevision = Revision(saved) }));
        foreach (var (type, ours) in new[] { ("THEFT", "general"), ("RUNAWAY", "about-child") })
            await JsonAsync(await admin.PutAsync($"{Connections}/{id}/crosswalks/call-type/entries", new { theirValue = type, disposition = "MapTo", ourValue = ours }));

        await MoveAsync(admin, id, "start-testing");
        if (live)
        {
            using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
            await MoveAsync(second, id, "activate");
        }
        return id;
    }

    private static async Task MoveAsync(ApiClient client, Guid id, string to)
    {
        var version = (await JsonAsync(await client.GetAsync($"{Connections}/{id}"))).GetProperty("version").GetInt64();
        Assert.True((await client.PostAsync($"{Connections}/{id}/{to}", new { expectedVersion = version })).IsSuccessStatusCode);
    }

    private static string?[] Numbers(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("callNumber").GetString()).ToArray();

    [Fact]
    public async Task A_days_file_is_imported_its_calls_read_and_a_report_started_from_one()
    {
        var agency = Guid.NewGuid();
        var importer = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(importer);
        var id = await DispatchAsync(admin, agency);
        Assert.Equal([id], (await JsonAsync(await admin.GetAsync("/api/v1/interfaces/file-connections"))).EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));

        var accepted = await SendAsync(admin, $"{Connections}/{id}/files", Day, "text/csv; charset=utf-8");
        var receipt = await JsonAsync(accepted, HttpStatusCode.Accepted);
        var batchPath = $"/api/v1/interfaces/batches/{receipt.GetProperty("batchId").GetGuid()}";
        Assert.Equal(batchPath, accepted.Headers.Location?.OriginalString);
        Assert.False((await JsonAsync(await admin.GetAsync(batchPath))).GetProperty("finished").GetBoolean());
        await host.ProcessInterfaceMessagesAsync();
        var batch = await JsonAsync(await admin.GetAsync(batchPath));
        Assert.Equal((3, true, "Stored"), (batch.GetProperty("messages").GetInt32(), batch.GetProperty("finished").GetBoolean(),
            batch.GetProperty("counts").EnumerateArray().Single().GetProperty("outcome").GetString()));

        // An officer reads the calls that are not about a child.
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        var listed = await officer.GetAsync(Calls);
        var page = await JsonAsync(listed);
        Assert.Equal(["26-0002", "26-0001"], Numbers(page));
        Assert.Equal(["26-0001"], Numbers(await JsonAsync(await officer.PostAsync($"{Calls}/search", new { search = "vellichor" }))));
        Assert.Equal(["26-0001", "26-0002"], Numbers(await JsonAsync(await officer.GetAsync($"{Calls}?receivedFrom=2026-01-05&receivedTo=2026-01-05&reportNeed=NotSaid&sort=num&descending=false"))));
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.GetAsync($"{Calls}?sort=caller")).StatusCode);

        var call = page.GetProperty("items")[1];
        var callPath = $"{Calls}/{call.GetProperty("id").GetGuid()}";
        Assert.True(call.GetProperty("hasCaller").GetBoolean() && call.GetProperty("hasRemarks").GetBoolean());
        var opened = await JsonAsync(await officer.GetAsync(callPath));
        Assert.DoesNotContain(Remark, page.GetRawText() + opened.GetRawText());
        Assert.DoesNotContain("Quillfeather", page.GetRawText() + opened.GetRawText());

        var started = await officer.PostAsync($"{callPath}/reports", new { description = "Started from the call" });
        var report = await JsonAsync(started, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/incidents/{report.GetProperty("id").GetGuid()}", started.Headers.Location?.OriginalString);
        Assert.Equal("26-0001", report.GetProperty("details").GetProperty("cfsNum").GetString());
        Assert.Equal(report.GetProperty("id").GetGuid(),
            (await JsonAsync(await officer.GetAsync(callPath))).GetProperty("reports").EnumerateArray().Single().GetProperty("incidentId").GetGuid());

        var breaks = await JsonAsync(await admin.GetAsync($"{Connections}/{id}/numbering-breaks?from=2026-01-05&to=2026-01-05"));
        Assert.Equal(("26-0003", 1), (breaks.GetProperty("breaks").EnumerateArray().Single().GetProperty("firstMissing").GetString(),
            breaks.GetProperty("breaks")[0].GetProperty("missing").GetInt32()));

        // The upload is recorded by name; the call's opening names the call, and the report's start the report; nothing of the file is there.
        Assert.Contains(await host.AuditRowsForAsync(importer.UserId), r => r.RequestName == "ImportInterfaceFileCommand");
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Contains(rows, r => r.RequestName == "GetCallQuery" && r.RecordType == "CallForService");
        var reportId = report.GetProperty("id").GetGuid();
        Assert.Contains(rows, r => r.ActionType == "CallLinked" && r.Payload.Contains(reportId.ToString(), StringComparison.OrdinalIgnoreCase));
        // What the officer typed to search is kept, as for any search; what dispatch sent is not.
        foreach (var secret in new[] { "Quillfeather", "Zanzibarred", "Vellichor" })
            Assert.Equal(0, await host.AuditRowsContainingAsync(secret));
    }

    [Fact]
    public async Task The_caller_and_remarks_take_their_own_permission_and_each_reading_is_recorded()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var id = await DispatchAsync(admin, agency);
        await JsonAsync(await SendAsync(admin, $"{Connections}/{id}/files", Day), HttpStatusCode.Accepted);
        await host.ProcessInterfaceMessagesAsync();

        // Which default roles hold call.remarks is RolePermissions' to say; the route follows it.
        var held = new[] { RoleNames.Officer, RoleNames.Investigator, RoleNames.Supervisor, RoleNames.Records, RoleNames.Admin }
            .ToLookup(role => RolePermissions.For(role).Contains(Permissions.CallRemarks));
        Assert.NotEmpty(held[true]);
        Assert.NotEmpty(held[false]);
        var reader = await host.CreateUserAsync(held[true].First(), agency);
        using var may = await host.SignedInAsync(reader);
        var call = (await JsonAsync(await may.PostAsync($"{Calls}/search", new { search = "26-0001" }))).GetProperty("items")[0].GetProperty("id").GetGuid();

        var remarks = await JsonAsync(await may.GetAsync($"{Calls}/{call}/remarks"));
        Assert.Equal((Caller, Remark), (remarks.GetProperty("callerName").GetString(), remarks.GetProperty("remarks").GetString()));
        Assert.Contains(await host.AuditRowsForAsync(reader.UserId), r => r.RequestName == "GetCallRemarksQuery" && r.RecordType == "CallForService");
        Assert.Equal(0, await host.AuditRowsContainingAsync(Remark));

        using var mayNot = await host.SignedInAsync(await host.CreateUserAsync(held[false].First(), agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await mayNot.GetAsync($"{Calls}/{call}/remarks")).StatusCode);
    }

    [Fact]
    public async Task A_file_too_large_of_another_type_compressed_unreadable_or_without_the_token_is_refused()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var id = await DispatchAsync(admin, agency);
        var files = $"{Connections}/{id}/files";

        Assert.Equal("too-large", Problem.Code(await Problem.ReadAsync(
            await SendAsync(admin, files, Encoding.UTF8.GetBytes("no\n" + new string('9', 8 * 1024 * 1024))), HttpStatusCode.RequestEntityTooLarge)));
        foreach (var type in new[] { "application/zip", "text/html", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" })
            Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(await SendAsync(admin, files, Day, type), HttpStatusCode.UnsupportedMediaType)));
        Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(
            await SendAsync(admin, files, Day, contentEncoding: "gzip"), HttpStatusCode.UnsupportedMediaType)));
        Assert.Equal("interface.file.unreadable", Problem.Code(await Problem.ReadAsync(
            await SendAsync(admin, files, "[{\"no\":\"1\"},"u8.ToArray(), "application/json"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await SendAsync(admin, files, Day, antiforgery: false), HttpStatusCode.BadRequest)));
        // A live connection takes no test file.
        Assert.Equal("interface.file.status", Problem.Code(await Problem.ReadAsync(
            await SendAsync(admin, $"{Connections}/{id}/test-files", Day), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(0, await host.ProcessInterfaceMessagesAsync());
    }

    [Fact]
    public async Task A_test_files_result_is_read_by_who_may_send_one_and_a_live_files_is_not()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var id = await DispatchAsync(admin, agency, live: false);

        // A role that sets connections up and does not review what live ones bring.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records, [Permissions.InterfaceRead, Permissions.InterfaceConfigure]);
        using var setup = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var sent = await SendAsync(setup, $"{Connections}/{id}/test-files", Day);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        while (await host.ProcessInterfaceMessagesAsync() > 0) { }
        var result = await JsonAsync(await setup.GetAsync(sent.Headers.Location!.OriginalString));
        Assert.Equal(("Tested", 3), (result.GetProperty("counts")[0].GetProperty("outcome").GetString(), result.GetProperty("counts")[0].GetProperty("messages").GetInt32()));
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.GetAsync($"/api/v1/interfaces/batches/{result.GetProperty("batchId").GetGuid()}")).StatusCode);

        var live = await JsonAsync(await SendAsync(admin, $"{Connections}/{await DispatchAsync(admin, agency)}/files", Day), HttpStatusCode.Accepted);
        while (await host.ProcessInterfaceMessagesAsync() > 0) { } // None is left for another test's count.
        Assert.Equal(HttpStatusCode.NotFound, (await setup.GetAsync($"/api/v1/interfaces/test-batches/{live.GetProperty("batchId").GetGuid()}")).StatusCode);
    }

    /// <summary>The message monitor over HTTP (PR 9): a held message found by its cause, opened, and processed again once its code is answered.</summary>
    [Fact]
    public async Task A_held_message_is_found_by_cause_opened_and_processed_again()
    {
        const string Monitor = "/api/v1/interfaces/messages";
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(account);
        var id = await DispatchAsync(admin, agency);
        // A call type with no answer is not held: a disposition code is asked for here, by a mapping of its own.
        var draft = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/mappings", new { messageTypeKey = "call-for-service", messageTypeVersion = 1 }), HttpStatusCode.Created);
        var mapping = $"{Connections}/{id}/mappings/{draft.GetProperty("version").GetProperty("id").GetGuid()}";
        var saved = await JsonAsync(await admin.PutAsync($"{mapping}/lines", new
        {
            lines = Lines.Append(new { to = "disposition-code", change = "Crosswalk", from = new[] { "address" } }).ToArray(),
            expectedRevision = draft.GetProperty("version").GetProperty("revision").GetInt64(),
        }));
        await JsonAsync(await admin.PostAsync($"{mapping}/put-live", new { expectedRevision = saved.GetProperty("version").GetProperty("revision").GetInt64() }));
        await JsonAsync(await SendAsync(admin, $"{Connections}/{id}/files", File($"26-0101,2026-01-05T14:05,THEFT,{Street},{Caller},{Remark}")), HttpStatusCode.Accepted);
        while (await host.ProcessInterfaceMessagesAsync() > 0) { }

        var group = (await JsonAsync(await admin.GetAsync($"{Monitor}/groups?connectionId={id}"))).EnumerateArray().Single();
        Assert.Equal(("Held", "UnmatchedCode", 1), (group.GetProperty("outcome").GetString(), group.GetProperty("heldCause").GetString(), group.GetProperty("canProcessAgain").GetInt32()));
        var reasonKey = group.GetProperty("reasonKey").GetString();
        var page = await JsonAsync(await admin.GetAsync($"{Monitor}?connectionId={id}&heldCause=UnmatchedCode&reasonKey={reasonKey}"));
        var message = page.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid();
        var detail = await JsonAsync(await admin.GetAsync($"{Monitor}/{message}"));
        Assert.Equal((JsonValueKind.Null, "Held"), (detail.GetProperty("processAgainRefusal").ValueKind, detail.GetProperty("tries")[0].GetProperty("result").GetString()));
        foreach (var secret in new[] { "Quillfeather", "Zanzibarred", "Vellichor" })
            Assert.DoesNotContain(secret, group.GetRawText() + page.GetRawText() + detail.GetRawText());

        // A default administrator holds interface.content and not call.remarks: they are told, and refused.
        Assert.Contains(Permissions.CallRemarks, detail.GetProperty("contentRefusal").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"{Monitor}/{message}/content")).StatusCode);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records,
            [Permissions.InterfaceRead, Permissions.InterfaceContent, Permissions.CallRead, Permissions.CallRemarks, Permissions.IncidentRead, Permissions.RestrictedJuvenile]);
        var reader = await host.CreateUserAsync(RoleNames.Records, agency);
        using var reads = await host.SignedInAsync(reader);
        var opened = await reads.GetAsync($"{Monitor}/{message}/content");
        Assert.Contains(Remark, (await JsonAsync(opened)).GetRawText());
        Assert.Contains("no-store", opened.Headers.CacheControl?.ToString() ?? "");
        Assert.Contains(await host.AuditRowsForAsync(reader.UserId),
            r => r.RequestName == "GetInterfaceMessageContentQuery" && r.RecordType == "InterfaceMessage" && r.AggregateId == message);
        Assert.Contains(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "GetInterfaceMessageContentQuery");
        Assert.Equal(0, await host.AuditRowsContainingAsync(Remark));

        // Reading it all is not leave to process it again.
        var body = new { connectionId = id, outcome = "Held", heldCause = "UnmatchedCode", reasonKey };
        Assert.Equal(HttpStatusCode.Forbidden, (await reads.PostAsync($"{Monitor}/process-again", body)).StatusCode);
        var listed = (await JsonAsync(await admin.GetAsync($"{Connections}/{id}/crosswalks"))).EnumerateArray()
            .Single(l => l.GetProperty("listKey").GetString() == "call-disposition").GetProperty("entries")[0];
        await JsonAsync(await admin.PutAsync($"{Connections}/{id}/crosswalks/call-disposition/entries", new
        {
            theirValue = Street, disposition = "MapTo", ourValue = "no-report", expectedRevision = listed.GetProperty("revision").GetInt64(),
        }));
        var again = await JsonAsync(await admin.PostAsync($"{Monitor}/process-again", body));
        Assert.Equal((1, 0), (again.GetProperty("messages").GetInt32(), again.GetProperty("left").GetInt32()));
        Assert.Equal("interface.message.not-held", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync($"{Monitor}/{message}/process-again", new { }), HttpStatusCode.UnprocessableEntity)));
        while (await host.ProcessInterfaceMessagesAsync() > 0) { }
        detail = await JsonAsync(await admin.GetAsync($"{Monitor}/{message}"));
        Assert.Equal(("Stored", "26-0101"), (detail.GetProperty("message").GetProperty("outcome").GetString(), detail.GetProperty("message").GetProperty("callNumber").GetString()));

        var today = (await JsonAsync(await admin.GetAsync($"{Connections}/{id}/traffic?from=2020-01-01&to=2020-01-31"))).GetProperty("rows");
        Assert.Equal(0, today.GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{Connections}/{id}/traffic?from=2020-01-01&to=2020-03-31")).StatusCode);
        Assert.Equal(0, (await JsonAsync(await admin.GetAsync("/api/v1/interfaces/alert"))).GetProperty("problems").GetArrayLength());

        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        foreach (var path in new[] { $"{Monitor}/{message}", $"{Monitor}/{message}/content", $"{Connections}/{id}/traffic?from=2026-01-05&to=2026-01-05" })
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsync($"{Monitor}/{message}/process-again", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsync($"{Monitor}/process-again", body)).StatusCode);
    }

    [Fact]
    public async Task Files_and_calls_are_closed_to_other_roles_and_agencies()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var id = await DispatchAsync(admin, agency);
        await JsonAsync(await SendAsync(admin, $"{Connections}/{id}/files", Day), HttpStatusCode.Accepted);
        await host.ProcessInterfaceMessagesAsync();
        var call = (await JsonAsync(await admin.GetAsync(Calls))).GetProperty("items")[0].GetProperty("id").GetGuid();

        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(officer, $"{Connections}/{id}/files", Day)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(officer, $"{Connections}/{id}/test-files", Day)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"{Connections}/{id}/numbering-breaks?from=2026-01-05&to=2026-01-05")).StatusCode);

        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(outsider, $"{Connections}/{id}/files", Day)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"{Calls}/{call}")).StatusCode);
        Assert.Equal(0, (await JsonAsync(await outsider.GetAsync(Calls))).GetProperty("totalCount").GetInt32());
        using var outside = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await outside.PostAsync($"{Calls}/{call}/reports", new { description = "Not ours" })).StatusCode);

        using var nobody = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync(Calls)).StatusCode);
    }
}
