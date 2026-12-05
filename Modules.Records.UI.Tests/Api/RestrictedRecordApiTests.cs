using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3 (PR 4b, second part) over the real host: a report with a juvenile suspect is "not found" through
/// <c>/api/v1</c>, by id and by number, for an officer who took no part in it (D17), and opens for a supervisor, who holds
/// <c>restricted.juvenile</c>. Both the refused attempts and the open write their D22 rows, from the API.
/// </summary>
public sealed class RestrictedRecordApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_juvenile_report_is_not_found_over_the_api_for_an_officer_who_took_no_part_and_each_look_is_recorded()
    {
        var agency = Guid.NewGuid();
        var suspect = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Suspect", "Suspect");
        using var author = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var bornAt = DateTime.UtcNow.Date.AddYears(-14).ToString("yyyy-MM-dd");
        var juvenile = (await JsonAsync(await author.PostAsync("/api/v1/names",
                new { nameType = "Person", lastOrBusinessName = $"Young{Guid.NewGuid():N}"[..20], firstName = "Sam", dateOfBirth = bornAt }),
            HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var incidentId = await CreateIncidentAsync(author);
        await JsonAsync(await author.PostAsync($"/api/v1/incidents/{incidentId}/persons", new { nameId = juvenile, roleId = suspect }), HttpStatusCode.Created);
        var number = (await JsonAsync(await author.GetAsync($"/api/v1/incidents/{incidentId}"))).GetProperty("recordNumber").GetInt64();

        var outsiderAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using (var outsider = await host.SignedInAsync(outsiderAccount))
        {
            await Problem.ReadAsync(await outsider.GetAsync($"/api/v1/incidents/{incidentId}"), HttpStatusCode.NotFound);
            await Problem.ReadAsync(await outsider.GetAsync($"/api/v1/incidents/by-number/{number}"), HttpStatusCode.NotFound);
        }

        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using (var supervisor = await host.SignedInAsync(supervisorAccount))
            Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync($"/api/v1/incidents/{incidentId}")).StatusCode);

        var refused = (await host.AuditRowsForAsync(outsiderAccount.UserId)).Where(r => r.EventType == IRestrictedRecordAccessLog.Refused).ToList();
        Assert.Equal(2, refused.Count);
        Assert.All(refused, r =>
        {
            Assert.Equal(incidentId, r.AggregateId);
            Assert.Equal(AuditSources.Api, r.Source);
            Assert.Equal(AuditOutcomes.Denied, r.Outcome);
        });

        var opened = Assert.Single(await host.AuditRowsForAsync(supervisorAccount.UserId), r => r.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.Equal(incidentId, opened.AggregateId);
        Assert.Equal(number, opened.RecordNumber);
        Assert.Equal(AuditSources.Api, opened.Source);
        var record = JsonDocument.Parse(opened.Payload).RootElement.GetProperty("Records")[0];
        Assert.Equal(Permissions.RestrictedJuvenile, record.GetProperty("QualifiedBy")[0].GetString());
    }
}
