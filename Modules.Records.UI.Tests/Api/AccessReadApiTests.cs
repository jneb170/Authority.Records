using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The access reads of roadmap 1.3 PR 7a over the real host: the agency's user directory (<c>GET /users/directory</c>,
/// <c>admin.users</c>), the permission catalogue (<c>GET /permissions</c>), a permission's holders
/// (<c>GET /permissions/{permission}/holders</c>) and a user's effective access (<c>GET /users/{id}/access</c>), the last three
/// <c>admin.roles</c>. Each test that counts users or changes the agency's modules uses an agency of its own, because the
/// tests of a class share one database; expected roles and scopes come from the default role set, which a new agency holds.
/// </summary>
public sealed class AccessReadApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    // Enums travel as numbers.
    private const int Unit = 0;
    private const int Member = 0;
    private const int Primary = 0;

    /// <summary>Today in the default agency zone, as the server computes "today" for an agency with no zone set.</summary>
    private static DateOnly Today => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")));

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd");

    private async Task<(Guid Agency, TestAccount Admin, ApiClient Client)> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agency);
        return (agency, admin, await host.SignedInAsync(admin));
    }

    private static async Task<Guid> CreateUnitAsync(ApiClient client, string name)
    {
        var body = await ApiRecords.JsonAsync(await client.PostAsync("/api/v1/units", new { name, kind = Unit }), HttpStatusCode.Created);
        return body.GetProperty("id").GetGuid();
    }

    private static async Task AssignAsync(ApiClient admin, Guid userId, Guid unitId)
        => await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/personnel/{userId}/assignments",
            new { unitId, position = Member, kind = Primary, startsOn = Date(Today) }), HttpStatusCode.Created);

    private static async Task LimitToUnitAsync(ApiClient admin, string module, Guid unitId)
        => await ApiRecords.JsonAsync(await admin.PutAsync($"/api/v1/modules/{module}/units",
            new { limited = true, unitIds = new[] { unitId }, expectedVersion = 0 }));

    private static async Task SwitchOffAsync(ApiClient admin, string module)
        => await ApiRecords.JsonAsync(await admin.PutAsync($"/api/v1/modules/{module}", new { enabled = false, expectedVersion = 0 }));

    private static IEnumerable<JsonElement> Items(JsonElement page) => page.GetProperty("items").EnumerateArray();

    private static JsonElement ByUser(IEnumerable<JsonElement> rows, Guid userId) => rows.Single(r => r.GetProperty("userId").GetGuid() == userId);

    private static JsonElement ByPermission(JsonElement access, string permission)
        => access.GetProperty("permissions").EnumerateArray().Single(p => p.GetProperty("permission").GetString() == permission);

    private static List<string?> Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()).ToList();

    [Fact]
    public async Task The_directory_lists_the_agencys_users_by_name_with_their_roles_home_agency_and_primary_unit()
    {
        var (agency, admin, client) = await NewAgencyAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var elsewhere = Guid.NewGuid();
        var visitingClerk = await host.CreateUserAsync(RoleNames.Records, elsewhere);
        await host.AddMembershipAsync(visitingClerk.UserId, agency);
        // A jurisdiction admin (roadmap 1.26): no home agency, a member of the agency they set up.
        var jurisdictionAdmin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(jurisdictionAdmin.UserId, agency);
        var otherAgencyUser = await host.CreateUserAsync(RoleNames.Officer, elsewhere);
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);
        var patrol = await CreateUnitAsync(client, $"Patrol {Guid.NewGuid():N}");
        await AssignAsync(client, officer.UserId, patrol);

        var page = await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/users/directory?pageSize=200"));

        var listed = Items(page).ToList();
        var expected = new[] { admin, officer, visitingClerk, jurisdictionAdmin };
        Assert.Equal(expected.Length, page.GetProperty("totalCount").GetInt32());
        // By name, then id: the two administrators share a name.
        Assert.Equal(
            expected.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.UserId).Select(a => a.UserId),
            listed.Select(u => u.GetProperty("userId").GetGuid()));
        Assert.DoesNotContain(listed, u => u.GetProperty("userId").GetGuid() == otherAgencyUser.UserId);
        Assert.DoesNotContain(listed, u => u.GetProperty("userId").GetGuid() == visitor.UserId);

        var officerRow = ByUser(listed, officer.UserId);
        Assert.Equal("Officer Tester", officerRow.GetProperty("displayName").GetString());
        Assert.Equal(officer.Email, officerRow.GetProperty("email").GetString());
        Assert.True(officerRow.GetProperty("isActive").GetBoolean());
        Assert.True(officerRow.GetProperty("hasHomeAgency").GetBoolean());
        Assert.Equal([RoleNames.Officer], Strings(officerRow.GetProperty("roles")));
        Assert.Equal(patrol, officerRow.GetProperty("primaryUnitId").GetGuid());
        Assert.StartsWith("Patrol ", officerRow.GetProperty("primaryUnitName").GetString());
        Assert.Equal(JsonValueKind.Null, ByUser(listed, admin.UserId).GetProperty("primaryUnitId").ValueKind);
        Assert.True(ByUser(listed, visitingClerk.UserId).GetProperty("hasHomeAgency").GetBoolean());
        Assert.False(ByUser(listed, jurisdictionAdmin.UserId).GetProperty("hasHomeAgency").GetBoolean());

        // A page at a time, in the same order; a page past the last is the last.
        var second = await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/users/directory?page=2&pageSize=1"));
        Assert.Equal(listed[1].GetProperty("userId").GetGuid(), Assert.Single(Items(second)).GetProperty("userId").GetGuid());
        var past = await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/users/directory?page=99&pageSize=3"));
        Assert.Equal(2, past.GetProperty("pageNumber").GetInt32());
        Assert.Equal(listed[3].GetProperty("userId").GetGuid(), Assert.Single(Items(past)).GetProperty("userId").GetGuid());
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await client.GetAsync("/api/v1/users/directory?pageSize=500"), HttpStatusCode.BadRequest)));

        // The administrative read names every user it showed.
        var row = (await host.AuditRowsOfAsync(admin.UserId))
            .First(r => r.RequestName == "GetAgencyUsersQuery" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal(AuditCategories.Of(AuditKind.Admin), row.Category);
        Assert.Equal(expected.Length, row.SubjectCount);
        var named = (await host.AuditSubjectsAsync(row.Id)).Select(s => (s.RecordType, s.RecordId!.Value)).ToList();
        Assert.Equal(expected.Select(a => (AuditSubjects.User, a.UserId)).OrderBy(n => n.UserId), named.OrderBy(n => n.Value));
    }

    [Fact]
    public async Task The_catalogue_lists_every_agency_permission_with_its_module_scopes_and_requirements()
    {
        var (_, _, client) = await NewAgencyAsync();

        var catalogue = (await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/permissions"))).EnumerateArray().ToList();

        Assert.Equal(Permissions.Agency, catalogue.Select(p => p.GetProperty("permission").GetString()));
        foreach (var entry in catalogue)
        {
            var permission = entry.GetProperty("permission").GetString()!;
            var module = ModuleCatalog.ForPermission(permission)!;
            Assert.Equal(module.Key, entry.GetProperty("module").GetString());
            Assert.Equal(module.Name, entry.GetProperty("moduleName").GetString());
            Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("description").GetString()));
            Assert.Equal(PermissionScopes.AllowedFor(permission).Select(PermissionScopes.NameOf), Strings(entry.GetProperty("scopes")));
            Assert.Equal(PermissionScopes.TakesNarrowerScope(permission), entry.GetProperty("scopable").GetBoolean());
            Assert.Equal(PermissionCatalog.Requires(permission).Order(StringComparer.Ordinal), Strings(entry.GetProperty("requires")));
            Assert.Equal(RolePermissions.RestrictedAccess.Contains(permission), entry.GetProperty("restrictedAccess").GetBoolean());
            Assert.Equal(RolePermissions.HeldOnlyBy.GetValueOrDefault(permission), entry.GetProperty("heldOnlyBy").GetString());
        }
        Assert.Contains(catalogue, p => p.GetProperty("heldOnlyBy").GetString() == RoleNames.CustodianOfRecords);
        var incidentWrite = catalogue.Single(p => p.GetProperty("permission").GetString() == Permissions.IncidentWrite);
        Assert.Equal([Permissions.IncidentRead], Strings(incidentWrite.GetProperty("requires")));
        Assert.True(incidentWrite.GetProperty("scopable").GetBoolean());
        Assert.True(catalogue.Single(p => p.GetProperty("permission").GetString() == Permissions.RestrictedJuvenile)
            .GetProperty("restrictedAccess").GetBoolean());
    }

    [Fact]
    public async Task Holders_are_the_roles_and_users_that_hold_a_permission_with_whether_it_reaches_each_today()
    {
        var (agency, admin, client) = await NewAgencyAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency);
        var auditor = await host.CreateUserAsync(RoleNames.Auditor, agency);

        var holders = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.IncidentRead}/holders?pageSize=200"));

        Assert.Equal(Permissions.IncidentRead, holders.GetProperty("permission").GetString());
        Assert.Equal(ModuleCatalog.Incidents, holders.GetProperty("module").GetString());
        Assert.True(holders.GetProperty("moduleEnabled").GetBoolean());
        Assert.False(holders.GetProperty("limitedToUnits").GetBoolean());
        Assert.False(holders.GetProperty("scopesByUnit").GetBoolean());
        // A new agency holds the default role set: the roles that hold it by default, at their default scope.
        var expectedRoles = RoleNames.Agency.Where(r => RolePermissions.For(r).Contains(Permissions.IncidentRead)).ToList();
        Assert.NotEmpty(expectedRoles);
        Assert.Equal(expectedRoles, holders.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("role").GetString()));
        Assert.All(holders.GetProperty("roles").EnumerateArray(), r => Assert.Equal(
            PermissionScopes.NameOf(RolePermissions.ScopeFor(r.GetProperty("role").GetString()!, Permissions.IncidentRead)),
            r.GetProperty("scope").GetString()));

        var users = holders.GetProperty("users");
        var holding = new[] { (admin, RoleNames.Admin), (officer, RoleNames.Officer), (clerk, RoleNames.Records), (auditor, RoleNames.Auditor) }
            .Where(a => expectedRoles.Contains(a.Item2))
            .Select(a => a.Item1)
            .ToList();
        Assert.Equal(holding.Count, users.GetProperty("totalCount").GetInt32());
        Assert.Equal(holding.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.UserId).Select(a => a.UserId),
            Items(users).Select(u => u.GetProperty("userId").GetGuid()));
        var officerRow = ByUser(Items(users), officer.UserId);
        var officerScope = PermissionScopes.NameOf(RolePermissions.ScopeFor(RoleNames.Officer, Permissions.IncidentRead));
        Assert.Equal(officerScope, officerRow.GetProperty("scope").GetString());
        Assert.True(officerRow.GetProperty("inEffect").GetBoolean());
        Assert.Equal(JsonValueKind.Null, officerRow.GetProperty("notInEffect").ValueKind);
        var source = Assert.Single(officerRow.GetProperty("fromRoles").EnumerateArray());
        Assert.Equal(RoleNames.Officer, source.GetProperty("role").GetString());
        Assert.Equal(officerScope, source.GetProperty("scope").GetString());

        // Switching the module off takes it from everyone, who still hold it by role.
        await SwitchOffAsync(client, ModuleCatalog.Incidents);
        var off = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.IncidentRead}/holders?pageSize=200"));
        Assert.False(off.GetProperty("moduleEnabled").GetBoolean());
        Assert.Equal(holding.Count, off.GetProperty("users").GetProperty("totalCount").GetInt32());
        Assert.All(Items(off.GetProperty("users")), u =>
        {
            Assert.False(u.GetProperty("inEffect").GetBoolean());
            Assert.Equal(JsonValueKind.Null, u.GetProperty("effectiveScope").ValueKind);
            Assert.Equal("module-switched-off", u.GetProperty("notInEffect").GetString());
        });

        // So is a module that needs it (Cases needs Incidents).
        var cases = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.CaseRead}/holders?pageSize=200"));
        Assert.False(cases.GetProperty("moduleEnabled").GetBoolean());
        Assert.All(Items(cases.GetProperty("users")), u => Assert.Equal("module-switched-off", u.GetProperty("notInEffect").GetString()));

        // A module limited to a unit reaches only the users assigned to it today.
        var squad = await CreateUnitAsync(client, $"Squad {Guid.NewGuid():N}");
        await AssignAsync(client, officer.UserId, squad);
        await LimitToUnitAsync(client, ModuleCatalog.Citations, squad);
        var limited = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.CitationRead}/holders?pageSize=200"));
        Assert.True(limited.GetProperty("limitedToUnits").GetBoolean());
        Assert.True(ByUser(Items(limited.GetProperty("users")), officer.UserId).GetProperty("inEffect").GetBoolean());
        var clerkRow = ByUser(Items(limited.GetProperty("users")), clerk.UserId);
        Assert.False(clerkRow.GetProperty("inEffect").GetBoolean());
        Assert.Equal("module-limited-to-units", clerkRow.GetProperty("notInEffect").GetString());

        // A page at a time.
        var first = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.CitationRead}/holders?pageSize=1"));
        Assert.Single(Items(first.GetProperty("users")));
        Assert.Equal(1, first.GetProperty("users").GetProperty("pageSize").GetInt32());

        // Only a permission an agency's roles hold: a Super power, or no permission at all, is a 400.
        foreach (var unknown in new[] { Permissions.SuperJurisdictions, "incident.everything" })
            Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
                await client.GetAsync($"/api/v1/permissions/{unknown}/holders"), HttpStatusCode.BadRequest)));

        var row = (await host.AuditRowsOfAsync(admin.UserId))
            .First(r => r.RequestName == "GetPermissionHoldersQuery" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal(holding.Count, row.SubjectCount);
        // The row keeps which permission's holders were read (an Admin query keeps its criteria).
        Assert.Contains(Permissions.IncidentRead, row.Payload);
    }

    [Fact]
    public async Task Effective_access_gives_each_permission_its_roles_scope_units_and_why_it_does_not_reach()
    {
        var (agency, _, client) = await NewAgencyAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var squad = await CreateUnitAsync(client, $"Squad {Guid.NewGuid():N}");
        await AssignAsync(client, officer.UserId, squad);
        await LimitToUnitAsync(client, ModuleCatalog.Citations, squad);
        await SwitchOffAsync(client, ModuleCatalog.Arrests);

        var access = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/users/{officer.UserId}/access"));

        Assert.Equal(officer.UserId, access.GetProperty("userId").GetGuid());
        Assert.Equal("Officer Tester", access.GetProperty("displayName").GetString());
        Assert.True(access.GetProperty("hasHomeAgency").GetBoolean());
        Assert.Equal([RoleNames.Officer], Strings(access.GetProperty("roles")));
        Assert.False(access.GetProperty("scopesByUnit").GetBoolean());
        var unit = Assert.Single(access.GetProperty("units").EnumerateArray());
        Assert.Equal(squad, unit.GetProperty("unitId").GetGuid());
        Assert.True(unit.GetProperty("isPrimary").GetBoolean());
        Assert.False(unit.GetProperty("supervises").GetBoolean());
        Assert.Empty(access.GetProperty("jurisdictionPowers").EnumerateArray());

        // Every permission the Officer role holds by default, in catalogue order, whether it reaches them or not.
        Assert.Equal(Permissions.Agency.Where(RolePermissions.For(RoleNames.Officer).Contains),
            access.GetProperty("permissions").EnumerateArray().Select(p => p.GetProperty("permission").GetString()));

        var incidentRead = ByPermission(access, Permissions.IncidentRead);
        var scope = RolePermissions.ScopeFor(RoleNames.Officer, Permissions.IncidentRead);
        Assert.Equal(PermissionScopes.NameOf(scope), incidentRead.GetProperty("scope").GetString());
        Assert.True(incidentRead.GetProperty("inEffect").GetBoolean());
        // Unit and division reach the whole agency while its OrganizationScope is AgencyWide (D8).
        var effective = scope is PermissionScope.Unit or PermissionScope.Division ? PermissionScope.Agency : scope;
        Assert.Equal(PermissionScopes.NameOf(effective), incidentRead.GetProperty("effectiveScope").GetString());
        Assert.Equal(ModuleCatalog.Incidents, incidentRead.GetProperty("module").GetString());
        Assert.Empty(incidentRead.GetProperty("throughUnits").EnumerateArray());
        Assert.Equal(RoleNames.Officer, Assert.Single(incidentRead.GetProperty("fromRoles").EnumerateArray()).GetProperty("role").GetString());

        var citationRead = ByPermission(access, Permissions.CitationRead);
        Assert.True(citationRead.GetProperty("inEffect").GetBoolean());
        Assert.Equal(squad, Assert.Single(citationRead.GetProperty("throughUnits").EnumerateArray()).GetGuid());

        var arrestRead = ByPermission(access, Permissions.ArrestRead);
        Assert.False(arrestRead.GetProperty("inEffect").GetBoolean());
        Assert.Equal(JsonValueKind.Null, arrestRead.GetProperty("effectiveScope").ValueKind);
        Assert.Equal("module-switched-off", arrestRead.GetProperty("notInEffect").GetString());
        Assert.Contains(ModuleCatalog.Find(ModuleCatalog.Arrests)!.Name, arrestRead.GetProperty("note").GetString());

        // A clerk assigned to no unit: the limited module does not reach them, though their role holds it.
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency);
        var clerkAccess = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/users/{clerk.UserId}/access"));
        var clerkCitations = ByPermission(clerkAccess, Permissions.CitationRead);
        Assert.False(clerkCitations.GetProperty("inEffect").GetBoolean());
        Assert.Equal("module-limited-to-units", clerkCitations.GetProperty("notInEffect").GetString());
        Assert.Empty(clerkAccess.GetProperty("units").EnumerateArray());
    }

    [Fact]
    public async Task A_role_held_for_dates_is_read_with_its_days_and_one_to_come_gives_nothing_before_them()
    {
        // Roadmap 1.3R PR 5b over the reads of 1.3 PR 7a: a clerk until next week, and a supervisor from the week after.
        var (agency, _, client) = await NewAgencyAsync();
        var today = await host.AgencyTodayAsync(agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        await GiveAsync(RoleNames.Records, today, today.AddDays(6));
        await GiveAsync(RoleNames.Supervisor, today.AddDays(14), null);
        (string?, string?, string?)[] held =
            [(RoleNames.Officer, null, null), (RoleNames.Records, Date(today), Date(today.AddDays(6))), (RoleNames.Supervisor, Date(today.AddDays(14)), null)];

        var row = ByUser(Items(await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/users/directory?pageSize=200"))), officer.UserId);
        Assert.Equal([RoleNames.Officer, RoleNames.Records], Strings(row.GetProperty("roles")).Order());
        Assert.Equal(held, Days(row.GetProperty("heldRoles")).Order());

        var access = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/users/{officer.UserId}/access"));
        Assert.Equal([RoleNames.Officer, RoleNames.Records], Strings(access.GetProperty("roles")).Order());
        Assert.Equal(held, Days(access.GetProperty("heldRoles")).Order());
        // The clerk's until its last day; the supervisor's too from the day it starts.
        var pseudonym = ByPermission(access, Permissions.RecordsPseudonym);
        Assert.True(pseudonym.GetProperty("inEffect").GetBoolean());
        Assert.Equal([held[1]], Days(pseudonym.GetProperty("fromRoles")));
        Assert.Equal([held[2]], Days(pseudonym.GetProperty("laterRoles")));
        // The supervisor's alone: listed, and not in effect until then, as the check answers.
        var approve = ByPermission(access, Permissions.IncidentApprove);
        Assert.Equal((false, "not-started"), (approve.GetProperty("inEffect").GetBoolean(), approve.GetProperty("notInEffect").GetString()));
        Assert.Contains(Date(today.AddDays(14)), approve.GetProperty("note").GetString());
        Assert.Empty(Days(approve.GetProperty("fromRoles")));
        Assert.Equal([held[2]], Days(approve.GetProperty("laterRoles")));

        var holders = (await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.IncidentApprove}/holders?pageSize=200"))).GetProperty("users");
        var holder = ByUser(Items(holders), officer.UserId);
        Assert.Equal((false, "not-started"), (holder.GetProperty("inEffect").GetBoolean(), holder.GetProperty("notInEffect").GetString()));
        Assert.Equal([held[2]], Days(holder.GetProperty("laterRoles")));

        async Task GiveAsync(string role, DateOnly from, DateOnly? to) => await ApiRecords.JsonAsync(await client.PostAsync(
            $"/api/v1/personnel/{officer.UserId}/roles", new { role, startsOn = from, endsOn = to, confirmRestrictedAccess = true }), HttpStatusCode.Created);

        static List<(string?, string?, string?)> Days(JsonElement roles) =>
            [.. roles.EnumerateArray().Select(r => (r.GetProperty("role").GetString(), r.GetProperty("startsOn").GetString(), r.GetProperty("endsOn").GetString()))];
    }

    [Fact]
    public async Task A_unit_limit_on_a_module_the_permissions_module_needs_keeps_it_from_a_user_outside_the_unit()
    {
        // Cases needs Incidents: limiting Incidents to a unit limits every Cases permission to it, as the check does.
        var (agency, _, client) = await NewAgencyAsync();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency);
        Assert.Contains(Permissions.CaseRead, RolePermissions.For(RoleNames.Officer));
        Assert.Contains(Permissions.CaseRead, RolePermissions.For(RoleNames.Records));
        var squad = await CreateUnitAsync(client, $"Squad {Guid.NewGuid():N}");
        await AssignAsync(client, officer.UserId, squad);
        await LimitToUnitAsync(client, ModuleCatalog.Incidents, squad);

        var holders = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.CaseRead}/holders?pageSize=200"));
        Assert.True(holders.GetProperty("limitedToUnits").GetBoolean());
        Assert.True(ByUser(Items(holders.GetProperty("users")), officer.UserId).GetProperty("inEffect").GetBoolean());
        Assert.Equal("module-limited-to-units",
            ByUser(Items(holders.GetProperty("users")), clerk.UserId).GetProperty("notInEffect").GetString());

        var officerCases = ByPermission(await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/users/{officer.UserId}/access")), Permissions.CaseRead);
        Assert.True(officerCases.GetProperty("inEffect").GetBoolean());
        Assert.Equal(squad, Assert.Single(officerCases.GetProperty("throughUnits").EnumerateArray()).GetGuid());

        var clerkCases = ByPermission(await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/users/{clerk.UserId}/access")), Permissions.CaseRead);
        Assert.False(clerkCases.GetProperty("inEffect").GetBoolean());
        Assert.Equal("module-limited-to-units", clerkCases.GetProperty("notInEffect").GetString());
        Assert.Equal("Cases needs Incidents, which is limited to units the user is not assigned to today.", clerkCases.GetProperty("note").GetString());
    }

    [Fact]
    public async Task A_jurisdiction_admin_in_the_agency_has_their_jurisdiction_power_listed()
    {
        var (agency, _, client) = await NewAgencyAsync();
        var jurisdictionAdmin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(jurisdictionAdmin.UserId, agency);

        var access = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/users/{jurisdictionAdmin.UserId}/access"));

        Assert.False(access.GetProperty("hasHomeAgency").GetBoolean());
        Assert.Equal([Permissions.AgencySetUp, Permissions.JurisdictionSettings], Strings(access.GetProperty("jurisdictionPowers")));
        // The agency's Admin role gives them what it gives the agency's own administrators.
        Assert.True(ByPermission(access, Permissions.AdminUsers).GetProperty("inEffect").GetBoolean());
    }

    [Fact]
    public async Task Another_agencys_user_a_demo_visitor_and_a_missing_user_are_one_404()
    {
        var (agency, _, client) = await NewAgencyAsync();
        var elsewhere = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);
        // A member from another jurisdiction (a membership only a Super user can give) cannot work in the agency.
        var foreign = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        await host.AddMembershipAsync(foreign.UserId, agency);

        var directory = await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/users/directory?pageSize=200"));
        Assert.DoesNotContain(Items(directory), u => u.GetProperty("userId").GetGuid() == foreign.UserId);
        var holders = await ApiRecords.JsonAsync(await client.GetAsync($"/api/v1/permissions/{Permissions.IncidentRead}/holders?pageSize=200"));
        Assert.DoesNotContain(Items(holders.GetProperty("users")), u => u.GetProperty("userId").GetGuid() == foreign.UserId);

        foreach (var id in new[] { elsewhere.UserId, visitor.UserId, foreign.UserId, Guid.NewGuid() })
        {
            var response = await client.GetAsync($"/api/v1/users/{id}/access");
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
            Assert.DoesNotContain("Officer", body);
            Assert.DoesNotContain("@api-tests.example", body);
        }
    }

    [Fact]
    public async Task Each_read_needs_its_permission_and_a_user_without_a_name_is_not_shown_by_their_email_without_admin_users()
    {
        var agency = Guid.NewGuid();
        // Records holds admin.roles but not admin.users; Dispatcher admin.users but not admin.roles.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records,
            [.. RolePermissions.For(RoleNames.Records), Permissions.AdminRoles]);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher,
            [.. RolePermissions.For(RoleNames.Dispatcher), Permissions.AdminUsers]);
        var roleEditor = await host.CreateUserAsync(RoleNames.Records, agency);
        var userAdmin = await host.CreateUserAsync(RoleNames.Dispatcher, agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var nameless = await host.CreateUserAsync(RoleNames.Officer, agency);
        await host.ClearUserNamesAsync(nameless.UserId);

        using (var client = await host.SignedInAsync(roleEditor))
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
                await client.GetAsync("/api/v1/users/directory"), HttpStatusCode.Forbidden)));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/permissions")).StatusCode);

            var holders = await client.GetAsync($"/api/v1/permissions/{Permissions.IncidentWrite}/holders?pageSize=200");
            var holdersBody = await holders.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, holders.StatusCode);
            var namelessRow = ByUser(Items(JsonDocument.Parse(holdersBody).RootElement.GetProperty("users")), nameless.UserId);
            Assert.Equal("User without a name", namelessRow.GetProperty("displayName").GetString());
            Assert.DoesNotContain(nameless.Email, holdersBody);

            var access = await client.GetAsync($"/api/v1/users/{nameless.UserId}/access");
            var accessBody = await access.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, access.StatusCode);
            Assert.Equal("User without a name", JsonDocument.Parse(accessBody).RootElement.GetProperty("displayName").GetString());
            Assert.DoesNotContain(nameless.Email, accessBody);
        }

        using (var client = await host.SignedInAsync(userAdmin))
        {
            var directory = await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/users/directory?pageSize=200"));
            Assert.Equal(nameless.Email, ByUser(Items(directory), nameless.UserId).GetProperty("displayName").GetString());
            foreach (var path in new[]
                     {
                         "/api/v1/permissions", $"/api/v1/permissions/{Permissions.IncidentRead}/holders",
                         $"/api/v1/users/{officer.UserId}/access",
                     })
                Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync(path), HttpStatusCode.Forbidden)));
        }

        using (var client = await host.SignedInAsync(officer))
            foreach (var path in new[]
                     {
                         "/api/v1/users/directory", "/api/v1/permissions", $"/api/v1/permissions/{Permissions.IncidentRead}/holders",
                         $"/api/v1/users/{officer.UserId}/access",
                     })
                Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync(path), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task Unauthenticated_gets_401()
    {
        using var client = host.NewClient();
        foreach (var path in new[]
                 {
                     "/api/v1/users/directory", "/api/v1/permissions", $"/api/v1/permissions/{Permissions.IncidentRead}/holders",
                     $"/api/v1/users/{Guid.NewGuid()}/access",
                 })
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(await client.GetAsync(path), HttpStatusCode.Unauthorized)));
    }

    [Fact]
    public async Task The_routes_are_in_the_OpenAPI_document()
    {
        var (_, _, client) = await NewAgencyAsync();
        var paths = (await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var path in new[] { "/api/v1/users/directory", "/api/v1/users/{id}/access", "/api/v1/permissions", "/api/v1/permissions/{permission}/holders" })
            Assert.True(paths.GetProperty(path).TryGetProperty("get", out _), path);
    }
}
