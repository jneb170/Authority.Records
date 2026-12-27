using System.Net;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Arrest report review through the HTTP API (roadmap 1.1 PR 7). Off by default: an agency that does not add Arrest to
/// ReportApprovalRequired opens its arrests as before. Each test uses an agency of its own.
/// </summary>
public sealed class ArrestReviewApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private async Task ReviewArrestsAsync(Guid agency) =>
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, "Incident,Supplement,Arrest");

    [Fact]
    public async Task With_the_default_an_arrest_is_not_reviewed_and_opens_as_before()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateArrestAsync(officer);

        var review = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/review"));
        Assert.False(review.GetProperty("approvalRequired").GetBoolean());
        Assert.False(review.GetProperty("actions").GetProperty("openNeedsApproval").GetBoolean());
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{id}/review/submit", new { }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.review.not-required", Problem.Code(refused));

        Assert.Equal("Open", (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_arrest_is_submitted_frozen_found_in_the_queue_and_opened_by_its_approval()
    {
        var agency = Guid.NewGuid();
        await ReviewArrestsAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateArrestAsync(officer);
        var route = $"/api/v1/arrests/{id}/review";

        var open = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{id}/open"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.review.required", Problem.Code(open));
        var actions = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/actions"));
        Assert.Equal("arrest.review.required", actions.GetProperty("open").GetProperty("code").GetString());

        var submitted = await JsonAsync(await officer.PostAsync($"{route}/submit", new { }));
        Assert.Equal("Pending", submitted.GetProperty("reviewStatus").GetString());
        var reviewId = submitted.GetProperty("pendingReviewId").GetGuid();

        var locked = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{id}/lock"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.review.pending", Problem.Code(locked));
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync($"{route}/approve", new { reviewId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/arrests/reviews/awaiting")).StatusCode);

        var row = Assert.Single((await JsonAsync(await sergeant.GetAsync("/api/v1/arrests/reviews/awaiting"))).GetProperty("items").EnumerateArray());
        Assert.Equal((id, reviewId), (row.GetProperty("arrestId").GetGuid(), row.GetProperty("reviewId").GetGuid()));

        var approved = await JsonAsync(await sergeant.PostAsync($"{route}/approve", new { reviewId, note = "Checked." }));
        Assert.Equal("Approved", approved.GetProperty("reviewStatus").GetString());
        var arrest = await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"));
        Assert.Equal(("Open", false), (arrest.GetProperty("status").GetString(), arrest.GetProperty("isFinalized").GetBoolean()));
    }

    /// <summary>The home page's own work (GET /me/recent-work): an arrest its reviewer has, or one returned, is a draft but not one to finish.</summary>
    [Fact]
    public async Task An_arrest_in_review_says_so_among_its_authors_drafts_and_is_not_one_to_finish()
    {
        var agency = Guid.NewGuid();
        await ReviewArrestsAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var draft = await CreateArrestAsync(officer);
        var id = await CreateArrestAsync(officer);
        async Task<(int Drafts, int ToFinish, string? Review, string? DraftsReview)> WorkAsync()
        {
            var work = await JsonAsync(await officer.GetAsync("/api/v1/me/recent-work"));
            string? ReviewOf(Guid arrest) => work.GetProperty("drafts").EnumerateArray()
                .Single(d => d.GetProperty("recordId").GetGuid() == arrest).GetProperty("review").GetString();
            return (work.GetProperty("draftCount").GetInt32(), work.GetProperty("toFinishCount").GetInt32(), ReviewOf(id), ReviewOf(draft));
        }

        Assert.Equal((2, 2, null, null), await WorkAsync());
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/review/submit", new { }))).GetProperty("pendingReviewId").GetGuid();
        Assert.Equal((2, 1, "Pending", null), await WorkAsync());
        await JsonAsync(await sergeant.PostAsync($"/api/v1/arrests/{id}/review/return", new { reviewId, comments = "Name the arresting officer." }));
        Assert.Equal((2, 1, "Returned", null), await WorkAsync());
    }

    [Fact]
    public async Task A_return_needs_comments_and_the_author_sees_them()
    {
        var agency = Guid.NewGuid();
        await ReviewArrestsAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateArrestAsync(officer);
        var route = $"/api/v1/arrests/{id}/review";
        var reviewId = (await JsonAsync(await officer.PostAsync($"{route}/submit", new { }))).GetProperty("pendingReviewId").GetGuid();

        var blank = await Problem.ReadAsync(await sergeant.PostAsync($"{route}/return", new { reviewId, comments = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(blank));
        await JsonAsync(await sergeant.PostAsync($"{route}/return", new { reviewId, comments = "Add the charge." }));

        var mine = Assert.Single((await JsonAsync(await officer.GetAsync("/api/v1/arrests/reviews/returned"))).GetProperty("items").EnumerateArray());
        Assert.Equal("Add the charge.", mine.GetProperty("returnComments").GetString());
        var review = await JsonAsync(await officer.GetAsync(route));
        Assert.Equal("Returned", review.GetProperty("reviewStatus").GetString());
        Assert.True(review.GetProperty("actions").GetProperty("canSubmit").GetBoolean());
    }

    [Fact]
    public async Task Another_agency_cannot_read_or_decide_an_arrests_review()
    {
        var agency = Guid.NewGuid();
        await ReviewArrestsAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var id = await CreateArrestAsync(officer);
        var route = $"/api/v1/arrests/{id}/review";
        var reviewId = (await JsonAsync(await officer.PostAsync($"{route}/submit", new { }))).GetProperty("pendingReviewId").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"{route}/approve", new { reviewId })).StatusCode);
        Assert.Empty((await JsonAsync(await stranger.GetAsync("/api/v1/arrests/reviews/awaiting"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Approve_now_needs_self_approval_and_arrest_approve_and_an_officer_never_approves_their_own()
    {
        var agency = Guid.NewGuid();
        await ReviewArrestsAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var own = await CreateArrestAsync(sergeant);

        // Under the default mode nobody approves their own arrest in one step.
        var refused = await Problem.ReadAsync(await sergeant.PostAsync($"/api/v1/arrests/{own}/review/submit", new { approveNow = true }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.review.self-approval", Problem.Code(refused));

        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        // An officer holds no arrest.approve: even where the agency allows self-approval, refused, and nothing submitted.
        var officers = await CreateArrestAsync(officer);
        var noPermission = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{officers}/review/submit", new { approveNow = true }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.review.self-approval", Problem.Code(noPermission));
        Assert.Equal("NotSubmitted", (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{officers}/review"))).GetProperty("reviewStatus").GetString());

        var approved = await JsonAsync(await sergeant.PostAsync($"/api/v1/arrests/{own}/review/submit", new { approveNow = true }));
        Assert.Equal("Approved", approved.GetProperty("reviewStatus").GetString());
        Assert.True(approved.GetProperty("approvalWasSelf").GetBoolean());
        Assert.Equal("Open", (await JsonAsync(await sergeant.GetAsync($"/api/v1/arrests/{own}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Only_the_creator_or_submitter_withdraws_and_a_withdrawn_arrest_can_be_changed_again()
    {
        var agency = Guid.NewGuid();
        await ReviewArrestsAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateArrestAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/review/submit", new { }))).GetProperty("pendingReviewId").GetGuid();

        var denied = await Problem.ReadAsync(await sergeant.PostAsync($"/api/v1/arrests/{id}/review/withdraw", new { reviewId }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("arrest.review.withdraw-denied", Problem.Code(denied));

        var withdrawn = await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/review/withdraw", new { reviewId }));
        Assert.Equal("NotSubmitted", withdrawn.GetProperty("reviewStatus").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
    }

    [Fact]
    public async Task Relinking_the_arrestee_of_a_pending_arrest_is_allowed_and_makes_no_author()
    {
        var agency = Guid.NewGuid();
        await ReviewArrestsAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var wrong = await CreatePersonAsync(officer);
        var right = await CreatePersonAsync(officer);
        var id = await CreateArrestAsync(officer, wrong);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{id}/review/submit", new { }))).GetProperty("pendingReviewId").GetGuid();

        // As a merge moving the same link: which master record it points to, not what the arrest says.
        await JsonAsync(await records.PostAsync("/api/v1/names/relink",
            new { recordType = "Arrest", recordId = id, fromNameId = wrong, toNameId = right, reason = "The wrong person was chosen" }));
        Assert.Equal(right, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}"))).GetProperty("nameId").GetGuid());

        var review = await JsonAsync(await sergeant.GetAsync($"/api/v1/arrests/{id}/review"));
        Assert.Equal(("Pending", reviewId), (review.GetProperty("reviewStatus").GetString(), review.GetProperty("pendingReviewId").GetGuid()));
        Assert.True(review.GetProperty("actions").GetProperty("canApprove").GetBoolean());
    }
}
