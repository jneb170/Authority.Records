using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3R PR 7 over the real host: what the person screen and the lists that lead to it read, and to whom each part is answered
/// (R23): one of the agency's people (<c>admin.org</c>), whose roles, marker and email only <c>admin.users</c> is told; the marker in the
/// lists; the roles that can be given; and which of them the reader holds for good. Who may change any of it is <see cref="RoleAssignmentApiTests"/>'.
/// </summary>
public sealed class PersonScreenApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task One_person_is_read_by_the_holder_of_admin_org_alone_and_only_of_their_own_agency()
    {
        var agency = await AgencyAsync("Person Gate Police");
        var target = await host.CreateUserAsync(RoleNames.Officer, agency);
        var url = PersonUrl(target.UserId);

        using (var anonymous = host.NewClient())
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(await anonymous.GetAsync(url), HttpStatusCode.Unauthorized)));
        // Dispatcher is given admin.users here, and Command holds audit.read: neither is enough for the agency's structure.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher, [.. RolePermissions.For(RoleNames.Dispatcher), Permissions.AdminUsers]);
        foreach (var role in new[] { RoleNames.Officer, RoleNames.Command, RoleNames.Dispatcher })
        {
            using var other = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await other.GetAsync(url), HttpStatusCode.Forbidden)));
        }

        var adminAccount = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(adminAccount);
        var elsewhere = await host.CreateUserAsync(RoleNames.Officer, await AgencyAsync("Person Far Police"));
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, agency, demoVisitor: true);
        foreach (var id in new[] { elsewhere.UserId, visitor.UserId, Guid.NewGuid() })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await admin.GetAsync(PersonUrl(id)), HttpStatusCode.NotFound)));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(PersonUrl(Guid.Empty))).StatusCode);

        Assert.Equal(target.UserId, (await ReadAsync(admin, url)).GetProperty("userId").GetGuid());
        var row = (await host.AuditRowsOfAsync(adminAccount.UserId)).Last(r => r.RequestName == "GetPersonQuery");
        Assert.Equal((AuditCategories.Of(AuditKind.Admin), target.UserId), (row.Category, row.AggregateId));
    }

    [Fact]
    public async Task The_marker_and_the_roles_are_told_to_whoever_sets_them_and_withheld_from_whoever_only_keeps_the_structure()
    {
        var agency = await AgencyAsync("Person Marker Police");
        var today = await host.AgencyTodayAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher, [.. RolePermissions.For(RoleNames.Dispatcher), Permissions.AdminOrg]);
        using var structure = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));
        using var command = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency));
        var (own, contractor, unsaid) = (await host.CreateUserAsync(RoleNames.Officer, agency), await host.CreateUserAsync(RoleNames.Officer, agency),
            await host.CreateUserAsync(RoleNames.Officer, agency));
        var jurisdictionAdmin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(jurisdictionAdmin.UserId, agency);
        await MarkAsync(admin, own, "Agency");
        await MarkAsync(admin, contractor, "NonAgency");
        // An old account's name can be an email, which would sort before every other name here.
        await host.NameUserAsync(unsaid.UserId, "0" + unsaid.Email, string.Empty);
        await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/personnel/{contractor.UserId}/roles",
            new { role = RoleNames.Supervisor, startsOn = today, endsOn = today.AddDays(5), confirmRestrictedAccess = true }), HttpStatusCode.Created);

        // The list and one person of it are the same row, for each reader.
        foreach (var (client, told) in new[] { (admin, true), (structure, false) })
        {
            var rows = (await ReadAsync(client, "/api/v1/personnel")).EnumerateArray().ToList();
            // In the order of the names told, so a row with no name is not placed by the email it does not show.
            var names = rows.Select(p => p.GetProperty("displayName").GetString()!).ToList();
            Assert.Equal(names.Order(StringComparer.OrdinalIgnoreCase), names);
            var list = rows.ToDictionary(p => p.GetProperty("userId").GetGuid());
            Assert.Equal(told ? "Agency" : null, list[own.UserId].GetProperty("affiliation").GetString());
            Assert.Equal(told ? "NonAgency" : null, list[contractor.UserId].GetProperty("affiliation").GetString());
            Assert.Null(list[unsaid.UserId].GetProperty("affiliation").GetString());
            // A Super user's to manage, so nobody here is left to mark them; it says what they hold, as their roles would.
            Assert.Equal(told ? "False" : "", $"{list[jurisdictionAdmin.UserId].GetProperty("hasHomeAgency")}");
            Assert.Equal(told ? "True" : "", $"{list[own.UserId].GetProperty("hasHomeAgency")}");

            var person = await ReadAsync(client, PersonUrl(contractor.UserId));
            Assert.Equal(list[contractor.UserId].GetRawText(), person.GetRawText());
            Assert.Equal(told ? contractor.Email : null, person.GetProperty("email").GetString());
            Assert.Equal(told ? [RoleNames.Officer, RoleNames.Supervisor] : Array.Empty<string>(),
                person.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).Order());
            Assert.Equal(told ? $"{today.AddDays(5):yyyy-MM-dd}" : null, person.GetProperty("roleEndsOn").GetString());
        }

        // Whoever reviews access is told, of the same people.
        var reviewed = (await ReadAsync(command, "/api/v1/access-review/people?pageSize=200")).GetProperty("items").EnumerateArray()
            .ToDictionary(p => p.GetProperty("userId").GetGuid(), p => p.GetProperty("affiliation").GetString());
        Assert.Equal(("Agency", "NonAgency", null), (reviewed[own.UserId], reviewed[contractor.UserId], reviewed[unsaid.UserId]));

        // Another agency the same person belongs to is told nothing of it.
        var beside = await AgencyAsync("Person Beside Police");
        await host.AddMembershipAsync(contractor.UserId, beside);
        using var neighbour = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, beside));
        Assert.Null((await ReadAsync(neighbour, PersonUrl(contractor.UserId))).GetProperty("affiliation").GetString());
    }

    [Fact]
    public async Task A_persons_roles_come_with_who_they_are_and_never_with_an_email()
    {
        var agency = await AgencyAsync("Person Name Police");
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var command = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency));
        var nameless = await host.CreateUserAsync(RoleNames.Officer, agency, active: false);
        await host.ClearUserNamesAsync(nameless.UserId);
        var jurisdictionAdmin = await host.CreateUserAsync(RoleNames.Admin, Guid.Empty);
        await host.AddMembershipAsync(jurisdictionAdmin.UserId, agency);

        foreach (var (client, url) in new[] { (admin, $"/api/v1/personnel/{nameless.UserId}/roles"), (command, $"/api/v1/access-review/people/{nameless.UserId}/roles") })
        {
            var roles = await ReadAsync(client, url);
            Assert.Equal(("User without a name", false, true, false),
                (roles.GetProperty("displayName").GetString(), roles.GetProperty("isActive").GetBoolean(), roles.GetProperty("hasHomeAgency").GetBoolean(),
                    roles.GetProperty("isProtectedDemoAccount").GetBoolean()));
            Assert.DoesNotContain(nameless.Email, roles.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        // Nor by a name that is one, as an old account can have.
        await host.NameUserAsync(nameless.UserId, nameless.Email, string.Empty);
        var reviewed = await ReadAsync(command, $"/api/v1/access-review/people/{nameless.UserId}/roles");
        Assert.Equal("User without a name", reviewed.GetProperty("displayName").GetString());
        Assert.DoesNotContain(nameless.Email, reviewed.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Nor is whoever gave a role or took it back, nor anybody in a list, by a name that is one. Whoever manages users may see it.
        var today = await host.AgencyTodayAsync(agency);
        var giver = await host.CreateUserAsync(RoleNames.Admin, agency);
        using (var giving = await host.SignedInAsync(giver))
        {
            var given = await ApiRecords.JsonAsync(await giving.PostAsync($"/api/v1/personnel/{nameless.UserId}/roles",
                new { role = RoleNames.Supervisor, startsOn = today, confirmRestrictedAccess = true }), HttpStatusCode.Created);
            await ApiRecords.JsonAsync(await giving.PostAsync($"/api/v1/role-assignments/{given.GetProperty("id").GetGuid()}/revoke",
                new { expectedVersion = given.GetProperty("version").GetInt64() }));
        }
        // An email that is no longer the account's is one all the same.
        var formerEmail = $"former-{giver.Email}";
        await host.NameUserAsync(giver.UserId, formerEmail, string.Empty);
        foreach (var (client, url, told) in new[]
                 {
                     (admin, $"/api/v1/personnel/{nameless.UserId}/roles", formerEmail),
                     (command, $"/api/v1/access-review/people/{nameless.UserId}/roles", null),
                     // The review's read names nobody by an email, to a reader who also manages users too.
                     (admin, $"/api/v1/access-review/people/{nameless.UserId}/roles", null),
                 })
        {
            var assignment = Assert.Single((await ReadAsync(client, url)).GetProperty("assignments").EnumerateArray());
            Assert.Equal((told, told), (assignment.GetProperty("assignedBy").GetString(), assignment.GetProperty("changedBy").GetString()));
        }
        foreach (var (client, url) in new[] { (admin, "/api/v1/roles"), (command, "/api/v1/access-review/roles") })
        {
            var holders = (await ReadAsync(client, $"{url}/{RoleNames.Admin}/holders")).GetProperty("holders").EnumerateArray();
            Assert.Equal("User without a name", NameOf(giver, holders));
        }
        Assert.Equal("User without a name",
            NameOf(giver, (await ReadAsync(command, "/api/v1/access-review/people?pageSize=200")).GetProperty("items").EnumerateArray()));

        // Somebody with a name set is read by it where their roles are managed too.
        var named = await host.CreateUserAsync(RoleNames.Officer, agency);
        Assert.Equal("Officer Tester", (await ReadAsync(admin, $"/api/v1/personnel/{named.UserId}/roles")).GetProperty("displayName").GetString());

        var super = await ReadAsync(command, $"/api/v1/access-review/people/{jurisdictionAdmin.UserId}/roles");
        Assert.Equal(("Admin Tester", true, false),
            (super.GetProperty("displayName").GetString(), super.GetProperty("isActive").GetBoolean(), super.GetProperty("hasHomeAgency").GetBoolean()));

        static string? NameOf(TestAccount person, IEnumerable<JsonElement> people) =>
            people.Single(p => p.GetProperty("userId").GetGuid() == person.UserId).GetProperty("displayName").GetString();
    }

    [Fact]
    public async Task The_roles_offered_for_dates_are_the_agencys_own_active_ones_under_its_own_names()
    {
        var agency = await AgencyAsync("Person Options Police");
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var (kept, retired) = (await MakeRoleAsync(admin, "Reserve officer"), await MakeRoleAsync(admin, "Old reserve"));
        await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/roles/{retired}/retire", new { expectedVersion = await VersionAsync(retired) }));
        await ApiRecords.JsonAsync(await admin.PutAsync($"/api/v1/roles/{RoleNames.Officer}",
            new { name = "Deputy", description = "Patrols", expectedVersion = await VersionAsync(RoleNames.Officer) }));

        var options = await ReadAsync(admin, "/api/v1/users/options");
        var offered = options.GetProperty("agencyRoles").EnumerateArray()
            .ToDictionary(r => r.GetProperty("name").GetString()!, r => r.GetProperty("displayName").GetString());
        Assert.Equal(RoleNames.Agency.Append(kept).Order(), offered.Keys.Order());
        Assert.Equal(("Reserve officer", "Deputy"), (offered[kept], offered[RoleNames.Officer]));
        // A role of one agency is no standing role, which is held in every agency of the person's.
        Assert.DoesNotContain(options.GetProperty("roles").EnumerateArray(), r => r.GetProperty("name").GetString() == kept);

        async Task<long> VersionAsync(string role) => (await RolesAsync(admin)).Single(r => r.GetProperty("name").GetString() == role).GetProperty("version").GetInt64();
    }

    [Fact]
    public async Task The_roles_list_says_which_the_reader_holds_for_good_and_a_review_says_each_permission_in_words()
    {
        var agency = await AgencyAsync("Person Good Police");
        var today = await host.AgencyTodayAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var actingAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        await ApiRecords.JsonAsync(await admin.PostAsync($"/api/v1/personnel/{actingAccount.UserId}/roles",
            new { role = RoleNames.Admin, startsOn = today, endsOn = today.AddDays(14), confirmRestrictedAccess = true }), HttpStatusCode.Created);
        using var acting = await host.SignedInAsync(actingAccount);

        Assert.Equal([RoleNames.Admin], await ForGoodAsync(admin));
        // An administrator for two weeks holds that role until a date, and their own for good.
        Assert.Equal([RoleNames.Officer], await ForGoodAsync(acting));

        using var command = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency));
        var officer = (await ReadAsync(command, "/api/v1/access-review/roles")).EnumerateArray().Single(r => r.GetProperty("role").GetString() == RoleNames.Officer);
        var write = officer.GetProperty("grants").EnumerateArray().Single(g => g.GetProperty("permission").GetString() == Permissions.IncidentWrite);
        Assert.Equal(PermissionCatalog.Describe(Permissions.IncidentWrite).Description, write.GetProperty("description").GetString());
        Assert.Equal(("incidents", "Incidents"), (write.GetProperty("module").GetString(), write.GetProperty("moduleName").GetString()));
        Assert.False(string.IsNullOrEmpty(write.GetProperty("scope").GetString()));

        static async Task<List<string>> ForGoodAsync(ApiClient client) =>
            [.. (await RolesAsync(client)).Where(r => r.GetProperty("heldForGood").GetBoolean()).Select(r => r.GetProperty("name").GetString()!)];
    }

    [Fact]
    public async Task How_far_ahead_an_ending_is_marked_is_the_agencys_to_set_and_told_to_every_screen()
    {
        var agency = await AgencyAsync("Person Notice Police");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(14, (await ReadAsync(officer, "/api/v1/agency/settings")).GetProperty("assignmentEndingNoticeDays").GetInt32());
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AssignmentEndingNoticeDays, "0");
        Assert.Equal(0, (await ReadAsync(officer, "/api/v1/agency/settings")).GetProperty("assignmentEndingNoticeDays").GetInt32());
    }

    // ---- Set-up ----

    private static string PersonUrl(Guid userId) => $"/api/v1/personnel/{userId}";

    private static async Task MarkAsync(ApiClient admin, TestAccount person, string affiliation) =>
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{PersonUrl(person.UserId)}/affiliation", new { affiliation })).StatusCode);

    private static async Task<JsonElement> ReadAsync(ApiClient client, string url) => await ApiRecords.JsonAsync(await client.GetAsync(url));

    private static async Task<List<JsonElement>> RolesAsync(ApiClient client) =>
        [.. (await ReadAsync(client, "/api/v1/roles")).GetProperty("roles").EnumerateArray()];

    private static async Task<string> MakeRoleAsync(ApiClient admin, string name) =>
        (await ApiRecords.JsonAsync(await admin.PostAsync("/api/v1/roles", new { name, copyFrom = RoleNames.Officer, grants = ApiRecords.OfficerGrantsOfAdmin }), HttpStatusCode.Created))
        .GetProperty("role").GetString()!;

    private async Task<Guid> AgencyAsync(string name)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: name, code: name[7..10].ToUpperInvariant());
        foreach (var role in new[] { RoleNames.Admin, RoleNames.Command, RoleNames.Officer, RoleNames.Supervisor })
            await host.SetAgencyRolePermissionsAsync(agency, role, RolePermissions.For(role).Where(p => !Permissions.IsJurisdictionLevel(p)).ToArray());
        return agency;
    }
}
