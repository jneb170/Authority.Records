using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.4 over the real host: a request through <c>/api/v1</c> passes through the same audited pipeline as a page,
/// and its row says it came from the API. A refused request is recorded as well, as CJIS AU-2 c asks.
/// </summary>
public sealed class ApiAuditTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_read_through_the_api_is_audited_as_coming_from_the_api()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var created = await client.PostAsync("/api/v1/incidents", new { localNum = "L-1", description = "Theft from a parked car", cfsNum = "CFS-77" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/incidents/{id}")).StatusCode);

        var rows = await host.AuditRowsForAsync(officer.UserId);
        var view = Assert.Single(rows, r => r.Category == "View" && r.RequestName == "GetIncidentByIdQuery" && r.AggregateId == id);
        Assert.Equal(AuditSources.Api, view.Source);
        Assert.Equal(AuditOutcomes.Succeeded, view.Outcome);
        Assert.Equal(ApiTestHost.AgencyA, view.AgencyId);
        // The create recorded its change; the change rows carry the API as their source too.
        Assert.Contains(rows, r => r.Category == "Change" && r.Source == AuditSources.Api && r.CorrelationId is not null);
    }

    [Fact]
    public async Task A_refused_request_through_the_api_is_recorded()
    {
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher);
        using var client = await host.SignedInAsync(dispatcher);

        var refused = await client.PostAsync("/api/v1/incidents", new { localNum = "L-2", description = "Not allowed", cfsNum = "CFS-78" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var row = Assert.Single(await host.AuditRowsForAsync(dispatcher.UserId), r => r.Outcome == AuditOutcomes.Denied);
        Assert.Equal("CreateIncidentCommand", row.RequestName);
        Assert.Equal(AuditSources.Api, row.Source);
        Assert.Equal("Warning", row.Severity);
    }

    [Fact]
    public async Task A_sign_in_through_the_api_is_recorded_and_its_session_is_on_what_follows()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var created = await client.PostAsync("/api/v1/incidents", new { localNum = "L-3", description = "Bicycle theft", cfsNum = "CFS-79" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/incidents/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);

        var rows = await host.AuditRowsForAsync(officer.UserId);
        var signIns = rows.Where(r => r.Category == AuditCategories.Authentication).ToList();
        Assert.Equal(
            [AuthenticationActions.SecondFactorRequired, AuthenticationActions.SignIn, AuthenticationActions.SignOut],
            signIns.Select(r => r.ActionType));
        Assert.All(signIns, r => Assert.Equal(AuditSources.Api, r.Source));
        Assert.All(signIns, r => Assert.Equal(ApiTestHost.AgencyA, r.AgencyId));
        Assert.Equal("Signed in with a password and an authenticator code.", signIns[1].Message);

        // The session the sign-in issued is on everything done in it, and on its sign-out (CJIS AU-3(1)).
        var session = signIns[1].SessionId;
        Assert.Matches("^[0-9a-f]{32}$", session!);
        Assert.Equal(session, Assert.Single(rows, r => r.Category == "View" && r.AggregateId == id).SessionId);
        Assert.Equal(session, signIns[2].SessionId);
    }

    [Fact]
    public async Task A_user_name_no_account_has_is_recorded_through_the_api()
    {
        var domain = $"d{Guid.NewGuid():N}.example.com";
        var attempted = $"nobody@{domain}";
        var before = (await host.AuthenticationRowsAsync()).Count;
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsync("/api/v1/auth/sign-in", new { email = attempted, password = "whatever1A", noticeAcknowledged = true })).StatusCode);

        // Neither the name nor, since no account uses it, its domain is kept (it may be a password typed in the wrong box).
        var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(before),
            r => r.EventType == "ApiSignIn" && r.Message == "Sign-in refused: no account has that user name.");
        Assert.DoesNotContain("nobody", row.Payload);
        Assert.DoesNotContain(domain, row.Payload);
        Assert.Equal(AuthenticationActions.SignInFailed, row.ActionType);
        Assert.Equal("ApiSignIn", row.EventType);
        Assert.Equal(AuditSources.Api, row.Source);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Null(row.UserId);
        Assert.Null(row.AgencyId);
    }

    [Fact]
    public async Task An_account_that_must_enrol_a_second_factor_is_recorded_as_refused()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer, enrolMfa: false);
        using var client = host.NewClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SignInAsync(officer)).StatusCode);

        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.Category == AuditCategories.Authentication);
        Assert.Equal(AuthenticationActions.SecondFactorNotEnrolled, row.ActionType);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Null(row.SessionId);
    }

    [Fact]
    public async Task Refusals_the_endpoints_decide_before_the_sign_in_manager_are_recorded()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();

        // A second step with no first step behind it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = "123456" })).StatusCode);
        // The password step, then a blank code.
        await client.PostAsync("/api/v1/auth/sign-in", new { email = officer.Email, password = ApiTestHost.Password, noticeAcknowledged = true });
        await client.RefreshAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/v1/auth/sign-in/mfa", new { code = " " })).StatusCode);

        var anonymous = await host.AuthenticationRowsAsync();
        Assert.Contains(anonymous, r => r.UserId is null && r.ActionType == AuthenticationActions.SecondFactorFailed
            && r.Message == "Sign-in refused: the second step came without the first, or after it had expired.");
        var blank = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.ActionType == AuthenticationActions.SecondFactorFailed);
        Assert.Equal("Sign-in refused: the code was blank or too long.", blank.Message);
    }
}
