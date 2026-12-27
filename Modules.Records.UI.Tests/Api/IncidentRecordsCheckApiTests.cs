using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Records' check of approved incident reports through the HTTP API (post-MVP item 14): the two lists, the report's own
/// read and the three steps. Each test uses an agency of its own with the product default (every incident report reviewed).
/// </summary>
public sealed class IncidentRecordsCheckApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Checks = "/api/v1/incidents/records-check";

    /// <summary>The officer's report, approved by the supervisor.</summary>
    private static async Task<Guid> ApprovedAsync(ApiClient officer, ApiClient supervisor)
    {
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId }));
        return id;
    }

    [Fact]
    public async Task Off_by_default_the_list_is_not_found_the_read_says_off_and_the_steps_are_refused()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var id = await ApprovedAsync(officer, supervisor);

        Assert.False((await JsonAsync(await clerk.GetAsync("/api/v1/agency/settings"))).GetProperty("recordsReviewOn").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.GetAsync(Checks)).StatusCode);
        var check = await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{id}/records-check"));
        Assert.False(check.GetProperty("on").GetBoolean());
        Assert.Equal(JsonValueKind.Null, check.GetProperty("basisUtc").ValueKind);
        Assert.False((await JsonAsync(await officer.GetAsync($"{Checks}/sent-back"))).GetProperty("on").GetBoolean());
        var refused = await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/incidents/{id}/records-check/check", new { basisUtc = DateTime.UtcNow }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("records-review.off", Problem.Code(refused));
    }

    [Fact]
    public async Task A_clerk_checks_or_sends_back_the_officer_answers_and_the_report_stays_approved()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.RecordsReviewFrom, "2020-01-01");
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(officerAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var id = await ApprovedAsync(officer, supervisor);

        Assert.True((await JsonAsync(await clerk.GetAsync("/api/v1/agency/settings"))).GetProperty("recordsReviewOn").GetBoolean());
        var list = await JsonAsync(await clerk.GetAsync(Checks));
        var row = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal((id, "New"), (row.GetProperty("incidentId").GetGuid(), row.GetProperty("dueReason").GetString()));
        Assert.Equal((1, 0), (list.GetProperty("toCheckCount").GetInt32(), list.GetProperty("withOfficerCount").GetInt32()));
        // The officers the list can be narrowed to: the report's officer, by name; and the list narrowed to somebody else.
        var named = Assert.Single(list.GetProperty("officers").EnumerateArray());
        Assert.Equal((officerAccount.UserId, officerAccount.DisplayName), (named.GetProperty("userId").GetGuid(), named.GetProperty("name").GetString()));
        Assert.Single((await JsonAsync(await clerk.GetAsync($"{Checks}?officerUserId={officerAccount.UserId}"))).GetProperty("items").EnumerateArray());
        var others = await JsonAsync(await clerk.GetAsync($"{Checks}?officerUserId={Guid.NewGuid()}"));
        Assert.Equal((0, 0), (others.GetProperty("totalCount").GetInt32(), others.GetProperty("toCheckCount").GetInt32()));
        Assert.Single(others.GetProperty("officers").EnumerateArray());

        // The officer and the supervisor hold no Records' check: no list, no step. They read where the report stands.
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync(Checks)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync(Checks)).StatusCode);
        var due = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/records-check"));
        Assert.Equal("Due", due.GetProperty("state").GetString());
        Assert.False(due.GetProperty("actions").GetProperty("canCheck").GetBoolean());
        // The basis as the server wrote it, sent back unchanged.
        var basisUtc = due.GetProperty("basisUtc").GetString();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await officer.PostAsync($"/api/v1/incidents/{id}/records-check/check", new { basisUtc })).StatusCode);

        // Sent back: a note is required, and the antiforgery token.
        var blank = await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/incidents/{id}/records-check/send-back", new { basisUtc, note = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(blank));
        var noToken = await clerk.SendAsync(HttpMethod.Post, $"/api/v1/incidents/{id}/records-check/send-back",
            new { basisUtc, note = "The victim's date of birth is missing." }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(noToken, HttpStatusCode.BadRequest)));
        var sent = await JsonAsync(await clerk.PostAsync($"/api/v1/incidents/{id}/records-check/send-back",
            new { basisUtc, note = "The victim's date of birth is missing." }));
        Assert.Equal("WithOfficer", sent.GetProperty("state").GetString());
        var sentBackId = sent.GetProperty("last").GetProperty("id").GetGuid();
        // A page read before it was sent back does not check it: the basis is the same, the latest step is not.
        var stale = await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/incidents/{id}/records-check/check", new { basisUtc }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("records-review.changed", Problem.Code(stale));
        Assert.Equal("Approved", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}/review"))).GetProperty("reviewStatus").GetString());
        Assert.Equal(id, Assert.Single((await JsonAsync(await clerk.GetAsync($"{Checks}?list=WithOfficer"))).GetProperty("items").EnumerateArray())
            .GetProperty("incidentId").GetGuid());

        // The officer has it with the note, and answers.
        var mine = Assert.Single((await JsonAsync(await officer.GetAsync($"{Checks}/sent-back"))).GetProperty("items").EnumerateArray());
        Assert.Equal("The victim's date of birth is missing.", mine.GetProperty("lastNote").GetString());
        Assert.Empty((await JsonAsync(await supervisor.GetAsync($"{Checks}/sent-back"))).GetProperty("items").EnumerateArray());
        var unknown = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/records-check/answer", new { answer = "Maybe", note = "Words." }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(unknown));
        var answered = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/records-check/answer",
            new { latestStepId = sentBackId, answer = "NothingToChange", note = "She would not give it." }));
        Assert.Equal("Due", answered.GetProperty("state").GetString());
        var notWaiting = await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/incidents/{id}/records-check/answer", new { answer = "Fixed", note = "Again." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("records-review.not-with-officer", Problem.Code(notWaiting));

        // Back on Records' list, checked, and then checked already.
        var back = Assert.Single((await JsonAsync(await clerk.GetAsync(Checks))).GetProperty("items").EnumerateArray());
        Assert.Equal("Answered", back.GetProperty("dueReason").GetString());
        var done = await JsonAsync(await clerk.PostAsync($"/api/v1/incidents/{id}/records-check/check",
            new { basisUtc, latestStepId = answered.GetProperty("last").GetProperty("id").GetGuid() }));
        Assert.Equal("Checked", done.GetProperty("state").GetString());
        Assert.Equal(3, done.GetProperty("history").GetArrayLength());
        var again = await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/incidents/{id}/records-check/check", new { basisUtc }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("records-review.checked", Problem.Code(again));
        Assert.Empty((await JsonAsync(await clerk.GetAsync(Checks))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Another_agency_finds_no_report_and_lists_none()
    {
        var agency = Guid.NewGuid();
        var other = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.RecordsReviewFrom, "2020-01-01");
        await host.SetAgencySettingAsync(other, ConfigurationKeys.RecordsReviewFrom, "2020-01-01");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, other));
        var id = await ApprovedAsync(officer, supervisor);

        Assert.Empty((await JsonAsync(await stranger.GetAsync(Checks))).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/incidents/{id}/records-check")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/records-check/check", new { basisUtc = DateTime.UtcNow })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/records-check/send-back", new { basisUtc = DateTime.UtcNow, note = "Not mine." })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostAsync($"/api/v1/incidents/{id}/records-check/answer", new { answer = "Fixed", note = "Not mine." })).StatusCode);
    }

    [Fact]
    public async Task A_list_asked_for_by_an_unknown_name_is_a_validation_problem()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.RecordsReviewFrom, "2020-01-01");
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));

        var problem = await Problem.ReadAsync(await clerk.GetAsync($"{Checks}?list=Everything"), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheRecordsCheckRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/incidents/records-check", "/api/v1/incidents/records-check/sent-back", "/api/v1/incidents/{id}/records-check",
            "/api/v1/incidents/{id}/records-check/check", "/api/v1/incidents/{id}/records-check/send-back",
            "/api/v1/incidents/{id}/records-check/answer",
        })
        {
            Assert.True(paths.TryGetProperty(path, out var operations), $"{path} is not in the document.");
            Assert.All(operations.EnumerateObject(), o => Assert.False(string.IsNullOrWhiteSpace(o.Value.GetProperty("summary").GetString())));
        }
    }
}
