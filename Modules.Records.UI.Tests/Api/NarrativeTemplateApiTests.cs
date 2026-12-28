using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An agency's narrative templates through the HTTP API (roadmap 2.4): who may manage them (admin.picklists), who may
/// read the ones offered to a writer (picklist.read), that they follow the caller's own agency, how offense codes pick
/// them, and that a template's text never reaches an audit row.
/// </summary>
public sealed class NarrativeTemplateApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    /// <param name="edition">The one a change is made from; a new template has none.</param>
    private static object Body(string name, string[] codes, string text = "Summary:\n[what happened]", int? edition = null) =>
        new { name, offenseCodes = codes, text, edition };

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

        var changed = await JsonAsync(await admin.PutAsync($"/api/v1/narrative-templates/{burglaryId}", Body(burglary, ["13A"], "New text", edition: 1)));
        Assert.Equal("New text", changed.GetProperty("text").GetString());
        // Made again from the first copy, it would write over what is there now; without its edition nobody can tell.
        var stale = await Problem.ReadAsync(
            await admin.PutAsync($"/api/v1/narrative-templates/{burglaryId}", Body(burglary, ["220"], edition: 1)), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));
        await Problem.ReadAsync(await admin.PutAsync($"/api/v1/narrative-templates/{burglaryId}", Body(burglary, ["220"])), HttpStatusCode.BadRequest);
        Assert.DoesNotContain(burglary, await OfferedAsync(officer, "220"));

        var off = await JsonAsync(await admin.PutAsync($"/api/v1/narrative-templates/{burglaryId}/active", new { isActive = false }));
        Assert.False(off.GetProperty("isActive").GetBoolean());
        Assert.DoesNotContain(burglary, await OfferedAsync(officer, "13A"));
        // The administrator's list still holds it, switched off.
        var all = await JsonAsync(await admin.GetAsync("/api/v1/narrative-templates"));
        Assert.Contains(all.EnumerateArray(), t => t.GetProperty("name").GetString() == burglary && !t.GetProperty("isActive").GetBoolean());
    }

    /// <summary>
    /// Post-MVP item 12: a template names the kind of narrative it starts by the value of an item of the Narrative Kind list, and
    /// the writer's list carries it, so the form gives the narrative this agency's item of that value.
    /// </summary>
    [Fact]
    public async Task ATemplate_NamesAKindByItsValue_WhichTheWritersListCarries_AndASaveWithoutOneClearsIt()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var name = Unique("Witness");

        var added = await JsonAsync(await admin.PostAsync("/api/v1/narrative-templates",
            new { name, offenseCodes = Array.Empty<string>(), text = "Said:", kind = $" {NarrativeKinds.Statement} " }), HttpStatusCode.Created);
        var id = added.GetProperty("id").GetGuid();
        Assert.Equal(NarrativeKinds.Statement, added.GetProperty("kind").GetString());
        var offered = (await JsonAsync(await officer.GetAsync("/api/v1/narrative-templates/for-report"))).EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == name);
        Assert.Equal(NarrativeKinds.Statement, offered.GetProperty("kind").GetString());

        var tooLong = await Problem.ReadAsync(await admin.PutAsync($"/api/v1/narrative-templates/{id}",
            new { name, offenseCodes = Array.Empty<string>(), text = "Said:", kind = new string('k', 101), edition = 1 }), HttpStatusCode.BadRequest);
        Assert.True(tooLong.GetProperty("errors").TryGetProperty("Kind", out _), tooLong.GetRawText());

        var cleared = await JsonAsync(await admin.PutAsync($"/api/v1/narrative-templates/{id}",
            new { name, offenseCodes = Array.Empty<string>(), text = "Said:", edition = 1 }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("kind").ValueKind);
    }

    [Fact]
    public async Task ARolesARegionsAndAPersonsOwnTemplate_NameAKindToo_AndASaveWithoutOneClearsIt()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        // A jurisdiction administrator is an Admin with no home agency.
        using var regionAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        await KeepsAKindAsync(admin, "/api/v1/narrative-templates", RoleNames.Officer);
        await KeepsAKindAsync(regionAdmin, "/api/v1/region/narrative-templates");
        await KeepsAKindAsync(officer, "/api/v1/me/narrative-templates");

        async Task KeepsAKindAsync(ApiClient holder, string route, string? role = null)
        {
            var name = Unique("Statement");
            // Who a template is for is said once, when it is added.
            object Sent(string? kind, int? edition = null) =>
                new { name, offenseCodes = Array.Empty<string>(), text = "Said:", role = edition is null ? role : null, kind, edition };
            async Task<string?> OfferedKindAsync() => (await JsonAsync(await officer.GetAsync("/api/v1/narrative-templates/for-report"))).EnumerateArray()
                .Single(t => t.GetProperty("name").GetString() == name).GetProperty("kind").GetString();

            var added = await JsonAsync(await holder.PostAsync(route, Sent(NarrativeKinds.Statement)), HttpStatusCode.Created);
            Assert.Equal(NarrativeKinds.Statement, added.GetProperty("kind").GetString());
            Assert.Equal(NarrativeKinds.Statement, await OfferedKindAsync());

            // The kind alone changed is a change: the template has a new edition, and the holder's own page says the new one.
            var id = added.GetProperty("id").GetGuid();
            var changed = await JsonAsync(await holder.PutAsync($"{route}/{id}", Sent(NarrativeKinds.FollowUp, edition: 1)));
            Assert.Equal((NarrativeKinds.FollowUp, 2), (changed.GetProperty("kind").GetString(), changed.GetProperty("edition").GetInt32()));
            var page = await JsonAsync(await holder.GetAsync(route));
            var listed = (page.ValueKind == JsonValueKind.Array ? page : page.GetProperty("templates")).EnumerateArray()
                .Single(t => t.GetProperty("id").GetGuid() == id);
            Assert.Equal(NarrativeKinds.FollowUp, listed.GetProperty("kind").GetString());
            Assert.Equal(NarrativeKinds.FollowUp, await OfferedKindAsync());

            await JsonAsync(await holder.PutAsync($"{route}/{id}", Sent(null, edition: 2)));
            Assert.Null(await OfferedKindAsync());
        }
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
        Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/narrative-templates/roles")).StatusCode);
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
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PutAsync($"/api/v1/narrative-templates/{id}", Body("Taken over", [], edition: 1))).StatusCode);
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

    // ---- Region, role and personal templates (roadmap 3.11, D32) ----

    /// <summary>A Supervisor manages the templates and does not hold admin.roles, which the Roles page's own list needs.</summary>
    [Fact]
    public async Task TheRolesATemplateCanBeFor_AreReadWithoutAdminRoles()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));

        var roles = await JsonAsync(await supervisor.GetAsync("/api/v1/narrative-templates/roles"));
        Assert.Contains(roles.EnumerateArray(), r => r.GetProperty("role").GetString() == RoleNames.Investigator && r.GetProperty("name").GetString() == "Investigator");
        Assert.DoesNotContain(roles.EnumerateArray(), r => r.GetProperty("role").GetString() == RoleNames.Super);
    }

    [Fact]
    public async Task ARolesTemplate_IsManagedBesideTheAgencys_AndNamesItsRole()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var investigator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator));
        var (name, agencys) = (Unique("Follow-up"), Unique("Everybody"));

        var added = await JsonAsync(await admin.PostAsync("/api/v1/narrative-templates",
            new { name, offenseCodes = Array.Empty<string>(), text = "Lead:\n[what]", role = RoleNames.Investigator }), HttpStatusCode.Created);
        Assert.Equal(("Role", RoleNames.Investigator, "Investigator"),
            (added.GetProperty("from").GetString(), added.GetProperty("role").GetString(), added.GetProperty("roleName").GetString()));
        Assert.Contains(name, await OfferedAsync(investigator));
        Assert.DoesNotContain(name, await OfferedAsync(officer));

        // The agency's own, hidden from one role, then from nobody.
        var id = (await JsonAsync(await admin.PostAsync("/api/v1/narrative-templates", Body(agencys, [])), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/narrative-templates/{id}/hidden", new { hidden = true, role = RoleNames.Officer })).StatusCode);
        Assert.DoesNotContain(agencys, await OfferedAsync(officer));
        Assert.Contains(agencys, await OfferedAsync(investigator));
        var listed = (await JsonAsync(await admin.GetAsync("/api/v1/narrative-templates"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == id);
        Assert.Equal([RoleNames.Officer], listed.GetProperty("hiddenForRoles").EnumerateArray().Select(r => r.GetString()));
        Assert.False(listed.GetProperty("hidden").GetBoolean());

        await Problem.ReadAsync(await admin.PutAsync($"/api/v1/narrative-templates/{id}/hidden", new { hidden = true }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PutAsync($"/api/v1/narrative-templates/{id}/hidden", new { role = RoleNames.Officer }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PostAsync("/api/v1/narrative-templates",
            new { name, offenseCodes = Array.Empty<string>(), text = "T", role = "NoSuchRole" }), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await officer.PutAsync($"/api/v1/narrative-templates/{id}/hidden", new { hidden = false, role = RoleNames.Officer })).StatusCode);
    }

    [Fact]
    public async Task ThePersonsOwn_IsTheirsAlone_AndIsChangedHiddenAndDeletedThroughTheirOwnRoutes()
    {
        const string mine = "/api/v1/me/narrative-templates";
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var partner = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor));
        var name = Unique("My own");

        var id = (await JsonAsync(await officer.PostAsync(mine, Body(name, ["220"])), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Contains(name, await OfferedAsync(officer, "220"));
        Assert.DoesNotContain(name, await OfferedAsync(partner, "220"));
        Assert.Equal(HttpStatusCode.NotFound, (await partner.PutAsync($"{mine}/{id}", Body("Taken over", [], edition: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await partner.DeleteAsync($"{mine}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.PutAsync($"{mine}/{id}/hidden", new { hidden = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.GetAsync(mine)).StatusCode);

        var page = await JsonAsync(await officer.GetAsync(mine));
        Assert.True(page.GetProperty("ownAllowed").GetBoolean());
        Assert.True(page.GetProperty("canSave").GetBoolean());
        Assert.Equal("User", page.GetProperty("templates").EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == id).GetProperty("from").GetString());

        await JsonAsync(await officer.PutAsync($"{mine}/{id}", Body(name, ["13A"], edition: 1)));
        Assert.DoesNotContain(name, await OfferedAsync(officer, "220"));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{mine}/{id}")).StatusCode);
        Assert.DoesNotContain(name, await OfferedAsync(officer, "13A"));
        Assert.Equal(HttpStatusCode.NotFound, (await officer.DeleteAsync($"{mine}/{id}")).StatusCode);
    }

    [Fact]
    public async Task TheRegionsRoutes_AreRefusedToAnAgencysAdmin_AndServeAJurisdictionAdministrator()
    {
        const string region = "/api/v1/region/narrative-templates";
        using var agencyAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        Assert.Equal(HttpStatusCode.Forbidden, (await agencyAdmin.GetAsync(region)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agencyAdmin.PostAsync(region, Body("Region", []))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agencyAdmin.PutAsync($"{region}/{Guid.NewGuid()}/active", new { isActive = false })).StatusCode);

        // A jurisdiction administrator is an Admin with no home agency.
        using var regionAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.Empty));
        var name = Unique("Region's");
        var id = (await JsonAsync(await regionAdmin.PostAsync(region, Body(name, [])), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        Assert.Contains(name, await OfferedAsync(officer));

        // The agency hides it and cannot change it.
        Assert.Equal(HttpStatusCode.NotFound, (await agencyAdmin.PutAsync($"/api/v1/narrative-templates/{id}", Body("Taken over", [], edition: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await agencyAdmin.PutAsync($"/api/v1/narrative-templates/{id}/hidden", new { hidden = true })).StatusCode);
        Assert.DoesNotContain(name, await OfferedAsync(officer));
        var listed = (await JsonAsync(await regionAdmin.GetAsync(region))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == id);
        Assert.Single(listed.GetProperty("hiddenBy").EnumerateArray());

        Assert.Equal(2, (await JsonAsync(await regionAdmin.PutAsync($"{region}/{id}", Body(name, [], "New text", edition: 1)))).GetProperty("edition").GetInt32());
        await Problem.ReadAsync(await regionAdmin.PutAsync($"{region}/{id}", Body(name, [], edition: 1)), HttpStatusCode.Conflict);
        var off = await JsonAsync(await regionAdmin.PutAsync($"{region}/{id}/active", new { isActive = false }));
        Assert.False(off.GetProperty("isActive").GetBoolean());
    }
}
