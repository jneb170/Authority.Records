using System.Net;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3, PR 4c, over the real host: <c>/api/v1/records/{type}/{id}/restrictions</c> and <c>access-list</c>. A
/// supervisor marks an officer's report Sensitive; another officer is then told it does not exist, until the supervisor
/// puts them on its access list. Only <c>record.restrict</c> changes either, and only on a record its caller can see.
/// </summary>
public sealed class RecordRestrictionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_supervisor_marks_a_report_Sensitive_and_names_who_else_may_see_it()
    {
        var agency = Guid.NewGuid();
        using var author = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incidentId = await CreateIncidentAsync(author);
        var restrictions = $"/api/v1/records/incidents/{incidentId}/restrictions";

        var outsiderAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var outsider = await host.SignedInAsync(outsiderAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        // An officer holds no record.restrict.
        await Problem.ReadAsync(await author.PostAsync(restrictions, new { category = "Sensitive", reason = "Mine." }), HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync(restrictions, new { category = "Sensitive", reason = "Victim is a public figure." })).StatusCode);
        var again = await Problem.ReadAsync(await supervisor.PostAsync(restrictions, new { category = "Sensitive", reason = "Again." }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("record.restriction.applied", again.GetProperty("code").GetString());
        await Problem.ReadAsync(await supervisor.PostAsync(restrictions, new { category = "Juvenile", reason = "By hand." }), HttpStatusCode.BadRequest);

        await Problem.ReadAsync(await outsider.GetAsync($"/api/v1/incidents/{incidentId}"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await outsider.GetAsync(restrictions), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"/api/v1/incidents/{incidentId}")).StatusCode);

        var view = await JsonAsync(await supervisor.GetAsync(restrictions));
        Assert.Equal("Sensitive", view.GetProperty("categories")[0].GetString());
        Assert.Equal("Victim is a public figure.", view.GetProperty("ledger")[0].GetProperty("reason").GetString());
        Assert.True(view.GetProperty("canRestrict").GetBoolean());

        // The author still opens their own report, and is told that it is marked, not why, by whom or who else may look (1.3R PR 10).
        var told = await JsonAsync(await author.GetAsync(restrictions));
        Assert.Equal("Sensitive", told.GetProperty("categories")[0].GetString());
        Assert.True(told.GetProperty("detailsWithheld").GetBoolean());
        Assert.Equal(0, told.GetProperty("ledger").GetArrayLength() + told.GetProperty("users").GetArrayLength() + told.GetProperty("units").GetArrayLength());
        Assert.DoesNotContain("public figure", told.GetRawText(), StringComparison.Ordinal);
        Assert.False(view.GetProperty("detailsWithheld").GetBoolean());
        var marks = $"/api/v1/records/incidents/{incidentId}/restriction-marks";
        foreach (var (reader, mayMark) in new[] { (author, false), (supervisor, true) })
        {
            var carried = await JsonAsync(await reader.GetAsync(marks));
            Assert.Equal("Sensitive", carried.GetProperty("categories")[0].GetString());
            Assert.Equal(mayMark, carried.GetProperty("canRestrict").GetBoolean());
        }
        await Problem.ReadAsync(await outsider.GetAsync(marks), HttpStatusCode.NotFound);

        // Whom the list may name is for those who may set one.
        await Problem.ReadAsync(await author.GetAsync("/api/v1/records/access-list-choices"), HttpStatusCode.Forbidden);
        var choices = await JsonAsync(await supervisor.GetAsync("/api/v1/records/access-list-choices"));
        Assert.Contains(choices.GetProperty("users").EnumerateArray(), u => u.GetProperty("userId").GetGuid() == outsiderAccount.UserId);

        var supervisorId = view.GetProperty("users")[0].GetProperty("userId").GetGuid();
        // The whole list is sent: a missing array is refused, not read as "nobody".
        await Problem.ReadAsync(await supervisor.PutAsync($"/api/v1/records/incidents/{incidentId}/access-list",
            new { userIds = new[] { supervisorId } }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/records/incidents/{incidentId}/access-list",
            new { userIds = new[] { supervisorId, outsiderAccount.UserId }, unitIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await outsider.GetAsync($"/api/v1/incidents/{incidentId}")).StatusCode);
        // A change that started from the list as it was before that one is refused, and saves nothing.
        var changed = await Problem.ReadAsync(await supervisor.PutAsync($"/api/v1/records/incidents/{incidentId}/access-list",
            new { userIds = new[] { supervisorId }, unitIds = Array.Empty<Guid>(), fromUserIds = new[] { supervisorId }, fromUnitIds = Array.Empty<Guid>() }),
            HttpStatusCode.Conflict);
        Assert.Equal("record.access-list.changed", changed.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await outsider.GetAsync($"/api/v1/incidents/{incidentId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync($"{restrictions}/Sensitive/lift", new { reason = "No longer needed." })).StatusCode);
        var lifted = await JsonAsync(await supervisor.GetAsync(restrictions));
        Assert.Equal(0, lifted.GetProperty("categories").GetArrayLength());
        Assert.Equal("No longer needed.", lifted.GetProperty("ledger")[0].GetProperty("liftReason").GetString());
        var notApplied = await Problem.ReadAsync(await supervisor.PostAsync($"{restrictions}/Sensitive/lift", new { reason = "Twice." }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("record.restriction.not-applied", notApplied.GetProperty("code").GetString());

        // Another agency's supervisor is told the record does not exist.
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        await Problem.ReadAsync(await stranger.GetAsync(restrictions), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await stranger.PostAsync(restrictions, new { category = "Internal", reason = "Not ours." }), HttpStatusCode.NotFound);
    }

    /// <summary>Roadmap 1.17 PR 3: a field contact is restricted, listed and moved by the routes the reports use.</summary>
    [Fact]
    public async Task A_supervisor_restricts_a_field_contact_and_moves_it_to_another_unit()
    {
        var agency = Guid.NewGuid();
        var authorAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var author = await host.SignedInAsync(authorAccount);
        var outsiderAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var outsider = await host.SignedInAsync(outsiderAccount);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var contact = await host.AddFieldContactAsync(agency, authorAccount.UserId, TestFieldContacts.Unidentified(30, 40));
        var restrictions = $"/api/v1/records/field-contacts/{contact}/restrictions";

        Assert.Equal(0, (await JsonAsync(await outsider.GetAsync(restrictions))).GetProperty("categories").GetArrayLength());
        await Problem.ReadAsync(await author.PostAsync(restrictions, new { category = "Sensitive", reason = "Mine." }), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PostAsync(restrictions, new { category = "Sensitive", reason = "Names an informant." })).StatusCode);
        await Problem.ReadAsync(await outsider.GetAsync(restrictions), HttpStatusCode.NotFound);
        var view = await JsonAsync(await supervisor.GetAsync(restrictions));
        Assert.Equal("Sensitive", view.GetProperty("categories")[0].GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/records/field-contacts/{contact}/access-list",
            new { userIds = new[] { outsiderAccount.UserId }, unitIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await outsider.GetAsync(restrictions)).StatusCode);

        // Its owning unit moves by the same route the reports' does, and for the same people.
        var unitId = (await JsonAsync(await admin.PostAsync("/api/v1/units", new { name = "Vice " + Guid.NewGuid().ToString("N")[..6], kind = 0 }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var move = $"/api/v1/records/field-contacts/{contact}/owning-unit";
        await Problem.ReadAsync(await author.PutAsync(move, new { unitId }), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync(move, new { unitId })).StatusCode);

        // Another agency's supervisor is told the contact does not exist, and the contact is not an incident of the same id.
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        await Problem.ReadAsync(await stranger.GetAsync(restrictions), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await stranger.PutAsync(move, new { unitId }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await supervisor.GetAsync($"/api/v1/records/incidents/{contact}/restrictions"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_supervisor_makes_a_units_records_Sensitive_from_their_creation()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var detectiveAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var detective = await host.SignedInAsync(detectiveAccount);
        using var patrol = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var unitId = (await JsonAsync(await admin.PostAsync("/api/v1/units", new { name = "Vice " + Guid.NewGuid().ToString("N")[..6], kind = 0 }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        // The server's "today" for an agency with no zone set (America/Chicago), as the organization tests compute it.
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")));
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync($"/api/v1/personnel/{detectiveAccount.UserId}/assignments",
            new { unitId, position = 0, kind = 0, startsOn = today.ToString("yyyy-MM-dd") })).StatusCode);
        var route = $"/api/v1/units/{unitId}/default-restriction";

        // The administrator manages units but decides nobody's sight of records (D27); a supervisor lacks restricted.internal.
        await Problem.ReadAsync(await admin.PutAsync(route, new { category = "Sensitive", reason = "Informants." }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await supervisor.PutAsync(route, new { category = "Internal", reason = "Complaints." }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await supervisor.PutAsync(route, new { category = "Sensitive" }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PutAsync(route, new { category = "Sensitive", reason = "Informants are named in these reports." })).StatusCode);

        var units = await JsonAsync(await supervisor.GetAsync("/api/v1/units"));
        Assert.Equal("Sensitive", units.EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == unitId)
            .GetProperty("defaultRestriction").GetString());

        // A report the unit's member writes is Sensitive from its creation, with the unit on its list.
        var incidentId = await CreateIncidentAsync(detective);
        Assert.Equal(HttpStatusCode.OK, (await detective.GetAsync($"/api/v1/incidents/{incidentId}")).StatusCode);
        await Problem.ReadAsync(await patrol.GetAsync($"/api/v1/incidents/{incidentId}"), HttpStatusCode.NotFound);
        var view = await JsonAsync(await supervisor.GetAsync($"/api/v1/records/incidents/{incidentId}/restrictions"));
        Assert.Equal("Sensitive", view.GetProperty("categories")[0].GetString());
        Assert.Equal(unitId, view.GetProperty("units")[0].GetProperty("unitId").GetGuid());

        // Cleared, the next report is open to all; another agency's supervisor is told the unit does not exist.
        await Problem.ReadAsync(await supervisor.PutAsync(route, new { category = (string?)null }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.PutAsync(route, new { category = (string?)null, reason = "No longer handles informants." })).StatusCode);
        var later = await CreateIncidentAsync(detective);
        Assert.Equal(HttpStatusCode.OK, (await patrol.GetAsync($"/api/v1/incidents/{later}")).StatusCode);
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        await Problem.ReadAsync(await stranger.PutAsync(route, new { category = "Sensitive", reason = "Not ours." }), HttpStatusCode.NotFound);
    }
}
