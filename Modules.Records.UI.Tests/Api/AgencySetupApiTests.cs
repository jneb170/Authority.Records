using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Agency setup from the defaults through the HTTP API (roadmap 1.26), over the real host: only a jurisdiction admin (an
/// Admin with no agency of their own) may set one up, the agency it creates works on defaults alone, and an agency of
/// another jurisdiction is not found.
/// </summary>
public sealed class AgencySetupApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly object Body = new { name = "Setup Test PD", code = "", state = "TX", timeZoneId = "America/Chicago" };

    private static object NewAgency(string code) => new { name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago" };

    private static string Code() => "T" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    [Fact]
    public async Task A_jurisdiction_admin_sets_up_an_agency_in_which_a_report_is_created_and_opened_on_defaults()
    {
        using var jurisdictionAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));

        var defaults = await JsonAsync(await jurisdictionAdmin.GetAsync("/api/v1/agencies/setup-defaults"));
        var fields = defaults.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("field").GetString()!);
        Assert.Equal(["state", "timeZoneId", "timeDisplayFormat", "incidentFormat", "arrestFormat", "citationFormat"], fields.Keys);
        Assert.True(fields["state"].GetProperty("required").GetBoolean());
        Assert.Equal(ConfigurationKeys.DefaultTimeZoneId, fields["timeZoneId"].GetProperty("defaultValue").GetString());
        Assert.Contains(defaults.GetProperty("administratorStillToAdd").GetString(),
            defaults.GetProperty("stillToAdd").EnumerateArray().Select(line => line.GetString()));
        Assert.Equal(RoleNames.Admin, defaults.GetProperty("administratorRoles")[0].GetProperty("name").GetString());
        Assert.DoesNotContain(RoleNames.Super, defaults.GetProperty("administratorRoles").EnumerateArray().Select(r => r.GetProperty("name").GetString()));

        var code = Code();
        var setUp = await JsonAsync(await jurisdictionAdmin.PostAsync("/api/v1/agencies", NewAgency(code)), HttpStatusCode.Created);
        var agencyId = setUp.GetProperty("agencyId").GetGuid();
        Assert.Equal(code, setUp.GetProperty("code").GetString());
        // Nobody was named, so nobody was made and nothing is said of it (roadmap 1.5 PR 9).
        Assert.Equal(JsonValueKind.Null, setUp.GetProperty("administrator").ValueKind);
        Assert.Equal(JsonValueKind.Null, setUp.GetProperty("administratorNotCreated").ValueKind);
        Assert.Contains(ConfigurationKeys.AgencyState,
            setUp.GetProperty("defaults").GetProperty("settingsWritten").EnumerateArray().Select(s => s.GetString()));

        using (var scope = host.Services.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var agency = await auth.Agencies.AsNoTracking().SingleAsync(a => a.Id == agencyId);
            Assert.True(agency.IsActive);
            Assert.Equal(ApiTestHost.JurisdictionId, agency.JurisdictionId);
        }

        // On defaults only: the report is reviewed before it opens.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agencyId));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId));
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/approve", new { reviewId }));
        Assert.Equal("Open", (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("status").GetString());

        // Applying the defaults again writes nothing.
        var again = await JsonAsync(await jurisdictionAdmin.PostAsync($"/api/v1/agencies/{agencyId}/apply-defaults"));
        Assert.Empty(again.GetProperty("settingsWritten").EnumerateArray());
        Assert.Empty(again.GetProperty("picklistsSeeded").EnumerateArray());
    }

    private static object WithAdministrator(string code, string email, params string[] roles) => new
    {
        name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago",
        administrator = new { firstName = " Dana ", lastName = " Rivera ", email = $" {email} ", roles },
    };

    private static string Email() => $"first-{Guid.NewGuid():N}@api-tests.example";

    private async Task<ApplicationUser?> AccountAsync(string email)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == email);
    }

    private async Task<bool> AgencyExistsAsync(string code)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Agencies.AsNoTracking().AnyAsync(a => a.Code == code);
    }

    [Fact]
    public async Task The_first_administrator_is_made_with_a_temporary_password_shown_once_and_can_only_set_their_own()
    {
        // Roadmap 1.5 PR 9 (D14; CJIS IA-5 e, AC-2).
        var creator = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        using var jurisdictionAdmin = await host.SignedInAsync(creator);
        var (code, email) = (Code(), Email());

        var response = await jurisdictionAdmin.PostAsync("/api/v1/agencies", WithAdministrator(code, email));

        Assert.True(response.Headers.CacheControl?.NoStore);
        var setUp = await JsonAsync(response, HttpStatusCode.Created);
        var agencyId = setUp.GetProperty("agencyId").GetGuid();
        Assert.Equal(JsonValueKind.Null, setUp.GetProperty("administratorNotCreated").ValueKind);
        var id = setUp.GetProperty("administrator").GetProperty("id").GetGuid();
        var password = setUp.GetProperty("administrator").GetProperty("temporaryPassword").GetString()!;

        var stored = (await AccountAsync(email))!;
        Assert.Equal((id.ToString(), ApiTestHost.JurisdictionId, agencyId, "Dana", "Rivera", true),
            (stored.Id, stored.JurisdictionId, stored.AgencyId, stored.FirstName, stored.LastName, stored.IsActive));
        Assert.Equal(PasswordChangeReasons.Temporary, stored.PasswordChangeRequired);
        using (var scope = host.Services.CreateScope())
        {
            var account = (await scope.ServiceProvider.GetRequiredService<IUserRoleStore>().FindAsync(id))!;
            Assert.Equal([RoleNames.Admin], account.Roles);
            Assert.Equal([agencyId], account.Agencies);
        }

        // Audited as any create is: the account's own rows, and the setup's row naming it; the password is in none of them.
        var rows = await host.AuditRowsOfAsync(creator.UserId);
        var made = Assert.Single(rows, r => r.ActionType == AccountActions.AccountCreated);
        Assert.Equal((AuditCategories.Account, AuditOutcomes.Succeeded), (made.Category, made.Outcome));
        Assert.Single(rows, r => r.ActionType == AccountActions.RoleGranted);
        var row = Assert.Single(rows, r => r.RequestName == "SetUpAgencyCommand");
        Assert.Equal((AuditOutcomes.Succeeded, AuditSubjects.User, id, made.CorrelationId), (row.Outcome, row.RecordType, row.AggregateId, row.CorrelationId));
        Assert.DoesNotContain(email, row.Payload + row.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await host.AuditRowsContainingAsync(password));

        // The password works once, to set one's own: nothing else opens with it.
        using var newcomer = host.NewClient();
        Assert.Equal("password-change-required", Problem.Code(await Problem.ReadAsync(
            await newcomer.SignInAsync(new TestAccount(id, email, "Dana Rivera", null), password), HttpStatusCode.Forbidden)));
        Assert.NotEqual(HttpStatusCode.OK, (await newcomer.GetAsync("/api/v1/users")).StatusCode);

        // Whoever set the agency up administers its users, the first administrator among them.
        Assert.Equal(email, (await JsonAsync(await jurisdictionAdmin.GetAsync($"/api/v1/users/{id}"))).GetProperty("email").GetString());
    }

    [Fact]
    public async Task What_refuses_the_first_administrator_leaves_no_agency()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        var taken = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);

        async Task<JsonElement> RefusedAsync(string code, string email, params string[] roles)
        {
            var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/agencies", WithAdministrator(code, email, roles)), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.False(await AgencyExistsAsync(code));
            return problem.GetProperty("errors");
        }

        Assert.Contains("already taken", (await RefusedAsync(Code(), taken.Email)).GetProperty("Administrator.Email")[0].GetString());
        Assert.Contains("already taken", (await RefusedAsync(Code(), taken.Email.ToUpperInvariant())).GetProperty("Administrator.Email")[0].GetString());
        Assert.Contains("valid e-mail address", (await RefusedAsync(Code(), "nobody")).GetProperty("Administrator.Email")[0].GetString());
        Assert.Contains("needs the Admin role", (await RefusedAsync(Code(), Email(), RoleNames.Officer)).GetProperty("Administrator.Roles")[0].GetString());
        Assert.Contains(RoleNames.Super, (await RefusedAsync(Code(), Email(), RoleNames.Admin, RoleNames.Super)).GetProperty("Administrator.Roles")[0].GetString());
    }

    [Fact]
    public async Task The_new_agency_has_the_roles_and_units_it_was_set_up_with_from_the_first_request()
    {
        // Roadmap 1.3R PR 9 (R22). The first administrator is checked before the agency has a role or a unit, so what that read must be
        // forgotten: the real caches are the host's.
        var creator = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        using var jurisdictionAdmin = await host.SignedInAsync(creator);
        var defaults = await JsonAsync(await jurisdictionAdmin.GetAsync("/api/v1/agencies/setup-defaults"));
        Assert.Equal(RoleNames.Agency, defaults.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("role").GetString()));
        Assert.Equal(JsonValueKind.Null, defaults.GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("role").GetString() == RoleNames.Dispatcher).GetProperty("notRetired").ValueKind);

        var (code, email) = (Code(), Email());
        var setUp = await JsonAsync(await jurisdictionAdmin.PostAsync("/api/v1/agencies", new
        {
            name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago",
            roles = new object[]
            {
                new { role = RoleNames.Officer, name = "Deputy" }, new { role = RoleNames.Dispatcher, retire = true },
                // What the request cannot say is not read: no permission, scope or kind of role.
                new { role = RoleNames.Records, name = "Front desk", permissions = new[] { Permissions.AdminUsers }, grants = new[] { Permissions.AdminUsers }, isCustom = true },
            },
            units = defaults.GetProperty("defaultUnits"),
            administrator = new { firstName = "Dana", lastName = "Rivera", email, roles = new[] { RoleNames.Admin, RoleNames.Officer } },
        }), HttpStatusCode.Created);

        var structure = setUp.GetProperty("structure");
        Assert.Equal([RoleNames.Officer, RoleNames.Records], structure.GetProperty("rolesRenamed").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal([RoleNames.Dispatcher], structure.GetProperty("rolesRetired").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(6, structure.GetProperty("unitsCreated").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, setUp.GetProperty("administrator").ValueKind);

        var agencyId = setUp.GetProperty("agencyId").GetGuid();
        using (var scope = host.Services.CreateScope())
        {
            var held = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
            Assert.Equal("Deputy", held.NameOf(agencyId, RoleNames.Officer));
            Assert.Equal([RoleNames.Dispatcher], held.RetiredRoles(agencyId));
            Assert.Empty(held.For(agencyId, RoleNames.Dispatcher));
            // Every other role holds what the code gives it, whatever it is called (D37).
            Assert.All(RoleNames.Agency.Where(r => r != RoleNames.Dispatcher),
                role => Assert.Equal(RolePermissions.For(role).Order(), held.For(agencyId, role).Order()));
        }

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId));
        var units = await JsonAsync(await admin.GetAsync("/api/v1/units"));
        Assert.Contains("Patrol Follow-up", units.GetRawText(), StringComparison.Ordinal);
        var roles = (await JsonAsync(await admin.GetAsync("/api/v1/roles"))).GetRawText();
        Assert.Contains("Front desk", roles, StringComparison.Ordinal);
        // The agency has units now, so the Units page's own button adds none twice.
        Assert.Equal(0, (await JsonAsync(await admin.PostAsync("/api/v1/units/defaults"))).GetProperty("created").GetInt32());

        // Who named, retired and created what is in the agency's trail, a row each.
        var trail = (await host.AuditRowsOfAsync(creator.UserId)).Where(r => r.AgencyId == agencyId).Select(r => r.Message).ToList();
        Assert.Contains(trail, m => m.Contains(RoleNames.Officer, StringComparison.Ordinal) && m.Contains("Deputy", StringComparison.Ordinal));
        Assert.Contains(trail, m => m.Contains(RoleNames.Dispatcher, StringComparison.Ordinal) && m.Contains("retired", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(6, trail.Count(m => m.Contains("Unit", StringComparison.Ordinal) && m.Contains("created", StringComparison.OrdinalIgnoreCase) && !m.Contains("set up from the defaults", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Whoever_sets_up_does_not_leave_out_a_role_they_hold_that_Admin_could_not_bring_back()
    {
        // Read from their own account: they will hold it in the new agency, where reinstating it would be a grant (R5, D37).
        var creator = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await GiveAsync(creator, RoleNames.Records);
        using var client = await host.SignedInAsync(creator);

        var defaults = await JsonAsync(await client.GetAsync("/api/v1/agencies/setup-defaults"));
        string? Kept(string key) => defaults.GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("role").GetString() == key).GetProperty("notRetired").GetString();
        Assert.StartsWith("You hold the ", Kept(RoleNames.Records), StringComparison.Ordinal);
        Assert.Null(Kept(RoleNames.RecordsSupervisor));

        var code = Code();
        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/agencies", new
        {
            name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago",
            roles = new object[] { new { role = RoleNames.Records, retire = true } },
        }), HttpStatusCode.BadRequest);
        Assert.Equal(["Roles[0].Retire"], problem.GetProperty("errors").EnumerateObject().Select(e => e.Name));
        Assert.False(await AgencyExistsAsync(code));
    }

    /// <summary>Gives the account more standing roles, which act in every agency it belongs to.</summary>
    private async Task GiveAsync(TestAccount account, params IEnumerable<string> roles)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByIdAsync(account.UserId.ToString());
        Assert.True((await users.AddToRolesAsync(user!, roles)).Succeeded);
    }

    [Fact]
    public async Task Setup_keeps_exactly_the_held_roles_the_new_agencys_own_Admin_could_not_bring_back()
    {
        // Both rules asked of the host, for every default role no setting names: setup's, of somebody who holds them all, and the Roles
        // page's, of an administrator who holds Admin alone, on roles a member of the agency holds (R5, D37).
        var roles = RoleNames.Agency.Except([RoleNames.Admin, RoleNames.Supervisor, RoleNames.Command]).ToList();
        object LeavingAllOut(string code) => new
        {
            name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago", roles = roles.Select(role => new { role, retire = true }),
        };

        var holder = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await GiveAsync(holder, roles);
        using var holding = await host.SignedInAsync(holder);
        var problem = await Problem.ReadAsync(await holding.PostAsync("/api/v1/agencies", LeavingAllOut(Code())), HttpStatusCode.BadRequest);
        var refused = problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToHashSet();
        var kept = roles.Where((_, i) => refused.Contains($"Roles[{i}].Retire")).ToList();
        Assert.Equal(refused.Count, kept.Count);

        // Whoever holds none of them may leave them all out. They are a member, so a role given to them later is held there, retired.
        var creator = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        Guid agencyId;
        using (var client = await host.SignedInAsync(creator))
            agencyId = (await JsonAsync(await client.PostAsync("/api/v1/agencies", LeavingAllOut(Code())), HttpStatusCode.Created))
                .GetProperty("agencyId").GetGuid();
        await GiveAsync(creator, roles);

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId));
        var versions = (await JsonAsync(await admin.GetAsync("/api/v1/roles?includeRetired=true"))).GetProperty("roles").EnumerateArray()
            .ToDictionary(r => r.GetProperty("name").GetString()!, r => r.GetProperty("version").GetInt64());
        List<string> notBroughtBack = [];
        foreach (var role in roles)
        {
            var answer = await admin.PostAsync($"/api/v1/roles/{role}/reinstate", new { expectedVersion = versions[role], confirmRestrictedAccess = true });
            if (answer.StatusCode == HttpStatusCode.Forbidden)
                notBroughtBack.Add(role);
            else
                await JsonAsync(answer);
        }
        Assert.Equal(notBroughtBack, kept);
        // Which they are today, as the specification lists them (1.3R, "As built (PR 9)").
        Assert.Equal(
            [
                RoleNames.Officer, RoleNames.Investigator, RoleNames.InvestigationsSupervisor, RoleNames.Dispatcher, RoleNames.Records,
                RoleNames.RecordsSupervisor, RoleNames.EvidenceTechnician, RoleNames.InternalAffairs, RoleNames.Auditor, RoleNames.CustodianOfRecords,
                RoleNames.RecordsManagementOfficer,
            ], kept);
    }

    [Fact]
    public async Task What_refuses_a_role_or_a_unit_is_a_400_under_its_entry_and_leaves_no_agency()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));

        async Task<string[]> RefusedAsync(object[]? roles, object?[]? units)
        {
            var code = Code();
            var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/agencies",
                new { name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago", roles, units }), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.False(await AgencyExistsAsync(code));
            return [.. problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order()];
        }

        Assert.Equal(["Roles[0].Retire", "Roles[1].Name", "Units[1].Name"], await RefusedAsync(
            [new { role = RoleNames.Admin, retire = true }, new { role = RoleNames.Officer, name = "Super" }],
            [new { name = "Patrol" }, new { name = "patrol", code = "P" }]));
        // The database's rule is asked once the request's own pass.
        Assert.Equal(["Roles[0].Retire"], await RefusedAsync([new { role = RoleNames.Command, retire = true }], null));
        Assert.Equal(["Roles[0].Role"], await RefusedAsync([new { role = "custom-abcdefghij12", name = "Reserve" }], null));
        Assert.Equal(["Units[0].Name"], await RefusedAsync(null, [null]));
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    public async Task An_agency_user_may_not_set_up_an_agency(string role)
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/agencies/setup-defaults")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/agencies", NewAgency(Code()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/agencies", WithAdministrator(Code(), Email()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsync($"/api/v1/agencies/{ApiTestHost.AgencyA}/apply-defaults")).StatusCode);
    }

    [Fact]
    public async Task A_refused_value_or_a_used_code_is_a_400_under_its_field()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));

        var refused = await Problem.ReadAsync(await client.PostAsync("/api/v1/agencies",
            new { name = "Bad", code = Code(), state = "TX", timeZoneId = "Mars/Olympus", timeDisplayFormat = "25h" }), HttpStatusCode.BadRequest);
        var errors = refused.GetProperty("errors");
        Assert.StartsWith("Time zone", errors.GetProperty(ConfigurationKeys.TimeZoneId)[0].GetString());
        Assert.StartsWith("Clock", errors.GetProperty(ConfigurationKeys.TimeDisplayFormat)[0].GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/v1/agencies", Body)).StatusCode);

        var code = Code();
        await JsonAsync(await client.PostAsync("/api/v1/agencies", NewAgency(code)), HttpStatusCode.Created);
        var duplicate = await Problem.ReadAsync(await client.PostAsync("/api/v1/agencies", NewAgency(code.ToLowerInvariant())), HttpStatusCode.BadRequest);
        Assert.Contains("already uses the code", duplicate.GetProperty("errors").GetProperty("Code")[0].GetString());
    }

    [Fact]
    public async Task An_agency_of_another_jurisdiction_is_not_found()
    {
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty, jurisdictionId: Guid.NewGuid()));
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        var agencyId = (await JsonAsync(await client.PostAsync("/api/v1/agencies", NewAgency(Code())), HttpStatusCode.Created))
            .GetProperty("agencyId").GetGuid();

        var problem = await Problem.ReadAsync(await elsewhere.PostAsync($"/api/v1/agencies/{agencyId}/apply-defaults"), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(problem));
    }

    [Fact]
    public async Task Setting_up_without_the_antiforgery_token_is_refused()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        var response = await client.SendAsync(HttpMethod.Post, "/api/v1/agencies", NewAgency(Code()), withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
    }
}

/// <summary>Setup over a host whose audit writer can refuse the row that restricted access given needs first (D27).</summary>
public sealed class AgencySetupAuditFailureTests(FailingRestrictedAccessAuditHost host) : IClassFixture<FailingRestrictedAccessAuditHost>
{
    [Fact]
    public async Task An_administrator_who_cannot_be_made_once_the_agency_exists_leaves_a_working_agency_that_says_so()
    {
        // Roadmap 1.5 PR 9: a records clerk sees juvenile records and the creator does not, so the role is given only with its row.
        var creator = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        using var client = await host.SignedInAsync(creator);
        var code = "F" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var email = $"first-{Guid.NewGuid():N}@api-tests.example";

        host.FailWarnings = true;
        JsonElement setUp;
        try
        {
            setUp = await JsonAsync(await client.PostAsync("/api/v1/agencies", new
            {
                name = $"Setup {code}", code, state = "TX", timeZoneId = "America/Chicago",
                administrator = new { firstName = "Dana", lastName = "Rivera", email, roles = new[] { RoleNames.Admin, RoleNames.Records } },
            }), HttpStatusCode.Created);
        }
        finally
        {
            host.FailWarnings = false;
        }

        Assert.Equal(JsonValueKind.Null, setUp.GetProperty("administrator").ValueKind);
        Assert.Equal(FirstAdministratorAccount.NotCreated, setUp.GetProperty("administratorNotCreated").GetString());
        var agencyId = setUp.GetProperty("agencyId").GetGuid();
        var rows = await host.AuditRowsOfAsync(creator.UserId);
        var row = Assert.Single(rows, r => r.EventType == FirstAdministratorAccount.AuditEvent);
        Assert.Equal((AuditCategories.Account, "Warning", agencyId, AuditSources.Api), (row.Category, row.Severity, row.AgencyId!.Value, row.Source));
        Assert.NotEqual(AuditOutcomes.Succeeded, row.Outcome);
        // Who asked and in which request (CJIS AU-3), as the row of the agency made by the same request says. The test host has no
        // client address: FirstAdministratorAccountTests holds the row to it.
        var request = Assert.Single(rows, r => r.ActionType == AccountActions.AgencyChanged);
        Assert.NotNull(request.SessionId);
        Assert.NotNull(request.CorrelationId);
        Assert.Equal((request.SessionId, request.CorrelationId), (row.SessionId, row.CorrelationId));
        Assert.DoesNotContain(email, row.Payload + row.Message, StringComparison.OrdinalIgnoreCase);

        // Nothing is left of the account, so the Users page can add them, as the answer says.
        await JsonAsync(await client.PostAsync("/api/v1/users", new
        {
            firstName = "Dana", lastName = "Rivera", email, primaryAgencyId = agencyId, roles = new[] { RoleNames.Admin }, agencyIds = Array.Empty<Guid>(),
        }), HttpStatusCode.Created);
    }
}
