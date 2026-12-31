using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3R PR 5b, question 11, over the real host: whoever holds <c>audit.read</c> reads the agency's roles, its people, who
/// holds what and what each person may do (<c>GET /api/v1/access-review/…</c>), changes none of it, and reaches nobody of another agency.
/// </summary>
public sealed class AccessReviewApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Review = "/api/v1/access-review";

    [Fact]
    public async Task Each_route_answers_the_holder_of_audit_read_alone()
    {
        var agency = Guid.NewGuid();
        // Records holds admin.roles and Dispatcher admin.users, neither with audit.read.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records, [.. RolePermissions.For(RoleNames.Records), Permissions.AdminRoles]);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher, [.. RolePermissions.For(RoleNames.Dispatcher), Permissions.AdminUsers]);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        string[] routes =
        [
            $"{Review}/roles", $"{Review}/roles/{RoleNames.Officer}/holders", $"{Review}/people",
            $"{Review}/people/{officer.UserId}/roles", $"{Review}/people/{officer.UserId}/access",
        ];

        using (var anonymous = host.NewClient())
            foreach (var route in routes)
                Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(await anonymous.GetAsync(route), HttpStatusCode.Unauthorized)));
        foreach (var role in new[] { RoleNames.Records, RoleNames.Dispatcher, RoleNames.Officer })
        {
            using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
            foreach (var route in routes)
                Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync(route), HttpStatusCode.Forbidden)));
        }
        foreach (var role in new[] { RoleNames.Auditor, RoleNames.Command })
        {
            using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
            foreach (var route in routes)
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(route)).StatusCode);
            // The routes of those who change it stay theirs, and so does every change.
            foreach (var route in new[]
                     {
                         "/api/v1/roles", $"/api/v1/roles/{RoleNames.Officer}/holders", "/api/v1/users/directory",
                         $"/api/v1/personnel/{officer.UserId}/roles", $"/api/v1/users/{officer.UserId}/access",
                     })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/personnel/{officer.UserId}/roles",
                new { role = RoleNames.Officer, startsOn = await host.AgencyTodayAsync(agency) })).StatusCode);
        }
    }

    [Fact]
    public async Task The_review_reads_what_the_agencys_people_hold_with_its_days_and_shows_no_email()
    {
        var agency = Guid.NewGuid();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agency);
        var today = await host.AgencyTodayAsync(agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var nameless = await host.CreateUserAsync(RoleNames.Officer, agency, active: false);
        await host.ClearUserNamesAsync(nameless.UserId);
        var auditorAccount = await host.CreateUserAsync(RoleNames.Auditor, agency);
        string own;
        using (var client = await host.SignedInAsync(admin))
        {
            own = (await ApiRecords.JsonAsync(await client.PostAsync("/api/v1/roles", new { name = "Reserve officer", copyFrom = RoleNames.Officer, grants = ApiRecords.OfficerGrantsOfAdmin }),
                HttpStatusCode.Created)).GetProperty("role").GetString()!;
            await ApiRecords.JsonAsync(await client.PostAsync($"/api/v1/personnel/{officer.UserId}/roles",
                new { role = own, startsOn = today.AddDays(3), endsOn = today.AddDays(5) }), HttpStatusCode.Created);
        }
        using var auditor = await host.SignedInAsync(auditorAccount);

        var roles = (await ReadAsync($"{Review}/roles")).EnumerateArray().ToDictionary(r => r.GetProperty("role").GetString()!);
        Assert.Equal(RoleNames.Agency.Append(own).Order(), roles.Keys.Order());
        Assert.Equal(("Reserve officer", "Custom", RoleNames.Officer),
            (roles[own].GetProperty("displayName").GetString(), roles[own].GetProperty("kind").GetString(), roles[own].GetProperty("basedOn").GetString()));
        Assert.Contains(roles[own].GetProperty("grants").EnumerateArray(), g => g.GetProperty("permission").GetString() == Permissions.IncidentWrite);

        // Everybody, the deactivated too, each with what they hold today and later.
        var people = await ReadAsync($"{Review}/people?pageSize=200");
        var listed = people.GetProperty("items").EnumerateArray().ToDictionary(p => p.GetProperty("userId").GetGuid());
        Assert.Equal(new[] { admin.UserId, officer.UserId, nameless.UserId, auditorAccount.UserId }.Order(), listed.Keys.Order());
        Assert.Equal((false, "User without a name"),
            (listed[nameless.UserId].GetProperty("isActive").GetBoolean(), listed[nameless.UserId].GetProperty("displayName").GetString()));
        Assert.Equal(
            [(RoleNames.Officer, "Patrol officer", null, null), (own, "Reserve officer", Day(3), Day(5))],
            listed[officer.UserId].GetProperty("heldRoles").EnumerateArray().Select(h => (h.GetProperty("role").GetString()!,
                h.GetProperty("displayName").GetString()!, h.GetProperty("startsOn").GetString(), h.GetProperty("endsOn").GetString())));
        var first = await ReadAsync($"{Review}/people?pageSize=1");
        Assert.Equal((1, 4), (first.GetProperty("items").GetArrayLength(), first.GetProperty("totalCount").GetInt32()));

        // Who holds a role on a day, a person's roles with who gave them, and what they may do today.
        Assert.Empty((await ReadAsync($"{Review}/roles/{own}/holders")).GetProperty("holders").EnumerateArray());
        Assert.Equal(officer.UserId, Assert.Single((await ReadAsync($"{Review}/roles/{own}/holders?on={Day(4)}")).GetProperty("holders").EnumerateArray())
            .GetProperty("userId").GetGuid());
        var given = Assert.Single((await ReadAsync($"{Review}/people/{officer.UserId}/roles")).GetProperty("assignments").EnumerateArray());
        Assert.Equal((own, "Upcoming", "Admin Tester"),
            (given.GetProperty("role").GetString(), given.GetProperty("state").GetString(), given.GetProperty("assignedBy").GetString()));
        var access = await ReadAsync($"{Review}/people/{officer.UserId}/access");
        Assert.Contains(access.GetProperty("permissions").EnumerateArray(),
            p => p.GetProperty("permission").GetString() == Permissions.IncidentWrite && p.GetProperty("inEffect").GetBoolean());

        // A day before today, a role the agency does not have, and a page of no size.
        Assert.Equal(HttpStatusCode.BadRequest, (await auditor.GetAsync($"{Review}/roles/{own}/holders?on={Day(-1)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await auditor.GetAsync($"{Review}/roles/custom-aaaaaaaaaaaa/holders")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await auditor.GetAsync($"{Review}/people?pageSize=0")).StatusCode);

        // The list names everybody it showed in the audit log.
        var row = (await host.AuditRowsOfAsync(auditorAccount.UserId)).First(r => r.RequestName == "GetReviewPeopleQuery" && r.SubjectCount == 4);
        Assert.Equal(AuditCategories.Of(AuditKind.Admin), row.Category);
        Assert.Equal(listed.Keys.Order(), (await host.AuditSubjectsAsync(row.Id)).Select(s => s.RecordId!.Value).Order());

        string Day(int days) => today.AddDays(days).ToString("yyyy-MM-dd");

        async Task<JsonElement> ReadAsync(string url)
        {
            var body = await ApiRecords.JsonAsync(await auditor.GetAsync(url));
            Assert.DoesNotContain("@", body.GetRawText());
            return body;
        }
    }

    [Fact]
    public async Task Somebody_of_another_agency_and_a_demo_visitor_are_not_there()
    {
        var agency = Guid.NewGuid();
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        var elsewhere = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);

        var listed = (await ApiRecords.JsonAsync(await auditor.GetAsync($"{Review}/people?pageSize=200"))).GetProperty("items").EnumerateArray()
            .Select(p => p.GetProperty("userId").GetGuid()).ToList();
        foreach (var id in new[] { elsewhere.UserId, visitor.UserId, Guid.NewGuid() })
        {
            Assert.DoesNotContain(id, listed);
            foreach (var read in new[] { "roles", "access" })
                Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await auditor.GetAsync($"{Review}/people/{id}/{read}"), HttpStatusCode.NotFound)));
        }
    }
}
