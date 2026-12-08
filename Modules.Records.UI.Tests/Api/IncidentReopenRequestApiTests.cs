using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Reopen on request through the HTTP API (roadmap 1.1 PR 8): an officer who wrote a closed report asks for it to be
/// reopened; a supervisor (incident.reopen) approves, which reopens it, or declines. Each test uses an agency of its own
/// with the product default (every incident report reviewed, no self-approval).
/// </summary>
public sealed class IncidentReopenRequestApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    /// <summary>The officer's report, approved by the supervisor and closed by the officer.</summary>
    private static async Task<Guid> ClosedReportAsync(ApiClient officer, ApiClient supervisor)
    {
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId }));
        Assert.True((await officer.PostAsync($"/api/v1/incidents/{id}/close")).IsSuccessStatusCode);
        return id;
    }

    [Fact]
    public async Task An_officer_asks_and_a_supervisor_approves_which_reopens_the_report()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await ClosedReportAsync(officer, supervisor);

        // The officer may not reopen the report; they may ask.
        var review = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"));
        Assert.True(review.GetProperty("actions").GetProperty("canRequestReopen").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"/api/v1/incidents/{id}/reopen", new { reason = "Wrong address." })).StatusCode);

        var asked = await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { reason = "The victim's address is wrong." });
        Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
        Assert.Equal($"/api/v1/incidents/{id}/review", asked.Headers.Location?.OriginalString);
        var afterAsking = await JsonAsync(asked, HttpStatusCode.Created);
        var requestId = afterAsking.GetProperty("pendingReopenRequestId").GetGuid();
        var request = Assert.Single(afterAsking.GetProperty("reopenRequests").EnumerateArray());
        Assert.Equal(("Pending", "The victim's address is wrong."), (request.GetProperty("outcome").GetString(), request.GetProperty("reason").GetString()));
        Assert.True(afterAsking.GetProperty("actions").GetProperty("canWithdrawReopenRequest").GetBoolean());
        Assert.False(afterAsking.GetProperty("actions").GetProperty("canRequestReopen").GetBoolean());

        // The officer may not decide it; the supervisor sees it in their queue.
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request/approve", new { requestId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/incidents/reopen-requests/awaiting")).StatusCode);
        var queue = await JsonAsync(await supervisor.GetAsync("/api/v1/incidents/reopen-requests/awaiting"));
        var row = Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.Equal((id, requestId), (row.GetProperty("incidentId").GetGuid(), row.GetProperty("requestId").GetGuid()));

        var approved = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen-request/approve", new { requestId }));
        Assert.Equal("Reopened", approved.GetProperty("reviewStatus").GetString());
        Assert.Equal(JsonValueKind.Null, approved.GetProperty("pendingReopenRequestId").ValueKind);
        var incident = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"));
        Assert.Equal(("Open", "The victim's address is wrong."), (incident.GetProperty("status").GetString(), incident.GetProperty("reopenReason").GetString()));
        Assert.Empty((await JsonAsync(await supervisor.GetAsync("/api/v1/incidents/reopen-requests/awaiting"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_decline_needs_a_reason_and_keeps_the_report_closed()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));
        var id = await ClosedReportAsync(officer, supervisor);
        var requestId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { reason = "Reason." }), HttpStatusCode.Created))
            .GetProperty("pendingReopenRequestId").GetGuid();

        var blank = await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen-request/decline", new { requestId, reason = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(blank));

        var declined = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen-request/decline",
            new { requestId, reason = "Add a supplement on the case instead." }));
        Assert.Equal("Declined", Assert.Single(declined.GetProperty("reopenRequests").EnumerateArray()).GetProperty("outcome").GetString());
        Assert.Equal("Closed", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());

        // The requester reads why; a reader who is neither the requester nor a decider does not.
        var forOfficer = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("reopenRequests").EnumerateArray());
        Assert.Equal("Add a supplement on the case instead.", forOfficer.GetProperty("declineReason").GetString());
        var forReaderBody = await JsonAsync(await dispatcher.GetAsync($"/api/v1/incidents/{id}/review"));
        var forReader = Assert.Single(forReaderBody.GetProperty("reopenRequests").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, forReader.GetProperty("declineReason").ValueKind);
        Assert.True(forReader.GetProperty("declineReasonHidden").GetBoolean());
        Assert.DoesNotContain("supplement on the case", forReaderBody.GetRawText());
    }

    [Fact]
    public async Task Refusals_name_their_code_and_another_agency_finds_nothing()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var id = await ClosedReportAsync(officer, supervisor);

        var notAuthor = await Problem.ReadAsync(
            await colleague.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { reason = "Reason." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.reopen-request.not-author", Problem.Code(notAuthor));
        var canReopen = await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { reason = "Reason." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.reopen-request.can-reopen", Problem.Code(canReopen));
        var missing = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));

        var requestId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { reason = "Reason." }), HttpStatusCode.Created))
            .GetProperty("pendingReopenRequestId").GetGuid();
        var again = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { reason = "Again." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.reopen-request.pending", Problem.Code(again));

        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/reopen-request/approve", new { requestId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/reopen-request/decline", new { requestId, reason = "No." })).StatusCode);
        Assert.Empty((await JsonAsync(await stranger.GetAsync("/api/v1/incidents/reopen-requests/awaiting"))).GetProperty("items").EnumerateArray());

        // The requester withdraws; a decision on it afterwards names no waiting request.
        var withdrawn = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request/withdraw", new { requestId }));
        Assert.Equal("Withdrawn", Assert.Single(withdrawn.GetProperty("reopenRequests").EnumerateArray()).GetProperty("outcome").GetString());
        var gone = await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen-request/approve", new { requestId }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.reopen-request.not-pending", Problem.Code(gone));
    }

    [Fact]
    public async Task The_allowed_actions_answer_as_the_commands_would()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await ClosedReportAsync(officer, supervisor);

        var before = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/actions"));
        Assert.True(before.GetProperty("requestReopen").GetProperty("allowed").GetBoolean());
        Assert.Equal("forbidden", before.GetProperty("reopen").GetProperty("code").GetString());

        var requestId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/reopen-request", new { reason = "Reason." }), HttpStatusCode.Created))
            .GetProperty("pendingReopenRequestId").GetGuid();

        var forOfficer = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/actions"));
        Assert.Equal("incident.reopen-request.pending", forOfficer.GetProperty("requestReopen").GetProperty("code").GetString());
        Assert.True(forOfficer.GetProperty("withdrawReopenRequest").GetProperty("allowed").GetBoolean());
        Assert.Equal("forbidden", forOfficer.GetProperty("approveReopenRequest").GetProperty("code").GetString());

        var forSupervisor = await JsonAsync(await supervisor.GetAsync($"/api/v1/incidents/{id}/actions"));
        Assert.True(forSupervisor.GetProperty("approveReopenRequest").GetProperty("allowed").GetBoolean());
        Assert.True(forSupervisor.GetProperty("declineReopenRequest").GetProperty("allowed").GetBoolean());
        Assert.Equal("incident.reopen-request.can-reopen", forSupervisor.GetProperty("requestReopen").GetProperty("code").GetString());
        Assert.Equal("incident.reopen-request.pending", forSupervisor.GetProperty("archive").GetProperty("code").GetString());

        Assert.Equal(HttpStatusCode.OK, (await supervisor.PostAsync($"/api/v1/incidents/{id}/reopen-request/approve", new { requestId })).StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheReopenRequestRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/incidents/{id}/reopen-request", "/api/v1/incidents/{id}/reopen-request/withdraw",
            "/api/v1/incidents/{id}/reopen-request/approve", "/api/v1/incidents/{id}/reopen-request/decline",
            "/api/v1/incidents/reopen-requests/awaiting",
        })
        {
            Assert.True(paths.TryGetProperty(path, out var operations), $"{path} is not in the document.");
            Assert.All(operations.EnumerateObject(), o => Assert.False(string.IsNullOrWhiteSpace(o.Value.GetProperty("summary").GetString())));
        }
    }
}
