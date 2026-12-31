using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 4a (D9, D11, D24) through the real pipeline: which records hold an item (the reports that list it, the incidents its
/// arrests and citations are linked to, their cases, prosecutions and court orders), that the facts, the list's "on hold" and a
/// report's own answer agree, that every way a hold starts fails a save that read the item before it, what each reader is told, and the
/// lifts and releases. Each test has a database of its own.
/// </summary>
public sealed partial class EvidenceHoldFlowTests : MasterIndexHarness, IDisposable
{
    private readonly TestCustodyKeys _keys = new();
    private readonly CapturingAuditWriter _audit = new();
    private static readonly Guid Commander = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc);
    private int _serials;
    private int _orders;

    private static readonly IReadOnlySet<string> Everything = new HashSet<string>(Permissions.Agency);

    public EvidenceHoldFlowTests()
    {
        UserNames[Commander] = "Commander Osei";
        UserNames[UserA] = "Admin Ames";
        UserAgencies[Commander] = AgencyA;
    }

    void IDisposable.Dispose()
    {
        Dispose();
        _keys.Dispose();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        _keys.AddTo(services);
        services.AddSingleton<IAuditWriter>(_audit);
        services.AddSingleton<IUserDirectory>(new Directory(_directory, _roles)); // an act can name another person
        services.ConfigureDbContext<SqliteTestAppDbContext>(o => o.AddInterceptors(_atRead, _atSave));
        services.AddTransient<IApplicationDbContext>(sp =>
            _ownContexts ? ActivatorUtilities.CreateInstance<SqliteTestAppDbContext>(sp) : sp.GetRequiredService<AppDbContext>());
    }

    /// <summary>
    /// Each handler has a context of its own, as in the app: for a test of facts read more than once by one request, which a context shared with
    /// the first read would answer from what it holds.
    /// </summary>
    private bool _ownContexts;

    /// <summary>The agency's users as its directory lists them, and whether each is still active; none unless a test puts one here.</summary>
    private readonly Dictionary<Guid, bool> _directory = [];

    /// <summary>Their roles there, for whoever an act names; none for anyone else.</summary>
    private readonly Dictionary<Guid, string> _roles = [];

    private sealed class Directory(Dictionary<Guid, bool> users, Dictionary<Guid, string> roles) : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(users.Select(u => new AgencyUserDto(u.Key, "Someone", null, u.Value, roles.TryGetValue(u.Key, out var role) ? [role] : [])).ToList());

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    // ---- Arrangement ----

    /// <summary>The commander with every agency permission but <paramref name="without"/>.</summary>
    private void AsCommander(params string[] without)
    {
        ActAs(Commander, AgencyA);
        ActWith(Everything.Except(without).ToHashSet());
    }

    private async Task<Guid> DropLockerAsync()
    {
        AsCommander();
        await Send(new SeedEvidenceDefaultsCommand());
        await using var db = CreateDb();
        return await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == "MAIN-DROP").Select(l => l.Id).SingleAsync();
    }

    private async Task<Guid> PropertyAsync() => (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = $"HLD{++_serials:D6}",
    }))).Id;

    private async Task<Guid> EntryAsync(string ownerType, Guid ownerId, Guid property) =>
        await Send(new LinkPropertyInvolvementCommand(ownerType, ownerId, property, await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized), null));

    private sealed record Held(Guid Incident, Guid Property, Guid Item, string Tag);

    /// <summary>An item taken in from an incident since closed: nothing holds it.</summary>
    private async Task<Held> FreeItemAsync(Guid dropLocker)
    {
        AsCommander();
        var incident = await CreateIncidentAsync();
        var property = await PropertyAsync();
        var entry = await EntryAsync(InvolvementOwnerTypes.Incident, incident, property);
        var taken = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: dropLocker));
        await SetStatusAsync<Incident>(incident, RecordStatus.Closed);
        return new Held(incident, property, taken.Id, taken.TagNumber);
    }

    /// <summary>Puts a report at a status, whatever leads there: the lifecycle's own rules are other tests'.</summary>
    private async Task SetStatusAsync<T>(Guid id, RecordStatus status) where T : StatefulAggregateRoot<T>
    {
        await using var db = CreateDb();
        var record = await db.Set<T>().SingleAsync(r => r.Id == id);
        db.Entry(record).Property(r => r.Status).CurrentValue = status;
        await db.SaveChangesAsync();
    }

    private async Task<Guid> ArrestAsync(Guid? onIncident = null)
    {
        var arrest = new Arrest(JurisdictionId, AgencyA, await CreateNameAsync("Arrestee", $"Sam{++_serials}"), new DateTime(2026, 12, 1, 9, 0, 0), NextIncidentNumber("AR-"), null);
        await using var db = CreateDb();
        db.Arrests.Add(arrest);
        if (onIncident is { } incident)
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident, arrest.Id, Commander));
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task<Guid> CitationAsync(Guid? onIncident = null)
    {
        var citation = new Citation(JurisdictionId, AgencyA, "Hold test citation", new DateTime(2026, 12, 1, 9, 0, 0), NextIncidentNumber("CT-"));
        await using var db = CreateDb();
        db.Citations.Add(citation);
        if (onIncident is { } incident)
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident, citation.Id, Commander));
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private async Task SetCaseStatusAsync(Guid caseId, CaseStatus status)
    {
        await using var db = CreateDb();
        var c = await db.Cases.SingleAsync(x => x.Id == caseId);
        db.Entry(c).Property(x => x.Status).CurrentValue = status;
        await db.SaveChangesAsync();
    }

    /// <summary>A case on the incident at <paramref name="status"/>.</summary>
    private async Task<Guid> CaseAsync(Guid incident, CaseStatus status)
    {
        var id = await Send(new OpenCaseCommand(incident));
        await SetCaseStatusAsync(id, status);
        return id;
    }

    /// <summary>Drafts a filing on the case and, unless told not to, sends it to the prosecutor; the case is left closed.</summary>
    private async Task<Guid> FilingAsync(Guid caseId, Guid? arrestId = null, bool send = true, DateTime? sentAt = null)
    {
        var at = sentAt ?? new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);
        await using var db = CreateDb();
        var c = await db.Cases.SingleAsync(x => x.Id == caseId);
        if (c.PrimaryInvestigatorUserId is null)
        {
            db.Entry(c).Property(x => x.Status).CurrentValue = CaseStatus.Unassigned;
            c.Assign(Commander, null, null, Commander, Now);
        }
        db.Entry(c).Property(x => x.Status).CurrentValue = CaseStatus.Active;
        var number = 1 + await db.CaseFilings.CountAsync(f => f.CaseId == caseId);
        var filing = c.StartFiling(number, new CaseFilingDetails(Guid.NewGuid(), arrestId, Guid.NewGuid(), CaseFilings.OnBond,
            [new CaseFilingChargeDetails(Guid.NewGuid(), 1, "Theft", null, null, null)]), Commander, at);
        db.CaseFilings.Add(filing);
        if (send)
            c.File(filing, CaseFilings.Portal, null, true, [new CaseDisclosedItemRef(CaseFilings.NarrativeItem, Guid.NewGuid(), "f")], false, Commander, at);
        await db.SaveChangesAsync();
        await SetCaseStatusAsync(caseId, CaseStatus.Closed);
        return filing.Id;
    }

    /// <summary>An order of the register with one record in its scope; returns the order and the line.</summary>
    private async Task<(Guid Order, Guid Line)> OrderAsync(string recordType, Guid recordId, string disposition, Guid? alsoRemoves = null)
    {
        var order = CourtOrder.Log(JurisdictionId, AgencyA, 2026, ++_orders, CourtOrderKinds.For(StateProfile.Texas)[0],
            new CourtOrderDetails("County Court", $"CR-{_orders}", "Example", null, null, "Marlowe Quill", null, null, false),
            new CourtOrderReceipt(new DateOnly(2026, 12, 10), CourtOrders.FromCourt, CourtOrders.SecureEmail), null,
            [new CourtOrderMatterDetails("Theft", new DateOnly(2025, 3, 9), null, null, null, null)], 30, new DateOnly(2026, 12, 12), Commander, Now);
        var line = order.AddScopeLine(recordType, recordId, null, disposition, disposition == CourtOrders.Obliterate ? Guid.NewGuid() : null,
            "As the order says.", disposition == CourtOrders.Retain ? true : null, Commander, Now,
            involvementIds: disposition == CourtOrders.Obliterate && recordType == CourtOrders.IncidentRecord ? [Guid.NewGuid()] : null);
        if (alsoRemoves is { } incident)
            order.AddScopeLine(CourtOrders.IncidentRecord, incident, null, CourtOrders.Remove, null, "As the order says.", null, Commander, Now);
        await using var db = CreateDb();
        db.CourtOrders.Add(order);
        await db.SaveChangesAsync();
        return (order.Id, line);
    }

    private async Task EndOrderAsync(Guid orderId)
    {
        await using var db = CreateDb();
        var order = await db.CourtOrders.SingleAsync(o => o.Id == orderId);
        db.Entry(order).Property(o => o.Status).CurrentValue = CourtOrders.Withdrawn;
        await db.SaveChangesAsync();
    }

    /// <summary>A second incident, closed, that lists the item too.</summary>
    private async Task<Guid> SecondReportAsync(Held held)
    {
        var second = await CreateIncidentAsync();
        await EntryAsync(InvolvementOwnerTypes.Incident, second, held.Property);
        await SetStatusAsync<Incident>(second, RecordStatus.Closed);
        return second;
    }

    private Task<Guid> ConcludeAsync(string ownerType, Guid ownerId, DateOnly? on = null) => Send(new ReleaseDerivedHoldCommand(
        EvidenceHoldReleaseKind.ProsecutionConcluded, ownerType, ownerId, null, "199th District Court", "199-80412-2026", on ?? new DateOnly(2026, 12, 15)));

    // ---- Reading ----

    /// <summary>
    /// What holds the item, each as "reason source", in order: from the facts a disposition reads, which the list's filter and the
    /// holds as their reader sees them must agree with.
    /// </summary>
    private async Task<string[]> HoldsAsync(Held held)
    {
        await using var db = CreateDb();
        var item = await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == held.Item);
        var facts = (await EvidenceHoldFacts.ForItemsAsync(db, [item], CancellationToken.None)).GetValueOrDefault(item.Id) ?? [];
        var listed = (await Send(new GetEvidenceItemsPageQuery(OnHold: true, PageSize: 100))).Items.Select(i => i.Id);
        Assert.Equal(facts.Count > 0, listed.Contains(item.Id));
        var shown = (await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds;
        Assert.Equal(facts.Select(f => (f.Reason == EvidenceHoldReason.CourtOrder && f.IsDerived, f.Reason, f.SourceId)).Distinct().Count(), shown.Count);
        return facts.Select(f => $"{f.Reason} {Source(f)}").Order(StringComparer.Ordinal).ToArray();

        string Source(EvidenceHoldFact f) => f.SourceId is null ? "item" : f.SourceId == held.Incident ? "report" : f.SourceId.ToString()!;
    }

    private async Task<byte[]> TokenAsync(Guid item)
    {
        await using var db = CreateDb();
        return await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item).Select(i => i.RowVersion).SingleAsync();
    }

    // ---- Which records hold an item ----

    [Fact]
    public async Task An_item_is_held_while_any_report_it_is_on_is_open_and_its_case_is_not_closed()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        Assert.Empty(await HoldsAsync(held));

        foreach (var open in new[] { RecordStatus.Open, RecordStatus.Draft })
        {
            await SetStatusAsync<Incident>(held.Incident, open);
            Assert.Equal(["ReportOpen report"], await HoldsAsync(held));
        }
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Archived);
        Assert.Empty(await HoldsAsync(held));

        // Another report lists it, whatever took it in.
        var second = await SecondReportAsync(held);
        Assert.Empty(await HoldsAsync(held));
        await SetStatusAsync<Incident>(second, RecordStatus.Open);
        Assert.Equal([$"ReportOpen {second}"], await HoldsAsync(held));
        await SetStatusAsync<Incident>(second, RecordStatus.Closed);

        // A case on either: suspended holds, as it can be taken up again.
        var caseId = await CaseAsync(second, CaseStatus.Unassigned);
        foreach (var status in new[] { CaseStatus.Unassigned, CaseStatus.Active, CaseStatus.PendingProsecution, CaseStatus.Suspended })
        {
            await SetCaseStatusAsync(caseId, status);
            Assert.Equal([$"CaseOpen {second}"], await HoldsAsync(held));
        }
        await SetCaseStatusAsync(caseId, CaseStatus.Closed);
        Assert.Empty(await HoldsAsync(held));
    }

    [Fact]
    public async Task An_item_on_an_arrest_or_a_citation_is_held_by_the_incidents_it_is_linked_to()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        // Another incident does not list the item; the arrest that does is linked to it.
        var linked = await CreateIncidentAsync();
        var arrest = await ArrestAsync(linked);
        await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
        Assert.Equal([$"ProsecutionPending {arrest}", $"ReportOpen {linked}"], await HoldsAsync(held));

        await SetStatusAsync<Incident>(linked, RecordStatus.Closed);
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest);
        Assert.Empty(await HoldsAsync(held));

        var citation = await CitationAsync(linked);
        await EntryAsync(InvolvementOwnerTypes.Citation, citation, held.Property);
        await CaseAsync(linked, CaseStatus.Active);
        Assert.Equal([$"CaseOpen {linked}", $"ProsecutionPending {citation}"], await HoldsAsync(held));

        // An incident voided holds what it lists itself, not what is on an arrest linked to it.
        await SetStatusAsync<Incident>(linked, RecordStatus.Voided);
        Assert.DoesNotContain($"ReportVoided {linked}", await HoldsAsync(held));
    }

    [Fact]
    public async Task A_voided_report_holds_its_evidence_until_someone_releases_it()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(Release()));
        Assert.Equal("evidence.hold.nothing-to-release", refused.Code);

        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Voided);
        Assert.Equal(["ReportVoided report"], await HoldsAsync(held));
        Assert.True((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, held.Incident)))!.VoidedReportHeld);

        await Send(Release());
        Assert.Empty(await HoldsAsync(held));
        var report = (await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, held.Incident)))!;
        Assert.False(report.VoidedReportHeld);
        Assert.Equal((EvidenceHoldReleaseKind.VoidedReport, "Entered twice; see the other report.", "Commander Osei"),
            (report.Releases[0].Kind, report.Releases[0].Reason, report.Releases[0].RecordedByName));
        Assert.Equal("evidence.hold.nothing-to-release", (await Assert.ThrowsAsync<DomainException>(() => Send(Release()))).Code);

        // An arrest or citation that lists it and was voided holds it too, and its prosecution is still to be recorded as concluded.
        var arrest = await ArrestAsync();
        await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
        await SetStatusAsync<Arrest>(arrest, RecordStatus.Voided);
        var citation = await CitationAsync();
        await EntryAsync(InvolvementOwnerTypes.Citation, citation, held.Property);
        await SetStatusAsync<Citation>(citation, RecordStatus.Voided);
        Assert.Equal(new[] { $"ProsecutionPending {arrest}", $"ProsecutionPending {citation}", $"ReportVoided {arrest}", $"ReportVoided {citation}" }.Order(StringComparer.Ordinal),
            await HoldsAsync(held));

        ReleaseDerivedHoldCommand Release() => new(EvidenceHoldReleaseKind.VoidedReport, InvolvementOwnerTypes.Incident, held.Incident,
            "Entered twice; see the other report.");
    }

    [Fact]
    public async Task A_prosecution_holds_until_it_is_recorded_as_concluded_and_a_later_filing_starts_it_again()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var arrest = await ArrestAsync(held.Incident);
        Assert.Equal([$"ProsecutionPending {arrest}"], await HoldsAsync(held));

        // A draft filing never went anywhere: the incident has no prosecution to conclude.
        var caseId = await CaseAsync(held.Incident, CaseStatus.Closed);
        await FilingAsync(caseId, send: false);
        Assert.Equal([$"ProsecutionPending {arrest}"], await HoldsAsync(held));
        Assert.Equal("evidence.hold.nothing-to-release",
            (await Assert.ThrowsAsync<DomainException>(() => ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident))).Code);

        // Sent for the arrest: the filing and the arrest are one prosecution, concluded on the arrest.
        await FilingAsync(caseId, arrest);
        Assert.Equal(new[] { $"ProsecutionPending {arrest}", "ProsecutionPending report" }.Order(StringComparer.Ordinal), await HoldsAsync(held));
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest);
        Assert.Empty(await HoldsAsync(held));

        // Filed again after the day it concluded (a case refiled), though before anyone wrote the conclusion down: held by both, until
        // that one is concluded too. The day is the agency's: 11:30 PM on the 15th in Texas is the 16th in UTC, and still covered.
        await FilingAsync(caseId, arrest, sentAt: new DateTime(2026, 12, 16, 5, 30, 0, DateTimeKind.Utc));
        Assert.Empty(await HoldsAsync(held));
        await FilingAsync(caseId, arrest, sentAt: new DateTime(2026, 12, 16, 6, 30, 0, DateTimeKind.Utc));
        Assert.Equal(2, (await HoldsAsync(held)).Length);
        Assert.True((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Arrest, arrest)))!.ProsecutionPending);
        Assert.True((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, held.Incident)))!.ProsecutionPending);
    }

    [Fact]
    public async Task A_filing_that_names_no_arrest_is_concluded_on_its_incident()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var caseId = await CaseAsync(held.Incident, CaseStatus.Closed);
        await FilingAsync(caseId);
        Assert.Equal(["ProsecutionPending report"], await HoldsAsync(held));
        Assert.Equal("evidence.hold.concluded-on", (await Assert.ThrowsAsync<DomainException>(
            () => ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident, new DateOnly(2026, 12, 9)))).Code); // the day before it was sent
        await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident);
        Assert.Empty(await HoldsAsync(held));
        // Recorded again to put a number right: both rows are kept, and nothing is held.
        await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident);
        Assert.Empty(await HoldsAsync(held));
        Assert.Equal(2, (await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, held.Incident)))!.Releases.Count);

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ReleaseDerivedHoldCommand(EvidenceHoldReleaseKind.ProsecutionConcluded,
            InvolvementOwnerTypes.Incident, held.Incident, null, "County Court", "12-1", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)))));
        Assert.Equal("evidence.hold.concluded-on", refused.Code);
    }

    [Fact]
    public async Task An_open_order_that_removes_or_obliterates_a_report_or_its_case_holds_the_evidence()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var (removes, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        Assert.Equal(["CourtOrder report"], await HoldsAsync(held));
        await EndOrderAsync(removes);
        Assert.Empty(await HoldsAsync(held));

        // One that says the report stays holds nothing.
        await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Retain);
        Assert.Empty(await HoldsAsync(held));

        var caseId = await CaseAsync(held.Incident, CaseStatus.Closed);
        var (onCase, _) = await OrderAsync(CourtOrders.CaseRecord, caseId, CourtOrders.Obliterate);
        Assert.Equal(["CourtOrder report"], await HoldsAsync(held));
        await EndOrderAsync(onCase);

        var arrest = await ArrestAsync();
        await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest);
        await OrderAsync(CourtOrders.ArrestRecord, arrest, CourtOrders.Remove);
        Assert.Equal([$"CourtOrder {arrest}"], await HoldsAsync(held));
    }

    [Fact]
    public async Task Another_agencys_open_report_of_the_shared_item_holds_nothing_here()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        ActAs(UserB, AgencyB);
        var theirs = await CreateIncidentAsync();
        await EntryAsync(InvolvementOwnerTypes.Incident, theirs, held.Property);
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: theirs));
        // Neither the item nor its report is there to hold, lift or read.
        await AssertNotFoundAsync(() => Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item)));
        await AssertNotFoundAsync(() => Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: held.Incident)));
        Assert.Null(await Send(new GetEvidenceHoldsQuery(held.Item)));
        Assert.Null(await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, held.Incident)));

        AsCommander();
        Assert.Empty(await HoldsAsync(held));
        var mine = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item));
        ActAs(UserB, AgencyB);
        await AssertNotFoundAsync(() => Send(new LiftEvidenceHoldCommand(mine, "Not ours to lift.")));
    }

    private static async Task AssertNotFoundAsync(Func<Task> act) =>
        Assert.EndsWith(" not found.", (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message, StringComparison.Ordinal);

    [Fact]
    public async Task A_report_the_item_was_taken_off_before_it_came_into_evidence_holds_nothing()
    {
        var drop = await DropLockerAsync();
        AsCommander();
        var (mistaken, incident) = (await CreateIncidentAsync(), await CreateIncidentAsync()); // both stay open
        var property = await PropertyAsync();
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, await EntryAsync(InvolvementOwnerTypes.Incident, mistaken, property)));
        var taken = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, await EntryAsync(InvolvementOwnerTypes.Incident, incident, property),
            EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop));

        Assert.Equal(["ReportOpen report"], await HoldsAsync(new Held(incident, property, taken.Id, taken.TagNumber)));
    }

    // ---- Every way a hold starts stops a disposition that read the item before it (D9) ----

    public static TheoryData<string> Starts =>
    [
        "a hold placed on the item", "a hold placed on the report", "a hold placed on a second report", "the report reopened", "the report made a draft",
        "the report voided", "a second report reopened", "an open report lists the item", "an arrest linked to the report", "a citation linked to the report",
        "an arrest that lists the item voided", "the incident of its arrest reopened", "a case opened", "a case reopened", "a filing sent", "a filing drafted earlier sent",
        "a filing sent after the conclusion", "an order removes the report", "an order's line changed to remove", "an order removes the case", "an order opened again",
        "a deleted report restored", "a citation that lists the item voided", "a deleted arrest restored", "a deleted citation restored",
        "a deleted case restored", "an entry of the item put back", "an arrest's link put back", "a citation's link put back",
        "a conclusion recorded again with an earlier day", "the conclusion of an arrest off the filed case's incident recorded again with an earlier day",
        "a filing sent that names the arrest that lists the item",
    ];

    [Theory]
    [MemberData(nameof(Starts))]
    public async Task A_save_that_read_the_item_before_a_hold_started_fails(string how)
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var start = await PrepareAsync(how, held);
        Assert.Empty(await HoldsAsync(held));

        // As a disposition will: read the item, then what holds it, then save.
        await using var disposing = CreateDb();
        var item = await disposing.EvidenceItems.SingleAsync(i => i.Id == held.Item);
        Assert.Empty(await EvidenceHoldFacts.ForItemsAsync(disposing, [item], CancellationToken.None));

        await start();
        disposing.TouchConcurrencyToken(item);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => disposing.SaveChangesAsync());
        Assert.NotEmpty(await HoldsAsync(held));
        // The token moved and nothing else: no new version for a reader to be told of.
        await using var after = CreateDb();
        Assert.Equal(item.Version, await after.EvidenceItems.Where(i => i.Id == held.Item).Select(i => i.Version).SingleAsync());
    }

    /// <summary>Everything up to the save that starts the hold, and that save.</summary>
    private async Task<Func<Task>> PrepareAsync(string how, Held held)
    {
        switch (how)
        {
            case "a hold placed on the item":
                return () => Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item));
            case "a hold placed on the report":
                return () => Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: held.Incident));
            case "a hold placed on a second report":
                var on = await SecondReportAsync(held);
                return () => Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: on));
            case "the report reopened":
                return () => SetStatusAsync<Incident>(held.Incident, RecordStatus.Open);
            case "the report made a draft":
                return () => SetStatusAsync<Incident>(held.Incident, RecordStatus.Draft);
            case "the report voided":
                return () => SetStatusAsync<Incident>(held.Incident, RecordStatus.Voided);
            case "a second report reopened":
                var second = await SecondReportAsync(held);
                return () => SetStatusAsync<Incident>(second, RecordStatus.Open);
            case "an open report lists the item":
                var open = await CreateIncidentAsync();
                return () => EntryAsync(InvolvementOwnerTypes.Incident, open, held.Property);
            case "an arrest linked to the report":
                return () => ArrestAsync(held.Incident);
            case "a citation linked to the report":
                return () => CitationAsync(held.Incident);
            case "an arrest that lists the item voided":
                var voided = await ArrestAsync();
                await EntryAsync(InvolvementOwnerTypes.Arrest, voided, held.Property);
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, voided);
                return () => SetStatusAsync<Arrest>(voided, RecordStatus.Voided);
            case "the incident of its arrest reopened":
                var linked = await CreateIncidentAsync();
                var arrest = await ArrestAsync(linked);
                await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest);
                await SetStatusAsync<Incident>(linked, RecordStatus.Closed);
                return () => SetStatusAsync<Incident>(linked, RecordStatus.Open);
            case "a case opened":
                return () => Send(new OpenCaseCommand(held.Incident));
            case "a case reopened":
                var closed = await CaseAsync(held.Incident, CaseStatus.Closed);
                return () => SetCaseStatusAsync(closed, CaseStatus.Active);
            case "a filing sent":
                var filed = await CaseAsync(held.Incident, CaseStatus.Closed);
                return () => FilingAsync(filed);
            case "a filing drafted earlier sent":
                var drafted = await FilingAsync(await CaseAsync(held.Incident, CaseStatus.Closed), send: false);
                return async () =>
                {
                    await using var db = CreateDb();
                    var filing = await db.CaseFilings.SingleAsync(f => f.Id == drafted);
                    db.Entry(filing).Property(f => f.Status).CurrentValue = CaseFilings.Filed;
                    await db.SaveChangesAsync();
                };
            case "a filing sent after the conclusion":
                var again = await CaseAsync(held.Incident, CaseStatus.Closed);
                await FilingAsync(again);
                await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident);
                return () => FilingAsync(again, sentAt: DateTime.UtcNow.AddMinutes(1));
            case "an order removes the report":
                return () => OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
            case "an order's line changed to remove":
                var (order, line) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Retain);
                return async () =>
                {
                    await using var db = CreateDb();
                    (await db.CourtOrders.Include(o => o.ScopeLines).SingleAsync(o => o.Id == order)).ChangeScopeLine(line, CourtOrders.Remove, null, null, null);
                    await db.SaveChangesAsync();
                };
            case "an order removes the case":
                var ordered = await CaseAsync(held.Incident, CaseStatus.Closed);
                return () => OrderAsync(CourtOrders.CaseRecord, ordered, CourtOrders.Remove);
            case "an order opened again":
                var (ended, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
                await EndOrderAsync(ended);
                return async () =>
                {
                    await using var db = CreateDb();
                    var o = await db.CourtOrders.SingleAsync(x => x.Id == ended);
                    db.Entry(o).Property(x => x.Status).CurrentValue = CourtOrders.Received;
                    await db.SaveChangesAsync();
                };
            case "a deleted report restored":
                var deleted = await CreateIncidentAsync();
                await EntryAsync(InvolvementOwnerTypes.Incident, deleted, held.Property);
                return await DeletedAsync<Incident>(deleted);
            case "a conclusion recorded again with an earlier day":
                var refiled = await CaseAsync(held.Incident, CaseStatus.Closed);
                await FilingAsync(refiled);
                await FilingAsync(refiled, sentAt: new DateTime(2026, 12, 11, 18, 0, 0, DateTimeKind.Utc));
                await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident, new DateOnly(2026, 12, 12));
                return () => ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident, new DateOnly(2026, 12, 10));
            case "the conclusion of an arrest off the filed case's incident recorded again with an earlier day":
                var unlinked = await ArrestAsync(held.Incident);
                await FilingAsync(await CaseAsync(held.Incident, CaseStatus.Closed), arrestId: unlinked);
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, unlinked, new DateOnly(2026, 12, 12));
                await SaveAsync(db => db.IncidentArrestLinks.Remove(db.IncidentArrestLinks.Single(l => l.ArrestId == unlinked)));
                return () => ConcludeAsync(InvolvementOwnerTypes.Arrest, unlinked, new DateOnly(2026, 12, 9));
            case "a filing sent that names the arrest that lists the item":
                var listing = await ArrestAsync();
                await EntryAsync(InvolvementOwnerTypes.Arrest, listing, held.Property);
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, listing, new DateOnly(2026, 12, 9));
                var elsewhere = await CreateIncidentAsync(); // not linked to the arrest
                var itsCase = await CaseAsync(elsewhere, CaseStatus.Closed);
                return () => FilingAsync(itsCase, arrestId: listing);
            case "a citation that lists the item voided":
                var voidedCitation = await CitationAsync();
                await EntryAsync(InvolvementOwnerTypes.Citation, voidedCitation, held.Property);
                await ConcludeAsync(InvolvementOwnerTypes.Citation, voidedCitation);
                return () => SetStatusAsync<Citation>(voidedCitation, RecordStatus.Voided);
            case "a deleted arrest restored":
                return await DeletedAsync<Arrest>(await ArrestAsync(held.Incident));
            case "a deleted citation restored":
                return await DeletedAsync<Citation>(await CitationAsync(held.Incident));
            case "a deleted case restored":
                return await DeletedAsync<Case>(await CaseAsync(held.Incident, CaseStatus.Active));
            case "an entry of the item put back":
                return await DeletedAsync<PropertyInvolvement>(await EntryAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), held.Property));
            case "an arrest's link put back":
                return await DeletedAsync<IncidentArrestLink>(await LinkAsync<IncidentArrestLink>(await ArrestAsync(held.Incident), l => l.ArrestId));
            case "a citation's link put back":
                return await DeletedAsync<IncidentCitationLink>(await LinkAsync<IncidentCitationLink>(await CitationAsync(held.Incident), l => l.CitationId));
            default:
                throw new ArgumentOutOfRangeException(nameof(how), how, null);
        }
    }

    /// <summary>The record deleted, and the save that brings it back.</summary>
    private async Task<Func<Task>> DeletedAsync<T>(Guid id) where T : AggregateRoot
    {
        await SetDeletedAsync(true);
        return () => SetDeletedAsync(false);

        async Task SetDeletedAsync(bool deleted)
        {
            await using var db = CreateDb();
            var record = await db.Set<T>().IgnoreQueryFilters().SingleAsync(r => r.Id == id);
            db.Entry(record).Property(r => r.IsDeleted).CurrentValue = deleted;
            await db.SaveChangesAsync();
        }
    }

    private async Task<Guid> LinkAsync<T>(Guid report, System.Linq.Expressions.Expression<Func<T, Guid>> of) where T : AggregateRoot
    {
        await using var db = CreateDb();
        return (await db.Set<T>().AsNoTracking().ToListAsync()).Single(l => of.Compile()(l) == report).Id;
    }

    [Fact]
    public async Task What_ends_a_hold_or_changes_nothing_of_it_leaves_the_items_token_alone()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var other = await FreeItemAsync(await DropLockerAsync());
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Open);
        var onItem = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item));
        var token = await TokenAsync(held.Item);

        await Send(new LiftEvidenceHoldCommand(onItem, "The suit settled."));
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Closed);
        // What holds another item never reaches this one.
        await SetStatusAsync<Incident>(other.Incident, RecordStatus.Open);
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, other.Item));
        Assert.Equal(token, await TokenAsync(held.Item));
        Assert.Empty(await HoldsAsync(held));
    }

    // ---- Placing and lifting ----

    [Fact]
    public async Task A_hold_on_a_report_covers_the_items_added_to_it_later_and_is_lifted_once_with_the_reason()
    {
        var drop = await DropLockerAsync();
        var held = await FreeItemAsync(drop);
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.CourtOrder, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: held.Incident,
            Court: "199th District Court", OrderNumber: "199-80412-2026", Note: "Keep for the appeal."));
        Assert.Equal(["CourtOrder report"], await HoldsAsync(held));

        var later = await PropertyAsync();
        var entry = await EntryAsync(InvolvementOwnerTypes.Incident, held.Incident, later);
        var taken = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, held.Incident, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-2"), DropOffLocationId: drop));
        var laterItem = new Held(held.Incident, later, taken.Id, taken.TagNumber);
        Assert.Equal(["CourtOrder report"], await HoldsAsync(laterItem));

        var shown = Assert.Single((await Send(new GetEvidenceHoldsQuery(taken.Id)))!.Holds);
        Assert.Equal((hold, "199th District Court", "199-80412-2026", "Keep for the appeal.", "Commander Osei", held.Incident, false),
            (shown.HoldId!.Value, shown.Court, shown.OrderNumber, shown.Note, shown.PlacedByName, shown.OwnerId!.Value, shown.OnUnseenReport));

        // Only by the releasing order, and once.
        Assert.Equal("evidence.hold.court", (await Assert.ThrowsAsync<DomainException>(() => Send(new LiftEvidenceHoldCommand(hold, "Released by the court.")))).Code);
        await Send(new LiftEvidenceHoldCommand(hold, "Released by the court.", "199th District Court", "199-80412-2026-R"));
        Assert.Equal("evidence.hold.lifted", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new LiftEvidenceHoldCommand(hold, "Released by the court.", "199th District Court", "199-80412-2026-R")))).Code);
        Assert.Empty(await HoldsAsync(held));
        Assert.Empty(await HoldsAsync(laterItem));

        // Kept, with its lift, for whoever may place holds.
        var lifted = Assert.Single((await Send(new GetEvidenceHoldsQuery(held.Item, IncludeLifted: true)))!.Holds);
        Assert.Equal((hold, "199-80412-2026-R", "Released by the court."), (lifted.HoldId!.Value, lifted.Lift!.Reference, lifted.Lift.Reason));
        Assert.Equal(hold, Assert.Single((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, held.Incident, true)))!.Holds).HoldId);
        AsCommander(Permissions.EvidenceHold);
        Assert.Empty((await Send(new GetEvidenceHoldsQuery(held.Item, IncludeLifted: true)))!.Holds);
        Assert.Empty((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, held.Incident, true)))!.Holds);
    }

    [Fact]
    public async Task Two_lifts_of_one_hold_at_once_keep_one()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var id = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, held.Item));
        await using var db = CreateDb();
        var hold = await db.EvidenceHolds.AsNoTracking().SingleAsync(h => h.Id == id);
        db.EvidenceHoldReleases.Add(EvidenceHoldRelease.Lift(hold, held.Tag, "Second to save.", null, null, new EvidencePerson(Commander, "Commander Osei", null), Now));
        await Send(new LiftEvidenceHoldCommand(id, "First to save."));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        await using var read = CreateDb();
        Assert.Equal("First to save.", (await read.EvidenceHoldReleases.SingleAsync()).Reason);
    }

    [Fact]
    public async Task A_hold_and_its_release_are_never_changed_or_deleted()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var id = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Other, held.Item, Note: "The insurer asked."));
        await Send(new LiftEvidenceHoldCommand(id, "The insurer is done."));

        await RefusedAsync(db => db.EvidenceHolds.Single(), (db, h) => db.Entry(h).Property(x => x.Note).CurrentValue = "Something else.");
        await RefusedAsync(db => db.EvidenceHolds.Single(), (db, h) => db.Remove(h));
        await RefusedAsync(db => db.EvidenceHoldReleases.Single(), (db, r) => db.Entry(r).Property(x => x.Reason).CurrentValue = "Something else.");
        await RefusedAsync(db => db.EvidenceHoldReleases.Single(), (db, r) => db.Remove(r));

        async Task RefusedAsync<T>(Func<AppDbContext, T> read, Action<AppDbContext, T> change)
        {
            await using var db = CreateDb();
            change(db, read(db));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task The_audit_rows_name_the_tag_and_the_reason_and_none_of_what_was_typed()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.CourtOrder, held.Item, Court: "Zebulon County Court", OrderNumber: "ZEB-1", Note: "Zebulon asked."));
        await Send(new LiftEvidenceHoldCommand(hold, "Zebulon released it.", "Zebulon County Court", "ZEB-2"));
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Other, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: held.Incident, Note: "Zebulon again."));
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Voided);
        await Send(new ReleaseDerivedHoldCommand(EvidenceHoldReleaseKind.VoidedReport, InvolvementOwnerTypes.Incident, held.Incident, "Zebulon typed it twice."));

        await using var db = CreateDb();
        var all = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        var changes = all.Where(r => r.Category == AuditCategories.Change && r.RecordType == AuditSubjects.EvidenceHold).ToList();
        Assert.Equal(4, changes.Count);
        Assert.Equal(2, changes.Count(r => (r.Message + r.Payload).Contains(held.Tag, StringComparison.Ordinal)));
        Assert.All(all, r => Assert.DoesNotContain("zeb", r.Message + r.Payload, StringComparison.OrdinalIgnoreCase));
        // Those of a report are withheld with it, whatever they name: both the hold placed on it and the release of its voiding.
        Assert.Equal(2, changes.Count(r => r.RestrictedRecordId == held.Incident));
    }

    // ---- What a reader is told (D24) ----

    private Task RestrictAsync(Guid incident) => SaveAsync(db => db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA,
        RestrictableRecordTypes.Incident, RecordRestrictions.Internal, Now)));

    private async Task SaveAsync(Action<AppDbContext> change)
    {
        await using var db = CreateDb();
        change(db);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// The order's page says nothing of a line on a report that keeps a victim's name from the reader, or on an arrest that lists such a victim (roadmap 1.27;
    /// the owner's yes of 24 December 2026). Nor does the hold: beside the order it would name the report, whose own page then says by elimination whom the
    /// pseudonym stands for.
    /// </summary>
    [Fact]
    public async Task An_order_on_a_report_that_hides_a_victim_reads_as_a_legal_hold_to_whoever_may_not_know_them()
    {
        var drop = await DropLockerAsync();
        var (hers, plain, booked) = (await FreeItemAsync(drop), await FreeItemAsync(drop), await FreeItemAsync(drop));
        AsCommander();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, hers.Incident, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(entry, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        // An arrest on her report that lists her, with an item of its own; and one on the same report that does not.
        var (listing, taken) = (await ArrestAsync(hers.Incident), await ArrestAsync(hers.Incident));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, listing, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await EntryAsync(InvolvementOwnerTypes.Arrest, listing, booked.Property);
        await EntryAsync(InvolvementOwnerTypes.Arrest, taken, plain.Property);
        foreach (var arrest in new[] { listing, taken })
            await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest);
        var (onReport, _) = await OrderAsync(CourtOrders.IncidentRecord, hers.Incident, CourtOrders.Remove);
        var (onListing, _) = await OrderAsync(CourtOrders.ArrestRecord, listing, CourtOrders.Remove);
        var (onTaken, _) = await OrderAsync(CourtOrders.ArrestRecord, taken, CourtOrders.Remove);

        async Task<EvidenceHoldDto> HoldAsync(Held held) =>
            Assert.Single((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds, h => h.Reason is EvidenceHoldReason.CourtOrder or EvidenceHoldReason.LegalHold);

        // Whoever may see her name is told which order, and the record it is on.
        AsCommander();
        Assert.Equal((EvidenceHoldReason.CourtOrder, onReport, hers.Incident), ((await HoldAsync(hers)).Reason, (await HoldAsync(hers)).CourtOrderId, (await HoldAsync(hers)).OwnerId));
        Assert.Equal((EvidenceHoldReason.CourtOrder, onListing, listing), ((await HoldAsync(booked)).Reason, (await HoldAsync(booked)).CourtOrderId, (await HoldAsync(booked)).OwnerId));

        // Whoever may not is told of a legal hold and nothing else, on the report and on the arrest that lists her.
        AsCommander(Permissions.RecordsPseudonym);
        foreach (var (held, order, record) in new[] { (hers, onReport, hers.Incident), (booked, onListing, listing) })
        {
            var hidden = await HoldAsync(held);
            Assert.Equal(EvidenceHoldReason.LegalHold, hidden.Reason);
            Assert.Equal((null, null, null, false), (hidden.CourtOrderId, hidden.OwnerType, hidden.OwnerId, hidden.OnUnseenReport));
            var said = JsonSerializer.Serialize((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds);
            Assert.DoesNotContain(order.ToString(), said, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(record.ToString(), said, StringComparison.OrdinalIgnoreCase);
        }
        // An arrest that lists nobody kept from them is taken as it is, and its order says so, whatever report it is on.
        var open = await HoldAsync(plain);
        Assert.Equal((EvidenceHoldReason.CourtOrder, onTaken, taken), (open.Reason, open.CourtOrderId, open.OwnerId));

        // Where the agency's screens show true names nothing is kept from anybody.
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off);
        AsCommander(Permissions.RecordsPseudonym);
        Assert.Equal((EvidenceHoldReason.CourtOrder, onReport), ((await HoldAsync(hers)).Reason, (await HoldAsync(hers)).CourtOrderId));
        Assert.Equal((EvidenceHoldReason.CourtOrder, onListing), ((await HoldAsync(booked)).Reason, (await HoldAsync(booked)).CourtOrderId));
    }

    /// <summary>
    /// The hold says of an order what the order's page says, by the page's own rule. Once an order took the victim out of a report, her pseudonym went with her and
    /// the report keeps nobody back, so the page hides the line from whoever may not see every victim; it hides one that names a person from whoever reads no name
    /// records, and one on a case from whoever reads no cases.
    /// </summary>
    [Fact]
    public async Task An_orders_hold_says_no_more_than_the_orders_page_shows_the_reader()
    {
        var drop = await DropLockerAsync();
        var (hers, named, cased) = (await FreeItemAsync(drop), await FreeItemAsync(drop), await FreeItemAsync(drop));
        AsCommander();
        var (takenOut, line) = await OrderAsync(CourtOrders.IncidentRecord, hers.Incident, CourtOrders.Obliterate);
        // As carrying it out leaves the order; evidence was listed on the report since, or it would have been refused.
        await using (var db = CreateDb())
        {
            var order = await db.CourtOrders.SingleAsync(o => o.Id == takenOut);
            db.Entry(order).Property(o => o.Status).CurrentValue = CourtOrders.CarriedOut;
            db.Entry(order.ScopeLines.Single(l => l.Id == line)).Property(l => l.JournalEntryId).CurrentValue = Guid.NewGuid();
            await db.SaveChangesAsync();
        }
        var (onNamed, namedLine) = await OrderAsync(CourtOrders.IncidentRecord, named.Incident, CourtOrders.Obliterate);
        var caseId = await CaseAsync(cased.Incident, CaseStatus.Closed);
        var (onCase, caseLine) = await OrderAsync(CourtOrders.CaseRecord, caseId, CourtOrders.Remove);

        foreach (var (held, order, lineId, without) in new[]
                 {
                     (hers, takenOut, line, Permissions.RecordsPseudonym), (named, onNamed, namedLine, Permissions.NameRead), (cased, onCase, caseLine, Permissions.CaseRead),
                 })
        {
            async Task<(bool Page, EvidenceHoldDto Hold)> ToldAsync() => (
                Assert.Single((await Send(new GetCourtOrderQuery(order)))!.ScopeLines, l => l.Id == lineId).Readable,
                Assert.Single((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds, h => h.Reason is EvidenceHoldReason.CourtOrder or EvidenceHoldReason.LegalHold));

            AsCommander();
            var (page, hold) = await ToldAsync();
            Assert.True(page);
            Assert.Equal((EvidenceHoldReason.CourtOrder, order, held.Incident), (hold.Reason, hold.CourtOrderId, hold.OwnerId));

            AsCommander(without);
            (page, hold) = await ToldAsync();
            Assert.False(page);
            Assert.Equal((EvidenceHoldReason.LegalHold, null, null, null, false), (hold.Reason, hold.CourtOrderId, hold.OwnerType, hold.OwnerId, hold.OnUnseenReport));
        }
    }

    [Fact]
    public async Task An_order_of_the_register_reads_as_any_legal_hold_to_whoever_may_not_open_the_register()
    {
        var drop = await DropLockerAsync();
        var (ordered, placed) = (await FreeItemAsync(drop), await FreeItemAsync(drop));
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, ordered.Incident, CourtOrders.Remove);
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: placed.Incident, Note: "Civil suit."));

        // Whoever may read the register is told which order, and the report.
        var named = Assert.Single((await Send(new GetEvidenceHoldsQuery(ordered.Item)))!.Holds);
        Assert.Equal((EvidenceHoldReason.CourtOrder, order, ordered.Incident), (named.Reason, named.CourtOrderId, named.OwnerId));

        // Anyone else is told "legal hold", word for word as for one somebody placed.
        AsCommander(Permissions.CourtOrderRead, Permissions.EvidenceHold);
        var hidden = Assert.Single((await Send(new GetEvidenceHoldsQuery(ordered.Item)))!.Holds);
        var plain = Assert.Single((await Send(new GetEvidenceHoldsQuery(placed.Item)))!.Holds);
        Assert.Equal(plain, hidden);
        Assert.Equal(EvidenceHoldReason.LegalHold, hidden.Reason);

        // Nor does its place in the list tell them apart, when another hold is placed on each.
        AsCommander();
        foreach (var item in new[] { ordered.Item, placed.Item })
            await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, item));
        AsCommander(Permissions.CourtOrderRead, Permissions.EvidenceHold);
        var both = (await Send(new GetEvidenceHoldsQuery(ordered.Item)))!.Holds;
        Assert.Equal([EvidenceHoldReason.LegalHold, EvidenceHoldReason.Prosecutor], both.Select(h => h.Reason));
        Assert.Equal((await Send(new GetEvidenceHoldsQuery(placed.Item)))!.Holds, both);

        // The report's own answer never says it, whoever asks: opening a report must not tell that an order exists.
        AsCommander();
        Assert.Empty((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, ordered.Incident)))!.Holds);
        // With holds to place but no register: still nothing of an order, and nothing to lift.
        AsCommander(Permissions.CourtOrderRead);
        Assert.Equal(hidden, Assert.Single((await Send(new GetEvidenceHoldsQuery(ordered.Item)))!.Holds, h => h.Reason == EvidenceHoldReason.LegalHold));
    }

    /// <summary>
    /// An order to destroy a record that was kept closed is found by custodians of records alone (roadmap 1.20 PR 7b-4). Where it names an ordinary report too, the hold on
    /// that one's evidence reads as any legal hold to whoever reads the register and does not find the order.
    /// </summary>
    [Fact]
    public async Task An_order_that_only_a_custodian_finds_reads_as_any_legal_hold_to_whoever_else_reads_the_register()
    {
        var drop = await DropLockerAsync();
        var (ordered, placed) = (await FreeItemAsync(drop), await FreeItemAsync(drop));
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, ordered.Incident, CourtOrders.Remove);
        await using (var db = CreateDb())
            await db.CourtOrders.Where(o => o.Id == order).ExecuteUpdateAsync(s => s.SetProperty(o => o.OfRetainedLineId, Guid.NewGuid()));
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: placed.Incident, Note: "Civil suit."));

        var named = Assert.Single((await Send(new GetEvidenceHoldsQuery(ordered.Item)))!.Holds);
        Assert.Equal((EvidenceHoldReason.CourtOrder, order, ordered.Incident), (named.Reason, named.CourtOrderId, named.OwnerId));

        AsCommander(Permissions.RestrictedSealed, Permissions.EvidenceHold);
        Assert.Equal(Assert.Single((await Send(new GetEvidenceHoldsQuery(placed.Item)))!.Holds), Assert.Single((await Send(new GetEvidenceHoldsQuery(ordered.Item)))!.Holds));
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    public async Task A_report_that_holds_an_item_through_one_the_reader_may_not_see_is_a_related_report(string hiddenType)
    {
        // The item is on a hidden report, linked to one the reader sees: naming that one would tell of the link.
        var held = await FreeItemAsync(await DropLockerAsync());
        ActAs(UserA, AgencyA); // someone else's: its author sees a restricted report
        var incident = await CreateIncidentAsync();
        var arrest = await ArrestAsync(incident);
        var (hidden, seen) = hiddenType == InvolvementOwnerTypes.Incident ? (incident, arrest) : (arrest, incident);
        await EntryAsync(hiddenType, hidden, held.Property);
        AsCommander();
        await SaveAsync(db => db.Set<RestrictedRecord>().Add(new RestrictedRecord(hidden, JurisdictionId, AgencyA, hiddenType, RecordRestrictions.Internal, Now)));
        Assert.Contains((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds, h => h.OwnerId == seen);

        AsCommander(Permissions.RestrictedInternal);
        var view = (await Send(new GetEvidenceHoldsQuery(held.Item)))!;
        Assert.NotEmpty(view.Holds);
        Assert.All(view.Holds, h => Assert.Equal((null, null, true), (h.OwnerId, h.OwnerType, h.OnUnseenReport)));
        Assert.DoesNotContain(view.GetAuditSubjects(), s => s.RecordId == seen || s.RecordId == hidden);

        // Once a report they see lists the item too, the hold is that report's as well, and is told once.
        AsCommander();
        await EntryAsync(hiddenType == InvolvementOwnerTypes.Incident ? InvolvementOwnerTypes.Arrest : InvolvementOwnerTypes.Incident, seen, held.Property);
        AsCommander(Permissions.RestrictedInternal);
        Assert.Single((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds, h => h.OwnerId == seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_list_never_ties_an_item_on_hold_to_a_report_the_reader_may_not_see(bool onHold)
    {
        var drop = await DropLockerAsync();
        ActAs(UserA, AgencyA); // someone else's: its author sees a restricted report
        var secret = await CreateIncidentAsync();
        var entry = await EntryAsync(InvolvementOwnerTypes.Incident, secret, await PropertyAsync());
        AsCommander();
        var taken = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, secret, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop));
        await RestrictAsync(secret);
        async Task<bool> ListedAsync(string? ownerType, Guid? ownerId) => (await Send(new GetEvidenceItemsPageQuery(
            OwnerType: ownerType, OwnerId: ownerId, OnHold: onHold, PageSize: 100))).Items.Any(i => i.Id == taken.Id);
        Assert.True(await ListedAsync(InvolvementOwnerTypes.Incident, secret));

        AsCommander(Permissions.RestrictedInternal);
        Assert.True(await ListedAsync(null, null)); // a custodian's to see, its report not
        Assert.False(await ListedAsync(InvolvementOwnerTypes.Incident, secret));
        Assert.False(await ListedAsync(InvolvementOwnerTypes.Incident, null));
    }

    [Fact]
    public async Task A_report_the_reader_may_not_see_is_told_as_a_related_report_and_its_hold_is_not_theirs_to_lift()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        ActAs(UserA, AgencyA); // someone else's: its author sees a restricted report
        var secret = await SecondReportAsync(held);
        await SetStatusAsync<Incident>(secret, RecordStatus.Open);
        AsCommander();
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: secret, Note: "About Sgt. Vane."));
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: secret, Note: "About Sgt. Vane too."));
        await RestrictAsync(secret);

        AsCommander(Permissions.RestrictedInternal);
        var view = (await Send(new GetEvidenceHoldsQuery(held.Item)))!;
        Assert.Equal([EvidenceHoldReason.LegalHold, EvidenceHoldReason.Prosecutor, EvidenceHoldReason.ReportOpen], view.Holds.Select(h => h.Reason).Order());
        Assert.All(view.Holds, h => Assert.Equal((null, null, null, null, null), (h.HoldId, h.OwnerId, h.OwnerType, h.Note, h.PlacedByName)));
        // The legal hold says no more than an order of the register would.
        Assert.Equal([EvidenceHoldReason.Prosecutor, EvidenceHoldReason.ReportOpen], view.Holds.Where(h => h.OnUnseenReport).Select(h => h.Reason).Order());
        Assert.DoesNotContain(view.GetAuditSubjects(), s => s.RecordId == secret);
        await AssertNotFoundAsync(() => Send(new LiftEvidenceHoldCommand(hold, "Not seen, so not lifted.")));
        Assert.Null(await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, secret)));
        await AssertNotFoundAsync(() => ConcludeAsync(InvolvementOwnerTypes.Incident, secret));
        // It still holds the item: the list's filter decides past what the reader may see.
        Assert.Contains((await Send(new GetEvidenceItemsPageQuery(OnHold: true))).Items, i => i.Id == held.Item);

        AsCommander();
        Assert.Contains((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds, h => h.HoldId == hold && h.OwnerId == secret && h.Note == "About Sgt. Vane.");
        await Send(new LiftEvidenceHoldCommand(hold, "The prosecutor is done."));

        // Lifted, it is no hold in force: whoever may not see its report is not told of it as one.
        AsCommander(Permissions.RestrictedInternal);
        var later = (await Send(new GetEvidenceHoldsQuery(held.Item, IncludeLifted: true)))!.Holds;
        Assert.Equal([EvidenceHoldReason.LegalHold, EvidenceHoldReason.ReportOpen], later.Select(h => h.Reason).Order());
        Assert.All(later, h => Assert.Null(h.Lift));
    }

    [Fact]
    public async Task An_arrest_or_a_citation_keeps_its_incident_while_its_prosecution_holds_the_evidence()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var elsewhere = await CreateIncidentAsync(); // lists nothing in evidence
        var (arrest, citation) = (await ArrestAsync(held.Incident), await CitationAsync(held.Incident));
        await SaveAsync(db => db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, elsewhere, arrest, Commander)));
        var before = await HoldsAsync(held);
        Assert.Equal(2, before.Length);
        await Send(new AcquireArrestLockCommand(arrest));
        await Send(new AcquireCitationLockCommand(citation));

        AsCommander(Permissions.EvidenceHold);
        foreach (var end in new Func<Task>[]
                 {
                     () => Send(new UnlinkArrestFromIncidentCommand(arrest, held.Incident)),
                     () => SaveArrestAsync(arrest, held.Incident),
                     () => Send(new SoftDeleteArrestCommand(arrest)),
                     () => Send(new UnlinkCitationFromIncidentCommand(citation, held.Incident)),
                     () => SaveCitationAsync(citation, held.Incident),
                     () => Send(new SoftDeleteCitationCommand(citation)),
                 })
            Assert.Equal(EvidenceReportGuard.Code, (await Assert.ThrowsAsync<DomainException>(end)).Code);
        Assert.Equal(before, await HoldsAsync(held));

        // Off an incident with nothing in evidence. Off this one not even once its prosecution is recorded as concluded: the days the
        // evidence is still kept count from that (PR 4b).
        await SaveArrestAsync(arrest, elsewhere);
        AsCommander();
        await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest);
        AsCommander(Permissions.EvidenceHold);
        Assert.Equal(EvidenceReportGuard.Code, (await Assert.ThrowsAsync<DomainException>(() => SaveArrestAsync(arrest, held.Incident))).Code);

        // Someone who may release a hold takes a citation off the wrong incident.
        AsCommander();
        await SaveCitationAsync(citation, held.Incident);
        Assert.Empty(await HoldsAsync(held));
        // And is on record for it, which the approver of a disposition may not be (D15).
        await using var db = CreateDb();
        var ended = Assert.Single(await db.EvidenceHoldReleases.Where(r => r.Kind == EvidenceHoldReleaseKind.LinkEnded).ToListAsync());
        Assert.Equal((held.Item, InvolvementOwnerTypes.Citation, citation, Commander, "Commander Osei"),
            (ended.EvidenceItemId!.Value, ended.OwnerType, ended.OwnerId!.Value, ended.RecordedByUserId, ended.RecordedByName));
        var row = Assert.Single(await db.AuditLogReadModels.AsNoTracking().Where(r => r.Category == AuditCategories.Change
            && r.RecordType == AuditSubjects.EvidenceHold && r.Payload!.Contains("LinkEnded")).ToListAsync());
        Assert.Equal((citation, false), (row.RestrictedRecordId!.Value, (row.Message + row.Payload).Contains(held.Tag, StringComparison.Ordinal)));
        // The report's own releases say nothing of it: it is about evidence at the link's other end.
        Assert.Empty((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Citation, citation)))!.Releases);
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Arrest, "the incident is a draft")]
    [InlineData(InvolvementOwnerTypes.Arrest, "its case is open")]
    [InlineData(InvolvementOwnerTypes.Arrest, "its case was filed")]
    [InlineData(InvolvementOwnerTypes.Citation, "the incident is a draft")]
    [InlineData(InvolvementOwnerTypes.Citation, "its case is open")]
    [InlineData(InvolvementOwnerTypes.Citation, "its case was filed")]
    public async Task An_incident_that_holds_the_evidence_of_its_arrest_or_citation_stays_linked_and_is_not_deleted(string ownerType, string because)
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var incident = await CreateIncidentAsync(open: because != "the incident is a draft"); // lists nothing itself
        var isArrest = ownerType == InvolvementOwnerTypes.Arrest;
        var report = isArrest ? await ArrestAsync(incident) : await CitationAsync(incident);
        await EntryAsync(ownerType, report, held.Property);
        await ConcludeAsync(ownerType, report);
        if (because != "the incident is a draft")
        {
            var caseId = await CaseAsync(incident, because == "its case is open" ? CaseStatus.Active : CaseStatus.Closed);
            if (because == "its case was filed")
                await FilingAsync(caseId);
            await SetStatusAsync<Incident>(incident, RecordStatus.Closed);
        }
        Func<Task> unlink = isArrest ? () => SaveArrestAsync(report, incident) : () => SaveCitationAsync(report, incident);
        if (isArrest)
            await Send(new AcquireArrestLockCommand(report));
        else
            await Send(new AcquireCitationLockCommand(report));
        var before = await HoldsAsync(held);
        Assert.Single(before);

        AsCommander(Permissions.EvidenceHold);
        Assert.Equal(EvidenceReportGuard.Code, (await Assert.ThrowsAsync<DomainException>(unlink)).Code);
        if (because == "the incident is a draft")
            Assert.Equal(EvidenceReportGuard.Code, (await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteIncidentCommand(incident)))).Code);
        Assert.Equal(before, await HoldsAsync(held));

        AsCommander();
        await unlink();
        Assert.Empty(await HoldsAsync(held));
        await using var db = CreateDb();
        var ended = Assert.Single(await db.EvidenceHoldReleases.Where(r => r.Kind == EvidenceHoldReleaseKind.LinkEnded).ToListAsync());
        Assert.Equal((held.Item, incident, Commander), (ended.EvidenceItemId!.Value, ended.OwnerId!.Value, ended.RecordedByUserId));
    }

    [Theory]
    [InlineData("an arrest unlinked")]
    [InlineData("a citation unlinked")]
    [InlineData("an arrest deleted")]
    [InlineData("a citation deleted")]
    [InlineData("the incident deleted")]
    public async Task Someone_who_may_release_a_hold_ends_a_link_that_holds_evidence_and_is_recorded(string how)
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var (source, sourceType) = (Guid.Empty, InvolvementOwnerTypes.Arrest);
        Func<Task> end;
        switch (how)
        {
            case "an arrest unlinked" or "an arrest deleted":
                source = await ArrestAsync(held.Incident);
                await Send(new AcquireArrestLockCommand(source));
                end = how == "an arrest deleted" ? () => Send(new SoftDeleteArrestCommand(source)) : () => Send(new UnlinkArrestFromIncidentCommand(source, held.Incident));
                break;
            case "a citation unlinked" or "a citation deleted":
                (source, sourceType) = (await CitationAsync(held.Incident), InvolvementOwnerTypes.Citation);
                await Send(new AcquireCitationLockCommand(source));
                end = how == "a citation deleted" ? () => Send(new SoftDeleteCitationCommand(source)) : () => Send(new UnlinkCitationFromIncidentCommand(source, held.Incident));
                break;
            default:
                (source, sourceType) = (await CreateIncidentAsync(open: false), InvolvementOwnerTypes.Incident);
                var arrest = await ArrestAsync(source);
                await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, held.Property);
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest);
                end = () => Send(new SoftDeleteIncidentCommand(source));
                break;
        }
        Assert.Single(await HoldsAsync(held));

        AsCommander();
        await end();
        Assert.Empty(await HoldsAsync(held));
        await using var db = CreateDb();
        var ended = Assert.Single(await db.EvidenceHoldReleases.Where(r => r.Kind == EvidenceHoldReleaseKind.LinkEnded).ToListAsync());
        Assert.Equal((held.Item, sourceType, source, Commander), (ended.EvidenceItemId!.Value, ended.OwnerType, ended.OwnerId!.Value, ended.RecordedByUserId));
    }

    [Fact]
    public async Task The_conclusion_recorded_last_stands_also_where_it_holds_what_a_wrong_day_let_go()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var caseId = await CaseAsync(held.Incident, CaseStatus.Closed);
        await FilingAsync(caseId, sentAt: new DateTime(2026, 12, 2, 15, 0, 0, DateTimeKind.Utc));
        await FilingAsync(caseId); // refiled on the 10th
        await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident, new DateOnly(2026, 12, 12)); // the first case's, mistyped
        Assert.Empty(await HoldsAsync(held));
        await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident, new DateOnly(2026, 12, 3));
        Assert.Equal(["ProsecutionPending report"], await HoldsAsync(held));
        await ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident, new DateOnly(2026, 12, 14));
        Assert.Empty(await HoldsAsync(held));
    }

    [Fact]
    public async Task A_citations_prosecution_does_not_conclude_before_the_citation_was_issued()
    {
        AsCommander();
        var citation = await CitationAsync();
        Assert.Equal("evidence.hold.concluded-on", (await Assert.ThrowsAsync<DomainException>(() =>
            ConcludeAsync(InvolvementOwnerTypes.Citation, citation, new DateOnly(2026, 11, 30)))).Code);
        await ConcludeAsync(InvolvementOwnerTypes.Citation, citation, new DateOnly(2026, 12, 1));
    }

    private async Task SaveArrestAsync(Guid id, Guid incidentToRemove)
    {
        await using var db = CreateDb();
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == id);
        await Send(Versioned(new SaveArrestPageCommand(id, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum, IncidentIdsToRemove: [incidentToRemove])));
    }

    private async Task SaveCitationAsync(Guid id, Guid incidentToRemove)
    {
        await using var db = CreateDb();
        var citation = await db.Citations.AsNoTracking().SingleAsync(c => c.Id == id);
        await Send(Versioned(new SaveCitationPageCommand(id, citation.DefendantNameId, citation.Description, citation.IssueDate, citation.CourtId, citation.CitationNum,
            IncidentIdsToRemove: [incidentToRemove])));
    }

    [Fact]
    public async Task Only_a_holder_of_the_permission_places_lifts_and_reads_the_particulars()
    {
        var held = await FreeItemAsync(await DropLockerAsync());
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, held.Item, Note: "Asked by the DA."));

        AsCommander(Permissions.EvidenceHold);
        var seen = Assert.Single((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds);
        Assert.Equal((EvidenceHoldReason.Prosecutor, null, null, null, null), (seen.Reason, seen.HoldId, seen.Note, seen.PlacedByName, seen.PlacedAtUtc));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LiftEvidenceHoldCommand(hold, "No longer needed.")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ConcludeAsync(InvolvementOwnerTypes.Incident, held.Incident));
        AsCommander(Permissions.EvidenceRead);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetEvidenceHoldsQuery(held.Item)));
    }
}
