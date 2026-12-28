using System.Text.Json;
using System.Net;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Supervisor review of incident reports through the HTTP API (roadmap 1.1): submit, approve, return, withdraw, the
/// review read and the two queues. Each test uses an agency of its own with the product default (every incident report
/// reviewed, no self-approval), unlike the shared test agencies, which open reports directly.
/// </summary>
public sealed class IncidentReviewApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task An_officer_submits_and_a_supervisor_approves_which_opens_the_report()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);

        // Opening directly is refused where the agency reviews reports.
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.review.required", Problem.Code(refused));

        var submitted = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { }));
        Assert.Equal("Pending", submitted.GetProperty("reviewStatus").GetString());
        Assert.True(submitted.GetProperty("actions").GetProperty("canWithdraw").GetBoolean());
        var reviewId = submitted.GetProperty("pendingReviewId").GetGuid();

        // The officer may not decide it; the supervisor sees it in their queue.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await officer.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/incidents/reviews/awaiting")).StatusCode);
        var queue = await JsonAsync(await supervisor.GetAsync("/api/v1/incidents/reviews/awaiting"));
        var row = Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.Equal(id, row.GetProperty("incidentId").GetGuid());

        var approved = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId, note = "Thorough." }));
        Assert.Equal("Approved", approved.GetProperty("reviewStatus").GetString());
        Assert.Equal("Open", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());
    }

    /// <summary>
    /// The entry page's button says which request follows the save before a report exists to ask about (roadmap 4.13, entry by
    /// type, E23): "Save and submit" where <c>incidentReviewOn</c> says so, else "Save and open". What it says is what the two
    /// requests then do.
    /// </summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("None", false)]
    [InlineData("Supplement,Arrest", false)]
    [InlineData("Arrest,Incident", true)]
    public async Task The_client_settings_say_whether_a_report_is_submitted_or_opened(string? required, bool reviewed)
    {
        var agency = Guid.NewGuid();
        if (required is not null) await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, required);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateCompleteIncidentAsync(officer);

        Assert.Equal(reviewed, (await JsonAsync(await officer.GetAsync("/api/v1/agency/settings"))).GetProperty("incidentReviewOn").GetBoolean());

        var (other, code, follows) = reviewed
            ? ("open", "incident.review.required", "review/submit")
            : ("review/submit", "incident.review.not-required", "open");
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/{other}", new { }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(code, Problem.Code(refused));
        Assert.Equal(HttpStatusCode.OK, (await officer.PostAsync($"/api/v1/incidents/{id}/{follows}", new { })).StatusCode);
    }

    /// <summary>
    /// The entry page fills in "not a cargo theft" only where the agency reports cargo theft (roadmap 4.13, entry by type, E16), and
    /// has no report yet to read that from: <c>nibrsReportsCargoTheft</c> of the client settings says it.
    /// </summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("No", false)]
    [InlineData("Yes", true)]
    public async Task The_client_settings_say_whether_the_agency_reports_cargo_theft(string? setting, bool reports)
    {
        var agency = Guid.NewGuid();
        if (setting is not null) await host.SetAgencySettingAsync(agency, ConfigurationKeys.NibrsReportsCargoTheft, setting);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        Assert.Equal(reports, (await JsonAsync(await officer.GetAsync("/api/v1/agency/settings"))).GetProperty("nibrsReportsCargoTheft").GetBoolean());
    }

    [Fact]
    public async Task A_return_needs_comments_and_reaches_the_author()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();

        var blank = await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(blank));

        var returned = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/return",
            new { reviewId, comments = "Add the victim's statement." }));
        Assert.Equal("Returned", returned.GetProperty("reviewStatus").GetString());

        var mine = await JsonAsync(await officer.GetAsync("/api/v1/incidents/reviews/returned"));
        var row = Assert.Single(mine.GetProperty("items").EnumerateArray());
        Assert.Equal("Add the victim's statement.", row.GetProperty("returnComments").GetString());
    }

    [Fact]
    public async Task A_decision_on_a_submission_the_reviewer_did_not_read_is_refused()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        var first = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/withdraw", new { reviewId = first }));
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { }));

        var stale = await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId = first }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.review.stale", Problem.Code(stale));

        var missing = await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(missing));
    }

    [Fact]
    public async Task Another_agency_cannot_read_or_decide_the_review()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/incidents/{id}/review")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId })).StatusCode);
        Assert.Empty((await JsonAsync(await stranger.GetAsync("/api/v1/incidents/reviews/awaiting"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Submitting_a_report_someone_else_is_editing_is_the_lock_conflict_naming_them()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var holderAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var holder = await host.SignedInAsync(holderAccount);
        var id = await CreateCompleteIncidentAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        var conflict = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { }), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(conflict));
        Assert.Equal(holderAccount.UserId, conflict.GetProperty("lockedBy").GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_pending_report_cannot_be_locked_until_it_is_withdrawn()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        // Submitting releases the submitter's own lock, and nobody may take one while the report waits.
        var submitted = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { }));
        Assert.False((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("isLocked").GetBoolean());
        var frozen = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/incidents/{id}/lock"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.review.pending", Problem.Code(frozen));

        var withdrawn = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/withdraw",
            new { reviewId = submitted.GetProperty("pendingReviewId").GetGuid() }));
        Assert.Equal("NotSubmitted", withdrawn.GetProperty("reviewStatus").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
    }

    [Fact]
    public async Task Approve_now_opens_the_report_in_one_step_only_where_the_agency_allows_self_approval()
    {
        var agency = Guid.NewGuid();
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(sergeant);

        var refused = await Problem.ReadAsync(
            await sergeant.PostAsync($"/api/v1/incidents/{id}/review/submit", new { approveNow = true }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.review.self-approval", Problem.Code(refused));

        await host.SetAgencySettingAsync(agency, Modules.Records.Domain.Common.ConfigurationKeys.ReportApprovalMode, "SelfApproval");
        var approved = await JsonAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/review/submit", new { approveNow = true }));
        Assert.Equal("Approved", approved.GetProperty("reviewStatus").GetString());
        Assert.True(approved.GetProperty("approvalWasSelf").GetBoolean());
        Assert.Equal("Open", (await JsonAsync(await sergeant.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheReviewRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/incidents/{id}/review", "/api/v1/incidents/{id}/review/submit", "/api/v1/incidents/{id}/review/withdraw",
            "/api/v1/incidents/{id}/review/approve", "/api/v1/incidents/{id}/review/return",
            "/api/v1/incidents/reviews/awaiting", "/api/v1/incidents/reviews/returned",
        })
        {
            Assert.True(paths.TryGetProperty(path, out var operations), $"{path} is not in the document.");
            Assert.All(operations.EnumerateObject(), o => Assert.False(string.IsNullOrWhiteSpace(o.Value.GetProperty("summary").GetString())));
        }
    }

    [Fact]
    public async Task Users_are_named_by_name_only_never_by_email_address()
    {
        var agency = Guid.NewGuid();
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(officerAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { }));
        await host.ClearUserNamesAsync(officerAccount.UserId);

        var reviewResponse = await supervisor.GetAsync($"/api/v1/incidents/{id}/review");
        var queueResponse = await supervisor.GetAsync("/api/v1/incidents/reviews/awaiting");
        var review = await JsonAsync(reviewResponse);
        var queue = await JsonAsync(queueResponse);

        Assert.Equal(JsonValueKind.Null, review.GetProperty("history")[0].GetProperty("submittedByName").ValueKind);
        Assert.Equal(JsonValueKind.Null, Assert.Single(queue.GetProperty("items").EnumerateArray()).GetProperty("submittedByName").ValueKind);
        Assert.DoesNotContain(officerAccount.Email, review.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(officerAccount.Email, queue.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_supervisor_who_wrote_the_report_cannot_decide_it_under_the_default()
    {
        var agency = Guid.NewGuid();
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateCompleteIncidentAsync(sergeant);
        var reviewId = (await JsonAsync(await sergeant.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();

        var approve = await Problem.ReadAsync(
            await sergeant.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.review.self-approval", Problem.Code(approve));
        var ret = await Problem.ReadAsync(
            await sergeant.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = "Mine." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.review.self-return", Problem.Code(ret));
        Assert.Empty((await JsonAsync(await sergeant.GetAsync("/api/v1/incidents/reviews/awaiting"))).GetProperty("items").EnumerateArray());

        // Without incident.approve, a return is refused before the record is looked at.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await officer.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = "Not mine to return." })).StatusCode);
    }

    [Fact]
    public async Task Return_comments_are_hidden_from_readers_who_are_not_authors_or_reviewers()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        // A reader who neither wrote nor reviews it: an analyst (a default dispatcher reads no report since 1.3 PR 6).
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = "Fix the victim's age." }));

        var seenByAuthor = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("history")[0];
        Assert.Equal("Fix the victim's age.", seenByAuthor.GetProperty("comments").GetString());

        var seenByDispatcher = await JsonAsync(await dispatcher.GetAsync($"/api/v1/incidents/{id}/review"));
        var entry = seenByDispatcher.GetProperty("history")[0];
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("comments").ValueKind);
        Assert.True(entry.GetProperty("commentsHidden").GetBoolean());
        Assert.DoesNotContain("victim's age", seenByDispatcher.GetRawText());
    }

    [Fact]
    public async Task A_reviewer_who_cannot_read_incidents_holds_no_approval_and_is_refused_the_queue()
    {
        // D34 (roadmap 1.3 PR 6): incident.approve is held only with incident.read, so a role stored without the read
        // neither sees the queue nor approves.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentRead).ToList());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { }));

        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync("/api/v1/incidents/reviews/awaiting")).StatusCode);
    }

    [Fact]
    public async Task The_review_read_says_whether_only_an_approval_opens_or_closes_the_report()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);

        var draft = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("actions");
        Assert.True(draft.GetProperty("openNeedsApproval").GetBoolean());
        Assert.False(draft.GetProperty("closeNeedsApproval").GetBoolean());

        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        var approved = (await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId }))).GetProperty("actions");
        Assert.False(approved.GetProperty("openNeedsApproval").GetBoolean());
        Assert.False(approved.GetProperty("closeNeedsApproval").GetBoolean());

        // An agency that doesn't review incident reports (the shared test agency): Open, as before review existed.
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var other = await CreateCompleteIncidentAsync(elsewhere);
        var unreviewed = (await JsonAsync(await elsewhere.GetAsync($"/api/v1/incidents/{other}/review"))).GetProperty("actions");
        Assert.False(unreviewed.GetProperty("openNeedsApproval").GetBoolean());
    }

    [Fact]
    public async Task Approve_now_is_refused_to_a_supervisor_who_did_not_write_the_report()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, Modules.Records.Domain.Common.ConfigurationKeys.ReportApprovalMode, "SelfApproval");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);

        var refused = await Problem.ReadAsync(
            await sergeant.PostAsync($"/api/v1/incidents/{id}/review/submit", new { approveNow = true }), HttpStatusCode.UnprocessableEntity);

        Assert.Equal("incident.review.submitter-approval", Problem.Code(refused));
        // Refused before anything was saved: the report was not submitted either.
        Assert.Equal("NotSubmitted", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task Another_agency_cannot_submit_withdraw_or_return_the_report()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var id = await CreateCompleteIncidentAsync(officer);

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })).StatusCode);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/review/withdraw", new { reviewId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = "Not mine." })).StatusCode);
        Assert.Empty((await JsonAsync(await stranger.GetAsync("/api/v1/incidents/reviews/returned"))).GetProperty("items").EnumerateArray());
        Assert.Equal("Pending", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("reviewStatus").GetString());
    }

    [Fact]
    public async Task A_review_step_without_the_antiforgery_token_is_refused()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateCompleteIncidentAsync(officer);

        var response = await officer.SendAsync(HttpMethod.Post, $"/api/v1/incidents/{id}/review/submit", new { }, withToken: false);

        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        Assert.Equal("NotSubmitted", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("reviewStatus").GetString());
    }
}
