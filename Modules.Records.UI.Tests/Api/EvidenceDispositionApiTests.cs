using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Requests to dispose of evidence through the HTTP API (roadmap 1.11 PR 5a, D14 and D15) over the real host: a destruction asked for,
/// signed off by the case officer and for the prosecutor, approved by someone else, and carried out before a witness who confirms it; a return to the owner; what is
/// refused, with each item's rule; the version of the terms a client read; items taken off and a request cancelled; who may do and read what, by role; every route's 401, 403 and 400
/// without the antiforgery token; a field missing or wrong as a 400 on it; another agency's request not found; and every route refused
/// with the module switched off. Who may decide what is <c>EvidenceHoldFlowTests</c>' in the integration tests. Each test uses an agency of its own.
/// </summary>
public sealed class EvidenceDispositionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Dispositions = "/api/v1/evidence-dispositions";
    private static readonly object Shred = new { reason = "Marigold is over.", destructionMethodCode = "Shredding" };
    private static readonly DateTime LongAgo = new(2026, 2, 2, 17, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// An agency in a state with no evidence rules of its own, with an item from a report closed long ago: the investigator who wrote it is its
    /// case officer, one technician asks, another records what the prosecutor sent, and a supervisor decides.
    /// </summary>
    private sealed record Agency(Guid Id, ApiClient CaseOfficer, ApiClient Tech, TestAccount TechAccount, ApiClient OtherTech, ApiClient Approver,
        TestAccount ApproverAccount, Guid Item, string Tag) : IDisposable
    {
        public void Dispose()
        {
            foreach (var client in new[] { CaseOfficer, Tech, OtherTech, Approver })
                client.Dispose();
        }
    }

    private async Task<Agency> NewAgencyAsync(string state = "OK")
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency);
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.AgencyState, state);
        var seized = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "6", "Seized");
        var techAccount = await host.CreateUserAsync(RoleNames.EvidenceTechnician, agency);
        var tech = await host.SignedInAsync(techAccount);
        await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
        var locker = (await JsonAsync(await tech.GetAsync("/api/v1/evidence-locations"))).EnumerateArray()
            .Single(l => l.GetProperty("code").GetString() == "MAIN-DROP").GetProperty("id").GetGuid();
        var investigator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator, agency));
        var incident = await CreateIncidentAsync(investigator);
        var linked = await JsonAsync(await investigator.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = await CreatePropertyItemAsync(investigator), roleId = seized }), HttpStatusCode.Created);
        var taken = await JsonAsync(await investigator.PostAsync("/api/v1/evidence", new
        {
            ownerId = incident, entryId = linked.GetProperty("involvementId").GetGuid(), custodyReason = "Evidence", categoryCode = "GeneralEvidence",
            values = new { quantity = 1, packagingCode = "PaperBag" }, dropOffLocationId = locker,
        }), HttpStatusCode.Created);
        var item = taken.GetProperty("id").GetGuid();
        await host.SetIncidentStatusAsync(incident, RecordStatus.Closed);
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.ClosedAtUtc, LongAgo));
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, EvidenceStatus.InStorage).SetProperty(i => i.SubmittedAtUtc, LongAgo));
        }
        var approver = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        return new Agency(agency, investigator, tech, techAccount, await host.SignedInAsync(await host.CreateUserAsync(RoleNames.EvidenceTechnician, agency)),
            await host.SignedInAsync(approver), approver, item, taken.GetProperty("tagNumber").GetString()!);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected) => Problem.Code(await Problem.ReadAsync(response, expected));

    private static async Task<Guid> AskedAsync(Agency agency) => (await JsonAsync(
        await agency.Tech.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { agency.Item } }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static object OfficerSigns(Agency agency, int version = 1) => new { kind = "CaseOfficer", termsVersion = version, itemIds = new[] { agency.Item } };

    private static object ProsecutorSigns(Agency agency, int version = 1, bool attestsGround = false) => new
    {
        kind = "Prosecutor", termsVersion = version, itemIds = new[] { agency.Item }, prosecutorName = "Quincy Reyes", prosecutorOffice = "Heliotrope County Attorney",
        signedOn = "2026-12-01", documentReference = "Letter 26-114", attestsGround,
    };

    private static object Decides(Agency agency, bool approve, int version = 1, string? note = null) => new { termsVersion = version, approve, itemIds = new[] { agency.Item }, note };

    /// <summary>The one refusal of a batch: the item as it was named, and the rule's code.</summary>
    private static async Task<(string? Item, string? Code)> RefusalAsync(HttpResponseMessage response)
    {
        var refusal = Assert.Single((await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity)).GetProperty("refusals").EnumerateArray());
        return (refusal.GetProperty("item").GetString(), refusal.GetProperty("code").GetString());
    }

    private static JsonElement ItemOf(JsonElement disposition) => Assert.Single(disposition.GetProperty("items").EnumerateArray());

    private static List<string?> Strings(JsonElement list) => list.EnumerateArray().Select(s => s.GetString()).ToList();

    private static async Task<List<Guid>> ListAsync(ApiClient client, string query = "") => (await JsonAsync(await client.GetAsync(Dispositions + query)))
        .GetProperty("items").EnumerateArray().Select(d => d.GetProperty("id").GetGuid()).ToList();

    [Fact]
    public async Task A_destruction_is_asked_for_signed_off_and_approved_and_no_word_of_it_is_in_the_audit_rows()
    {
        using var agency = await NewAgencyAsync();
        var response = await agency.Tech.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, tags = new[] { agency.Tag.ToLowerInvariant() } });
        var opened = await JsonAsync(response, HttpStatusCode.Created);
        var id = opened.GetProperty("id").GetGuid();
        Assert.Equal((1, agency.Item, $"{Dispositions}/{id}"),
            (opened.GetProperty("termsVersion").GetInt32(), Assert.Single(opened.GetProperty("itemIds").EnumerateArray()).GetGuid(), response.Headers.Location!.OriginalString));

        var read = await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{id}"));
        Assert.Equal(("Destroy", "Requested", "Shredding", true), (read.GetProperty("kind").GetString(), read.GetProperty("status").GetString(),
            read.GetProperty("terms").GetProperty("destructionMethodCode").GetString(), read.GetProperty("needsDestructionWitness").GetBoolean()));
        var item = ItemOf(read);
        Assert.Equal((agency.Item, agency.Tag, "Open", false), (item.GetProperty("itemId").GetGuid(), item.GetProperty("tagNumber").GetString(),
            item.GetProperty("state").GetString(), item.GetProperty("callerMayDecide").GetBoolean()));
        Assert.Equal(["CaseOfficer", "Prosecutor"], Strings(item.GetProperty("signOffsNeeded")));
        Assert.Empty(Strings(item.GetProperty("blockers")));
        Assert.Equal([id], await ListAsync(agency.CaseOfficer, "?awaitingMySignOff=true"));

        Assert.Equal((agency.Tag, "evidence.sign-off-required"), await RefusalAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true))));
        Assert.Equal((agency.Tag, "evidence.sign-off.not-case-officer"), await RefusalAsync(await agency.Tech.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency))));
        Assert.Equal("evidence.separation-of-duties", await CodeAsync(await agency.Tech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency)), HttpStatusCode.UnprocessableEntity));
        await JsonAsync(await agency.CaseOfficer.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency)));
        Assert.Empty(await ListAsync(agency.CaseOfficer, "?awaitingMySignOff=true"));
        await JsonAsync(await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency)));

        Assert.True(ItemOf(await JsonAsync(await agency.Approver.GetAsync($"{Dispositions}/{id}"))).GetProperty("callerMayDecide").GetBoolean());
        var decided = await JsonAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true, note: "Marigold, seen.")));
        Assert.Equal(("Approved", 1), (decided.GetProperty("status").GetString(), decided.GetProperty("termsVersion").GetInt32()));
        Assert.Equal([id], await ListAsync(agency.Approver, $"?status=Approved&kind=Destroy&itemId={agency.Item}&sort=number&descending=false&page=1&pageSize=10"));

        // Each act names the request and the item, named by its tag or not, and the rows hold nothing typed.
        var rows = (await host.AuditRowsForAsync(agency.TechAccount.UserId)).Concat(await host.AuditRowsForAsync(agency.ApproverAccount.UserId)).ToList();
        foreach (var name in new[] { "RequestEvidenceDispositionCommand", "GetEvidenceDispositionQuery", "DecideEvidenceDispositionCommand", "RecordProsecutorSignOffCommand" })
            Assert.Equal(new[] { agency.Item, id }.Order(), (await host.AuditSubjectsAsync(rows.Last(r => r.RequestName == name).Id)).Select(s => s.RecordId!.Value).Distinct().Order());
        Assert.Equal(["Approved", "Requested"], rows.Where(r => r.RecordType == AuditSubjects.EvidenceDisposition && r.RequestName is null).Select(r => r.ActionType).Order(StringComparer.Ordinal));
        foreach (var word in new[] { "Marigold", "Reyes", "Heliotrope", "26-114" })
            Assert.All(rows, r => Assert.DoesNotContain(word, r.Message + r.Payload, StringComparison.OrdinalIgnoreCase));
    }

    private static object CarriesOut(Agency agency, Guid? witness, int version = 1, object? receipt = null, string? reason = null, string[]? attestations = null) =>
        new { termsVersion = version, itemIds = new[] { agency.Item }, witnessUserId = witness, receipt, reason, attestations };

    [Fact]
    public async Task A_destruction_is_carried_out_before_a_witness_and_ends_the_items_custody_once_they_confirm_it()
    {
        using var agency = await NewAgencyAsync();
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency.Id);
        using var officer = await host.SignedInAsync(officerAccount);
        var asked = await AskedAsync(agency);
        var carryOut = $"{Dispositions}/{asked}/carry-out";
        // Not approved yet, and what is in its way is said by the item's tag.
        Assert.Equal((agency.Tag, "evidence.sign-off-required"), await RefusalAsync(await agency.Tech.PostAsync(carryOut, CarriesOut(agency, officerAccount.UserId))));
        await JsonAsync(await agency.CaseOfficer.PostAsync($"{Dispositions}/{asked}/sign-offs", OfficerSigns(agency)));
        await JsonAsync(await agency.OtherTech.PostAsync($"{Dispositions}/{asked}/sign-offs", ProsecutorSigns(agency)));
        Assert.Equal((agency.Tag, "evidence.disposition.not-approved"), await RefusalAsync(await agency.Tech.PostAsync(carryOut, CarriesOut(agency, officerAccount.UserId))));
        await JsonAsync(await agency.Approver.PostAsync($"{Dispositions}/{asked}/decisions", Decides(agency, approve: true)));

        Assert.False(ItemOf(await JsonAsync(await agency.OtherTech.GetAsync($"{Dispositions}/{asked}"))).GetProperty("callerMayCarryOut").GetBoolean());
        Assert.Equal((agency.Tag, "evidence.separation-of-duties"), await RefusalAsync(await agency.OtherTech.PostAsync(carryOut, CarriesOut(agency, officerAccount.UserId))));
        Assert.Equal((agency.Tag, "evidence.separation-of-duties"), await RefusalAsync(await agency.Tech.PostAsync(carryOut, CarriesOut(agency, agency.ApproverAccount.UserId))));
        Assert.True(ItemOf(await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{asked}"))).GetProperty("callerMayCarryOut").GetBoolean());
        Assert.Equal("evidence.disposition.terms-changed", await CodeAsync(await agency.Tech.PostAsync(carryOut, CarriesOut(agency, officerAccount.UserId, version: 2)), HttpStatusCode.Conflict));
        Assert.Equal("Approved", (await JsonAsync(await agency.Tech.PostAsync(carryOut, CarriesOut(agency, officerAccount.UserId, reason: "Marigold, burned at noon.")))).GetProperty("status").GetString());

        var waiting = ItemOf(await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{asked}"))).GetProperty("outcome");
        Assert.Equal((true, agency.TechAccount.UserId, officerAccount.UserId),
            (waiting.GetProperty("awaitsWitness").GetBoolean(), waiting.GetProperty("carriedOutByUserId").GetGuid(), waiting.GetProperty("witnessUserId").GetGuid()));
        Assert.Equal("evidence.disposition.awaits-witness", await CodeAsync(await agency.Tech.PostAsync($"{Dispositions}/{asked}/cancel", new { reason = "Asked too early." }), HttpStatusCode.UnprocessableEntity));
        var item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{agency.Item}"));
        Assert.Equal(("InStorage", "Destroyed"), (item.GetProperty("status").GetString(), item.GetProperty("disposedKind").GetString()));

        var confirms = new { itemId = agency.Item, eventId = waiting.GetProperty("custodyEventId").GetGuid() };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await agency.OtherTech.PostAsync("/api/v1/evidence/confirmations", confirms)).StatusCode);
        await JsonAsync(await officer.PostAsync("/api/v1/evidence/confirmations", confirms));
        var done = await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{asked}"));
        Assert.Equal(("Completed", "CarriedOut", false), (done.GetProperty("status").GetString(), ItemOf(done).GetProperty("state").GetString(), ItemOf(done).GetProperty("outcome").GetProperty("awaitsWitness").GetBoolean()));
        item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{agency.Item}"));
        Assert.Equal(("Disposed", "Destroyed", JsonValueKind.Null), (item.GetProperty("status").GetString(), item.GetProperty("disposedKind").GetString(), item.GetProperty("reviewOn").ValueKind));
        Assert.Equal("evidence.disposition.closed", await CodeAsync(await agency.Tech.PostAsync(carryOut, CarriesOut(agency, officerAccount.UserId)), HttpStatusCode.UnprocessableEntity));

        var rows = (await host.AuditRowsForAsync(agency.TechAccount.UserId)).Concat(await host.AuditRowsForAsync(officerAccount.UserId)).ToList();
        Assert.Equal(new[] { agency.Item, asked }.Order(), (await host.AuditSubjectsAsync(rows.Last(r => r.RequestName == "CarryOutEvidenceDispositionCommand").Id)).Select(s => s.RecordId!.Value).Distinct().Order());
        Assert.All(rows, r => Assert.DoesNotContain("Marigold", r.Message + r.Payload, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Terms_changed_since_they_were_read_are_a_409_and_the_new_ones_are_signed_and_decided()
    {
        using var agency = await NewAgencyAsync();
        var id = await AskedAsync(agency);
        await JsonAsync(await agency.CaseOfficer.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency)));
        var changed = await JsonAsync(await agency.Tech.PutAsync($"{Dispositions}/{id}", new { termsVersion = 1, terms = new { reason = "Marigold is over.", destructionMethodCode = "Smelting" } }));
        Assert.Equal(2, changed.GetProperty("termsVersion").GetInt32());
        foreach (var stale in new[]
                 {
                     await agency.CaseOfficer.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency)),
                     await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency)),
                     await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true)),
                     await agency.Tech.PutAsync($"{Dispositions}/{id}", new { termsVersion = 1, terms = Shred }),
                 })
            Assert.Equal("evidence.disposition.terms-changed", await CodeAsync(stale, HttpStatusCode.Conflict));

        var read = await JsonAsync(await agency.Approver.GetAsync($"{Dispositions}/{id}"));
        Assert.Equal(["CaseOfficer", "Prosecutor"], Strings(ItemOf(read).GetProperty("signOffsNeeded")));
        Assert.Equal("Shredding", Assert.Single(read.GetProperty("earlierTerms").EnumerateArray()).GetProperty("destructionMethodCode").GetString());
        var denied = await JsonAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: false, version: 2, note: "Not this year.")));
        Assert.Equal("Denied", denied.GetProperty("status").GetString());
    }

    [Fact]
    public async Task What_may_not_go_is_refused_by_its_tag_and_rule_and_an_item_is_free_again_once_its_request_ends()
    {
        using var agency = await NewAgencyAsync();
        var unknown = Guid.NewGuid();
        Assert.Equal((unknown.ToString(), "evidence.not-found"),
            await RefusalAsync(await agency.Tech.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { unknown } })));
        var first = await AskedAsync(agency);
        Assert.Equal((agency.Tag, "evidence.disposition.already-requested"),
            await RefusalAsync(await agency.Tech.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { agency.Item } })));
        // The last item is not taken off: the request is cancelled.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await agency.Tech.PostAsync($"{Dispositions}/{first}/items/remove", new { itemIds = new[] { agency.Item } })).StatusCode);
        Assert.Equal("Cancelled", (await JsonAsync(await agency.Approver.PostAsync($"{Dispositions}/{first}/cancel", new { reason = "Asked too early." }))).GetProperty("status").GetString());

        using (var commander = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency.Id)))
            await JsonAsync(await commander.PostAsync($"/api/v1/evidence/{agency.Item}/holds", new { reason = "LegalHold" }), HttpStatusCode.Created);
        Assert.Equal((agency.Tag, "evidence.on-hold"),
            await RefusalAsync(await agency.Tech.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { agency.Item } })));
        // What is held can still be kept.
        await JsonAsync(await agency.Tech.PostAsync(Dispositions, new { kind = "Retain", terms = new { reason = "Still held." }, itemIds = new[] { agency.Item } }), HttpStatusCode.Created);
    }

    /// <summary>
    /// A return to the owner (PR 5b-2, D17): to whoever the report records or the request names, who shows identification of a kind the API
    /// lists, on what whoever gives it back checked, and with a receipt; and no word of who it was in the audit rows.
    /// </summary>
    [Fact]
    public async Task An_item_is_given_back_to_its_owner_with_a_receipt_and_the_audit_rows_do_not_say_to_whom()
    {
        using var agency = await NewAgencyAsync();
        await AcceptedAsync(agency);
        var items = new[] { agency.Item };
        async Task RefusedOnAsync(string field, HttpResponseMessage response) =>
            Assert.Equal([field], (await Problem.ReadAsync(response, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        // The report records no owner, so the request names whom it goes back to: somebody the index has.
        await RefusedOnAsync("Terms.RecipientNameId", await agency.Tech.PostAsync(Dispositions, new { kind = "ReturnToOwner", terms = new { reason = "Marigold is over." }, itemIds = items }));
        await RefusedOnAsync("Terms.RecipientNameId", await agency.Tech.PostAsync(Dispositions,
            new { kind = "ReturnToOwner", terms = new { reason = "Marigold is over.", recipientNameId = Guid.NewGuid() }, itemIds = items }));
        var owner = await CreatePersonAsync(agency.CaseOfficer, "Quillfeather");
        await RefusedOnAsync("Terms.RecipientNameId", await agency.Tech.PostAsync(Dispositions,
            new { kind = "Destroy", terms = new { reason = "Marigold is over.", destructionMethodCode = "Shredding", recipientNameId = owner }, itemIds = items }));
        var terms = new { reason = "Marigold is over.", recipientNameId = owner, orderCourt = "County Court at Law 2", orderNumber = "CC2-114", orderCondition = "Marigold is kept for the trial." };
        await RefusedOnAsync("Terms.OrderCondition", await agency.Tech.PostAsync(Dispositions,
            new { kind = "ReturnToOwner", terms = new { terms.reason, terms.recipientNameId, terms.orderCondition }, itemIds = items }));
        var id = (await JsonAsync(await agency.Tech.PostAsync(Dispositions, new { kind = "ReturnToOwner", terms, itemIds = items }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var read = await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{id}"));
        Assert.Equal((owner, "Quillfeather, Pat", false, "Marigold is kept for the trial."), (read.GetProperty("terms").GetProperty("recipientNameId").GetGuid(),
            read.GetProperty("terms").GetProperty("recipientName").GetString(), read.GetProperty("terms").GetProperty("recipientNotShown").GetBoolean(),
            read.GetProperty("terms").GetProperty("orderCondition").GetString()));
        Assert.Equal(["StolenCheckMade"], Strings(ItemOf(read).GetProperty("attestationsNeeded")));
        await JsonAsync(await agency.CaseOfficer.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency)));
        await JsonAsync(await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", new
        {
            kind = "Prosecutor", termsVersion = 1, itemIds = items, prosecutorName = "Quincy Reyes", prosecutorOffice = "Heliotrope County Attorney",
            signedOn = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), documentReference = "Letter 26-114",
        }));
        await JsonAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true)));

        Task<HttpResponseMessage> GiveBackAsync(object? receipt, string? identification, string[]? attestations) =>
            agency.Tech.PostAsync($"{Dispositions}/{id}/carry-out", new { termsVersion = 1, itemIds = items, receipt, identification, attestations });
        await RefusedOnAsync("Identification", await GiveBackAsync(null, null, ["StolenCheckMade"]));
        Assert.Equal(HttpStatusCode.BadRequest, (await GiveBackAsync(null, "LibraryCard", ["StolenCheckMade"])).StatusCode);
        await RefusedOnAsync("Receipt", await GiveBackAsync(new { personName = "Theo Quillfeather", personNumber = "00000001" }, "Passport", ["StolenCheckMade"]));
        Assert.Equal((agency.Tag, "evidence.disposition.attestation"), await RefusalAsync(await GiveBackAsync(null, "Passport", null)));
        Assert.Equal("Completed", (await JsonAsync(await GiveBackAsync(new { personName = "Theo Quillfeather" }, "Passport", ["StolenCheckMade"]))).GetProperty("status").GetString());

        var release = (await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{agency.Item}/chain"))).GetProperty("events").EnumerateArray()
            .Single(e => e.GetProperty("kind").GetString() == "ReleasedToOwner");
        Assert.Equal(("Quillfeather, Pat", "Theo Quillfeather", "Passport"), (release.GetProperty("recipientName").GetString(), release.GetProperty("receivedByName").GetString(),
            release.GetProperty("identificationSeen").GetString()));
        var printed = await agency.Tech.PostAsync("/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = agency.Item, eventId = release.GetProperty("id").GetGuid() } } });
        Assert.Equal((HttpStatusCode.OK, "application/pdf"), (printed.StatusCode, printed.Content.Headers.ContentType!.MediaType));

        var rows = (await host.AuditRowsForAsync(agency.TechAccount.UserId)).ToList();
        Assert.Contains(rows, r => r.RequestName == "CarryOutEvidenceDispositionCommand");
        foreach (var word in new[] { "Marigold", "Quillfeather", "Passport", "CC2-114", owner.ToString() })
            Assert.All(rows, r => Assert.DoesNotContain(word, r.Message + r.Payload, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The item on a shelf by its own acts, so that its chain replays: the agency's arrangement puts it in storage without one.</summary>
    private async Task AcceptedAsync(Agency agency)
    {
        using (var scope = host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == agency.Item)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.Submitted));
        var shelf = (await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence-locations"))).EnumerateArray()
            .Single(l => l.GetProperty("code").GetString() == "MAIN-GEN").GetProperty("id").GetGuid();
        await JsonAsync(await agency.OtherTech.PostAsync("/api/v1/evidence/custody-events", new { kind = "Accepted", itemIds = new[] { agency.Item }, locationId = shelf, sealIntact = true }));
    }

    /// <summary>
    /// What a state's own law asks for: the ground and the notices on the terms, the prosecutor's document that says the ground, the first day it
    /// may be done and what whoever carries it out attests (D18).
    /// </summary>
    [Fact]
    public async Task In_Texas_biological_evidence_goes_out_on_a_ground_its_notices_and_what_is_attested()
    {
        using var agency = await NewAgencyAsync("TX");
        await ReclassAsync(agency, EvidenceRetentionClasses.Biological);
        Assert.True((await JsonAsync(await agency.Tech.GetAsync("/api/v1/agency/settings"))).GetProperty("evidenceTakesStateTerms").GetBoolean());
        Assert.Equal((agency.Tag, "evidence.state"),
            await RefusalAsync(await agency.Tech.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { agency.Item } })));

        var state = new { ground = "SentenceServed", defendantNoticeProvedOn = "2026-03-02", attorneyNoticeMailedOn = "2026-03-04", courtNoticeMailedOn = "2026-03-04" };
        var terms = new { reason = "Marigold is over.", destructionMethodCode = "Incineration", state };
        var id = (await JsonAsync(await agency.Tech.PostAsync(Dispositions, new { kind = "Destroy", terms, itemIds = new[] { agency.Item } }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var read = await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{id}"));
        Assert.Equal(("SentenceServed", "2026-03-02"), (read.GetProperty("terms").GetProperty("state").GetProperty("ground").GetString(),
            read.GetProperty("terms").GetProperty("state").GetProperty("defendantNoticeProvedOn").GetString()));
        // The 91st day after the later of the two notices.
        Assert.Equal("2026-06-03", ItemOf(read).GetProperty("mayGoOn").GetString());
        Assert.Contains("art. 38.43", ItemOf(read).GetProperty("prosecutorMustAttest").GetString(), StringComparison.Ordinal);
        Assert.Equal(["NoObjectionReceived"], Strings(ItemOf(read).GetProperty("attestationsNeeded")));

        await JsonAsync(await agency.CaseOfficer.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency)));
        await JsonAsync(await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency)));
        Assert.Equal((agency.Tag, "evidence.sign-off-required"),
            await RefusalAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true))));
        await JsonAsync(await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency, attestsGround: true)));
        Assert.Equal([false, false, true], ItemOf(await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{id}"))).GetProperty("signOffs").EnumerateArray().Select(s => s.GetProperty("attestsGround").GetBoolean()).Order());
        await JsonAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true)));

        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency.Id);
        Assert.Equal((agency.Tag, "evidence.disposition.attestation"),
            await RefusalAsync(await agency.Tech.PostAsync($"{Dispositions}/{id}/carry-out", CarriesOut(agency, officerAccount.UserId))));
        await JsonAsync(await agency.Tech.PostAsync($"{Dispositions}/{id}/carry-out", CarriesOut(agency, officerAccount.UserId, attestations: ["NoObjectionReceived"])));
        var chain = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{agency.Item}/chain"));
        Assert.Equal(["NoObjectionReceived"], Strings(chain.GetProperty("events").EnumerateArray().Single(e => e.GetProperty("kind").GetString() == "Destroyed").GetProperty("attestations")));
    }

    [Fact]
    public async Task An_agency_elsewhere_gives_none_of_what_a_states_law_asks()
    {
        using var agency = await NewAgencyAsync();
        Assert.False((await JsonAsync(await agency.Tech.GetAsync("/api/v1/agency/settings"))).GetProperty("evidenceTakesStateTerms").GetBoolean());

        async Task FieldRefusedAsync(string field, HttpResponseMessage response)
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
            Assert.True(problem.TryGetProperty("errors", out var errors), problem.GetRawText());
            Assert.Equal([field], errors.EnumerateObject().Select(e => e.Name));
        }
        await FieldRefusedAsync("Terms.State", await agency.Tech.PostAsync(Dispositions,
            new { kind = "Destroy", terms = new { reason = "Marigold is over.", destructionMethodCode = "Shredding", state = new { ground = "SpecimenAcquitted" } }, itemIds = new[] { agency.Item } }));
        var id = await AskedAsync(agency);
        await FieldRefusedAsync("Prosecutor.AttestsGround", await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency, attestsGround: true)));
        await JsonAsync(await agency.CaseOfficer.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency)));
        await JsonAsync(await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency)));
        await JsonAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true)));
        var witness = await host.CreateUserAsync(RoleNames.Officer, agency.Id);
        await FieldRefusedAsync("Attestations", await agency.Tech.PostAsync($"{Dispositions}/{id}/carry-out", CarriesOut(agency, witness.UserId, attestations: ["SoldToLicensedDealer"])));
    }

    private async Task ReclassAsync(Agency agency, string retentionClass)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == agency.Item)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.RetentionClass, retentionClass));
    }

    [Theory]
    [InlineData(RoleNames.EvidenceTechnician, true, false, true)]
    [InlineData(RoleNames.Command, false, true, true)]
    [InlineData(RoleNames.Supervisor, false, true, true)]
    [InlineData(RoleNames.RecordsSupervisor, false, true, true)]
    [InlineData(RoleNames.Admin, false, false, true)]
    [InlineData(RoleNames.Records, false, false, true)]
    [InlineData(RoleNames.Auditor, false, false, true)]
    [InlineData(RoleNames.Dispatcher, false, false, false)]
    [InlineData(RoleNames.Analyst, false, false, false)]
    public async Task Each_role_asks_decides_and_reads_what_its_permissions_allow(string role, bool asks, bool decides, bool reads)
    {
        using var agency = await NewAgencyAsync();
        var id = await AskedAsync(agency);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency.Id));
        foreach (var path in new[] { Dispositions, $"{Dispositions}/{id}" })
            Assert.Equal(reads ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        if (reads)
            Assert.Equal(!asks && !decides, (await JsonAsync(await client.GetAsync($"{Dispositions}/{id}"))).GetProperty("wordsWithheld").GetBoolean());
        // An auditor prints no records by default.
        Assert.Equal(reads && role != RoleNames.Auditor ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await client.PostAsync($"{Dispositions}/{id}/print")).StatusCode);
        // Nobody else is its case officer, whatever they hold.
        Assert.Equal(reads ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.Forbidden, (await client.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency))).StatusCode);
        Assert.Equal(asks ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            (await client.PutAsync($"{Dispositions}/{id}", new { termsVersion = 1, terms = Shred })).StatusCode);
        Assert.Equal(asks ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.Forbidden,
            (await client.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { agency.Item } })).StatusCode);
        Assert.Equal(asks ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await client.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency))).StatusCode);
        Assert.Equal(decides ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.Forbidden,
            (await client.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: true))).StatusCode);
        // A custodian's act, whoever decided: nobody has approved it here.
        Assert.Equal(asks ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.Forbidden,
            (await client.PostAsync($"{Dispositions}/{id}/carry-out", CarriesOut(agency, agency.ApproverAccount.UserId))).StatusCode);
        Assert.Equal(asks || decides ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await client.PostAsync($"{Dispositions}/{id}/cancel", new { reason = "Asked too early." })).StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_gets_401_on_every_route()
    {
        using var client = host.NewClient();
        foreach (var response in await EveryRouteAsync(client, Guid.NewGuid(), Guid.NewGuid()))
            Assert.Equal("unauthenticated", await CodeAsync(response, HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task A_requests_record_is_a_logged_pdf_whose_words_are_for_who_works_on_it()
    {
        using var agency = await NewAgencyAsync();
        var id = await AskedAsync(agency);
        await JsonAsync(await agency.CaseOfficer.PostAsync($"{Dispositions}/{id}/sign-offs", OfficerSigns(agency)));
        await JsonAsync(await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency)));

        var paper = await PdfAsync(await agency.Tech.PostAsync($"{Dispositions}/{id}/print", new { recipient = "Example County District Attorney" }));
        foreach (var words in (string[])["Evidence disposition record", agency.Tag, "Marigold is over.", "Shredding", "Waiting for a sign-off or a decision", "Case officer's sign-off",
                     "Heliotrope County Attorney", "Nothing was carried out for the items above.", "Example County District Attorney", "Page 1 of"])
            Assert.Contains(words, paper);
        var rows = (await host.AuditRowsForAsync(agency.TechAccount.UserId)).Where(r => r.RequestName == "PrintEvidenceDispositionCommand").ToList();
        var named = (await Task.WhenAll(rows.Select(r => host.AuditSubjectsAsync(r.Id)))).SelectMany(s => s).Select(s => s.RecordId).ToList();
        Assert.Contains(id, named);
        Assert.Contains(agency.Item, named);
        Assert.All(rows, r => Assert.DoesNotContain("Marigold", r.Message + r.Payload, StringComparison.OrdinalIgnoreCase));
        await PdfAsync(await agency.Approver.PostAsync($"{Dispositions}/{id}/print"));
        Assert.Equal(2, await host.RecordOutputCountAsync(agency.Id, RecordOutputs.EvidenceDisposition));

        Assert.Equal("validation", await CodeAsync(await agency.Tech.PostAsync($"{Dispositions}/{id}/print", new { recipient = new string('x', RecordOutputs.RecipientMaxLength + 1) }), HttpStatusCode.BadRequest));
        Assert.Equal("not-found", await CodeAsync(await agency.Tech.PostAsync($"{Dispositions}/{Guid.NewGuid()}/print"), HttpStatusCode.NotFound));
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id));
        Assert.Equal("forbidden", await CodeAsync(await dispatcher.PostAsync($"{Dispositions}/{id}/print"), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task Another_agencys_request_is_not_there()
    {
        using var agency = await NewAgencyAsync();
        var id = await AskedAsync(agency);
        var elsewhere = Guid.NewGuid();
        foreach (var role in new[] { RoleNames.EvidenceTechnician, RoleNames.Supervisor })
        {
            using var other = await host.SignedInAsync(await host.CreateUserAsync(role, elsewhere));
            foreach (var response in (await EveryRouteAsync(other, id, agency.Item)).Skip(2)) // but the list, and asking for one
                if (response.StatusCode != HttpStatusCode.Forbidden)
                    Assert.Equal("not-found", await CodeAsync(response, HttpStatusCode.NotFound));
            Assert.Empty(await ListAsync(other));
            Assert.Empty(await ListAsync(other, $"?itemId={agency.Item}"));
        }
        using var tech = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.EvidenceTechnician, elsewhere));
        await host.SetAgencySettingAsync(elsewhere, ConfigurationKeys.AgencyState, "OK");
        await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
        Assert.Equal((agency.Item.ToString(), "evidence.not-found"),
            await RefusalAsync(await tech.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { agency.Item } })));
        Assert.Equal("Requested", (await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{id}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_change_without_the_antiforgery_token_is_refused_and_a_missing_or_wrong_field_is_400_on_it()
    {
        using var agency = await NewAgencyAsync();
        var id = await AskedAsync(agency);
        foreach (var (method, path, body) in new (HttpMethod, string, object)[]
                 {
                     (HttpMethod.Post, Dispositions, new { kind = "Destroy", terms = Shred, itemIds = new[] { agency.Item } }),
                     (HttpMethod.Put, $"{Dispositions}/{id}", new { termsVersion = 1, terms = Shred }),
                     (HttpMethod.Post, $"{Dispositions}/{id}/items/remove", new { itemIds = new[] { agency.Item } }),
                     (HttpMethod.Post, $"{Dispositions}/{id}/sign-offs", ProsecutorSigns(agency)),
                     (HttpMethod.Post, $"{Dispositions}/{id}/decisions", Decides(agency, approve: false, note: "Not this year.")),
                     (HttpMethod.Post, $"{Dispositions}/{id}/carry-out", CarriesOut(agency, agency.ApproverAccount.UserId)),
                     (HttpMethod.Post, $"{Dispositions}/{id}/cancel", new { reason = "Asked too early." }),
                     (HttpMethod.Post, $"{Dispositions}/{id}/print", new { recipient = "x" }),
                 })
            Assert.Equal("antiforgery", await CodeAsync(await agency.Tech.SendAsync(method, path, body, withToken: false), HttpStatusCode.BadRequest));

        async Task RefusedOnAsync(string field, HttpResponseMessage response)
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));
        }
        Task<HttpResponseMessage> AskAsync(object body) => agency.Tech.PostAsync(Dispositions, body);
        var items = new[] { agency.Item };
        await RefusedOnAsync("kind", await AskAsync(new { terms = Shred, itemIds = items }));
        Assert.Equal(HttpStatusCode.BadRequest, (await AskAsync(new { kind = "Burn", terms = Shred, itemIds = items })).StatusCode);
        await RefusedOnAsync("ItemIds", await AskAsync(new { kind = "Destroy", terms = Shred }));
        await RefusedOnAsync("ItemIds", await AskAsync(new { kind = "Destroy", terms = Shred, itemIds = new[] { Guid.Empty } }));
        await RefusedOnAsync("Tags", await AskAsync(new { kind = "Destroy", terms = Shred, tags = new[] { "no tag" } }));
        await RefusedOnAsync("Terms.Reason", await AskAsync(new { kind = "Destroy", itemIds = items }));
        await RefusedOnAsync("Terms.DestructionMethodCode", await AskAsync(new { kind = "Destroy", terms = new { reason = "Marigold is over." }, itemIds = items }));
        await RefusedOnAsync("Terms.PartyCode", await AskAsync(new { kind = "TransferPermanently", terms = new { reason = "Marigold is over." }, itemIds = items }));
        await RefusedOnAsync("Terms.ReviewOn", await AskAsync(new { kind = "Retain", terms = new { reason = "Still wanted.", reviewOn = "2020-01-01" }, itemIds = items }));
        await RefusedOnAsync("Terms.Reason", await agency.Tech.PutAsync($"{Dispositions}/{id}", new { termsVersion = 1, terms = new { destructionMethodCode = "Shredding" } }));
        await RefusedOnAsync("ItemIds", await agency.Tech.PostAsync($"{Dispositions}/{id}/items/remove", new { }));
        await RefusedOnAsync("kind", await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs", new { termsVersion = 1, itemIds = items }));
        await RefusedOnAsync("Prosecutor.SignedOn", await agency.OtherTech.PostAsync($"{Dispositions}/{id}/sign-offs",
            new { kind = "Prosecutor", termsVersion = 1, itemIds = items, prosecutorName = "Quincy Reyes", prosecutorOffice = "County Attorney", documentReference = "Letter 26-114" }));
        await RefusedOnAsync("approve", await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", new { termsVersion = 1, itemIds = items }));
        await RefusedOnAsync("Note", await agency.Approver.PostAsync($"{Dispositions}/{id}/decisions", Decides(agency, approve: false)));
        Task<HttpResponseMessage> CarryOutAsync(object body) => agency.Tech.PostAsync($"{Dispositions}/{id}/carry-out", body);
        await RefusedOnAsync("ItemIds", await CarryOutAsync(new { termsVersion = 1 }));
        await RefusedOnAsync("TermsVersion", await CarryOutAsync(new { termsVersion = 0, itemIds = items, witnessUserId = agency.ApproverAccount.UserId }));
        await RefusedOnAsync("WitnessUserId", await CarryOutAsync(CarriesOut(agency, null)));
        await RefusedOnAsync("Receipt", await CarryOutAsync(CarriesOut(agency, agency.ApproverAccount.UserId, receipt: new { personName = "Dana Fox" })));
        await RefusedOnAsync("Receipt.PersonName", await CarryOutAsync(CarriesOut(agency, agency.ApproverAccount.UserId, receipt: new { personNumber = "P-12" })));
        await RefusedOnAsync("Reason", await CarryOutAsync(new { termsVersion = 1, itemIds = items, witnessUserId = agency.ApproverAccount.UserId, occurredAt = "2026-12-02T15:00:00Z" }));
        await RefusedOnAsync("Reason", await agency.Tech.PostAsync($"{Dispositions}/{id}/cancel", new { }));
        await RefusedOnAsync("PageSize", await agency.Tech.GetAsync($"{Dispositions}?pageSize=100000"));
        await RefusedOnAsync("SortField", await agency.Tech.GetAsync($"{Dispositions}?sort=reason"));
        var read = await JsonAsync(await agency.Tech.GetAsync($"{Dispositions}/{id}"));
        Assert.Equal(("Requested", 1, 0), (read.GetProperty("status").GetString(), read.GetProperty("termsVersion").GetInt32(), ItemOf(read).GetProperty("signOffs").GetArrayLength()));
    }

    [Fact]
    public async Task With_the_evidence_module_switched_off_every_route_is_refused_and_the_request_is_kept()
    {
        using var agency = await NewAgencyAsync();
        var id = await AskedAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency.Id));
        var off = await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var version = (await off.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetInt64();
        foreach (var client in new[] { agency.Tech, agency.Approver })
            foreach (var response in await EveryRouteAsync(client, id, agency.Item))
                Assert.Contains(await CodeAsync(response, HttpStatusCode.Forbidden), new[] { "module-switched-off", "forbidden" });
        Assert.Equal("module-switched-off", await CodeAsync(await agency.Tech.GetAsync(Dispositions), HttpStatusCode.Forbidden));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = true, expectedVersion = version, confirmRestrictedAccess = true })).StatusCode);
        Assert.Equal([id], await ListAsync(agency.Tech));
    }

    /// <summary>One request on each route: the list and asking for one first.</summary>
    private static async Task<List<HttpResponseMessage>> EveryRouteAsync(ApiClient client, Guid id, Guid item)
    {
        var items = new[] { item };
        return
        [
            await client.GetAsync(Dispositions),
            await client.PostAsync(Dispositions, new { kind = "Destroy", terms = Shred, itemIds = items }),
            await client.GetAsync($"{Dispositions}/{id}"),
            await client.PutAsync($"{Dispositions}/{id}", new { termsVersion = 1, terms = Shred }),
            await client.PostAsync($"{Dispositions}/{id}/items/remove", new { itemIds = items }),
            await client.PostAsync($"{Dispositions}/{id}/sign-offs", new { kind = "CaseOfficer", termsVersion = 1, itemIds = items }),
            await client.PostAsync($"{Dispositions}/{id}/sign-offs", new
            {
                kind = "Prosecutor", termsVersion = 1, itemIds = items, prosecutorName = "Quincy Reyes", prosecutorOffice = "County Attorney", signedOn = "2026-12-01", documentReference = "Letter 26-114",
            }),
            await client.PostAsync($"{Dispositions}/{id}/decisions", new { termsVersion = 1, approve = false, itemIds = items, note = "Not this year." }),
            await client.PostAsync($"{Dispositions}/{id}/carry-out", new { termsVersion = 1, itemIds = items, witnessUserId = Guid.NewGuid() }),
            await client.PostAsync($"{Dispositions}/{id}/cancel", new { reason = "Asked too early." }),
            await client.PostAsync($"{Dispositions}/{id}/print"),
        ];
    }
}
