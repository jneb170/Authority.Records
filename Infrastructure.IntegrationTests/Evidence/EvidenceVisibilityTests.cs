using Infrastructure.IntegrationTests.Organization;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 3c (D23, D24): which evidence items a user sees, through the real pipeline, roles, organisation and query
/// filters on SQLite. <c>evidence.read</c>'s scope: own (what they submitted, hold, or must receive or confirm), assigned (and what
/// was taken in from a report whose case is theirs), unit and division (and what their units own, or no unit owns, once the agency
/// organises access by unit), agency; a restricted or sealed report's item seen by a custodian within their scope without the
/// report, and by a user who qualifies for the report with it; another agency's item never seen by any route, count or tag, nor
/// its being held learnt from taking the shared property item in. Every read (by id, chain, list and its count, tag, "my
/// evidence") and every command's lookup must agree. Each test has a database of its own.
/// </summary>
public sealed class EvidenceVisibilityTests : OrganizationHarness, IDisposable
{
    private readonly TestCustodyKeys _keys = new();
    private readonly Guid _tech = Guid.NewGuid();
    private readonly Guid _tech2 = Guid.NewGuid();
    private readonly Guid _techB = Guid.NewGuid();
    private readonly Guid _commander = Guid.NewGuid();
    private int _serials;

    public EvidenceVisibilityTests()
    {
        Directory.Add(_tech, AgencyA, "Tess Tech", RoleNames.EvidenceTechnician);
        Directory.Add(_tech2, AgencyA, "Theo Tech", RoleNames.EvidenceTechnician);
        Directory.Add(_techB, AgencyB, "Tara Tech", RoleNames.EvidenceTechnician);
        Directory.Add(_commander, AgencyA, "Cora Command", RoleNames.Command);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_keys.Ring);
        services.AddSingleton<ICaseAssigneeDirectory>(new NoCaseAssignees()); // the property item command asks it
        services.AddScoped<IUserRecordAccess>(sp => new DirectoryRecordAccess(Directory, sp.GetRequiredService<IAgencyRolePermissions>()));
        // The officers' agency, for the access list's check that it names the agency's own users.
        services.AddScoped<IUserLookupService>(_ => new Infrastructure.IntegrationTests.TestInfrastructure.TestUserNames(
            new Dictionary<Guid, string>(), new Dictionary<Guid, Guid> { [OfficerA] = AgencyA, [OfficerA2] = AgencyA, [OfficerA3] = AgencyA }));
    }

    void IDisposable.Dispose()
    {
        Dispose();
        _keys.Dispose();
    }

    private sealed class NoCaseAssignees : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);

        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>Another user's access as their directory roles give it, for a decision about a person an act names.</summary>
    private sealed class DirectoryRecordAccess(FakeUserDirectory directory, IAgencyRolePermissions roles) : IUserRecordAccess
    {
        public async Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default)
        {
            var user = (await directory.GetAgencyUsersAsync(agencyId, cancellationToken)).FirstOrDefault(u => u.UserId == userId);
            if (user is null || !user.IsActive)
                return RecordAccess.For(agencyId, userId, static _ => false);
            bool InRole(string role) => user.Roles.Contains(role, StringComparer.Ordinal);
            return RecordAccess.For(agencyId, userId, p => roles.IsGranted(agencyId, userId, p, InRole), null,
                p => roles.ScopeOf(agencyId, userId, p, InRole));
        }
    }

    // ---- Arrangement ----

    /// <summary>The evidence defaults and property roles of agency A (and B), and the agency's drop locker.</summary>
    private async Task<Guid> SeedAsync(Guid? agency = null)
    {
        if (agency == AgencyB)
            ActAs(AdminB, AgencyB, RoleNames.Admin);
        else
            AsAdminA();
        await Send(new SeedEvidenceDefaultsCommand());
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.PropertyInvolvementRole));
        await using var db = CreateDb();
        var id = await db.EvidenceStorageLocations.IgnoreQueryFilters()
            .Where(l => l.AgencyId == (agency ?? AgencyA) && l.Code == "MAIN-DROP").Select(l => l.Id).SingleAsync();
        AsAdminA();
        return id;
    }

    /// <summary>The Officer role as the agency stores it: its defaults, <c>evidence.read</c> at <paramref name="scope"/>.</summary>
    private Task OfficersReadEvidenceAtAsync(PermissionScope scope) =>
        SetRolePermissionsAsync(AgencyA, RoleNames.Officer, RolePermissions.For(RoleNames.Officer)
            .Select(p => p == Permissions.EvidenceRead ? PermissionScopes.Grant(p, scope) : p).ToList());

    /// <summary>The Supervisor role as its default: juvenile and sensitive records, never internal or sealed ones.</summary>
    private Task SupervisorsAsByDefaultAsync() =>
        SetRolePermissionsAsync(AgencyA, RoleNames.Supervisor, RolePermissions.For(RoleNames.Supervisor).ToList());

    /// <summary>A new property item, and an incident of <paramref name="by"/> (its author) that records it as seized.</summary>
    private async Task<(Guid Incident, Guid Entry, Guid Item)> ReportAsync(Guid by, string role, Guid? agency = null, Guid? sharedItem = null)
    {
        ActAs(by, agency ?? AgencyA, role);
        var incident = (await CreateIncidentAsync()).Id;
        if (agency == AgencyB)
            ActAs(AdminB, AgencyB, RoleNames.Admin);
        else
            AsAdminA();
        var item = sharedItem ?? (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07",
            IsIdentifiable = true,
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = $"VIS{++_serials:D6}",
            Description = "Black backpack",
        }))).Id;
        Guid seized;
        await using (var db = CreateDb())
            seized = await db.PicklistItems.IgnoreQueryFilters().Where(p => p.AgencyId == (agency ?? AgencyA)
                && p.PicklistType == PicklistTypes.PropertyInvolvementRole && p.Value == NibrsCodes.LossSeized).Select(p => p.Id).SingleAsync();
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, seized, null));
        AsAdminA();
        return (incident, entry, item);
    }

    /// <summary>An item <paramref name="by"/> takes in from their report into the drop locker.</summary>
    private async Task<EvidenceTakenIn> TakeInAsync(Guid by, string role, Guid dropLocker, Guid? agency = null, Guid? sharedItem = null,
        string category = EvidenceCategories.GeneralEvidence, Guid? witness = null)
    {
        var (incident, entry, _) = await ReportAsync(by, role, agency, sharedItem);
        ActAs(by, agency ?? AgencyA, role);
        var taken = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, entry, EvidenceCustodyReason.Evidence, category,
            new EvidenceValuesInput(1, "PaperBag", "S-1", category == EvidenceCategories.Currency ? 25m : null),
            DropOffLocationId: dropLocker, WitnessUserId: witness));
        AsAdminA();
        return taken;
    }

    private async Task RestrictAsync(Guid incident, RecordRestrictions restriction)
    {
        await using var db = CreateDb();
        db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, restriction,
            new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));
        await db.SaveChangesAsync();
    }

    private async Task<EvidenceItem> ItemAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.EvidenceItems.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == id);
    }

    /// <summary>
    /// The items of <paramref name="items"/> the actor sees, and the report each view names: by id, which the chain, the list and
    /// its count, and the tag search must agree with.
    /// </summary>
    private async Task<Dictionary<Guid, Guid?>> SeenAsync(params EvidenceTakenIn[] items)
    {
        var seen = new Dictionary<Guid, Guid?>();
        foreach (var item in items)
            if (await Send(new GetEvidenceItemQuery(item.Id)) is { } view)
                seen[item.Id] = view.OwnerId;
        var ids = items.Select(i => i.Id).ToHashSet();
        var page = await Send(new GetEvidenceItemsPageQuery(PageSize: 100));
        var listed = page.Items.Where(i => ids.Contains(i.Id)).ToList();
        Assert.Equal(seen.Keys.Order(), listed.Select(i => i.Id).Order());
        Assert.Equal(page.Items.Count, page.TotalCount);
        Assert.All(listed, i => Assert.Equal(seen[i.Id], i.OwnerId));
        foreach (var item in items)
        {
            Assert.Equal(seen.ContainsKey(item.Id), await Send(new GetEvidenceChainQuery(item.Id)) is not null);
            Assert.Equal(seen.ContainsKey(item.Id) ? [item.Id] : [], (await Send(new FindEvidenceByTagQuery(item.TagNumber))).Select(i => i.Id));
        }
        return seen;
    }

    // ---- Scopes ----

    [Fact]
    public async Task Each_scope_of_evidence_read_sees_what_it_covers_by_every_route()
    {
        var dropLocker = await SeedAsync();
        await OfficersReadEvidenceAtAsync(PermissionScope.Agency);
        await SupervisorsAsByDefaultAsync();
        // Patrol holds North and South; Investigations holds Vice. Officer A works North, A2 South, A3 Vice; the supervisor no unit.
        var patrol = await CreateUnitAsync("Patrol", kind: Modules.Records.Domain.Entities.Organization.OrgUnitKind.Division);
        var north = await CreateUnitAsync("North", patrol);
        var south = await CreateUnitAsync("South", patrol);
        var investigations = await CreateUnitAsync("Investigations", kind: Modules.Records.Domain.Entities.Organization.OrgUnitKind.Division);
        var vice = await CreateUnitAsync("Vice", investigations);
        await AssignAsync(OfficerA, north, Today.AddDays(-30));
        await AssignAsync(OfficerA2, south, Today.AddDays(-30));
        await AssignAsync(OfficerA3, vice, Today.AddDays(-30));

        var byA = await TakeInAsync(OfficerA, RoleNames.Officer, dropLocker);
        var byA2 = await TakeInAsync(OfficerA2, RoleNames.Officer, dropLocker);
        var byA3 = await TakeInAsync(OfficerA3, RoleNames.Officer, dropLocker);
        var unowned = await TakeInAsync(SupervisorA, RoleNames.Supervisor, dropLocker);
        // Taken in by A3 (Vice) from a report whose case officer A investigates: A holds its investigator grant (roadmap 1.3).
        var assigned = await TakeInAsync(OfficerA3, RoleNames.Officer, dropLocker);
        await using (var db = CreateDb())
        {
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Incident,
                (await ItemAsync(assigned.Id)).OwnerId, OfficerA, RecordAccessReason.Investigator, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.Equal((north, south, vice, (Guid?)null),
            ((await ItemAsync(byA.Id)).OwningUnitId!.Value, (await ItemAsync(byA2.Id)).OwningUnitId!.Value, (await ItemAsync(byA3.Id)).OwningUnitId!.Value,
             (await ItemAsync(unowned.Id)).OwningUnitId));

        EvidenceTakenIn[] all = [byA, byA2, byA3, unowned, assigned];
        async Task<Guid[]> SeenByAAsync(PermissionScope scope)
        {
            await OfficersReadEvidenceAtAsync(scope);
            ActAs(OfficerA, AgencyA, RoleNames.Officer);
            var seen = (await SeenAsync(all)).Keys.Order().ToArray();
            AsAdminA();
            return seen;
        }

        // While the agency does not organise access by unit, unit and division reach as far as agency (D8).
        Assert.Equal(all.Select(i => i.Id).Order(), await SeenByAAsync(PermissionScope.Unit));

        AsAdminA();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
        var expected = new Dictionary<PermissionScope, EvidenceTakenIn[]>
        {
            [PermissionScope.Own] = [byA],
            [PermissionScope.Assigned] = [byA, assigned],
            [PermissionScope.Unit] = [byA, assigned, unowned],
            [PermissionScope.Division] = [byA, byA2, assigned, unowned],
            [PermissionScope.Agency] = all,
        };
        foreach (var (scope, items) in expected)
            Assert.Equal(items.Select(i => i.Id).Order(), await SeenByAAsync(scope));

        // At their own scope, a command naming another's item reads it as one that does not exist, alone or in a batch.
        await OfficersReadEvidenceAtAsync(PermissionScope.Own);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal(EvidenceItemRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateEvidenceNotesCommand(byA2.Id, "Not mine", byA2.Version)))).Message);
        var batch = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.HandedOver,
            ItemIds: [byA2.Id], Tags: [byA3.TagNumber, "EV-1999-999999"], UserId: OfficerA2)));
        Assert.Equal([(byA2.Id.ToString(), EvidenceItemRules.NotFoundCode), (byA3.TagNumber, EvidenceItemRules.NotFoundCode),
                ("EV-1999-999999", EvidenceItemRules.NotFoundCode)],
            batch.Refusals.Select(r => (r.Item, r.Code)));
        Assert.Single(batch.Refusals.Select(r => r.Message).Distinct());
        // Its access row names none of them: the refusal told the officer nothing of their state.
        Assert.Empty(batch.GetAuditSubjects());
    }

    [Fact]
    public async Task Own_covers_what_an_officer_submitted_holds_or_must_receive_or_witness_and_no_more()
    {
        var dropLocker = await SeedAsync();
        await OfficersReadEvidenceAtAsync(PermissionScope.Own);
        // Officer A2 submits cash with A as the witness: A sees it while it waits on them, and not once they have confirmed.
        var cash = await TakeInAsync(OfficerA2, RoleNames.Officer, dropLocker, category: EvidenceCategories.Currency, witness: OfficerA);
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal([cash.Id], (await SeenAsync(cash)).Keys);
        Assert.Equal(cash.Id, Assert.Single((await Send(new GetMyEvidenceQuery())).ToWitness).Id);
        await Send(new ConfirmEvidenceActCommand(cash.Id, cash.EventId));
        Assert.Empty(await SeenAsync(cash));

        // Accepted, then checked out to A: A sees it on its way to them and while they hold it; checked back in, no more.
        Guid shelf;
        await using (var db = CreateDb())
            shelf = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == "MAIN-CASH").Select(l => l.Id).SingleAsync();
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Accepted, ItemIds: [cash.Id], LocationId: shelf, SealIntact: true));
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, ItemIds: [cash.Id], UserId: OfficerA, PurposeCode: "Court",
            DueOn: new DateOnly(2099, 1, 15)));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal([cash.Id], (await SeenAsync(cash)).Keys);
        var waiting = (await ItemAsync(cash.Id)).PendingHandOffEventId!.Value;
        await Send(new ConfirmEvidenceActCommand(cash.Id, waiting));
        Assert.Equal((Guid?)OfficerA, (await ItemAsync(cash.Id)).HolderUserId);
        Assert.Equal([cash.Id], (await SeenAsync(cash)).Keys);
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedIn, ItemIds: [cash.Id], LocationId: shelf, SealIntact: true));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Empty(await SeenAsync(cash));
        // The submitter, A2, still sees what they submitted.
        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        Assert.Equal([cash.Id], (await SeenAsync(cash)).Keys);
    }

    [Fact]
    public async Task A_hand_off_to_someone_who_no_longer_sees_the_item_is_withdrawn_by_its_giver()
    {
        var dropLocker = await SeedAsync();
        await OfficersReadEvidenceAtAsync(PermissionScope.Own);
        var item = await TakeInAsync(OfficerA2, RoleNames.Officer, dropLocker);
        Guid shelf;
        await using (var db = CreateDb())
            shelf = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == "MAIN-GEN").Select(l => l.Id).SingleAsync();
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Accepted, ItemIds: [item.Id], LocationId: shelf, SealIntact: true));
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, ItemIds: [item.Id], UserId: OfficerA, PurposeCode: "Court",
            DueOn: new DateOnly(2099, 1, 15)));

        // The report is restricted while the checkout waits on officer A, who neither qualifies for it nor holds custody (D24): the
        // item is no longer theirs to see, so their receipt reads as an unknown item, and the item does not stay with no one to
        // take it: the technician who gave it withdraws it, back to where it was.
        await RestrictAsync((await ItemAsync(item.Id)).OwnerId, RecordRestrictions.Sensitive);
        var waiting = (await ItemAsync(item.Id)).PendingHandOffEventId!.Value;
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Empty(await SeenAsync(item));
        Assert.Equal(EvidenceItemRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ConfirmEvidenceActCommand(item.Id, waiting)))).Message);
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Withdrawn, ItemIds: [item.Id]));
        var after = await ItemAsync(item.Id);
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)shelf, (Guid?)null), (after.Status, after.LocationId, after.PendingReceiverUserId));
    }

    [Fact]
    public async Task A_hand_off_between_officers_who_lose_sight_of_the_item_waits_until_one_is_given_the_report()
    {
        var dropLocker = await SeedAsync();
        await OfficersReadEvidenceAtAsync(PermissionScope.Own);
        await SupervisorsAsByDefaultAsync();
        // Officer A2 wrote the report and took the item in; the technician accepts it and checks it out to officer A, who
        // receives it and hands it over to officer A3.
        var item = await TakeInAsync(OfficerA2, RoleNames.Officer, dropLocker);
        Guid shelf;
        await using (var db = CreateDb())
            shelf = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == "MAIN-GEN").Select(l => l.Id).SingleAsync();
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Accepted, ItemIds: [item.Id], LocationId: shelf, SealIntact: true));
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, ItemIds: [item.Id], UserId: OfficerA, PurposeCode: "Court",
            DueOn: new DateOnly(2099, 1, 15)));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await Send(new ConfirmEvidenceActCommand(item.Id, (await ItemAsync(item.Id)).PendingHandOffEventId!.Value));
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.HandedOver, ItemIds: [item.Id], UserId: OfficerA3));

        // The supervisor marks the report Sensitive. Neither officer qualifies for it nor holds custody (D24), so neither sees the
        // item: the giver cannot withdraw it, nor the receiver receive it; the technician, who sees it, did not give it.
        var report = (await ItemAsync(item.Id)).OwnerId;
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new Modules.Records.Application.Restrictions.RestrictRecordCommand(RestrictableRecordTypes.Incident, report,
            Modules.Records.Application.Restrictions.RestrictionCategories.Sensitive, "Officer-involved"));
        var waiting = (await ItemAsync(item.Id)).PendingHandOffEventId!.Value;
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal(EvidenceItemRules.NotFoundCode, Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Withdrawn, ItemIds: [item.Id])))).Refusals).Code);
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        Assert.Equal(EvidenceItemRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ConfirmEvidenceActCommand(item.Id, waiting)))).Message);
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        Assert.Equal("evidence.withdraw.giver", Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Withdrawn, ItemIds: [item.Id])))).Refusals).Code);

        // The supervisor puts the receiver on the report's access list: they now qualify, see the item and receive it.
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Send(new Modules.Records.Application.Restrictions.SetRecordAccessListCommand(RestrictableRecordTypes.Incident, report, [OfficerA3], []));
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        await Send(new ConfirmEvidenceActCommand(item.Id, waiting));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)OfficerA3), ((await ItemAsync(item.Id)).Status, (await ItemAsync(item.Id)).HolderUserId));
    }

    // ---- Restricted and sealed reports ----

    [Fact]
    public async Task A_restricted_reports_item_is_seen_by_a_custodian_without_the_report_and_by_one_who_qualifies_with_it_and_a_sealed_ones_by_its_tag()
    {
        var dropLocker = await SeedAsync();
        await OfficersReadEvidenceAtAsync(PermissionScope.Agency);
        await SupervisorsAsByDefaultAsync();
        // A sensitive report officer A wrote, and a sealed one officer A2 wrote, each with an item its author took in.
        var sensitive = await TakeInAsync(OfficerA, RoleNames.Officer, dropLocker);
        var sealedItem = await TakeInAsync(OfficerA2, RoleNames.Officer, dropLocker);
        var plain = await TakeInAsync(OfficerA3, RoleNames.Officer, dropLocker);
        var sensitiveReport = (await ItemAsync(sensitive.Id)).OwnerId;
        var sealedReport = (await ItemAsync(sealedItem.Id)).OwnerId;
        await RestrictAsync(sensitiveReport, RecordRestrictions.Sensitive);
        await RestrictAsync(sealedReport, RecordRestrictions.Sealed);
        EvidenceTakenIn[] all = [sensitive, sealedItem, plain];

        // A custodian sees the sensitive report's item within their scope and not the report: no type, id or description of it. Of the sealed
        // one's they are told the tag and the shelf (the owner's ruling of 23 December 2026), by every route that tells of it.
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        Assert.Equal(new Dictionary<Guid, Guid?> { [sensitive.Id] = null, [plain.Id] = (await ItemAsync(plain.Id)).OwnerId }, await SeenAsync(sensitive, plain));
        var view = (await Send(new GetEvidenceItemQuery(sensitive.Id)))!;
        Assert.Equal((false, (string?)null, (int?)null, (string?)null), (view.TagOnly, view.OwnerType, view.ReportItemNumber, view.IntakeCopy!.Description));
        Assert.Equal(EvidenceItemDto.OfTagOnly(await ItemAsync(sealedItem.Id)), await Send(new GetEvidenceItemQuery(sealedItem.Id)));
        Assert.Null(await Send(new GetEvidenceChainQuery(sealedItem.Id)));
        Assert.True(Assert.Single(await Send(new FindEvidenceByTagQuery(sealedItem.TagNumber))).TagOnly);
        var page = await Send(new GetEvidenceItemsPageQuery(PageSize: 100));
        Assert.Equal((3, sealedItem.Id), (page.TotalCount, Assert.Single(page.Items, i => i.TagOnly).Id));

        // The supervisor qualifies for the sensitive report (restricted.sensitive), so sees its item with it; only the custodian of records
        // qualifies for a sealed one (3.3 D18), and the supervisor holds no custody, so its item is not there at all.
        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        Assert.Equal(new Dictionary<Guid, Guid?> { [sensitive.Id] = sensitiveReport, [plain.Id] = (await ItemAsync(plain.Id)).OwnerId },
            await SeenAsync(all));
        Assert.Equal(EvidenceItemRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateEvidenceNotesCommand(sealedItem.Id, "Seen?", sealedItem.Version)))).Message);

        // Command holds every category but the custodian's (juvenile, sensitive, internal), and no custody: the sealed report's item is not
        // there for them either.
        await SetRolePermissionsAsync(AgencyA, RoleNames.Command, RolePermissions.For(RoleNames.Command).ToList());
        ActAs(_commander, AgencyA, RoleNames.Command);
        Assert.Equal(new Dictionary<Guid, Guid?> { [sensitive.Id] = sensitiveReport, [plain.Id] = (await ItemAsync(plain.Id)).OwnerId },
            await SeenAsync(all));

        // Each author took part in their report. That opens the sensitive one's item, with its report, and not the sealed one's: nobody's part
        // in a sealed record opens it (3.3 D18).
        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        Assert.Equal(new Dictionary<Guid, Guid?> { [plain.Id] = (await ItemAsync(plain.Id)).OwnerId }, await SeenAsync(all));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.Equal(new Dictionary<Guid, Guid?> { [sensitive.Id] = sensitiveReport, [plain.Id] = (await ItemAsync(plain.Id)).OwnerId },
            await SeenAsync(all));

        // The custodian of records, who reads evidence in another role, sees the sealed one's item with its report.
        ActAs(_commander, AgencyA, RoleNames.Command, RoleNames.CustodianOfRecords);
        Assert.Equal(sealedReport, (await SeenAsync(all))[sealedItem.Id]);

        // An officer who neither qualifies nor holds custody sees only the plain item, and a batch naming the others reads them as
        // unknown ones.
        ActAs(OfficerA3, AgencyA, RoleNames.Officer);
        Assert.Equal([plain.Id], (await SeenAsync(all)).Keys);
        var batch = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.HandedOver,
            Tags: [sensitive.TagNumber, sealedItem.TagNumber], UserId: OfficerA)));
        Assert.All(batch.Refusals, r => Assert.Equal(EvidenceItemRules.NotFoundCode, r.Code));

        // A custodian whose evidence.read is narrowed to their own items sees the restricted items no more than any other.
        await SetRolePermissionsAsync(AgencyA, RoleNames.EvidenceTechnician, RolePermissions.For(RoleNames.EvidenceTechnician)
            .Select(p => p == Permissions.EvidenceRead ? PermissionScopes.Grant(p, PermissionScope.Own) : p).ToList());
        ActAs(_tech2, AgencyA, RoleNames.EvidenceTechnician);
        Assert.Empty(await SeenAsync(all));
    }

    // ---- Another agency ----

    [Fact]
    public async Task Another_agency_sees_nothing_by_any_route_and_takes_the_shared_property_item_in_as_if_none_held_it()
    {
        var dropA = await SeedAsync();
        await OfficersReadEvidenceAtAsync(PermissionScope.Agency);
        var dropB = await SeedAsync(AgencyB);
        var mine = await TakeInAsync(OfficerA, RoleNames.Officer, dropA);
        var shared = (await ItemAsync(mine.Id)).PropertyItemId;

        // Agency B records the same property item (the index is the jurisdiction's) and takes it in: the refusal for an item
        // already held is the agency's own, so B learns nothing of A's custody.
        var theirs = await TakeInAsync(OfficerB, RoleNames.Officer, dropB, AgencyB, sharedItem: shared);
        Assert.Equal(shared, (await ItemAsync(theirs.Id)).PropertyItemId);

        ActAs(_techB, AgencyB, RoleNames.EvidenceTechnician);
        Assert.Null(await Send(new GetEvidenceItemQuery(mine.Id)));
        Assert.Null(await Send(new GetEvidenceChainQuery(mine.Id)));
        // The tags are each agency's own numbering, so B's item may carry the same tag: B finds its own, never A's.
        Assert.DoesNotContain(await Send(new FindEvidenceByTagQuery(mine.TagNumber)), i => i.Id == mine.Id);
        var page = await Send(new GetEvidenceItemsPageQuery(PageSize: 100));
        Assert.Equal([theirs.Id], page.Items.Select(i => i.Id));
        Assert.Equal(1, page.TotalCount);
        Assert.DoesNotContain((await Send(new GetMyEvidenceQuery())).ToAccept.Concat((await Send(new GetMyEvidenceQuery())).Holding), i => i.Id == mine.Id);
        Assert.Equal(EvidenceItemRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateEvidenceNotesCommand(mine.Id, "Theirs?", mine.Version)))).Message);
        var batch = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved,
            ItemIds: [mine.Id], LocationId: dropB)));
        Assert.Equal(EvidenceItemRules.NotFoundCode, Assert.Single(batch.Refusals).Code);

        // And agency A's technician sees none of B's.
        ActAs(_tech, AgencyA, RoleNames.EvidenceTechnician);
        Assert.Null(await Send(new GetEvidenceItemQuery(theirs.Id)));
        Assert.Equal([mine.Id], (await Send(new GetEvidenceItemsPageQuery(PageSize: 100))).Items.Select(i => i.Id));
    }
}
