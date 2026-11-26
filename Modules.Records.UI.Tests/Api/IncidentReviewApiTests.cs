using System.Net;
using Modules.Records.Application.Abstractions;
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
}
