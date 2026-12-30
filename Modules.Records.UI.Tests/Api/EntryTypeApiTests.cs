using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An agency's "What happened?" types through the HTTP API (roadmap 4.13, entry by type, PR 8a): who manages the list
/// (admin.picklists), who is offered it (incident.write), that it follows the caller's own agency, that every change names the
/// copy it was made from, and the type of a new report and of a draft.
/// </summary>
public sealed class EntryTypeApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/entry-types";

    private static object Body(string name, string pattern, long? edition = null, string? kind = null, Guid[]? chargeIds = null, string[]? openParts = null) =>
        new { name, pattern, kind, chargeIds, openParts, edition };

    private static List<JsonElement> Types(JsonElement list) => list.GetProperty("types").EnumerateArray().ToList();

    private static JsonElement Keyed(JsonElement list, string key) => Types(list).Single(t => t.GetProperty("key").GetString() == key);

    /// <summary>An administrator and an officer of an agency of their own, so that no test sees another's list.</summary>
    private async Task<(ApiClient Admin, ApiClient Officer, Guid Agency)> AgencyAsync()
    {
        var agency = Guid.NewGuid();
        return (await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency)),
            await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency)), agency);
    }

    [Fact]
    public async Task AnAdministrator_ReadsTheTwelveDefaults_Adds_Changes_SwitchesOff_AndReorders_EachFromTheCopyItRead()
    {
        var (admin, officer, agency) = await AgencyAsync();
        using var _ = admin;
        using var __ = officer;
        var graffiti = await host.AddChargeAsync(agency, "Graffiti");

        var list = await JsonAsync(await admin.GetAsync(Route));
        Assert.Equal(12, Types(list).Count);
        Assert.Equal(12, list.GetProperty("patterns").GetArrayLength());
        Assert.Equal(40, list.GetProperty("maxActive").GetInt32());
        var theft = Keyed(list, "theft");
        Assert.Equal(("Theft", "Crime", "Theft", true), (theft.GetProperty("name").GetString(), theft.GetProperty("group").GetString(),
            theft.GetProperty("pattern").GetString(), theft.GetProperty("followsStateCharges").GetBoolean()));
        // What a type on the pattern may choose comes with the list: its kinds, each with the offense code it files.
        var theftPattern = list.GetProperty("patterns").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Theft");
        Assert.Contains(theftPattern.GetProperty("kinds").EnumerateArray(),
            k => k.GetProperty("code").GetString() == "Shoplifting" && k.GetProperty("offenseCode").GetString() == "23C");

        var added = await JsonAsync(await admin.PostAsync(Route, Body("Tagging", "Vandalism", chargeIds: [graffiti], openParts: ["Witness"])), HttpStatusCode.Created);
        var id = added.GetProperty("id").GetGuid();
        var edition = added.GetProperty("edition").GetInt64();
        Assert.StartsWith("own-", added.GetProperty("key").GetString());
        Assert.Equal(12, added.GetProperty("sortOrder").GetInt32());
        Assert.Equal(["Witness"], added.GetProperty("openParts").EnumerateArray().Select(p => p.GetString()));
        var charge = Assert.Single(added.GetProperty("charges").EnumerateArray());
        Assert.Equal((graffiti, "Offered"), (charge.GetProperty("id").GetGuid(), charge.GetProperty("status").GetString()));

        var changed = await JsonAsync(await admin.PutAsync($"{Route}/{id}", Body("Graffiti tags", "Vandalism", edition, chargeIds: [graffiti])));
        Assert.Equal("Graffiti tags", changed.GetProperty("name").GetString());
        // Made again from the first copy; and with no copy named at all.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync($"{Route}/{id}", Body("Tags", "Vandalism", edition)), HttpStatusCode.Conflict)));
        await Problem.ReadAsync(await admin.PutAsync($"{Route}/{id}", Body("Tags", "Vandalism")), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PutAsync($"{Route}/{id}/active", new { isActive = false }), HttpStatusCode.BadRequest);
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync($"{Route}/{id}/active", new { isActive = false, edition }), HttpStatusCode.Conflict)));

        var off = await JsonAsync(await admin.PutAsync($"{Route}/{id}/active", new { isActive = false, edition = changed.GetProperty("edition").GetInt64() }));
        Assert.False(off.GetProperty("isActive").GetBoolean());
        // The officer's list holds the twelve that are on, and not the one switched off.
        var offered = await JsonAsync(await officer.GetAsync($"{Route}/for-entry"));
        Assert.Equal(12, Types(offered).Count);
        Assert.DoesNotContain(Types(offered), t => t.GetProperty("id").GetGuid() == id);

        var ids = Types(await JsonAsync(await admin.GetAsync(Route))).Select(t => t.GetProperty("id").GetGuid()).Reverse().ToList();
        var orderEdition = list.GetProperty("orderEdition").GetString();
        // The list was read before the type was added: its order is no longer the one on the screen.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync($"{Route}/order", new { ids, orderEdition }), HttpStatusCode.Conflict)));
        orderEdition = (await JsonAsync(await admin.GetAsync(Route))).GetProperty("orderEdition").GetString();
        var reordered = await JsonAsync(await admin.PutAsync($"{Route}/order", new { ids, orderEdition }));
        Assert.Equal(ids, Types(reordered).Select(t => t.GetProperty("id").GetGuid()));
        await Problem.ReadAsync(await admin.PutAsync($"{Route}/order",
            new { ids = ids.Skip(1), orderEdition = reordered.GetProperty("orderEdition").GetString() }), HttpStatusCode.BadRequest);
        // An order made from no list says what is missing.
        var unnamed = await Problem.ReadAsync(await admin.PutAsync($"{Route}/order", new { ids }), HttpStatusCode.BadRequest);
        Assert.Contains("Say which order of the list was changed (orderEdition).", unnamed.GetRawText());
    }

    [Fact]
    public async Task ATypeSaysOnlyWhatItsPatternLetsItChoose()
    {
        var (admin, officer, agency) = await AgencyAsync();
        using var _ = admin;
        using var __ = officer;
        var burglary = Keyed(await JsonAsync(await admin.GetAsync(Route)), "burglary");
        var (id, edition) = (burglary.GetProperty("id").GetGuid(), burglary.GetProperty("edition").GetInt64());

        Assert.Equal("entry-type.kind", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync(Route, Body("Card fraud", "Theft", kind: "CardOrCashMachine")), (HttpStatusCode)422)));
        Assert.Equal("entry-type.parts", Problem.Code(await Problem.ReadAsync(
            await admin.PostAsync(Route, Body("Welfare", "WelfareCheck", openParts: ["Witness"])), (HttpStatusCode)422)));
        Assert.Equal("entry-type.pattern-fixed", Problem.Code(await Problem.ReadAsync(
            await admin.PutAsync($"{Route}/{id}", Body("Burglary", "Fraud", edition)), (HttpStatusCode)422)));
        // A pattern that is not one, no name, and a charge that is not the agency's to choose.
        await Problem.ReadAsync(await admin.PostAsync(Route, Body("Robbery", "Robbery")), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await admin.PostAsync(Route, Body("", "Theft")), HttpStatusCode.BadRequest);
        var off = await host.AddChargeAsync(agency, "Repealed", active: false);
        var elsewhere = await host.AddChargeAsync(Guid.NewGuid(), "Another agency's");
        foreach (var charge in new[] { off, elsewhere })
        {
            var refused = await Problem.ReadAsync(await admin.PostAsync(Route, Body("Tagging", "Vandalism", chargeIds: [charge])), HttpStatusCode.BadRequest);
            Assert.True(refused.GetProperty("errors").TryGetProperty("ChargeIds", out var _));
        }
    }

    [Fact]
    public async Task TheListIsManagedWithAdminPicklists_AndOfferedWithIncidentWrite()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(officerAccount);
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst, agency));
        var theft = Keyed(await JsonAsync(await admin.GetAsync(Route)), "theft");
        var (id, edition) = (theft.GetProperty("id").GetGuid(), theft.GetProperty("edition").GetInt64());

        await Problem.ReadAsync(await officer.GetAsync(Route), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync(Route, Body("Mine", "Theft")), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync($"{Route}/{id}", Body("Mine", "Theft", edition)), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync($"{Route}/{id}/active", new { isActive = false, edition }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync($"{Route}/order", new { ids = new[] { id }, orderEdition = "x" }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await analyst.GetAsync($"{Route}/for-entry"), HttpStatusCode.Forbidden);
        await JsonAsync(await officer.GetAsync($"{Route}/for-entry"));

        // Nothing changed, and each refusal is on the audit trail as one.
        Assert.Equal("Theft", Keyed(await JsonAsync(await admin.GetAsync(Route)), "theft").GetProperty("name").GetString());
        Assert.Equal(
            ["GetEntryTypesQuery", "ReorderEntryTypesCommand", "SaveEntryTypeCommand", "SaveEntryTypeCommand", "SetEntryTypeActiveCommand"],
            (await host.AuditRowsForAsync(officerAccount.UserId)).Where(r => r.Outcome == AuditOutcomes.Denied).Select(r => r.RequestName!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnotherAgencysType_IsNotFound_ToChange_ToStartAReportFrom_OrToChangeADraftTo()
    {
        var (admin, officer, _) = await AgencyAsync();
        var (otherAdmin, otherOfficer, _) = await AgencyAsync();
        using var a = admin;
        using var b = officer;
        using var c = otherAdmin;
        using var d = otherOfficer;
        var theirs = Keyed(await JsonAsync(await otherAdmin.GetAsync(Route)), "theft");
        var (id, edition) = (theirs.GetProperty("id").GetGuid(), theirs.GetProperty("edition").GetInt64());

        await Problem.ReadAsync(await admin.PutAsync($"{Route}/{id}", Body("Ours", "Theft", edition)), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await admin.PutAsync($"{Route}/{id}/active", new { isActive = false, edition }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/incidents", new { description = "From their type", entryTypeId = id }), HttpStatusCode.NotFound);
        var draft = await CreateIncidentAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{draft}/lock")).StatusCode);
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/incidents/{draft}/entry-type", new { entryTypeId = id }), HttpStatusCode.NotFound);

        Assert.Equal("Theft", Keyed(await JsonAsync(await otherAdmin.GetAsync(Route)), "theft").GetProperty("name").GetString());
    }

    [Fact]
    public async Task AReportBeginsFromAType_AndADraftsTypeIsChangedUnderItsLockAndVersion_NeverPastDraft()
    {
        var (admin, officer, agency) = await AgencyAsync();
        using var _ = admin;
        using var __ = officer;
        var graffiti = await host.AddChargeAsync(agency, "Graffiti");
        var list = await JsonAsync(await admin.GetAsync(Route));
        var theft = Keyed(list, "theft").GetProperty("id").GetGuid();
        var tagging = (await JsonAsync(await admin.PostAsync(Route, Body("Tagging", "Vandalism", chargeIds: [graffiti])), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        var created = await JsonAsync(await officer.PostAsync("/api/v1/incidents", new { description = "Taken from a porch", entryTypeId = theft }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var url = $"/api/v1/incidents/{id}";
        Assert.Equal((theft, "Theft", "Theft"), TypeOf(created));
        var read = await JsonAsync(await officer.GetAsync(url));
        Assert.Equal((theft, "Theft", "Theft"), TypeOf(read));

        // While somebody else holds the draft's lock it is theirs to change.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/lock")).StatusCode);
        Assert.Equal("record.lock.ownership", Problem.Code(await Problem.ReadAsync(
            await officer.SaveAsync($"{url}/entry-type", new { entryTypeId = tagging }), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{url}/lock")).StatusCode);

        // And it is changed from the version on the screen, read under the officer's own lock.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{url}/lock")).StatusCode);
        var version = (await JsonAsync(await officer.GetAsync(url))).GetProperty("version").GetGuid();
        object change = new { entryTypeId = tagging, expectedVersion = version, addOffenseCodes = new[] { "290" }, addChargeIds = new[] { graffiti } };
        await Problem.ReadAsync(await officer.PutAsync($"{url}/entry-type", new { entryTypeId = tagging }), HttpStatusCode.BadRequest);
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{url}/entry-type", new { entryTypeId = tagging, expectedVersion = Guid.NewGuid() }), HttpStatusCode.Conflict)));
        Assert.Equal("incident.entry-type.offense", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{url}/entry-type", new { entryTypeId = tagging, expectedVersion = version, addOffenseCodes = new[] { "220" } }), (HttpStatusCode)422)));

        var changed = await JsonAsync(await officer.PutAsync($"{url}/entry-type", change));
        Assert.Equal((tagging, "Tagging", "Vandalism"), TypeOf(changed));
        Assert.Equal("290", Assert.Single(changed.GetProperty("addedOffenses").EnumerateArray()).GetProperty("offenseCode").GetString());
        Assert.Equal([graffiti], changed.GetProperty("addedChargeIds").EnumerateArray().Select(c => c.GetGuid()));
        read = await JsonAsync(await officer.GetAsync(url));
        Assert.Equal(changed.GetProperty("version").GetGuid(), read.GetProperty("version").GetGuid());
        Assert.Equal((tagging, "Tagging", "Vandalism"), TypeOf(read));
        Assert.Equal([graffiti], (await JsonAsync(await officer.GetAsync($"{url}/charges"))).EnumerateArray().Select(c => c.GetProperty("chargeId").GetGuid()));

        // What the next change may take off, by the report's NIBRS view: the charge the type put on, apart from the state answers.
        var nibrs = await JsonAsync(await officer.GetAsync($"{url}/nibrs"));
        Assert.Equal([graffiti], FilledCharges(nibrs));
        Assert.Equal(["offense"], nibrs.GetProperty("filledAnswers").GetProperty("answers").EnumerateArray().Select(a => a.GetProperty("answer").GetString()));
        // Taken off and put back it is the officer's own, and no longer among them.
        var incidentNum = read.GetProperty("details").GetProperty("incidentNum").GetString();
        await JsonAsync(await officer.SaveAsync(url, new { incidentNum, chargeIdsToRemove = new[] { graffiti } }));
        await JsonAsync(await officer.SaveAsync(url, new { incidentNum, chargeIdsToAdd = new[] { graffiti } }));
        Assert.Empty(FilledCharges(await JsonAsync(await officer.GetAsync($"{url}/nibrs"))));
        read = await JsonAsync(await officer.GetAsync(url));

        // A type switched off: no draft is changed to it, and no report begins from it.
        var theftRow = Keyed(await JsonAsync(await admin.GetAsync(Route)), "theft");
        await JsonAsync(await admin.PutAsync($"{Route}/{theft}/active", new { isActive = false, edition = theftRow.GetProperty("edition").GetInt64() }));
        Assert.Equal("incident.entry-type.off", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{url}/entry-type", new { entryTypeId = theft, expectedVersion = read.GetProperty("version").GetGuid() }), (HttpStatusCode)422)));
        Assert.Equal("incident.entry-type.off", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/incidents", new { description = "From a type that is off", entryTypeId = theft }), (HttpStatusCode)422)));

        // Past Draft the type is nobody's to change, and the report's answer no longer names it (E5).
        await host.SetIncidentStatusAsync(id, RecordStatus.Open);
        Assert.Equal("incident.entry-type.not-draft", Problem.Code(await Problem.ReadAsync(
            await officer.SaveAsync($"{url}/entry-type", new { entryTypeId = tagging }), (HttpStatusCode)422)));
        Assert.False((await JsonAsync(await officer.GetAsync(url))).TryGetProperty("entryType", out var gone) && gone.ValueKind != JsonValueKind.Null);
    }

    private static IEnumerable<Guid> FilledCharges(JsonElement nibrs) => nibrs.GetProperty("filledChargeIds").EnumerateArray().Select(c => c.GetGuid());

    private static (Guid Id, string? Name, string? Pattern) TypeOf(JsonElement answer)
    {
        var type = answer.GetProperty("entryType");
        return (type.GetProperty("id").GetGuid(), type.GetProperty("name").GetString(), type.GetProperty("pattern").GetString());
    }

    [Fact]
    public async Task TheRoutesAreInTheOpenApiDocument()
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));

        var paths = (await JsonAsync(await admin.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var (path, method) in new[]
                 {
                     ("/api/v1/entry-types", "get"), ("/api/v1/entry-types", "post"), ("/api/v1/entry-types/order", "put"),
                     ("/api/v1/entry-types/{id}", "put"), ("/api/v1/entry-types/{id}/active", "put"), ("/api/v1/entry-types/for-entry", "get"),
                     ("/api/v1/incidents/{id}/entry-type", "put"),
                 })
            Assert.True(paths.GetProperty(path).TryGetProperty(method, out var _), $"{method} {path}");
    }
}
