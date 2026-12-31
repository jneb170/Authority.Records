using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Digital evidence references through the HTTP API (roadmap 1.11 PR 8, D22) over the real host: a recording named on an incident,
/// read and withdrawn; who may, by role; every route's 401 and 404 for another agency's incident, and the 400 without the
/// antiforgery token; the 400s and 422s of what is typed; the routes working with the evidence module switched off, because they are
/// the report's; and the access rows naming the incident without the recording's id. What an incident's status, a restriction or a
/// pseudonym changes is <c>DigitalEvidenceReferenceTests</c>'s in the integration tests. Each test uses an agency of its own.
/// </summary>
public sealed class DigitalEvidenceApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private static string Route(Guid incident) => $"/api/v1/incidents/{incident}/digital-evidence";

    private static object Recording(string externalId = "AX-2026-0001", string systemCode = "BodyWornCamera", string categoryCode = "Arrest",
        string? capturedAt = "2026-11-19T21:15:00-06:00", string? sha256 = null) => new { systemCode, externalId, categoryCode, capturedAt, sha256 };

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected) => Problem.Code(await Problem.ReadAsync(response, expected));

    /// <summary>A new agency with the evidence picklists, an officer of it signed in, and an incident of theirs.</summary>
    private async Task<(Guid Agency, TestAccount Account, ApiClient Officer, Guid Incident)> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        using (var tech = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.EvidenceTechnician, agency)))
            await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        var officer = await host.SignedInAsync(account);
        return (agency, account, officer, await CreateIncidentAsync(officer));
    }

    private static async Task<Guid> AddAsync(ApiClient client, Guid incident, object? recording = null) =>
        (await JsonAsync(await client.PostAsync(Route(incident), recording ?? Recording()), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    [Fact]
    public async Task An_officer_names_a_recording_reads_it_and_withdraws_it()
    {
        var (_, account, officer, incident) = await NewAgencyAsync();
        using var scope = officer;
        var id = await AddAsync(officer, incident, Recording(sha256: Hash.ToUpperInvariant()));

        var read = Assert.Single((await JsonAsync(await officer.GetAsync(Route(incident)))).EnumerateArray());
        Assert.Equal((id, "BodyWornCamera", "AX-2026-0001", "Arrest"), (read.GetProperty("id").GetGuid(), read.GetProperty("systemCode").GetString(),
            read.GetProperty("externalId").GetString(), read.GetProperty("categoryCode").GetString()));
        Assert.Equal((new DateTime(2026, 11, 20, 3, 15, 0, DateTimeKind.Utc), Hash, account.UserId), (read.GetProperty("capturedAtUtc").GetDateTime().ToUniversalTime(),
            read.GetProperty("sha256").GetString(), read.GetProperty("recordedByUserId").GetGuid()));
        Assert.False(read.GetProperty("externalIdWithheld").GetBoolean());

        Assert.Equal("digital-evidence.duplicate", await CodeAsync(await officer.PostAsync(Route(incident), Recording()), (HttpStatusCode)422));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{Route(incident)}/{id}/withdraw", new { reason = "Belongs to another report." })).StatusCode);
        Assert.Equal("digital-evidence.withdrawn",
            await CodeAsync(await officer.PostAsync($"{Route(incident)}/{id}/withdraw", new { reason = "Belongs to another report." }), (HttpStatusCode)422));

        Assert.Empty((await JsonAsync(await officer.GetAsync(Route(incident)))).EnumerateArray());
        var withdrawn = Assert.Single((await JsonAsync(await officer.GetAsync($"{Route(incident)}?includeWithdrawn=true"))).EnumerateArray());
        Assert.Equal(("Belongs to another report.", JsonValueKind.Null), (withdrawn.GetProperty("withdrawalReason").GetString(), withdrawn.GetProperty("link").ValueKind));

        // Every access row names the incident, and none says the recording's id, its hash or the reason, which only the old and new
        // values hold (the hash not even there).
        var rows = await host.AuditRowsForAsync(account.UserId);
        foreach (var request in new[] { "AddDigitalEvidenceReferenceCommand", "WithdrawDigitalEvidenceReferenceCommand", "GetDigitalEvidenceReferencesQuery" })
        {
            var ofRequest = rows.Where(r => r.RequestName == request).ToList();
            Assert.NotEmpty(ofRequest);
            Assert.All(ofRequest, r => Assert.Equal(("Incident", incident), (r.RecordType, r.AggregateId)));
        }
        Assert.Equal(AuditOutcomes.Rejected, rows.Last(r => r.RequestName == "WithdrawDigitalEvidenceReferenceCommand").Outcome);
        foreach (var typed in new[] { "AX-2026-0001", Hash, "Belongs to another report." })
            Assert.Equal(0, await host.AuditRowsSayingAsync(typed));
        Assert.True(await host.AuditRowsContainingAsync("Belongs to another report.") > 0);
        Assert.Equal(0, await host.AuditRowsContainingAsync(Hash));
    }

    [Theory]
    [InlineData(RoleNames.Investigator, HttpStatusCode.OK, true)]
    [InlineData(RoleNames.Supervisor, HttpStatusCode.OK, true)]
    [InlineData(RoleNames.Records, HttpStatusCode.OK, true)]
    [InlineData(RoleNames.EvidenceTechnician, HttpStatusCode.OK, false)]
    [InlineData(RoleNames.Command, HttpStatusCode.OK, false)]
    [InlineData(RoleNames.Analyst, HttpStatusCode.OK, false)]
    [InlineData(RoleNames.Auditor, HttpStatusCode.Forbidden, false)]
    [InlineData(RoleNames.Dispatcher, HttpStatusCode.NotFound, false)] // records.read for the indices, and no incident
    public async Task Reading_takes_records_read_and_the_incident_and_changing_records_write(string role, HttpStatusCode reads, bool writes)
    {
        var (agency, _, officer, incident) = await NewAgencyAsync();
        using var scope = officer;
        var id = await AddAsync(officer, incident);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency));

        var list = await client.GetAsync(Route(incident));
        var add = await client.PostAsync(Route(incident), Recording("AX-2"));
        var withdraw = await client.PostAsync($"{Route(incident)}/{id}/withdraw", new { reason = "Wrong recording." });

        if (reads == HttpStatusCode.OK)
            Assert.Single((await JsonAsync(list)).EnumerateArray());
        else
            Assert.Equal(reads == HttpStatusCode.NotFound ? "not-found" : "forbidden", await CodeAsync(list, reads));
        if (writes)
        {
            Assert.Equal((HttpStatusCode.Created, HttpStatusCode.NoContent), (add.StatusCode, withdraw.StatusCode));
        }
        else
        {
            Assert.Equal("forbidden", await CodeAsync(add, HttpStatusCode.Forbidden));
            Assert.Equal("forbidden", await CodeAsync(withdraw, HttpStatusCode.Forbidden));
        }
    }

    [Fact]
    public async Task Another_agencys_incident_is_not_found_and_a_reference_only_on_its_own()
    {
        var (_, _, officer, incident) = await NewAgencyAsync();
        using var scope = officer;
        var id = await AddAsync(officer, incident);
        var (_, _, theirs, theirIncident) = await NewAgencyAsync();
        using var theirScope = theirs;

        foreach (var response in new[]
                 {
                     await theirs.GetAsync(Route(incident)),
                     await theirs.PostAsync(Route(incident), Recording("AX-2")),
                     await theirs.PostAsync($"{Route(incident)}/{id}/withdraw", new { reason = "Not theirs." }),
                     await theirs.PostAsync($"{Route(theirIncident)}/{id}/withdraw", new { reason = "Not theirs." }),
                     await officer.PostAsync($"{Route(await CreateIncidentAsync(officer))}/{id}/withdraw", new { reason = "Not on it." }),
                 })
        {
            Assert.Equal("not-found", await CodeAsync(response, HttpStatusCode.NotFound));
        }
        Assert.Single((await JsonAsync(await officer.GetAsync(Route(incident)))).EnumerateArray());
    }

    [Fact]
    public async Task What_is_typed_wrongly_is_refused_on_its_field_and_nothing_is_added()
    {
        var (_, _, officer, incident) = await NewAgencyAsync();
        using var scope = officer;
        foreach (var (recording, field) in new[]
                 {
                     (Recording(externalId: "   "), "externalId"),
                     (Recording(externalId: new string('A', 101)), "externalId"),
                     (Recording(systemCode: ""), "systemCode"),
                     (Recording(categoryCode: ""), "categoryCode"),
                     (Recording(capturedAt: null), "capturedAt"),
                     (Recording(capturedAt: "2099-01-01T00:00:00Z"), "capturedAtUtc"),
                     (Recording(sha256: "abc"), "sha256"),
                 })
        {
            var refused = await Problem.ReadAsync(await officer.PostAsync(Route(incident), recording), HttpStatusCode.BadRequest);
            Assert.Contains(field, refused.GetProperty("errors").EnumerateObject().Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        }
        Assert.Equal("digital-evidence.system", await CodeAsync(await officer.PostAsync(Route(incident), Recording(systemCode: "Nowhere")), (HttpStatusCode)422));
        Assert.Equal("digital-evidence.category", await CodeAsync(await officer.PostAsync(Route(incident), Recording(categoryCode: "Nothing")), (HttpStatusCode)422));
        Assert.Empty((await JsonAsync(await officer.GetAsync(Route(incident)))).EnumerateArray());
    }

    [Fact]
    public async Task Without_a_session_401_and_without_the_antiforgery_token_400()
    {
        var (_, _, officer, incident) = await NewAgencyAsync();
        using var scope = officer;
        var id = await AddAsync(officer, incident);
        using var nobody = host.NewClient();
        foreach (var response in new[]
                 {
                     await nobody.GetAsync(Route(incident)),
                     await nobody.PostAsync(Route(incident), Recording("AX-2")),
                     await nobody.PostAsync($"{Route(incident)}/{id}/withdraw", new { reason = "Nobody's." }),
                 })
        {
            Assert.Equal("unauthenticated", await CodeAsync(response, HttpStatusCode.Unauthorized));
        }

        Assert.Equal("antiforgery", await CodeAsync(
            await officer.SendAsync(HttpMethod.Post, Route(incident), Recording("AX-2"), withToken: false), HttpStatusCode.BadRequest));
        Assert.Equal("antiforgery", await CodeAsync(
            await officer.SendAsync(HttpMethod.Post, $"{Route(incident)}/{id}/withdraw", new { reason = "No token." }, withToken: false), HttpStatusCode.BadRequest));
        Assert.Equal(id, Assert.Single((await JsonAsync(await officer.GetAsync($"{Route(incident)}?includeWithdrawn=true"))).EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task The_references_are_the_reports_and_stay_with_the_evidence_module_switched_off()
    {
        var (agency, _, officer, incident) = await NewAgencyAsync();
        using var scope = officer;
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = false, expectedVersion = 0 })).StatusCode);

        var id = await AddAsync(officer, incident);
        Assert.Single((await JsonAsync(await officer.GetAsync(Route(incident)))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{Route(incident)}/{id}/withdraw", new { reason = "Wrong recording." })).StatusCode);
    }
}
