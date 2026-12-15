using System.Net;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Supplement review through the HTTP API (roadmap 1.1 PR 6): a supplement written on an approved report is submitted,
/// decided by a reviewer who didn't write it, and found in the reviewer's queue. Each test uses an agency of its own with
/// the product default (incident reports and supplements reviewed, no self-approval).
/// </summary>
public sealed class SupplementReviewApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    /// <summary>An approved, open report and a supplement the sergeant wrote on it.</summary>
    private static async Task<(Guid IncidentId, Guid NarrativeId)> ApprovedWithSupplementAsync(ApiClient officer, ApiClient approver, ApiClient sergeant)
    {
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await approver.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId }));
        var supplement = await JsonAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/narratives",
            new { title = "Follow-up", content = "Spoke to the witness again.", asSupplement = true }), HttpStatusCode.Created);
        return (id, supplement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_supplement_is_submitted_found_in_the_queue_approved_and_then_fixed()
    {
        var agency = Guid.NewGuid();
        // An agency from before the default role set (1.3 PR 6): its supervisors still work cases.
        await host.KeepRolesOnLegacyBasisAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var lieutenant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var (id, narrativeId) = await ApprovedWithSupplementAsync(officer, lieutenant, sergeant);
        var route = $"/api/v1/incidents/{id}/supplements/{narrativeId}/review";

        var before = await JsonAsync(await sergeant.GetAsync(route));
        Assert.Equal("NotSubmitted", before.GetProperty("reviewStatus").GetString());
        Assert.True(before.GetProperty("actions").GetProperty("canSubmit").GetBoolean());
        var narratives = await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}/narratives"));
        Assert.Contains(narratives.EnumerateArray(), n => n.GetProperty("supplementReviewStatus").GetString() == "NotSubmitted");

        var submitted = await JsonAsync(await sergeant.PostAsync($"{route}/submit"));
        Assert.Equal("Pending", submitted.GetProperty("reviewStatus").GetString());
        var reviewId = submitted.GetProperty("pendingReviewId").GetGuid();

        // Its writer doesn't see it to decide, and an officer has no queue.
        Assert.Empty((await JsonAsync(await sergeant.GetAsync("/api/v1/incidents/reviews/supplements/awaiting"))).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/incidents/reviews/supplements/awaiting")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"{route}/approve", new { reviewId })).StatusCode);
        var self = await Problem.ReadAsync(await sergeant.PostAsync($"{route}/approve", new { reviewId }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("supplement.review.self-approval", Problem.Code(self));

        var row = Assert.Single((await JsonAsync(await lieutenant.GetAsync("/api/v1/incidents/reviews/supplements/awaiting"))).GetProperty("items").EnumerateArray());
        Assert.Equal((id, narrativeId, reviewId), (row.GetProperty("incidentId").GetGuid(), row.GetProperty("narrativeId").GetGuid(), row.GetProperty("reviewId").GetGuid()));

        var approved = await JsonAsync(await lieutenant.PostAsync($"{route}/approve", new { reviewId, note = "Good." }));
        Assert.Equal("Approved", approved.GetProperty("reviewStatus").GetString());

        // Fixed now (locking and editing are both refused), and the report's own review is untouched.
        var fixedLock = await Problem.ReadAsync(await sergeant.PostAsync($"/api/v1/narratives/{narrativeId}/lock"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.supplement.approved", Problem.Code(fixedLock));
        var fixedText = await Problem.ReadAsync(await sergeant.SaveAsync($"/api/v1/narratives/{narrativeId}",
            new { title = "Follow-up", content = "Changed after approval." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.supplement.approved", Problem.Code(fixedText));
        Assert.Equal("Approved", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task Submitting_a_locked_supplement_returns_a_lock_conflict_with_the_holder_and_takeover_flag()
    {
        var agency = Guid.NewGuid();
        // An agency from before the default role set (1.3 PR 6): its supervisors still work cases.
        await host.KeepRolesOnLegacyBasisAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var lieutenantAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var lieutenant = await host.SignedInAsync(lieutenantAccount);
        var (id, narrativeId) = await ApprovedWithSupplementAsync(officer, lieutenant, sergeant);
        var route = $"/api/v1/incidents/{id}/supplements/{narrativeId}/review";

        Assert.Equal(HttpStatusCode.NoContent, (await lieutenant.PostAsync($"/api/v1/narratives/{narrativeId}/lock")).StatusCode);
        var conflict = await Problem.ReadAsync(await sergeant.PostAsync($"{route}/submit"), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(conflict));
        Assert.Equal(lieutenantAccount.UserId, conflict.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.True(conflict.TryGetProperty("canTakeOver", out _));
    }

    [Fact]
    public async Task Switching_incidents_off_refuses_supplement_submit_and_withdraw_with_module_switched_off()
    {
        var agency = Guid.NewGuid();
        // An agency from before the default role set (1.3 PR 6): its supervisors still work cases.
        await host.KeepRolesOnLegacyBasisAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var lieutenant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var (id, narrativeId) = await ApprovedWithSupplementAsync(officer, lieutenant, sergeant);
        var route = $"/api/v1/incidents/{id}/supplements/{narrativeId}/review";
        var reviewId = (await JsonAsync(await sergeant.PostAsync($"{route}/submit"))).GetProperty("pendingReviewId").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Incidents}", new { enabled = false, expectedVersion = 0 })).StatusCode);

        var submitOff = await Problem.ReadAsync(await sergeant.PostAsync($"{route}/submit"), HttpStatusCode.Forbidden);
        Assert.Equal("module-switched-off", Problem.Code(submitOff));
        var withdrawOff = await Problem.ReadAsync(await sergeant.PostAsync($"{route}/withdraw", new { reviewId }), HttpStatusCode.Forbidden);
        Assert.Equal("module-switched-off", Problem.Code(withdrawOff));
    }

    [Fact]
    public async Task A_return_needs_comments_and_a_pending_supplement_holds_the_close()
    {
        var agency = Guid.NewGuid();
        // An agency from before the default role set (1.3 PR 6): its supervisors still work cases.
        await host.KeepRolesOnLegacyBasisAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var lieutenant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var (id, narrativeId) = await ApprovedWithSupplementAsync(officer, lieutenant, sergeant);
        var route = $"/api/v1/incidents/{id}/supplements/{narrativeId}/review";
        var reviewId = (await JsonAsync(await sergeant.PostAsync($"{route}/submit"))).GetProperty("pendingReviewId").GetGuid();

        var held = await Problem.ReadAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/close"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.supplement.pending", Problem.Code(held));

        var blank = await Problem.ReadAsync(await lieutenant.PostAsync($"{route}/return", new { reviewId, comments = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(blank));
        var returned = await JsonAsync(await lieutenant.PostAsync($"{route}/return", new { reviewId, comments = "Add when the call was made." }));
        Assert.Equal("Returned", returned.GetProperty("reviewStatus").GetString());

        Assert.Equal("Closed", (await JsonAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/close"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Another_agency_cannot_read_or_decide_a_supplement()
    {
        var agency = Guid.NewGuid();
        // An agency from before the default role set (1.3 PR 6): its supervisors still work cases.
        await host.KeepRolesOnLegacyBasisAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var lieutenant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var (id, narrativeId) = await ApprovedWithSupplementAsync(officer, lieutenant, sergeant);
        var route = $"/api/v1/incidents/{id}/supplements/{narrativeId}/review";

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"{route}/submit")).StatusCode);
        var reviewId = (await JsonAsync(await sergeant.PostAsync($"{route}/submit"))).GetProperty("pendingReviewId").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"{route}/approve", new { reviewId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"{route}/return", new { reviewId, comments = "Not mine." })).StatusCode);
        Assert.Empty((await JsonAsync(await stranger.GetAsync("/api/v1/incidents/reviews/supplements/awaiting"))).GetProperty("items").EnumerateArray());
        Assert.Equal("Pending", (await JsonAsync(await sergeant.GetAsync(route))).GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task A_supplement_review_step_without_the_antiforgery_token_is_refused()
    {
        var agency = Guid.NewGuid();
        // An agency from before the default role set (1.3 PR 6): its supervisors still work cases.
        await host.KeepRolesOnLegacyBasisAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var lieutenant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var (id, narrativeId) = await ApprovedWithSupplementAsync(officer, lieutenant, sergeant);
        var route = $"/api/v1/incidents/{id}/supplements/{narrativeId}/review";

        var response = await sergeant.SendAsync(HttpMethod.Post, $"{route}/submit", null, withToken: false);

        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        Assert.Equal("NotSubmitted", (await JsonAsync(await sergeant.GetAsync(route))).GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task Non_supplement_narratives_return_404_and_approving_without_incident_read_returns_204()
    {
        var agency = Guid.NewGuid();
        // An agency from before the default role set (1.3 PR 6): its supervisors still work cases.
        await host.KeepRolesOnLegacyBasisAsync(agency);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Analyst, [Permissions.IncidentApprove]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var lieutenant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var approverOnly = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        var (id, narrativeId) = await ApprovedWithSupplementAsync(officer, lieutenant, sergeant);

        // A report narrative (non-supplement) is reviewed with the report, not at the supplement route.
        var narratives = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/narratives"));
        var reportNarrativeId = narratives.EnumerateArray().First(n => !n.GetProperty("isSupplement").GetBoolean()).GetProperty("id").GetGuid();
        var nonSupplementRoute = $"/api/v1/incidents/{id}/supplements/{reportNarrativeId}/review";
        Assert.Equal(HttpStatusCode.NotFound, (await sergeant.GetAsync(nonSupplementRoute)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await sergeant.PostAsync($"{nonSupplementRoute}/submit")).StatusCode);

        // A role stored with incident.approve but without incident.read holds no incident.approve (D34, roadmap 1.3 PR 6).
        var route = $"/api/v1/incidents/{id}/supplements/{narrativeId}/review";
        var reviewId = (await JsonAsync(await sergeant.PostAsync($"{route}/submit"))).GetProperty("pendingReviewId").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await approverOnly.PostAsync($"{route}/approve", new { reviewId })).StatusCode);
        var after = await JsonAsync(await officer.GetAsync(route));
        Assert.Equal("Pending", after.GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheSupplementReviewRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var suffix in new[] { "", "/submit", "/withdraw", "/approve", "/return" })
        {
            var path = "/api/v1/incidents/{id}/supplements/{narrativeId}/review" + suffix;
            Assert.True(paths.TryGetProperty(path, out var operations), $"{path} is not in the document.");
            Assert.All(operations.EnumerateObject(), o => Assert.False(string.IsNullOrWhiteSpace(o.Value.GetProperty("summary").GetString())));
        }
        Assert.True(paths.TryGetProperty("/api/v1/incidents/reviews/supplements/awaiting", out _));
    }
}
