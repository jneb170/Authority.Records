using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.4 over the real host: a request through <c>/api/v1</c> passes through the same audited pipeline as a page,
/// and its row says it came from the API. A refused request is recorded as well, as CJIS AU-2 c asks.
/// </summary>
public sealed class ApiAuditTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_read_through_the_api_is_audited_as_coming_from_the_api()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var created = await client.PostAsync("/api/v1/incidents", new { localNum = "L-1", description = "Theft from a parked car", cfsNum = "CFS-77" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/incidents/{id}")).StatusCode);

        var rows = await host.AuditRowsForAsync(officer.UserId);
        var view = Assert.Single(rows, r => r.Category == "View" && r.RequestName == "GetIncidentByIdQuery" && r.AggregateId == id);
        Assert.Equal(AuditSources.Api, view.Source);
        Assert.Equal(AuditOutcomes.Succeeded, view.Outcome);
        Assert.Equal(ApiTestHost.AgencyA, view.AgencyId);
        // The create recorded its change; the change rows carry the API as their source too.
        Assert.Contains(rows, r => r.Category == "Change" && r.Source == AuditSources.Api && r.CorrelationId is not null);
    }

    [Fact]
    public async Task A_refused_request_through_the_api_is_recorded()
    {
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher);
        using var client = await host.SignedInAsync(dispatcher);

        var refused = await client.PostAsync("/api/v1/incidents", new { localNum = "L-2", description = "Not allowed", cfsNum = "CFS-78" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var row = Assert.Single(await host.AuditRowsForAsync(dispatcher.UserId), r => r.Outcome == AuditOutcomes.Denied);
        Assert.Equal("CreateIncidentCommand", row.RequestName);
        Assert.Equal(AuditSources.Api, row.Source);
        Assert.Equal("Warning", row.Severity);
    }
}
