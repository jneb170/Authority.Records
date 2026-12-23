using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Evidence intake and custody acts through the real pipeline on SQLite (roadmap 1.11 PR 3b): intake from an incident, arrest and
/// citation, refused on a stolen or lost entry, a voided report and a restricted one; submit, witness, accept, reject and resubmit;
/// a hand-off received only by its receiver and withdrawn only by its giver; an outside party out and back; a batch with one item
/// refused records nothing; generated and pre-printed tags never collide; the Texas fields both ways at intake and on reclassification; a named person who
/// cannot act is refused (PR 3c: an officer at own scope can act, a person who may not see an item from a restricted report cannot);
/// reclassification with its values, missing and found, corrections, notes. What each scope and restriction sees is
/// <see cref="EvidenceVisibilityTests"/>'s. Each test has a database of its own.
/// </summary>
public sealed partial class EvidenceCustodyFlowTests : MasterIndexHarness, IDisposable
{
    private readonly TestCustodyKeys _keys = new();
    private readonly Dictionary<Guid, AgencyUserDto> _users = new();

    // The agency's people, each in one default role.
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Investigator = Guid.NewGuid();
    private static readonly Guid Detective = Guid.NewGuid();
    private static readonly Guid Tech = Guid.NewGuid();
    private static readonly Guid Tech2 = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Retired = Guid.NewGuid();
    private static readonly Guid Dispatcher = Guid.NewGuid();

    private static readonly DateOnly DueOn = new(2099, 1, 15);

    private int _serials;

    public EvidenceCustodyFlowTests()
    {
        Person(Officer, "Officer Ortiz", RoleNames.Officer);
        Person(Investigator, "Det. Lane", RoleNames.Investigator);
        Person(Detective, "Det. Moss", RoleNames.Investigator);
        Person(Tech, "Tech Cole", RoleNames.EvidenceTechnician);
        Person(Tech2, "Tech Diaz", RoleNames.EvidenceTechnician);
        Person(Sergeant, "Sgt. Price", RoleNames.Supervisor);
        Person(Retired, "Det. Gone", RoleNames.Investigator, active: false);
        Person(Dispatcher, "Disp. Kerr", RoleNames.Dispatcher);
    }

    void IDisposable.Dispose()
    {
        Dispose();
        _keys.Dispose();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_keys.Ring);
        services.AddSingleton<IUserDirectory>(new Directory(_users));
    }

    private void Person(Guid id, string name, string role, bool active = true)
    {
        _users[id] = new AgencyUserDto(id, name, null, active, [role]);
        UserNames[id] = name;
        UserAgencies[id] = AgencyA;
        // What they may see of a restricted report, for an act that names them (D24).
        if (active)
            UserRoles[id] = role;
    }

    /// <summary>Acts as <paramref name="user"/> in their role, each permission at the scope the default role holds it.</summary>
    private void As(Guid user)
    {
        var role = _users[user].Roles[0];
        ActAs(user, AgencyA);
        var held = RolePermissions.For(role);
        ActWith(held, held.Where(p => RolePermissions.ScopeFor(role, p) != PermissionScope.Agency)
            .ToDictionary(p => p, p => RolePermissions.ScopeFor(role, p)));
    }

    private void AsAdmin(Guid? agency = null)
    {
        ActAs(UserA, agency ?? AgencyA);
        ActWith(null);
    }

    private sealed class Directory(Dictionary<Guid, AgencyUserDto> users) : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(agencyId == AgencyA ? users.Values.ToList() : []);

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(agencyId == AgencyA && users.ContainsKey(userId));
    }

    // ---- Building the agency and its reports ----

    private async Task<Dictionary<string, Guid>> SeedAsync()
    {
        AsAdmin();
        await Send(new SeedEvidenceDefaultsCommand());
        await using var db = CreateDb();
        return await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA).ToDictionaryAsync(l => l.Code, l => l.Id);
    }

    private async Task SetAsync(string key, string value, Guid? agency = null)
    {
        await using var db = CreateDb();
        var existing = await db.AgencyConfigurations.FirstOrDefaultAsync(c => c.AgencyId == (agency ?? AgencyA) && c.Key == key);
        if (existing is not null)
            db.AgencyConfigurations.Remove(existing);
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agency ?? AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> ItemAsync(string descriptionCode = "07")
    {
        AsAdmin();
        return (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = descriptionCode,
            IsIdentifiable = true,
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = $"SN{++_serials:D6}",
        }))).Id;
    }

    /// <summary>An entry for <paramref name="item"/> on the report, in the role <paramref name="roleValue"/>; returns the entry.</summary>
    private async Task<Guid> EntryAsync(string ownerType, Guid ownerId, Guid item, string roleValue = NibrsCodes.LossSeized)
    {
        AsAdmin();
        var role = await RoleAsync(PicklistTypes.PropertyInvolvementRole, roleValue);
        var on = roleValue == NibrsCodes.LossRecovered ? new DateTime(2026, 12, 1) : (DateTime?)null;
        return await Send(new LinkPropertyInvolvementCommand(ownerType, ownerId, item, role, on));
    }

    private async Task<(Guid Incident, Guid Entry)> IncidentItemAsync(string descriptionCode = "07", string roleValue = NibrsCodes.LossSeized)
    {
        AsAdmin();
        var incident = await CreateIncidentAsync();
        return (incident, await EntryAsync(InvolvementOwnerTypes.Incident, incident, await ItemAsync(descriptionCode), roleValue));
    }

    private async Task<Guid> ArrestAsync()
    {
        AsAdmin();
        var name = await CreateNameAsync("Arrestee", "Sam");
        var arrest = new Arrest(JurisdictionId, AgencyA, name, new DateTime(2026, 12, 1, 9, 0, 0), NextIncidentNumber("AR-"), null);
        await using var db = CreateDb();
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task<Guid> CitationAsync()
    {
        await using var db = CreateDb();
        var citation = new Citation(JurisdictionId, AgencyA, "Evidence test citation", new DateTime(2026, 12, 1, 9, 0, 0), NextIncidentNumber("CT-"));
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private static TakeEvidenceInCommand Intake(Guid owner, Guid entry, Guid dropLocker, string category = EvidenceCategories.GeneralEvidence,
        string ownerType = InvolvementOwnerTypes.Incident, EvidenceValuesInput? values = null) =>
        new(ownerType, owner, entry, EvidenceCustodyReason.Evidence, category, values ?? new EvidenceValuesInput(1, "PaperBag", "S-100"),
            DropOffLocationId: dropLocker);

    private async Task<EvidenceTakenIn> TakeInAsync(TakeEvidenceInCommand command, Guid by)
    {
        As(by);
        return await Send(command);
    }

    private async Task<EvidenceItem> ItemOfAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == id);
    }

    private async Task<EvidenceBatchRecorded> ActAsync(Guid by, RecordCustodyEventsCommand command)
    {
        As(by);
        return await Send(command);
    }

    private static RecordCustodyEventsCommand On(EvidenceCustodyKind kind, params Guid[] items) => new(kind, ItemIds: items);

    /// <summary>An item submitted by the investigator into the drop locker and accepted by the technician onto general shelving.</summary>
    private async Task<Guid> InStorageAsync(Dictionary<string, Guid> locations, string descriptionCode = "07")
    {
        var (incident, entry) = await IncidentItemAsync(descriptionCode);
        var taken = await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]), Investigator);
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, taken.Id) with { LocationId = locations["MAIN-GEN"], SealIntact = true });
        return taken.Id;
    }

    // ---- Intake ----

    [Fact]
    public async Task Intake_from_an_incident_an_arrest_and_a_citation_gives_each_the_next_tag_and_its_first_event()
    {
        var locations = await SeedAsync();
        var (incident, incidentEntry) = await IncidentItemAsync();
        var arrest = await ArrestAsync();
        var arrestEntry = await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, await ItemAsync());
        var citation = await CitationAsync();
        var citationEntry = await EntryAsync(InvolvementOwnerTypes.Citation, citation, await ItemAsync());

        var fromIncident = await TakeInAsync(Intake(incident, incidentEntry, locations["MAIN-DROP"]), Officer);
        var fromArrest = await TakeInAsync(Intake(arrest, arrestEntry, locations["MAIN-DROP"], ownerType: InvolvementOwnerTypes.Arrest), Officer);
        var fromCitation = await TakeInAsync(Intake(citation, citationEntry, locations["MAIN-DROP"], ownerType: InvolvementOwnerTypes.Citation), Officer);

        // Generated from the default format, in order, each once.
        Assert.Equal(["000001", "000002", "000003"], new[] { fromIncident, fromArrest, fromCitation }.Select(t => t.TagNumber[^6..]));
        Assert.All([fromIncident, fromArrest, fromCitation], t => Assert.Matches(@"^EV-\d{4}-\d{6}$", t.TagNumber));

        As(Tech);
        var item = (await Send(new GetEvidenceItemQuery(fromArrest.Id)))!;
        Assert.Equal((InvolvementOwnerTypes.Arrest, (Guid?)arrest, EvidenceStatus.Submitted), (item.OwnerType, item.OwnerId, item.Status));
        Assert.Equal((locations["MAIN-DROP"], Officer, "Officer Ortiz"), (item.LocationId!.Value, item.SubmittedByUserId, item.SubmittedByName));
        Assert.Equal(EvidenceRetentionClasses.General, item.RetentionClass);
        var chain = (await Send(new GetEvidenceChainQuery(fromCitation.Id)))!;
        var submitted = Assert.Single(chain.Events);
        Assert.Equal((EvidenceCustodyKind.Submitted, 1, fromCitation.EventId), (submitted.Kind, submitted.Sequence, submitted.Id));
        Assert.Equal(("Officer Ortiz", locations["MAIN-DROP"]), (submitted.RecordedByName, submitted.To!.LocationId!.Value));

        // The demo's create quota counts intake as a create.
        await using var db = CreateDb();
        Assert.Equal(3, await db.EvidenceItems.CountAsync(i => i.CreatedBy == Officer));
    }

    [Fact]
    public async Task Intake_is_refused_on_a_stolen_or_lost_entry_a_voided_report_and_one_the_submitter_may_not_read()
    {
        var locations = await SeedAsync();
        var (stolenIncident, stolenEntry) = await IncidentItemAsync(roleValue: NibrsCodes.LossStolen);
        var (lostIncident, lostEntry) = await IncidentItemAsync(roleValue: PropertyInvolvementRoles.Lost);
        Assert.Equal("evidence.entry.role", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(stolenIncident, stolenEntry, locations["MAIN-DROP"]), Officer))).Code);
        Assert.Equal("evidence.entry.role", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(lostIncident, lostEntry, locations["MAIN-DROP"]), Officer))).Code);

        var (voided, voidedEntry) = await IncidentItemAsync();
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == voided);
            incident.Void("Opened for the wrong call", new UserModificationContext(UserA), TimeSpan.FromMinutes(15));
            await db.SaveChangesAsync();
        }
        Assert.Equal("evidence.report.voided", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(voided, voidedEntry, locations["MAIN-DROP"]), Officer))).Code);

        // A restricted report takes an item in from someone who may read it (PR 3c: its items are seen by those who qualify for it
        // and by custodians). The investigator may not read the sensitive report, so for them it is not there at all.
        var (restricted, restrictedEntry) = await IncidentItemAsync();
        await RestrictAsync(restricted);
        Assert.Equal("Incident record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TakeInAsync(Intake(restricted, restrictedEntry, locations["MAIN-DROP"]), Investigator))).Message);
        var fromRestricted = await TakeInAsync(Intake(restricted, restrictedEntry, locations["MAIN-DROP"]), Sergeant);
        As(Sergeant);
        Assert.Equal(restricted, (await Send(new GetEvidenceItemQuery(fromRestricted.Id)))!.OwnerId);

        // A report of another agency, or an entry not on the report, is not found.
        var (mine, entry) = await IncidentItemAsync();
        AsAdmin(AgencyB);
        var theirs = await CreateIncidentAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => TakeInAsync(Intake(theirs, entry, locations["MAIN-DROP"]), Officer));
        Assert.Equal("evidence.entry.unknown", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(mine, Guid.NewGuid(), locations["MAIN-DROP"]), Officer))).Code);

        // Taken in once: the same item is not taken in again while the agency holds it.
        await TakeInAsync(Intake(mine, entry, locations["MAIN-DROP"]), Officer);
        Assert.Equal("evidence.already-held", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(mine, entry, locations["MAIN-DROP"]), Officer))).Code);

        await using var check = CreateDb();
        Assert.Equal(2, await check.EvidenceItems.CountAsync());
    }

    private async Task RestrictAsync(Guid incident)
    {
        await using var db = CreateDb();
        db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident,
            RecordRestrictions.Sensitive, new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Submitted_witnessed_accepted_rejected_and_resubmitted_each_by_the_person_whose_act_it_is()
    {
        var locations = await SeedAsync();
        var (incident, entry) = await IncidentItemAsync();
        // Currency is witnessed by default (EvidenceIntakeWitness).
        var cash = Intake(incident, entry, locations["MAIN-DROP"], EvidenceCategories.Currency, values: new EvidenceValuesInput(1, "TamperEvidentBag", "S-7", 340.25m));
        Assert.Equal("evidence.witness.required", (await Assert.ThrowsAsync<DomainException>(() => TakeInAsync(cash, Investigator))).Code);
        var taken = await TakeInAsync(cash with { WitnessUserId = Detective }, Investigator);
        var item = await ItemOfAsync(taken.Id);
        Assert.Equal((EvidenceRetentionClasses.Currency, (Guid?)Detective, (Guid?)taken.EventId),
            (item.RetentionClass, item.PendingWitnessUserId, item.PendingWitnessEventId));

        // Acceptance waits for the witness; the batch is refused with the rule's code.
        var early = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            ActAsync(Tech, On(EvidenceCustodyKind.Accepted, taken.Id) with { LocationId = locations["MAIN-CASH"], SealIntact = true }));
        Assert.Equal((item.TagNumber, "evidence.accept.witness"), (Assert.Single(early.Refusals).Item, early.Refusals[0].Code));

        // Only the witness confirms, in their own session.
        As(Sergeant);
        await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmEvidenceActCommand(taken.Id, taken.EventId)));
        As(Detective);
        var witnessed = await Send(new ConfirmEvidenceActCommand(taken.Id, taken.EventId));
        Assert.Equal(EvidenceCustodyKind.WitnessConfirmed, witnessed.Kind);

        // The submitter cannot accept (no custody); a custodian rejects it back with the reason.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            ActAsync(Investigator, On(EvidenceCustodyKind.Accepted, taken.Id) with { LocationId = locations["MAIN-CASH"], SealIntact = true }));
        await ActAsync(Tech, On(EvidenceCustodyKind.Rejected, taken.Id) with { Reason = "Seal number not on the bag" });
        item = await ItemOfAsync(taken.Id);
        Assert.Equal((EvidenceStatus.Submitted, (Guid?)Investigator, (DateTime?)null), (item.Status, item.HolderUserId, item.IntakeWitnessConfirmedAtUtc));

        // Resubmitted with the witness again (a rejection clears the confirmation), witnessed, accepted with corrected values.
        Assert.Equal("evidence.witness.required", Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            ActAsync(Investigator, On(EvidenceCustodyKind.Resubmitted, taken.Id) with { LocationId = locations["MAIN-DROP"] }))).Refusals).Code);
        var resubmitted = await ActAsync(Investigator, On(EvidenceCustodyKind.Resubmitted, taken.Id) with
        {
            LocationId = locations["MAIN-DROP"], WitnessUserId = Detective, Values = new EvidenceValuesInput(1, "TamperEvidentBag", "S-8", 340.25m),
        });
        As(Detective);
        await Send(new ConfirmEvidenceActCommand(taken.Id, resubmitted.Items[0].EventId));
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, taken.Id) with
        {
            LocationId = locations["MAIN-CASH"], SealIntact = true, Values = new EvidenceValuesInput(1, "TamperEvidentBag", "S-8", 340.20m),
        });
        item = await ItemOfAsync(taken.Id);
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)locations["MAIN-CASH"], (decimal?)340.20m), (item.Status, item.LocationId, item.CurrencyAmount));

        As(Tech);
        Assert.Equal(
            [EvidenceCustodyKind.Submitted, EvidenceCustodyKind.WitnessConfirmed, EvidenceCustodyKind.Rejected, EvidenceCustodyKind.Resubmitted,
             EvidenceCustodyKind.WitnessConfirmed, EvidenceCustodyKind.Accepted],
            (await Send(new GetEvidenceChainQuery(taken.Id)))!.Events.Select(e => e.Kind));
    }

    [Fact]
    public async Task A_rejection_goes_back_to_an_officer_who_resubmits_and_is_refused_when_its_submitter_could_not_take_it_back()
    {
        var locations = await SeedAsync();
        // An officer (evidence.read at their own scope) sees what they submitted, so takes back what a custodian rejects and
        // submits it again (PR 3c lifts PR 3b's refusal: the owner's answer of 12 December 2026).
        var (incident, entry) = await IncidentItemAsync();
        var taken = await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]), Officer);
        await ActAsync(Tech, On(EvidenceCustodyKind.Rejected, taken.Id) with { Reason = "Seal not on the bag" });
        Assert.Equal((EvidenceStatus.Submitted, (Guid?)Officer), ((await ItemOfAsync(taken.Id)).Status, (await ItemOfAsync(taken.Id)).HolderUserId));
        As(Officer);
        Assert.Equal(taken.Id, Assert.Single((await Send(new GetMyEvidenceQuery())).Holding).Id);
        await ActAsync(Officer, On(EvidenceCustodyKind.Resubmitted, taken.Id) with
        {
            LocationId = locations["MAIN-DROP"], Values = new EvidenceValuesInput(1, "PaperBag", "S-101"),
        });
        Assert.Equal((EvidenceCustodyKind.Resubmitted, (Guid?)locations["MAIN-DROP"]),
            ((await Send(new GetEvidenceChainQuery(taken.Id)))!.Events[^1].Kind, (await ItemOfAsync(taken.Id)).LocationId));

        // The report restricted since intake, and the officer neither qualifies for it nor holds custody: once rejected the item
        // would be back with someone who may not see it (D24), so the rejection is refused, and the custodian, who sees it,
        // accepts it with its values corrected.
        var (restricted, restrictedEntry) = await IncidentItemAsync();
        var hidden = await TakeInAsync(Intake(restricted, restrictedEntry, locations["MAIN-DROP"]), Officer);
        await RestrictAsync(restricted);
        var refused = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            ActAsync(Tech, On(EvidenceCustodyKind.Rejected, hidden.Id) with { Reason = "Seal not on the bag" }));
        Assert.Equal("evidence.person.cannot-act", Assert.Single(refused.Refusals).Code);
        Assert.Equal((EvidenceStatus.Submitted, 1), ((await ItemOfAsync(hidden.Id)).Status, (await ItemOfAsync(hidden.Id)).LastSequence));
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, hidden.Id) with
        {
            LocationId = locations["MAIN-GEN"], SealIntact = true, Values = new EvidenceValuesInput(1, "PaperBag", "S-102"),
        });

        // A submitter no longer active cannot take one back either.
        var (incident3, entry3) = await IncidentItemAsync();
        var theirs = await TakeInAsync(Intake(incident3, entry3, locations["MAIN-DROP"]), Detective);
        Person(Detective, "Det. Moss", RoleNames.Investigator, active: false);
        Assert.Equal("evidence.person.inactive", Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            ActAsync(Tech, On(EvidenceCustodyKind.Rejected, theirs.Id) with { Reason = "Seal not on the bag" }))).Refusals).Code);
    }

    [Fact]
    public async Task A_hand_off_is_received_only_by_its_receiver_and_withdrawn_only_by_its_giver()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var checkout = await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with
        {
            UserId = Investigator, PurposeCode = "InvestigationOrInterview", DueOn = DueOn,
        });
        Assert.Equal((EvidenceStatus.InTransit, (Guid?)Investigator), ((await ItemOfAsync(item)).Status, (await ItemOfAsync(item)).PendingReceiverUserId));

        // Someone else cannot receive it; the receiver does, in their own session.
        As(Detective);
        Assert.Equal("evidence.receive.not-named", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmEvidenceActCommand(item, checkout.Items[0].EventId)))).Code);
        As(Investigator);
        await Send(new ConfirmEvidenceActCommand(item, checkout.Items[0].EventId));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Investigator), ((await ItemOfAsync(item)).Status, (await ItemOfAsync(item)).HolderUserId));

        // The holder hands it on; only they, the giver, withdraw it before it is received.
        await ActAsync(Investigator, On(EvidenceCustodyKind.HandedOver, item) with { UserId = Detective });
        Assert.Equal("evidence.withdraw.giver", Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            ActAsync(Detective, On(EvidenceCustodyKind.Withdrawn, item)))).Refusals).Code);
        await ActAsync(Investigator, On(EvidenceCustodyKind.Withdrawn, item));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Investigator, (Guid?)null),
            ((await ItemOfAsync(item)).Status, (await ItemOfAsync(item)).HolderUserId, (await ItemOfAsync(item)).PendingReceiverUserId));

        // My evidence: what the investigator holds.
        As(Investigator);
        Assert.Equal(item, Assert.Single((await Send(new GetMyEvidenceQuery())).Holding).Id);

        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedIn, item) with { LocationId = locations["MAIN-GEN"], SealIntact = true });
        Assert.Equal(EvidenceStatus.InStorage, (await ItemOfAsync(item)).Status);
    }

    [Fact]
    public async Task An_outside_party_takes_it_out_and_it_comes_back_through_the_person_receiving_it()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var lab = new EvidenceOutsidePartyInput("CrimeLaboratory", "Analyst Kim", "L-55");
        // A party not on the agency's list, or a purpose not on it, is refused.
        Assert.Equal("evidence.party", (await Assert.ThrowsAsync<DomainException>(() => ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with
        {
            Party = lab with { PartyCode = "Acme" }, PurposeCode = "LaboratoryAnalysis", DueOn = DueOn,
        }))).Code);
        Assert.Equal("evidence.checkout.purpose", (await Assert.ThrowsAsync<DomainException>(() => ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with
        {
            Party = lab, PurposeCode = "Lunch", DueOn = DueOn,
        }))).Code);
        // A due date before the day it goes out is refused.
        Assert.Equal("evidence.due", (await Assert.ThrowsAsync<DomainException>(() => ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with
        {
            Party = lab, PurposeCode = "LaboratoryAnalysis", DueOn = new DateOnly(2020, 1, 1),
        }))).Code);

        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with
        {
            Party = lab, PurposeCode = "LaboratoryAnalysis", DueOn = DueOn, ExternalReference = "LAB-26-0042",
        });
        var outItem = await ItemOfAsync(item);
        Assert.Equal((EvidenceStatus.CheckedOut, "CrimeLaboratory", "Analyst Kim", (DateOnly?)DueOn),
            (outItem.Status, outItem.HolderPartyCode, outItem.HolderPartyPersonName, outItem.DueOn));
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckoutExtended, item) with { DueOn = DueOn.AddDays(30) });

        await ActAsync(Detective, On(EvidenceCustodyKind.ReturnedFromParty, item));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Detective), ((await ItemOfAsync(item)).Status, (await ItemOfAsync(item)).HolderUserId));
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedIn, item) with { LocationId = locations["MAIN-GEN"], SealIntact = true });

        As(Tech);
        var chain = (await Send(new GetEvidenceChainQuery(item)))!.Events;
        var toLab = chain.Single(e => e.Kind == EvidenceCustodyKind.CheckedOut);
        Assert.Equal(("CrimeLaboratory", "Analyst Kim", "L-55", "LAB-26-0042"),
            (toLab.To!.PartyCode, toLab.To.PartyPersonName, toLab.To.PartyPersonNumber, toLab.ExternalReference));
    }

    [Fact]
    public async Task A_batch_with_one_item_refused_records_nothing_and_an_unseen_tag_reads_as_an_unknown_one()
    {
        var locations = await SeedAsync();
        var first = await InStorageAsync(locations);
        var second = await InStorageAsync(locations);
        var (incident, entry) = await IncidentItemAsync();
        var waiting = await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]), Investigator);
        var before = new[] { await ItemOfAsync(first), await ItemOfAsync(second), await ItemOfAsync(waiting.Id) };

        // Another agency's item, and (for a custodian whose evidence.read is narrowed to their own items) one out of scope: neither
        // is seen.
        var outOfScopeTag = (await ItemOfAsync(await InStorageAsync(locations))).TagNumber;
        var otherAgencyTag = await OtherAgencyItemTagAsync();
        ActAs(Tech2, AgencyA);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician), new Dictionary<string, PermissionScope> { [Permissions.EvidenceRead] = PermissionScope.Own });
        var narrowed = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved,
            Tags: [outOfScopeTag, "EV-1999-999999"], LocationId: locations["MAIN-BULK"])));
        Assert.Equal([(outOfScopeTag, "evidence.not-found"), ("EV-1999-999999", "evidence.not-found")], narrowed.Refusals.Select(r => (r.Item, r.Code)));
        Assert.Single(narrowed.Refusals.Select(r => r.Message).Distinct());

        As(Tech);
        var move = new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, ItemIds: [first, second],
            Tags: [waiting.TagNumber.ToLowerInvariant(), otherAgencyTag, "EV-1999-999999"], LocationId: locations["MAIN-BULK"]);
        var refused = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => Send(move));
        Assert.Equal(EvidenceBatchRefusedException.RefusedCode, refused.Code);
        // Another agency's item and an unknown tag are refused alike, each as the caller named it; the item seen is refused with
        // its rule's code.
        Assert.Equal(
            [(otherAgencyTag, "evidence.not-found"), ("EV-1999-999999", "evidence.not-found"), (waiting.TagNumber, "evidence.move.status")],
            refused.Refusals.Select(r => (r.Item, r.Code)));
        Assert.Single(refused.Refusals.Where(r => r.Code == "evidence.not-found").Select(r => r.Message).Distinct());

        // Nothing moved, no event written, no version changed.
        var after = new[] { await ItemOfAsync(first), await ItemOfAsync(second), await ItemOfAsync(waiting.Id) };
        Assert.Equal(before.Select(i => (i.LocationId, i.LastSequence, i.Version)), after.Select(i => (i.LocationId, i.LastSequence, i.Version)));

        // The two in storage move together, as one batch sharing its times.
        var moved = await Send(move with { Tags = null });
        Assert.Equal([first, second], moved.Items.Select(i => i.ItemId));
        await using var db = CreateDb();
        var events = await db.EvidenceCustodyEvents.Where(e => e.Kind == EvidenceCustodyKind.Moved).ToListAsync();
        Assert.Equal(2, events.Count);
        Assert.Single(events.Select(e => (e.OccurredAtUtc, e.RecordedAtUtc)).Distinct());
        Assert.All(new[] { first, second }, id => Assert.Equal(locations["MAIN-BULK"], db.EvidenceItems.AsNoTracking().Single(i => i.Id == id).LocationId));
    }

    /// <summary>An item agency B took in from a pre-numbered bag, and its tag, which agency A has no item of.</summary>
    private async Task<string> OtherAgencyItemTagAsync()
    {
        AsAdmin(AgencyB);
        await Send(new SeedEvidenceDefaultsCommand());
        await SetAsync(ConfigurationKeys.EvidenceTagSource, EvidenceTagSources.PrePrinted, AgencyB);
        var incident = await CreateIncidentAsync();
        var item = await ItemAsync();
        AsAdmin(AgencyB);
        var role = await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized);
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, role, null));
        Guid drop;
        await using (var db = CreateDb())
            drop = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyB && l.Code == "MAIN-DROP").Select(l => l.Id).SingleAsync();
        // Agency B's own investigator: a user agency A's directory does not list, acting in B.
        ActAs(Guid.NewGuid(), AgencyB);
        ActWith(RolePermissions.For(RoleNames.Investigator));
        return (await Send(Intake(incident, entry, drop) with { PrePrintedTag = "AGENCYB-0001" })).TagNumber;
    }

    [Fact]
    public async Task Generated_and_pre_printed_tags_never_collide()
    {
        var locations = await SeedAsync();
        var (i1, e1) = await IncidentItemAsync();
        var generated = await TakeInAsync(Intake(i1, e1, locations["MAIN-DROP"]), Investigator);
        // The number the generator would give next, taken first from a pre-printed bag.
        var next = generated.TagNumber[..^6] + "000002";

        await SetAsync(ConfigurationKeys.EvidenceTagSource, EvidenceTagSources.PrePrinted);
        var (i2, e2) = await IncidentItemAsync();
        Assert.Equal("evidence.tag.required", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(i2, e2, locations["MAIN-DROP"]), Investigator))).Code);
        var prePrinted = await TakeInAsync(Intake(i2, e2, locations["MAIN-DROP"]) with { PrePrintedTag = next.ToLowerInvariant() }, Investigator);
        Assert.Equal(next, prePrinted.TagNumber);
        var (i3, e3) = await IncidentItemAsync();
        Assert.Equal("evidence.tag-used", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(i3, e3, locations["MAIN-DROP"]) with { PrePrintedTag = generated.TagNumber }, Investigator))).Code);

        // Back on generated numbers: a typed tag is refused, and the generator skips the number the bag took.
        await SetAsync(ConfigurationKeys.EvidenceTagSource, EvidenceTagSources.Generated);
        Assert.Equal("evidence.tag.generated", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(i3, e3, locations["MAIN-DROP"]) with { PrePrintedTag = "BAG-0001" }, Investigator))).Code);
        var third = await TakeInAsync(Intake(i3, e3, locations["MAIN-DROP"]), Investigator);
        Assert.Equal(generated.TagNumber[..^6] + "000003", third.TagNumber);
    }

    [Fact]
    public async Task Texas_records_a_firearms_seizure_basis_and_a_stolen_items_pawnshop_flag_and_another_state_takes_neither()
    {
        var locations = await SeedAsync();
        // A firearm by its description code (13): at least class Firearm, whatever its category.
        var (gunIncident, gunEntry) = await IncidentItemAsync(EvidenceRetentionClasses.FirearmDescriptionCode);
        var gun = Intake(gunIncident, gunEntry, locations["MAIN-DROP"], EvidenceCategories.Firearm);
        Assert.Equal("evidence.seizure-basis", (await Assert.ThrowsAsync<DomainException>(() => TakeInAsync(gun, Investigator))).Code);
        Assert.Equal("evidence.pawnshop", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(gun with { SeizureBasis = EvidenceSeizureBasis.WeaponOffense, IsFromPawnshop = false }, Investigator))).Code);
        var taken = await TakeInAsync(gun with { SeizureBasis = EvidenceSeizureBasis.WeaponOffense }, Investigator);
        var item = await ItemOfAsync(taken.Id);
        Assert.Equal((EvidenceRetentionClasses.Firearm, (EvidenceSeizureBasis?)EvidenceSeizureBasis.WeaponOffense), (item.RetentionClass, item.SeizureBasis));

        // An item the agency recorded as stolen on one report and recovered on another records whether it came from a pawnshop.
        var laptop = await ItemAsync();
        AsAdmin();
        await EntryAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), laptop, NibrsCodes.LossStolen);
        var recoveredOn = await CreateIncidentAsync();
        var recovered = await EntryAsync(InvolvementOwnerTypes.Incident, recoveredOn, laptop, NibrsCodes.LossRecovered);
        var stolen = Intake(recoveredOn, recovered, locations["MAIN-DROP"]);
        Assert.Equal("evidence.pawnshop", (await Assert.ThrowsAsync<DomainException>(() => TakeInAsync(stolen, Investigator))).Code);
        Assert.True((await ItemOfAsync((await TakeInAsync(stolen with { IsFromPawnshop = true }, Investigator)).Id)).IsFromPawnshop);
        // So does one it only recovered: it was stolen too, from a victim whose report another agency has.
        var (onlyRecoveredOn, onlyRecovered) = await IncidentItemAsync(roleValue: NibrsCodes.LossRecovered);
        var theirs = Intake(onlyRecoveredOn, onlyRecovered, locations["MAIN-DROP"]);
        Assert.Equal("evidence.pawnshop", (await Assert.ThrowsAsync<DomainException>(() => TakeInAsync(theirs, Investigator))).Code);
        Assert.False((await ItemOfAsync((await TakeInAsync(theirs with { IsFromPawnshop = false }, Investigator)).Id)).IsFromPawnshop);

        // Another state records neither: both are refused, and a firearm goes in without a basis.
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var (okGunIncident, okGunEntry) = await IncidentItemAsync(EvidenceRetentionClasses.FirearmDescriptionCode);
        var okGun = Intake(okGunIncident, okGunEntry, locations["MAIN-DROP"], EvidenceCategories.Firearm);
        Assert.Equal("evidence.seizure-basis", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(okGun with { SeizureBasis = EvidenceSeizureBasis.Other }, Investigator))).Code);
        var (okIncident, okEntry) = await IncidentItemAsync();
        Assert.Equal("evidence.pawnshop", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(Intake(okIncident, okEntry, locations["MAIN-DROP"]) with { IsFromPawnshop = false }, Investigator))).Code);
        Assert.Null((await ItemOfAsync((await TakeInAsync(okGun, Investigator)).Id)).SeizureBasis);
    }

    [Fact]
    public async Task A_named_witness_receiver_or_custodian_who_cannot_act_is_refused_not_left_waiting()
    {
        var locations = await SeedAsync();
        var (incident, entry) = await IncidentItemAsync();
        var cash = Intake(incident, entry, locations["MAIN-DROP"], EvidenceCategories.Currency, values: new EvidenceValuesInput(1, CurrencyAmount: 20m));

        // A dispatcher holds no evidence permission, so cannot confirm; nor can you witness your own act, an inactive user, or
        // someone the agency does not have.
        foreach (var (witness, code) in new[]
                 {
                     (Dispatcher, "evidence.person.cannot-act"), (Investigator, "evidence.person.self"), (Retired, "evidence.person.inactive"),
                     (Guid.NewGuid(), "evidence.person.unknown"),
                 })
            Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => TakeInAsync(cash with { WitnessUserId = witness }, Investigator))).Code);

        // An officer, whose evidence.read is at their own scope, sees what waits on them (PR 3c), so confirms as a witness.
        var (officersIncident, officersEntry) = await IncidentItemAsync();
        var witnessed = await TakeInAsync(Intake(officersIncident, officersEntry, locations["MAIN-DROP"], EvidenceCategories.Currency,
            values: new EvidenceValuesInput(1, CurrencyAmount: 20m)) with { WitnessUserId = Officer }, Investigator);
        As(Officer);
        Assert.Equal(EvidenceCustodyKind.WitnessConfirmed, (await Send(new ConfirmEvidenceActCommand(witnessed.Id, witnessed.EventId))).Kind);
        // Witnessed, it no longer waits on them, and they no longer see it.
        Assert.Null(await Send(new GetEvidenceItemQuery(witnessed.Id)));

        // On a restricted report (D24), a person named must see the item: hold custody, or qualify for the report. The officer
        // does neither; the technician holds custody, and the sergeant may read the sensitive report.
        var (restricted, restrictedEntry) = await IncidentItemAsync();
        await RestrictAsync(restricted);
        var onRestricted = Intake(restricted, restrictedEntry, locations["MAIN-DROP"], EvidenceCategories.Currency,
            values: new EvidenceValuesInput(1, CurrencyAmount: 30m));
        Assert.Equal("evidence.person.cannot-act", (await Assert.ThrowsAsync<DomainException>(() =>
            TakeInAsync(onRestricted with { WitnessUserId = Officer }, Sergeant))).Code);
        var restrictedItem = await TakeInAsync(onRestricted with { WitnessUserId = Tech2 }, Sergeant);
        As(Tech2);
        await Send(new ConfirmEvidenceActCommand(restrictedItem.Id, restrictedItem.EventId));
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, restrictedItem.Id) with { LocationId = locations["MAIN-CASH"], SealIntact = true });
        // Checked out to the officer it is refused, item by item; to the sergeant it waits for their receipt.
        var toOfficer = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, restrictedItem.Id) with
        {
            UserId = Officer, PurposeCode = "Court", DueOn = DueOn,
        }));
        Assert.Equal((restrictedItem.TagNumber, "evidence.person.cannot-act"), (Assert.Single(toOfficer.Refusals).Item, toOfficer.Refusals[0].Code));
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, restrictedItem.Id) with { UserId = Sergeant, PurposeCode = "Court", DueOn = DueOn });
        Assert.Equal((Guid?)Sergeant, (await ItemOfAsync(restrictedItem.Id)).PendingReceiverUserId);

        // A custodian named at submission holds evidence.custody.
        var toPerson = Intake(incident, entry, Guid.Empty) with { DropOffLocationId = null, CustodianUserId = Detective };
        Assert.Equal("evidence.person.cannot-act", (await Assert.ThrowsAsync<DomainException>(() => TakeInAsync(toPerson, Investigator))).Code);
        var handed = await TakeInAsync(toPerson with { CustodianUserId = Tech }, Investigator);
        Assert.Equal((EvidenceStatus.Submitted, (Guid?)Tech, (Guid?)Investigator),
            ((await ItemOfAsync(handed.Id)).Status, (await ItemOfAsync(handed.Id)).PendingReceiverUserId, (await ItemOfAsync(handed.Id)).HolderUserId));

        // The custodian it was handed to accepts it; another does not.
        Assert.Equal("evidence.accept.not-named", Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            ActAsync(Tech2, On(EvidenceCustodyKind.Accepted, handed.Id) with { LocationId = locations["MAIN-GEN"], SealIntact = true }))).Refusals).Code);
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, handed.Id) with { LocationId = locations["MAIN-GEN"], SealIntact = true });

        // A receiver of a checkout must be able to receive it.
        Assert.Equal("evidence.person.cannot-act", (await Assert.ThrowsAsync<DomainException>(() => ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, handed.Id) with
        {
            UserId = Dispatcher, PurposeCode = "Court", DueOn = DueOn,
        }))).Code);
        // A custodian checking it out to themselves has it at once.
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, handed.Id) with { UserId = Tech, PurposeCode = "Photography", DueOn = DueOn });
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Tech), ((await ItemOfAsync(handed.Id)).Status, (await ItemOfAsync(handed.Id)).HolderUserId));
    }

    [Fact]
    public async Task A_reclassification_carries_the_values_of_its_new_class_and_takes_effect_when_an_approver_confirms_it()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);

        // Only a custodian asks; only an approver who did not ask answers.
        As(Sergeant);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RequestReclassificationCommand(item, EvidenceCustodyReason.Evidence, EvidenceCategories.Currency, "It is cash")));
        As(Tech);
        Assert.Equal("evidence.reclassify.values", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RequestReclassificationCommand(item, EvidenceCustodyReason.Evidence, EvidenceCategories.Currency, "It is cash")))).Code);
        var request = await Send(new RequestReclassificationCommand(item, EvidenceCustodyReason.Evidence, EvidenceCategories.Currency, "It is cash",
            Values: new EvidenceValuesInput(1, "PaperBag", "S-100", 75.50m)));
        Assert.Equal(EvidenceRetentionClasses.General, (await ItemOfAsync(item)).RetentionClass);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmReclassificationCommand(item, request.EventId, Confirm: true)));

        As(Sergeant);
        await Send(new ConfirmReclassificationCommand(item, request.EventId, Confirm: true));
        var after = await ItemOfAsync(item);
        Assert.Equal((EvidenceRetentionClasses.Currency, EvidenceCategories.Currency, (decimal?)75.50m), (after.RetentionClass, after.CategoryCode, after.CurrencyAmount));

        // A class named in a request is raised by the item's own facts, as a category's is: a firearm stays a firearm.
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var (gunIncident, gunEntry) = await IncidentItemAsync(EvidenceRetentionClasses.FirearmDescriptionCode);
        var gun = await TakeInAsync(Intake(gunIncident, gunEntry, locations["MAIN-DROP"], EvidenceCategories.Firearm), Investigator);
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, gun.Id) with { LocationId = locations["MAIN-GUN"], SealIntact = true });
        As(Tech);
        Assert.Equal("evidence.reclassify.same", (await Assert.ThrowsAsync<DomainException>(() => Send(new RequestReclassificationCommand(
            gun.Id, EvidenceCustodyReason.Evidence, EvidenceCategories.Firearm, "Not a firearm", RetentionClass: EvidenceRetentionClasses.General)))).Code);
        var asGeneral = await Send(new RequestReclassificationCommand(gun.Id, EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence,
            "Recategorize", RetentionClass: EvidenceRetentionClasses.General));
        As(Sergeant);
        await Send(new ConfirmReclassificationCommand(gun.Id, asGeneral.EventId, Confirm: true));
        Assert.Equal((EvidenceCategories.GeneralEvidence, EvidenceRetentionClasses.Firearm),
            ((await ItemOfAsync(gun.Id)).CategoryCode, (await ItemOfAsync(gun.Id)).RetentionClass));

        // A declined request changes nothing and needs the reason.
        As(Tech);
        var back = await Send(new RequestReclassificationCommand(item, EvidenceCustodyReason.Safekeeping, EvidenceCategories.Currency, "Owner's cash"));
        As(Sergeant);
        await Send(new ConfirmReclassificationCommand(item, back.EventId, Confirm: false, Reason: "Still evidence in the case"));
        Assert.Equal((EvidenceCustodyReason.Evidence, (Guid?)null), ((await ItemOfAsync(item)).CustodyReason, (await ItemOfAsync(item)).PendingReclassificationEventId));
    }

    [Fact]
    public async Task A_reclassification_in_Texas_asks_a_new_firearm_for_its_seizure_basis_and_a_stolen_item_for_its_pawnshop_flag()
    {
        var locations = await SeedAsync();

        // General evidence found to be a firearm: the request needs the basis it was seized on, and the confirmed class carries it.
        var item = await InStorageAsync(locations);
        As(Tech);
        Assert.Equal("evidence.seizure-basis", (await Assert.ThrowsAsync<DomainException>(() => Send(new RequestReclassificationCommand(
            item, EvidenceCustodyReason.Evidence, EvidenceCategories.Firearm, "It is a pistol")))).Code);
        var asked = await Send(new RequestReclassificationCommand(item, EvidenceCustodyReason.Evidence, EvidenceCategories.Firearm, "It is a pistol",
            SeizureBasis: EvidenceSeizureBasis.WeaponOffense));
        As(Sergeant);
        await Send(new ConfirmReclassificationCommand(item, asked.EventId, Confirm: true));
        var gun = await ItemOfAsync(item);
        Assert.Equal((EvidenceRetentionClasses.Firearm, (EvidenceSeizureBasis?)EvidenceSeizureBasis.WeaponOffense), (gun.RetentionClass, gun.SeizureBasis));

        // An item the agency recorded as stolen keeps saying whether it came from a pawnshop: a request without the flag is refused.
        var laptop = await ItemAsync();
        AsAdmin();
        await EntryAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), laptop, NibrsCodes.LossStolen);
        var recoveredOn = await CreateIncidentAsync();
        var recovered = await EntryAsync(InvolvementOwnerTypes.Incident, recoveredOn, laptop, NibrsCodes.LossRecovered);
        var stolen = await TakeInAsync(Intake(recoveredOn, recovered, locations["MAIN-DROP"]) with { IsFromPawnshop = true }, Investigator);
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, stolen.Id) with { LocationId = locations["MAIN-GEN"], SealIntact = true });
        As(Tech);
        Assert.Equal("evidence.pawnshop", (await Assert.ThrowsAsync<DomainException>(() => Send(new RequestReclassificationCommand(
            stolen.Id, EvidenceCustodyReason.Safekeeping, EvidenceCategories.GeneralEvidence, "Owner identified")))).Code);
        var kept = await Send(new RequestReclassificationCommand(stolen.Id, EvidenceCustodyReason.Safekeeping, EvidenceCategories.GeneralEvidence,
            "Owner identified", IsFromPawnshop: true));
        As(Sergeant);
        await Send(new ConfirmReclassificationCommand(stolen.Id, kept.EventId, Confirm: true));
        var returned = await ItemOfAsync(stolen.Id);
        Assert.Equal((EvidenceCustodyReason.Safekeeping, (bool?)true), (returned.CustodyReason, returned.IsFromPawnshop));
    }

    [Fact]
    public async Task An_item_is_missing_once_an_approver_who_did_not_report_it_confirms_and_found_puts_it_back()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        await ActAsync(Tech, On(EvidenceCustodyKind.ReportedMissing, item) with { Reason = "Not on the shelf at the count" });
        Assert.Equal(EvidenceStatus.InStorage, (await ItemOfAsync(item)).Status);

        // The custodian holds no approval; the approver confirms.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ActAsync(Tech2, On(EvidenceCustodyKind.MissingConfirmed, item)));
        await ActAsync(Sergeant, On(EvidenceCustodyKind.MissingConfirmed, item));
        Assert.Equal(EvidenceStatus.Missing, (await ItemOfAsync(item)).Status);
        Assert.Equal("evidence.missing.nothing", Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            ActAsync(Sergeant, On(EvidenceCustodyKind.MissingConfirmed, item)))).Refusals).Code);

        await ActAsync(Tech, On(EvidenceCustodyKind.Found, item) with { LocationId = locations["MAIN-BULK"] });
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)locations["MAIN-BULK"]), ((await ItemOfAsync(item)).Status, (await ItemOfAsync(item)).LocationId));
    }

    [Fact]
    public async Task A_correction_never_leaves_an_item_waiting_on_someone_who_could_not_take_it()
    {
        var locations = await SeedAsync();
        var (incident, entry) = await IncidentItemAsync();
        var handed = await TakeInAsync(Intake(incident, entry, Guid.Empty) with { DropOffLocationId = null, CustodianUserId = Tech }, Investigator);

        // Correcting where the waiting submission really went replays it to whoever the correction names, who must then be able to
        // accept it, as a custodian named at intake must: not a dispatcher, an investigator without custody or an inactive user.
        foreach (var (who, code) in new[]
                 {
                     (Dispatcher, "evidence.person.cannot-act"), (Detective, "evidence.person.cannot-act"), (Retired, "evidence.person.inactive"),
                 })
        {
            As(Tech2);
            Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => Send(new CorrectCustodyEventCommand(handed.Id, handed.EventId,
                "Handed to someone else", To: new EvidenceEndpointInput(UserId: who))))).Code);
        }
        Assert.Equal(((Guid?)Tech, 1), ((await ItemOfAsync(handed.Id)).PendingReceiverUserId, (await ItemOfAsync(handed.Id)).LastSequence));

        // On a restricted report, also someone who sees the item: the other technician holds custody, so does.
        await RestrictAsync(incident);
        As(Tech2);
        await Send(new CorrectCustodyEventCommand(handed.Id, handed.EventId, "Handed to the other technician",
            To: new EvidenceEndpointInput(UserId: Tech2)));
        Assert.Equal((Guid?)Tech2, (await ItemOfAsync(handed.Id)).PendingReceiverUserId);
    }

    [Fact]
    public async Task A_correction_sets_an_event_aside_and_never_leaves_the_item_in_a_location_no_longer_in_use()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var moved = await ActAsync(Tech, On(EvidenceCustodyKind.Moved, item) with { LocationId = locations["MAIN-DRUG"] });

        // It really went to the bulk store.
        As(Tech);
        var corrected = await Send(new CorrectCustodyEventCommand(item, moved.Items[0].EventId, "Shelved in bulk, not the vault",
            To: new EvidenceEndpointInput(LocationId: locations["MAIN-BULK"])));
        Assert.Equal(locations["MAIN-BULK"], (await ItemOfAsync(item)).LocationId);
        var chain = (await Send(new GetEvidenceChainQuery(item)))!.Events;
        Assert.Equal(corrected.EventId, chain.Single(e => e.Id == moved.Items[0].EventId).CorrectedByEventId);

        // A second item moved off the shelving, which is then taken out of use: setting that move aside would leave it there.
        var other = await InStorageAsync(locations);
        var otherMove = await ActAsync(Tech, On(EvidenceCustodyKind.Moved, other) with { LocationId = locations["MAIN-BULK"] });
        AsAdmin();
        await using (var db = CreateDb())
        {
            // Nothing else is on general shelving now: the first item moved, the second too.
            Assert.False(await db.EvidenceItems.AnyAsync(i => i.LocationId == locations["MAIN-GEN"]));
        }
        await Send(new DeactivateEvidenceLocationCommand(locations["MAIN-GEN"]));
        As(Tech);
        Assert.Equal("evidence.location.inactive", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CorrectCustodyEventCommand(other, otherMove.Items[0].EventId, "Never moved")))).Code);
        Assert.Equal(locations["MAIN-BULK"], (await ItemOfAsync(other)).LocationId);
    }

    [Fact]
    public async Task Notes_change_from_the_version_read_by_a_custodian_or_the_submitter_until_accepted()
    {
        var locations = await SeedAsync();
        var (incident, entry) = await IncidentItemAsync();
        var taken = await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]), Investigator);
        As(Investigator);
        var version = await Send(new UpdateEvidenceNotesCommand(taken.Id, "Wet when found", taken.Version));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateEvidenceNotesCommand(taken.Id, "Dried", taken.Version)));

        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, taken.Id) with { LocationId = locations["MAIN-GEN"], SealIntact = true });
        As(Investigator);
        var accepted = (await ItemOfAsync(taken.Id)).Version;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateEvidenceNotesCommand(taken.Id, "Dried", accepted)));
        // A custodian's role need not hold evidence.intake to keep the notes.
        ActAs(Tech, AgencyA);
        ActWith(new HashSet<string>(StringComparer.Ordinal) { Permissions.EvidenceRead, Permissions.EvidenceCustody });
        await Send(new UpdateEvidenceNotesCommand(taken.Id, "Dried; kept in bulk", accepted));
        Assert.True(version > taken.Version);
        Assert.Equal("Dried; kept in bulk", (await ItemOfAsync(taken.Id)).Notes);
    }

    [Fact]
    public async Task Reads_and_commands_follow_the_callers_scope_and_the_reports_restrictions()
    {
        var locations = await SeedAsync();
        var (incident, entry) = await IncidentItemAsync();
        var taken = await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]), Officer);
        var (other, otherEntry) = await IncidentItemAsync();
        var investigators = await TakeInAsync(Intake(other, otherEntry, locations["MAIN-DROP"]), Investigator);

        // The officer who took it in holds evidence.read at their own scope (D23): their item is shown and acted on, the
        // investigator's is not there at all.
        As(Officer);
        Assert.NotNull(await Send(new GetEvidenceItemQuery(taken.Id)));
        Assert.NotNull(await Send(new GetEvidenceChainQuery(taken.Id)));
        Assert.Equal([taken.Id], (await Send(new GetEvidenceItemsPageQuery())).Items.Select(i => i.Id));
        Assert.Equal(taken.Id, Assert.Single(await Send(new FindEvidenceByTagQuery(taken.TagNumber))).Id);
        Assert.Equal(taken.Id, Assert.Single((await Send(new GetMyEvidenceQuery())).Submitted).Id);
        await Send(new UpdateEvidenceNotesCommand(taken.Id, "Mine", taken.Version));
        Assert.Null(await Send(new GetEvidenceItemQuery(investigators.Id)));
        Assert.Empty(await Send(new FindEvidenceByTagQuery(investigators.TagNumber)));
        Assert.Equal("Evidence item record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateEvidenceNotesCommand(investigators.Id, "Mine", investigators.Version)))).Message);

        // The investigator, at agency scope, sees both, finds one by tag in any case, and lists it by report.
        As(Investigator);
        Assert.NotNull(await Send(new GetEvidenceItemQuery(taken.Id)));
        Assert.Equal(taken.Id, Assert.Single(await Send(new FindEvidenceByTagQuery(taken.TagNumber.ToLowerInvariant()))).Id);
        Assert.Equal(taken.Id, Assert.Single((await Send(new GetEvidenceItemsPageQuery(OwnerType: InvolvementOwnerTypes.Incident, OwnerId: incident))).Items).Id);

        // Restricted after intake (D24): the investigator neither qualifies for the report nor holds custody, so sees nothing; the
        // technician sees the item and its chain without the report, and acts on it.
        await RestrictAsync(incident);
        As(Investigator);
        Assert.Null(await Send(new GetEvidenceItemQuery(taken.Id)));
        As(Tech);
        var custodians = (await Send(new GetEvidenceItemQuery(taken.Id)))!;
        Assert.Equal(((string?)null, (Guid?)null, (string?)null), (custodians.OwnerType, custodians.OwnerId, custodians.IntakeCopy.Description));
        Assert.Contains((await Send(new GetEvidenceItemsPageQuery())).Items, i => i.Id == taken.Id && i.OwnerId is null);
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, taken.Id) with { LocationId = locations["MAIN-GEN"], SealIntact = true });

        // A reader whose incident read is narrowed to their own records is not told which report the item came from.
        ActAs(Tech, AgencyA);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician), new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        var narrowed = (await Send(new GetEvidenceItemQuery(investigators.Id)))!;
        Assert.Equal(((string?)null, (Guid?)null, (string?)null), (narrowed.OwnerType, narrowed.OwnerId, narrowed.IntakeCopy.Description));
        Assert.Null(Assert.Single(await Send(new FindEvidenceByTagQuery(investigators.TagNumber))).OwnerId);
        As(Tech);
        Assert.Equal(other, (await Send(new GetEvidenceItemQuery(investigators.Id)))!.OwnerId);

        // Another agency sees nothing.
        ActAs(UserB, AgencyB);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician));
        Assert.Null(await Send(new GetEvidenceItemQuery(taken.Id)));
    }

    [Fact]
    public async Task The_list_filters_and_sorts_and_my_evidence_names_what_waits_on_me()
    {
        var locations = await SeedAsync();
        var stored = await InStorageAsync(locations);
        var (incident, entry) = await IncidentItemAsync();
        var witnessed = await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"], EvidenceCategories.Currency,
            values: new EvidenceValuesInput(1, CurrencyAmount: 15m)) with { WitnessUserId = Detective }, Investigator);
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, stored) with { UserId = Detective, PurposeCode = "Court", DueOn = DueOn });

        As(Detective);
        var mine = await Send(new GetMyEvidenceQuery());
        Assert.Equal(stored, Assert.Single(mine.ToReceive).Id);
        Assert.Equal(witnessed.Id, Assert.Single(mine.ToWitness).Id);
        Assert.Empty(mine.Holding);
        As(Investigator);
        Assert.Equal(witnessed.Id, Assert.Single((await Send(new GetMyEvidenceQuery())).Submitted).Id);

        As(Tech);
        Assert.Equal([witnessed.Id], (await Send(new GetEvidenceItemsPageQuery(Status: EvidenceStatus.Submitted))).Items.Select(i => i.Id));
        Assert.Equal([witnessed.Id], (await Send(new GetEvidenceItemsPageQuery(RetentionClass: "currency"))).Items.Select(i => i.Id));
        Assert.Equal([witnessed.Id], (await Send(new GetEvidenceItemsPageQuery(LocationId: locations["MAIN"]))).Items.Select(i => i.Id));
        Assert.Empty((await Send(new GetEvidenceItemsPageQuery(Overdue: true))).Items);
        var byTag = await Send(new GetEvidenceItemsPageQuery(SortField: EvidenceListSortFields.Tag, SortDescending: false));
        Assert.Equal(byTag.Items.Select(i => i.TagNumber).Order(StringComparer.Ordinal), byTag.Items.Select(i => i.TagNumber));
        Assert.Equal(2, byTag.TotalCount);

        // An item entered late, from a paper form: taken in, accepted and checked out by the technician to themselves on 1 November,
        // due back the next day. It is overdue, and the technician holds it.
        var (lateIncident, lateEntry) = await IncidentItemAsync();
        var paper = "Entered from the paper property form";
        var late = await TakeInAsync(Intake(lateIncident, lateEntry, locations["MAIN-DROP"]) with
        {
            OccurredAtUtc = new DateTime(2026, 11, 1, 15, 0, 0, DateTimeKind.Utc), Reason = paper,
        }, Investigator);
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, late.Id) with
        {
            LocationId = locations["MAIN-GEN"], SealIntact = true, OccurredAtUtc = new DateTime(2026, 11, 1, 16, 0, 0, DateTimeKind.Utc), Reason = paper,
        });
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, late.Id) with
        {
            UserId = Tech, PurposeCode = "Photography", DueOn = new DateOnly(2026, 11, 2),
            OccurredAtUtc = new DateTime(2026, 11, 1, 17, 0, 0, DateTimeKind.Utc), Reason = paper,
        });
        As(Tech);
        Assert.Equal([late.Id], (await Send(new GetEvidenceItemsPageQuery(Overdue: true))).Items.Select(i => i.Id));
        // The technician holds it, and still holds the item checked out to the detective until they receive it (D7).
        Assert.Equal(new[] { stored, late.Id }.Order(), (await Send(new GetEvidenceItemsPageQuery(HeldByMe: true))).Items.Select(i => i.Id).Order());
        // By due date, soonest first or last, and the item with none last either way.
        Assert.Equal([late.Id, stored, witnessed.Id],
            (await Send(new GetEvidenceItemsPageQuery(SortField: EvidenceListSortFields.Due, SortDescending: false))).Items.Select(i => i.Id));
        Assert.Equal([stored, late.Id, witnessed.Id],
            (await Send(new GetEvidenceItemsPageQuery(SortField: EvidenceListSortFields.Due, SortDescending: true))).Items.Select(i => i.Id));

        // A submission handed to the technician waits for the investigator as theirs not yet accepted, and for the technician to accept.
        var (handIncident, handEntry) = await IncidentItemAsync();
        var handed = await TakeInAsync(Intake(handIncident, handEntry, Guid.Empty) with { DropOffLocationId = null, CustodianUserId = Tech }, Investigator);
        As(Investigator);
        var investigators = await Send(new GetMyEvidenceQuery());
        Assert.Equal([witnessed.Id, handed.Id], investigators.Submitted.Select(i => i.Id).OrderBy(id => id == handed.Id));
        Assert.DoesNotContain(investigators.Holding, i => i.Id == handed.Id);
        As(Tech);
        var techs = await Send(new GetMyEvidenceQuery());
        Assert.Equal(handed.Id, Assert.Single(techs.ToAccept).Id);
        Assert.Empty(techs.ToReceive);

        // Listed by report only for a reader who may see that report.
        Assert.Equal([witnessed.Id], (await Send(new GetEvidenceItemsPageQuery(OwnerType: InvolvementOwnerTypes.Incident, OwnerId: incident))).Items.Select(i => i.Id));
        ActAs(Tech, AgencyA);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician), new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        Assert.Empty((await Send(new GetEvidenceItemsPageQuery(OwnerType: InvolvementOwnerTypes.Incident, OwnerId: incident))).Items);
        Assert.Empty((await Send(new GetEvidenceItemsPageQuery(OwnerType: InvolvementOwnerTypes.Incident))).Items);
    }

    [Fact]
    public async Task An_act_that_puts_an_item_into_a_location_conflicts_with_a_change_of_that_location_read_before_it()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);

        // An administrator reads the bulk store, empty, to deactivate it; meanwhile the item is moved into it.
        await using var stale = CreateDb();
        var bulk = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == locations["MAIN-BULK"]);
        bulk.Deactivate(hasActiveChildren: false, holdsItems: false);
        await ActAsync(Tech, On(EvidenceCustodyKind.Moved, item) with { LocationId = locations["MAIN-BULK"] });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());

        // And intake into a drop locker read before it, likewise.
        await using var staleDrop = CreateDb();
        var drop = await staleDrop.EvidenceStorageLocations.SingleAsync(l => l.Id == locations["MAIN-DROP"]);
        drop.Deactivate(hasActiveChildren: false, holdsItems: false);
        var (incident, entry) = await IncidentItemAsync();
        await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]), Investigator);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => staleDrop.SaveChangesAsync());

        await using var db = CreateDb();
        Assert.True((await db.EvidenceStorageLocations.SingleAsync(l => l.Id == locations["MAIN-BULK"])).IsActive);
        Assert.Equal(locations["MAIN-BULK"], (await ItemOfAsync(item)).LocationId);
    }
}
