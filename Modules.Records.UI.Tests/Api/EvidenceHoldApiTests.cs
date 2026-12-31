using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Holds on evidence through the HTTP API (roadmap 1.11 PR 4a, D11) over the real host: one placed on an item and one on its report,
/// read, lifted and refused, with their enumerations as strings; the list's <c>onHold</c>; a concluded prosecution released; who may
/// place and read, by role, and what each is told (D24); every route's 401, 403 and 400 without the antiforgery token; a field missing
/// or wrong as a 400 on it; another agency's item, report and hold not found; and every route refused with the module switched off. And
/// how long an item is kept, with the queue of those kept long enough (PR 4b).
/// Which records hold an item is <c>EvidenceHoldFlowTests</c>' in the integration tests. Each test uses an agency of its own.
/// </summary>
public sealed class EvidenceHoldApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Holds = "/api/v1/evidence-holds";
    private const string Releases = "/api/v1/evidence-hold-releases";

    /// <summary>An agency with an item its investigator took in from an open incident, and its commander, who places holds.</summary>
    private sealed record Agency(Guid Id, ApiClient Investigator, ApiClient Commander, TestAccount CommanderAccount, Guid Incident, Guid Item, string Tag) : IDisposable
    {
        public string ItemHolds => $"/api/v1/evidence/{Item}/holds";
        public string ReportHolds => $"{Holds}?ownerType=Incident&ownerId={Incident}";

        public void Dispose()
        {
            Investigator.Dispose();
            Commander.Dispose();
        }
    }

    private async Task<Agency> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        var seized = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "6", "Seized");
        Guid locker;
        using (var tech = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.EvidenceTechnician, agency)))
        {
            await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
            locker = (await JsonAsync(await tech.GetAsync("/api/v1/evidence-locations"))).EnumerateArray()
                .Single(l => l.GetProperty("code").GetString() == "MAIN-DROP").GetProperty("id").GetGuid();
        }
        var investigator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator, agency));
        var incident = await CreateIncidentAsync(investigator);
        var linked = await JsonAsync(await investigator.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = await CreatePropertyItemAsync(investigator), roleId = seized }), HttpStatusCode.Created);
        var taken = await JsonAsync(await investigator.PostAsync("/api/v1/evidence", new
        {
            ownerId = incident,
            entryId = linked.GetProperty("involvementId").GetGuid(),
            custodyReason = "Evidence",
            categoryCode = "GeneralEvidence",
            values = new { quantity = 1, packagingCode = "PaperBag", sealNumber = "S-100" },
            dropOffLocationId = locker,
        }), HttpStatusCode.Created);
        var commander = await host.CreateUserAsync(RoleNames.Command, agency);
        return new Agency(agency, investigator, await host.SignedInAsync(commander), commander, incident,
            taken.GetProperty("id").GetGuid(), taken.GetProperty("tagNumber").GetString()!);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected) => Problem.Code(await Problem.ReadAsync(response, expected));

    private static async Task<Guid> PlacedAsync(HttpResponseMessage response) => (await JsonAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<List<JsonElement>> HoldsAsync(ApiClient client, string path) =>
        (await JsonAsync(await client.GetAsync(path))).GetProperty("holds").EnumerateArray().ToList();

    private static List<string?> Reasons(IEnumerable<JsonElement> holds) => holds.Select(h => h.GetProperty("reason").GetString()).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task A_commander_holds_an_item_and_its_report_reads_them_back_and_lifts_them()
    {
        using var agency = await NewAgencyAsync();
        var onItem = await PlacedAsync(await agency.Commander.PostAsync(agency.ItemHolds, new { reason = "CourtOrder", court = "County Court", orderNumber = "12-1", note = "Keep for the appeal." }));
        var onReport = await PlacedAsync(await agency.Commander.PostAsync(Holds, new { ownerType = "Incident", ownerId = agency.Incident, reason = "Prosecutor" }));

        var holds = await HoldsAsync(agency.Commander, agency.ItemHolds);
        Assert.Equal(["CourtOrder", "Prosecutor", "ReportOpen"], Reasons(holds));
        var ordered = holds.Single(h => h.GetProperty("holdId").ValueKind == JsonValueKind.String && h.GetProperty("holdId").GetGuid() == onItem);
        Assert.Equal(("County Court", "12-1", "Keep for the appeal."),
            (ordered.GetProperty("court").GetString(), ordered.GetProperty("orderNumber").GetString(), ordered.GetProperty("note").GetString()));
        Assert.Equal(agency.Incident, holds.Single(h => h.GetProperty("reason").GetString() == "ReportOpen").GetProperty("ownerId").GetGuid());
        Assert.Equal(onReport, Assert.Single(await HoldsAsync(agency.Commander, agency.ReportHolds)).GetProperty("holdId").GetGuid());
        Assert.Contains((await JsonAsync(await agency.Commander.GetAsync("/api/v1/evidence?onHold=true"))).GetProperty("items").EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == agency.Item);

        // The investigator reads why it is held, and nothing of what was typed.
        var seen = await JsonAsync(await agency.Investigator.GetAsync(agency.ItemHolds));
        Assert.Equal(["CourtOrder", "Prosecutor", "ReportOpen"], Reasons(seen.GetProperty("holds").EnumerateArray()));
        Assert.DoesNotContain("County Court", seen.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(onItem.ToString(), seen.GetRawText(), StringComparison.Ordinal);

        Assert.Equal("evidence.hold.court", await CodeAsync(await agency.Commander.PostAsync($"{Holds}/{onItem}/lift", new { reason = "Released." }), (HttpStatusCode)422));
        Assert.Equal(HttpStatusCode.NoContent,
            (await agency.Commander.PostAsync($"{Holds}/{onItem}/lift", new { reason = "Released.", court = "County Court", orderNumber = "12-2" })).StatusCode);
        Assert.Equal("evidence.hold.lifted", await CodeAsync(
            await agency.Commander.PostAsync($"{Holds}/{onItem}/lift", new { reason = "Released.", court = "County Court", orderNumber = "12-2" }), (HttpStatusCode)422));
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Commander.PostAsync($"{Holds}/{onReport}/lift", new { reason = "The DA is done." })).StatusCode);
        Assert.Equal(["ReportOpen"], Reasons(await HoldsAsync(agency.Commander, agency.ItemHolds)));
        var lifted = (await HoldsAsync(agency.Commander, agency.ItemHolds + "?includeLifted=true")).Single(h => h.GetProperty("lift").ValueKind == JsonValueKind.Object
            && h.GetProperty("holdId").GetGuid() == onItem);
        Assert.Equal(("Lifted", "12-2"), (lifted.GetProperty("lift").GetProperty("kind").GetString(), lifted.GetProperty("lift").GetProperty("reference").GetString()));

        // The access rows name the item, the report and the hold, and nothing typed; a change row has that only among its values.
        var rows = await host.AuditRowsForAsync(agency.CommanderAccount.UserId);
        Assert.Contains(agency.Incident, (await host.AuditSubjectsAsync(rows.First(r => r.RequestName == "GetEvidenceHoldsQuery").Id)).Select(s => s.RecordId));
        Assert.Equal(["Lifted", "Placed"], rows.Where(r => r.RecordType == AuditSubjects.EvidenceHold && r.RequestName is null
                && r.Payload!.Contains(onItem.ToString(), StringComparison.Ordinal))
            .Select(r => r.ActionType).Order(StringComparer.Ordinal));
        Assert.Contains(rows, r => r.RequestName == "LiftEvidenceHoldCommand" && r.Outcome == AuditOutcomes.Rejected && r.AggregateId == onItem);
        Assert.All(rows, r => Assert.DoesNotContain("County Court", r.Message + AuditLogValues.WithoutValues(r.Payload ?? ""), StringComparison.Ordinal));
        Assert.All(rows, r => Assert.DoesNotContain("appeal", r.Message + AuditLogValues.WithoutValues(r.Payload ?? ""), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_prosecution_is_released_on_the_report_it_is_about()
    {
        using var agency = await NewAgencyAsync();
        var report = await JsonAsync(await agency.Commander.GetAsync(agency.ReportHolds));
        Assert.Equal((false, false, 0), (report.GetProperty("voidedReportHeld").GetBoolean(), report.GetProperty("prosecutionPending").GetBoolean(), report.GetProperty("releases").GetArrayLength()));

        object Concluded(string on) => new { kind = "ProsecutionConcluded", ownerType = "Incident", ownerId = agency.Incident, court = "County Court", reference = "12-1", prosecutionConcludedOn = on };
        Assert.Equal("evidence.hold.nothing-to-release", await CodeAsync(await agency.Commander.PostAsync(Releases, Concluded("2026-12-01")), (HttpStatusCode)422));
        Assert.Equal("evidence.hold.nothing-to-release", await CodeAsync(await agency.Commander.PostAsync(Releases,
            new { kind = "VoidedReport", ownerType = "Incident", ownerId = agency.Incident, reason = "Entered twice." }), (HttpStatusCode)422));

        // On an arrest linked to it there is one, until it is recorded as concluded.
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency.Id));
        var arrest = await CreateArrestAsync(admin, incidentId: agency.Incident);
        Assert.Equal(["ProsecutionPending", "ReportOpen"], Reasons(await HoldsAsync(agency.Commander, agency.ItemHolds)));
        await PlacedAsync(await agency.Commander.PostAsync(Releases, new { kind = "ProsecutionConcluded", ownerType = "Arrest", ownerId = arrest, court = "County Court", reference = "12-1", prosecutionConcludedOn = "2026-12-01" }));
        Assert.Equal(["ReportOpen"], Reasons(await HoldsAsync(agency.Commander, agency.ItemHolds)));
        var release = Assert.Single((await JsonAsync(await agency.Commander.GetAsync($"{Holds}?ownerType=Arrest&ownerId={arrest}"))).GetProperty("releases").EnumerateArray());
        Assert.Equal(("ProsecutionConcluded", "2026-12-01"), (release.GetProperty("kind").GetString(), release.GetProperty("prosecutionConcludedOn").GetString()));
        Assert.Empty((await JsonAsync(await agency.Investigator.GetAsync($"{Holds}?ownerType=Arrest&ownerId={arrest}"))).GetProperty("releases").EnumerateArray());
    }

    [Theory]
    [InlineData(RoleNames.Command, true, true)]
    [InlineData(RoleNames.Supervisor, true, true)]
    [InlineData(RoleNames.RecordsSupervisor, true, true)]
    [InlineData(RoleNames.Admin, false, true)]
    [InlineData(RoleNames.EvidenceTechnician, false, true)]
    [InlineData(RoleNames.Records, false, true)]
    [InlineData(RoleNames.Dispatcher, false, false)]
    [InlineData(RoleNames.Analyst, false, false)]
    public async Task Each_role_places_and_reads_what_its_permissions_allow(string role, bool places, bool reads)
    {
        using var agency = await NewAgencyAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency.Id));
        foreach (var path in new[] { agency.ItemHolds, agency.ReportHolds })
            Assert.Equal(reads ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        var hold = await PlacedAsync(await agency.Commander.PostAsync(agency.ItemHolds, new { reason = "LegalHold" }));
        foreach (var (path, body, ok) in new (string, object, HttpStatusCode)[]
                 {
                     (agency.ItemHolds, new { reason = "LegalHold" }, HttpStatusCode.Created),
                     (Holds, new { ownerType = "Incident", ownerId = agency.Incident, reason = "LegalHold" }, HttpStatusCode.Created),
                     ($"{Holds}/{hold}/lift", new { reason = "Settled." }, HttpStatusCode.NoContent),
                     (Releases, new { kind = "VoidedReport", ownerType = "Incident", ownerId = agency.Incident, reason = "Entered twice." }, (HttpStatusCode)422),
                 })
            Assert.Equal(places ? ok : HttpStatusCode.Forbidden, (await client.PostAsync(path, body)).StatusCode);
    }

    [Fact]
    public async Task A_restricted_report_is_a_related_report_to_whoever_may_not_see_it()
    {
        using var agency = await NewAgencyAsync();
        await PlacedAsync(await agency.Commander.PostAsync(Holds, new { ownerType = "Incident", ownerId = agency.Incident, reason = "Prosecutor", note = "About a sergeant." }));
        await host.SendAsAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency.Id),
            new RestrictRecordCommand(RestrictableRecordTypes.Incident, agency.Incident, RestrictionCategories.Sensitive, "Officer-involved"));

        // The technician keeps the item, and is told a report they may not see holds it.
        var tech = await host.CreateUserAsync(RoleNames.EvidenceTechnician, agency.Id);
        using var client = await host.SignedInAsync(tech);
        var read = await JsonAsync(await client.GetAsync(agency.ItemHolds));
        Assert.Equal(["Prosecutor", "ReportOpen"], Reasons(read.GetProperty("holds").EnumerateArray()));
        Assert.All(read.GetProperty("holds").EnumerateArray(), h => Assert.True(h.GetProperty("onUnseenReport").GetBoolean()));
        Assert.DoesNotContain(agency.Incident.ToString(), read.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("sergeant", read.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("not-found", await CodeAsync(await client.GetAsync(agency.ReportHolds), HttpStatusCode.NotFound));

        // Nor does the access row name the report they were not told of.
        var row = Assert.Single(await host.AuditRowsForAsync(tech.UserId), r => r.RequestName == "GetEvidenceHoldsQuery");
        Assert.Equal(agency.Item, row.AggregateId);
        Assert.DoesNotContain(await host.AuditSubjectsAsync(row.Id), s => s.RecordId == agency.Incident);
    }

    [Fact]
    public async Task Evidence_kept_long_enough_is_listed_with_why_to_whoever_reads_evidence()
    {
        const string queue = "/api/v1/evidence/eligible";
        using var agency = await NewAgencyAsync();
        var kept = (await JsonAsync(await agency.Investigator.GetAsync(agency.ItemHolds))).GetProperty("retention");
        Assert.Equal(["ReportClosed:90"], kept.GetProperty("rules").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal((0, JsonValueKind.Null), (kept.GetProperty("law").GetArrayLength(), kept.GetProperty("eligibleOn").ValueKind));
        Assert.Equal(0, (await JsonAsync(await agency.Investigator.GetAsync(queue))).GetProperty("totalCount").GetInt32());

        // Found property, taken in long ago, from a report since closed.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var longAgo = new DateTime(2026, 5, 4, 17, 0, 0, DateTimeKind.Utc);
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == agency.Item).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.CustodyReason, EvidenceCustodyReason.FoundProperty).SetProperty(i => i.Status, EvidenceStatus.InStorage).SetProperty(i => i.SubmittedAtUtc, longAgo));
        }
        await host.SetIncidentStatusAsync(agency.Incident, RecordStatus.Closed);
        var listed = Assert.Single((await JsonAsync(await agency.Investigator.GetAsync(queue + "?page=1&pageSize=10"))).GetProperty("items").EnumerateArray());
        Assert.Equal((agency.Item, agency.Tag, "FoundProperty"),
            (listed.GetProperty("item").GetProperty("id").GetGuid(), listed.GetProperty("item").GetProperty("tagNumber").GetString(), listed.GetProperty("item").GetProperty("custodyReason").GetString()));
        Assert.Equal(("Intake:30", "2026-06-03"),
            (listed.GetProperty("retention").GetProperty("rules")[0].GetString(), listed.GetProperty("retention").GetProperty("eligibleOn").GetString()));
        Assert.Equal(agency.Item, Assert.Single((await JsonAsync(await agency.Investigator.GetAsync("/api/v1/evidence?eligible=true"))).GetProperty("items").EnumerateArray())
            .GetProperty("id").GetGuid());

        // A hold keeps it, whatever its day.
        await PlacedAsync(await agency.Commander.PostAsync(agency.ItemHolds, new { reason = "LegalHold" }));
        Assert.Equal(0, (await JsonAsync(await agency.Investigator.GetAsync(queue))).GetProperty("totalCount").GetInt32());
        Assert.Equal("2026-06-03", (await JsonAsync(await agency.Investigator.GetAsync(agency.ItemHolds))).GetProperty("retention").GetProperty("eligibleOn").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Investigator.GetAsync(queue + "?page=0")).StatusCode);
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id));
        Assert.Equal("forbidden", await CodeAsync(await dispatcher.GetAsync(queue), HttpStatusCode.Forbidden));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, Guid.NewGuid()));
        Assert.Equal(0, (await JsonAsync(await other.GetAsync(queue))).GetProperty("totalCount").GetInt32());
        using var nobody = host.NewClient();
        Assert.Equal("unauthenticated", await CodeAsync(await nobody.GetAsync(queue), HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task Unauthenticated_gets_401_on_every_route()
    {
        using var client = host.NewClient();
        foreach (var response in await EveryRouteAsync(client, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()))
            Assert.Equal("unauthenticated", await CodeAsync(response, HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task Another_agencys_item_report_and_hold_are_not_there()
    {
        using var agency = await NewAgencyAsync();
        var hold = await PlacedAsync(await agency.Commander.PostAsync(agency.ItemHolds, new { reason = "LegalHold" }));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, Guid.NewGuid()));
        foreach (var response in await EveryRouteAsync(other, agency.Item, agency.Incident, hold))
            Assert.Equal("not-found", await CodeAsync(response, HttpStatusCode.NotFound));
        Assert.Equal(["LegalHold", "ReportOpen"], Reasons(await HoldsAsync(agency.Commander, agency.ItemHolds)));
    }

    [Fact]
    public async Task A_change_without_the_antiforgery_token_is_refused_and_a_missing_or_wrong_field_is_400_on_it()
    {
        using var agency = await NewAgencyAsync();
        var hold = await PlacedAsync(await agency.Commander.PostAsync(agency.ItemHolds, new { reason = "LegalHold" }));
        foreach (var (path, body) in new (string, object)[]
                 {
                     (agency.ItemHolds, new { reason = "LegalHold" }),
                     (Holds, new { ownerType = "Incident", ownerId = agency.Incident, reason = "LegalHold" }),
                     ($"{Holds}/{hold}/lift", new { reason = "Settled." }),
                     (Releases, new { kind = "VoidedReport", ownerType = "Incident", ownerId = agency.Incident, reason = "Entered twice." }),
                 })
            Assert.Equal("antiforgery", await CodeAsync(await agency.Commander.SendAsync(HttpMethod.Post, path, body, withToken: false), HttpStatusCode.BadRequest));

        async Task RefusedOnAsync(string field, string path, object body)
        {
            var problem = await Problem.ReadAsync(await agency.Commander.PostAsync(path, body), HttpStatusCode.BadRequest);
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
        }
        await RefusedOnAsync("reason", agency.ItemHolds, new { note = "No reason given." });
        await RefusedOnAsync("Reason", agency.ItemHolds, new { reason = "ReportOpen" }); // the records' own
        await RefusedOnAsync("Note", agency.ItemHolds, new { reason = "Other" });
        await RefusedOnAsync("Note", agency.ItemHolds, new { reason = "LegalHold", note = new string('x', 501) });
        await RefusedOnAsync("Court", agency.ItemHolds, new { reason = "CourtOrder", orderNumber = "12-1" });
        await RefusedOnAsync("OrderNumber", agency.ItemHolds, new { reason = "CourtOrder", court = "County Court" });
        await RefusedOnAsync("Court", agency.ItemHolds, new { reason = "LegalHold", court = "County Court" });
        await RefusedOnAsync("OwnerType", Holds, new { ownerType = "Warrant", ownerId = agency.Incident, reason = "LegalHold" });
        await RefusedOnAsync("OwnerId", Holds, new { ownerType = "Incident", reason = "LegalHold" });
        await RefusedOnAsync("Reason", $"{Holds}/{hold}/lift", new { reason = "ok" });
        await RefusedOnAsync("kind", Releases, new { ownerType = "Incident", ownerId = agency.Incident });
        await RefusedOnAsync("Kind", Releases, new { kind = "Lifted", ownerType = "Incident", ownerId = agency.Incident });
        await RefusedOnAsync("Reason", Releases, new { kind = "VoidedReport", ownerType = "Incident", ownerId = agency.Incident });
        await RefusedOnAsync("ProsecutionConcludedOn", Releases, new { kind = "ProsecutionConcluded", ownerType = "Incident", ownerId = agency.Incident, court = "County Court", reference = "12-1" });
        await RefusedOnAsync("Reference", Releases, new { kind = "ProsecutionConcluded", ownerType = "Incident", ownerId = agency.Incident, court = "County Court", prosecutionConcludedOn = "2026-12-01" });
        var type = await Problem.ReadAsync(await agency.Commander.GetAsync($"{Holds}?ownerType=Warrant&ownerId={agency.Incident}"), HttpStatusCode.BadRequest);
        Assert.Contains(type.GetProperty("errors").EnumerateObject(), e => e.Name.Equals("OwnerType", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, (await HoldsAsync(agency.Commander, agency.ItemHolds)).Count);
    }

    [Fact]
    public async Task With_the_evidence_module_switched_off_every_route_is_refused_and_the_hold_is_kept()
    {
        using var agency = await NewAgencyAsync();
        var hold = await PlacedAsync(await agency.Commander.PostAsync(agency.ItemHolds, new { reason = "LegalHold" }));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency.Id));
        var off = await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var version = (await off.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetInt64();
        foreach (var response in await EveryRouteAsync(agency.Commander, agency.Item, agency.Incident, hold))
            Assert.Equal("module-switched-off", await CodeAsync(response, HttpStatusCode.Forbidden));
        Assert.Equal("module-switched-off", await CodeAsync(await agency.Commander.GetAsync("/api/v1/evidence/eligible"), HttpStatusCode.Forbidden));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = true, expectedVersion = version, confirmRestrictedAccess = true })).StatusCode);
        Assert.Contains("LegalHold", Reasons(await HoldsAsync(agency.Commander, agency.ItemHolds)));
    }

    /// <summary>One request on each hold route.</summary>
    private static async Task<List<HttpResponseMessage>> EveryRouteAsync(ApiClient client, Guid item, Guid incident, Guid hold) =>
    [
        await client.GetAsync($"/api/v1/evidence/{item}/holds"),
        await client.PostAsync($"/api/v1/evidence/{item}/holds", new { reason = "LegalHold" }),
        await client.GetAsync($"{Holds}?ownerType=Incident&ownerId={incident}"),
        await client.PostAsync(Holds, new { ownerType = "Incident", ownerId = incident, reason = "LegalHold" }),
        await client.PostAsync($"{Holds}/{hold}/lift", new { reason = "Settled." }),
        await client.PostAsync(Releases, new { kind = "VoidedReport", ownerType = "Incident", ownerId = incident, reason = "Entered twice." }),
    ];
}
