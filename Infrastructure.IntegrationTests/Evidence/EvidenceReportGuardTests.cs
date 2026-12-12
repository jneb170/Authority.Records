using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentActions;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 3c, D26: while the agency holds a property item in evidence, its entry is unlinked from none of the agency's
/// reports (the one it was taken in from or any other, of any type), and no report recording it is deleted (an incident, an arrest,
/// a citation; the incident's offered actions say so too); voiding stays allowed. The refusal names no item, and decides past the
/// caller's own sight of the evidence; another agency's custody of the shared property item stops nothing; and an intake at the
/// same moment as an unlink or a delete conflicts with it (both write the property item's token), so they cannot both pass. (Allowed again once
/// the item is disposed of: PR 5a adds that case, since no item can be disposed of before it.) Each test has a database of its own.
/// </summary>
public sealed class EvidenceReportGuardTests : MasterIndexHarness, IDisposable
{
    private readonly TestCustodyKeys _keys = new();
    private readonly Dictionary<Guid, AgencyUserDto> _users = new();
    private static readonly Guid Officer = Guid.NewGuid();
    private int _serials;

    public EvidenceReportGuardTests()
    {
        _users[Officer] = new AgencyUserDto(Officer, "Officer Ortiz", null, true, [RoleNames.Officer]);
        UserNames[Officer] = "Officer Ortiz";
        UserAgencies[Officer] = AgencyA;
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

    private sealed class Directory(Dictionary<Guid, AgencyUserDto> users) : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(agencyId == AgencyA ? users.Values.ToList() : []);

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(agencyId == AgencyA && users.ContainsKey(userId));
    }

    private void AsAdmin(Guid? agency = null)
    {
        ActAs(UserA, agency ?? AgencyA);
        ActWith(null);
    }

    /// <summary>The officer, in their default role, each permission at the scope it holds it.</summary>
    private void AsOfficer(Guid? agency = null)
    {
        ActAs(Officer, agency ?? AgencyA);
        var held = RolePermissions.For(RoleNames.Officer);
        ActWith(held, held.Where(p => RolePermissions.ScopeFor(RoleNames.Officer, p) != PermissionScope.Agency)
            .ToDictionary(p => p, p => RolePermissions.ScopeFor(RoleNames.Officer, p)));
    }

    private async Task<Guid> DropLockerAsync(Guid? agency = null)
    {
        AsAdmin(agency);
        await Send(new SeedEvidenceDefaultsCommand());
        await using var db = CreateDb();
        return await db.EvidenceStorageLocations.Where(l => l.AgencyId == (agency ?? AgencyA) && l.Code == "MAIN-DROP").Select(l => l.Id).SingleAsync();
    }

    private async Task<Guid> PropertyAsync()
    {
        AsAdmin();
        return (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07",
            IsIdentifiable = true,
            SerialNumberState = PropertySerialStates.Known,
            SerialNumber = $"GRD{++_serials:D6}",
        }))).Id;
    }

    /// <summary>An entry recording <paramref name="item"/> as seized on the report; returns the entry.</summary>
    private async Task<Guid> EntryAsync(string ownerType, Guid ownerId, Guid item, Guid? agency = null)
    {
        AsAdmin(agency);
        var seized = await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized);
        return await Send(new LinkPropertyInvolvementCommand(ownerType, ownerId, item, seized, null));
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
        AsAdmin();
        var citation = new Citation(JurisdictionId, AgencyA, "Guard test citation", new DateTime(2026, 12, 1, 9, 0, 0), NextIncidentNumber("CT-"));
        await using var db = CreateDb();
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    /// <summary>The officer takes the entry's item into evidence from the report.</summary>
    private async Task<EvidenceTakenIn> TakeInAsync(string ownerType, Guid ownerId, Guid entry, Guid dropLocker)
    {
        AsOfficer();
        return await Send(new TakeEvidenceInCommand(ownerType, ownerId, entry, EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence,
            new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: dropLocker));
    }

    private static void AssertHeld(DomainException refusal, string tag)
    {
        Assert.Equal(EvidenceReportGuard.Code, refusal.Code);
        Assert.DoesNotContain(tag, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_held_items_entry_is_unlinked_from_none_of_the_agencys_reports()
    {
        var dropLocker = await DropLockerAsync();
        var item = await PropertyAsync();
        AsAdmin();
        var incident = await CreateIncidentAsync();
        var fromIncident = await EntryAsync(InvolvementOwnerTypes.Incident, incident, item);
        var arrest = await ArrestAsync();
        var fromArrest = await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, item);
        var citation = await CitationAsync();
        var fromCitation = await EntryAsync(InvolvementOwnerTypes.Citation, citation, item);
        // Another item on the same incident, not held.
        var other = await EntryAsync(InvolvementOwnerTypes.Incident, incident, await PropertyAsync());

        var taken = await TakeInAsync(InvolvementOwnerTypes.Incident, incident, fromIncident, dropLocker);

        // From the report it was taken in from, and from every other report recording it, whatever its type (D11: each holds it),
        // by the administrator, who holds no evidence permission of custody, or by the officer whose evidence.read is their own.
        AsAdmin();
        foreach (var entry in new[] { fromIncident, fromArrest, fromCitation })
            AssertHeld(await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, entry))), taken.TagNumber);
        AsOfficer();
        AssertHeld(await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, fromArrest))),
            taken.TagNumber);
        // A user who sees no evidence at all is refused the same, with nothing of the item in the refusal.
        ActAs(UserA, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer).Where(p => !p.StartsWith("evidence.", StringComparison.Ordinal)).ToHashSet());
        AssertHeld(await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, fromCitation))),
            taken.TagNumber);

        // An item not held unlinks as before.
        AsAdmin();
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, other));

        await using var db = CreateDb();
        Assert.Equal(3, await db.PropertyInvolvements.CountAsync(p => p.PropertyItemId == item));
        Assert.Equal(0, await db.PropertyInvolvements.CountAsync(p => p.Id == other));
    }

    [Fact]
    public async Task Another_agencys_custody_of_the_shared_item_stops_nothing_of_this_agencys_reports()
    {
        await DropLockerAsync();
        var dropB = await DropLockerAsync(AgencyB);
        var item = await PropertyAsync();
        AsAdmin();
        var mine = await CreateIncidentAsync(open: false);
        var myEntry = await EntryAsync(InvolvementOwnerTypes.Incident, mine, item);

        // Agency B takes the same property item into its evidence from its own report.
        AsAdmin(AgencyB);
        var theirs = await CreateIncidentAsync();
        var theirEntry = await EntryAsync(InvolvementOwnerTypes.Incident, theirs, item, AgencyB);
        ActAs(Guid.NewGuid(), AgencyB);
        ActWith(RolePermissions.For(RoleNames.Investigator));
        await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, theirs, theirEntry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1), DropOffLocationId: dropB));

        // Agency A holds nothing of it: its entry unlinks, and its draft deletes.
        AsAdmin();
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, myEntry));
        await Send(new SoftDeleteIncidentCommand(mine));
        await using var db = CreateDb();
        Assert.True(await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == mine).Select(i => i.IsDeleted).SingleAsync());
    }

    [Fact]
    public async Task An_intake_at_the_same_moment_as_an_unlink_or_a_delete_conflicts_with_it()
    {
        var dropLocker = await DropLockerAsync();

        // An unlink whose guard passed before the intake (nothing held yet) is refused at its save: both wrote the property item's
        // concurrency token, and the intake saved first.
        AsAdmin();
        var incident = await CreateIncidentAsync();
        var property = await PropertyAsync();
        var entry = await EntryAsync(InvolvementOwnerTypes.Incident, incident, property);
        AsAdmin();
        await using (var unlinking = CreateDb())
        {
            var read = await unlinking.PropertyInvolvements.SingleAsync(p => p.Id == entry);
            await EvidenceReportGuard.EnsureEntryMayBeUnlinkedAsync(unlinking, AgencyA, property, CancellationToken.None);
            await TakeInAsync(InvolvementOwnerTypes.Incident, incident, entry, dropLocker);
            AsAdmin();
            read.Unlink(UserA);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => unlinking.SaveChangesAsync());
        }

        // The delete of a draft whose guard passed before the intake of an item it records, from another report, is refused at
        // its save too: the guard and the intake both wrote the item's token.
        AsAdmin();
        var draft = await CreateIncidentAsync(open: false);
        var item = await PropertyAsync();
        await EntryAsync(InvolvementOwnerTypes.Incident, draft, item);
        var other = await CreateIncidentAsync();
        var otherEntry = await EntryAsync(InvolvementOwnerTypes.Incident, other, item);
        AsAdmin();
        await using (var deleting = CreateDb())
        {
            var report = await deleting.Incidents.SingleAsync(i => i.Id == draft);
            await EvidenceReportGuard.EnsureReportMayBeDeletedAsync(deleting, AgencyA, InvolvementOwnerTypes.Incident, draft, CancellationToken.None);
            await TakeInAsync(InvolvementOwnerTypes.Incident, other, otherEntry, dropLocker);
            AsAdmin();
            report.Delete(new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA), TimeSpan.FromMinutes(15));
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => deleting.SaveChangesAsync());
        }
        await using var check = CreateDb();
        Assert.False(await check.Incidents.IgnoreQueryFilters().Where(i => i.Id == draft).Select(i => i.IsDeleted).SingleAsync());
        Assert.Equal(1, await check.PropertyInvolvements.CountAsync(p => p.Id == entry));
    }

    [Fact]
    public async Task A_report_recording_a_held_item_is_not_deleted_and_is_still_voided()
    {
        var dropLocker = await DropLockerAsync();

        // A draft incident, a draft arrest and a citation, each recording an item taken in from it.
        AsAdmin();
        var draft = await CreateIncidentAsync(open: false);
        var incidentItem = await TakeInAsync(InvolvementOwnerTypes.Incident, draft,
            await EntryAsync(InvolvementOwnerTypes.Incident, draft, await PropertyAsync()), dropLocker);
        var arrest = await ArrestAsync();
        var arrestItem = await TakeInAsync(InvolvementOwnerTypes.Arrest, arrest,
            await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, await PropertyAsync()), dropLocker);
        var citation = await CitationAsync();
        var citationItem = await TakeInAsync(InvolvementOwnerTypes.Citation, citation,
            await EntryAsync(InvolvementOwnerTypes.Citation, citation, await PropertyAsync()), dropLocker);
        // A draft recording an item another report took in: the item is on it, so it holds the item too (D11).
        var second = await CreateIncidentAsync(open: false);
        Guid held;
        await using (var db = CreateDb())
            held = (await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == incidentItem.Id)).PropertyItemId;
        await EntryAsync(InvolvementOwnerTypes.Incident, second, held);

        AsAdmin();
        AssertHeld(await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteIncidentCommand(draft))), incidentItem.TagNumber);
        AssertHeld(await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteIncidentCommand(second))), incidentItem.TagNumber);
        AssertHeld(await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteArrestCommand(arrest))), arrestItem.TagNumber);
        AssertHeld(await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteCitationCommand(citation))), citationItem.TagNumber);
        // The incident's offered actions say so, before anyone tries.
        var delete = (await Send(new GetIncidentActionsQuery(draft)))!.Delete;
        Assert.Equal((false, EvidenceReportGuard.Code), (delete.Allowed, delete.Code));

        // A draft recording nothing held deletes as before.
        var plain = await CreateIncidentAsync(open: false);
        await EntryAsync(InvolvementOwnerTypes.Incident, plain, await PropertyAsync());
        AsAdmin();
        await Send(new SoftDeleteIncidentCommand(plain));

        // Voiding stays allowed: the report and its evidence are kept (PR 4 holds the item through it).
        var open = await CreateIncidentAsync();
        var openItem = await TakeInAsync(InvolvementOwnerTypes.Incident, open,
            await EntryAsync(InvolvementOwnerTypes.Incident, open, await PropertyAsync()), dropLocker);
        AsAdmin();
        await Send(new VoidIncidentCommand(open, "Opened for the wrong call"));

        await using var check = CreateDb();
        Assert.Equal(RecordStatus.Voided, await check.Incidents.Where(i => i.Id == open).Select(i => i.Status).SingleAsync());
        Assert.False(await check.Incidents.IgnoreQueryFilters().Where(i => i.Id == draft).Select(i => i.IsDeleted).SingleAsync());
        Assert.False(await check.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrest).Select(a => a.IsDeleted).SingleAsync());
        Assert.False(await check.Citations.IgnoreQueryFilters().Where(c => c.Id == citation).Select(c => c.IsDeleted).SingleAsync());
        Assert.Equal(EvidenceStatus.Submitted, (await check.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == openItem.Id)).Status);
    }
}
