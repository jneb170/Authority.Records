using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The interface engine's mapping, crosswalk and sample over HTTP (roadmap 1G.0 PR 4) against the real host: a sample
/// stored from the raw body and opened, a draft written, previewed and put live, a crosswalk answered, the connection then
/// ready to test; and the refusals (413 past 1 MB, 415 for another type or a compressed body, 422 for a file its connector
/// cannot read, 403 by role, 404 for another agency's connection). The sample's content never reaches the audit trail.
/// </summary>
public sealed class InterfaceMappingApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Connections = "/api/v1/interfaces/connections";
    private const string Name = "Quillfeather";

    private static readonly string Sample =
        "Item Number,When,Type,Title\nA-1,7/4/2026 13:05,P1,lost dog\n" + Name + ",7/5/2026 08:00,P7,found cat\n";

    private static async Task<HttpResponseMessage> UploadAsync(ApiClient client, Guid connectionId, byte[] body, string contentType = "text/csv",
        string? contentEncoding = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{Connections}/{connectionId}/samples/test-item/1") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (contentEncoding is not null)
            request.Content.Headers.ContentEncoding.Add(contentEncoding);
        if (client.AntiforgeryToken is not null)
            request.Headers.Add("RequestVerificationToken", client.AntiforgeryToken);
        return await client.Http.SendAsync(request);
    }

    private static async Task<Guid> ConnectionAsync(ApiClient client) =>
        (await JsonAsync(await client.PostAsync(Connections, new { connectorKey = "test-file", name = $"Mapping bench {Guid.NewGuid():N}"[..24] }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static long Revision(JsonElement mapping) => mapping.GetProperty("version").GetProperty("revision").GetInt64();

    [Fact]
    public async Task A_sample_is_stored_and_opened_a_mapping_written_previewed_and_put_live_and_a_crosswalk_answered()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(account);
        var id = await ConnectionAsync(admin);
        var connection = await JsonAsync(await admin.GetAsync($"{Connections}/{id}"));
        Assert.Equal(["put a mapping live for Test item"], connection.GetProperty("outstandingSteps").EnumerateArray().Select(s => s.GetString()));

        var stored = await JsonAsync(await UploadAsync(admin, id, Encoding.UTF8.GetBytes(Sample), "text/csv; charset=utf-8"));
        Assert.Equal((2, Encoding.UTF8.GetByteCount(Sample)), (stored.GetProperty("itemCount").GetInt32(), stored.GetProperty("sizeBytes").GetInt32()));
        var opened = await JsonAsync(await admin.GetAsync($"{Connections}/{id}/samples/test-item/1"));
        Assert.Equal(["Item Number", "When", "Type", "Title"], opened.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()));
        var suggested = opened.GetProperty("suggestions").EnumerateArray().Select(s => s.GetProperty("line")).ToList();
        Assert.Equal(["Copy", "DateTime", "Crosswalk", "Copy"], suggested.Select(l => l.GetProperty("change").GetString()));
        Assert.Equal("MonthDayYear24Hour", suggested[1].GetProperty("pattern").GetString());

        var draftResponse = await admin.PostAsync($"{Connections}/{id}/mappings", new { messageTypeKey = "test-item", messageTypeVersion = 1 });
        var draft = await JsonAsync(draftResponse, HttpStatusCode.Created);
        var mappingId = draft.GetProperty("version").GetProperty("id").GetGuid();
        Assert.Equal($"{Connections}/{id}/mappings/{mappingId}", draftResponse.Headers.Location?.OriginalString);
        Assert.Equal("Draft", draft.GetProperty("version").GetProperty("status").GetString());
        Assert.Equal(2, draft.GetProperty("sample").GetProperty("itemCount").GetInt32());
        var occurred = draft.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "occurred");
        Assert.Equal(("Instant", "DateTime"), (occurred.GetProperty("kind").GetString(), Assert.Single(occurred.GetProperty("changes").EnumerateArray()).GetString()));

        // The suggested lines, as the editor would take them.
        var lines = suggested.Select(l => JsonSerializer.Deserialize<JsonElement>(l.GetRawText())).ToList();
        var saved = await JsonAsync(await admin.PutAsync($"{Connections}/{id}/mappings/{mappingId}/lines", new { lines, expectedRevision = Revision(draft) }));
        Assert.Empty(saved.GetProperty("beforeLive").EnumerateArray());

        await JsonAsync(await admin.PutAsync($"{Connections}/{id}/crosswalks/test-item-kind/entries",
            new { theirValue = "P1", disposition = "MapTo", ourValue = "urgent" }));
        // The answer is required: one left out never puts the value back to no answer.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"{Connections}/{id}/crosswalks/test-item-kind/entries",
            new { theirValue = "P1", expectedRevision = 1 })).StatusCode);
        var preview = await JsonAsync(await admin.GetAsync($"{Connections}/{id}/mappings/{mappingId}/preview"));
        Assert.Equal(("Held", "UnmatchedCode", 2), (preview.GetProperty("outcome").GetString(), preview.GetProperty("heldCause").GetString(),
            preview.GetProperty("itemCount").GetInt32()));
        Assert.Equal("P7", Assert.Single(preview.GetProperty("unmatchedCodes").EnumerateArray()).GetProperty("theirValue").GetString());
        var kind = preview.GetProperty("items")[0].GetProperty("values").EnumerateArray().Single(v => v.GetProperty("field").GetString() == "kind");
        Assert.Equal(("urgent", "Given"), (kind.GetProperty("value").GetString(), kind.GetProperty("state").GetString()));

        // On what came (PR 15b): nothing has yet, and no version is live to compare with.
        var recent = await JsonAsync(await admin.GetAsync($"{Connections}/{id}/mappings/{mappingId}/recent"));
        Assert.Equal((0, JsonValueKind.Null, JsonValueKind.Null, 0), (recent.GetProperty("messages").GetInt32(), recent.GetProperty("comparedWith").ValueKind,
            recent.GetProperty("oldestUtc").ValueKind, recent.GetProperty("examples").GetArrayLength()));

        var live = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/mappings/{mappingId}/put-live", new { expectedRevision = Revision(saved) }));
        Assert.Equal("Live", live.GetProperty("version").GetProperty("status").GetString());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await admin.GetAsync($"{Connections}/{id}/samples/test-item/1"), HttpStatusCode.NotFound)));
        Assert.Empty((await JsonAsync(await admin.GetAsync($"{Connections}/{id}"))).GetProperty("outstandingSteps").EnumerateArray());

        var crosswalks = await JsonAsync(await admin.GetAsync($"{Connections}/{id}/crosswalks"));
        var entry = Assert.Single(crosswalks[0].GetProperty("entries").EnumerateArray());
        Assert.Equal(("P1", "MapTo", "urgent"), (entry.GetProperty("theirValue").GetString(), entry.GetProperty("disposition").GetString(),
            entry.GetProperty("ourValue").GetString()));
        Assert.Empty((await JsonAsync(await admin.GetAsync($"{Connections}/{id}/unmatched-codes")))[0].GetProperty("entries").EnumerateArray());

        // Nothing of the sample reaches the audit trail: its upload, opening and preview are there by name only.
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Contains(rows, r => r.RequestName == "UploadInterfaceMappingSampleCommand");
        Assert.Contains(rows, r => r.RequestName == "PreviewInterfaceMappingQuery");
        Assert.Contains(rows, r => r.RequestName == "PutInterfaceMappingLiveCommand");
        Assert.Contains(rows, r => r.RequestName == "SetInterfaceCrosswalkEntryCommand");
        Assert.Contains(rows, r => r.RequestName == "GetInterfaceCrosswalksQuery"); // always recorded: it can show values from messages
        Assert.Equal(0, await host.AuditRowsContainingAsync(Name));
        Assert.Equal(0, await host.AuditRowsContainingAsync("found cat"));
    }

    [Fact]
    public async Task A_sample_past_its_size_of_another_type_compressed_or_unreadable_is_refused()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var id = await ConnectionAsync(admin);

        var tooLarge = await UploadAsync(admin, id, Encoding.UTF8.GetBytes("a\n" + new string('x', 1024 * 1024)));
        Assert.Equal("too-large", Problem.Code(await Problem.ReadAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge)));
        foreach (var type in new[] { "application/zip", "text/html", "application/octet-stream" })
            Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(
                await UploadAsync(admin, id, Encoding.UTF8.GetBytes(Sample), type), HttpStatusCode.UnsupportedMediaType)));
        Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(
            await UploadAsync(admin, id, Encoding.UTF8.GetBytes(Sample), contentEncoding: "gzip"), HttpStatusCode.UnsupportedMediaType)));

        var dtd = await UploadAsync(admin, id,
            Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><r><a>&x;</a></r>"), "application/xml");
        Assert.Equal("interface.sample.unreadable", Problem.Code(await Problem.ReadAsync(dtd, HttpStatusCode.UnprocessableEntity)));

        using var request = new HttpRequestMessage(HttpMethod.Put, $"{Connections}/{id}/samples/test-item/1") { Content = new ByteArrayContent("a\n1\n"u8.ToArray()) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await admin.Http.SendAsync(request), HttpStatusCode.BadRequest)));

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await admin.GetAsync($"{Connections}/{id}/samples/test-item/1"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task Mapping_is_closed_to_other_roles_and_agencies()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var id = await ConnectionAsync(admin);
        await JsonAsync(await UploadAsync(admin, id, Encoding.UTF8.GetBytes(Sample)));
        var draft = await JsonAsync(await admin.PostAsync($"{Connections}/{id}/mappings", new { messageTypeKey = "test-item", messageTypeVersion = 1 }),
            HttpStatusCode.Created);
        var mappingId = draft.GetProperty("version").GetProperty("id").GetGuid();

        // An auditor reads the mapping and the crosswalks, and opens no sample and changes nothing.
        Assert.Single((await JsonAsync(await auditor.GetAsync($"{Connections}/{id}/mappings"))).EnumerateArray());
        Assert.Single((await JsonAsync(await auditor.GetAsync($"{Connections}/{id}/crosswalks"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.GetAsync($"{Connections}/{id}/samples/test-item/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.GetAsync($"{Connections}/{id}/mappings/{mappingId}/preview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(auditor, id, Encoding.UTF8.GetBytes(Sample))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await auditor.PostAsync($"{Connections}/{id}/mappings/{mappingId}/put-live", new { expectedRevision = Revision(draft) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PutAsync($"{Connections}/{id}/crosswalks/test-item-kind/entries",
            new { theirValue = "P1", disposition = "Unknown" })).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"{Connections}/{id}/mappings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync($"{Connections}/{id}/crosswalks")).StatusCode);

        foreach (var path in new[]
                 {
                     $"{Connections}/{id}/mappings", $"{Connections}/{id}/mappings/{mappingId}", $"{Connections}/{id}/mappings/{mappingId}/preview",
                     $"{Connections}/{id}/samples/test-item/1", $"{Connections}/{id}/crosswalks", $"{Connections}/{id}/unmatched-codes",
                 })
        {
            var response = await outsider.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
            Assert.DoesNotContain(Name, body, StringComparison.Ordinal);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(outsider, id, Encoding.UTF8.GetBytes(Sample))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await outsider.PostAsync($"{Connections}/{id}/mappings/{mappingId}/put-live", new { expectedRevision = Revision(draft) })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PutAsync($"{Connections}/{id}/crosswalks/test-item-kind/entries",
            new { theirValue = "P1", disposition = "Unknown" })).StatusCode);

        // A body that is not valid, and a domain refusal, by their codes.
        var invalid = await admin.PutAsync($"{Connections}/{id}/mappings/{mappingId}/lines", new
        {
            lines = new[] { new { to = "", change = "Copy", from = new[] { "a" } } }, expectedRevision = Revision(draft),
        });
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(invalid, HttpStatusCode.BadRequest)));
        var notOurs = await admin.PutAsync($"{Connections}/{id}/mappings/{mappingId}/lines", new
        {
            lines = new[] { new { to = "nickname", change = "Copy", from = new[] { "a" } } }, expectedRevision = Revision(draft),
        });
        Assert.Equal("interface.mapping.lines", Problem.Code(await Problem.ReadAsync(notOurs, HttpStatusCode.UnprocessableEntity)));
        var stale = await admin.PostAsync($"{Connections}/{id}/mappings/{mappingId}/discard", new { expectedRevision = Revision(draft) + 5 });
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(stale, HttpStatusCode.Conflict)));
    }
}
