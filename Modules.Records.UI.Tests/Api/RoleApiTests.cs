using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Api;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The agency's roles with the scope of each grant through the HTTP API (roadmap 1.3, PR 5): an administrator lists them,
/// narrows a read to a scope, and resets a role; nobody grants what they do not hold or wider than they hold it (D37); a
/// scope is accepted only where it is enforced; and a read narrowed to own scope holds over <c>/api/v1</c>. Each test puts
/// the roles it changed back to their defaults, since the tests of this class share one database.
/// </summary>
public sealed class RoleApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static async Task<JsonElement> RoleAsync(ApiClient client, string role, bool includeRetired = false)
    {
        var roles = await ApiRecords.JsonAsync(await client.GetAsync(includeRetired ? "/api/v1/roles?includeRetired=true" : "/api/v1/roles"));
        return roles.GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("name").GetString() == role);
    }

    private static string ScopeOf(JsonElement role, string permission)
        => role.GetProperty("grants").EnumerateArray().Single(g => g.GetProperty("permission").GetString() == permission)
            .GetProperty("scope").GetString()!;

    /// <summary>The role's grants as the API lists them, with <paramref name="changes"/> applied (a null scope removes it).</summary>
    private static object[] GrantsWith(JsonElement role, params (string Permission, string? Scope)[] changes)
    {
        var grants = role.GetProperty("grants").EnumerateArray()
            .ToDictionary(g => g.GetProperty("permission").GetString()!, g => g.GetProperty("scope").GetString());
        foreach (var (permission, scope) in changes)
        {
            if (scope is null)
                grants.Remove(permission);
            else
                grants[permission] = scope;
        }
        return grants.Select(g => (object)new { permission = g.Key, scope = g.Value }).ToArray();
    }

    private static async Task<HttpResponseMessage> PutGrantsAsync(ApiClient client, string role, object[] grants, long version)
        => await client.PutAsync($"/api/v1/roles/{role}/grants", new { grants, expectedVersion = version });

    private static async Task ResetAsync(ApiClient client, string role)
    {
        var version = (await RoleAsync(client, role)).GetProperty("version").GetInt64();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/roles/{role}/reset", new { expectedVersion = version })).StatusCode);
    }

    [Fact]
    public async Task An_administrator_lists_the_roles_with_every_grant_agency_wide_and_the_scopes_each_permission_takes()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var roles = await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/roles"));

        Assert.Equal(RoleNames.Agency, roles.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("name").GetString()));
        Assert.Equal(RoleNames.Agency.Select(RoleNames.DisplayName),
            roles.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("displayName").GetString()));
        // The test agency had data before the default role set (1.3 PR 6, D26): its eight older roles are kept on their legacy
        // basis, shown as changed, with every grant it held then agency-wide, as every role stored before scopes is (D24). A
        // permission added to its default since (the Officer's evidence.read@own, roadmap 1.11) comes at the default's scope.
        foreach (var role in roles.GetProperty("roles").EnumerateArray()
                     .Where(r => RoleNames.BeforeDefaultRoleSet.Contains(r.GetProperty("name").GetString()!)))
        {
            Assert.Equal("Legacy", role.GetProperty("basis").GetString());
            Assert.True(role.GetProperty("isCustomized").GetBoolean());
            var name = role.GetProperty("name").GetString()!;
            Assert.All(role.GetProperty("grants").EnumerateArray(), g =>
            {
                var permission = g.GetProperty("permission").GetString()!;
                var expected = RolePermissions.Legacy(name).Contains(permission)
                    ? PermissionScope.Agency
                    : RolePermissions.ScopeFor(name, permission);
                Assert.Equal(PermissionScopes.NameOf(expected), g.GetProperty("scope").GetString());
            });
        }
        Assert.Contains(roles.GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("name").GetString() == RoleNames.Officer)
            .GetProperty("grants").EnumerateArray(), g =>
            g.GetProperty("permission").GetString() == Permissions.EvidenceRead && g.GetProperty("scope").GetString() == "own");
        // The roles PR 6 added follow their defaults, scopes included.
        var internalAffairs = roles.GetProperty("roles").EnumerateArray().Single(r => r.GetProperty("name").GetString() == RoleNames.InternalAffairs);
        Assert.Equal(JsonValueKind.Null, internalAffairs.GetProperty("basis").ValueKind);
        Assert.False(internalAffairs.GetProperty("isCustomized").GetBoolean());
        Assert.Contains(internalAffairs.GetProperty("grants").EnumerateArray(), g =>
            g.GetProperty("permission").GetString() == Permissions.IncidentWrite && g.GetProperty("scope").GetString() == "own");
        var scopes = roles.GetProperty("scopes").EnumerateArray()
            .ToDictionary(s => s.GetProperty("permission").GetString()!, s => s.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()).ToList());
        Assert.Equal(["own", "assigned", "unit", "division", "agency"], scopes[Permissions.IncidentRead]);
        // Since PR 5's third part every command on a record checks its permission's scope against the record.
        Assert.Equal(["own", "assigned", "unit", "division", "agency"], scopes[Permissions.IncidentWrite]);
        Assert.Equal(["agency"], scopes[Permissions.RecordsRead]);
        Assert.Equal(["unit", "division", "agency"], scopes[Permissions.RecordsRoute]);
        Assert.Equal(["agency"], scopes[Permissions.NameRead]);
        // Restricted access at unit or division scope (PR 5, second part); own and assigned would add nothing to a part in a record.
        Assert.Equal(["unit", "division", "agency"], scopes[Permissions.RestrictedJuvenile]);
        Assert.Equal(["unit", "division", "agency"], scopes[Permissions.RestrictedInternal]);
        Assert.Equal(["unit", "division", "agency"], scopes[Permissions.RecordRestrict]);
        Assert.Equal(["agency"], scopes[Permissions.RestrictedNondisclosure]);
    }

    [Fact]
    public async Task A_new_agency_lists_the_default_role_set_with_its_scopes()
    {
        // Roadmap 1.3 PR 6: an agency with no stored roles holds the new defaults.
        var admin = await host.CreateUserAsync(RoleNames.Admin, ApiTestHost.NewAgency);
        using var client = await host.SignedInAsync(admin);

        var roles = (await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray().ToList();

        Assert.All(roles, r => Assert.False(r.GetProperty("isCustomized").GetBoolean()));
        Assert.All(roles, r => Assert.Equal(JsonValueKind.Null, r.GetProperty("basis").ValueKind));
        var officer = roles.Single(r => r.GetProperty("name").GetString() == RoleNames.Officer);
        Assert.Contains(officer.GetProperty("grants").EnumerateArray(), g =>
            g.GetProperty("permission").GetString() == Permissions.IncidentWrite && g.GetProperty("scope").GetString() == "own");
        var dispatcher = roles.Single(r => r.GetProperty("name").GetString() == RoleNames.Dispatcher);
        Assert.DoesNotContain(dispatcher.GetProperty("permissions").EnumerateArray(), p => p.GetString() == Permissions.IncidentRead);
    }

    [Fact]
    public async Task Only_a_holder_of_admin_roles_lists_or_changes_roles()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        await Problem.ReadAsync(await client.GetAsync("/api/v1/roles"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await PutGrantsAsync(client, RoleNames.Officer, [], 0), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await client.PostAsync($"/api/v1/roles/{RoleNames.Officer}/reset", new { expectedVersion = 0 }), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_read_narrowed_to_a_scope_is_listed_kept_by_the_roles_page_and_reset_to_agency()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var officer = await RoleAsync(client, RoleNames.Officer);

        try
        {
            var response = await PutGrantsAsync(client, RoleNames.Officer,
                GrantsWith(officer, (Permissions.IncidentRead, "unit"), (Permissions.CaseRead, "assigned")),
                officer.GetProperty("version").GetInt64());
            var version = (await ApiRecords.JsonAsync(response)).GetProperty("version").GetInt64();
            Assert.True(version > 0);

            officer = await RoleAsync(client, RoleNames.Officer);
            Assert.Equal("unit", ScopeOf(officer, Permissions.IncidentRead));
            Assert.Equal("assigned", ScopeOf(officer, Permissions.CaseRead));
            Assert.Equal("agency", ScopeOf(officer, Permissions.ArrestRead));
            Assert.True(officer.GetProperty("isCustomized").GetBoolean());

            // The Roles page chooses permissions without scopes: saving it keeps each scope a permission already has.
            await host.SendAsAsync(admin, new Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions.SetAgencyRolePermissionsCommand(
                RoleNames.Officer,
                officer.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).Where(p => p != Permissions.CitationWrite).ToList(),
                version));
            officer = await RoleAsync(client, RoleNames.Officer);
            Assert.Equal("unit", ScopeOf(officer, Permissions.IncidentRead));
            Assert.Equal("assigned", ScopeOf(officer, Permissions.CaseRead));
            Assert.DoesNotContain(officer.GetProperty("permissions").EnumerateArray(), p => p.GetString() == Permissions.CitationWrite);

            // Even choosing exactly the default permissions there keeps the scopes: only "Use the Default" (the reset) puts them back.
            await host.SendAsAsync(admin, new Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions.SetAgencyRolePermissionsCommand(
                RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer)], officer.GetProperty("version").GetInt64()));
            officer = await RoleAsync(client, RoleNames.Officer);
            Assert.True(officer.GetProperty("isCustomized").GetBoolean());
            Assert.Equal("unit", ScopeOf(officer, Permissions.IncidentRead));
            Assert.Contains(officer.GetProperty("permissions").EnumerateArray(), p => p.GetString() == Permissions.CitationWrite);
        }
        finally
        {
            await ResetAsync(client, RoleNames.Officer);
        }

        officer = await RoleAsync(client, RoleNames.Officer);
        Assert.False(officer.GetProperty("isCustomized").GetBoolean());
        Assert.Equal("agency", ScopeOf(officer, Permissions.IncidentRead));
    }

    [Theory]
    [InlineData(Permissions.RecordsRead, "unit")]
    [InlineData(Permissions.RecordsRoute, "own")]
    [InlineData(Permissions.NameRead, "own")]
    [InlineData(Permissions.IncidentRead, "nearby")]
    public async Task A_scope_a_permission_does_not_take_is_refused(string permission, string scope)
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var officer = await RoleAsync(client, RoleNames.Officer);

        var refused = await Problem.ReadAsync(
            await PutGrantsAsync(client, RoleNames.Officer, GrantsWith(officer, (permission, scope)), officer.GetProperty("version").GetInt64()),
            HttpStatusCode.BadRequest);

        Assert.Contains(scope == "nearby" ? "is not a scope" : permission, refused.ToString());
        Assert.Equal(officer.GetProperty("version").GetInt64(), (await RoleAsync(client, RoleNames.Officer)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task A_null_grant_is_refused_as_invalid()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var officer = await RoleAsync(client, RoleNames.Officer);

        await Problem.ReadAsync(
            await PutGrantsAsync(client, RoleNames.Officer, GrantsWith(officer).Append(null!).ToArray(), officer.GetProperty("version").GetInt64()),
            HttpStatusCode.BadRequest);
        Assert.Equal(officer.GetProperty("version").GetInt64(), (await RoleAsync(client, RoleNames.Officer)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task Nobody_grants_a_permission_they_do_not_hold_nor_wider_than_they_hold_it()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var officer = await RoleAsync(client, RoleNames.Officer);

        try
        {
            // The administrator holds no restricted-access permission (D27): they cannot give one.
            var notHeld = await Problem.ReadAsync(
                await PutGrantsAsync(client, RoleNames.Officer, GrantsWith(officer, (Permissions.RestrictedJuvenile, "agency")),
                    officer.GetProperty("version").GetInt64()),
                HttpStatusCode.Forbidden);
            Assert.Contains(Permissions.RestrictedJuvenile, notHeld.GetProperty("detail").GetString());

            // Narrowing is always allowed.
            var narrowed = await ApiRecords.JsonAsync(await PutGrantsAsync(client, RoleNames.Officer,
                GrantsWith(officer, (Permissions.IncidentRead, "own")), officer.GetProperty("version").GetInt64()));
            var officerVersion = narrowed.GetProperty("version").GetInt64();

            // The administrator narrows their own role's incident read to unit (allowed, and theirs to do: D27 lets an
            // editor change a role they hold), and may then widen the officer's only as far as unit.
            var adminRole = await RoleAsync(client, RoleNames.Admin);
            await ApiRecords.JsonAsync(await PutGrantsAsync(client, RoleNames.Admin,
                GrantsWith(adminRole, (Permissions.IncidentRead, "unit")), adminRole.GetProperty("version").GetInt64()));
            officer = await RoleAsync(client, RoleNames.Officer);
            var wider = await Problem.ReadAsync(
                await PutGrantsAsync(client, RoleNames.Officer, GrantsWith(officer, (Permissions.IncidentRead, "agency")), officerVersion),
                HttpStatusCode.Forbidden);
            Assert.Contains("incident.read at agency scope (you hold it at unit)", wider.GetProperty("detail").GetString());
            await ApiRecords.JsonAsync(await PutGrantsAsync(client, RoleNames.Officer,
                GrantsWith(officer, (Permissions.IncidentRead, "unit")), officerVersion));

            // A reset is a grant of what it widens: refused while the administrator holds incident.read at unit only.
            officer = await RoleAsync(client, RoleNames.Officer);
            var reset = await Problem.ReadAsync(
                await client.PostAsync($"/api/v1/roles/{RoleNames.Officer}/reset", new { expectedVersion = officer.GetProperty("version").GetInt64() }),
                HttpStatusCode.Forbidden);
            Assert.Contains("incident.read at agency scope", reset.GetProperty("detail").GetString());
        }
        finally
        {
            // The Admin role's own default comes back first (the code's defaults set an agency up), then the officer's.
            await host.SetAgencyRolePermissionsAsync(ApiTestHost.AgencyA, RoleNames.Admin, [.. RolePermissions.For(RoleNames.Admin)]);
            await ResetAsync(client, RoleNames.Officer);
        }
    }

    [Fact]
    public async Task A_read_at_own_scope_shows_the_officer_only_what_they_wrote_over_the_api()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var adminClient = await host.SignedInAsync(admin);
        var writer = await host.CreateUserAsync(RoleNames.Officer);
        using var writerClient = await host.SignedInAsync(writer);
        var other = await host.CreateUserAsync(RoleNames.Officer);
        using var otherClient = await host.SignedInAsync(other);
        var mine = await ApiRecords.CreateIncidentAsync(writerClient, "Mine " + Guid.NewGuid().ToString("N")[..6]);
        var theirs = await ApiRecords.CreateIncidentAsync(otherClient, "Theirs " + Guid.NewGuid().ToString("N")[..6]);
        var officer = await RoleAsync(adminClient, RoleNames.Officer);

        try
        {
            await ApiRecords.JsonAsync(await PutGrantsAsync(adminClient, RoleNames.Officer,
                GrantsWith(officer, (Permissions.IncidentRead, "own")), officer.GetProperty("version").GetInt64()));

            Assert.Equal(HttpStatusCode.OK, (await writerClient.GetAsync($"/api/v1/incidents/{mine}")).StatusCode);
            var notFound = await Problem.ReadAsync(await writerClient.GetAsync($"/api/v1/incidents/{theirs}"), HttpStatusCode.NotFound);
            Assert.DoesNotContain("Theirs", notFound.ToString());
            var listed = await ApiRecords.JsonAsync(await writerClient.GetAsync("/api/v1/incidents?pageSize=100"));
            var ids = listed.GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
            Assert.Contains(mine, ids);
            Assert.DoesNotContain(theirs, ids);

            // The administrator still reads agency-wide.
            Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync($"/api/v1/incidents/{theirs}")).StatusCode);
        }
        finally
        {
            await ResetAsync(adminClient, RoleNames.Officer);
        }

        Assert.Equal(HttpStatusCode.OK, (await writerClient.GetAsync($"/api/v1/incidents/{theirs}")).StatusCode);
    }

    [Fact]
    public async Task The_roles_routes_are_in_the_openapi_document()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);

        var document = await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/roles", out _));
        Assert.True(paths.TryGetProperty("/api/v1/roles/{role}/grants", out _));
        Assert.True(paths.TryGetProperty("/api/v1/roles/{role}/reset", out _));
    }

    // Roadmap 1.3R PR 3a: roles as data.

    [Fact]
    public async Task The_roles_list_names_each_roles_kind_and_a_key_the_agency_does_not_have_is_not_found()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid());
        using var client = await host.SignedInAsync(admin);

        foreach (var path in new[] { "/api/v1/roles", "/api/v1/roles?includeRetired=true" })
        {
            var roles = (await ApiRecords.JsonAsync(await client.GetAsync(path))).GetProperty("roles").EnumerateArray().ToList();
            Assert.Equal(RoleNames.Agency, roles.Select(r => r.GetProperty("name").GetString()));
            Assert.All(roles, r =>
            {
                Assert.Equal("Default", r.GetProperty("kind").GetString());
                Assert.Equal(JsonValueKind.Null, r.GetProperty("basedOn").ValueKind);
                Assert.False(r.GetProperty("isRetired").GetBoolean());
            });
        }

        // A custom key the agency does not have is not found; a key no role can have is refused as invalid.
        var missing = await Problem.ReadAsync(await PutGrantsAsync(client, "custom-zzzzzzzzzzzz", [], 0), HttpStatusCode.NotFound);
        Assert.Equal(ApiProblems.NotFoundCode, Problem.Code(missing));
        await Problem.ReadAsync(await client.PostAsync("/api/v1/roles/custom-zzzzzzzzzzzz/reset", new { expectedVersion = 0 }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await PutGrantsAsync(client, "Ghost", [], 0), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Giving_a_permission_of_a_module_limited_to_units_needs_the_confirmation()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid());
        using var client = await host.SignedInAsync(admin);
        var unit = (await ApiRecords.JsonAsync(await client.PostAsync("/api/v1/units", new { name = $"Traffic {Guid.NewGuid():N}", kind = 0 }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ApiRecords.JsonAsync(await client.PutAsync($"/api/v1/modules/{ModuleCatalog.Citations}/units",
            new { limited = true, unitIds = new[] { unit }, expectedVersion = 0 }));
        var officer = await RoleAsync(client, RoleNames.Officer);
        var version = officer.GetProperty("version").GetInt64();
        var grants = GrantsWith(officer, (Permissions.CitationDelete, "agency"));

        var refused = await Problem.ReadAsync(await PutGrantsAsync(client, RoleNames.Officer, grants, version), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.ConfirmationRequiredCode, Problem.Code(refused));
        Assert.Equal([Permissions.CitationDelete], refused.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(version, (await RoleAsync(client, RoleNames.Officer)).GetProperty("version").GetInt64());

        var saved = await ApiRecords.JsonAsync(await client.PutAsync($"/api/v1/roles/{RoleNames.Officer}/grants",
            new { grants, expectedVersion = version, confirmRestrictedAccess = true }));
        Assert.True(saved.GetProperty("version").GetInt64() > version);

        // The reset takes it away again, which widens nothing and needs nothing.
        await ResetAsync(client, RoleNames.Officer);

        // A reset that gives a permission of the limited module back needs it too; a body without the field is refused.
        officer = await RoleAsync(client, RoleNames.Officer);
        version = (await ApiRecords.JsonAsync(await PutGrantsAsync(client, RoleNames.Officer,
            GrantsWith(officer, (Permissions.CitationWrite, null)), officer.GetProperty("version").GetInt64()))).GetProperty("version").GetInt64();
        var reset = await Problem.ReadAsync(await client.PostAsync($"/api/v1/roles/{RoleNames.Officer}/reset", new { expectedVersion = version }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.ConfirmationRequiredCode, Problem.Code(reset));
        Assert.Equal([Permissions.CitationWrite], reset.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        await ApiRecords.JsonAsync(await client.PostAsync($"/api/v1/roles/{RoleNames.Officer}/reset",
            new { expectedVersion = version, confirmRestrictedAccess = true }));
    }

    // Roadmap 1.3R PR 3a, second part: create, copy, rename, retire and reinstate.

    [Fact]
    public async Task The_new_role_routes_answer_401_403_antiforgery_and_404_for_another_agencys_key()
    {
        var agency = Guid.NewGuid();
        using (var anonymous = host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/v1/roles", JsonContent.Create(new { name = "Helper" }))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsync($"/api/v1/roles/{RoleNames.Officer}", JsonContent.Create(new { name = "Deputy", expectedVersion = 0 }))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"/api/v1/roles/{RoleNames.Dispatcher}/retire", JsonContent.Create(new { expectedVersion = 0 }))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"/api/v1/roles/{RoleNames.Dispatcher}/reinstate", JsonContent.Create(new { expectedVersion = 0 }))).StatusCode);
        }
        using (var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency)))
        {
            await Problem.ReadAsync(await officer.PostAsync("/api/v1/roles", new { name = "Helper" }), HttpStatusCode.Forbidden);
            await Problem.ReadAsync(await officer.PutAsync($"/api/v1/roles/{RoleNames.Officer}", new { name = "Deputy", expectedVersion = 0 }), HttpStatusCode.Forbidden);
            await Problem.ReadAsync(await officer.PostAsync($"/api/v1/roles/{RoleNames.Dispatcher}/retire", new { expectedVersion = 0 }), HttpStatusCode.Forbidden);
            await Problem.ReadAsync(await officer.PostAsync($"/api/v1/roles/{RoleNames.Dispatcher}/reinstate", new { expectedVersion = 0 }), HttpStatusCode.Forbidden);
        }

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        foreach (var (method, url, body) in new (HttpMethod, string, object)[]
                 {
                     (HttpMethod.Post, "/api/v1/roles", new { name = "Helper" }),
                     (HttpMethod.Put, $"/api/v1/roles/{RoleNames.Officer}", new { name = "Deputy", expectedVersion = 0 }),
                     (HttpMethod.Post, $"/api/v1/roles/{RoleNames.Dispatcher}/retire", new { expectedVersion = 0 }),
                     (HttpMethod.Post, $"/api/v1/roles/{RoleNames.Dispatcher}/reinstate", new { expectedVersion = 0 }),
                 })
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await admin.SendAsync(method, url, body, withToken: false), HttpStatusCode.BadRequest)));

        // Another agency's role is not one of this agency's.
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var created = await ApiRecords.JsonAsync(await other.PostAsync("/api/v1/roles", new { name = "Helper" }), HttpStatusCode.Created);
        var key = created.GetProperty("role").GetString()!;
        foreach (var response in new[]
                 {
                     await admin.PutAsync($"/api/v1/roles/{key}", new { name = "Mine", expectedVersion = 0 }),
                     await admin.PostAsync($"/api/v1/roles/{key}/retire", new { expectedVersion = 0 }),
                     await admin.PostAsync($"/api/v1/roles/{key}/reinstate", new { expectedVersion = 0 }),
                     await PutGrantsAsync(admin, key, [], 0),
                 })
            Assert.Equal(ApiProblems.NotFoundCode, Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task An_administrator_makes_copies_renames_retires_and_reinstates_a_role_of_the_agencys_own()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        var created = await ApiRecords.JsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name = "Reserve officer", description = "Volunteers", copyFrom = RoleNames.Officer }), HttpStatusCode.Created);
        var key = created.GetProperty("role").GetString()!;
        Assert.StartsWith("custom-", key);
        var listed = await RoleAsync(admin, key);
        Assert.Equal(("Custom", "Reserve officer", RoleNames.Officer), (listed.GetProperty("kind").GetString(),
            listed.GetProperty("displayName").GetString(), listed.GetProperty("basedOn").GetString()));
        Assert.Equal(created.GetProperty("version").GetInt64(), listed.GetProperty("version").GetInt64());

        // Its name is taken now; a default role's name is refused by its form.
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync("/api/v1/roles", new { name = "reserve officer" }), HttpStatusCode.UnprocessableEntity)));
        await Problem.ReadAsync(await admin.PostAsync("/api/v1/roles", new { name = "Admin" }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PostAsync("/api/v1/roles", new { name = "Reserve \"officer\"" }), HttpStatusCode.BadRequest);

        var renamed = await ApiRecords.JsonAsync(await admin.PutAsync($"/api/v1/roles/{key}",
            new { name = "Reserve deputy", description = (string?)null, expectedVersion = listed.GetProperty("version").GetInt64() }));
        Assert.Equal("Reserve deputy", (await RoleAsync(admin, key)).GetProperty("displayName").GetString());

        var retired = await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/roles/{key}/retire",
            new { expectedVersion = renamed.GetProperty("version").GetInt64() }));
        Assert.DoesNotContain((await ApiRecords.JsonAsync(await admin.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray(),
            r => r.GetProperty("name").GetString() == key);
        var withRetired = (await ApiRecords.JsonAsync(await admin.GetAsync("/api/v1/roles?includeRetired=true"))).GetProperty("roles")
            .EnumerateArray().Single(r => r.GetProperty("name").GetString() == key);
        Assert.True(withRetired.GetProperty("isRetired").GetBoolean());

        var again = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/roles/{key}/retire",
            new { expectedVersion = retired.GetProperty("version").GetInt64() }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.RoleRetiredCode, Problem.Code(again));

        await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/roles/{key}/reinstate",
            new { expectedVersion = retired.GetProperty("version").GetInt64() }));
        Assert.False((await RoleAsync(admin, key)).GetProperty("isRetired").GetBoolean());
    }

    [Fact]
    public async Task Making_and_reinstating_a_role_ask_the_confirmation_over_http_and_a_copy_is_held_to_what_the_editor_holds()
    {
        // Round 3 of #714's review: the routes pass confirmRestrictedAccess through, and a copy is a grant (D37, R10).
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));

        // Internal Affairs holds restricted access the administrator does not: its copy is refused naming it, confirmed or not.
        var forbidden = await Problem.ReadAsync(await admin.PostAsync("/api/v1/roles",
            new { name = "Internal affairs two", copyFrom = RoleNames.InternalAffairs, confirmRestrictedAccess = true }), HttpStatusCode.Forbidden);
        Assert.Equal(ApiProblems.ForbiddenCode, Problem.Code(forbidden));
        Assert.Contains(Permissions.RestrictedInternal, forbidden.GetProperty("detail").GetString());

        // Citations limited to a unit: a role given its permissions needs the request's confirmation.
        var unit = (await ApiRecords.JsonAsync(await admin.PostAsync("/api/v1/units", new { name = $"Traffic {Guid.NewGuid():N}", kind = 0 }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ApiRecords.JsonAsync(await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Citations}/units",
            new { limited = true, unitIds = new[] { unit }, expectedVersion = 0 }));

        var unconfirmed = await Problem.ReadAsync(await admin.PostAsync("/api/v1/roles",
            new { name = "Reserve officer", copyFrom = RoleNames.Officer }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.ConfirmationRequiredCode, Problem.Code(unconfirmed));
        Assert.Contains(Permissions.CitationWrite, unconfirmed.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        Assert.DoesNotContain((await ApiRecords.JsonAsync(await admin.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray(),
            r => r.GetProperty("displayName").GetString() == "Reserve officer");
        await ApiRecords.JsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name = "Reserve officer", copyFrom = RoleNames.Officer, confirmRestrictedAccess = true }), HttpStatusCode.Created);

        // Officer retired while nobody holds it, then given to someone: reinstating it is a grant to them.
        var retired = (await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/roles/{RoleNames.Officer}/retire", new { expectedVersion = 0 })))
            .GetProperty("version").GetInt64();
        await host.CreateUserAsync(RoleNames.Officer, agency);
        var reinstate = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/roles/{RoleNames.Officer}/reinstate",
            new { expectedVersion = retired }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.ConfirmationRequiredCode, Problem.Code(reinstate));
        Assert.Contains(Permissions.CitationWrite, reinstate.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        Assert.True((await RoleAsync(admin, RoleNames.Officer, includeRetired: true)).GetProperty("isRetired").GetBoolean());
        await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/roles/{RoleNames.Officer}/reinstate",
            new { expectedVersion = retired, confirmRestrictedAccess = true }));
        Assert.False((await RoleAsync(admin, RoleNames.Officer)).GetProperty("isRetired").GetBoolean());
    }

    [Fact]
    public async Task Retiring_a_role_in_use_names_who_holds_it_or_the_setting_and_Admin_is_never_retired()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        // A demo visitor's account holds its role too.
        var clerk = await host.CreateUserAsync(RoleNames.Records, agency, demoVisitor: true);

        var held = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/roles/{RoleNames.Records}/retire", new { expectedVersion = 0 }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.RoleInUseCode, Problem.Code(held));
        Assert.Equal(1, held.GetProperty("holderCount").GetInt32());
        Assert.Equal(clerk.DisplayName, Assert.Single(held.GetProperty("holders").EnumerateArray()).GetString());
        // Named, never by the email, which only admin.users reads.
        Assert.DoesNotContain(clerk.Email, held.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var setting = await Problem.ReadAsync(await admin.PostAsync($"/api/v1/roles/{RoleNames.Supervisor}/retire", new { expectedVersion = 0 }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.RoleInUseCode, Problem.Code(setting));
        Assert.Equal(["LockTakeoverRoles"], setting.GetProperty("settings").EnumerateArray().Select(e => e.GetString()));

        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync($"/api/v1/roles/{RoleNames.Admin}/retire", new { expectedVersion = 0 }), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task Super_does_not_reset_a_role_the_agency_retired()
    {
        var agency = Guid.NewGuid();
        using (var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency)))
            await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/roles/{RoleNames.Dispatcher}/retire", new { expectedVersion = 0 }));

        using var super = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Super, Guid.Empty));
        var refused = await Problem.ReadAsync(await super.PostAsync($"/api/v1/agencies/{agency}/roles/{RoleNames.Dispatcher}/reset"),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.RoleRetiredCode, Problem.Code(refused));
    }

    [Fact]
    public async Task The_new_role_routes_are_in_the_openapi_document()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        var paths = (await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        Assert.True(paths.GetProperty("/api/v1/roles").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/v1/roles/{role}").TryGetProperty("put", out _));
        Assert.True(paths.TryGetProperty("/api/v1/roles/{role}/retire", out _));
        Assert.True(paths.TryGetProperty("/api/v1/roles/{role}/reinstate", out _));
    }

    // Roadmap 1.3R PR 4b: the preview, the comparison with the default, and accepting what the default gained.

    [Fact]
    public async Task The_preview_and_accept_routes_answer_401_403_antiforgery_and_404_for_another_agencys_key()
    {
        var agency = Guid.NewGuid();
        const string preview = "/api/v1/roles/preview";
        const string accept = $"/api/v1/roles/{RoleNames.Officer}/accept-defaults";
        var ask = new { role = RoleNames.Officer };
        var give = new { permissions = new[] { Permissions.NameWrite }, expectedVersion = 0 };
        using (var anonymous = host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(preview, JsonContent.Create(ask))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(accept, JsonContent.Create(give))).StatusCode);
        }
        using (var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency)))
        {
            await Problem.ReadAsync(await officer.PostAsync(preview, ask), HttpStatusCode.Forbidden);
            await Problem.ReadAsync(await officer.PostAsync(accept, give), HttpStatusCode.Forbidden);
        }

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        foreach (var (url, body) in new (string, object)[] { (preview, ask), (accept, give) })
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
                await admin.SendAsync(HttpMethod.Post, url, body, withToken: false), HttpStatusCode.BadRequest)));

        // Another agency's role is not one of this agency's.
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        var key = (await ApiRecords.JsonAsync(await other.PostAsync("/api/v1/roles", new { name = "Helper" }), HttpStatusCode.Created))
            .GetProperty("role").GetString()!;
        foreach (var response in new[]
                 {
                     await admin.PostAsync(preview, new { role = key }),
                     await admin.PostAsync($"/api/v1/roles/{key}/accept-defaults", give),
                 })
            Assert.Equal(ApiProblems.NotFoundCode, Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));

        // What is not a permission, a scope or a request at all is refused by its form.
        await Problem.ReadAsync(await admin.PostAsync(preview, new { }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PostAsync(preview, new { grants = new object?[] { null } }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PostAsync(preview,
            new { grants = new[] { new { permission = Permissions.AdminRoles, scope = "own" } } }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PostAsync(accept, new { expectedVersion = 0 }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PostAsync(accept, new { permissions = new string?[] { null }, expectedVersion = 0 }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_role_is_previewed_in_plain_words_and_changes_nothing()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));

        var saved = await ApiRecords.JsonAsync(await admin.PostAsync("/api/v1/roles/preview", new { role = RoleNames.Officer }));
        Assert.Equal((RoleNames.Officer, "AgencyWide"), (saved.GetProperty("role").GetString(), saved.GetProperty("organizationScope").GetString()));
        var lines = Lines(saved);
        Assert.Equal((await RoleAsync(admin, RoleNames.Officer)).GetProperty("grants").GetArrayLength(), lines.Count);
        Assert.All(lines.Values, l => Assert.False(string.IsNullOrWhiteSpace(l.GetProperty("text").GetString())));
        Assert.Equal("own", lines[Permissions.IncidentWrite].GetProperty("scope").GetString());

        // A set not saved yet: what it lacks, what is restricted, and what this administrator could not give.
        var draft = await ApiRecords.JsonAsync(await admin.PostAsync("/api/v1/roles/preview", new
        {
            role = RoleNames.Officer,
            grants = new[]
            {
                new { permission = Permissions.ArrestWrite, scope = "own" },
                new { permission = Permissions.RestrictedInternal, scope = "agency" },
            },
        }));
        Assert.Equal(Permissions.ArrestWrite, Assert.Single(draft.GetProperty("requirementsMissing").EnumerateArray()).GetProperty("permission").GetString());
        Assert.NotEqual(JsonValueKind.Null, Lines(draft)[Permissions.ArrestWrite].GetProperty("notHeldBecause").ValueKind);
        Assert.Equal(Permissions.RestrictedInternal, Assert.Single(draft.GetProperty("restricted").EnumerateArray()).GetProperty("permission").GetString());
        Assert.Equal(Permissions.RestrictedInternal, Assert.Single(draft.GetProperty("cannotGrant").EnumerateArray()).GetProperty("permission").GetString());

        var officer = await RoleAsync(admin, RoleNames.Officer);
        Assert.Equal((0, false), (officer.GetProperty("version").GetInt64(), officer.GetProperty("isCustomized").GetBoolean()));

        static Dictionary<string, JsonElement> Lines(JsonElement preview) => preview.GetProperty("modules").EnumerateArray()
            .SelectMany(m => m.GetProperty("lines").EnumerateArray()).ToDictionary(l => l.GetProperty("permission").GetString()!);
    }

    [Fact]
    public async Task What_the_default_gained_is_listed_and_accepted_over_http_with_the_confirmation_where_it_is_restricted()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        // The agency took printing from its Records role before the default held these two.
        string[] unseen = [Permissions.NameMerge, Permissions.ReleasePrepare];
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records,
            [.. RolePermissions.For(RoleNames.Records).Except([.. unseen, Permissions.RecordsPrint])], unseen: unseen);

        var records = await RoleAsync(admin, RoleNames.Records);
        var version = records.GetProperty("version").GetInt64();
        Assert.Contains(records.GetProperty("defaultGrants").EnumerateArray(), g => g.GetProperty("permission").GetString() == Permissions.NameMerge);
        var pending = records.GetProperty("pending").EnumerateArray().ToDictionary(p => p.GetProperty("permission").GetString()!);
        Assert.Equal(unseen.Order(StringComparer.Ordinal), pending.Keys.Order(StringComparer.Ordinal));
        Assert.True(pending[Permissions.NameMerge].GetProperty("canAccept").GetBoolean());

        // What is not pending is refused, and so is a version that is no longer the role's.
        var accept = $"/api/v1/roles/{RoleNames.Records}/accept-defaults";
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(await admin.PostAsync(accept,
            new { permissions = new[] { Permissions.CitationDelete }, expectedVersion = version }), HttpStatusCode.UnprocessableEntity)));
        var stale = await Problem.ReadAsync(await admin.PostAsync(accept,
            new { permissions = new[] { Permissions.NameMerge }, expectedVersion = version + 5 }), HttpStatusCode.UnprocessableEntity);
        Assert.Contains("Someone else changed this role", stale.GetProperty("detail").GetString());

        var accepted = await ApiRecords.JsonAsync(await admin.PostAsync(accept, new { permissions = new[] { Permissions.NameMerge }, expectedVersion = version }));
        records = await RoleAsync(admin, RoleNames.Records);
        version = records.GetProperty("version").GetInt64();
        Assert.Equal((RoleNames.Records, version), (accepted.GetProperty("role").GetString(), accepted.GetProperty("version").GetInt64()));
        Assert.Equal("agency", ScopeOf(records, Permissions.NameMerge));
        var release = Assert.Single(records.GetProperty("pending").EnumerateArray());
        Assert.Equal((Permissions.ReleasePrepare, false), (release.GetProperty("permission").GetString(), release.GetProperty("canAccept").GetBoolean()));

        // Restricted access is given only by someone who holds it (D37), and then only confirmed (R10).
        var give = new { permissions = new[] { Permissions.ReleasePrepare }, expectedVersion = version };
        var forbidden = await Problem.ReadAsync(await admin.PostAsync(accept, give), HttpStatusCode.Forbidden);
        Assert.Contains(Permissions.ReleasePrepare, forbidden.GetProperty("detail").GetString());
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Admin,
            [.. RolePermissions.For(RoleNames.Admin).Union([Permissions.ReleaseRead, Permissions.ReleasePrepare])]);
        var unconfirmed = await Problem.ReadAsync(await admin.PostAsync(accept, give), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.ConfirmationRequiredCode, Problem.Code(unconfirmed));
        Assert.Equal([Permissions.ReleasePrepare], unconfirmed.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        await ApiRecords.JsonAsync(await admin.PostAsync(accept,
            new { give.permissions, give.expectedVersion, confirmRestrictedAccess = true }));
        Assert.Empty((await RoleAsync(admin, RoleNames.Records)).GetProperty("pending").EnumerateArray());
    }

    [Fact]
    public async Task The_preview_and_accept_routes_are_in_the_openapi_document()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        var paths = (await ApiRecords.JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        Assert.True(paths.GetProperty("/api/v1/roles/preview").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/v1/roles/{role}/accept-defaults").TryGetProperty("post", out _));
    }
}
