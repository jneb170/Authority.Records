using System.Net;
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

        var supervisorId = view.GetProperty("users")[0].GetProperty("userId").GetGuid();
        // The whole list is sent: a missing array is refused, not read as "nobody".
        await Problem.ReadAsync(await supervisor.PutAsync($"/api/v1/records/incidents/{incidentId}/access-list",
            new { userIds = new[] { supervisorId } }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/records/incidents/{incidentId}/access-list",
            new { userIds = new[] { supervisorId, outsiderAccount.UserId }, unitIds = Array.Empty<Guid>() })).StatusCode);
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
}
