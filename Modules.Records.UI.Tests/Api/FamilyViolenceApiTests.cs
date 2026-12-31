using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>Post-MVP item 7: the incident's family violence section over HTTP.</summary>
public sealed class FamilyViolenceApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private sealed record Scene(ApiClient Officer, Guid UserId, Guid Agency, Guid IncidentId, Guid Victim, string LastName)
    {
        public string Path => $"/api/v1/incidents/{IncidentId}/family-violence";
    }

    /// <summary>An incident of 2:30 PM on 20 November 2026 with one victim.</summary>
    private async Task<Scene> SceneAsync()
    {
        var agency = Guid.NewGuid();
        var role = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "V", "Victim");
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        var officer = await host.SignedInAsync(account);
        var incidentId = await CreateCompleteIncidentAsync(officer);
        var last = $"Person{Guid.NewGuid():N}"[..20];
        var added = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/persons",
            new { nameId = await CreatePersonAsync(officer, last), roleId = role }), HttpStatusCode.Created);
        return new(officer, account.UserId, agency, incidentId, added.GetProperty("involvementId").GetGuid(), last);
    }

    [Fact]
    public async Task TheSection_IsSavedUnderTheLock_AndReadBackWithItsLawAndNoName()
    {
        var scene = await SceneAsync();
        using var officer = scene.Officer;

        var empty = await JsonAsync(await officer.GetAsync(scene.Path));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, 0), (empty.GetProperty("answer").ValueKind, empty.GetProperty("version").ValueKind, empty.GetProperty("victims").GetArrayLength()));
        Assert.Equal(["Yes", "Possible", "No"], empty.GetProperty("choices").GetProperty("answers").EnumerateArray().Select(c => c.GetProperty("code").GetString()));

        var victim = new { involvementId = scene.Victim, noticeGivenAt = new { at = "2026-11-20T15:10:00" }, breathingImpeded = true, injury = "Visible" };
        var section = new { answer = "Yes", childrenPresent = false, deadlyWeapon = true, victims = new[] { victim } };
        await host.SetIncidentStatusAsync(scene.IncidentId, RecordStatus.Open);
        Assert.StartsWith("record.lock.required", Problem.Code(await Problem.ReadAsync(await officer.PutAsync(scene.Path, section), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{scene.IncidentId}/lock")).StatusCode);

        var response = await officer.PutAsync(scene.Path, section);
        var saved = await JsonAsync(response);
        Assert.DoesNotContain(scene.LastName, await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var row = Assert.Single(saved.GetProperty("victims").EnumerateArray());
        Assert.Equal((scene.Victim, "Victim", "2026-11-20T15:10:00", "CST"), (row.GetProperty("involvementId").GetGuid(), row.GetProperty("roleLabel").GetString(),
            row.GetProperty("noticeGivenAt").GetProperty("at").GetString(), row.GetProperty("noticeGivenAt").GetProperty("zone").GetString()));
        Assert.True(saved.GetProperty("orderMandatory").GetBoolean());
        Assert.Equal("Code of Criminal Procedure art. 5.04(b)", saved.GetProperty("law").GetProperty("notice").GetString());
        Assert.Equal(saved.GetRawText(), (await JsonAsync(await officer.GetAsync(scene.Path))).GetRawText());

        // Sent again as if nobody had answered: someone else's section is not written over.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(await officer.PutAsync(scene.Path, section), HttpStatusCode.Conflict)));

        var rows = await host.AuditRowsForAsync(scene.UserId);
        var requests = rows.Where(r => r.RequestName == "SaveFamilyViolenceCommand" && r.AggregateId == scene.IncidentId).ToList();
        Assert.NotEmpty(requests);
        foreach (var said in new[] { "breathing", "Visible", scene.Victim.ToString(), scene.LastName })
            Assert.All(requests, r => Assert.DoesNotContain(said, $"{r.Message} {r.Payload}", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Roadmap 4.13, entry by type: what the page asks before there is a report is what the saved report's section asks.</summary>
    [Fact]
    public async Task ForEntry_SaysWhatTheSectionAsks_WithNoReport_AndCitesNoLawOutsideTexas()
    {
        const string forEntry = "/api/v1/incidents/family-violence/for-entry";
        var scene = await SceneAsync();
        using var officer = scene.Officer;

        var asked = await JsonAsync(await officer.GetAsync(forEntry));
        var saved = await JsonAsync(await officer.GetAsync(scene.Path));
        Assert.Equal(saved.GetProperty("choices").GetRawText(), asked.GetProperty("choices").GetRawText());
        Assert.Equal(("America/Chicago", true, false), (asked.GetProperty("timeZoneId").GetString(), asked.GetProperty("asksByStateLaw").GetBoolean(), asked.GetProperty("asksLethality").GetBoolean()));
        Assert.Contains("Code of Criminal Procedure", asked.GetProperty("law").GetProperty("report").GetString());
        Assert.Equal("Code of Criminal Procedure art. 2A.202", asked.GetProperty("assaultMilitaryLaw").GetString());
        var signs = asked.GetProperty("signRelationships").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.Contains("SE", signs);
        Assert.Contains("CO", signs);
        Assert.DoesNotContain("ST", signs);

        // It answers for whoever may start a report, and an agency elsewhere is told of no Texas article.
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, scene.Agency));
        await Problem.ReadAsync(await analyst.GetAsync(forEntry), HttpStatusCode.Forbidden);
        var elsewhere = Guid.NewGuid();
        await host.SetAgencySettingAsync(elsewhere, ConfigurationKeys.AgencyState, "OK");
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, elsewhere));
        var theirs = await JsonAsync(await other.GetAsync(forEntry));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, false), (theirs.GetProperty("law").ValueKind, theirs.GetProperty("assaultMilitaryLaw").ValueKind, theirs.GetProperty("asksByStateLaw").GetBoolean()));
        Assert.Contains("CO", theirs.GetProperty("signRelationships").EnumerateArray().Select(c => c.GetString()));
    }

    [Fact]
    public async Task ARefusedAnswer_IsA400OnItsField()
    {
        var scene = await SceneAsync();
        using var officer = scene.Officer;
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{scene.IncidentId}/lock")).StatusCode);

        async Task<string> FieldAsync(object body)
        {
            var problem = await Problem.ReadAsync(await officer.PutAsync(scene.Path, body), HttpStatusCode.BadRequest);
            return Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name;
        }

        Assert.Equal("answer", await FieldAsync(new { answer = "Maybe", victims = Array.Empty<object>() }), ignoreCase: true);
        // Before the incident, both a time and a reason, and somebody who is not on the report.
        Assert.Equal("victims[0].noticeGivenAt", await FieldAsync(new { answer = "Yes", victims = new[] { new { involvementId = scene.Victim, noticeGivenAt = new { at = "2026-11-19T15:10:00" } } } }), ignoreCase: true);
        Assert.Equal("victims[0].noticeNotGiven", await FieldAsync(new
        {
            answer = "Yes", victims = new[] { new { involvementId = scene.Victim, noticeGivenAt = new { at = "2026-11-20T15:10:00" }, noticeNotGiven = "Refused" } },
        }), ignoreCase: true);
        Assert.Equal("victims[0].involvementId", await FieldAsync(new { answer = "Yes", victims = new[] { new { involvementId = Guid.NewGuid(), injury = "None" } } }), ignoreCase: true);
        // A time with an offset is not a time on the record's clock, and a victim that is no object is not one.
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.PutAsync(scene.Path,
            new { answer = "Yes", victims = new[] { new { involvementId = scene.Victim, noticeGivenAt = new { at = "2026-11-20T15:10:00Z" } } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.PutAsync(scene.Path, new { answer = "Yes", victims = new object?[] { null } })).StatusCode);

        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await officer.GetAsync(scene.Path))).GetProperty("answer").ValueKind);
    }

    [Fact]
    public async Task AnotherAgencysSection_OrNoIncident_IsNotFound_AndAReaderCannotSave()
    {
        var scene = await SceneAsync();
        using var officer = scene.Officer;
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{scene.IncidentId}/lock")).StatusCode);
        await JsonAsync(await officer.PutAsync(scene.Path, new { answer = "Possible", victims = Array.Empty<object>() }));

        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        foreach (var response in new[]
        {
            await other.GetAsync(scene.Path), await other.PutAsync(scene.Path, new { answer = "No", victims = Array.Empty<object>() }),
            await officer.GetAsync($"/api/v1/incidents/{Guid.NewGuid()}/family-violence"),
            await officer.PutAsync($"/api/v1/incidents/{Guid.NewGuid()}/family-violence", new { answer = "No", victims = Array.Empty<object>() }),
        })
            Assert.DoesNotContain("Possible", (await Problem.ReadAsync(response, HttpStatusCode.NotFound)).GetRawText());

        using var reader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, scene.Agency));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsync(scene.Path, new { answer = "No", victims = Array.Empty<object>() })).StatusCode);
        Assert.Equal("Possible", (await JsonAsync(await officer.GetAsync(scene.Path))).GetProperty("answer").GetString());
    }
}
