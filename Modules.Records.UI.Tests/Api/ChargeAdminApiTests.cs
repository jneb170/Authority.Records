using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Application.Charges.SearchEntries;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The charge catalog's administration through the HTTP API (roadmap 1.25 PR 14, slice G), over the real host: the
/// admin list, the agency-defined row's create, save, switch off and on, and delete, and the two DPS imports with their
/// refusals (another agency's row, a non-Texas agency, a file too large, the permission, the token).
/// </summary>
public sealed class ChargeAdminApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/admin/charges";

    private static Dictionary<string, object?> Charge(string name, OffenseLevel? level = OffenseLevel.ClassCMisdemeanor, bool? active = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["offenseName"] = name,
            ["ucrCategory"] = "",
            ["nibrsGroup"] = "",
            ["crimeAgainst"] = "",
            ["ucrCode"] = "",
            ["isCitationEligible"] = true,
            ["statuteCode"] = "LG",
            ["statuteCitation"] = "Ord. 12-3",
        };
        // Left out, not sent as null: the test of a missing level sends no level at all.
        if (level is not null)
            body["offenseLevel"] = level;
        if (active is not null)
            body["isActive"] = active;
        return body;
    }

    private static async Task<List<JsonElement>> ListAsync(ApiClient client, string query) =>
        (await JsonAsync(await client.GetAsync($"{Route}?{query}"))).EnumerateArray().ToList();

    [Fact]
    public async Task AnAgencyRow_IsAdded_Saved_SwitchedOffAndOn_Listed_AndDeleted_AndAudited()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(account);
        var name = $"Loud music {Guid.NewGuid():N}";

        var created = await admin.PostAsync(Route, Charge(name));
        var id = (await JsonAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var row = Assert.Single(await ListAsync(admin, $"q={Uri.EscapeDataString(name)}"));
        Assert.Equal(id, row.GetProperty("id").GetGuid());
        Assert.True(row.GetProperty("isActive").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"{Route}/{id}", Charge(name + " (amended)", active: true))).StatusCode);
        Assert.Equal(name + " (amended)",
            Assert.Single(await ListAsync(admin, $"q={Uri.EscapeDataString(name)}")).GetProperty("offenseName").GetString());

        // Off: the admin list shows it only with includeInactive, and the picker no longer offers it.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Route}/{id}/deactivate")).StatusCode);
        Assert.Empty(await ListAsync(admin, $"q={Uri.EscapeDataString(name)}"));
        Assert.False(Assert.Single(await ListAsync(admin, $"q={Uri.EscapeDataString(name)}&includeInactive=true"))
            .GetProperty("isActive").GetBoolean());
        Assert.Empty((await JsonAsync(await admin.GetAsync($"/api/v1/charges?q={Uri.EscapeDataString(name)}"))).EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Route}/{id}/activate")).StatusCode);
        Assert.Single(await ListAsync(admin, $"q={Uri.EscapeDataString(name)}"));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route}/{id}")).StatusCode);
        Assert.Empty(await ListAsync(admin, $"q={Uri.EscapeDataString(name)}&includeInactive=true"));
        await Problem.ReadAsync(await admin.DeleteAsync($"{Route}/{id}"), HttpStatusCode.NotFound);

        // Each change is in the trail from the API: its change rows, which stand for the request's own row (D5).
        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.AggregateId == id && r.Category == "Change").ToList();
        Assert.True(rows.Count >= 5, string.Join(", ", rows.Select(r => r.ActionType)));
        Assert.All(rows, r => Assert.Equal(AuditSources.Api, r.Source));
    }

    [Fact]
    public async Task TheStates_NameTheAgencysState_ItsDpsList_AndEachStatesLevels()
    {
        // Classic retirement B5b: what the Charges screen needs to edit a row under its own state's law. Read with
        // config.read, as the agency's settings: a Supervisor, who browses the catalog, reads it.
        var texas = Guid.NewGuid();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, texas));
        var states = await JsonAsync(await supervisor.GetAsync($"{Route}/states"));
        Assert.Equal(("TX", "Texas", true),
            (states.GetProperty("state").GetString(), states.GetProperty("stateName").GetString(), states.GetProperty("hasDpsOffenseCodeList").GetBoolean()));
        var levels = states.GetProperty("levels").EnumerateArray().ToList();
        Assert.Equal(OffenseLevels.All.Select(l => ((int)l, l.ToDpsCode(), l.Label())),
            levels.Select(l => (l.GetProperty("level").GetInt32(), l.GetProperty("code").GetString(), l.GetProperty("label").GetString())));
        int[] LevelsOf(string code) => states.GetProperty("states").EnumerateArray()
            .Single(s => s.GetProperty("code").GetString() == code).GetProperty("levels").EnumerateArray().Select(l => l.GetInt32()).ToArray();
        Assert.Equal(OffenseLevels.All.Select(l => (int)l), LevelsOf("TX"));
        Assert.Equal([(int)OffenseLevel.FelonyUnspecified, (int)OffenseLevel.MisdemeanorUnspecified], LevelsOf("OK"));
        Assert.Equal(UsStates.All.Count, states.GetProperty("states").GetArrayLength());

        var oklahoma = Guid.NewGuid();
        await host.SetAgencySettingAsync(oklahoma, ConfigurationKeys.AgencyState, "OK");
        using var oklahomaAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, oklahoma));
        var theirs = await JsonAsync(await oklahomaAdmin.GetAsync($"{Route}/states"));
        Assert.Equal(("OK", "Oklahoma", false),
            (theirs.GetProperty("state").GetString(), theirs.GetProperty("stateName").GetString(), theirs.GetProperty("hasDpsOffenseCodeList").GetBoolean()));

        // An agency's own role that holds admin.charges without charge.read still reads it, so its screen offers Add charge
        // and the imports, which need nothing more; a role without config.read is refused, and the refusal is audited.
        var custom = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(custom, RoleNames.Records, [Permissions.AdminCharges, Permissions.ConfigRead]);
        await host.SetAgencyRolePermissionsAsync(custom, RoleNames.Dispatcher, [Permissions.ChargeRead]);
        using var keeper = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, custom));
        Assert.Equal("TX", (await JsonAsync(await keeper.GetAsync($"{Route}/states"))).GetProperty("state").GetString());
        await Problem.ReadAsync(await keeper.GetAsync(Route), HttpStatusCode.Forbidden);
        var withoutConfig = await host.CreateUserAsync(RoleNames.Dispatcher, custom);
        using var dispatcher = await host.SignedInAsync(withoutConfig);
        await Problem.ReadAsync(await dispatcher.GetAsync($"{Route}/states"), HttpStatusCode.Forbidden);
        Assert.Contains(await host.AuditRowsForAsync(withoutConfig.UserId),
            r => r.RequestName == "GetChargeStatesQuery" && r.Outcome == AuditOutcomes.Denied);
    }

    [Fact]
    public async Task TheCatalog_ListsEveryStatesRows_ByName_WhereThePickersOfferOnlyTheAgencysOwn()
    {
        // The Charges screen browses the whole catalog in name order (the pickers list rows that cite a statute first, which
        // would separate rows of the same name), an agency that changed state still seeing its old state's rows to retire.
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var token = $"Zq{Guid.NewGuid():N}"[..12];
        await JsonAsync(await admin.PostAsync(Route, Charge($"{token} Zulu")), HttpStatusCode.Created);
        var noStatute = Charge($"{token} Alpha");
        noStatute["statuteCode"] = null;
        noStatute["statuteCitation"] = null;
        await JsonAsync(await admin.PostAsync(Route, noStatute), HttpStatusCode.Created);
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyState, "OK");
        await JsonAsync(await admin.PostAsync(Route, Charge($"{token} Mike", OffenseLevel.MisdemeanorUnspecified)), HttpStatusCode.Created);

        var listed = await ListAsync(admin, $"q={token}");
        Assert.Equal([$"{token} Alpha", $"{token} Mike", $"{token} Zulu"], listed.Select(r => r.GetProperty("offenseName").GetString()));
        Assert.Equal(["TX", "OK", "TX"], listed.Select(r => r.GetProperty("state").GetString()));
        var offered = (await JsonAsync(await admin.GetAsync($"/api/v1/charges?q={token}"))).EnumerateArray();
        Assert.Equal([$"{token} Mike"], offered.Select(r => r.GetProperty("offenseName").GetString()));
    }

    [Fact]
    public async Task Refusals_AreTheRequestsOwn()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));

        // The validator's 400s, by field.
        var blank = await Problem.ReadAsync(await admin.PostAsync(Route, Charge("")), HttpStatusCode.BadRequest);
        Assert.True(blank.GetProperty("errors").TryGetProperty("OffenseName", out _), blank.GetRawText());
        var tooLong = await Problem.ReadAsync(await admin.PostAsync(Route, Charge(new string('x', 201))), HttpStatusCode.BadRequest);
        Assert.True(tooLong.GetProperty("errors").TryGetProperty("OffenseName", out _), tooLong.GetRawText());

        // The level is required: left out it would bind as a capital felony.
        var noLevel = await Problem.ReadAsync(await admin.PostAsync(Route, Charge("No level", level: null)), HttpStatusCode.BadRequest);
        Assert.Equal("bad-request", Problem.Code(noLevel));

        // A level that is not one: the validator's 400, on create and save alike.
        var charge = await host.AddChargeAsync(agency, $"Levels {Guid.NewGuid():N}");
        foreach (var level in new[] { 99, -1 })
        {
            var create = Charge("Odd level");
            create["offenseLevel"] = level;
            var unknownLevel = await Problem.ReadAsync(await admin.PostAsync(Route, create), HttpStatusCode.BadRequest);
            Assert.True(unknownLevel.GetProperty("errors").TryGetProperty("OffenseLevel", out _), unknownLevel.GetRawText());
            var save = Charge("Odd level", active: true);
            save["offenseLevel"] = level;
            await Problem.ReadAsync(await admin.PutAsync($"{Route}/{charge}", save), HttpStatusCode.BadRequest);
        }

        // The NIBRS fields are sent blank, never left out or null (the columns are required); citation eligibility is required.
        foreach (var field in new[] { "ucrCategory", "ucrCode", "nibrsGroup", "crimeAgainst" })
        {
            var missing = Charge("Missing field");
            missing.Remove(field);
            await Problem.ReadAsync(await admin.PostAsync(Route, missing), HttpStatusCode.BadRequest);
            var nulled = Charge("Null field", active: true);
            nulled[field] = null;
            await Problem.ReadAsync(await admin.PutAsync($"{Route}/{charge}", nulled), HttpStatusCode.BadRequest);
        }
        var noEligibility = Charge("No eligibility");
        noEligibility.Remove("isCitationEligible");
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await admin.PostAsync(Route, noEligibility), HttpStatusCode.BadRequest)));

        // The same UCR code and offense name twice: the handler's refusal.
        var name = $"Twice {Guid.NewGuid():N}";
        await JsonAsync(await admin.PostAsync(Route, Charge(name)), HttpStatusCode.Created);
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(await admin.PostAsync(Route, Charge(name)), (HttpStatusCode)422)));

        // A charge that is not the agency's own (another agency's, or none) is a 404 on every route.
        var other = await host.AddChargeAsync(ApiTestHost.AgencyA, $"Agency A's {Guid.NewGuid():N}");
        foreach (var id in new[] { other, Guid.NewGuid() })
        {
            await Problem.ReadAsync(await admin.PutAsync($"{Route}/{id}", Charge("Taken", active: true)), HttpStatusCode.NotFound);
            await Problem.ReadAsync(await admin.PostAsync($"{Route}/{id}/deactivate"), HttpStatusCode.NotFound);
            await Problem.ReadAsync(await admin.PostAsync($"{Route}/{id}/activate"), HttpStatusCode.NotFound);
            await Problem.ReadAsync(await admin.DeleteAsync($"{Route}/{id}"), HttpStatusCode.NotFound);
        }
        Assert.DoesNotContain(await ListAsync(admin, "includeInactive=true&includeHistorical=true"), r => r.GetProperty("id").GetGuid() == other);
    }

    [Fact]
    public async Task AnOfficer_IsForbidden_AndAChange_NeedsTheToken_AndASignIn()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(officerAccount);
        var id = await host.AddChargeAsync(ApiTestHost.AgencyA, $"Officer's {Guid.NewGuid():N}");

        await Problem.ReadAsync(await officer.PostAsync(Route, Charge("Mine")), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync($"{Route}/{id}", Charge("Mine", active: true)), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync($"{Route}/{id}/deactivate"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.DeleteAsync($"{Route}/{id}"), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await UploadAsync(officer, "dps-offense-codes", [1, 2, 3]), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await UploadAsync(officer, "dps-nibrs-mapping", [1, 2, 3]), HttpStatusCode.Forbidden);
        Assert.Contains(await host.AuditRowsForAsync(officerAccount.UserId),
            r => r.RequestName == "ImportDpsOffenseCodesCommand" && r.Outcome == AuditOutcomes.Denied);

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Post, Route, Charge("No token"), withToken: false), HttpStatusCode.BadRequest)));
        var upload = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "list.xls" } };
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await admin.SendAsync(HttpMethod.Post, $"{Route}/dps-offense-codes", upload, withToken: false), HttpStatusCode.BadRequest)));

        using var anonymous = host.NewClient();
        await Problem.ReadAsync(await anonymous.GetAsync(Route), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TheDpsImports_AreTexasOnly_RefuseALargeFile_AndReadTheWorkbook()
    {
        var texas = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Admin, texas);
        using var admin = await host.SignedInAsync(account);

        // Not a workbook: the reader's refusal, not a server error, and audited as refused rather than failed.
        Assert.Equal("dps-file-refused", Problem.Code(
            await Problem.ReadAsync(await UploadAsync(admin, "dps-offense-codes", [1, 2, 3, 4]), (HttpStatusCode)422)));
        Assert.Contains(await host.AuditRowsForAsync(account.UserId),
            r => r.RequestName == "ImportDpsOffenseCodesCommand" && r.Outcome == AuditOutcomes.Rejected);
        // Empty: the validator names the file.
        var empty = await Problem.ReadAsync(await UploadAsync(admin, "dps-nibrs-mapping", []), HttpStatusCode.BadRequest);
        Assert.True(empty.GetProperty("errors").TryGetProperty("Content", out _), empty.GetRawText());
        // Over 10 MB: the validator's 400 (Kestrel's 413 comes first on a real server; the route's limit is checked below).
        var large = await Problem.ReadAsync(
            await UploadAsync(admin, "dps-offense-codes", new byte[ImportDpsOffenseCodesCommandValidator.MaxFileBytes + 1]),
            HttpStatusCode.BadRequest);
        Assert.True(large.GetProperty("errors").TryGetProperty("Content", out _), large.GetRawText());

        // The real Version 20 list, then its NIBRS table, into a new Texas agency.
        var list = await JsonAsync(await UploadAsync(admin, "dps-offense-codes", await File.ReadAllBytesAsync(DpsFile("v20offensecodes.xls"))));
        Assert.True(list.GetProperty("added").GetInt32() > 1000, list.GetRawText());
        Assert.Equal(20, list.GetProperty("version").GetInt32());
        var mapping = await JsonAsync(await UploadAsync(admin, "dps-nibrs-mapping", await File.ReadAllBytesAsync(DpsFile("txucroffensecodetable.xlsx"))));
        Assert.True(mapping.GetProperty("mapped").GetInt32() > 0, mapping.GetRawText());

        // Outside Texas the lists do not apply: the handler refuses, whatever the file.
        var oklahoma = Guid.NewGuid();
        await host.SetAgencySettingAsync(oklahoma, ConfigurationKeys.AgencyState, "OK");
        using var oklahomaAdmin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, oklahoma));
        foreach (var route in new[] { "dps-offense-codes", "dps-nibrs-mapping" })
        {
            var refused = await Problem.ReadAsync(await UploadAsync(oklahomaAdmin, route, [1, 2, 3, 4]), (HttpStatusCode)422);
            Assert.Contains("apply only to Texas agencies", refused.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task TheImports_AreLimitedTo10MbAndTheirForm_AndAnOfficersLargeFile_IsRefusedAsForbidden()
    {
        // Kestrel applies the routes' limit (a 413); the test server has no body-size feature to apply it to, so the limit
        // itself is checked: the file and the form's boundaries.
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is $"{Route}/dps-offense-codes" or $"{Route}/dps-nibrs-mapping")
            .ToList();
        Assert.Equal(2, endpoints.Count);
        Assert.All(endpoints, e => Assert.Equal(ImportDpsOffenseCodesCommandValidator.MaxFileBytes + 64 * 1024,
            e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize));

        // The permission comes before the size, so the refusal is the officer's and is audited.
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        await Problem.ReadAsync(
            await UploadAsync(officer, "dps-offense-codes", new byte[ImportDpsOffenseCodesCommandValidator.MaxFileBytes + 1]),
            HttpStatusCode.Forbidden);
        Assert.Contains(await host.AuditRowsForAsync(account.UserId),
            r => r.RequestName == "ImportDpsOffenseCodesCommand" && r.Outcome == AuditOutcomes.Denied);
    }

    /// <summary>
    /// What the agency sets for finding a charge (post-MVP item 11): a shorthand of its own, a supplied one switched off, and
    /// the charges it moved up, with what the pickers then answer.
    /// </summary>
    [Fact]
    public async Task TheAgencysShorthandAndMovedUpCharges_AreKept_Used_AndAudited()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var admin = await host.SignedInAsync(account);
        var first = (await JsonAsync(await admin.PostAsync(Route, Charge("Aardvark at large")), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var second = (await JsonAsync(await admin.PostAsync(Route, Charge("Zebra at large")), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // Texas has a supplied list; this new agency has added nothing to it.
        var list = await JsonAsync(await admin.GetAsync($"{Route}/search"));
        Assert.True(list.GetProperty("hasSuppliedList").GetBoolean());
        Assert.True(list.GetProperty("takesStateCodes").GetBoolean());
        Assert.Contains(list.GetProperty("shorthands").EnumerateArray(),
            s => s.GetProperty("words").GetString() == "DWI" && s.GetProperty("source").GetString() == "supplied");
        Assert.Empty(list.GetProperty("movedUp").EnumerateArray());

        // A shorthand of its own, by the ordinance its two charges cite.
        var shorthand = (await JsonAsync(
            await admin.PostAsync($"{Route}/search/shorthands", new { words = "Loose", finds = new[] { "LG Ord. 12-3" } }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(["Aardvark at large", "Zebra at large"], await PickerAsync(admin, "loose"));
        var own = Assert.Single((await JsonAsync(await admin.GetAsync($"{Route}/search"))).GetProperty("shorthands").EnumerateArray(),
            s => s.GetProperty("entryId").ValueKind == JsonValueKind.String && s.GetProperty("entryId").GetGuid() == shorthand);
        Assert.Equal(("own", 2, "Aardvark at large"),
            (own.GetProperty("source").GetString(), own.GetProperty("chargesFound").GetInt32(), own.GetProperty("firstFound").GetString()));

        // Switched off with its meaning kept, then on again with another.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{Route}/search/shorthands/{shorthand}",
            new { finds = new[] { "LG Ord. 12-3" }, isEnabled = false })).StatusCode);
        Assert.Empty(await PickerAsync(admin, "loose"));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{Route}/search/shorthands/{shorthand}",
            new { finds = new[] { "LG Ord. 12-3" }, isEnabled = true })).StatusCode);

        // A charge moved up leads the picker; two can be put in order.
        var zebra = (await JsonAsync(await admin.PostAsync($"{Route}/search/moved-up", new { chargeId = second }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        Assert.Equal(["Zebra at large", "Aardvark at large"], await PickerAsync(admin, "loose"));
        var aardvark = (await JsonAsync(await admin.PostAsync($"{Route}/search/moved-up", new { chargeId = first }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"{Route}/search/moved-up", new { entryIds = new[] { aardvark, zebra } })).StatusCode);
        var movedUp = (await JsonAsync(await admin.GetAsync($"{Route}/search"))).GetProperty("movedUp").EnumerateArray().ToList();
        Assert.Equal([(1, first), (2, second)], movedUp.Select(m => (m.GetProperty("place").GetInt32(), m.GetProperty("chargeId").GetGuid())));
        Assert.Equal("LG Ord. 12-3", movedUp[0].GetProperty("statute").GetString());

        // The refusals: a second line for the same words, a charge moved up twice, an order that names only one.
        var twice = await Problem.ReadAsync(
            await admin.PostAsync($"{Route}/search/shorthands", new { words = "loose.", finds = new[] { "PC 30.04" } }), (HttpStatusCode)422);
        Assert.Contains("already has a line", twice.GetProperty("detail").GetString());
        await Problem.ReadAsync(await admin.PostAsync($"{Route}/search/moved-up", new { chargeId = first }), (HttpStatusCode)422);
        await Problem.ReadAsync(await admin.PutAsync($"{Route}/search/moved-up", new { entryIds = new[] { zebra } }), (HttpStatusCode)422);
        // What a shorthand finds is a statute or a state code, not a name: the field is named.
        var name = await Problem.ReadAsync(
            await admin.PostAsync($"{Route}/search/shorthands", new { words = "dog", finds = new[] { "dog at large" } }), HttpStatusCode.BadRequest);
        Assert.True(name.GetProperty("errors").TryGetProperty("Finds", out _), name.GetRawText());

        // Removed: the lines are gone, and gone is not found.
        foreach (var id in new[] { shorthand, zebra, aardvark })
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Route}/search/{id}")).StatusCode);
        await Problem.ReadAsync(await admin.DeleteAsync($"{Route}/search/{shorthand}"), HttpStatusCode.NotFound);
        Assert.Empty(await PickerAsync(admin, "loose"));

        var rows = (await host.AuditRowsForAsync(account.UserId)).ToList();
        // One change row for each change, and no access row beside it, which only a refused request has; reading the list is a
        // reference read, recorded only when refused.
        Assert.Equal([("Created", 3), ("Deleted", 3), ("Updated", 3)],
            rows.Where(r => r.EventType == ChargeSearchChangeRows.EventType).GroupBy(r => r.ActionType)
                .Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal));
        Assert.Contains("Charge shorthand \"Loose\" removed. It was: finds LG Ord. 12-3.", rows.Select(r => r.Message));
        Assert.All(rows.Where(r => r.RequestName is "AddChargeShorthandCommand" or "MoveChargeUpCommand" or "OrderMovedUpChargesCommand"),
            r => Assert.Equal(AuditOutcomes.Rejected, r.Outcome));
    }

    [Fact]
    public async Task TheSearchList_IsReadWithChargeRead_ChangedOnlyWithAdminCharges_AndOnlyByItsOwnAgency()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var chargeId = (await JsonAsync(await admin.PostAsync(Route, Charge("Aardvark at large")), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var entry = (await JsonAsync(await admin.PostAsync($"{Route}/search/moved-up", new { chargeId }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        // An officer reads the list (the pickers use it for them) and changes nothing.
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        Assert.Single((await JsonAsync(await officer.GetAsync($"{Route}/search"))).GetProperty("movedUp").EnumerateArray());
        await Problem.ReadAsync(
            await officer.PostAsync($"{Route}/search/shorthands", new { words = "loose", finds = new[] { "LG Ord. 12-3" } }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PostAsync($"{Route}/search/moved-up", new { chargeId }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync($"{Route}/search/moved-up", new { entryIds = new[] { entry } }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.DeleteAsync($"{Route}/search/{entry}"), HttpStatusCode.Forbidden);
        Assert.Contains(await host.AuditRowsForAsync(account.UserId),
            r => r.RequestName == "RemoveChargeSearchEntryCommand" && r.Outcome == AuditOutcomes.Denied);

        // Another agency's administrator sees none of it and reaches none of it.
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid()));
        Assert.Empty((await JsonAsync(await other.GetAsync($"{Route}/search"))).GetProperty("movedUp").EnumerateArray());
        await Problem.ReadAsync(await other.DeleteAsync($"{Route}/search/{entry}"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await other.PostAsync($"{Route}/search/moved-up", new { chargeId }), HttpStatusCode.NotFound);
        Assert.Single((await JsonAsync(await admin.GetAsync($"{Route}/search"))).GetProperty("movedUp").EnumerateArray());
    }

    /// <summary>What the pickers answer, as the offense names in order.</summary>
    private static async Task<List<string?>> PickerAsync(ApiClient client, string typed) =>
        (await JsonAsync(await client.GetAsync($"/api/v1/charges?q={Uri.EscapeDataString(typed)}"))).EnumerateArray()
        .Select(c => c.GetProperty("offenseName").GetString()).ToList();

    private static Task<HttpResponseMessage> UploadAsync(ApiClient client, string route, byte[] content)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.ms-excel");
        form.Add(file, "file", "list.xls");
        return client.PostAsync($"{Route}/{route}", form);
    }

    private static string DpsFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "Documents", "dps", name);
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException(name);
    }
}
