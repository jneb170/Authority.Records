using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Pages.Account;
using Modules.Records.UI.Tests.Account;
using Modules.Records.UI.Tests.Api;
using global::Shared.Infrastructure.Identity;
using global::Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// A visitor's choice of role in the public demo, on the way in and later, through the real pages and the API: each role holds what the
/// product gives it and no more, nothing a request says reaches a role or an account the demo does not offer, and a visitor's own
/// accounts are the only ones a change of role opens.
/// </summary>
public sealed class DemoRoleTests(DemoLandingTests.DemoHost host) : IClassFixture<DemoLandingTests.DemoHost>
{
    private const string RolePath = "/api/v1/auth/demo-role";

    // ----- On the way in --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_page_and_the_api_offer_the_same_three_roles_with_supervisor_chosen()
    {
        using var client = host.NewClient();

        var html = WebUtility.HtmlDecode(await client.Http.GetStringAsync("/account/login"));
        var options = await client.Http.GetFromJsonAsync<JsonElement>("/api/v1/auth/options", ApiClient.Json);

        Assert.Equal(["supervisor", "patrol", "records"], options.GetProperty("demoRoles").EnumerateArray().Select(r => r.GetProperty("key").GetString()));
        var radios = Regex.Matches(html, "<input type=\"radio\" name=\"DemoRole\"[^>]*>").Select(m => m.Value).ToArray();
        Assert.Equal(3, radios.Length);
        Assert.Contains("value=\"supervisor\"", Assert.Single(radios, r => r.Contains("checked", StringComparison.Ordinal)));
        foreach (var role in options.GetProperty("demoRoles").EnumerateArray())
        {
            Assert.Contains($"value=\"{role.GetProperty("key").GetString()}\"", html);
            Assert.Contains(role.GetProperty("description").GetString()!, html);
        }
        // Scripts press the first thing on the page that says it.
        Assert.True(html.IndexOf("name=\"DemoRole\"", StringComparison.Ordinal) < html.IndexOf("Explore the live demo", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("patrol", RoleNames.Officer, "Demo Officer")]
    [InlineData("records", RoleNames.Records, "Demo Clerk")]
    public async Task A_visitor_enters_as_the_role_chosen_and_holds_what_it_has_in_the_product(string key, string role, string name)
    {
        using var client = host.NewClient();

        Assert.Equal("/app/start", (await EnterAsync(client, key)).Headers.Location?.OriginalString);

        var me = await MeAsync(client);
        Assert.Equal([role], Strings(me, "roles"));
        Assert.Equal(key, me.GetProperty("demoRole").GetString());
        Assert.True(me.GetProperty("isDemoUser").GetBoolean());
        Assert.StartsWith(name + " ", me.GetProperty("displayName").GetString());
        var held = Strings(me, "permissions");
        Assert.Contains(Permissions.IncidentWrite, held);
        Assert.Empty(held.Except(RolePermissions.For(role)));
        Assert.Empty(held.Where(IsAdministration));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("supervisor")]
    public async Task A_form_that_names_no_role_enters_as_the_supervisor_it_always_did(string? key)
    {
        using var client = host.NewClient();

        await EnterAsync(client, key);

        var me = await MeAsync(client);
        Assert.Equal([RoleNames.InvestigationsSupervisor, RoleNames.Supervisor], Strings(me, "roles").Order(StringComparer.Ordinal));
        Assert.Equal("supervisor", me.GetProperty("demoRole").GetString());
        Assert.StartsWith("Demo Visitor ", me.GetProperty("displayName").GetString());
        Assert.Empty(Strings(me, "permissions").Where(IsAdministration));
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("admin")]
    [InlineData("Super")]
    [InlineData("Officer")] // a role of the product, not of the demo's list
    [InlineData("Records")]
    [InlineData("Command")]
    [InlineData("PATROL")]
    [InlineData("patrol ")]
    [InlineData("patrol,Admin")]
    [InlineData("supervisor;Admin")]
    public async Task A_role_the_demo_does_not_offer_is_refused_recorded_and_makes_no_account(string key)
    {
        using var client = host.NewClient();
        var (rows, visitors) = ((await host.AuthenticationRowsAsync()).Count, await VisitorCountAsync());

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo", ("DemoRole", key));

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains(LoginModel.DemoRoleNotOfferedMessage, await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(visitors, await VisitorCountAsync());
        var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(rows));
        Assert.Equal((AuthenticationActions.SignInFailed, "DemoSignIn"), (row.ActionType, row.EventType));
        Assert.Equal("Sign-in refused: the demo does not offer the role asked for.", row.Message);
        Assert.DoesNotContain(key.Trim() + "\"", row.Payload);
    }

    /// <summary>A form with the field twice, and a link that carries the choice: neither chooses anything the list does not hold.</summary>
    [Fact]
    public async Task A_link_cannot_choose_the_role()
    {
        using var client = host.NewClient();

        await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo&DemoRole=patrol");

        Assert.Equal("supervisor", (await MeAsync(client)).GetProperty("demoRole").GetString());
    }

    [Fact]
    public async Task The_notice_is_still_needed_whatever_the_role_and_the_choice_made_is_kept()
    {
        using var client = host.NewClient();

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo", ("DemoRole", "records"), ("NoticeVersion", "0123456789abcdef"));

        var html = await refused.Content.ReadAsStringAsync();
        Assert.Contains(LoginModel.NoticeNotShownMessage, html);
        Assert.Matches("<input type=\"radio\" name=\"DemoRole\" value=\"records\"[^>]*checked", html);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    // ----- Changing role later --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_visitor_changes_role_and_back_and_finds_the_account_they_left()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        var officer = await MeAsync(client);

        var clerk = await ChangeAsync(client, "records");
        Assert.Equal([RoleNames.Records], Strings(clerk, "roles"));
        Assert.Empty(Strings(clerk, "permissions").Except(RolePermissions.For(RoleNames.Records)));
        Assert.Equal(clerk.GetProperty("userId").GetGuid(), (await MeAsync(client)).GetProperty("userId").GetGuid());
        Assert.NotEqual(officer.GetProperty("userId").GetGuid(), clerk.GetProperty("userId").GetGuid());

        var supervisor = await ChangeAsync(client, "supervisor");
        Assert.Equal([RoleNames.InvestigationsSupervisor, RoleNames.Supervisor], Strings(supervisor, "roles").Order(StringComparer.Ordinal));

        var again = await ChangeAsync(client, "patrol");
        Assert.Equal(officer.GetProperty("userId").GetGuid(), again.GetProperty("userId").GetGuid());
        Assert.Equal([RoleNames.Officer], Strings(again, "roles"));

        // One stay: the same number on each of its accounts, so a reader of the records can tell they are one visitor's.
        Assert.Single(new[] { officer, clerk, supervisor }.Select(NumberOf).Distinct());
    }

    [Fact]
    public async Task The_session_left_behind_ends_and_the_rows_say_the_visitor_changed_role()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        var officer = (await MeAsync(client)).GetProperty("userId").GetGuid();
        using var copy = host.NewClient();
        copy.Http.DefaultRequestHeaders.Add("Cookie", await SessionCookieAsync(client));
        Assert.Equal(HttpStatusCode.OK, (await copy.GetAsync("/api/v1/auth/me")).StatusCode);
        var before = (await host.AuthenticationRowsAsync()).Count;

        var clerk = (await ChangeAsync(client, "records")).GetProperty("userId").GetGuid();

        // No copy of the officer's cookie works any more. The refusal deletes no cookie: one that was on its way during the change is
        // answered after it, and would delete the clerk's, which has the same name.
        var late = await copy.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, late.StatusCode);
        Assert.Empty(SessionCookiesSet(late));
        Assert.Equal(SessionEndReasons.DemoRoleChanged,
            await InAuthAsync(db => db.UserSessions.Where(s => s.UserId == officer.ToString()).OrderByDescending(s => s.SignedInUtc).Select(s => s.EndReason).FirstAsync()));
        var rows = (await host.AuthenticationRowsAsync()).Skip(before).ToList();
        Assert.Equal([(AuthenticationActions.SignIn, clerk), (AuthenticationActions.SessionReplaced, officer)],
            rows.Take(2).Select(r => (r.ActionType, r.UserId!.Value)));
        Assert.Equal("Signed in to the demo without a password: the visitor changed role.", rows[0].Message);
        Assert.Contains("changed role", rows[1].Message);
    }

    /// <summary>A visit lasts 12 hours however often the visitor changes role: the new session ends when the first would have.</summary>
    [Fact]
    public async Task Changing_role_does_not_put_off_the_end_of_the_visit()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        var officer = (await MeAsync(client)).GetProperty("userId").GetString();
        var arrived = DateTime.UtcNow.AddHours(-3);
        await InAuthAsync(db => db.UserSessions.Where(s => s.UserId == officer).ExecuteUpdateAsync(s => s.SetProperty(x => x.SignedInUtc, arrived)));

        await client.RefreshAntiforgeryTokenAsync();
        var answer = await client.PutAsync(RolePath, new { role = "records" });

        var clerk = (await ApiRecords.JsonAsync(answer)).GetProperty("userId").GetString();
        var expires = Regex.Match(Assert.Single(SessionCookiesSet(answer)), "expires=([^;]+)", RegexOptions.IgnoreCase).Groups[1].Value;
        Assert.Equal(arrived.Add(DemoUserDefaults.SessionLifetime), DateTimeOffset.Parse(expires, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime, TimeSpan.FromSeconds(2));
        var session = await InAuthAsync(db => db.UserSessions.AsNoTracking().SingleAsync(s => s.UserId == clerk));
        Assert.Equal(arrived, session.SignedInUtc, TimeSpan.FromSeconds(1));
        Assert.True(session.LastAuthenticatedUtc > arrived.AddHours(2));
    }

    [Fact]
    public async Task Changing_to_the_role_already_held_does_nothing()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "records");
        var before = (await MeAsync(client), Rows: (await host.AuthenticationRowsAsync()).Count, Visitors: await VisitorCountAsync());

        var same = await ChangeAsync(client, "records");

        Assert.Equal(before.Item1.GetProperty("userId").GetGuid(), same.GetProperty("userId").GetGuid());
        Assert.Equal((before.Rows, before.Visitors), ((await host.AuthenticationRowsAsync()).Count, await VisitorCountAsync()));
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("Officer")]
    [InlineData("PATROL")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_role_the_demo_does_not_offer_is_refused_and_the_visitor_keeps_theirs(string? key)
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        await client.RefreshAntiforgeryTokenAsync();
        var (me, visitors) = (await MeAsync(client), await VisitorCountAsync());

        var problem = await Problem.ReadAsync(await client.PutAsync(RolePath, new { role = key }), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        Assert.Equal(me.GetProperty("userId").GetGuid(), (await MeAsync(client)).GetProperty("userId").GetGuid());
        Assert.Equal(visitors, await VisitorCountAsync());
    }

    /// <summary>Nothing in the request names an account: what a crafted body adds is not read.</summary>
    [Fact]
    public async Task A_change_of_role_reaches_only_the_visitor_s_own_accounts()
    {
        using var first = host.NewClient();
        await EnterAsync(first, "patrol");
        var firstClerk = await ChangeAsync(first, "records");
        using var second = host.NewClient();
        await EnterAsync(second, "patrol");
        await second.RefreshAntiforgeryTokenAsync();

        var response = await second.PutAsync(RolePath, new
        {
            role = "records",
            userId = firstClerk.GetProperty("userId").GetGuid(),
            email = firstClerk.GetProperty("email").GetString(),
            number = NumberOf(firstClerk),
        });

        var secondClerk = await ApiRecords.JsonAsync(response);
        Assert.NotEqual(firstClerk.GetProperty("userId").GetGuid(), secondClerk.GetProperty("userId").GetGuid());
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Admin)]
    public async Task A_real_account_cannot_become_a_demo_role(string role)
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role));
        var me = await MeAsync(client);
        Assert.Equal(JsonValueKind.Null, me.GetProperty("demoRole").ValueKind);
        var rows = (await host.AuthenticationRowsAsync()).Count;

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await client.PutAsync(RolePath, new { role = "records" }), HttpStatusCode.NotFound)));

        Assert.Equal(me.GetProperty("userId").GetGuid(), (await MeAsync(client)).GetProperty("userId").GetGuid());
        // The row names who tried.
        var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(rows));
        Assert.Equal(("DemoRoleChange", me.GetProperty("userId").GetGuid()), (row.EventType, row.UserId!.Value));
    }

    /// <summary>
    /// A real account somebody made at the address a visitor's next account would have is not the visitor's: it lacks the mark only the
    /// demo gives, so it is never signed in to.
    /// </summary>
    [Fact]
    public async Task A_real_account_at_a_visitor_s_address_is_never_signed_in_to()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        var me = await MeAsync(client);
        var stay = DemoVisit.Parse(me.GetProperty("email").GetString())!.Value.Visit;
        var real = await host.CreateUserAsync(RoleNames.Admin, email: stay.EmailFor(DemoVisitorRoles.Records));
        await client.RefreshAntiforgeryTokenAsync();

        var problem = await Problem.ReadAsync(await client.PutAsync(RolePath, new { role = "records" }), HttpStatusCode.Conflict);

        Assert.Equal("demo-role-unavailable", Problem.Code(problem));
        Assert.NotEqual(real.UserId, (await MeAsync(client)).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_role_account_an_administrator_deactivated_is_not_signed_in_to()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        var clerk = await ChangeAsync(client, "records");
        await ChangeAsync(client, "patrol");
        await InAuthAsync(db => db.Users.Where(u => u.Id == clerk.GetProperty("userId").GetString())
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        await client.RefreshAntiforgeryTokenAsync();
        await Problem.ReadAsync(await client.PutAsync(RolePath, new { role = "records" }), HttpStatusCode.Conflict);

        Assert.Equal("patrol", (await MeAsync(client)).GetProperty("demoRole").GetString());
    }

    /// <summary>Two requests of one stay for a role it has not had yet: one account is made, and neither ends as an error of the server.</summary>
    [Fact]
    public async Task Two_changes_to_a_new_role_at_once_make_one_account()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        await client.RefreshAntiforgeryTokenAsync();
        var stay = DemoVisit.Parse((await MeAsync(client)).GetProperty("email").GetString())!.Value.Visit;

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => client.PutAsync(RolePath, new { role = "records" }))));

        // One changes role; another finds the account being made (409), the account made (200), or the session already left (401, 404).
        // Whichever answer comes last, the visitor is still signed in.
        Assert.Contains(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.All(answers, a => Assert.True((int)a.StatusCode < 500, $"{(int)a.StatusCode}"));
        var name = stay.EmailFor(DemoVisitorRoles.Records).ToUpperInvariant();
        Assert.Equal(1, await InAuthAsync(db => db.Users.CountAsync(u => u.NormalizedUserName == name)));
        Assert.Equal("records", (await MeAsync(client)).GetProperty("demoRole").GetString());
    }

    /// <summary>
    /// The demo account keeps a password an administrator can use. Who signs in with it is the shared supervisor: a change of role
    /// starts a stay of their own, and the shared account gets no other role.
    /// </summary>
    [Fact]
    public async Task The_shared_demo_account_signed_in_with_its_password_changes_role_to_an_account_of_the_visitor_s_own()
    {
        var shared = await InAuthAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == DemoUserDefaults.Email));
        using var client = host.NewClient();
        var signedIn = await client.SignInAsync(new TestAccount(Guid.Parse(shared.Id), DemoUserDefaults.Email, shared.FullName, null), DemoUserDefaults.Password);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        var me = await MeAsync(client);
        Assert.Equal((shared.Id, "supervisor"), (me.GetProperty("userId").GetString(), me.GetProperty("demoRole").GetString()));

        var clerk = await ChangeAsync(client, "records");

        Assert.NotEqual(shared.Id, clerk.GetProperty("userId").GetString());
        Assert.NotNull(DemoVisit.Parse(clerk.GetProperty("email").GetString()));
        var supervisor = await ChangeAsync(client, "supervisor");
        Assert.Equal(NumberOf(clerk), NumberOf(supervisor));
        Assert.NotEqual(shared.Id, supervisor.GetProperty("userId").GetString());
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.DoesNotContain(RoleNames.Records, await users.GetRolesAsync(shared));
    }

    /// <summary>An administrator who gave the demo account less than a supervisor's role meant visitors to have less, so no other role is opened.</summary>
    [Fact]
    public async Task No_other_role_is_given_while_the_demo_account_is_no_supervisor()
    {
        using var visitor = host.NewClient();
        await EnterAsync(visitor, "patrol");
        var shared = await InAuthAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == DemoUserDefaults.Email));
        await InRolesAsync(shared.Id, (users, user) => users.RemoveFromRoleAsync(user, DemoUserDefaults.Role));
        try
        {
            var visitors = await VisitorCountAsync();
            using var client = host.NewClient();
            var refused = await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo", ("DemoRole", "records"));
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

            await visitor.RefreshAntiforgeryTokenAsync();
            var rows = (await host.AuthenticationRowsAsync()).Count;
            await Problem.ReadAsync(await visitor.PutAsync(RolePath, new { role = "records" }), HttpStatusCode.Conflict);
            var me = await MeAsync(visitor);
            Assert.Equal("patrol", me.GetProperty("demoRole").GetString());
            // About the visitor who asked, not the demo account.
            var row = Assert.Single((await host.AuthenticationRowsAsync()).Skip(rows));
            Assert.Equal(("DemoRoleChange", me.GetProperty("userId").GetGuid()), (row.EventType, row.UserId!.Value));
            Assert.StartsWith("Change of role refused: ", row.Message);
            Assert.Equal(visitors, await VisitorCountAsync());
        }
        finally
        {
            await InRolesAsync(shared.Id, (users, user) => users.AddToRoleAsync(user, DemoUserDefaults.Role));
        }
    }

    [Fact]
    public async Task It_needs_a_session_and_the_antiforgery_token()
    {
        using var client = host.NewClient();
        await client.RefreshAntiforgeryTokenAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsync(RolePath, new { role = "records" })).StatusCode);

        await EnterAsync(client, "patrol");
        var noToken = await client.SendAsync(HttpMethod.Put, RolePath, new { role = "records" }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(noToken, HttpStatusCode.BadRequest)));
        Assert.Equal("patrol", (await MeAsync(client)).GetProperty("demoRole").GetString());
    }

    // ----- What a role may do -----------------------------------------------------------------------------------------------

    /// <summary>The clerk's role works court orders, but an order can close or remove what every visitor shares.</summary>
    [Fact]
    public async Task No_visitor_changes_a_court_order_though_a_clerk_s_role_may()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "records");
        await client.RefreshAntiforgeryTokenAsync();
        Assert.Contains(Permissions.CourtOrderWrite, Strings(await MeAsync(client), "permissions"));

        var response = await client.PostAsync("/api/v1/court-orders",
            new { kindCode = Modules.Records.Domain.Common.CourtOrderKinds.TexasExpunction, subjectName = "Pat Example", court = "County Court" });

        Assert.Equal("court-order.demo", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/court-orders")).StatusCode);
    }

    [Fact]
    public async Task Each_role_is_refused_what_only_another_has()
    {
        using var client = host.NewClient();
        await EnterAsync(client, "patrol");
        // The records queue, and administration, which none of the three has.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/court-orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/users")).StatusCode);
        foreach (var (role, orders) in new[] { ("records", HttpStatusCode.OK), ("supervisor", HttpStatusCode.Forbidden) })
        {
            await ChangeAsync(client, role);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/users")).StatusCode);
            Assert.Equal(orders, (await client.GetAsync("/api/v1/court-orders")).StatusCode);
        }
    }

    // ----- Helpers -----------------------------------------------------------------------------------------------------------

    internal static async Task<HttpResponseMessage> EnterAsync(ApiClient client, string? role)
    {
        var response = await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo", role is null ? [] : [("DemoRole", role)]);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response;
    }

    internal static async Task<JsonElement> ChangeAsync(ApiClient client, string role)
    {
        await client.RefreshAntiforgeryTokenAsync();
        var answer = await ApiRecords.JsonAsync(await client.PutAsync(RolePath, new { role }));
        Assert.Equal(role, answer.GetProperty("demoRole").GetString());
        return answer;
    }

    internal static async Task<JsonElement> MeAsync(ApiClient client) => await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/auth/me"));

    private static string[] Strings(JsonElement me, string property) => [.. me.GetProperty(property).EnumerateArray().Select(v => v.GetString()!)];

    private static string NumberOf(JsonElement me) => me.GetProperty("displayName").GetString()!.Split(' ')[^1];

    /// <summary>What an administrator's screens need. Not the lists a report chooses from, which a supervisor keeps in the product too.</summary>
    private static bool IsAdministration(string permission) =>
        (permission.StartsWith("admin.", StringComparison.Ordinal) && permission != Permissions.AdminPicklists) || permission.StartsWith("super.", StringComparison.Ordinal)
        || permission is Permissions.AuditRead or Permissions.AuditManage or Permissions.RestrictedSealed;

    private async Task<T> InAuthAsync<T>(Func<AuthDbContext, Task<T>> read)
    {
        using var scope = host.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AuthDbContext>());
    }

    private async Task InRolesAsync(string userId, Func<UserManager<ApplicationUser>, ApplicationUser, Task<IdentityResult>> change)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await change(users, (await users.FindByIdAsync(userId))!)).Succeeded);
    }

    private Task<int> VisitorCountAsync() =>
        InAuthAsync(db => db.UserClaims.CountAsync(c => c.ClaimType == Modules.Records.Application.Common.DemoUserMatching.DemoVisitorClaimType));

    /// <summary>What <paramref name="response"/> does to the browser's session cookie: nothing, a new one, or its deletion.</summary>
    internal static IEnumerable<string> SessionCookiesSet(HttpResponseMessage response) =>
        (response.Headers.TryGetValues("Set-Cookie", out var all) ? all : []).Where(c => c.StartsWith(SessionCookies.Application + "=", StringComparison.Ordinal));

    /// <summary>The session cookie <paramref name="client"/> holds, as a thief would copy it.</summary>
    private async Task<string> SessionCookieAsync(ApiClient client)
    {
        // The jar is the handler's, so the cookie is read from a sign-in's own answer: the same stay's supervisor and back.
        await client.RefreshAntiforgeryTokenAsync();
        await client.PutAsync(RolePath, new { role = "supervisor" });
        await client.RefreshAntiforgeryTokenAsync();
        var back = await client.PutAsync(RolePath, new { role = "patrol" });
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        return back.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).Single(c => c.Contains("Identity", StringComparison.OrdinalIgnoreCase) || c.StartsWith("__Host-", StringComparison.Ordinal));
    }
}

/// <summary>
/// An answer to the session a visitor left, arriving after the change of role, must not touch the browser's cookie, the new session's
/// by then: not delete it, and not put the old one back, as the check of the account every minute does for any other user. This host
/// makes that check on every request.
/// </summary>
public sealed class DemoRoleLateAnswerTests(DemoRoleLateAnswerTests.CheckingHost host) : IClassFixture<DemoRoleLateAnswerTests.CheckingHost>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_answer_sets_the_cookie_of_the_session_left(bool sharedAccount)
    {
        using var client = host.NewClient();
        var entered = sharedAccount ? await SignInToTheSharedAccountAsync(client) : await DemoRoleTests.EnterAsync(client, "supervisor");
        using var late = host.NewClient();
        late.Http.DefaultRequestHeaders.Add("Cookie", Assert.Single(DemoRoleTests.SessionCookiesSet(entered)).Split(';')[0]);

        // One the server had already let in when the role changed.
        var during = await late.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, during.StatusCode);
        Assert.Empty(DemoRoleTests.SessionCookiesSet(during));

        await DemoRoleTests.ChangeAsync(client, "records");

        // And one it refuses, because the session has ended.
        var after = await late.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Empty(DemoRoleTests.SessionCookiesSet(after));
        Assert.Equal("records", (await DemoRoleTests.MeAsync(client)).GetProperty("demoRole").GetString());
    }

    [Fact]
    public async Task An_account_of_an_agency_s_own_still_has_its_cookie_issued_again()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var answer = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.NotEmpty(Assert.Single(DemoRoleTests.SessionCookiesSet(answer)).Split(';')[0].Split('=', 2)[1]);
    }

    private async Task<HttpResponseMessage> SignInToTheSharedAccountAsync(ApiClient client)
    {
        using var scope = host.Services.CreateScope();
        var shared = await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == DemoUserDefaults.Email);
        var response = await client.SignInAsync(new TestAccount(Guid.Parse(shared.Id), DemoUserDefaults.Email, shared.FullName, null), DemoUserDefaults.Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    public sealed class CheckingHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.ConfigureServices(services => services.PostConfigure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero));
        }
    }
}

/// <summary>Past the hourly limit of visitor accounts: the supervisor's button still opens the shared account, and no other role is swapped for it.</summary>
public sealed class DemoRoleLimitTests(DemoRoleLimitTests.OneAccountHost host) : IClassFixture<DemoRoleLimitTests.OneAccountHost>
{
    [Fact]
    public async Task A_role_with_no_account_left_is_refused_and_never_becomes_another()
    {
        using var first = host.NewClient();
        await DemoRoleTests.EnterAsync(first, "patrol"); // the hour's one account

        using var second = host.NewClient();
        var refused = await SignInPageAuditTests.PostFormAsync(second, "/Account/Login?handler=Demo", ("DemoRole", "records"));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains(LoginModel.DemoRoleFullMessage(DemoVisitorRoles.Records), WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/v1/auth/me")).StatusCode);

        // The supervisor shares the demo account, as every visitor past the limit did before there was a choice.
        await DemoRoleTests.EnterAsync(second, "supervisor");
        var shared = await DemoRoleTests.MeAsync(second);
        Assert.Equal((DemoUserDefaults.Email, "supervisor"), (shared.GetProperty("email").GetString(), shared.GetProperty("demoRole").GetString()));

        // And keeps it when the role asked for next has no account to give; so does the visitor who has one of their own.
        foreach (var (client, was) in new[] { (second, "supervisor"), (first, "patrol") })
        {
            await client.RefreshAntiforgeryTokenAsync();
            var full = await Problem.ReadAsync(await client.PutAsync("/api/v1/auth/demo-role", new { role = "records" }), HttpStatusCode.TooManyRequests);
            Assert.Equal("demo-limit", Problem.Code(full));
            Assert.Equal(was, (await DemoRoleTests.MeAsync(client)).GetProperty("demoRole").GetString());
        }
    }

    public sealed class OneAccountHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("Demo:Visitors:MaxNewAccountsPerHour", "1");
        }
    }
}

/// <summary>Where the server offers no choice: visitors sharing one account.</summary>
public sealed class DemoWithoutRolesTests(DemoSignInPageAuditTests.SharedDemoHost host) : IClassFixture<DemoSignInPageAuditTests.SharedDemoHost>
{
    [Fact]
    public async Task There_is_the_button_alone_and_no_other_role_whatever_is_posted()
    {
        using var client = host.NewClient();
        Assert.DoesNotContain("name=\"DemoRole\"", await client.Http.GetStringAsync("/account/login"));
        var options = await client.Http.GetFromJsonAsync<JsonElement>("/api/v1/auth/options", ApiClient.Json);
        Assert.True(options.GetProperty("demoSignIn").GetBoolean());
        Assert.Empty(options.GetProperty("demoRoles").EnumerateArray());

        var refused = await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo", ("DemoRole", "records"));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        await DemoRoleTests.EnterAsync(client, null);
        var me = await DemoRoleTests.MeAsync(client);
        Assert.Equal(JsonValueKind.Null, me.GetProperty("demoRole").ValueKind);
        await client.RefreshAntiforgeryTokenAsync();
        await Problem.ReadAsync(await client.PutAsync("/api/v1/auth/demo-role", new { role = "records" }), HttpStatusCode.NotFound);
    }
}

/// <summary>Where the demo is off, there is no way in and no change of role, and nothing says there might be.</summary>
public sealed class DemoRoleWithTheDemoOffTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Nothing_is_offered_and_nobody_gets_in()
    {
        using var anonymous = host.NewClient();
        Assert.DoesNotContain("name=\"DemoRole\"", await anonymous.Http.GetStringAsync("/account/login"));
        var options = await anonymous.Http.GetFromJsonAsync<JsonElement>("/api/v1/auth/options", ApiClient.Json);
        Assert.Empty(options.GetProperty("demoRoles").EnumerateArray());
        foreach (var role in new[] { "patrol", "records", "supervisor" })
            await SignInPageAuditTests.PostFormAsync(anonymous, "/Account/Login?handler=Demo", ("DemoRole", role));
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/auth/me")).StatusCode);

        // An account left from when the demo was on is an ordinary one now.
        using var visitor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, demoVisitor: true, email: "visitor-1234-0123456789ab-patrol@" + DemoUserDefaults.VisitorEmailDomain));
        Assert.Equal(JsonValueKind.Null, (await DemoRoleTests.MeAsync(visitor)).GetProperty("demoRole").ValueKind);
        await Problem.ReadAsync(await visitor.PutAsync("/api/v1/auth/demo-role", new { role = "supervisor" }), HttpStatusCode.NotFound);
    }
}

/// <summary>An account somebody chose for the demo button is what visitors get: no other role beside it.</summary>
public sealed class DemoRoleWithAChosenAccountTests(DemoRoleWithAChosenAccountTests.ChosenAccountHost host)
    : IClassFixture<DemoRoleWithAChosenAccountTests.ChosenAccountHost>
{
    [Fact]
    public async Task The_visitor_copies_that_account_and_is_offered_no_other_role()
    {
        await host.CreateUserAsync(RoleNames.Analyst, email: ChosenAccountHost.Email);
        using var client = host.NewClient();
        Assert.DoesNotContain("name=\"DemoRole\"", await client.Http.GetStringAsync("/account/login"));
        await SignInPageAuditTests.PostFormAsync(client, "/Account/Login?handler=Demo", ("DemoRole", "records"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        await DemoRoleTests.EnterAsync(client, null);

        var me = await DemoRoleTests.MeAsync(client);
        Assert.Equal([RoleNames.Analyst], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(JsonValueKind.Null, me.GetProperty("demoRole").ValueKind);
    }

    public sealed class ChosenAccountHost : ApiTestHost
    {
        public const string Email = "curated@api-tests.example";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("Demo:LoginEmail", Email);
        }
    }
}

/// <summary>The address that ties a visitor's accounts together.</summary>
public sealed class DemoVisitTests
{
    [Fact]
    public void Each_role_has_its_own_address_that_reads_back_and_the_supervisor_s_is_the_one_visitors_always_had()
    {
        var visit = DemoVisitorAccounts.NewVisit();

        foreach (var role in DemoVisitorRoles.All)
            Assert.Equal((visit, role), DemoVisit.Parse(visit.EmailFor(role)));
        Assert.Matches(@"^visitor-\d{4}-[0-9a-f]{12}@", visit.EmailFor(DemoVisitorRoles.Supervisor));
        Assert.Equal(DemoVisitorRoles.All.Count, DemoVisitorRoles.All.Select(visit.EmailFor).Distinct().Count());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("demo@authorityrecords.dev")]
    [InlineData("visitor-1234-0123456789ab@example.test")]
    [InlineData("visitor-1234-0123456789ab-admin@visitors.demo.authorityrecords.dev")]
    [InlineData("visitor-1234-0123456789ab-@visitors.demo.authorityrecords.dev")]
    [InlineData("visitor-123-0123456789ab@visitors.demo.authorityrecords.dev")]
    [InlineData("xvisitor-1234-0123456789ab@visitors.demo.authorityrecords.dev")]
    [InlineData("visitor-1234-0123456789ab@visitors.demo.authorityrecords.dev\n")]
    public void Any_other_address_is_no_visit(string? email) => Assert.Null(DemoVisit.Parse(email));

    /// <summary>What the list may hold: no role that administers, and no role whose permissions reach administration.</summary>
    [Fact]
    public void No_choice_is_an_administrator_s_role()
    {
        foreach (var role in DemoVisitorRoles.All.Select(r => r.ProductRole).OfType<string>())
        {
            Assert.DoesNotContain(role, new[] { RoleNames.Admin, RoleNames.Super, RoleNames.CustodianOfRecords, RoleNames.Auditor });
            Assert.Empty(RolePermissions.For(role).Intersect([Permissions.AdminUsers, Permissions.AdminRoles, Permissions.AdminConfig,
                Permissions.AdminAgencies, Permissions.AdminMaintenance, Permissions.AuditRead, Permissions.AuditManage]));
        }
    }
}
