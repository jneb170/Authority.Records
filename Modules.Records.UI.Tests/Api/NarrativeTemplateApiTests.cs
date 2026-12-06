using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An agency's narrative templates through the HTTP API (roadmap 2.4): who may manage them (admin.picklists), who may
/// read the ones offered to a writer (picklist.read), that they follow the caller's own agency, how offense codes pick
/// them, and that a template's text never reaches an audit row.
/// </summary>
public sealed class NarrativeTemplateApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static object Body(string name, string[] codes, string text = "Summary:\n[what happened]") => new { name, offenseCodes = codes, text };

    private static string Unique(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..Math.Min(40, prefix.Length + 9)];

    [Fact]
    public async Task Admin_AddsChangesAndSwitchesOff_AndAWriterIsOfferedTheMatchingActiveOnes()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var burglary = Unique("Burglary");
        var general = Unique("General");
        var assault = Unique("Assault");

        var added = await JsonAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(burglary, ["220", "23h", " 220 "])), HttpStatusCode.Created);
        var burglaryId = added.GetProperty("id").GetGuid();
        Assert.Equal(["220", "23H"], added.GetProperty("offenseCodes").EnumerateArray().Select(c => c.GetString()).ToArray());
        Assert.True(added.GetProperty("isActive").GetBoolean());
        await JsonAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(general, [])), HttpStatusCode.Created);
        await JsonAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(assault, ["13A"])), HttpStatusCode.Created);

        // A writer with the burglary code is offered the burglary template and the general one, not the assault one.
        var offered = await OfferedAsync(officer, "220");
        Assert.Contains(burglary, offered);
        Assert.Contains(general, offered);
        Assert.DoesNotContain(assault, offered);
        // With no code, only the templates for every report.
        var none = await OfferedAsync(officer);
        Assert.Contains(general, none);
        Assert.DoesNotContain(burglary, none);

        var changed = await JsonAsync(await admin.PutAsync($"/api/v1/narrative-templates/{burglaryId}", Body(burglary, ["13A"], "New text")));
        Assert.Equal("New text", changed.GetProperty("text").GetString());
        Assert.DoesNotContain(burglary, await OfferedAsync(officer, "220"));

        var off = await JsonAsync(await admin.PutAsync($"/api/v1/narrative-templates/{burglaryId}/active", new { isActive = false }));
        Assert.False(off.GetProperty("isActive").GetBoolean());
        Assert.DoesNotContain(burglary, await OfferedAsync(officer, "13A"));
        // The administrator's list still holds it, switched off.
        var all = await JsonAsync(await admin.GetAsync("/api/v1/narrative-templates"));
        Assert.Contains(all.EnumerateArray(), t => t.GetProperty("name").GetString() == burglary && !t.GetProperty("isActive").GetBoolean());
    }

    private static async Task<List<string?>> OfferedAsync(ApiClient client, params string[] codes)
    {
        var query = string.Join("&", codes.Select(c => $"offenseCode={c}"));
        var offered = await JsonAsync(await client.GetAsync("/api/v1/narrative-templates/for-report" + (query.Length > 0 ? "?" + query : "")));
        return offered.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
    }

    [Fact]
    public async Task WithoutAdminPicklists_ManagingIsRefused_ButTheOfferedListIsRead()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/narrative-templates")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.PostAsync("/api/v1/narrative-templates", Body(Unique("Mine"), []))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await officer.PutAsync($"/api/v1/narrative-templates/{Guid.NewGuid()}/active", new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync("/api/v1/narrative-templates/for-report?offenseCode=220")).StatusCode);
    }

    [Fact]
    public async Task AnotherAgencysAdmin_NeitherSeesNorChangesTheTemplate_AndItIsNotOffered()
    {
        using var adminA = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyA));
        using var adminB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId: ApiTestHost.AgencyB));
        using var officerB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agencyId: ApiTestHost.AgencyB));
        var name = Unique("Agency A only");
        var id = (await JsonAsync(await adminA.PostAsync("/api/v1/narrative-templates", Body(name, [])), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var listed = await JsonAsync(await adminB.GetAsync("/api/v1/narrative-templates"));
        Assert.DoesNotContain(listed.EnumerateArray(), t => t.GetProperty("id").GetGuid() == id);
        Assert.DoesNotContain(name, await OfferedAsync(officerB));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PutAsync($"/api/v1/narrative-templates/{id}", Body("Taken over", []))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PutAsync($"/api/v1/narrative-templates/{id}/active", new { isActive = false })).StatusCode);
        // Untouched for its own agency.
        var own = await JsonAsync(await adminA.GetAsync("/api/v1/narrative-templates"));
        Assert.Contains(own.EnumerateArray(), t => t.GetProperty("id").GetGuid() == id && t.GetProperty("isActive").GetBoolean() && t.GetProperty("name").GetString() == name);
    }

    [Fact]
    public async Task Refusals_Are400s_WithTheValidatorsFields()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var codes = await Problem.ReadAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(Unique("Bad code"), ["220", "ZZZ"])), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(codes));
        Assert.True(codes.GetProperty("errors").TryGetProperty("OffenseCodes", out _), codes.GetRawText());

        // A Group B code can never be on an incident report, so a template keyed to it would never be offered.
        await Problem.ReadAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(Unique("Group B"), ["90D"])), HttpStatusCode.BadRequest);

        var text = await Problem.ReadAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(Unique("No text"), [], "  ")), HttpStatusCode.BadRequest);
        Assert.True(text.GetProperty("errors").TryGetProperty("Text", out _), text.GetRawText());

        var name = await Problem.ReadAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(new string('n', 101), [])), HttpStatusCode.BadRequest);
        Assert.True(name.GetProperty("errors").TryGetProperty("Name", out _), name.GetRawText());
    }

    [Fact]
    public async Task TheTemplatesText_NeverReachesAnAuditRow_AndTheNameIsScrubbedAsTypedText()
    {
        var account = await host.CreateUserAsync(RoleNames.Admin);
        using var admin = await host.SignedInAsync(account);
        var marker = $"SECRET-PROMPT-{Guid.NewGuid():N}";
        var name = $"Welfare check {Guid.NewGuid():N}"[..30] + " 123-45-6789";

        await JsonAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(name, ["13A"], $"Prompt: {marker}")), HttpStatusCode.Created);

        Assert.Equal(0, await host.AuditRowsContainingAsync(marker));
        Assert.Equal(0, await host.AuditRowsContainingAsync("123-45-6789"));
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Contains(rows, r => r.Message.Contains("Narrative template"));
    }
}
