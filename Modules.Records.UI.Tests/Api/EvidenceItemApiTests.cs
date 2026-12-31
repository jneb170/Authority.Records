using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Evidence items through the HTTP API (roadmap 1.11 PR 3b) over the real host: intake answering 201 with the id and tag, the
/// reads with the item's enumerations as strings, the batch of custody acts and its 422 naming each item refused, confirmations,
/// corrections, reclassification and notes; every route's 401, 403 and 400 without the antiforgery token; another agency's item
/// not found, and so an item outside the caller's scope or on a restricted report they may not see (PR 3c), and another agency's
/// tag, an unseen tag and an unknown tag refused alike; each access row naming the item, and the report only where it was shown; a stale version's 409; and every route
/// refused with the evidence module switched off. Each test uses an agency of its own, because the tests of a class share one
/// database.
/// </summary>
public sealed partial class EvidenceItemApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly DateOnly DueOn = new(2099, 1, 15);

    /// <summary>An agency with the evidence defaults, its investigator and technician signed in, and the drop locker and shelving.</summary>
    private sealed record Agency(Guid Id, ApiClient Investigator, ApiClient Tech, TestAccount InvestigatorAccount, TestAccount TechAccount,
        Guid DropLocker, Guid Shelving, Guid SeizedRole) : IDisposable
    {
        public void Dispose()
        {
            Investigator.Dispose();
            Tech.Dispose();
        }
    }

    private async Task<Agency> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        var seized = await host.AddPicklistItemAsync(agency, PicklistTypes.PropertyInvolvementRole, "6", "Seized");
        var investigatorAccount = await host.CreateUserAsync(RoleNames.Investigator, agency);
        var techAccount = await host.CreateUserAsync(RoleNames.EvidenceTechnician, agency);
        var investigator = await host.SignedInAsync(investigatorAccount);
        var tech = await host.SignedInAsync(techAccount);
        await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
        var locations = (await JsonAsync(await tech.GetAsync("/api/v1/evidence-locations"))).EnumerateArray()
            .ToDictionary(l => l.GetProperty("code").GetString()!, l => l.GetProperty("id").GetGuid());
        return new Agency(agency, investigator, tech, investigatorAccount, techAccount, locations["MAIN-DROP"], locations["MAIN-GEN"], seized);
    }

    /// <summary>An incident of the agency with a seized property item on it: the incident and the entry.</summary>
    private static async Task<(Guid Incident, Guid Entry)> EntryAsync(Agency agency)
    {
        var incident = await CreateIncidentAsync(agency.Investigator);
        var item = await CreatePropertyItemAsync(agency.Investigator);
        var linked = await JsonAsync(await agency.Investigator.PostAsync($"/api/v1/incidents/{incident}/property",
            new { propertyItemId = item, roleId = agency.SeizedRole }), HttpStatusCode.Created);
        return (incident, linked.GetProperty("involvementId").GetGuid());
    }

    private static object IntakeBody(Guid incident, Guid entry, Guid dropLocker) => new
    {
        ownerId = incident,
        entryId = entry,
        custodyReason = "Evidence",
        categoryCode = "GeneralEvidence",
        values = new { quantity = 1, packagingCode = "PaperBag", sealNumber = "S-100" },
        dropOffLocationId = dropLocker,
        notes = "Kept dry",
    };

    /// <summary>An item the investigator took in; its id, tag and first event.</summary>
    private static async Task<(Guid Id, string Tag, Guid EventId)> TakeInAsync(Agency agency)
    {
        var (incident, entry) = await EntryAsync(agency);
        var response = await agency.Investigator.PostAsync("/api/v1/evidence", IntakeBody(incident, entry, agency.DropLocker));
        var taken = await JsonAsync(response, HttpStatusCode.Created);
        var id = taken.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/evidence/{id}", response.Headers.Location?.OriginalString);
        return (id, taken.GetProperty("tagNumber").GetString()!, taken.GetProperty("eventId").GetGuid());
    }

    private static async Task<Guid> AcceptedAsync(Agency agency)
    {
        var (id, _, _) = await TakeInAsync(agency);
        await JsonAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Accepted", itemIds = new[] { id }, locationId = agency.Shelving, sealIntact = true }));
        return id;
    }

    [Fact]
    public async Task Intake_answers_201_with_the_id_and_tag_and_the_reads_show_the_item_its_chain_and_what_waits()
    {
        using var agency = await NewAgencyAsync();
        var (id, tag, eventId) = await TakeInAsync(agency);
        Assert.Matches(@"^EV-\d{4}-000001$", tag);

        var item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"));
        Assert.Equal(("Submitted", "Evidence", "General", agency.DropLocker),
            (item.GetProperty("status").GetString(), item.GetProperty("custodyReason").GetString(), item.GetProperty("retentionClass").GetString(),
             item.GetProperty("locationId").GetGuid()));
        Assert.Equal(("Incident", "07", "Kept dry"),
            (item.GetProperty("ownerType").GetString(), item.GetProperty("intakeCopy").GetProperty("propertyDescriptionCode").GetString(),
             item.GetProperty("notes").GetString()));

        var chain = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}/chain"));
        var submitted = Assert.Single(chain.GetProperty("events").EnumerateArray());
        Assert.Equal(("Submitted", eventId), (submitted.GetProperty("kind").GetString(), submitted.GetProperty("id").GetGuid()));
        Assert.Equal(agency.InvestigatorAccount.UserId, submitted.GetProperty("recordedByUserId").GetGuid());

        // Found by its tag in any case; listed; and the investigator's own submission waits on them.
        Assert.Equal(id, (await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/by-tag/{tag.ToLowerInvariant()}"))).GetProperty("id").GetGuid());
        var page = await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence?status=Submitted&sort=tag&descending=false"));
        Assert.Equal(id, Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var mine = await JsonAsync(await agency.Investigator.GetAsync("/api/v1/evidence/mine"));
        Assert.Equal(id, Assert.Single(mine.GetProperty("submitted").EnumerateArray()).GetProperty("id").GetGuid());

        // Accepted, it is in storage; the batch answers what it recorded.
        var accepted = await JsonAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Accepted", tags = new[] { tag }, locationId = agency.Shelving, sealIntact = true }));
        var recorded = Assert.Single(accepted.GetProperty("items").EnumerateArray());
        Assert.Equal((id, "Accepted", 2), (recorded.GetProperty("itemId").GetGuid(), recorded.GetProperty("kind").GetString(), recorded.GetProperty("sequence").GetInt32()));
        Assert.Equal("InStorage", (await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_refused_batch_is_422_naming_each_item_and_another_agencys_tag_an_unseen_tag_and_an_unknown_tag_read_alike()
    {
        using var agency = await NewAgencyAsync();
        var stored = await AcceptedAsync(agency);
        var (waiting, waitingTag, _) = await TakeInAsync(agency);

        // An item on a report restricted since it was taken in (D24). A second investigator neither qualifies for the report (the
        // first wrote it, so took part in it) nor holds custody, so for them it does not exist.
        var (hidden, hiddenTag, _) = await TakeInAsync(agency);
        var colleagueAccount = await host.CreateUserAsync(RoleNames.Investigator, agency.Id);
        using var colleague = await host.SignedInAsync(colleagueAccount);
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency.Id);
        var hiddenReport = (await JsonAsync(await agency.Investigator.GetAsync($"/api/v1/evidence/{hidden}"))).GetProperty("ownerId").GetGuid();
        await host.SendAsAsync(supervisor, new RestrictRecordCommand(RestrictableRecordTypes.Incident, hiddenReport, RestrictionCategories.Sensitive,
            "Officer-involved"));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await colleague.GetAsync($"/api/v1/evidence/{hidden}"), HttpStatusCode.NotFound)));

        // Another agency's item: its tag is pre-printed, so agency A has no item with it.
        using var other = await NewAgencyAsync();
        await host.SetAgencySettingAsync(other.Id, ConfigurationKeys.EvidenceTagSource, "PrePrinted");
        var (otherIncident, otherEntry) = await EntryAsync(other);
        await JsonAsync(await other.Investigator.PostAsync("/api/v1/evidence",
            new { ownerId = otherIncident, entryId = otherEntry, custodyReason = "Evidence", categoryCode = "GeneralEvidence",
                  values = new { quantity = 1 }, dropOffLocationId = other.DropLocker, prePrintedTag = "OTHER-0001" }), HttpStatusCode.Created);

        var before = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{stored}"));
        // The colleague hands over what they do not have: the two they see are refused by the rule, the rest as unknown.
        var response = await colleague.PostAsync("/api/v1/evidence/custody-events", new
        {
            kind = "HandedOver",
            itemIds = new[] { stored },
            tags = new[] { waitingTag, hiddenTag, "OTHER-0001", "EV-1999-999999" },
            userId = agency.TechAccount.UserId,
        });
        var problem = await Problem.ReadAsync(response, (HttpStatusCode)422);
        Assert.Equal("evidence.batch.refused", Problem.Code(problem));
        var refusals = problem.GetProperty("refusals").EnumerateArray()
            .Select(r => (Item: r.GetProperty("item").GetString(), Code: r.GetProperty("code").GetString(), Message: r.GetProperty("message").GetString()))
            .ToList();
        Assert.Equal([(hiddenTag, "evidence.not-found"), ("OTHER-0001", "evidence.not-found"), ("EV-1999-999999", "evidence.not-found")],
            refusals.Where(r => r.Code == "evidence.not-found").Select(r => (r.Item, r.Code)));
        Assert.Single(refusals.Where(r => r.Code == "evidence.not-found").Select(r => r.Message).Distinct());
        // The two the colleague sees are refused by their rule: neither is checked out to anyone.
        Assert.Contains(refusals, r => r.Item == waitingTag && r.Code == "evidence.handover.status");
        Assert.Contains(refusals, r => r.Item != waitingTag && r.Item != hiddenTag && r.Code == "evidence.handover.status");
        Assert.Equal(5, refusals.Count);
        Assert.DoesNotContain(waiting.ToString(), problem.GetRawText());
        Assert.DoesNotContain(hidden.ToString(), problem.GetRawText());

        // The refusal told the colleague the state of the two items they see, so its access row names those two, and not the
        // unseen one, whatever ids or tags the batch named them by.
        var row = Assert.Single(await host.AuditRowsForAsync(colleagueAccount.UserId),
            r => r.RequestName == "RecordCustodyEventsCommand" && r.Outcome == AuditOutcomes.Rejected);
        var named = (await host.AuditSubjectsAsync(row.Id)).Select(s => s.RecordId).ToHashSet();
        Assert.Equal(new HashSet<Guid?> { stored, waiting }, named);
        // It keeps each rule's code, never a tag or message.
        Assert.Contains("evidence.handover.status", row.Payload);
        Assert.Contains("evidence.not-found", row.Payload);
        Assert.DoesNotContain(waitingTag, row.Payload);
        Assert.DoesNotContain(hiddenTag, row.Payload);
        Assert.DoesNotContain("OTHER-0001", row.Payload);

        // The custodian, within their scope, sees the restricted report's item without the report.
        var custodians = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{hidden}"));
        Assert.True(!custodians.TryGetProperty("ownerId", out var custodiansOwner) || custodiansOwner.ValueKind == JsonValueKind.Null);

        // Nothing was recorded.
        var after = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{stored}"));
        Assert.Equal(before.GetProperty("version").GetInt64(), after.GetProperty("version").GetInt64());
        Assert.Equal(agency.Shelving, after.GetProperty("locationId").GetGuid());
    }

    [Fact]
    public async Task A_restricted_reports_intake_refuses_a_witness_who_would_not_see_the_item_in_the_words_of_one_who_cannot_act()
    {
        using var agency = await NewAgencyAsync();
        var (incident, entry) = await EntryAsync(agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency.Id);
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id);
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency.Id);
        await host.SendAsAsync(supervisor, new RestrictRecordCommand(RestrictableRecordTypes.Incident, incident, RestrictionCategories.Sensitive,
            "Officer-involved"));

        // The officer takes evidence in but neither qualifies for the report nor holds custody, so would never see the item
        // (D24): refused as a dispatcher, who holds no evidence permission, is refused, in the same words.
        var refusedOfficer = await Problem.ReadAsync(await agency.Investigator.PostAsync("/api/v1/evidence",
            new { ownerId = incident, entryId = entry, custodyReason = "Evidence", categoryCode = "GeneralEvidence", values = new { quantity = 1 },
                  dropOffLocationId = agency.DropLocker, witnessUserId = officer.UserId }), (HttpStatusCode)422);
        var refusedDispatcher = await Problem.ReadAsync(await agency.Investigator.PostAsync("/api/v1/evidence",
            new { ownerId = incident, entryId = entry, custodyReason = "Evidence", categoryCode = "GeneralEvidence", values = new { quantity = 1 },
                  dropOffLocationId = agency.DropLocker, witnessUserId = dispatcher.UserId }), (HttpStatusCode)422);
        Assert.Equal(("evidence.person.cannot-act", "evidence.person.cannot-act"), (Problem.Code(refusedOfficer), Problem.Code(refusedDispatcher)));
        string Words(JsonElement problem) => problem.GetProperty("detail").GetString()!.Split(':', 2)[1];
        Assert.Equal(Words(refusedDispatcher), Words(refusedOfficer));

        // The technician holds custody, so sees the item without the report: they witness it, and it is the agency's first item.
        var taken = await JsonAsync(await agency.Investigator.PostAsync("/api/v1/evidence",
            new { ownerId = incident, entryId = entry, custodyReason = "Evidence", categoryCode = "GeneralEvidence", values = new { quantity = 1 },
                  dropOffLocationId = agency.DropLocker, witnessUserId = agency.TechAccount.UserId }), HttpStatusCode.Created);
        Assert.Matches(@"^EV-\d{4}-000001$", taken.GetProperty("tagNumber").GetString());
    }

    [Fact]
    public async Task Each_access_row_names_the_item_and_the_report_only_where_the_reader_was_shown_it()
    {
        using var agency = await NewAgencyAsync();
        var (id, tag, _) = await TakeInAsync(agency);
        var report = (await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"))).GetProperty("ownerId").GetGuid();

        // Intake names the report the request named and the item it took in; the technician's view names both, the report
        // being shown to them.
        Assert.Equal(new HashSet<Guid?> { report, id }, await NamedAsync(agency.InvestigatorAccount, "TakeEvidenceInCommand"));
        Assert.Equal(new HashSet<Guid?> { id, report }, await NamedAsync(agency.TechAccount, "GetEvidenceItemQuery"));

        // A batch naming its items by tag alone names the items it recorded.
        await JsonAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Accepted", tags = new[] { tag }, locationId = agency.Shelving, sealIntact = true }));
        Assert.Equal(new HashSet<Guid?> { id }, await NamedAsync(agency.TechAccount, "RecordCustodyEventsCommand"));

        // A reader who may not read incidents sees the item without its report, and their view's row names the item alone.
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentRead).ToArray());
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency.Id);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var seen = await JsonAsync(await supervisor.GetAsync($"/api/v1/evidence/{id}"));
        Assert.Equal(id, seen.GetProperty("id").GetGuid());
        Assert.True(!seen.TryGetProperty("ownerId", out var ownerId) || ownerId.ValueKind == JsonValueKind.Null);
        Assert.Equal(new HashSet<Guid?> { id }, await NamedAsync(supervisorAccount, "GetEvidenceItemQuery"));
    }

    /// <summary>
    /// The records the account's one successful <paramref name="request"/> access row names: a row naming one record keeps it in
    /// its own columns, and lists records only when it names two or more.
    /// </summary>
    private async Task<HashSet<Guid?>> NamedAsync(TestAccount account, string request)
    {
        var row = Assert.Single(await host.AuditRowsForAsync(account.UserId),
            r => r.RequestName == request && r.Outcome == AuditOutcomes.Succeeded && r.Category != AuditCategories.Change);
        var listed = (await host.AuditSubjectsAsync(row.Id)).Select(s => s.RecordId).ToHashSet();
        return listed.Count > 0 ? listed : [row.AggregateId];
    }

    [Fact]
    public async Task Another_agencys_item_is_not_found_on_every_route()
    {
        using var theirs = await NewAgencyAsync();
        var (id, tag, eventId) = await TakeInAsync(theirs);
        using var agency = await NewAgencyAsync();

        foreach (var response in new[]
                 {
                     await agency.Tech.GetAsync($"/api/v1/evidence/{id}"),
                     await agency.Tech.GetAsync($"/api/v1/evidence/{id}/chain"),
                     await agency.Tech.GetAsync($"/api/v1/evidence/by-tag/{tag}"),
                     await agency.Tech.PutAsync($"/api/v1/evidence/{id}/notes", new { notes = "Mine", expectedVersion = 1 }),
                     await agency.Tech.PostAsync("/api/v1/evidence/confirmations", new { itemId = id, eventId }),
                     await agency.Tech.PostAsync($"/api/v1/evidence/{id}/custody-events/{eventId}/correction", new { reason = "Wrong" }),
                     await agency.Tech.PostAsync($"/api/v1/evidence/{id}/reclassification",
                         new { custodyReason = "Safekeeping", categoryCode = "GeneralEvidence", reason = "Owner's" }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain(tag, problem.GetRawText());
        }
        Assert.Empty((await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_stale_version_is_409_and_two_people_each_confirm_their_own_act()
    {
        using var agency = await NewAgencyAsync();
        var id = await AcceptedAsync(agency);
        var item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"));
        var version = item.GetProperty("version").GetInt64();
        var saved = await JsonAsync(await agency.Tech.PutAsync($"/api/v1/evidence/{id}/notes", new { notes = "On the top shelf", expectedVersion = version }));
        Assert.True(saved.GetProperty("version").GetInt64() > version);
        var stale = await Problem.ReadAsync(await agency.Tech.PutAsync($"/api/v1/evidence/{id}/notes", new { notes = "Bottom", expectedVersion = version }),
            HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));
        // Notes are in an audit row only as the new value of the change that wrote them.
        var noted = Assert.Single(await host.AuditRowsForAsync(agency.TechAccount.UserId),
            r => (r.Message + r.Payload).Contains("On the top shelf", StringComparison.Ordinal));
        Assert.Contains("{\"Field\":\"Notes\",\"Old\":\"Kept dry\",\"New\":\"On the top shelf\"}", noted.Payload);
        Assert.DoesNotContain("On the top shelf", noted.Message + AuditLogValues.WithoutValues(noted.Payload));

        // Checked out to the investigator, who receives it in their own session; the technician cannot receive it for them.
        var checkout = await JsonAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "CheckedOut", itemIds = new[] { id }, userId = agency.InvestigatorAccount.UserId, purposeCode = "Court", dueOn = DueOn }));
        var handOff = Assert.Single(checkout.GetProperty("items").EnumerateArray()).GetProperty("eventId").GetGuid();
        Assert.Equal("evidence.receive.not-named", Problem.Code(await Problem.ReadAsync(
            await agency.Tech.PostAsync("/api/v1/evidence/confirmations", new { itemId = id, eventId = handOff }), (HttpStatusCode)422)));
        var received = await JsonAsync(await agency.Investigator.PostAsync("/api/v1/evidence/confirmations", new { itemId = id, eventId = handOff }));
        Assert.Equal("Received", received.GetProperty("kind").GetString());

        // A correction of the checkout is refused now that it was received.
        var correction = await Problem.ReadAsync(await agency.Tech.PostAsync($"/api/v1/evidence/{id}/custody-events/{handOff}/correction",
            new { reason = "Never left the shelf" }), (HttpStatusCode)422);
        Assert.StartsWith("evidence.", Problem.Code(correction));
    }

    [Fact]
    public async Task A_reclassification_is_asked_by_a_custodian_and_answered_by_an_approver_with_the_values_of_the_new_class()
    {
        using var agency = await NewAgencyAsync();
        var id = await AcceptedAsync(agency);
        var request = await JsonAsync(await agency.Tech.PostAsync($"/api/v1/evidence/{id}/reclassification", new
        {
            custodyReason = "Evidence", categoryCode = "Currency", reason = "It is cash",
            values = new { quantity = 1, packagingCode = "PaperBag", sealNumber = "S-100", currencyAmount = 42.50 },
        }));
        Assert.Equal("ReclassifyRequested", request.GetProperty("kind").GetString());

        // The custodian holds no approval; a supervisor answers.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await agency.Tech.PostAsync($"/api/v1/evidence/{id}/reclassification/confirm",
            new { requestEventId = request.GetProperty("eventId").GetGuid(), confirm = true }), HttpStatusCode.Forbidden)));
        using var sergeant = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency.Id));
        var noAnswer = await Problem.ReadAsync(await sergeant.PostAsync($"/api/v1/evidence/{id}/reclassification/confirm",
            new { requestEventId = request.GetProperty("eventId").GetGuid() }), HttpStatusCode.BadRequest);
        Assert.True(noAnswer.GetProperty("errors").TryGetProperty("confirm", out _), noAnswer.GetRawText());
        await JsonAsync(await sergeant.PostAsync($"/api/v1/evidence/{id}/reclassification/confirm",
            new { requestEventId = request.GetProperty("eventId").GetGuid(), confirm = true }));

        var item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"));
        Assert.Equal(("Currency", 42.50m), (item.GetProperty("retentionClass").GetString(), item.GetProperty("currencyAmount").GetDecimal()));
    }

    [Fact]
    public async Task The_people_an_act_may_name_are_the_agencys_others_who_may_act_and_the_screens_read_the_evidence_settings()
    {
        using var agency = await NewAgencyAsync();
        var dispatcher = await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id);
        var elsewhere = await host.CreateUserAsync(RoleNames.EvidenceTechnician, Guid.NewGuid());

        // Each sees the other, never themselves, nor a user who may not act on evidence, nor another agency's custodian; the
        // technician is a custodian a submission may be handed to, the investigator is not.
        async Task<Dictionary<Guid, (string Name, bool IsCustodian)>> PeopleAsync(ApiClient client) =>
            (await JsonAsync(await client.GetAsync("/api/v1/evidence/people"))).EnumerateArray().ToDictionary(
                p => p.GetProperty("userId").GetGuid(), p => (p.GetProperty("name").GetString()!, p.GetProperty("isCustodian").GetBoolean()));
        var seenByInvestigator = await PeopleAsync(agency.Investigator);
        Assert.Equal((agency.TechAccount.DisplayName, true), seenByInvestigator[agency.TechAccount.UserId]);
        var seenByTech = await PeopleAsync(agency.Tech);
        Assert.Equal((agency.InvestigatorAccount.DisplayName, false), seenByTech[agency.InvestigatorAccount.UserId]);
        foreach (var seen in new[] { seenByInvestigator, seenByTech })
            Assert.DoesNotContain(seen.Keys, id => id == dispatcher.UserId || id == elsewhere.UserId);
        Assert.DoesNotContain(agency.InvestigatorAccount.UserId, seenByInvestigator.Keys);
        Assert.DoesNotContain(agency.TechAccount.UserId, seenByTech.Keys);

        // The custodian listed is one a submission may be handed to.
        var (incident, entry) = await EntryAsync(agency);
        await JsonAsync(await agency.Investigator.PostAsync("/api/v1/evidence", new
        {
            ownerId = incident,
            entryId = entry,
            custodyReason = "Evidence",
            categoryCode = "GeneralEvidence",
            values = new { quantity = 1 },
            custodianUserId = agency.TechAccount.UserId,
        }), HttpStatusCode.Created);

        // The settings the intake form reads: generated tags, and in Texas the seizure bases and the pawnshop flag.
        var settings = await JsonAsync(await agency.Investigator.GetAsync("/api/v1/agency/settings"));
        Assert.False(settings.GetProperty("evidenceTagsPrePrinted").GetBoolean());
        Assert.Equal(["WeaponOffense", "EmergencyDetention", "Other"],
            settings.GetProperty("evidenceSeizureBases").EnumerateArray().Select(b => b.GetString()));
        Assert.True(settings.GetProperty("evidenceRecordsPawnshop").GetBoolean());
        await host.SetAgencySettingAsync(agency.Id, ConfigurationKeys.EvidenceTagSource, "PrePrinted");
        Assert.True((await JsonAsync(await agency.Investigator.GetAsync("/api/v1/agency/settings"))).GetProperty("evidenceTagsPrePrinted").GetBoolean());
    }

    [Theory]
    [InlineData(RoleNames.Dispatcher)]
    [InlineData(RoleNames.Analyst)]
    public async Task A_role_without_evidence_read_gets_403_on_every_route(string role)
    {
        using var agency = await NewAgencyAsync();
        var (id, tag, eventId) = await TakeInAsync(agency);
        var (incident, entry) = await EntryAsync(agency);
        using var client = await host.SignedInAsync(await host.CreateUserAsync(role, agency.Id));
        foreach (var response in await EveryRouteAsync(client, id, tag, eventId, incident, entry, agency.DropLocker))
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task An_act_needs_its_own_permission_and_an_officer_sees_what_they_took_in_and_no_more()
    {
        using var agency = await NewAgencyAsync();
        var (id, tag, _) = await TakeInAsync(agency);

        // The investigator takes items in but does not accept them; nor confirm them missing.
        foreach (var body in new object[]
                 {
                     new { kind = "Accepted", itemIds = new[] { id }, locationId = agency.Shelving, sealIntact = true },
                     new { kind = "MissingConfirmed", itemIds = new[] { id } },
                 })
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
                await agency.Investigator.PostAsync("/api/v1/evidence/custody-events", body), HttpStatusCode.Forbidden)));

        // The officer holds evidence.read at their own scope (D23): what they take in is theirs to see, the investigator's is not.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency.Id));
        var (incident, entry) = await EntryAsync(agency);
        var theirs = (await JsonAsync(await officer.PostAsync("/api/v1/evidence", IntakeBody(incident, entry, agency.DropLocker)), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        Assert.Equal(theirs, (await JsonAsync(await officer.GetAsync($"/api/v1/evidence/{theirs}"))).GetProperty("id").GetGuid());
        Assert.Equal([theirs], (await JsonAsync(await officer.GetAsync("/api/v1/evidence"))).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.GetAsync($"/api/v1/evidence/{id}"), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.GetAsync($"/api/v1/evidence/by-tag/{tag}"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task An_item_outside_the_callers_scope_is_not_found_on_every_route_as_another_agencys_is()
    {
        using var agency = await NewAgencyAsync();
        var (id, tag, eventId) = await TakeInAsync(agency);

        // A supervisor whose evidence.read the agency narrowed to their own items, holding every act's permission: the
        // investigator's item is outside their scope, so it does not exist for them on any route, read or command (D23).
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Supervisor,
        [
            .. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.EvidenceRead),
            PermissionScopes.Grant(Permissions.EvidenceRead, PermissionScope.Own), Permissions.EvidenceCustody,
        ]);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency.Id));
        foreach (var response in new[]
                 {
                     await supervisor.GetAsync($"/api/v1/evidence/{id}"),
                     await supervisor.GetAsync($"/api/v1/evidence/{id}/chain"),
                     await supervisor.GetAsync($"/api/v1/evidence/by-tag/{tag}"),
                     await supervisor.PutAsync($"/api/v1/evidence/{id}/notes", new { notes = "Mine", expectedVersion = 1 }),
                     await supervisor.PostAsync("/api/v1/evidence/confirmations", new { itemId = id, eventId }),
                     await supervisor.PostAsync($"/api/v1/evidence/{id}/custody-events/{eventId}/correction", new { reason = "Wrong" }),
                     await supervisor.PostAsync($"/api/v1/evidence/{id}/reclassification",
                         new { custodyReason = "Safekeeping", categoryCode = "GeneralEvidence", reason = "Owner's" }),
                     await supervisor.PostAsync($"/api/v1/evidence/{id}/reclassification/confirm",
                         new { requestEventId = eventId, confirm = true }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain(tag, problem.GetRawText());
        }
        Assert.Empty((await JsonAsync(await supervisor.GetAsync("/api/v1/evidence"))).GetProperty("items").EnumerateArray());

        // A batch naming it by tag says no more of it than of a tag no item has: the same code and words, and no id.
        var batch = await Problem.ReadAsync(await supervisor.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Moved", tags = new[] { tag, "EV-1999-999999" }, locationId = agency.Shelving }), (HttpStatusCode)422);
        var refusals = batch.GetProperty("refusals").EnumerateArray()
            .Select(r => (Item: r.GetProperty("item").GetString(), Code: r.GetProperty("code").GetString(), Message: r.GetProperty("message").GetString()))
            .ToList();
        Assert.Equal([(tag, "evidence.not-found"), ("EV-1999-999999", "evidence.not-found")], refusals.Select(r => (r.Item, r.Code)));
        Assert.Single(refusals.Select(r => r.Message).Distinct());
        Assert.DoesNotContain(id.ToString(), batch.GetRawText());
    }

    [Fact]
    public async Task Unauthenticated_gets_401_on_every_route()
    {
        using var client = host.NewClient();
        var id = Guid.NewGuid();
        foreach (var response in await EveryRouteAsync(client, id, "EV-2026-000001", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()))
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
    }

    [Fact]
    public async Task A_change_without_the_antiforgery_token_is_refused_and_records_nothing()
    {
        using var agency = await NewAgencyAsync();
        var (id, _, eventId) = await TakeInAsync(agency);
        var (incident, entry) = await EntryAsync(agency);
        foreach (var (method, path, body) in new (HttpMethod, string, object)[]
                 {
                     (HttpMethod.Post, "/api/v1/evidence", IntakeBody(incident, entry, agency.DropLocker)),
                     (HttpMethod.Post, "/api/v1/evidence/custody-events", new { kind = "Accepted", itemIds = new[] { id }, locationId = agency.Shelving, sealIntact = true }),
                     (HttpMethod.Put, $"/api/v1/evidence/{id}/notes", new { notes = "x", expectedVersion = 1 }),
                     (HttpMethod.Post, "/api/v1/evidence/confirmations", new { itemId = id, eventId }),
                     (HttpMethod.Post, $"/api/v1/evidence/{id}/custody-events/{eventId}/correction", new { reason = "x" }),
                     (HttpMethod.Post, $"/api/v1/evidence/{id}/reclassification", new { custodyReason = "Safekeeping", categoryCode = "GeneralEvidence", reason = "x" }),
                     (HttpMethod.Post, $"/api/v1/evidence/{id}/reclassification/confirm", new { requestEventId = eventId, confirm = true }),
                     (HttpMethod.Post, $"/api/v1/evidence/{id}/print", new { recipient = "x" }),
                     (HttpMethod.Post, "/api/v1/evidence/labels", new { itemIds = new[] { id } }),
                     (HttpMethod.Post, "/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = id, eventId } } }),
                     (HttpMethod.Post, "/api/v1/evidence-locations/labels", new { locationIds = new[] { agency.DropLocker } }),
                 })
        {
            var response = await agency.Tech.SendAsync(method, path, body, withToken: false);
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        }
        var chain = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}/chain"));
        Assert.Single(chain.GetProperty("events").EnumerateArray());
        Assert.Single((await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_missing_or_wrong_field_is_400_on_it()
    {
        using var agency = await NewAgencyAsync();
        var (incident, entry) = await EntryAsync(agency);
        var noReason = await Problem.ReadAsync(await agency.Investigator.PostAsync("/api/v1/evidence",
            new { ownerId = incident, entryId = entry, categoryCode = "GeneralEvidence", values = new { quantity = 1 }, dropOffLocationId = agency.DropLocker }),
            HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("custodyReason", out _), noReason.GetRawText());
        var noKind = await Problem.ReadAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events", new { itemIds = new[] { Guid.NewGuid() } }),
            HttpStatusCode.BadRequest);
        Assert.True(noKind.GetProperty("errors").TryGetProperty("kind", out _), noKind.GetRawText());
        var tooMany = await Problem.ReadAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Moved", itemIds = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray(), locationId = agency.Shelving }),
            HttpStatusCode.BadRequest);
        Assert.True(tooMany.GetProperty("errors").TryGetProperty("ItemIds", out _), tooMany.GetRawText());
        var wrongField = await Problem.ReadAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Moved", itemIds = new[] { Guid.NewGuid() }, locationId = agency.Shelving, dueOn = DueOn }), HttpStatusCode.BadRequest);
        Assert.True(wrongField.GetProperty("errors").TryGetProperty("DueOn", out _), wrongField.GetRawText());
    }

    [Fact]
    public async Task With_the_evidence_module_switched_off_every_item_route_is_refused_and_the_items_are_kept()
    {
        using var agency = await NewAgencyAsync();
        var (id, tag, eventId) = await TakeInAsync(agency);
        var (incident, entry) = await EntryAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency.Id));

        var off = await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var version = (await off.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetInt64();
        try
        {
            foreach (var response in await EveryRouteAsync(agency.Tech, id, tag, eventId, incident, entry, agency.DropLocker))
            {
                var refused = await Problem.ReadAsync(response, HttpStatusCode.Forbidden);
                Assert.Equal("module-switched-off", Problem.Code(refused));
                Assert.Equal(ModuleCatalog.Evidence, refused.GetProperty("module").GetString());
            }
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK,
                (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = true, expectedVersion = version, confirmRestrictedAccess = true })).StatusCode);
        }
        Assert.Equal(id, (await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/by-tag/{tag}"))).GetProperty("id").GetGuid());
    }

    /// <summary>One request on each item route.</summary>
    private static async Task<List<HttpResponseMessage>> EveryRouteAsync(ApiClient client, Guid id, string tag, Guid eventId, Guid incident, Guid entry,
        Guid dropLocker) =>
    [
        await client.GetAsync("/api/v1/evidence"),
        await client.PostAsync("/api/v1/evidence", IntakeBody(incident, entry, dropLocker)),
        await client.GetAsync($"/api/v1/evidence/{id}"),
        await client.GetAsync($"/api/v1/evidence/{id}/chain"),
        await client.GetAsync($"/api/v1/evidence/by-tag/{tag}"),
        await client.GetAsync("/api/v1/evidence/mine"),
        await client.GetAsync("/api/v1/evidence/people"),
        await client.PutAsync($"/api/v1/evidence/{id}/notes", new { notes = "x", expectedVersion = 1 }),
        await client.PostAsync("/api/v1/evidence/custody-events", new { kind = "Moved", itemIds = new[] { id }, locationId = dropLocker }),
        await client.PostAsync("/api/v1/evidence/confirmations", new { itemId = id, eventId }),
        await client.PostAsync($"/api/v1/evidence/{id}/custody-events/{eventId}/correction", new { reason = "x" }),
        await client.PostAsync($"/api/v1/evidence/{id}/reclassification", new { custodyReason = "Safekeeping", categoryCode = "GeneralEvidence", reason = "x" }),
        await client.PostAsync($"/api/v1/evidence/{id}/reclassification/confirm", new { requestEventId = eventId, confirm = true }),
        await client.PostAsync($"/api/v1/evidence/{id}/print"),
        await client.PostAsync("/api/v1/evidence/labels", new { itemIds = new[] { id } }),
        await client.PostAsync("/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = id, eventId } } }),
        await client.PostAsync("/api/v1/evidence-locations/labels", new { locationIds = new[] { dropLocker } }),
    ];
}
