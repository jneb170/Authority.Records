using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Evidence counts through the HTTP API (roadmap 1.11 PR 6, D19) over the real host: an inventory opened, scanned and completed, with
/// its enumerations as strings; who may open, run and read each kind, by role; an item the reader may not see shown as its tag only
/// (D24), and the access rows naming what was shown; the 409 for a second open count and the 422s; every route's 401, 403 and 400
/// without the antiforgery token; another agency's count not found; and every route refused with the evidence module switched off.
/// What each scan finds, and what happens at the same moment, is <c>EvidenceInventoryTests</c>'s in the integration tests. Each test
/// uses an agency of its own, because the tests of a class share one database.
/// </summary>
public sealed class EvidenceInventoryApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/evidence-inventories";

    /// <summary>An agency with the evidence defaults, its investigator, technician and auditor signed in, and its storage locations by code.</summary>
    private sealed record Agency(Guid Id, ApiClient Investigator, ApiClient Tech, ApiClient Auditor, TestAccount TechAccount, TestAccount AuditorAccount,
        IReadOnlyDictionary<string, Guid> Locations, Guid SeizedRole) : IDisposable
    {
        public void Dispose()
        {
            Investigator.Dispose();
            Tech.Dispose();
            Auditor.Dispose();
        }
    }

    private async Task<Agency> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        var seized = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "6", "Seized");
        var techAccount = await host.CreateUserAsync(RoleNames.EvidenceTechnician, agency);
        var auditorAccount = await host.CreateUserAsync(RoleNames.Auditor, agency);
        var tech = await host.SignedInAsync(techAccount);
        await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
        var locations = (await JsonAsync(await tech.GetAsync("/api/v1/evidence-locations"))).EnumerateArray()
            .ToDictionary(l => l.GetProperty("code").GetString()!, l => l.GetProperty("id").GetGuid());
        return new Agency(agency, await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator, agency)), tech,
            await host.SignedInAsync(auditorAccount), techAccount, auditorAccount, locations, seized);
    }

    /// <summary>An item the investigator took in from an incident of theirs and the technician accepted onto the shelving; its report, id and tag.</summary>
    private static async Task<(Guid Incident, Guid Id, string Tag)> InStorageAsync(Agency agency)
    {
        var incident = await CreateIncidentAsync(agency.Investigator);
        var linked = await JsonAsync(await agency.Investigator.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = await CreatePropertyItemAsync(agency.Investigator), roleId = agency.SeizedRole }), HttpStatusCode.Created);
        var taken = await JsonAsync(await agency.Investigator.PostAsync("/api/v1/evidence", new
        {
            ownerId = incident,
            entryId = linked.GetProperty("involvementId").GetGuid(),
            custodyReason = "Evidence",
            categoryCode = "GeneralEvidence",
            values = new { quantity = 1, packagingCode = "PaperBag", sealNumber = "S-100" },
            dropOffLocationId = agency.Locations["MAIN-DROP"],
        }), HttpStatusCode.Created);
        var id = taken.GetProperty("id").GetGuid();
        await JsonAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Accepted", itemIds = new[] { id }, locationId = agency.Locations["MAIN-GEN"], sealIntact = true }));
        return (incident, id, taken.GetProperty("tagNumber").GetString()!);
    }

    private static async Task<Guid> OpenAsync(ApiClient client, string kind, Guid locationId)
    {
        var response = await client.PostAsync(Route, new { kind, locationId });
        var opened = await JsonAsync(response, HttpStatusCode.Created);
        var id = opened.GetProperty("id").GetGuid();
        Assert.Equal($"{Route}/{id}", response.Headers.Location?.OriginalString);
        return id;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected) => Problem.Code(await Problem.ReadAsync(response, expected));

    [Fact]
    public async Task Any_other_active_user_of_the_agency_may_be_named_as_a_counts_witness_and_only_who_opens_counts_is_told_who_they_are()
    {
        using var agency = await NewAgencyAsync();
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id);
        var elsewhere = await host.CreateUserAsync(RoleNames.EvidenceTechnician, Guid.NewGuid());
        var left = await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(left.UserId.ToString()))!;
            user.IsActive = false;
            Assert.True((await users.UpdateAsync(user)).Succeeded);
        }
        async Task<Dictionary<Guid, string>> WitnessesAsync(ApiClient client) =>
            (await JsonAsync(await client.GetAsync($"{Route}/witnesses"))).EnumerateArray().ToDictionary(
                w => w.GetProperty("userId").GetGuid(), w => w.GetProperty("name").GetString()!);

        var seenByTech = await WitnessesAsync(agency.Tech);
        // Neither the auditor nor the dispatcher acts on evidence, so GET /evidence/people offers neither.
        Assert.Equal((agency.AuditorAccount.DisplayName, dispatcher.DisplayName),
            (seenByTech[agency.AuditorAccount.UserId], seenByTech[dispatcher.UserId]));
        Assert.DoesNotContain(seenByTech.Keys, id => id == agency.TechAccount.UserId || id == elsewhere.UserId || id == left.UserId);
        Assert.Contains(agency.TechAccount.UserId, (await WitnessesAsync(agency.Auditor)).Keys);

        // One of them is taken as the witness, and who may open no count is not told who works at the agency.
        await JsonAsync(await agency.Tech.PostAsync(Route,
            new { kind = "Inventory", locationId = agency.Locations["MAIN"], witnessUserId = dispatcher.UserId }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Forbidden, (await agency.Investigator.GetAsync($"{Route}/witnesses")).StatusCode);
    }

    [Fact]
    public async Task A_technician_counts_the_property_room_and_reads_what_to_resolve()
    {
        using var agency = await NewAgencyAsync();
        var (_, misplaced, misplacedTag) = await InStorageAsync(agency);
        var (_, _, missingTag) = await InStorageAsync(agency);
        var response = await agency.Tech.PostAsync(Route, new { kind = "Inventory", locationId = agency.Locations["MAIN"], witnessUserId = agency.AuditorAccount.UserId });
        var opened = await JsonAsync(response, HttpStatusCode.Created);
        var id = opened.GetProperty("id").GetGuid();
        Assert.Equal(2, opened.GetProperty("expectedCount").GetInt32());

        var scanned = await JsonAsync(await agency.Tech.PostAsync($"{Route}/{id}/scans",
            new { locationId = agency.Locations["MAIN-BULK"], tags = new[] { misplacedTag.ToLowerInvariant(), "STRAY-1" } }));
        Assert.Equal([(misplacedTag, "FoundElsewhere"), ("STRAY-1", "UnknownTag")],
            scanned.GetProperty("tags").EnumerateArray().Select(t => (t.GetProperty("tagNumber").GetString(), t.GetProperty("result").GetString())));

        // One open count of a location: 409, whoever asks and whichever kind.
        Assert.Equal("evidence-inventory.open",
            await CodeAsync(await agency.Auditor.PostAsync(Route, new { kind = "Audit", locationId = agency.Locations["MAIN-GEN"] }), HttpStatusCode.Conflict));
        Assert.Equal("evidence-inventory.scan-location", await CodeAsync(await agency.Tech.PostAsync($"{Route}/{id}/scans",
            new { locationId = agency.Locations["LOT"], tags = new[] { misplacedTag } }), (HttpStatusCode)422));

        Assert.Equal(HttpStatusCode.NoContent, (await agency.Tech.PostAsync($"{Route}/{id}/complete")).StatusCode);
        Assert.Equal("evidence-inventory.closed", await CodeAsync(await agency.Tech.PostAsync($"{Route}/{id}/cancel", new { reason = "Too late" }), (HttpStatusCode)422));

        var count = await JsonAsync(await agency.Tech.GetAsync($"{Route}/{id}"));
        Assert.Equal(("Inventory", "Completed", "Discrepancies", 3), (count.GetProperty("kind").GetString(), count.GetProperty("status").GetString(),
            count.GetProperty("show").GetString(), count.GetProperty("totals").GetProperty("discrepancies").GetInt32()));
        var lines = count.GetProperty("lines").GetProperty("items").EnumerateArray().ToDictionary(l => l.GetProperty("tagNumber").GetString()!);
        Assert.Equal(("FoundElsewhere", "Missing", "UnknownTag"), (lines[misplacedTag].GetProperty("result").GetString(),
            lines[missingTag].GetProperty("result").GetString(), lines["STRAY-1"].GetProperty("result").GetString()));
        Assert.Equal((misplaced, "InStorage", agency.Locations["MAIN-GEN"]), (lines[misplacedTag].GetProperty("item").GetProperty("id").GetGuid(),
            lines[misplacedTag].GetProperty("item").GetProperty("statusNow").GetString(), lines[misplacedTag].GetProperty("item").GetProperty("locationIdThen").GetGuid()));
        Assert.Equal(0, (await JsonAsync(await agency.Tech.GetAsync($"{Route}/{id}?show=Found"))).GetProperty("lines").GetProperty("totalCount").GetInt32());

        var listed = Assert.Single((await JsonAsync(await agency.Tech.GetAsync($"{Route}?status=Completed&kind=Inventory&sort=number"))).GetProperty("items").EnumerateArray());
        Assert.Equal((id, 3), (listed.GetProperty("id").GetGuid(), listed.GetProperty("discrepancyCount").GetInt32()));
        Assert.Equal(count.GetProperty("closedByName").GetString(), listed.GetProperty("closedByName").GetString());

        // Counting changed nothing: the item is where its chain says.
        Assert.Equal(2, (await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{misplaced}/chain"))).GetProperty("events").GetArrayLength());

        // Opening and completing keep the count's own change rows; the scans and the refused cancel, the request's; and the read
        // names the items it showed as well.
        var rows = await host.AuditRowsForAsync(agency.TechAccount.UserId);
        Assert.Equal(["Opened", "Completed"], rows.Where(r => r.RecordType == "EvidenceInventory" && r.RequestName is null && r.AggregateId == id).Select(r => r.ActionType));
        Assert.Equal([AuditOutcomes.Succeeded, AuditOutcomes.Rejected],
            rows.Where(r => r.RequestName == "RecordInventoryScansCommand" && r.AggregateId == id).Select(r => r.Outcome));
        Assert.Equal(AuditOutcomes.Rejected, Assert.Single(rows, r => r.RequestName == "CancelEvidenceInventoryCommand" && r.AggregateId == id).Outcome);
        var viewed = rows.First(r => r.RequestName == "GetEvidenceInventoryQuery");
        Assert.Superset(new HashSet<Guid?> { id, misplaced }, (await host.AuditSubjectsAsync(viewed.Id)).Select(s => s.RecordId).ToHashSet());
    }

    [Fact]
    public async Task An_auditor_who_may_not_see_an_item_reads_its_tag_only()
    {
        using var agency = await NewAgencyAsync();
        var (incident, hidden, hiddenTag) = await InStorageAsync(agency);
        var (_, plain, plainTag) = await InStorageAsync(agency);
        await host.SendAsAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency.Id),
            new RestrictRecordCommand(RestrictableRecordTypes.Incident, incident, RestrictionCategories.Sensitive, "Officer-involved"));
        Assert.Equal("not-found", await CodeAsync(await agency.Auditor.GetAsync($"/api/v1/evidence/{hidden}"), HttpStatusCode.NotFound));

        // Both are expected, and both missing: the count does not leave out what its conductor may not see.
        var id = await OpenAsync(agency.Auditor, "Audit", agency.Locations["MAIN"]);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Auditor.PostAsync($"{Route}/{id}/complete")).StatusCode);
        var read = await JsonAsync(await agency.Auditor.GetAsync($"{Route}/{id}"));
        Assert.Equal(2, read.GetProperty("totals").GetProperty("missing").GetInt32());
        var lines = read.GetProperty("lines").GetProperty("items").EnumerateArray().ToDictionary(l => l.GetProperty("tagNumber").GetString()!);
        Assert.Equal(JsonValueKind.Null, lines[hiddenTag].GetProperty("item").ValueKind);
        Assert.Equal(plain, lines[plainTag].GetProperty("item").GetProperty("id").GetGuid());
        Assert.DoesNotContain(hidden.ToString(), read.GetRawText());

        // Nor does the access row say the auditor was shown it.
        var row = Assert.Single(await host.AuditRowsForAsync(agency.AuditorAccount.UserId), r => r.RequestName == "GetEvidenceInventoryQuery");
        Assert.Equal(new HashSet<Guid?> { id, plain }, (await host.AuditSubjectsAsync(row.Id)).Select(s => s.RecordId).ToHashSet());

        // Scanned, the item they may not see is a tag that was where it belongs, or was not, and nothing more.
        var second = await OpenAsync(agency.Auditor, "Audit", agency.Locations["MAIN"]);
        var scanned = await JsonAsync(await agency.Auditor.PostAsync($"{Route}/{second}/scans", new { locationId = agency.Locations["MAIN-GEN"], tags = new[] { hiddenTag } }));
        var answer = Assert.Single(scanned.GetProperty("tags").EnumerateArray());
        Assert.Equal(["result", "tagNumber"], answer.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal((hiddenTag, "Found"), (answer.GetProperty("tagNumber").GetString(), answer.GetProperty("result").GetString()));
        Assert.DoesNotContain(hidden.ToString(), scanned.GetRawText());

        // The technician, who sees the item, cannot read the audit.
        Assert.Equal("not-found", await CodeAsync(await agency.Tech.GetAsync($"{Route}/{id}"), HttpStatusCode.NotFound));
        Assert.Empty((await JsonAsync(await agency.Tech.GetAsync(Route))).GetProperty("items").EnumerateArray());
        Assert.Equal("forbidden", await CodeAsync(await agency.Tech.GetAsync($"{Route}?kind=Audit"), HttpStatusCode.Forbidden));
    }

    /// <summary>What each default role may do: open an inventory, open an audit, read an inventory someone else made.</summary>
    [Theory]
    [InlineData(RoleNames.EvidenceTechnician, true, false, true)]
    [InlineData(RoleNames.Auditor, false, true, true)]
    [InlineData(RoleNames.Command, false, true, true)]
    [InlineData(RoleNames.Admin, false, true, true)]
    [InlineData(RoleNames.Supervisor, false, false, true)]
    [InlineData(RoleNames.Records, false, false, true)]
    [InlineData(RoleNames.Officer, false, false, false)]
    [InlineData(RoleNames.Investigator, false, false, true)]
    public async Task Each_role_runs_and_reads_what_its_permissions_allow(string role, bool inventories, bool audits, bool reads)
    {
        using var agency = await NewAgencyAsync();
        var theirs = await OpenAsync(agency.Tech, "Inventory", agency.Locations["MAIN-GEN"]);
        var audit = await OpenAsync(agency.Auditor, "Audit", agency.Locations["MAIN-DRUG"]);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency.Id));

        foreach (var (kind, may, location) in new[] { ("Inventory", inventories, "LOT"), ("Audit", audits, "MAIN-CASH") })
        {
            var response = await client.PostAsync(Route, new { kind, locationId = agency.Locations[location] });
            if (may)
                await JsonAsync(response, HttpStatusCode.Created);
            else
                Assert.Equal("forbidden", await CodeAsync(response, HttpStatusCode.Forbidden));
        }

        var list = (await JsonAsync(await client.GetAsync(Route))).GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Equal((reads, audits), (list.Contains(theirs), list.Contains(audit)));
        Assert.Equal(reads ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await client.GetAsync($"{Route}/{theirs}")).StatusCode);
        Assert.Equal(audits ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await client.GetAsync($"{Route}/{audit}")).StatusCode);

        // One they read and may not run is a 403; one they may not read is not there.
        if (!inventories)
            Assert.Equal(reads ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound, (await client.PostAsync($"{Route}/{theirs}/complete")).StatusCode);
        if (!audits)
            Assert.Equal("not-found", await CodeAsync(await client.PostAsync($"{Route}/{audit}/complete"), HttpStatusCode.NotFound));
        else if (role != RoleNames.Auditor)
            Assert.Equal("evidence-inventory.not-conductor", await CodeAsync(await client.PostAsync($"{Route}/{audit}/complete"), (HttpStatusCode)422));

        // Whoever may audit cancels an inventory in the way of one, as those who may run it do.
        Assert.Equal(inventories || audits ? HttpStatusCode.NoContent : reads ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound,
            (await client.PostAsync($"{Route}/{theirs}/cancel", new { reason = "In the way" })).StatusCode);
    }

    [Theory]
    [InlineData(RoleNames.Dispatcher)]
    [InlineData(RoleNames.Analyst)]
    [InlineData(RoleNames.InternalAffairs)]
    public async Task A_role_without_evidence_read_gets_403_on_every_route(string role)
    {
        using var agency = await NewAgencyAsync();
        var id = await OpenAsync(agency.Tech, "Inventory", agency.Locations["MAIN"]);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency.Id));
        foreach (var response in await EveryRouteAsync(client, id, agency.Locations["LOT"]))
            Assert.Equal("forbidden", await CodeAsync(response, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task Unauthenticated_gets_401_on_every_route()
    {
        using var client = host.NewClient();
        foreach (var response in await EveryRouteAsync(client, Guid.NewGuid(), Guid.NewGuid()))
            Assert.Equal("unauthenticated", await CodeAsync(response, HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task A_completed_counts_discrepancy_report_is_a_logged_pdf_and_an_audits_only_the_auditors()
    {
        using var agency = await NewAgencyAsync();
        var (_, missing, tag) = await InStorageAsync(agency);
        var id = await OpenAsync(agency.Tech, "Inventory", agency.Locations["MAIN"]);
        Assert.Equal("evidence-inventory.not-completed", await CodeAsync(await agency.Tech.PostAsync($"{Route}/{id}/print"), (HttpStatusCode)422));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Tech.PostAsync($"{Route}/{id}/complete")).StatusCode);

        var paper = await PdfAsync(await agency.Tech.PostAsync($"{Route}/{id}/print", new { recipient = "The city auditor" }));
        foreach (var words in (string[])["Evidence discrepancy report", tag, "Not found", "MAIN-GEN", "The city auditor", "None named", "Page 1 of"])
            Assert.Contains(words, paper);
        var row = Assert.Single(await host.AuditRowsForAsync(agency.TechAccount.UserId), r => r.RequestName == "PrintEvidenceInventoryCommand" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal(new HashSet<Guid?> { id, missing }, (await host.AuditSubjectsAsync(row.Id)).Select(s => s.RecordId).ToHashSet());
        await PdfAsync(await agency.Tech.PostAsync($"{Route}/{id}/print"));
        Assert.Equal(2, await host.RecordOutputCountAsync(agency.Id, RecordOutputs.EvidenceDiscrepancies));

        Assert.Equal("validation", await CodeAsync(await agency.Tech.PostAsync($"{Route}/{id}/print", new { recipient = new string('x', RecordOutputs.RecipientMaxLength + 1) }), HttpStatusCode.BadRequest));
        var audit = await OpenAsync(agency.Auditor, "Audit", agency.Locations["MAIN"]);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Auditor.PostAsync($"{Route}/{audit}/complete")).StatusCode);
        Assert.Equal("not-found", await CodeAsync(await agency.Tech.PostAsync($"{Route}/{audit}/print"), HttpStatusCode.NotFound));
        // A dispatcher prints records and reads no evidence.
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id));
        Assert.Equal("forbidden", await CodeAsync(await dispatcher.PostAsync($"{Route}/{id}/print"), HttpStatusCode.Forbidden));
        Assert.Equal(2, await host.RecordOutputCountAsync(agency.Id, RecordOutputs.EvidenceDiscrepancies));
    }

    [Fact]
    public async Task Another_agencys_count_and_location_are_not_there()
    {
        using var agency = await NewAgencyAsync();
        var id = await OpenAsync(agency.Tech, "Inventory", agency.Locations["MAIN"]);
        using var other = await NewAgencyAsync();
        foreach (var response in new[]
                 {
                     await other.Tech.GetAsync($"{Route}/{id}"),
                     await other.Tech.PostAsync($"{Route}/{id}/scans", new { locationId = other.Locations["MAIN"], tags = new[] { "EV-2026-000001" } }),
                     await other.Tech.PostAsync($"{Route}/{id}/complete"),
                     await other.Tech.PostAsync($"{Route}/{id}/cancel", new { reason = "x" }),
                     await other.Tech.PostAsync($"{Route}/{id}/print"),
                 })
            Assert.Equal("not-found", await CodeAsync(response, HttpStatusCode.NotFound));
        Assert.Equal("evidence.location.unknown", await CodeAsync(await other.Tech.PostAsync(Route, new { kind = "Inventory", locationId = agency.Locations["LOT"] }), (HttpStatusCode)422));
        Assert.Empty((await JsonAsync(await other.Tech.GetAsync(Route))).GetProperty("items").EnumerateArray());
        Assert.Equal("Open", (await JsonAsync(await agency.Tech.GetAsync($"{Route}/{id}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_change_without_the_antiforgery_token_is_refused_and_a_missing_or_wrong_field_is_400_on_it()
    {
        using var agency = await NewAgencyAsync();
        var id = await OpenAsync(agency.Tech, "Inventory", agency.Locations["MAIN"]);
        foreach (var (path, body) in new (string, object)[]
                 {
                     (Route, new { kind = "Inventory", locationId = agency.Locations["LOT"] }),
                     ($"{Route}/{id}/scans", new { locationId = agency.Locations["MAIN"], tags = new[] { "STRAY-1" } }),
                     ($"{Route}/{id}/complete", new { }),
                     ($"{Route}/{id}/cancel", new { reason = "x" }),
                     ($"{Route}/{id}/print", new { recipient = "x" }),
                 })
            Assert.Equal("antiforgery", await CodeAsync(await agency.Tech.SendAsync(HttpMethod.Post, path, body, withToken: false), HttpStatusCode.BadRequest));

        async Task RefusedOnAsync(string field, HttpResponseMessage response)
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), e => e.Name.StartsWith(field, StringComparison.OrdinalIgnoreCase));
        }
        await RefusedOnAsync("kind", await agency.Tech.PostAsync(Route, new { locationId = agency.Locations["LOT"] }));
        await RefusedOnAsync("LocationId", await agency.Tech.PostAsync(Route, new { kind = "Inventory" }));
        await RefusedOnAsync("Tags", await agency.Tech.PostAsync($"{Route}/{id}/scans", new { locationId = agency.Locations["MAIN"] }));
        await RefusedOnAsync("Tags", await agency.Tech.PostAsync($"{Route}/{id}/scans",
            new { locationId = agency.Locations["MAIN"], tags = Enumerable.Range(1, 201).Select(i => $"STRAY-{i}").ToArray() }));
        await RefusedOnAsync("Tags[1]", await agency.Tech.PostAsync($"{Route}/{id}/scans",
            new { locationId = agency.Locations["MAIN"], tags = new[] { "STRAY-1", "no spaces" } }));
        await RefusedOnAsync("Reason", await agency.Tech.PostAsync($"{Route}/{id}/cancel", new { reason = " " }));
        await RefusedOnAsync("SortField", await agency.Tech.GetAsync($"{Route}?sort=tag"));
        await RefusedOnAsync("PageSize", await agency.Tech.GetAsync($"{Route}/{id}?pageSize=201"));

        var count = await JsonAsync(await agency.Tech.GetAsync($"{Route}/{id}?show=All"));
        Assert.Equal(("Open", 0), (count.GetProperty("status").GetString(), count.GetProperty("lines").GetProperty("totalCount").GetInt32()));
        Assert.Single((await JsonAsync(await agency.Tech.GetAsync(Route))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task With_the_evidence_module_switched_off_every_route_is_refused_and_the_count_is_kept()
    {
        using var agency = await NewAgencyAsync();
        var id = await OpenAsync(agency.Tech, "Inventory", agency.Locations["MAIN"]);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency.Id));
        var off = await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var version = (await off.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetInt64();
        foreach (var response in await EveryRouteAsync(agency.Tech, id, agency.Locations["LOT"]))
            Assert.Equal("module-switched-off", await CodeAsync(response, HttpStatusCode.Forbidden));
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = true, expectedVersion = version, confirmRestrictedAccess = true })).StatusCode);
        Assert.Equal("Open", (await JsonAsync(await agency.Tech.GetAsync($"{Route}/{id}"))).GetProperty("status").GetString());
    }

    /// <summary>One request on each count route.</summary>
    private static async Task<List<HttpResponseMessage>> EveryRouteAsync(ApiClient client, Guid id, Guid locationId) =>
    [
        await client.GetAsync(Route),
        await client.PostAsync(Route, new { kind = "Inventory", locationId }),
        await client.GetAsync($"{Route}/{id}"),
        await client.PostAsync($"{Route}/{id}/scans", new { locationId, tags = new[] { "STRAY-1" } }),
        await client.PostAsync($"{Route}/{id}/complete"),
        await client.PostAsync($"{Route}/{id}/cancel", new { reason = "x" }),
        await client.PostAsync($"{Route}/{id}/print"),
    ];
}
