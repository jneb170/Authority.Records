using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 10: <c>GET /incidents/{id}/actions</c> and <c>GET /arrests/{id}/actions</c> say which lifecycle actions the
/// caller may take now, each asked of its own command. The tests hold the answer to the commands: at each step every
/// refused action is sent and refused with the same code, and the action taken next was allowed and goes through.
/// </summary>
public sealed class RecordActionsApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Reason = "Checked by a test";

    private static readonly string[] IncidentLifecycle = ["open", "close", "archive", "void", "reopen", "delete", "restore"];
    private static readonly string[] ArrestLifecycle = ["open", "finalize", "close", "archive", "delete", "restore"];

    [Fact]
    public async Task AnIncidentsActions_FollowItsLifecycle_AndAgreeWithItsCommands()
    {
        var agency = await AgencyOpeningReportsDirectlyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        var path = $"/api/v1/incidents/{id}";

        var draft = await AgreesAsync(supervisor, path, IncidentLifecycle, IncidentCommand);
        Assert.True(draft["open"].Allowed);
        Assert.True(draft["delete"].Allowed);
        Assert.Equal("record.invalid.transition", draft["close"].Code);
        Assert.Equal("incident.void.draft", draft["void"].Code);
        Assert.Equal("incident.reopen.not-closed", draft["reopen"].Code);
        Assert.Equal("action.no-change", draft["restore"].Code);
        // The agency opens reports without review, so the review has nothing to offer.
        Assert.False(draft["submit"].Allowed);
        Assert.False(draft["approve"].Allowed);

        // The officer may open the draft but holds none of the supervisor's permissions to delete or void it.
        var officers = await AgreesAsync(officer, path, IncidentLifecycle, IncidentCommand);
        Assert.True(officers["open"].Allowed);
        Assert.Equal("forbidden", officers["delete"].Code);
        Assert.Equal("forbidden", officers["void"].Code);
        Assert.Equal("forbidden", officers["archive"].Code);

        Assert.Equal("Open", await StatusAfterAsync(supervisor.PostAsync($"{path}/open")));
        var opened = await AgreesAsync(supervisor, path, IncidentLifecycle, IncidentCommand);
        Assert.Equal("action.no-change", opened["open"].Code);
        Assert.True(opened["close"].Allowed);
        Assert.True(opened["void"].Allowed);
        Assert.Equal("incident.delete.not-draft", opened["delete"].Code);

        Assert.Equal("Closed", await StatusAfterAsync(supervisor.PostAsync($"{path}/close")));
        var closed = await AgreesAsync(supervisor, path, IncidentLifecycle, IncidentCommand);
        Assert.Equal("action.no-change", closed["close"].Code);
        Assert.True(closed["reopen"].Allowed);
        Assert.True(closed["archive"].Allowed);

        Assert.Equal("Open", await StatusAfterAsync(supervisor.PostAsync($"{path}/reopen", new { reason = Reason })));
        Assert.Equal("Closed", await StatusAfterAsync(supervisor.PostAsync($"{path}/close")));
        Assert.Equal("Archived", await StatusAfterAsync(supervisor.PostAsync($"{path}/archive")));
        var archived = await AgreesAsync(supervisor, path, IncidentLifecycle, IncidentCommand);
        Assert.Equal("record.archived", archived["archive"].Code);
        Assert.Equal("record.archived", archived["close"].Code);

        if (archived["void"].Allowed)
            Assert.Equal("Voided", await StatusAfterAsync(supervisor.PostAsync($"{path}/void", new { reason = Reason })));
        else
            await AgreesAsync(supervisor, path, ["void"], IncidentCommand);
    }

    [Fact]
    public async Task AnotherUsersLiveLock_IsTheRefusal_AndTheHoldersOwnIsNot()
    {
        var agency = await AgencyOpeningReportsDirectlyAsync();
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = $"/api/v1/incidents/{await CreateCompleteIncidentAsync(holder)}";
        await JsonAsync(await holder.PostAsync($"{incident}/open"));
        var arrest = $"/api/v1/arrests/{await CreateArrestAsync(holder)}";
        await JsonAsync(await holder.PostAsync($"{arrest}/open"));

        foreach (var (path, lifecycle, command) in new[]
                 {
                     (incident, IncidentLifecycle, (Func<ApiClient, string, string, Task<HttpResponseMessage>>)IncidentCommand),
                     (arrest, ArrestLifecycle, ArrestCommand),
                 })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"{path}/lock")).StatusCode);

            var others = await AgreesAsync(other, path, lifecycle, command);
            Assert.Equal("record.locked", others["close"].Code);
            Assert.False(string.IsNullOrWhiteSpace(others["close"].Reason));
            Assert.True((await AgreesAsync(holder, path, lifecycle, command))["close"].Allowed);

            Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"{path}/lock")).StatusCode);
            Assert.True((await AgreesAsync(other, path, lifecycle, command))["close"].Allowed);
        }
    }

    [Fact]
    public async Task ADeletedRecord_OffersOnlyItsRestore()
    {
        var agency = await AgencyOpeningReportsDirectlyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var path = $"/api/v1/incidents/{await CreateIncidentAsync(supervisor)}";
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync(path)).StatusCode);

        var deleted = await ActionsAsync(supervisor, path);
        Assert.True(deleted["restore"].Allowed);
        Assert.Equal("action.no-change", deleted["delete"].Code);
        foreach (var action in new[] { "open", "close", "archive", "void", "reopen", "submit", "withdraw", "approve", "return" })
            Assert.Equal("record.deleted", deleted[action].Code);
        // Its commands answer that it is not found, which is why the actions say why instead.
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.PostAsync($"{path}/open")).StatusCode);

        var officers = await ActionsAsync(officer, path);
        Assert.Equal("forbidden", officers["restore"].Code);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"{path}/restore")).StatusCode);

        var restored = await supervisor.PostAsync($"{path}/restore");
        Assert.True(restored.IsSuccessStatusCode, await restored.Content.ReadAsStringAsync());
        var back = await ActionsAsync(supervisor, path);
        Assert.Equal("action.no-change", back["restore"].Code);
        Assert.True(back["delete"].Allowed);

        // A deleted arrest is a 404 on its other routes; its actions still say whether it may be restored.
        var arrest = $"/api/v1/arrests/{await CreateArrestAsync(supervisor)}";
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync(arrest)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync(arrest)).StatusCode);
        var deletedArrest = await ActionsAsync(supervisor, arrest);
        Assert.True(deletedArrest["restore"].Allowed);
        Assert.Equal("record.deleted", deletedArrest["finalize"].Code);
        Assert.Equal("forbidden", (await ActionsAsync(officer, arrest))["restore"].Code);
    }

    /// <summary>
    /// Where the agency reviews reports (the product default), Open is refused with the review's code and Submit is
    /// offered, as <c>GET /review</c> says; the review actions follow the review once submitted.
    /// </summary>
    [Fact]
    public async Task AReviewedReport_IsSubmittedNotOpened_AndItsReviewActionsAreTheReviews()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        var path = $"/api/v1/incidents/{id}";

        var draft = await AgreesAsync(officer, path, IncidentLifecycle, IncidentCommand);
        Assert.Equal("incident.review.required", draft["open"].Code);
        Assert.True(draft["submit"].Allowed);
        var review = (await JsonAsync(await officer.GetAsync($"{path}/review"))).GetProperty("actions");
        Assert.True(review.GetProperty("openNeedsApproval").GetBoolean());

        await JsonAsync(await officer.PostAsync($"{path}/review/submit", new { }));
        var submitted = await ActionsAsync(officer, path);
        Assert.False(submitted["submit"].Allowed);
        Assert.False(string.IsNullOrWhiteSpace(submitted["submit"].Reason));
        Assert.True(submitted["withdraw"].Allowed);
        Assert.False(submitted["approve"].Allowed);

        var reviewers = await ActionsAsync(supervisor, path);
        Assert.True(reviewers["approve"].Allowed);
        Assert.True(reviewers["return"].Allowed);
    }

    [Fact]
    public async Task AnArrestsActions_FollowItsLifecycle_AndAgreeWithItsCommands()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var path = $"/api/v1/arrests/{await CreateArrestAsync(officer)}";

        var draft = await AgreesAsync(officer, path, ArrestLifecycle, ArrestCommand);
        Assert.True(draft["open"].Allowed);
        Assert.Equal("arrest.finalize.status", draft["finalize"].Code);
        Assert.Equal("record.invalid.transition", draft["close"].Code);
        Assert.Equal("arrest.archive.not-final", draft["archive"].Code);
        Assert.Equal("forbidden", draft["delete"].Code);
        Assert.Equal("action.no-change", draft["restore"].Code);
        Assert.True((await AgreesAsync(supervisor, path, ArrestLifecycle, ArrestCommand))["delete"].Allowed);

        Assert.Equal("Open", await StatusAfterAsync(officer.PostAsync($"{path}/open")));
        var opened = await AgreesAsync(officer, path, ArrestLifecycle, ArrestCommand);
        Assert.Equal("action.no-change", opened["open"].Code);
        Assert.True(opened["finalize"].Allowed);
        Assert.True(opened["close"].Allowed);

        await JsonAsync(await officer.PostAsync($"{path}/finalize"));
        var final = await AgreesAsync(officer, path, ArrestLifecycle, ArrestCommand);
        Assert.Equal("action.no-change", final["finalize"].Code);
        Assert.Equal("record.invalid.transition", final["archive"].Code);

        Assert.Equal("Closed", await StatusAfterAsync(officer.PostAsync($"{path}/close")));
        Assert.True((await AgreesAsync(officer, path, ArrestLifecycle, ArrestCommand))["archive"].Allowed);
        Assert.Equal("Archived", await StatusAfterAsync(officer.PostAsync($"{path}/archive")));
        var archived = await AgreesAsync(officer, path, ArrestLifecycle, ArrestCommand);
        Assert.Equal("record.archived", archived["archive"].Code);
        Assert.Equal("record.archived", archived["open"].Code);
    }

    /// <summary>
    /// The answer runs each command's checks without saving: the record is as it was, a draft is neither opened nor
    /// deleted, and neither the checks nor the answer write an audit row, as a lock state read writes none.
    /// </summary>
    [Fact]
    public async Task AskingSavesNothing_AndWritesNoAuditRow()
    {
        var agency = await AgencyOpeningReportsDirectlyAsync();
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(account);
        var incident = $"/api/v1/incidents/{await CreateCompleteIncidentAsync(supervisor)}";
        var arrest = $"/api/v1/arrests/{await CreateArrestAsync(supervisor)}";
        var incidentBefore = await JsonAsync(await supervisor.GetAsync(incident));
        var arrestBefore = await JsonAsync(await supervisor.GetAsync(arrest));
        var rowsBefore = (await host.AuditRowsForAsync(account.UserId)).Count;

        var incidentActions = await ActionsAsync(supervisor, incident);
        var arrestActions = await ActionsAsync(supervisor, arrest);
        Assert.True(incidentActions["open"].Allowed && incidentActions["delete"].Allowed);
        Assert.True(arrestActions["open"].Allowed && arrestActions["delete"].Allowed);
        Assert.Equal(rowsBefore, (await host.AuditRowsForAsync(account.UserId)).Count);

        foreach (var (path, before) in new[] { (incident, incidentBefore), (arrest, arrestBefore) })
        {
            var after = await JsonAsync(await supervisor.GetAsync(path));
            Assert.Equal("Draft", after.GetProperty("status").GetString());
            // An incident says whether it is deleted; an arrest's answer has no such field.
            if (after.TryGetProperty("isDeleted", out var deleted))
                Assert.False(deleted.GetBoolean());
            Assert.Equal(before.GetProperty("version").GetGuid(), after.GetProperty("version").GetGuid());
        }
    }

    [Fact]
    public async Task TheActions_NeedTheRecordsRead_AndAreNotFoundOutsideTheCallersReach()
    {
        var agency = Guid.NewGuid();
        const string role = RoleNames.Analyst;
        await host.SetAgencyRolePermissionsAsync(agency, role, [Permissions.RecordsRead]);
        using var noReader = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var incident = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}";
        var arrest = $"/api/v1/arrests/{await CreateArrestAsync(officer)}";

        foreach (var path in new[] { incident, arrest })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await noReader.GetAsync($"{path}/actions")).StatusCode);
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await elsewhere.GetAsync($"{path}/actions"), HttpStatusCode.NotFound)));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/incidents/{Guid.NewGuid()}/actions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/actions")).StatusCode);
    }

    [Fact]
    public async Task TheOpenApiDocument_DescribesBothAnswers()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var document = await JsonAsync(await officer.GetAsync("/api/v1/openapi.json"));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        foreach (var (route, schema, actions) in new[]
                 {
                     ("/api/v1/incidents/{id}/actions", "IncidentActionsDto", IncidentLifecycle.Concat(["submit", "withdraw", "approve", "return"])),
                     ("/api/v1/arrests/{id}/actions", "ArrestActionsDto", ArrestLifecycle.AsEnumerable()),
                 })
        {
            Assert.True(document.GetProperty("paths").TryGetProperty(route, out _), route);
            var properties = schemas.GetProperty(schema).GetProperty("properties");
            foreach (var action in actions)
                Assert.True(properties.TryGetProperty(action, out _), $"{schema}.{action}");
        }
        var answer = schemas.GetProperty("RecordActionDto").GetProperty("properties");
        Assert.True(answer.TryGetProperty("allowed", out _) && answer.TryGetProperty("code", out _) && answer.TryGetProperty("reason", out _));
    }

    private sealed record Answer(bool Allowed, string? Code, string? Reason);

    private async Task<Guid> AgencyOpeningReportsDirectlyAsync()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }

    private static async Task<Dictionary<string, Answer>> ActionsAsync(ApiClient client, string path)
    {
        var json = await JsonAsync(await client.GetAsync($"{path}/actions"));
        var answers = new Dictionary<string, Answer>();
        foreach (var property in json.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
        {
            var answer = new Answer(
                property.Value.GetProperty("allowed").GetBoolean(),
                property.Value.GetProperty("code").GetString(),
                property.Value.GetProperty("reason").GetString());
            // An allowed action carries neither; a refused one always both.
            Assert.True(answer.Allowed == (answer.Code is null) && answer.Allowed == (answer.Reason is null), $"{property.Name}: {property.Value}");
            answers[property.Name] = answer;
        }
        return answers;
    }

    /// <summary>
    /// The caller's actions, after sending each refused one of <paramref name="lifecycle"/> and checking its command
    /// refuses it with the same code. A refused command changes nothing, so the record is as it was.
    /// <c>action.no-change</c> (the command would change nothing) and <c>record.deleted</c> (it would not find the record)
    /// are not sent.
    /// </summary>
    private static async Task<Dictionary<string, Answer>> AgreesAsync(
        ApiClient client, string path, IEnumerable<string> lifecycle, Func<ApiClient, string, string, Task<HttpResponseMessage>> command)
    {
        var answers = await ActionsAsync(client, path);
        foreach (var action in lifecycle)
        {
            var answer = answers[action];
            if (answer.Allowed || answer.Code is "action.no-change" or "record.deleted")
                continue;

            var response = await command(client, path, action);
            var text = await response.Content.ReadAsStringAsync();
            Assert.False(response.IsSuccessStatusCode, $"{action} was refused by the actions ({answer.Code}) but went through: {text}");
            Assert.True(answer.Code == JsonDocument.Parse(text).RootElement.GetProperty("code").GetString(),
                $"{action}: the actions said {answer.Code}, the command answered {text}");
        }
        return answers;
    }

    private static Task<HttpResponseMessage> IncidentCommand(ApiClient client, string path, string action) => action switch
    {
        "delete" => client.DeleteAsync(path),
        "void" or "reopen" => client.PostAsync($"{path}/{action}", new { reason = Reason }),
        _ => client.PostAsync($"{path}/{action}"),
    };

    private static Task<HttpResponseMessage> ArrestCommand(ApiClient client, string path, string action) => action switch
    {
        "delete" => client.DeleteAsync(path),
        _ => client.PostAsync($"{path}/{action}"),
    };

    private static async Task<string?> StatusAfterAsync(Task<HttpResponseMessage> request) =>
        (await JsonAsync(await request)).GetProperty("status").GetString();
}
