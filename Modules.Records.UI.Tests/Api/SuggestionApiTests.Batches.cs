using System.Globalization;
using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Data accepted together, over HTTP (roadmap 1G.0 PR 23, second part, automatic acceptance A28): a file that waits for its count and its confirmation, files of any
/// size, messages processed again, what a stop left, and the second person who is needed to do without a second person.
/// </summary>
public sealed partial class SuggestionApiTests
{
    /// <summary>A dispatch connection with drafts on that asks a person about files of more than two records, and the officer its calls name.</summary>
    private async Task<(Guid Agency, ApiClient Admin, Guid Connection)> DraftsOnAskingAboveTwoAsync()
    {
        var (agency, admin, connection) = await DispatchAsync(officerFrom: "badge");
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/crosswalks/agency-officer/entries",
            new { theirValue = "412", disposition = "MapTo", ourValue = officer.UserId.ToString("D") }));
        await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/acceptance/report-draft", new { position = "On", expectedRevision = 0 }));
        await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/acceptance/files", new { anySize = false, largestUnasked = 2, expectedRevision = 0 }));
        return (agency, admin, connection);
    }

    /// <summary>Yesterday's calls, each at an address of its own, for the officer dispatch lists.</summary>
    private static string[] CallsOf(int count, int from = 1, string type = "THEFT") =>
        [Header + ",badge", .. Enumerable.Range(from, count).Select(n => string.Create(CultureInfo.InvariantCulture,
            $"26-{n:0000},1,{DateTime.UtcNow.AddDays(-1):yyyy-MM-dd'T'HH:mm},{type},{n} Vellichor Ave,RPT,{Caller},{Remark},412"))];

    private static async Task<JsonElement> OnlyBatchAsync(ApiClient client, Guid connection) =>
        Assert.Single((await JsonAsync(await client.GetAsync($"{Connections}/{connection}/acceptance/batches"))).EnumerateArray());

    private static (string?, int?, int?) Counted(JsonElement batch) =>
        (batch.GetProperty("state").GetString(), Number(batch, "reports"), Number(batch, "corrections"));

    private static int? Number(JsonElement of, string property) => of.GetProperty(property) is { ValueKind: JsonValueKind.Number } value ? value.GetInt32() : null;

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode status) => (await JsonAsync(response, status)).GetProperty("code").GetString();

    [Fact]
    public async Task A_supervisor_confirms_the_count_of_an_uploaded_file_and_the_engine_takes_it()
    {
        var (agency, admin, connection) = await DraftsOnAskingAboveTwoAsync();
        using var _ = admin;
        await ImportFileAsync(admin, connection, CallsOf(4));
        var id = (await OnlyBatchAsync(admin, connection)).GetProperty("id").GetGuid();
        var confirm = $"/api/v1/interfaces/batches/{id}/confirm";
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        // Still being decided, and then counted: the file's own page has it, for whoever uploads files.
        Assert.Equal("interface.acceptance.batch-counting", await CodeAsync(await supervisor.PostAsync(confirm, new { reports = 4, corrections = 0 }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal(4, await host.MakeCallDraftsAsync());
        var file = await JsonAsync(await supervisor.GetAsync($"/api/v1/interfaces/batches/{id}"));
        var batch = file.GetProperty("acceptance");
        Assert.Equal(("WaitsForConfirmation", 4, 0), Counted(batch));
        Assert.Equal((true, "File", JsonValueKind.Null),
            (batch.GetProperty("mayConfirm").GetBoolean(), batch.GetProperty("origin").GetString(), batch.GetProperty("letThrough").ValueKind));

        Assert.Equal("concurrency", await CodeAsync(await supervisor.PostAsync(confirm, new { reports = 3, corrections = 0 }), HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.BadRequest, (await supervisor.PostAsync(confirm, new { reports = 4 })).StatusCode);
        Assert.False((await supervisor.Http.PostAsync(confirm, System.Net.Http.Json.JsonContent.Create(new { reports = 4, corrections = 0 }))).IsSuccessStatusCode);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync(confirm, new { reports = 4, corrections = 0 })).StatusCode);
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsync(confirm, new { reports = 4, corrections = 0 })).StatusCode);
        // Nor is a file found where a stop's or a replay's batch is confirmed.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"{Connections}/{connection}/acceptance/batches/{id}/confirm", new { reports = 4, corrections = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/interfaces/messages/batches/{id}/confirm", new { reports = 4, corrections = 0 })).StatusCode);

        Assert.True((await supervisor.PostAsync(confirm, new { reports = 4, corrections = 0 })).IsSuccessStatusCode);
        Assert.Equal(4, await host.MakeCallDraftsAsync());

        batch = await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/acceptance/batches/{id}"));
        Assert.Equal(("Done", 4, 4, "Confirmed"),
            (batch.GetProperty("state").GetString(), Number(batch, "reports"), Number(batch, "reportsMade"), batch.GetProperty("letThrough").GetString()));
        Assert.Equal("interface.acceptance.batch-let-through", await CodeAsync(await supervisor.PostAsync(confirm, new { reports = 4, corrections = 0 }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Connections}/{connection}/acceptance/batches/{Guid.NewGuid()}")).StatusCode);
        // The queue tells what nobody answered from what a person did, and refuses another word.
        Assert.Equal(4, (await ItemsAsync(supervisor, "?view=Accepted&answered=Automatically")).Length);
        Assert.Empty(await ItemsAsync(supervisor, "?view=Accepted&answered=APerson"));
        Assert.Equal(HttpStatusCode.BadRequest, (await supervisor.GetAsync(Suggestions + "?answered=Nobody")).StatusCode);
        // A batch holds counts and no record.
        Assert.DoesNotContain("26-0001", batch.GetRawText() + file.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_of_any_size_are_proposed_and_confirmed_over_http_and_then_ask_nobody()
    {
        var (agency, admin, connection) = await DraftsOnAskingAboveTwoAsync();
        using var _ = admin;
        var path = $"{Connections}/{connection}/acceptance";
        var files = (await JsonAsync(await admin.GetAsync(path))).GetProperty("files");
        Assert.Equal((false, 2, 1, 1000, 30, 1, JsonValueKind.Null),
            (files.GetProperty("anySize").GetBoolean(), files.GetProperty("largestUnasked").GetInt32(), files.GetProperty("minimum").GetInt32(), files.GetProperty("maximum").GetInt32(),
                files.GetProperty("default").GetInt32(), files.GetProperty("revision").GetInt32(), files.GetProperty("proposal").ValueKind));
        foreach (var body in new object[] { new { anySize = false, largestUnasked = 1001, expectedRevision = 1 }, new { anySize = false, expectedRevision = 1 }, new { largestUnasked = 5, expectedRevision = 1 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"{path}/files", body)).StatusCode);
        Assert.Equal("concurrency", await CodeAsync(await admin.PutAsync($"{path}/files", new { anySize = true, largestUnasked = 2, expectedRevision = 0 }), HttpStatusCode.Conflict));

        Assert.True((await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.InterfaceSecondPersonActivates}", new { value = "On" })).IsSuccessStatusCode);
        var proposed = await JsonAsync(await admin.PutAsync($"{path}/files", new { anySize = true, largestUnasked = 2, expectedRevision = 1 }));
        files = proposed.GetProperty("acceptance").GetProperty("files");
        Assert.Equal(("Proposed", false, true, true),
            (proposed.GetProperty("outcome").GetString(), files.GetProperty("anySize").GetBoolean(), files.GetProperty("proposal").GetProperty("anySize").GetBoolean(),
                files.GetProperty("proposal").GetProperty("proposedByMe").GetBoolean()));
        Assert.Equal("interface.second-person", await CodeAsync(await admin.PostAsync($"{path}/files/confirm", new { expectedRevision = 2 }), HttpStatusCode.UnprocessableEntity));
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        files = (await JsonAsync(await second.PostAsync($"{path}/files/confirm", new { expectedRevision = 2 }))).GetProperty("files");
        Assert.Equal((true, 3), (files.GetProperty("anySize").GetBoolean(), files.GetProperty("revision").GetInt32()));
        Assert.Equal("interface.acceptance.no-proposal",
            await CodeAsync(await second.DeleteAsync($"{path}/files/proposal?expectedRevision=3"), HttpStatusCode.UnprocessableEntity));

        await ImportFileAsync(admin, connection, CallsOf(5));
        Assert.Equal(5, await host.MakeCallDraftsAsync());

        var batch = await OnlyBatchAsync(admin, connection);
        Assert.Equal(("Done", "NoPersonNeeded", 5, false),
            (batch.GetProperty("state").GetString(), batch.GetProperty("letThrough").GetString(), batch.GetProperty("reportsMade").GetInt32(), batch.GetProperty("mayConfirm").GetBoolean()));
        var week = (await JsonAsync(await admin.GetAsync(path))).GetProperty("week");
        Assert.Equal((5, 0, 0), (week.GetProperty("accepted").GetInt32(), week.GetProperty("leftToPerson").GetInt32(), week.GetProperty("undone").GetInt32()));

        // Who may not turn a connection on sets none of it.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        foreach (var refused in new[]
                 {
                     await supervisor.PutAsync($"{path}/files", new { anySize = false, largestUnasked = 2, expectedRevision = 3 }),
                     await supervisor.PostAsync($"{path}/files/confirm", new { expectedRevision = 3 }), await supervisor.DeleteAsync($"{path}/files/proposal?expectedRevision=3"),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task What_a_stop_left_comes_back_with_starting_again_and_messages_processed_again_are_confirmed_too()
    {
        var (_, admin, connection) = await DraftsOnAskingAboveTwoAsync();
        using var _1 = admin;
        var path = $"{Connections}/{connection}/acceptance";
        await JsonAsync(await admin.PutAsync($"{path}/files", new { anySize = true, largestUnasked = 2, expectedRevision = 1 }));
        // A new matching with nothing said stops acceptance, and a file comes.
        static long Revision(JsonElement m) => m.GetProperty("version").GetProperty("revision").GetInt64();
        var draft = await JsonAsync(await admin.PostAsync($"{Connections}/{connection}/mappings", new { messageTypeKey = "call-for-service", messageTypeVersion = 1 }), HttpStatusCode.Created);
        var mapping = $"{Connections}/{connection}/mappings/{draft.GetProperty("version").GetProperty("id").GetGuid()}";
        var saved = await JsonAsync(await admin.PutAsync($"{mapping}/lines",
            new { lines = (object[])[.. Lines, new { to = "officer", change = "Crosswalk", from = new[] { "badge" } }], expectedRevision = Revision(draft) }));
        await JsonAsync(await admin.PostAsync($"{mapping}/put-live", new { expectedRevision = Revision(saved) }));
        await ImportFileAsync(admin, connection, CallsOf(3));
        Assert.Equal(3, await host.MakeCallDraftsAsync());
        Assert.Equal(3, (await JsonAsync(await admin.GetAsync(path))).GetProperty("stop").GetProperty("leftWaiting").GetInt32());

        var again = await JsonAsync(await admin.PostAsync($"{path}/resume", new { reason = "MappingChecked" }));

        Assert.False(again.GetProperty("acceptance").GetProperty("stopped").GetBoolean());
        var left = again.GetProperty("batch");
        Assert.Equal(("WaitsForConfirmation", 3, 0), Counted(left));
        Assert.Equal("StartedAgain", left.GetProperty("origin").GetString());
        var confirmed = await JsonAsync(await admin.PostAsync($"{path}/batches/{left.GetProperty("id").GetGuid()}/confirm", new { reports = 3, corrections = 0 }));
        Assert.Equal(("Accepting", 3, 0), Counted(confirmed));
        Assert.Equal(3, await host.MakeCallDraftsAsync());

        // Three calls of a type nobody has answered are held; once it is answered they are processed again, and wait for their count.
        await ImportFileAsync(admin, connection, CallsOf(3, from: 10, type: "WELFARE CHK"));
        var met = (await JsonAsync(await admin.GetAsync($"{Connections}/{connection}/crosswalks"))).EnumerateArray()
            .SelectMany(list => list.GetProperty("entries").EnumerateArray()).Single(e => e.GetProperty("theirValue").GetString() == "WELFARE CHK");
        await JsonAsync(await admin.PutAsync($"{Connections}/{connection}/crosswalks/call-type/entries",
            new { theirValue = "WELFARE CHK", disposition = "MapTo", ourValue = "general", expectedRevision = met.GetProperty("revision").GetInt64() }));
        var group = Assert.Single((await JsonAsync(await admin.GetAsync("/api/v1/interfaces/messages/groups"))).EnumerateArray(), g => g.GetProperty("outcome").GetString() == "Held");
        var sent = await JsonAsync(await admin.PostAsync("/api/v1/interfaces/messages/process-again",
            new { connectionId = connection, outcome = "Held", heldCause = group.GetProperty("heldCause").GetString(), reasonKey = group.GetProperty("reasonKey").GetString() }));
        var batch = sent.GetProperty("acceptanceBatchId").GetGuid();
        await host.ProcessInterfaceMessagesAsync();
        Assert.Equal(3, await host.MakeCallDraftsAsync());
        Assert.Equal(("WaitsForConfirmation", 3, 0), Counted(await JsonAsync(await admin.GetAsync($"{path}/batches/{batch}"))));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/interfaces/messages/batches/{batch}/confirm", new { reports = 3, corrections = 0 })).StatusCode);
        Assert.Equal(3, await host.MakeCallDraftsAsync());
        Assert.Equal(6, (await JsonAsync(await admin.GetAsync(path))).GetProperty("week").GetProperty("accepted").GetInt32());
    }

    [Fact]
    public async Task Doing_without_a_second_person_takes_a_second_person_over_http()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        const string path = "/api/v1/interfaces/second-person", setting = "/api/v1/configuration/settings/" + ConfigurationKeys.InterfaceSecondPersonActivates;
        Assert.False((await JsonAsync(await admin.GetAsync(path))).GetProperty("required").GetBoolean());
        Assert.Equal("configuration.no-proposal", await CodeAsync(await admin.PostAsync($"{path}/end", new { }), HttpStatusCode.UnprocessableEntity));
        Assert.True((await admin.PutAsync(setting, new { value = "On" })).IsSuccessStatusCode);

        // The setting's own ways out refuse it.
        Assert.Equal("configuration.second-person", await CodeAsync(await admin.PutAsync(setting, new { value = "Off" }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("configuration.second-person", await CodeAsync(await admin.DeleteAsync(setting), HttpStatusCode.UnprocessableEntity));

        var proposal = (await JsonAsync(await admin.PostAsync($"{path}/end", new { }))).GetProperty("endProposal");
        var at = proposal.GetProperty("proposedAtUtc").GetDateTime();
        Assert.True(proposal.GetProperty("byMe").GetBoolean());
        Assert.Equal("configuration.second-person", await CodeAsync(await admin.PostAsync($"{path}/end/confirm", new { proposedAtUtc = at }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await second.DeleteAsync($"{path}/end"))).GetProperty("endProposal").ValueKind);

        at = (await JsonAsync(await admin.PostAsync($"{path}/end", new { }))).GetProperty("endProposal").GetProperty("proposedAtUtc").GetDateTime();
        Assert.Equal("concurrency", await CodeAsync(await second.PostAsync($"{path}/end/confirm", new { proposedAtUtc = at.AddSeconds(-1) }), HttpStatusCode.Conflict));
        Assert.False((await JsonAsync(await second.PostAsync($"{path}/end/confirm", new { proposedAtUtc = at }))).GetProperty("required").GetBoolean());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"{path}/end", new { })).StatusCode);
    }

    [Fact]
    public async Task A_kind_is_tried_on_what_people_answered_over_http_and_a_trial_read()
    {
        var (_, admin, connection) = await DraftsOnAskingAboveTwoAsync();
        using var _1 = admin;
        var path = $"{Connections}/{connection}/acceptance/report-draft";
        await JsonAsync(await admin.PutAsync(path, new { position = "Trial", expectedRevision = 1 }));
        await ImportFileAsync(admin, connection, CallsOf(2));
        Assert.Equal(2, await host.MakeCallDraftsAsync());
        var item = (await ItemsAsync(admin))[0];
        Assert.True((await admin.PostAsync($"{Suggestions}/{Id(item)}/reject", new { revision = 1, reason = "NoReportNeeded" })).IsSuccessStatusCode);

        foreach (var (tried, considered, unanswered) in new[]
                 {
                     (await JsonAsync(await admin.GetAsync($"{path}/trial")), 2, 1), (await JsonAsync(await admin.PostAsync($"{path}/look-back", new { })), 1, 0),
                 })
        {
            Assert.Equal((considered, considered, 1, unanswered),
                (tried.GetProperty("considered").GetInt32(), tried.GetProperty("wouldAccept").GetInt32(), tried.GetProperty("rejected").GetInt32(), tried.GetProperty("unanswered").GetInt32()));
            Assert.Equal(Id(item), Assert.Single(tried.GetProperty("disagreements").EnumerateArray()).GetProperty("suggestionId").GetGuid());
        }
        Assert.Equal("interface.acceptance.kind",
            await CodeAsync(await admin.PostAsync($"{Connections}/{connection}/acceptance/places/look-back", new { }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("interface.acceptance.options",
            await CodeAsync(await admin.PostAsync($"{Connections}/{connection}/acceptance/report-correction/look-back",
                new { options = new Dictionary<string, int> { ["largest-time-change-hours"] = 5000 } }), HttpStatusCode.UnprocessableEntity));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{path}/trial?page=0")).StatusCode);
    }
}
