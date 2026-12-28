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

    /// <summary>
    /// Roadmap 1.20 PR 7a (3.3 D18): every read under <c>/arrests/{id}</c> the contract lists answers for a sealed arrest what it answers
    /// for an id nothing has, byte for byte but for the id asked and the trace id: to its writer, a records supervisor, command staff and
    /// the administrator alike. The writes a reader could try first answer alike too.
    /// </summary>
    [Fact]
    public async Task A_sealed_arrests_routes_answer_as_an_unknown_id_to_everybody_but_the_custodian()
    {
        var agency = Guid.NewGuid();
        var authorAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var author = await host.SignedInAsync(authorAccount);
        var arrestId = await CreateArrestAsync(author);
        var number = (await JsonAsync(await author.GetAsync($"/api/v1/arrests/{arrestId}"))).GetProperty("recordNumber").GetInt64();
        await host.RestrictRecordAsync(arrestId, RestrictableRecordTypes.Arrest, agency, RecordRestrictions.Sealed, removeGrants: false);

        var reads = ReadsOfAnArrest();
        Assert.True(reads.Count > 10, $"The contract lists {reads.Count} reads of an arrest.");
        var missing = Guid.NewGuid();

        async Task SameAsync(ApiClient client, Func<Guid, long, Task<HttpResponseMessage>> ask, string what)
        {
            var (hidden, unknown) = (await ask(arrestId, number), await ask(missing, 987_654_321));
            Assert.True(unknown.StatusCode == hidden.StatusCode, $"{what}: {(int)hidden.StatusCode} for the sealed arrest, {(int)unknown.StatusCode} for an unknown id.");
            Assert.Equal(await BodyAsync(unknown, missing, 987_654_321), await BodyAsync(hidden, arrestId, number));
        }

        async Task HiddenFromAsync(ApiClient client, string role)
        {
            foreach (var read in reads)
                await SameAsync(client, (id, _) => client.GetAsync(read.Replace("{id}", id.ToString())), $"{role}, GET {read}");
            await SameAsync(client, (_, no) => client.GetAsync($"/api/v1/arrests/by-number/{no}"), $"{role}, by number");
            await SameAsync(client, (id, _) => client.PostAsync($"/api/v1/arrests/{id}/lock"), $"{role}, lock");
            await SameAsync(client, (id, _) => client.PostAsync($"/api/v1/arrests/{id}/report", new { }), $"{role}, report");
            await SameAsync(client, (id, _) => client.DeleteAsync($"/api/v1/arrests/{id}"), $"{role}, delete");
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/arrests/{arrestId}")).StatusCode);
        }

        await HiddenFromAsync(author, "its writer");
        foreach (var role in new[] { RoleNames.RecordsSupervisor, RoleNames.Command, RoleNames.Admin })
        {
            using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
            await HiddenFromAsync(client, role);
        }
    }

    /// <summary>The paths of the committed contract that read one arrest, or a part of it, by its id alone.</summary>
    private static List<string> ReadsOfAnArrest()
    {
        using var contract = JsonDocument.Parse(File.ReadAllText(OpenApiSnapshotTests.SnapshotPath()));
        return contract.RootElement.GetProperty("paths").EnumerateObject()
            .Where(p => p.Name.StartsWith("/api/v1/arrests/{id}", StringComparison.Ordinal) && p.Name.Count(c => c == '{') == 1 && p.Value.TryGetProperty("get", out _))
            .Select(p => p.Name).ToList();
    }

    /// <summary>The body without its trace id, and with the id and number asked for written as such: they are the asker's own.</summary>
    private static async Task<string> BodyAsync(HttpResponseMessage response, Guid id, long number) =>
        Problem.WithoutTrace(await response.Content.ReadAsStringAsync())
            .Replace(id.ToString(), "(id)", StringComparison.OrdinalIgnoreCase)
            .Replace(number.ToString(System.Globalization.CultureInfo.InvariantCulture), "(number)", StringComparison.Ordinal);
}
