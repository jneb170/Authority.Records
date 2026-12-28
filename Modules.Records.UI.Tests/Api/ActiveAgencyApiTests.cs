using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Classic B0 (Documents/specs/classic-B0-active-agency.md), the API half: a session works in one agency at a time, the
/// one the server stored for it and checked against the account's agencies on every request; the client can only state
/// which agency its page was loaded for, never choose one. The cases are the specification's "How the tests prove no
/// cross-agency read" 1 to 11, with case 2's pages outside <c>/api</c> (D19); the classic header itself (case 13) is in
/// <c>ActiveAgencyContextTests</c> and <c>MainLayoutAgencyTests</c>.
/// </summary>
/// <remarks>
/// The fixture, per test: an account whose home agency is H and which also belongs to O, both in the test jurisdiction
/// and with the older role set the two shared test agencies have; agency C of the same jurisdiction, which it does not
/// belong to; an agency of another jurisdiction and an inactive one, which it does belong to. Fresh agencies each time,
/// so a test that changes one (a role, a membership) leaves the others alone.
/// </remarks>
public sealed class ActiveAgencyApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private sealed record Fixture(
        TestAccount Account, Guid Home, Guid Other, Guid NotAMember, Guid OtherJurisdiction, Guid Inactive);

    /// <summary>An agency of the test jurisdiction (or <paramref name="jurisdiction"/>), as the two shared test agencies are.</summary>
    private async Task<Guid> AgencyAsync(string name, Guid? jurisdiction = null)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, jurisdiction, name, code: name[..3].ToUpperInvariant());
        await host.KeepRolesOnLegacyBasisAsync(agency);
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }

    private async Task<Fixture> TwoAgencyAccountAsync(string role = RoleNames.Supervisor)
    {
        var home = await AgencyAsync("Harbor Police");
        var other = await AgencyAsync("Orchard Police");
        var notAMember = await AgencyAsync("Canyon Police");
        var otherJurisdiction = await AgencyAsync("Xenia Police", Guid.NewGuid());
        var inactive = await AgencyAsync("Ivy Police");
        await host.SetAgencyActiveAsync(inactive, false);

        var account = await host.CreateUserAsync(role, home);
        foreach (var agency in new[] { other, otherJurisdiction, inactive })
            await host.AddMembershipAsync(account.UserId, agency);
        return new Fixture(account, home, other, notAMember, otherJurisdiction, inactive);
    }

    private static async Task<JsonElement> MeAsync(ApiClient client) => await JsonAsync(await client.GetAsync("/api/v1/auth/me"));

    private static async Task<Guid?> AgencyOfAsync(ApiClient client) =>
        (await MeAsync(client)).GetProperty("agencyId") is { ValueKind: JsonValueKind.String } agency ? agency.GetGuid() : null;

    /// <summary>Switches the session, and has the client state the new agency from then on, as the React app's restart does.</summary>
    private static async Task<JsonElement> SwitchAsync(ApiClient client, Guid agencyId)
    {
        var me = await JsonAsync(await client.PutAsync("/api/v1/auth/active-agency", new { agencyId }));
        client.StateAgency(agencyId);
        return me;
    }

    private static string ProblemWithoutTrace(string body) => Problem.WithoutTrace(body);

    [Fact]
    public async Task Before_a_switch_the_session_works_in_the_home_agency_and_me_lists_where_it_may_go()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);

        var me = await MeAsync(client);
        Assert.Equal(f.Home, me.GetProperty("agencyId").GetGuid());
        Assert.Equal("Harbor Police", me.GetProperty("agencyName").GetString());
        Assert.Equal(f.Home, me.GetProperty("homeAgencyId").GetGuid());
        // Only the agencies it may work in: active and in its jurisdiction. Not C, the other jurisdiction's or the inactive one.
        var agencies = me.GetProperty("agencies").EnumerateArray()
            .Select(a => (a.GetProperty("id").GetGuid(), a.GetProperty("name").GetString(), a.GetProperty("isHome").GetBoolean()))
            .ToList();
        Assert.Equal([(f.Home, "Harbor Police", true), (f.Other, "Orchard Police", false)], agencies);

        // A new sign-in starts in the home agency (D3) even after the last session switched.
        await SwitchAsync(client, f.Other);
        using var again = await host.SignedInAsync(f.Account);
        Assert.Equal(f.Home, await AgencyOfAsync(again));
    }

    [Fact]
    public async Task Records_follow_the_session_and_another_agencys_records_are_not_found_on_any_route()
    {
        var f = await TwoAgencyAccountAsync();
        // O numbers its reports its own way, so a report numbered by the wrong agency shows.
        await host.SetAgencySettingAsync(f.Other, ConfigurationKeys.IncidentFormat, "ORC-yyyy-xxxxx");
        using var client = await host.SignedInAsync(f.Account);
        client.StateAgency(f.Home);

        var homeIncident = await CreateIncidentAsync(client, "Harbor report");
        var homeArrest = await CreateArrestAsync(client);
        var homeCitation = await CreateCitationAsync(client, "Harbor citation");
        var sharedName = await CreatePersonAsync(client);
        Assert.Equal(f.Home, await host.RecordAgencyAsync("Incidents", homeIncident));

        await SwitchAsync(client, f.Other);
        var otherIncident = await CreateIncidentAsync(client, "Orchard report");
        var otherArrest = await CreateArrestAsync(client);
        var otherCitation = await CreateCitationAsync(client, "Orchard citation");
        // Created where the session works now, whatever the account's home agency is.
        Assert.Equal(f.Other, await host.RecordAgencyAsync("Incidents", otherIncident));
        Assert.Equal(f.Other, await host.RecordAgencyAsync("Arrests", otherArrest));
        Assert.Equal(f.Other, await host.RecordAgencyAsync("Citations", otherCitation));
        Assert.StartsWith("ORC-", (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{otherIncident}")))
            .GetProperty("details").GetProperty("incidentNum").GetString());

        foreach (var route in new[]
                 {
                     $"/api/v1/incidents/{homeIncident}", $"/api/v1/arrests/{homeArrest}", $"/api/v1/citations/{homeCitation}",
                     $"/api/v1/arrests/{homeArrest}/mugshots",
                 })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.GetAsync(route), HttpStatusCode.NotFound)));
        // Nor can the session write to, lock, delete or print them by id: the agency it left is out of its reach.
        foreach (var request in new (HttpMethod Method, string Route, object? Body)[]
                 {
                     (HttpMethod.Post, $"/api/v1/incidents/{homeIncident}/lock", null),
                     (HttpMethod.Put, $"/api/v1/incidents/{homeIncident}", new { description = "Written from the other agency", expectedVersion = Guid.Empty }),
                     (HttpMethod.Delete, $"/api/v1/incidents/{homeIncident}", null),
                     (HttpMethod.Post, $"/api/v1/incidents/{homeIncident}/report", null),
                     (HttpMethod.Post, $"/api/v1/arrests/{homeArrest}/lock", null),
                     (HttpMethod.Post, $"/api/v1/citations/{homeCitation}/lock", null),
                 })
        {
            var refused = await client.SendAsync(request.Method, request.Route, request.Body);
            Assert.True(refused.StatusCode == HttpStatusCode.NotFound, $"{request.Method} {request.Route}: {(int)refused.StatusCode}");
        }
        // The lists hold only the agency's own; the home agency's reports are not among them.
        var incidents = await (await client.GetAsync("/api/v1/incidents?pageSize=200")).Content.ReadAsStringAsync();
        // Letters only, and the whole id: a run of digits could be part of a record number by chance.
        Assert.DoesNotContain("Harbor report", incidents);
        Assert.DoesNotContain(homeIncident.ToString(), incidents, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Orchard report", incidents);
        var citations = await (await client.GetAsync("/api/v1/citations?pageSize=200")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Harbor citation", citations);
        Assert.DoesNotContain(homeCitation.ToString(), citations, StringComparison.OrdinalIgnoreCase);
        // A list export is the agency's own list too.
        var export = await client.PostAsync("/api/v1/incidents/export", new { });
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var exported = await export.Content.ReadAsStringAsync();
        Assert.Contains("Orchard report", exported);
        Assert.DoesNotContain("Harbor report", exported);
        // A name is the jurisdiction's, so it is found from either agency.
        await JsonAsync(await client.GetAsync($"/api/v1/names/{sharedName}"));

        // And back: the other way round. The home agency's report is as it was: unlocked, not deleted, not rewritten.
        await SwitchAsync(client, f.Home);
        var unchanged = await JsonAsync(await client.GetAsync($"/api/v1/incidents/{homeIncident}"));
        Assert.Equal("Harbor report", unchanged.GetProperty("details").GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{homeIncident}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/incidents/{homeIncident}/lock")).StatusCode);
        foreach (var route in new[] { $"/api/v1/incidents/{otherIncident}", $"/api/v1/arrests/{otherArrest}", $"/api/v1/citations/{otherCitation}" })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.GetAsync(route), HttpStatusCode.NotFound)));
        var homeList = await (await client.GetAsync("/api/v1/incidents?pageSize=200")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Orchard report", homeList);
        Assert.DoesNotContain(otherIncident.ToString(), homeList, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_pages_and_images_outside_the_api_follow_the_session_too()
    {
        // The citation PDF page and the mugshot endpoint are not under /api: their agency was the account's own
        // until the classic header followed the session (D19). Now they answer the session's agency's records only.
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        client.StateAgency(f.Home);
        var (homeCitation, homeMugshot) = await CitationAndMugshotAsync(client, "Harbor citation");
        await SwitchAsync(client, f.Other);
        var (otherCitation, otherMugshot) = await CitationAndMugshotAsync(client, "Orchard citation");

        async Task AnswersAsync(long served, string servedImage, long refused, string refusedImage)
        {
            var pdf = await client.GetAsync($"/citations/{served}/texas-pdf");
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(servedImage)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/citations/{refused}/texas-pdf")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(refusedImage)).StatusCode);
        }

        // The classic header's old cookie, naming the agency the session left, chooses nothing on these either.
        client.Http.DefaultRequestHeaders.Add("Cookie", $"authority-records-active-agency={f.Home}");
        await AnswersAsync(otherCitation, otherMugshot, homeCitation, homeMugshot);
        await SwitchAsync(client, f.Home);
        await AnswersAsync(homeCitation, homeMugshot, otherCitation, otherMugshot);
    }

    /// <summary>A citation's record number and the address of an arrest's mugshot, both made where the session works.</summary>
    private static async Task<(long Citation, string Mugshot)> CitationAndMugshotAsync(ApiClient client, string description)
    {
        var citation = await CreateCitationAsync(client, description);
        var number = (await JsonAsync(await client.GetAsync($"/api/v1/citations/{citation}"))).GetProperty("recordNumber").GetInt64();
        var form = new System.Net.Http.MultipartFormDataContent();
        var png = new System.Net.Http.ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52]);
        png.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(png, "file", "front.png");
        var uploaded = await JsonAsync(await client.PostAsync($"/api/v1/arrests/{await CreateArrestAsync(client)}/mugshots", form),
            HttpStatusCode.Created);
        var mugshot = Assert.Single(uploaded.GetProperty("mugshots").EnumerateArray()).GetProperty("publicUrl").GetString()!;
        return (number, mugshot);
    }

    [Fact]
    public async Task A_case_follows_the_session_too()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        client.StateAgency(f.Home);
        var incidentId = await CreateCompleteIncidentAsync(client);
        await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incidentId}/open"));
        var caseId = (await JsonAsync(await client.PostAsync($"/api/v1/incidents/{incidentId}/case"), HttpStatusCode.Created))
            .GetProperty("summary").GetProperty("id").GetGuid();
        await JsonAsync(await client.GetAsync($"/api/v1/cases/{caseId}"));

        await SwitchAsync(client, f.Other);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.GetAsync($"/api/v1/cases/{caseId}"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task A_refused_switch_is_one_404_for_every_reason_changes_nothing_and_is_recorded_as_refused()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        var unknown = Guid.Parse("5d0c3e1f-7a2b-4c9d-8e6f-1a2b3c4d5e6f");

        var bodies = new List<string>();
        foreach (var target in new[] { f.NotAMember, f.OtherJurisdiction, f.Inactive, unknown })
        {
            var response = await client.PutAsync("/api/v1/auth/active-agency", new { agencyId = target });
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            var body = ProblemWithoutTrace(problem.GetRawText());
            // The id asked for is never echoed back.
            Assert.DoesNotContain(target.ToString(), body, StringComparison.OrdinalIgnoreCase);
            bodies.Add(body);
        }
        // No oracle: an agency that exists elsewhere reads as one that does not exist at all (D7).
        Assert.Single(bodies.Distinct());

        Assert.Equal(f.Home, await AgencyOfAsync(client));
        Assert.Null(Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).ActiveAgencyId);
        var refused = (await host.AuditRowsOfAsync(f.Account.UserId)).Where(r => r.ActionType == AuthenticationActions.ActiveAgencyRefused).ToList();
        Assert.Equal(4, refused.Count);
        Assert.All(refused, r =>
        {
            Assert.Equal(AuditOutcomes.Denied, r.Outcome);
            Assert.Equal(AuditCategories.Authentication, r.Category);
            Assert.Equal(f.Home, r.AgencyId); // in the agency the session is in
        });
        Assert.DoesNotContain(await host.AuditRowsOfAsync(f.Account.UserId), r => r.ActionType == AuthenticationActions.ActiveAgencyChanged);

        // A body that names no agency is malformed, not a refusal: 400, and no row.
        foreach (var body in new object[] { new { agencyId = Guid.Empty }, new { } })
        {
            var malformed = await client.PutAsync("/api/v1/auth/active-agency", body);
            var problem = await Problem.ReadAsync(malformed, HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty("AgencyId", out _));
        }
        Assert.Equal(4, (await host.AuditRowsOfAsync(f.Account.UserId)).Count(r => r.ActionType == AuthenticationActions.ActiveAgencyRefused));
    }

    [Fact]
    public async Task Nothing_a_client_sends_chooses_the_agency()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        await SwitchAsync(client, f.Other);
        var otherIncident = await CreateIncidentAsync(client, "Orchard burglary");
        await SwitchAsync(client, f.Home);
        var rowsBefore = (await host.AuditRowsOfAsync(f.Account.UserId)).Count;

        // A page that states the other agency is refused, safe method or not, and nothing runs.
        client.StateAgency(f.Other);
        Assert.Equal("agency-changed", Problem.Code(await Problem.ReadAsync(await client.GetAsync($"/api/v1/incidents/{otherIncident}"), HttpStatusCode.Conflict)));
        Assert.Equal("agency-changed", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync("/api/v1/incidents", new { description = "Never saved" }), HttpStatusCode.Conflict)));
        // The page's agency is judged before its token (D13): a stale page with no token is told the agency changed, which
        // the client never replays, not that its token is missing, which it would answer by fetching one and sending again.
        Assert.Equal("agency-changed", Problem.Code(await Problem.ReadAsync(
            await client.SendAsync(HttpMethod.Post, "/api/v1/incidents", new { description = "Never saved" }, withToken: false),
            HttpStatusCode.Conflict)));
        Assert.Equal(rowsBefore, (await host.AuditRowsOfAsync(f.Account.UserId)).Count);

        // Without the header the session is still where it was.
        client.StateAgency(null);
        Assert.Equal(f.Home, await AgencyOfAsync(client));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.GetAsync($"/api/v1/incidents/{otherIncident}"), HttpStatusCode.NotFound)));

        // An agency in the query string or the body is ignored.
        client.StateAgency(f.Home);
        Assert.Equal(f.Home, (await JsonAsync(await client.GetAsync($"/api/v1/auth/me?agencyId={f.Other}"))).GetProperty("agencyId").GetGuid());
        var created = (await JsonAsync(await client.PostAsync("/api/v1/incidents", new { description = "Body names another agency", agencyId = f.Other }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(f.Home, await host.RecordAgencyAsync("Incidents", created));

        // So is the classic header's cookie.
        client.Http.DefaultRequestHeaders.Add("Cookie", $"authority-records-active-agency={f.Other}");
        Assert.Equal(f.Home, await AgencyOfAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/incidents/{otherIncident}")).StatusCode);
        var list = await (await client.GetAsync("/api/v1/incidents?pageSize=200")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Orchard burglary", list);
        Assert.DoesNotContain("Never saved", list);
    }

    [Fact]
    public async Task An_unsafe_request_must_state_the_agency_when_the_account_may_work_in_several()
    {
        var f = await TwoAgencyAccountAsync();
        using var several = await host.SignedInAsync(f.Account);

        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await several.PostAsync("/api/v1/incidents", new { description = "Unstated agency" }), HttpStatusCode.BadRequest)));
        // A safe method may leave it out.
        await JsonAsync(await several.GetAsync("/api/v1/incidents?pageSize=1"));
        // A header that is not one agency id is refused as unreadable.
        several.Http.DefaultRequestHeaders.Add("X-Active-Agency", "harbor");
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await several.GetAsync("/api/v1/incidents?pageSize=1"), HttpStatusCode.BadRequest)));
        several.StateAgency(f.Home);
        await CreateIncidentAsync(several, "Stated agency");

        // An account of one agency need not state it: every client from before B0 keeps working.
        using var one = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, f.Home));
        await CreateIncidentAsync(one, "One agency, nothing stated");
    }

    [Fact]
    public async Task A_stored_agency_the_account_may_no_longer_work_in_is_put_back_once_and_never_acted_in()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        await SwitchAsync(client, f.Other);
        var session = Assert.Single(await host.SessionsOfAsync(f.Account.UserId));
        Assert.Equal(f.Other, session.ActiveAgencyId);

        // The account leaves O behind the session's back (no stamp rotated), then several requests arrive together.
        await host.RemoveMembershipAsync(f.Account.UserId, f.Other);
        await host.ForgetCachedSessionAsync(session.Id);
        client.StateAgency(null);
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => AgencyOfAsync(client)));

        Assert.All(answers, agency => Assert.Equal(f.Home, agency));
        Assert.Null(Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).ActiveAgencyId);
        var reset = Assert.Single(await host.AuditRowsOfAsync(f.Account.UserId), r => r.ActionType == AuthenticationActions.ActiveAgencyReset);
        Assert.Equal(f.Home, reset.AgencyId);
        Assert.Equal(session.Id, reset.SessionId);

        // A value the account never had (written straight to the row) is treated the same way.
        await host.SetStoredActiveAgencyAsync(session.Id, f.NotAMember);
        Assert.Equal(f.Home, await AgencyOfAsync(client));
        Assert.Null(Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).ActiveAgencyId);
        Assert.Equal(2, (await host.AuditRowsOfAsync(f.Account.UserId)).Count(r => r.ActionType == AuthenticationActions.ActiveAgencyReset));
    }

    [Fact]
    public async Task Two_sessions_of_one_account_each_keep_their_own_agency()
    {
        var f = await TwoAgencyAccountAsync();
        using var first = await host.SignedInAsync(f.Account);
        using var second = await host.SignedInAsync(f.Account);

        await SwitchAsync(first, f.Other);

        Assert.Equal(f.Other, await AgencyOfAsync(first));
        Assert.Equal(f.Home, await AgencyOfAsync(second));
        second.StateAgency(f.Home);
        Assert.Equal(f.Home, await host.RecordAgencyAsync("Incidents", await CreateIncidentAsync(second)));
        Assert.Equal(f.Other, await host.RecordAgencyAsync("Incidents", await CreateIncidentAsync(first)));
    }

    [Fact]
    public async Task The_switch_needs_the_antiforgery_token_and_a_session_and_works_from_a_page_of_another_agency()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);

        var noToken = await client.SendAsync(HttpMethod.Put, "/api/v1/auth/active-agency", new { agencyId = f.Other }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(noToken, HttpStatusCode.BadRequest)));
        Assert.Equal(f.Home, await AgencyOfAsync(client));

        // The switch is under /auth, so a page that states another agency can still switch (back).
        client.StateAgency(f.NotAMember);
        Assert.Equal(f.Other, (await SwitchAsync(client, f.Other)).GetProperty("agencyId").GetGuid());

        using var signedOut = host.NewClient();
        await signedOut.RefreshAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedOut.PutAsync("/api/v1/auth/active-agency", new { agencyId = f.Other })).StatusCode);

        // A copy of a cookie whose session has ended cannot switch it (case 7): the session is gone, not merely signed out here.
        var cookies = await CookieHeaderAsync(client);
        using var copy = host.NewClient();
        copy.Http.DefaultRequestHeaders.Add("Cookie", cookies);
        copy.AntiforgeryToken = client.AntiforgeryToken;
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.PutAsync("/api/v1/auth/active-agency", new { agencyId = f.Home })).StatusCode);
        var ended = Assert.Single(await host.SessionsOfAsync(f.Account.UserId));
        Assert.NotNull(ended.EndedUtc);
        Assert.Equal(f.Other, ended.ActiveAgencyId);
    }

    /// <summary>The cookies <paramref name="client"/>'s jar would send, as one <c>Cookie</c> header.</summary>
    private static async Task<string> CookieHeaderAsync(ApiClient client)
    {
        // The test client keeps its jar inside the handler; a request echoes what it sends through the test server.
        var probe = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        var response = await client.Http.SendAsync(probe);
        response.EnsureSuccessStatusCode();
        return string.Join("; ", probe.Headers.TryGetValues("Cookie", out var values) ? values : []);
    }

    [Fact]
    public async Task A_switch_is_recorded_in_both_agencies_before_it_takes_effect_and_access_rows_follow_it()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        var me = await SwitchAsync(client, f.Other);
        Assert.Equal(f.Other, me.GetProperty("agencyId").GetGuid());
        Assert.Equal("Orchard Police", me.GetProperty("agencyName").GetString());
        var sessionId = Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).Id;

        // One row in the agency left and one in the agency entered (D8), each saying where the session came from and went.
        var changed = (await host.AuditRowsOfAsync(f.Account.UserId))
            .Where(r => r.ActionType == AuthenticationActions.ActiveAgencyChanged).ToList();
        Assert.Equal(new[] { f.Home, f.Other }.Order(), changed.Select(r => r.AgencyId!.Value).Order());
        Assert.All(changed, r =>
        {
            Assert.Equal(AuditOutcomes.Succeeded, r.Outcome);
            Assert.Equal(AuditCategories.Authentication, r.Category);
            Assert.Equal(sessionId, r.SessionId);
            using var payload = JsonDocument.Parse(r.Payload);
            Assert.Equal(f.Home, payload.RootElement.GetProperty("fromAgencyId").GetGuid());
            Assert.Equal(f.Other, payload.RootElement.GetProperty("toAgencyId").GetGuid());
        });

        // What the session reads from now on is recorded in the agency it works in.
        await JsonAsync(await client.GetAsync("/api/v1/incidents?pageSize=1"));
        var access = (await host.AuditRowsOfAsync(f.Account.UserId)).Last(r => r.Category != AuditCategories.Authentication);
        Assert.Equal(f.Other, access.AgencyId);

        // Choosing the agency already active writes nothing.
        var before = (await host.AuditRowsOfAsync(f.Account.UserId)).Count;
        await SwitchAsync(client, f.Other);
        Assert.Equal(before, (await host.AuditRowsOfAsync(f.Account.UserId)).Count);

        // Each agency's own audit search (1.4 D19: a row never leaves its agency) sees its half of the move and nothing the
        // session did in the other agency.
        using var homeAuditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, f.Home));
        using var otherAuditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, f.Other));
        async Task<List<JsonElement>> RowsSeenByAsync(ApiClient auditor) =>
            (await JsonAsync(await auditor.PostAsync("/api/v1/audit/entries/search", new { userId = f.Account.UserId, pageSize = 200 })))
                .GetProperty("items").EnumerateArray().ToList();
        var seenInHome = await RowsSeenByAsync(homeAuditor);
        var seenInOther = await RowsSeenByAsync(otherAuditor);
        Assert.Equal("The session moved to another agency at its user's request.",
            Assert.Single(seenInHome, r => r.GetProperty("actionType").GetString() == AuthenticationActions.ActiveAgencyChanged)
                .GetProperty("message").GetString());
        Assert.Equal("The session moved into this agency at its user's request.",
            Assert.Single(seenInOther, r => r.GetProperty("actionType").GetString() == AuthenticationActions.ActiveAgencyChanged)
                .GetProperty("message").GetString());
        Assert.Contains(seenInOther, r => r.GetProperty("id").GetGuid() == access.Id);
        Assert.DoesNotContain(seenInHome, r => r.GetProperty("id").GetGuid() == access.Id);
        Assert.Empty(seenInHome.Select(r => r.GetProperty("id").GetGuid()).Intersect(seenInOther.Select(r => r.GetProperty("id").GetGuid())));
    }

    [Fact]
    public async Task Permissions_follow_the_active_agency_and_a_jurisdiction_power_the_home_agency()
    {
        var f = await TwoAgencyAccountAsync();
        // In O a supervisor may not write incidents; in H the role is as it always was.
        await host.SetAgencyRolePermissionsAsync(f.Other, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentWrite).ToArray());
        using var client = await host.SignedInAsync(f.Account);
        client.StateAgency(f.Home);

        var inHome = (await MeAsync(client)).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToList();
        Assert.Contains(Permissions.IncidentWrite, inHome);
        await CreateIncidentAsync(client);

        var inOther = (await SwitchAsync(client, f.Other)).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToList();
        Assert.DoesNotContain(Permissions.IncidentWrite, inOther);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync("/api/v1/incidents", new { description = "Not in this agency" }), HttpStatusCode.Forbidden)));
        // A jurisdiction-level permission is decided by the home agency, so it is the same wherever the session works.
        Assert.Equal(inHome.Where(Permissions.IsJurisdictionLevel), inOther.Where(Permissions.IsJurisdictionLevel));
    }

    [Fact]
    public async Task A_session_whose_agencies_are_all_closed_to_it_may_do_nothing_until_it_ends()
    {
        // An administrator whose only agency is deactivated while its session is open (deactivation rotates no stamp).
        var harbor = await AgencyAsync("Harbor Police");
        var administrator = await host.CreateUserAsync(RoleNames.Admin, harbor);
        using var client = await host.SignedInAsync(administrator);
        client.StateAgency(harbor);
        await CreateIncidentAsync(client, "Before the agency closed");
        await host.SetAgencyActiveAsync(harbor, false);
        await host.ForgetCachedSessionAsync(Assert.Single(await host.SessionsOfAsync(administrator.UserId)).Id);
        client.StateAgency(null);

        // It works in no agency, and no agency is a place with no roles, not the default role set (D4, D10).
        var me = await MeAsync(client);
        Assert.Equal(JsonValueKind.Null, me.GetProperty("agencyId").ValueKind);
        Assert.Empty(me.GetProperty("agencies").EnumerateArray());
        Assert.DoesNotContain(me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!), p => !Permissions.IsJurisdictionLevel(p));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.ReportApprovalRequired}", new { value = ReportApprovalTypes.None }),
            HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync("/api/v1/incidents", new { description = "After the agency closed" }), HttpStatusCode.Forbidden)));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/incidents?pageSize=1")).StatusCode);
    }

    [Fact]
    public async Task A_session_whose_agencies_are_all_closed_to_it_is_refused_the_classic_pages_and_images_too()
    {
        // The pages and images outside /api judged a session in no agency by the default role set. A module an agency
        // switches on was already refused there (no agency chose it), but the core ones were not: a supervisor or an
        // administrator whose agency was deactivated still opened the name, location and administration pages and the
        // images. They now apply the API's rule (D10): no agency, no agency permission.
        var harbor = await AgencyAsync("Harbor Police");
        var orchard = await AgencyAsync("Orchard Police");
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, harbor);
        var administrator = await host.CreateUserAsync(RoleNames.Admin, harbor);
        var neighbour = await host.CreateUserAsync(RoleNames.Supervisor, orchard);
        using var client = await host.SignedInAsync(supervisor);
        using var admin = await host.SignedInAsync(administrator);
        using var stillOpen = await host.SignedInAsync(neighbour);
        client.StateAgency(harbor);
        admin.StateAgency(harbor);
        stillOpen.StateAgency(orchard);
        var (citation, mugshot) = await CitationAndMugshotAsync(client, "Before the agency closed");
        var (orchardCitation, orchardMugshot) = await CitationAndMugshotAsync(stillOpen, "Orchard stays open");
        // A name to print: the name print page was a core classic page (the duplicate queue was too, until B9).
        var name = (await JsonAsync(await client.GetAsync($"/api/v1/names/{await CreatePersonAsync(client)}"))).GetProperty("recordNumber").GetInt64();
        // The name and location create forms are React screens since classic retirement A2, the Picklists pages since B5,
        // the possible duplicate queue since B9 and the name print since B10: their addresses are redirects that keep the
        // pages' policies, so they are refused alike below.
        string[] corePages = [$"/names/{name}/print", "/names/duplicates", "/admin/picklists", "/names/create", "/locations/create"];

        // Working in its agency, each is served, as before; a removed page's address is followed to its React screen
        // (classic retirement A1, A2, B6 and B9), its policy kept.
        async Task ServedAsync(ApiClient who, long number, string image)
        {
            Assert.Equal(HttpStatusCode.OK, (await who.GetAsync($"/citations/{number}/texas-pdf")).StatusCode);
            foreach (var (address, target) in new[]
                     {
                         ("/incidents", "/app/incidents"), ("/citations", "/app/citations"),
                         ("/names/create", "/app/names/new"), ("/locations/create", "/app/locations/new"),
                         ("/admin/picklists", "/app/admin/picklists"), ("/names/duplicates", "/app/names/duplicates"),
                         ($"/citations/{number}", $"/app/citations/by-number/{number}"),
                         ($"/names/{name}/print", $"/app/names/by-number/{name}"),
                     })
            {
                var redirect = await who.GetAsync(address);
                Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
                Assert.Equal(target, redirect.Headers.Location?.OriginalString);
            }
            Assert.Equal(HttpStatusCode.OK, (await who.GetAsync(image)).StatusCode);
        }

        await ServedAsync(client, citation, mugshot);
        await ServedAsync(stillOpen, orchardCitation, orchardMugshot);
        // The Users page is the React screen since classic retirement B1: its address redirects there, its policy kept.
        var users = await admin.GetAsync("/admin/users");
        Assert.Equal(HttpStatusCode.Redirect, users.StatusCode);
        Assert.Equal("/app/admin/users", users.Headers.Location?.OriginalString);
        await SentHomeAsync(client);

        await host.SetAgencyActiveAsync(harbor, false);
        foreach (var account in new[] { supervisor, administrator })
            await host.ForgetCachedSessionAsync(Assert.Single(await host.SessionsOfAsync(account.UserId)).Id);
        client.StateAgency(null);
        admin.StateAgency(null);
        Assert.Equal(JsonValueKind.Null, (await MeAsync(client)).GetProperty("agencyId").ValueKind);

        // In no agency, the page policy refuses each core page and the image before anything is read: the access-denied
        // page. Before, these answered 200, and the image 404 only because no agency owns it.
        static void SentToAccessDenied(HttpResponseMessage refused)
        {
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            Assert.Equal("/account/access-denied", new Uri(new Uri("http://localhost"), refused.Headers.Location!).AbsolutePath);
        }

        foreach (var page in corePages.Append(mugshot))
            SentToAccessDenied(await client.GetAsync(page));
        SentToAccessDenied(await admin.GetAsync("/admin/users"));
        // A page of a switchable module stays not found, as it already was: a record type it cannot read (PageRefusal). The
        // removed pages' addresses are refused alike, by the policies their redirects keep.
        foreach (var page in new[] { "/incidents", "/incidents/create", "/citations", $"/citations/{citation}", $"/citations/{citation}/texas-pdf" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(page)).StatusCode);

        // The site's root and the location and name pages' addresses (redirects since classic retirement A4 and B8), which
        // asked only for a signed-in user, still send the session to the React app, whose shell gives it the banner's
        // message (NoAgencyBanner, tested in web/src/layout/noAgency.test.tsx and AppShell.test.tsx) over its page for a
        // role with no screen there (NoScreensScreen). No classic page that asks for nothing but a signed-in user is left.
        await SentHomeAsync(client);
        foreach (var (address, target) in new[]
                 {
                     ("/locations/1", "/app/locations/by-number/1"), ("/names", "/app/names"), ("/names/1", "/app/names/by-number/1"),
                 })
        {
            var redirect = await client.GetAsync(address);
            Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
            Assert.Equal(target, redirect.Headers.Location?.OriginalString);
        }

        // A session in an agency that is still open is unchanged.
        await ServedAsync(stillOpen, orchardCitation, orchardMugshot);
        // The administration pages are the last classic pages since the arrest page went (classic retirement B11): one
        // served to an administrator of the agency still open shows no banner.
        using var orchardAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, orchard));
        orchardAdmin.StateAgency(orchard);
        Assert.DoesNotContain(NoAgencyBanner, await HtmlAsync(orchardAdmin, "/admin/logs"));
        await SentHomeAsync(stillOpen);
    }

    /// <summary>The site's root, a redirect since the classic home went (classic retirement A1b), to the React app's start.</summary>
    private static async Task SentHomeAsync(ApiClient client)
    {
        var root = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        Assert.Equal("/app/start", root.Headers.Location?.OriginalString);
    }

    /// <summary>The classic layout's banner for a session in no agency whose account has a home agency.</summary>
    private const string NoAgencyBanner = "its pages are unavailable until an administrator restores your agency access";

    private static async Task<string> HtmlAsync(ApiClient client, string path)
    {
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task A_super_user_works_in_no_agency_and_a_jurisdiction_administrator_in_its_first_by_name()
    {
        var harbor = await AgencyAsync("Harbor Police");
        using var super = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Super, Guid.Empty));
        var superMe = await MeAsync(super);
        Assert.Equal(JsonValueKind.Null, superMe.GetProperty("agencyId").ValueKind);
        Assert.Empty(superMe.GetProperty("agencies").EnumerateArray());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await super.PutAsync("/api/v1/auth/active-agency", new { agencyId = harbor }), HttpStatusCode.NotFound)));
        Assert.Equal(JsonValueKind.Null, (await MeAsync(super)).GetProperty("agencyId").ValueKind);

        // An administrator of the jurisdiction (no agency of its own) works in its first agency by name, never an inactive one.
        var zulu = await AgencyAsync("Zulu Police");
        var mike = await AgencyAsync("Mike Police");
        var alpha = await AgencyAsync("Alpha Police");
        await host.SetAgencyActiveAsync(alpha, false);
        var administrator = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        foreach (var agency in new[] { zulu, mike, alpha })
            await host.AddMembershipAsync(administrator.UserId, agency);
        using var client = await host.SignedInAsync(administrator);

        var me = await MeAsync(client);
        Assert.Equal(mike, me.GetProperty("agencyId").GetGuid());
        Assert.Equal(JsonValueKind.Null, me.GetProperty("homeAgencyId").ValueKind);
        Assert.Equal([mike, zulu], me.GetProperty("agencies").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));
        Assert.Equal(zulu, (await SwitchAsync(client, zulu)).GetProperty("agencyId").GetGuid());
    }

    [Fact]
    public async Task User_administration_follows_the_session_and_a_stale_agency_is_refused_before_anything_runs()
    {
        // Classic B1a: the routes hold admin.users only where the session works. A Records clerk who manages users in H only
        // (H's role gives it; O's does not) is refused in O, and a page stating H after the session moved changes nothing.
        var f = await TwoAgencyAccountAsync(RoleNames.Records);
        await host.SetAgencyRolePermissionsAsync(f.Home, RoleNames.Records, [.. RolePermissions.For(RoleNames.Records), Permissions.AdminUsers]);
        var officer = await host.CreateUserAsync(RoleNames.Officer, f.Home);
        using var client = await host.SignedInAsync(f.Account);
        client.StateAgency(f.Home);

        var listed = await JsonAsync(await client.GetAsync("/api/v1/users?pageSize=200"));
        Assert.Contains(listed.GetProperty("items").EnumerateArray(), u => u.GetProperty("id").GetGuid() == officer.UserId);

        await SwitchAsync(client, f.Other);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/users"), HttpStatusCode.Forbidden)));

        // A page still stating H: 409 before the request runs, on every route that changes an account.
        client.StateAgency(f.Home);
        var email = $"stale-{Guid.NewGuid():N}@api-tests.example";
        foreach (var response in new[]
                 {
                     await client.PostAsync("/api/v1/users", new
                     {
                         firstName = "Stale", lastName = "Page", email, primaryAgencyId = f.Home, roles = new[] { RoleNames.Officer },
                     }),
                     await client.PutAsync($"/api/v1/users/{officer.UserId}", new
                     {
                         firstName = "Stale", lastName = "Page", email = officer.Email, isActive = false, primaryAgencyId = f.Home,
                         roles = new[] { RoleNames.Officer },
                     }),
                     await client.PostAsync($"/api/v1/users/{officer.UserId}/password-reset"),
                     await client.PostAsync($"/api/v1/users/{officer.UserId}/mfa-reset"),
                     await client.DeleteAsync($"/api/v1/users/{officer.UserId}"),
                 })
            Assert.Equal("agency-changed", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Conflict)));

        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<global::Shared.Infrastructure.Identity.ApplicationUser>>();
        Assert.Null(await users.FindByEmailAsync(email));
        var stored = await users.FindByIdAsync(officer.UserId.ToString());
        Assert.Equal((true, true, (string?)null), (stored!.IsActive, stored.TwoFactorEnabled, stored.PasswordChangeRequired));
    }

    [Fact]
    public async Task A_jurisdiction_administrator_manages_the_users_of_its_agencies_and_with_none_active_is_not_refused()
    {
        // The ruling of 11 December (#677): an Admin with no home agency keeps the Admin role's agency-level permissions in no
        // agency. With memberships it works in its first agency by name, and manages the users of each agency it belongs to.
        var zulu = await AgencyAsync("Zulu Police");
        var mike = await AgencyAsync("Mike Police");
        var elsewhere = await AgencyAsync("Echo Police");
        var administrator = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        foreach (var agency in new[] { zulu, mike })
            await host.AddMembershipAsync(administrator.UserId, agency);
        var inZulu = await host.CreateUserAsync(RoleNames.Officer, zulu);
        var inMike = await host.CreateUserAsync(RoleNames.Officer, mike);
        var inEcho = await host.CreateUserAsync(RoleNames.Officer, elsewhere);
        using var client = await host.SignedInAsync(administrator);

        var ids = (await JsonAsync(await client.GetAsync("/api/v1/users?pageSize=200"))).GetProperty("items").EnumerateArray()
            .Select(u => u.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(inZulu.UserId, ids);
        Assert.Contains(inMike.UserId, ids);
        Assert.DoesNotContain(inEcho.UserId, ids);
        var grantable = (await JsonAsync(await client.GetAsync("/api/v1/users/options"))).GetProperty("agencies").EnumerateArray()
            .Where(a => a.GetProperty("canGrant").GetBoolean()).Select(a => a.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Equal(new HashSet<Guid> { zulu, mike }, grantable);
        // It is no user it manages itself: a jurisdiction administrator is managed by Super users only (D37).
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await client.GetAsync($"/api/v1/users/{administrator.UserId}"), HttpStatusCode.NotFound)));

        // One with no agency at all works in none and is not refused: it manages no one, and can grant no agency.
        using var none = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        Assert.Equal(JsonValueKind.Null, (await MeAsync(none)).GetProperty("agencyId").ValueKind);
        Assert.Equal(0, (await JsonAsync(await none.GetAsync("/api/v1/users"))).GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain((await JsonAsync(await none.GetAsync("/api/v1/users/options"))).GetProperty("agencies").EnumerateArray(),
            a => a.GetProperty("canGrant").GetBoolean());
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await none.PostAsync("/api/v1/users", new
        {
            firstName = "No", lastName = "Agency", email = $"none-{Guid.NewGuid():N}@api-tests.example", primaryAgencyId = zulu,
            roles = new[] { RoleNames.Officer },
        }), HttpStatusCode.Forbidden)));
    }
}

/// <summary>A host whose audit writer can be made to refuse the switch's rows (classic B0, D8).</summary>
public sealed class FailingSwitchAuditHost : ApiTestHost
{
    public bool FailSwitchRows { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            var inner = services.Last(d => d.ServiceType == typeof(IAuditWriter));
            services.Remove(inner);
            services.AddScoped<IAuditWriter>(sp => new Writer(
                (IAuditWriter)(inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!)),
                this));
        });
    }

    private sealed class Writer(IAuditWriter inner, FailingSwitchAuditHost host) : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            host.FailSwitchRows && entry.ActionType == AuthenticationActions.ActiveAgencyChanged
                ? throw new InvalidOperationException("The audit database is unavailable.")
                : inner.WriteAsync(entry, cancellationToken);
    }
}

public sealed class ActiveAgencyAuditFailureTests(FailingSwitchAuditHost host) : IClassFixture<FailingSwitchAuditHost>
{
    [Fact]
    public async Task A_switch_that_cannot_be_recorded_does_not_happen()
    {
        var home = Guid.NewGuid();
        var other = Guid.NewGuid();
        await host.EnsureAgencyAsync(home, name: "Harbor Police", code: "HAR");
        await host.EnsureAgencyAsync(other, name: "Orchard Police", code: "ORC");
        var account = await host.CreateUserAsync(RoleNames.Officer, home);
        await host.AddMembershipAsync(account.UserId, other);
        using var client = await host.SignedInAsync(account);

        host.FailSwitchRows = true;
        try
        {
            var response = await client.PutAsync("/api/v1/auth/active-agency", new { agencyId = other });
            Assert.Equal("audit-unavailable", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.ServiceUnavailable)));
        }
        finally
        {
            host.FailSwitchRows = false;
        }

        Assert.Null(Assert.Single(await host.SessionsOfAsync(account.UserId)).ActiveAgencyId);
        var me = await JsonAsync(await client.GetAsync("/api/v1/auth/me"));
        Assert.Equal(home, me.GetProperty("agencyId").GetGuid());
    }
}
