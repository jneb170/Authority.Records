using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.20R, D25 over the real host: <c>GET /api/v1/retention/records/{type}/{id}</c>. Which records keep one another and what a
/// reader is told of those they may not see is <c>RetentionStatusFlowTests</c>.
/// </summary>
public sealed class RetentionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static string Status(string type, Guid id) => $"/api/v1/retention/records/{type}/{id}";

    [Fact]
    public async Task A_record_reads_as_kept_until_the_agency_sets_a_period_and_then_says_when_it_ends()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var incident = await CreateIncidentAsync(officer);
        await host.SetIncidentStatusAsync(incident, RecordStatus.Closed);

        foreach (var type in new[] { "incidents", "incident" })
        {
            var kept = await JsonAsync(await clerk.GetAsync(Status(type, incident)));
            Assert.Equal(("Incident", incident, "Kept"),
                (kept.GetProperty("recordType").GetString(), kept.GetProperty("recordId").GetGuid(), kept.GetProperty("standing").GetString()));
            // Nothing says why.
            foreach (var name in new[] { "series", "band", "countsFrom", "countsFromRecord", "countsFromEvent", "periodEndsOn", "scheduleItem" })
                Assert.Equal(JsonValueKind.Null, kept.GetProperty(name).ValueKind);
        }

        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyState, "OK");
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.RecordsRetentionRulesIncidents, "N=3y|PS-3");
        var told = await JsonAsync(await clerk.GetAsync(Status("incidents", incident)));
        Assert.Equal(("NotYet", "IncidentFamily", "N", "Incident", "PS-3"),
            (told.GetProperty("standing").GetString(), told.GetProperty("series").GetString(), told.GetProperty("band").GetString(),
                told.GetProperty("countsFromRecord").GetString(), told.GetProperty("scheduleItem").GetString()));
        var from = DateOnly.Parse(told.GetProperty("countsFrom").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(from.AddYears(3).AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), told.GetProperty("periodEndsOn").GetString());
        Assert.DoesNotContain("Texas", told.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_needs_retention_read_and_sight_of_the_record()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid()));
        var incident = await CreateIncidentAsync(officer);

        await Problem.ReadAsync(await officer.GetAsync(Status("incidents", incident)), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await stranger.GetAsync(Status("incidents", incident)), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await clerk.GetAsync(Status("incidents", Guid.NewGuid())), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await clerk.GetAsync(Status("arrests", incident)), HttpStatusCode.NotFound);
        foreach (var type in new[] { "cases", "names", "nothing" })
            await Problem.ReadAsync(await clerk.GetAsync(Status(type, incident)), HttpStatusCode.BadRequest);

        // Marked Internal, it is as one that does not exist to a clerk who has no part in it, and still the supervisor's.
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync(Status("incidents", incident))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/records/incidents/{incident}/restrictions",
            new { category = "Internal", reason = "An employee." })).StatusCode);
        await Problem.ReadAsync(await clerk.GetAsync(Status("incidents", incident)), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync(Status("incidents", incident))).StatusCode);
    }
}
