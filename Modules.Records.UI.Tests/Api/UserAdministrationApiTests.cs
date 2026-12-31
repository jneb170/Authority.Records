using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.Roles;
using Shared.Infrastructure.Identity;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// User administration through the HTTP API (classic B1a): the requests under <c>Application/Users</c> reach the user service
/// the classic Users page calls, so every rule the page has holds over <c>/api/v1/users</c> too, with the caller read from
/// the request. Each case of <c>UserRoleAssignmentTests</c> and <c>UserSignInAdministrationTests</c> is run once here. Each
/// test makes agencies of its own, with every role it uses stored as the default list held agency-wide (as those tests'
/// role grants are), so a change to one never reaches another test.
/// </summary>
public sealed class UserAdministrationApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly string[] Roles =
        [RoleNames.Admin, RoleNames.Command, RoleNames.Officer, RoleNames.Supervisor, RoleNames.Records, RoleNames.Dispatcher];

    /// <summary>A new agency of the test jurisdiction whose roles hold their default permissions agency-wide.</summary>
    private async Task<Guid> AgencyAsync(string name)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: name, code: name[..3].ToUpperInvariant());
        foreach (var role in Roles)
            await GrantAsync(agency, role, RolePermissions.For(role));
        return agency;
    }

    private Task GrantAsync(Guid agency, string role, IEnumerable<string> permissions) =>
        host.SetAgencyRolePermissionsAsync(agency, role, permissions.Where(p => !Permissions.IsJurisdictionLevel(p)).ToArray());

    private async Task<TestAccount> UserAsync(string role, Guid agency, params Guid[] alsoIn)
    {
        var account = await host.CreateUserAsync(role, agency);
        foreach (var other in alsoIn)
            await host.AddMembershipAsync(account.UserId, other);
        return account;
    }

    private async Task<ApplicationUser> StoredAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId.ToString()))!;
    }

    private async Task<List<string>> RolesOfAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return [.. (await users.GetRolesAsync((await users.FindByIdAsync(userId.ToString()))!)).Order(StringComparer.Ordinal)];
    }

    private static object Save(TestAccount user, Guid primary, string[] roles, Guid[]? agencies = null, string? email = null,
        bool isActive = true, string firstName = "Saved") =>
        new { firstName, lastName = "Tester", email = email ?? user.Email, isActive, primaryAgencyId = primary, roles, agencyIds = agencies ?? [] };

    private static async Task<string> ForbiddenAsync(HttpResponseMessage response)
    {
        var problem = await Problem.ReadAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(problem));
        return problem.GetProperty("detail").GetString()!;
    }

    private static async Task NotFoundAsync(HttpResponseMessage response) =>
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));

    [Fact]
    public async Task Signed_out_is_401_and_a_role_without_admin_users_is_403_on_every_route()
    {
        var agency = await AgencyAsync("Gate Police");
        var target = await UserAsync(RoleNames.Officer, agency);
        var routes = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/users", null),
            (HttpMethod.Get, "/api/v1/users/options", null),
            (HttpMethod.Get, $"/api/v1/users/{target.UserId}", null),
            (HttpMethod.Post, "/api/v1/users", new { firstName = "A", lastName = "B", email = "a@b.example", primaryAgencyId = agency, roles = new[] { RoleNames.Officer } }),
            (HttpMethod.Put, $"/api/v1/users/{target.UserId}", Save(target, agency, [RoleNames.Officer])),
            (HttpMethod.Post, $"/api/v1/users/{target.UserId}/password-reset", null),
            (HttpMethod.Post, $"/api/v1/users/{target.UserId}/unlock", null),
            (HttpMethod.Get, $"/api/v1/users/{target.UserId}/narrative-templates", null),
            (HttpMethod.Delete, $"/api/v1/users/{target.UserId}/narrative-templates", null),
            (HttpMethod.Post, $"/api/v1/users/{target.UserId}/mfa-reset", null),
            (HttpMethod.Delete, $"/api/v1/users/{target.UserId}", null),
        };

        using var anonymous = host.NewClient();
        await anonymous.RefreshAntiforgeryTokenAsync();
        using var officer = await host.SignedInAsync(await UserAsync(RoleNames.Officer, agency));
        foreach (var (method, url, body) in routes)
        {
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(
                await anonymous.SendAsync(method, url, body), HttpStatusCode.Unauthorized)));
            await ForbiddenAsync(await officer.SendAsync(method, url, body));
        }

        Assert.Equal(RoleNames.Officer, Assert.Single(await RolesOfAsync(target.UserId)));
        Assert.Null((await StoredAsync(target.UserId)).PasswordChangeRequired);
    }

    [Fact]
    public async Task An_unsafe_route_needs_the_antiforgery_token()
    {
        var agency = await AgencyAsync("Token Police");
        var target = await UserAsync(RoleNames.Officer, agency);
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));

        foreach (var (method, url) in new[]
                 {
                     (HttpMethod.Post, "/api/v1/users"), (HttpMethod.Put, $"/api/v1/users/{target.UserId}"),
                     (HttpMethod.Post, $"/api/v1/users/{target.UserId}/password-reset"), (HttpMethod.Post, $"/api/v1/users/{target.UserId}/unlock"),
                     (HttpMethod.Post, $"/api/v1/users/{target.UserId}/mfa-reset"), (HttpMethod.Delete, $"/api/v1/users/{target.UserId}"),
                     (HttpMethod.Delete, $"/api/v1/users/{target.UserId}/narrative-templates"),
                 })
        {
            var body = method == HttpMethod.Delete ? null : Save(target, agency, [RoleNames.Officer]);
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
                await admin.SendAsync(method, url, body, withToken: false), HttpStatusCode.BadRequest)));
        }

        Assert.Null((await StoredAsync(target.UserId)).PasswordChangeRequired);
    }

    [Fact]
    public async Task The_options_offer_every_role_but_Super_and_mark_the_agencies_the_administrator_may_grant()
    {
        var mine = await AgencyAsync("Mine Police");
        var theirs = await AgencyAsync("Theirs Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine));

        // The literal route is not read as a user's id.
        var options = await JsonAsync(await admin.GetAsync("/api/v1/users/options"));

        var roles = options.GetProperty("roles").EnumerateArray().ToList();
        Assert.DoesNotContain(roles, r => r.GetProperty("name").GetString() == RoleNames.Super);
        Assert.Contains(roles, r => r.GetProperty("name").GetString() == RoleNames.Officer
                                    && r.GetProperty("displayName").GetString() == RoleNames.DisplayName(RoleNames.Officer));
        var agencies = options.GetProperty("agencies").EnumerateArray()
            .ToDictionary(a => a.GetProperty("id").GetGuid(), a => a.GetProperty("canGrant").GetBoolean());
        Assert.True(agencies[mine]);
        Assert.False(agencies[theirs]);

        // Anything after /users/ that is not an id is no route at all.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/v1/users/someone")).StatusCode);
    }

    [Fact]
    public async Task The_list_shows_the_users_who_share_an_agency_a_page_at_a_time_and_its_audit_row_names_them()
    {
        var mine = await AgencyAsync("List Police");
        var theirs = await AgencyAsync("Elsewhere Police");
        var admin = await UserAsync(RoleNames.Admin, mine);
        var member = await UserAsync(RoleNames.Officer, theirs, mine);
        var outsider = await UserAsync(RoleNames.Officer, theirs);
        using var client = await host.SignedInAsync(admin);

        var page = await JsonAsync(await client.GetAsync("/api/v1/users?pageSize=200"));
        var ids = page.GetProperty("items").EnumerateArray().Select(u => u.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(new[] { admin.UserId, member.UserId }.Order(), ids.Order());
        Assert.DoesNotContain(outsider.UserId, ids);
        var listed = page.GetProperty("items").EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == member.UserId);
        Assert.Equal(theirs, listed.GetProperty("primaryAgencyId").GetGuid());
        Assert.Equal([mine], listed.GetProperty("agencyIds").EnumerateArray().Select(a => a.GetGuid()));
        Assert.Equal([RoleNames.Officer], listed.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.True(listed.GetProperty("mfaEnabled").GetBoolean());
        Assert.False(listed.GetProperty("isLockedOut").GetBoolean());

        // A page at a time, in a fixed order; past the last page is the last page.
        var first = await JsonAsync(await client.GetAsync("/api/v1/users?page=1&pageSize=1"));
        var second = await JsonAsync(await client.GetAsync("/api/v1/users?page=9&pageSize=1"));
        Assert.Equal(2, second.GetProperty("pageNumber").GetInt32());
        Assert.Equal(ids.Order().ToHashSet(), new[] { first, second }
            .Select(p => Assert.Single(p.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid()).ToHashSet());
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await client.GetAsync("/api/v1/users?pageSize=500"), HttpStatusCode.BadRequest)));

        // The administrative read names every user it showed, as the administration proxy's row did for the page: the
        // first read showed both.
        var row = (await host.AuditRowsOfAsync(admin.UserId))
            .First(r => r.RequestName == "GetManageableUsersQuery" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal(AuditCategories.Of(AuditKind.Admin), row.Category);
        Assert.Equal(2, row.SubjectCount);
        var named = (await host.AuditSubjectsAsync(row.Id)).Select(s => (s.RecordType, s.RecordId!.Value)).ToList();
        Assert.Equal(ids.Select(id => (AuditSubjects.User, id)).OrderBy(n => n.id), named.OrderBy(n => n.Value));
    }

    [Fact]
    public async Task A_user_outside_the_administrators_agencies_a_Super_only_user_and_a_missing_one_are_one_404_on_every_route()
    {
        var mine = await AgencyAsync("Here Police");
        var theirs = await AgencyAsync("There Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine));
        var elsewhere = await UserAsync(RoleNames.Command, theirs);
        // A jurisdiction administrator (no home agency) is a member of the agencies they set up, mine included (D37).
        var jurisdictionAdmin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(jurisdictionAdmin.UserId, mine);
        var missing = Guid.NewGuid();

        string? first = null;
        foreach (var id in new[] { elsewhere.UserId, jurisdictionAdmin.UserId, missing })
        {
            foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
                     {
                         (HttpMethod.Get, $"/api/v1/users/{id}", null),
                         // An unknown role and a new e-mail address too, which would be refused for another reason first if
                         // the user's agencies were checked late.
                         (HttpMethod.Put, $"/api/v1/users/{id}", Save(elsewhere, mine, ["NotARole"], email: $"new-{Guid.NewGuid():N}@x.example")),
                         (HttpMethod.Post, $"/api/v1/users/{id}/password-reset", null),
                         (HttpMethod.Post, $"/api/v1/users/{id}/unlock", null),
                         (HttpMethod.Post, $"/api/v1/users/{id}/mfa-reset", null),
                         (HttpMethod.Get, $"/api/v1/users/{id}/narrative-templates", null),
                         (HttpMethod.Delete, $"/api/v1/users/{id}/narrative-templates", null),
                         (HttpMethod.Delete, $"/api/v1/users/{id}", null),
                     })
            {
                var response = await admin.SendAsync(method, url, body);
                var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
                Assert.Equal("not-found", Problem.Code(problem));
                // The same answer, word for word, whoever the id was.
                var text = Problem.WithoutTrace(problem.GetRawText());
                first ??= text;
                Assert.Equal(first, text);
            }
        }

        Assert.Equal(elsewhere.Email, (await StoredAsync(elsewhere.UserId)).Email);
        Assert.True((await StoredAsync(jurisdictionAdmin.UserId)).TwoFactorEnabled);

        // Nor does the list show a user every route answers 404 for.
        var listed = (await JsonAsync(await admin.GetAsync("/api/v1/users?pageSize=200"))).GetProperty("items").EnumerateArray()
            .Select(u => u.GetProperty("id").GetGuid()).ToList();
        Assert.DoesNotContain(jurisdictionAdmin.UserId, listed);
        Assert.DoesNotContain(elsewhere.UserId, listed);
    }

    [Fact]
    public async Task A_new_account_gets_a_temporary_password_shown_once_never_in_a_later_read_the_list_or_the_audit_trail()
    {
        var mine = await AgencyAsync("New Police");
        var second = await AgencyAsync("Second Police");
        var admin = await UserAsync(RoleNames.Admin, mine, second);
        using var client = await host.SignedInAsync(admin);
        client.StateAgency(mine);
        var email = $"new-{Guid.NewGuid():N}@api-tests.example";

        var response = await client.PostAsync("/api/v1/users", new
        {
            firstName = " Dana ", lastName = " Rivera ", email = $" {email} ", primaryAgencyId = mine,
            roles = new[] { RoleNames.Officer }, agencyIds = new[] { second },
            // Not a field: the jurisdiction is the administrator's.
            jurisdictionId = Guid.NewGuid(),
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var id = created.GetProperty("id").GetGuid();
        var password = created.GetProperty("temporaryPassword").GetString()!;
        Assert.Equal($"/api/v1/users/{id}", response.Headers.Location?.OriginalString);
        Assert.False(string.IsNullOrWhiteSpace(password));

        var stored = await StoredAsync(id);
        Assert.Equal((ApiTestHost.JurisdictionId, mine, email, "Dana", "Rivera", true),
            (stored.JurisdictionId, stored.AgencyId, stored.Email, stored.FirstName, stored.LastName, stored.IsActive));
        Assert.Equal(PasswordChangeReasons.Temporary, stored.PasswordChangeRequired);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(id));

        // The password is the account's, and only to set a new one with (roadmap 1.5, D14).
        using var newcomer = host.NewClient();
        Assert.Equal("password-change-required", Problem.Code(await Problem.ReadAsync(
            await newcomer.SignInAsync(new TestAccount(id, email, "Dana Rivera", null), password), HttpStatusCode.Forbidden)));

        // Never again: not in a read of the user, the list, or any audit row.
        var read = await client.GetAsync($"/api/v1/users/{id}");
        var user = await JsonAsync(read);
        Assert.Equal(email, user.GetProperty("email").GetString());
        Assert.Equal([second], user.GetProperty("agencyIds").EnumerateArray().Select(a => a.GetGuid()));
        Assert.DoesNotContain(password, user.GetRawText());
        Assert.DoesNotContain(password, (await JsonAsync(await client.GetAsync("/api/v1/users?pageSize=200"))).GetRawText());
        Assert.Equal(0, await host.AuditRowsContainingAsync(password));
        // The create's own row names the account it made, as the administration proxy's row did for the page.
        var createRow = Assert.Single(await host.AuditRowsOfAsync(admin.UserId), r => r.RequestName == "CreateUserAccountCommand");
        Assert.Equal((AuditOutcomes.Succeeded, AuditSubjects.User, id), (createRow.Outcome, createRow.RecordType, createRow.AggregateId));

        // The same for a reset's password, which signs the user out everywhere (a new stamp).
        var stampBefore = (await StoredAsync(id)).SecurityStamp;
        var reset = await client.PostAsync($"/api/v1/users/{id}/password-reset");
        Assert.NotEqual(stampBefore, (await StoredAsync(id)).SecurityStamp);
        Assert.True(reset.Headers.CacheControl?.NoStore);
        var resetPassword = (await JsonAsync(reset)).GetProperty("temporaryPassword").GetString()!;
        Assert.NotEqual(password, resetPassword);
        Assert.DoesNotContain(resetPassword, (await JsonAsync(await client.GetAsync($"/api/v1/users/{id}"))).GetRawText());
        Assert.Equal(0, await host.AuditRowsContainingAsync(resetPassword));
    }

    [Fact]
    public async Task A_create_is_validated_and_refused_for_an_agency_that_is_not_the_administrators()
    {
        var mine = await AgencyAsync("Valid Police");
        var theirs = await AgencyAsync("Other Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine));

        var invalid = await Problem.ReadAsync(await admin.PostAsync("/api/v1/users", new
        {
            firstName = " ", email = "not-an-address", roles = Array.Empty<string>(),
        }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        var errors = invalid.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "FirstName", "LastName", "Email", "PrimaryAgencyId", "Roles" }, errors);

        var email = $"outside-{Guid.NewGuid():N}@api-tests.example";
        var outside = await ForbiddenAsync(await admin.PostAsync("/api/v1/users", new
        {
            firstName = "Out", lastName = "Side", email, primaryAgencyId = mine, roles = new[] { RoleNames.Officer }, agencyIds = new[] { theirs },
        }));
        Assert.Equal(Modules.Records.UI.Services.UserManagementService.OutsideYourAgencies, outside);
        await ForbiddenAsync(await admin.PostAsync("/api/v1/users", new
        {
            firstName = "Out", lastName = "Side", email, primaryAgencyId = theirs, roles = new[] { RoleNames.Officer },
        }));

        // An address already in use is the e-mail field's error.
        var taken = await Problem.ReadAsync(await admin.PostAsync("/api/v1/users", new
        {
            firstName = "Taken", lastName = "Address", email = (await UserAsync(RoleNames.Officer, mine)).Email, primaryAgencyId = mine,
            roles = new[] { RoleNames.Officer },
        }), HttpStatusCode.BadRequest);
        Assert.Equal(["Email"], taken.GetProperty("errors").EnumerateObject().Select(e => e.Name));

        using var scope = host.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
    }

    [Fact]
    public async Task Nobody_changes_their_own_roles_but_may_edit_the_rest_of_their_account()
    {
        var agency = await AgencyAsync("Own Police");
        var admin = await UserAsync(RoleNames.Admin, agency);
        using var client = await host.SignedInAsync(admin);

        Assert.Equal(UserRoleAssignmentRule.OwnRoles, await ForbiddenAsync(
            await client.PutAsync($"/api/v1/users/{admin.UserId}", Save(admin, agency, [RoleNames.Admin, RoleNames.Supervisor]))));
        Assert.Equal(UserRoleAssignmentRule.OwnRoles, await ForbiddenAsync(
            await client.PutAsync($"/api/v1/users/{admin.UserId}", Save(admin, agency, [RoleNames.Officer]))));
        Assert.Equal([RoleNames.Admin], await RolesOfAsync(admin.UserId));

        // The same roles, with a new name, is not a change of roles.
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsync($"/api/v1/users/{admin.UserId}", Save(admin, agency, [RoleNames.Admin], firstName: "Renamed"))).StatusCode);
        Assert.Equal("Renamed", (await StoredAsync(admin.UserId)).FirstName);
    }

    [Fact]
    public async Task A_save_that_leaves_isActive_out_is_refused_rather_than_deactivating_the_user()
    {
        var agency = await AgencyAsync("Active Police");
        var officer = await UserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));

        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await client.PutAsync($"/api/v1/users/{officer.UserId}", new
        {
            firstName = "No", lastName = "Flag", email = officer.Email, primaryAgencyId = agency, roles = new[] { RoleNames.Officer },
        }), HttpStatusCode.BadRequest)));
        Assert.True((await StoredAsync(officer.UserId)).IsActive);

        // Sent false, it deactivates, and the user's sign-ins end (the stamp rotates).
        var stamp = (await StoredAsync(officer.UserId)).SecurityStamp;
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsync($"/api/v1/users/{officer.UserId}", Save(officer, agency, [RoleNames.Officer], isActive: false))).StatusCode);
        Assert.False((await StoredAsync(officer.UserId)).IsActive);
        Assert.NotEqual(stamp, (await StoredAsync(officer.UserId)).SecurityStamp);
    }

    [Fact]
    public async Task A_role_granting_a_permission_the_administrator_lacks_in_the_agency_is_refused()
    {
        // The agency took audit.read from its administrators; the Command role still grants it there.
        var agency = await AgencyAsync("Narrow Police");
        await GrantAsync(agency, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var officer = await UserAsync(RoleNames.Officer, agency);

        var refused = await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{officer.UserId}",
            Save(officer, agency, [RoleNames.Officer, RoleNames.Command])));

        Assert.Contains("The Command role grants permissions you don't hold: audit.read.", refused);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer.UserId));

        // Nor on a new user.
        var email = $"command-{Guid.NewGuid():N}@api-tests.example";
        await ForbiddenAsync(await admin.PostAsync("/api/v1/users", new
        {
            firstName = "New", lastName = "Commander", email, primaryAgencyId = agency, roles = new[] { RoleNames.Command },
        }));
        using var scope = host.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
    }

    [Fact]
    public async Task A_role_for_a_user_who_also_belongs_to_an_agency_the_administrator_is_not_in_is_refused_and_one_held_in_each_is_given()
    {
        var mine = await AgencyAsync("Alpha Police");
        var theirs = await AgencyAsync("Bravo Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine));
        var shared = await UserAsync(RoleNames.Officer, mine, theirs);

        var refused = await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{shared.UserId}",
            Save(shared, mine, [RoleNames.Officer, RoleNames.Admin], agencies: [])));
        Assert.Contains("an agency where you don't manage users", refused);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(shared.UserId));
        // The agency outside the administrator's is kept as it was.
        Assert.Contains(theirs, await MembershipsAsync(shared.UserId));
        // Sent back as read, it is no refusal: it is kept as it is.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{shared.UserId}",
            Save(shared, mine, [RoleNames.Officer], agencies: [theirs]))).StatusCode);
        Assert.Contains(theirs, await MembershipsAsync(shared.UserId));
        // One the user is not in yet is still refused.
        var other = await AgencyAsync("Charlie Police");
        Assert.Contains(Modules.Records.UI.Services.UserManagementService.OutsideYourAgencies, await ForbiddenAsync(
            await admin.PutAsync($"/api/v1/users/{shared.UserId}", Save(shared, mine, [RoleNames.Officer], agencies: [theirs, other]))));

        using var both = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine, theirs));
        both.StateAgency(mine);
        Assert.Equal(HttpStatusCode.NoContent, (await both.PutAsync($"/api/v1/users/{shared.UserId}",
            Save(shared, mine, [RoleNames.Officer, RoleNames.Supervisor], agencies: [theirs]))).StatusCode);
        Assert.Equal(new[] { RoleNames.Officer, RoleNames.Supervisor }.Order(StringComparer.Ordinal), await RolesOfAsync(shared.UserId));
    }

    [Fact]
    public async Task Adding_an_agency_gives_the_users_roles_there_and_is_held_to_the_same_rule()
    {
        var mine = await AgencyAsync("Home Police");
        var second = await AgencyAsync("Second Home Police");
        // The second agency's administrators do not hold audit.read; the commander's role there still grants it.
        await GrantAsync(second, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine, second));
        admin.StateAgency(mine);
        var commander = await UserAsync(RoleNames.Command, mine);

        await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{commander.UserId}",
            Save(commander, mine, [RoleNames.Command], agencies: [second])));
        Assert.DoesNotContain(second, await MembershipsAsync(commander.UserId));
    }

    [Fact]
    public async Task Only_the_agency_roles_spelled_exactly_can_be_given()
    {
        var agency = await AgencyAsync("Spelling Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var officer = await UserAsync(RoleNames.Officer, agency);

        foreach (var role in new[] { RoleNames.Super, RoleNames.Officer.ToLowerInvariant(), "Sheriff" })
        {
            var problem = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/users/{officer.UserId}",
                Save(officer, agency, [RoleNames.Officer, role])), HttpStatusCode.BadRequest);
            Assert.Equal(["Roles"], problem.GetProperty("errors").EnumerateObject().Select(e => e.Name));
            Assert.Contains(role, problem.GetProperty("errors").GetProperty("Roles")[0].GetString());
        }
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer.UserId));
    }

    [Fact]
    public async Task Resetting_the_sign_in_of_a_user_whose_roles_grant_more_than_the_administrator_holds_is_refused()
    {
        // D37: a password or authenticator reset, or a new e-mail for a reset to go to, lets the caller act as the user.
        var agency = await AgencyAsync("Takeover Police");
        await GrantAsync(agency, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var commander = await UserAsync(RoleNames.Command, agency);
        var officer = await UserAsync(RoleNames.Officer, agency);

        Assert.Equal(UserRoleAssignmentRule.AccountTakeover,
            await ForbiddenAsync(await admin.PostAsync($"/api/v1/users/{commander.UserId}/password-reset")));
        Assert.Equal(UserRoleAssignmentRule.AccountTakeover,
            await ForbiddenAsync(await admin.PostAsync($"/api/v1/users/{commander.UserId}/mfa-reset")));
        Assert.Equal(UserRoleAssignmentRule.AccountTakeover, await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{commander.UserId}",
            Save(commander, agency, [RoleNames.Command], email: $"mine-{Guid.NewGuid():N}@api-tests.example"))));
        var stored = await StoredAsync(commander.UserId);
        Assert.Equal((commander.Email, true, (string?)null), (stored.Email, stored.TwoFactorEnabled, stored.PasswordChangeRequired));

        // A user whose roles grant nothing the caller lacks can still be helped.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/users/{officer.UserId}/password-reset")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/users/{officer.UserId}/mfa-reset")).StatusCode);
    }

    [Fact]
    public async Task A_user_whose_restricted_access_the_administrator_lacks_is_reset_with_the_warning_written_first()
    {
        // D27 with D16: a supervisor sees juvenile records and the administrator does not. The reset is allowed, and recorded
        // as a grant of that access is, under the request's correlation.
        var agency = await AgencyAsync("Warn Police");
        Assert.Contains(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Supervisor));
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, RolePermissions.For(RoleNames.Admin));
        var admin = await UserAsync(RoleNames.Admin, agency);
        using var client = await host.SignedInAsync(admin);
        var supervisor = await UserAsync(RoleNames.Supervisor, agency);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/users/{supervisor.UserId}/password-reset")).StatusCode);

        var rows = await host.AuditRowsOfAsync(admin.UserId);
        var warning = Assert.Single(rows, r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction);
        Assert.Equal((AuditCategories.Account, "Warning", "UserSignInReset", agency, AuditSources.Api),
            (warning.Category, warning.Severity, warning.EventType, warning.AgencyId!.Value, warning.Source));
        Assert.Contains(supervisor.UserId.ToString(), warning.Payload);
        Assert.Contains(Permissions.RestrictedJuvenile, warning.Message);
        Assert.NotNull(warning.SessionId);
        Assert.Equal(PasswordChangeReasons.Temporary, (await StoredAsync(supervisor.UserId)).PasswordChangeRequired);
        // Joined to the request that made it: the reset's own account rows carry the same correlation.
        Assert.Contains(rows, r => r.Id != warning.Id && r.CorrelationId == warning.CorrelationId && r.Category == AuditCategories.Account);

        // Giving the role under D27's default (Warn) stands, with its own warning; a user who holds no restricted access is
        // reset with none.
        var officer = await UserAsync(RoleNames.Officer, agency);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/v1/users/{officer.UserId}",
            Save(officer, agency, [RoleNames.Officer, RoleNames.Supervisor]))).StatusCode);
        var analyst = await UserAsync(RoleNames.Analyst, agency);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/users/{analyst.UserId}/password-reset")).StatusCode);
        var warnings = (await host.AuditRowsOfAsync(admin.UserId)).Where(r => r.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction).ToList();
        Assert.Equal(["UserSignInReset", "UserRoleAssigned"], warnings.Select(w => w.EventType));
        Assert.Contains(officer.UserId.ToString(), warnings[1].Payload);
    }

    [Fact]
    public async Task Unlock_ends_a_lockout_and_shows_in_the_list()
    {
        var agency = await AgencyAsync("Lock Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var officer = await UserAsync(RoleNames.Officer, agency);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(officer.UserId.ToString()))!;
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(1));
            await users.AccessFailedAsync(user);
        }
        Assert.True((await JsonAsync(await admin.GetAsync($"/api/v1/users/{officer.UserId}"))).GetProperty("isLockedOut").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/users/{officer.UserId}/unlock")).StatusCode);

        var stored = await StoredAsync(officer.UserId);
        Assert.Null(stored.LockoutEnd);
        Assert.Equal(0, stored.AccessFailedCount);
        Assert.False((await JsonAsync(await admin.GetAsync($"/api/v1/users/{officer.UserId}"))).GetProperty("isLockedOut").GetBoolean());
    }

    [Fact]
    public async Task An_authenticator_reset_turns_off_the_app_replaces_its_key_and_ends_the_users_sessions()
    {
        var agency = await AgencyAsync("Phone Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var officer = await UserAsync(RoleNames.Officer, agency);
        var before = await StoredAsync(officer.UserId);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/users/{officer.UserId}/mfa-reset")).StatusCode);

        var after = await StoredAsync(officer.UserId);
        Assert.False(after.TwoFactorEnabled);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.Equal(PasswordChangeReasons.Recovery, after.PasswordChangeRequired);
        using var scope = host.Services.CreateScope();
        Assert.NotEqual(officer.AuthenticatorKey,
            await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().GetAuthenticatorKeyAsync(after));
        Assert.False((await JsonAsync(await admin.GetAsync($"/api/v1/users/{officer.UserId}"))).GetProperty("mfaEnabled").GetBoolean());

        // A temporary password not yet replaced stays the reason: it is the stricter one (it expires).
        var pending = await UserAsync(RoleNames.Officer, agency);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/users/{pending.UserId}/password-reset")).StatusCode);
        var resetStamp = (await StoredAsync(pending.UserId)).SecurityStamp;
        Assert.NotEqual(officer.UserId, pending.UserId);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/users/{pending.UserId}/mfa-reset")).StatusCode);
        var kept = await StoredAsync(pending.UserId);
        Assert.Equal(PasswordChangeReasons.Temporary, kept.PasswordChangeRequired);
        Assert.NotNull(kept.TemporaryPasswordExpiresUtc);
        Assert.NotEqual(resetStamp, kept.SecurityStamp);
    }

    [Fact]
    public async Task An_administrator_cannot_reset_their_own_password_here_and_is_sent_to_their_password_page()
    {
        // The owner's ruling of 13 December (#700): a reset would skip the check of the current password (D15).
        var agency = await AgencyAsync("Self Police");
        var admin = await UserAsync(RoleNames.Admin, agency);
        using var client = await host.SignedInAsync(admin);

        var problem = await Problem.ReadAsync(await client.PostAsync($"/api/v1/users/{admin.UserId}/password-reset"), HttpStatusCode.Forbidden);

        Assert.Equal("own-password-reset", Problem.Code(problem));
        Assert.Equal("/account/set-password", problem.GetProperty("setPasswordPath").GetString());
        Assert.Contains("/account/set-password", problem.GetProperty("detail").GetString());
        Assert.Null((await StoredAsync(admin.UserId)).PasswordChangeRequired);
        var refusal = (await host.AuditRowsOfAsync(admin.UserId)).Last(r => r.RequestName == "ResetUserPasswordCommand");
        Assert.Equal(AuditOutcomes.Denied, refusal.Outcome);
        // Still signed in with the password they had.
        await JsonAsync(await client.GetAsync("/api/v1/users/options"));
    }

    [Fact]
    public async Task An_administrator_cannot_reset_their_own_authenticator_app_here_and_is_sent_to_their_two_step_page()
    {
        // The owner's ruling of 13 December (#702), as for their own password: a reset would skip the check of their second
        // factor that their two-step sign-in page asks for (CJIS IA-5 n).
        var agency = await AgencyAsync("Own App Police");
        var admin = await UserAsync(RoleNames.Admin, agency);
        using var client = await host.SignedInAsync(admin);
        var before = await StoredAsync(admin.UserId);
        Assert.True(before.TwoFactorEnabled);

        var problem = await Problem.ReadAsync(await client.PostAsync($"/api/v1/users/{admin.UserId}/mfa-reset"), HttpStatusCode.Forbidden);

        Assert.Equal("own-authenticator-reset", Problem.Code(problem));
        Assert.Equal("/account/mfa", problem.GetProperty("mfaPath").GetString());
        Assert.Equal(Modules.Records.Application.Users.OwnAuthenticatorResetRefusedException.Text, problem.GetProperty("detail").GetString());
        var after = await StoredAsync(admin.UserId);
        Assert.Equal((true, before.SecurityStamp, (string?)null), (after.TwoFactorEnabled, after.SecurityStamp, after.PasswordChangeRequired));
        using (var scope = host.Services.CreateScope())
            Assert.Equal(admin.AuthenticatorKey,
                await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().GetAuthenticatorKeyAsync(after));
        var refusal = (await host.AuditRowsOfAsync(admin.UserId)).Last(r => r.RequestName == "ResetUserAuthenticatorCommand");
        Assert.Equal(AuditOutcomes.Denied, refusal.Outcome);
        // Still signed in.
        await JsonAsync(await client.GetAsync("/api/v1/users/options"));
    }

    [Fact]
    public async Task Delete_removes_the_account_and_its_memberships_and_a_visitor_account_with_the_demo_off_is_an_ordinary_one()
    {
        // The administrator manages users in both of the officer's agencies: one who manages users in only one of them is
        // refused, as the officer's role grants there what they do not hold (Q2 of 13 December; UserRolesApiTests).
        var agency = await AgencyAsync("Delete Police");
        var other = await AgencyAsync("Kept Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency, other));
        admin.StateAgency(agency);
        var officer = await UserAsync(RoleNames.Officer, agency, other);
        // This host runs with the demo off (Demo:Enabled=false): a visitor's account is managed like any other.
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/users/{officer.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/users/{visitor.UserId}/password-reset")).StatusCode);
        // Its e-mail address changes too (refused only while the demo runs, the owner's ruling of 13 December).
        var renamed = $"visitor-{visitor.UserId:N}@renamed.example";
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{visitor.UserId}", Save(visitor, agency, [RoleNames.Officer], email: renamed))).StatusCode);
        Assert.Equal(renamed, (await StoredAsync(visitor.UserId)).Email);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/users/{visitor.UserId}")).StatusCode);

        using var scope = host.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(officer.UserId.ToString()));
        Assert.Empty(await MembershipsAsync(officer.UserId));
        await NotFoundAsync(await admin.GetAsync($"/api/v1/users/{officer.UserId}"));
    }

    /// <summary>Roadmap 3.11 PR 13b: what somebody kept for themselves is theirs until they leave, then the administrator's to delete unread.</summary>
    [Fact]
    public async Task The_narrative_templates_of_somebody_who_has_left_are_counted_and_deleted_and_go_with_a_deleted_account()
    {
        var agency = await AgencyAsync("Left Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var leaver = await UserAsync(RoleNames.Officer, agency);
        var deleted = await UserAsync(RoleNames.Officer, agency);
        foreach (var account in new[] { leaver, deleted })
        {
            using var theirs = await host.SignedInAsync(account);
            await JsonAsync(await theirs.PostAsync("/api/v1/me/narrative-templates",
                new { name = "Marker name", offenseCodes = Array.Empty<string>(), text = "Marker text" }), HttpStatusCode.Created);
        }
        var url = $"/api/v1/users/{leaver.UserId}/narrative-templates";

        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await admin.GetAsync(url))).GetProperty("count").ValueKind);
        Assert.Equal("narrative-template.still-writes",
            Problem.Code(await Problem.ReadAsync(await admin.DeleteAsync(url), HttpStatusCode.UnprocessableEntity)));

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{leaver.UserId}", Save(leaver, agency, [RoleNames.Officer], isActive: false))).StatusCode);
        var answer = (await JsonAsync(await admin.GetAsync(url))).GetRawText();
        Assert.Equal("""{"count":1}""", answer);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(url)).StatusCode);
        Assert.Equal(0, (await JsonAsync(await admin.GetAsync(url))).GetProperty("count").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/users/{deleted.UserId}")).StatusCode);
        using var scope = host.Services.CreateScope();
        var templates = scope.ServiceProvider.GetRequiredService<IPeoplesOwnTemplates>();
        Assert.Equal(0, await templates.CountAsync(deleted.UserId, default));
    }

    [Fact]
    public async Task A_role_that_reads_wider_than_the_administrator_is_refused()
    {
        // Roadmap 1.3, PR 5 (D37 for user roles): the agency's administrators read incidents at own scope only (narrowed on
        // the roles route), so they may not give a role that reads them agency-wide.
        var agency = await AgencyAsync("Scope Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var role = (await JsonAsync(await admin.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == RoleNames.Admin);
        var grants = role.GetProperty("grants").EnumerateArray()
            .Select(g => (object)new
            {
                permission = g.GetProperty("permission").GetString(),
                scope = g.GetProperty("permission").GetString() == Permissions.IncidentRead ? "own" : g.GetProperty("scope").GetString(),
            })
            .ToArray();
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/roles/{RoleNames.Admin}/grants",
            new { grants, expectedVersion = role.GetProperty("version").GetInt64() })).StatusCode);
        var dispatcher = await UserAsync(RoleNames.Dispatcher, agency);

        var refused = await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{dispatcher.UserId}", Save(dispatcher, agency, [RoleNames.Officer])));

        Assert.Contains("incident.read at agency scope (you hold it at own)", refused);
        Assert.Equal([RoleNames.Dispatcher], await RolesOfAsync(dispatcher.UserId));
    }

    [Fact]
    public async Task Taking_a_role_away_is_held_to_what_the_administrator_holds_in_each_of_the_users_agencies()
    {
        // The owner's ruling of 13 December, about 14:29 (#705), narrowing D37's "removing a role is allowed" to Q2's
        // comparison: Away's administrators no longer hold audit.read, which the Command role grants.
        var mine = await AgencyAsync("Away Police");
        var theirs = await AgencyAsync("Faraway Police");
        await GrantAsync(mine, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.AuditRead));
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine));
        var local = await UserAsync(RoleNames.Officer, mine);
        var shared = await UserAsync(RoleNames.Officer, mine, theirs);
        await AddRoleAsync(local.UserId, RoleNames.Command);
        await AddRoleAsync(shared.UserId, RoleNames.Records);

        // A user whose roles grant what the administrator does not hold loses no role, the one that grants it or another.
        Assert.Equal(UserRoleAssignmentRule.HoldsMoreRoleTakenAway,
            await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{local.UserId}", Save(local, mine, [RoleNames.Officer]))));
        Assert.Equal(UserRoleAssignmentRule.HoldsMoreRoleTakenAway,
            await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{local.UserId}", Save(local, mine, [RoleNames.Command]))));
        // Nor does one who also belongs to an agency the administrator is not in, whatever their roles grant: a role is global
        // and would stop acting there too.
        Assert.Equal(UserRoleAssignmentRule.HoldsMoreRoleTakenAway,
            await ForbiddenAsync(await admin.PutAsync($"/api/v1/users/{shared.UserId}", Save(shared, mine, [RoleNames.Officer]))));
        Assert.Equal([RoleNames.Command, RoleNames.Officer], await RolesOfAsync(local.UserId));
        Assert.Equal([RoleNames.Officer, RoleNames.Records], await RolesOfAsync(shared.UserId));
        Assert.Contains(theirs, await MembershipsAsync(shared.UserId));

        // Once the administrator holds what the user holds in each of their agencies, the role is taken away.
        await GrantAsync(mine, RoleNames.Admin, RolePermissions.For(RoleNames.Admin));
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/users/{local.UserId}", Save(local, mine, [RoleNames.Officer]))).StatusCode);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(local.UserId));
    }

    private async Task AddRoleAsync(Guid userId, string role)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(userId.ToString()))!, role)).Succeeded);
    }

    [Fact]
    public async Task An_administrator_whose_roles_were_taken_away_cannot_go_on_giving_them_from_an_open_session()
    {
        // The caller's roles are read as stored, not as the session's cookie still carries them.
        var agency = await AgencyAsync("Stale Police");
        var admin = await UserAsync(RoleNames.Admin, agency);
        var officer = await UserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(admin);
        using (var scope = host.Services.CreateScope())
        {
            // Straight in the store, as another administrator's change lands while this session is open.
            var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
            var id = admin.UserId.ToString();
            var adminRole = accounts.Roles.Single(r => r.Name == RoleNames.Admin).Id;
            accounts.UserRoles.RemoveRange(accounts.UserRoles.Where(r => r.UserId == id && r.RoleId == adminRole));
            await accounts.SaveChangesAsync();
        }

        // Without Admin as stored they hold admin.users nowhere, and every check asks the accounts (1.3R, R12): the request is
        // refused as one of theirs is without the permission, on the account's route and the roles' alike, and nothing changes.
        await Problem.ReadAsync(await client.PutAsync($"/api/v1/users/{officer.UserId}",
            Save(officer, agency, [RoleNames.Officer, RoleNames.Supervisor])), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await client.PutAsync($"/api/v1/users/{officer.UserId}/roles",
            new { roles = new[] { RoleNames.Officer, RoleNames.Supervisor } }), HttpStatusCode.Forbidden);
        Assert.Equal([RoleNames.Officer], await RolesOfAsync(officer.UserId));
    }

    [Fact]
    public async Task A_change_of_roles_or_agencies_ends_the_users_sessions_and_a_rename_does_not()
    {
        var mine = await AgencyAsync("Stamp Police");
        var second = await AgencyAsync("Second Stamp Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, mine, second));
        admin.StateAgency(mine);
        var officer = await UserAsync(RoleNames.Officer, mine);
        var before = (await StoredAsync(officer.UserId)).SecurityStamp;

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{officer.UserId}",
            Save(officer, mine, [RoleNames.Officer], firstName: "Renamed"))).StatusCode);
        Assert.Equal(before, (await StoredAsync(officer.UserId)).SecurityStamp);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{officer.UserId}",
            Save(officer, mine, [RoleNames.Officer, RoleNames.Supervisor]))).StatusCode);
        var afterRole = (await StoredAsync(officer.UserId)).SecurityStamp;
        Assert.NotEqual(before, afterRole);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/users/{officer.UserId}",
            Save(officer, mine, [RoleNames.Officer, RoleNames.Supervisor], agencies: [second]))).StatusCode);
        Assert.NotEqual(afterRole, (await StoredAsync(officer.UserId)).SecurityStamp);
    }

    [Fact]
    public async Task No_route_takes_a_password_an_administrator_chose()
    {
        // Roadmap 1.5, D14, and the owner's ruling (1.5, question 2): a password field in the body is not one of the request's.
        var agency = await AgencyAsync("Chosen Police");
        using var admin = await host.SignedInAsync(await UserAsync(RoleNames.Admin, agency));
        var email = $"chosen-{Guid.NewGuid():N}@api-tests.example";
        const string chosen = "Chosen-Passphrase-1!";

        var response = await admin.PostAsync("/api/v1/users", new
        {
            firstName = "Chosen", lastName = "Password", email, primaryAgencyId = agency, roles = new[] { RoleNames.Officer },
            password = chosen, temporaryPassword = chosen,
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.NotEqual(chosen, created.GetProperty("temporaryPassword").GetString());
        using var newcomer = host.NewClient();
        Assert.Equal("sign-in-failed", Problem.Code(await Problem.ReadAsync(
            await newcomer.SignInAsync(new TestAccount(created.GetProperty("id").GetGuid(), email, "Chosen Password", null), chosen),
            HttpStatusCode.Unauthorized)));
    }

    private async Task<List<Guid>> MembershipsAsync(Guid userId)
    {
        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var id = userId.ToString();
        return [.. accounts.UserAgencies.Where(m => m.UserId == id).Select(m => m.AgencyId)];
    }
}

/// <summary>
/// The demo on (the owner's ruling of 12 December, #690): an administrator neither resets the password of, deactivates nor
/// deletes the shared demo sign-in account or a demo visitor's account while the demo runs, nor (the rulings of 13 December,
/// #702 and #705) changes its e-mail address or its roles, each refused with its reason, and every other edit of those
/// accounts is as for anyone.
/// </summary>
public sealed class UserAdministrationDemoApiTests(UserAdministrationDemoApiTests.DemoOnHost host)
    : IClassFixture<UserAdministrationDemoApiTests.DemoOnHost>
{
    /// <summary>The API's test host with the demo on.</summary>
    public sealed class DemoOnHost : ApiTestHost
    {
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
        }
    }

    [Fact]
    public async Task Demo_accounts_are_not_reset_deactivated_deleted_or_given_another_e_mail_address_while_the_demo_is_on()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: "Demo Police", code: "DEM");
        var administrator = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(administrator);
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);
        var shared = await SharedDemoAccountAsync(agency);

        foreach (var id in new[] { visitor.UserId, shared })
        {
            var reset = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/users/{id}/password-reset"), HttpStatusCode.Forbidden);
            Assert.Equal(("DemoAccount", "A demo account's password can't be reset while the demo is on."),
                (Problem.Code(reset), reset.GetProperty("detail").GetString()));

            // Nor its authenticator app: the reset would make it choose a new password, which its own change is refused.
            var mfa = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/users/{id}/mfa-reset"), HttpStatusCode.Forbidden);
            Assert.Equal(("DemoAccount", Modules.Records.Application.Users.UserAccountRefusals.DemoAccountAuthenticatorNotReset),
                (Problem.Code(mfa), mfa.GetProperty("detail").GetString()));

            var current = await JsonAsync(await admin.GetAsync($"/api/v1/users/{id}"));
            var deactivate = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/users/{id}", Body(current, agency, isActive: false)),
                HttpStatusCode.Forbidden);
            Assert.Equal(("DemoAccount", Modules.Records.Application.Users.UserAccountRefusals.DemoAccountNotDeactivated),
                (Problem.Code(deactivate), deactivate.GetProperty("detail").GetString()));

            // Nor its e-mail address changed (the owner's ruling of 13 December, #702): the shared account's is the one every
            // visitor signs in with.
            var email = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/users/{id}",
                    Body(current, agency, isActive: true, email: "renamed@demo.example")), HttpStatusCode.Forbidden);
            Assert.Equal(("DemoAccount", Modules.Records.Application.Users.UserAccountRefusals.DemoAccountEmailNotChanged),
                (Problem.Code(email), email.GetProperty("detail").GetString()));

            var delete = await Problem.ReadAsync(await admin.DeleteAsync($"/api/v1/users/{id}"), HttpStatusCode.Forbidden);
            Assert.Equal(("DemoAccount", Modules.Records.Application.Users.UserAccountRefusals.DemoAccountNotDeleted),
                (Problem.Code(delete), delete.GetProperty("detail").GetString()));

            // Nor marked agency or non-agency personnel (1.3R PR 5c): the accounts outlast the demo's reset.
            var marked = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/personnel/{id}/affiliation", new { affiliation = "Agency" }),
                HttpStatusCode.Forbidden);
            Assert.Equal(("DemoAccount", Modules.Records.Application.Users.UserAccountRefusals.DemoAccountAffiliationNotChanged),
                (Problem.Code(marked), marked.GetProperty("detail").GetString()));
            // The person screen reads that before it offers either (1.3R PR 7).
            Assert.True((await ApiRecords.JsonAsync(await admin.GetAsync($"/api/v1/personnel/{id}/roles"))).GetProperty("isProtectedDemoAccount").GetBoolean());

            // Each refusal is recorded as one, naming the account, and changed nothing.
            var refusals = (await host.AuditRowsOfAsync(administrator.UserId))
                .Where(r => r.AggregateId == id && r.RequestName is "ResetUserPasswordCommand" or "ResetUserAuthenticatorCommand"
                    or "UpdateUserAccountCommand" or "DeleteUserAccountCommand" or "SetUserAffiliationCommand")
                .ToList();
            Assert.Equal(6, refusals.Count);
            Assert.All(refusals, r => Assert.Equal(AuditOutcomes.Denied, r.Outcome));
            using var scope = host.Services.CreateScope();
            var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(id.ToString());
            Assert.NotNull(user);
            Assert.True(user!.IsActive);
            Assert.Null(user.PasswordChangeRequired);
            Assert.Equal(current.GetProperty("email").GetString(), user.Email);

            // Any other edit is as for anyone: a demo account stays active, so saving it active is no deactivation.
            Assert.Equal(HttpStatusCode.NoContent,
                (await admin.PutAsync($"/api/v1/users/{id}", Body(current, agency, isActive: true, firstName: "Renamed"))).StatusCode);
        }
    }

    [Fact]
    public async Task A_demo_accounts_roles_are_not_changed_by_either_request_while_the_demo_is_on()
    {
        // The owner's ruling of 13 December, about 14:29 (#705): the shared account's roles are what every visitor signs in
        // with, and a visitor's are what the visit was given.
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: "Demo Roles Police", code: "DRP");
        var today = await host.AgencyTodayAsync(agency);
        var administrator = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(administrator);
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(visitor.UserId.ToString()))!, RoleNames.Records)).Succeeded);
        }
        var shared = await SharedDemoAccountAsync(agency);

        foreach (var id in new[] { visitor.UserId, shared })
        {
            var current = await JsonAsync(await admin.GetAsync($"/api/v1/users/{id}"));
            var held = RolesOf(current);
            var given = held.Append(new[] { RoleNames.Records, RoleNames.Officer, RoleNames.Supervisor }.First(r => !held.Contains(r))).ToArray();

            // A role given, by either request; and for the visitor, who holds two, a role taken away.
            var changes = new List<Func<Task<HttpResponseMessage>>>
            {
                () => admin.PutAsync($"/api/v1/users/{id}/roles", new { roles = given }),
                () => admin.PutAsync($"/api/v1/users/{id}", Body(current, agency, isActive: true, roles: given)),
                // Nor given one for dates (roadmap 1.3R PR 5b).
                () => admin.PostAsync($"/api/v1/personnel/{id}/roles",
                    new { role = given[^1], startsOn = today, endsOn = today, confirmRestrictedAccess = true }),
            };
            if (held.Length > 1)
            {
                changes.Add(() => admin.PutAsync($"/api/v1/users/{id}/roles", new { roles = held[..1] }));
                changes.Add(() => admin.PutAsync($"/api/v1/users/{id}", Body(current, agency, isActive: true, roles: held[..1])));
            }
            foreach (var change in changes)
            {
                var refused = await Problem.ReadAsync(await change(), HttpStatusCode.Forbidden);
                Assert.Equal(("DemoAccount", Modules.Records.Application.Users.UserAccountRefusals.DemoAccountRolesNotChanged),
                    (Problem.Code(refused), refused.GetProperty("detail").GetString()));
            }

            // Each refusal is recorded as one, naming the account, and changed nothing, the update's other fields included.
            var refusals = (await host.AuditRowsOfAsync(administrator.UserId))
                .Where(r => r.AggregateId == id && r.RequestName is "SetUserRolesCommand" or "UpdateUserAccountCommand" or "AssignRoleCommand")
                .ToList();
            Assert.Equal(changes.Count, refusals.Count);
            Assert.All(refusals, r => Assert.Equal(AuditOutcomes.Denied, r.Outcome));
            var after = await JsonAsync(await admin.GetAsync($"/api/v1/users/{id}"));
            Assert.Equal(held.Order(StringComparer.Ordinal), RolesOf(after).Order(StringComparer.Ordinal));
            Assert.Equal(current.GetProperty("firstName").GetString(), after.GetProperty("firstName").GetString());

            // The same roles, in another order, are no change.
            Assert.Equal(HttpStatusCode.NoContent,
                (await admin.PutAsync($"/api/v1/users/{id}/roles", new { roles = held.OrderDescending(StringComparer.Ordinal).ToArray() })).StatusCode);
        }
    }

    [Fact]
    public async Task A_demo_accounts_agencies_and_home_agency_are_not_changed_while_the_demo_is_on()
    {
        // The owner's ruling of 13 December, about 16:09 (Q4, #706): its agencies are where its visitors work. The administrator
        // manages users in both agencies, so each change is theirs to make for any other account.
        var agency = Guid.NewGuid();
        var second = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: "Demo Home Police", code: "DHP");
        await host.EnsureAgencyAsync(second, name: "Demo Other Police", code: "DOP");
        var administrator = await host.CreateUserAsync(RoleNames.Admin, agency);
        await host.AddMembershipAsync(administrator.UserId, second);
        using var admin = await host.SignedInAsync(administrator);
        admin.StateAgency(agency);
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);
        var shared = await SharedDemoAccountAsync(agency);

        foreach (var id in new[] { visitor.UserId, shared })
        {
            var current = await JsonAsync(await admin.GetAsync($"/api/v1/users/{id}"));
            var agencies = current.GetProperty("agencyIds").EnumerateArray().Select(a => a.GetGuid()).Where(a => a == agency).ToArray();
            var home = current.GetProperty("primaryAgencyId").GetGuid();
            object Saved(Guid primary, Guid[] memberships) => new
            {
                firstName = current.GetProperty("firstName").GetString(),
                lastName = current.GetProperty("lastName").GetString(),
                email = current.GetProperty("email").GetString(),
                isActive = true,
                primaryAgencyId = primary,
                roles = RolesOf(current),
                agencyIds = memberships,
            };

            var changes = new List<object> { Saved(home, [.. agencies, second]) };
            if (home == agency)
                changes.Add(Saved(second, agencies));
            foreach (var change in changes)
            {
                var refused = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/users/{id}", change), HttpStatusCode.Forbidden);
                Assert.Equal(("DemoAccount", Modules.Records.Application.Users.UserAccountRefusals.DemoAccountAgenciesNotChanged),
                    (Problem.Code(refused), refused.GetProperty("detail").GetString()));
            }

            // Recorded as refusals, naming the account; its agencies are as they were.
            var refusals = (await host.AuditRowsOfAsync(administrator.UserId))
                .Where(r => r.AggregateId == id && r.RequestName == "UpdateUserAccountCommand" && r.Outcome == AuditOutcomes.Denied)
                .ToList();
            Assert.Equal(changes.Count, refusals.Count);
            var after = await JsonAsync(await admin.GetAsync($"/api/v1/users/{id}"));
            Assert.Equal(home, after.GetProperty("primaryAgencyId").GetGuid());
            Assert.DoesNotContain(second, after.GetProperty("agencyIds").EnumerateArray().Select(a => a.GetGuid()));
        }
    }

    private static string[] RolesOf(JsonElement user) =>
        user.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray();

    /// <summary>
    /// The account as read, saved back with <paramref name="isActive"/>: its home agency unchanged, its roles unless
    /// <paramref name="roles"/> are given, its e-mail address unless <paramref name="email"/> is given.
    /// </summary>
    private static object Body(JsonElement current, Guid agency, bool isActive, string firstName = "Demo", string? email = null,
        string[]? roles = null) => new
    {
        firstName,
        lastName = current.GetProperty("lastName").GetString(),
        email = email ?? current.GetProperty("email").GetString(),
        isActive,
        primaryAgencyId = current.GetProperty("primaryAgencyId").GetGuid(),
        roles = roles ?? RolesOf(current),
        agencyIds = current.GetProperty("agencyIds").EnumerateArray().Select(a => a.GetGuid()).Where(a => a == agency).ToArray(),
    };

    /// <summary>
    /// The shared demo sign-in account, matched by its e-mail address (the host sets no other, so the default), made a member
    /// of <paramref name="agency"/> so its administrator manages it; the host's start may have made it already.
    /// </summary>
    private async Task<Guid> SharedDemoAccountAsync(Guid agency)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var existing = await users.FindByEmailAsync(DemoUserMatching.DefaultDemoEmail);
        if (existing is not null)
        {
            await host.AddMembershipAsync(Guid.Parse(existing.Id), agency);
            return Guid.Parse(existing.Id);
        }
        var user = new ApplicationUser
        {
            UserName = DemoUserMatching.DefaultDemoEmail,
            Email = DemoUserMatching.DefaultDemoEmail,
            EmailConfirmed = true,
            FirstName = "Demo",
            LastName = "Account",
            IsActive = true,
            JurisdictionId = ApiTestHost.JurisdictionId,
            AgencyId = agency,
        };
        Assert.True((await users.CreateAsync(user, ApiTestHost.Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, RoleNames.Officer)).Succeeded);
        return Guid.Parse(user.Id);
    }
}

/// <summary>A host whose audit writer can be made to refuse the Warn-mode rows of restricted access given (D27).</summary>
public sealed class FailingRestrictedAccessAuditHost : ApiTestHost
{
    public bool FailWarnings { get; set; }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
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

    private sealed class Writer(IAuditWriter inner, FailingRestrictedAccessAuditHost host) : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            host.FailWarnings && entry.ActionType == UserRoleAssignmentRule.RestrictedAccessGivenAction
                ? throw new InvalidOperationException("The audit database is unavailable.")
                : inner.WriteAsync(entry, cancellationToken);
    }
}

public sealed class UserAdministrationAuditFailureTests(FailingRestrictedAccessAuditHost host) : IClassFixture<FailingRestrictedAccessAuditHost>
{
    [Fact]
    public async Task A_change_whose_warning_cannot_be_recorded_first_is_not_made()
    {
        // A supervisor sees juvenile records and the administrator does not (D27): resetting their sign-in, or giving the
        // role, is allowed under Warn mode only with its row written first (fail closed).
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: "Closed Police", code: "CLO");
        foreach (var role in new[] { RoleNames.Admin, RoleNames.Supervisor, RoleNames.Officer })
            await host.SetAgencyRolePermissionsAsync(agency, role, RolePermissions.For(role).Where(p => !Permissions.IsJurisdictionLevel(p)).ToArray());
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);

        host.FailWarnings = true;
        try
        {
            foreach (var response in new[]
                     {
                         await admin.PostAsync($"/api/v1/users/{supervisor.UserId}/password-reset"),
                         await admin.PostAsync($"/api/v1/users/{supervisor.UserId}/mfa-reset"),
                         await admin.PutAsync($"/api/v1/users/{officer.UserId}", new
                         {
                             firstName = "Officer", lastName = "Tester", email = officer.Email, isActive = true, primaryAgencyId = agency,
                             roles = new[] { RoleNames.Officer, RoleNames.Supervisor }, agencyIds = Array.Empty<Guid>(),
                         }),
                     })
            {
                var problem = await Problem.ReadAsync(response, HttpStatusCode.ServiceUnavailable);
                Assert.Equal("audit-unavailable", Problem.Code(problem));
                Assert.Contains("so it was not made", problem.GetProperty("detail").GetString());
            }
        }
        finally
        {
            host.FailWarnings = false;
        }

        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var stored = (await users.FindByIdAsync(supervisor.UserId.ToString()))!;
        Assert.Equal(((string?)null, true), (stored.PasswordChangeRequired, stored.TwoFactorEnabled));
        Assert.Equal([RoleNames.Officer], await users.GetRolesAsync((await users.FindByIdAsync(officer.UserId.ToString()))!));
    }

    [Fact]
    public async Task A_new_account_whose_warning_cannot_be_recorded_is_not_left_behind_and_can_be_made_again()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: "Retry Police", code: "RET");
        foreach (var role in new[] { RoleNames.Admin, RoleNames.Supervisor })
            await host.SetAgencyRolePermissionsAsync(agency, role, RolePermissions.For(role).Where(p => !Permissions.IsJurisdictionLevel(p)).ToArray());
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var email = $"retry-{Guid.NewGuid():N}@api-tests.example";
        var body = new { firstName = "New", lastName = "Sergeant", email, primaryAgencyId = agency, roles = new[] { RoleNames.Supervisor } };

        host.FailWarnings = true;
        try
        {
            Assert.Equal("audit-unavailable", Problem.Code(await Problem.ReadAsync(
                await admin.PostAsync("/api/v1/users", body), HttpStatusCode.ServiceUnavailable)));
        }
        finally
        {
            host.FailWarnings = false;
        }

        using (var scope = host.Services.CreateScope())
            Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
        // "Try again" works: the address is not taken by a half-made account.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/v1/users", body)).StatusCode);
    }
}
