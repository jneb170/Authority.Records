using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.History;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Commands.UnmergeName;

public sealed class UnmergeNameHandler : IRequestHandler<UnmergeNameCommand, UnmergeNameResult>
{
    /// <summary>The merge itself is not there (another jurisdiction's, or no such id); a name of it not found is another refusal.</summary>
    public const string MergeNotFoundMessage = "That merge was not found.";

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyWallClock _agencyClock;

    public UnmergeNameHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, ICurrentUserContext currentUser,
        IAgencyWallClock agencyClock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
        _agencyClock = agencyClock;
    }

    public async Task<UnmergeNameResult> Handle(UnmergeNameCommand request, CancellationToken cancellationToken)
    {
        await NameMergePseudonyms.EnsureNobodyIsHiddenAsync(_db, _currentUser, cancellationToken);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _modificationContext.UserId;

        var merge = await _db.NameMerges
            .Include(m => m.Entries)
            .FirstOrDefaultAsync(m => m.Id == request.MergeId && m.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new DomainException("name.merge.not-found", MergeNotFoundMessage);

        var survivor = await NameMergeLoading.LoadAsync(_db, _tenantProvider, merge.SurvivorNameId, cancellationToken);
        var retired = await NameMergeLoading.LoadAsync(_db, _tenantProvider, merge.RetiredNameId, cancellationToken);
        await _db.CopyOldDescriptionsAsync(jurisdictionId, [survivor.Id, retired.Id], cancellationToken); // 1.29: what goes back is the newest there is

        var locks = new MergeLocks(_db, _tenantProvider.GetAgencyId());
        var nameLockTimeout = await locks.TimeoutForAsync(_tenantProvider.GetAgencyId(), cancellationToken);
        var shownAgain = merge.IsUndone ? null : await NameMergeFacts.ShownAgainAsync(_db, merge, cancellationToken); // 1.29 D13
        var result = survivor.Unmerge(
            retired, merge, request.Reason, _agencyClock.Calendar, _modificationContext, nameLockTimeout, shownAgain);

        var survivorId = survivor.Id;
        var retiredId = retired.Id;
        int movedBack = 0, kept = 0;

        // Every agency's links move back, but only those the user can see are counted (roadmap 1.3, D35): their agency's
        // records of a type they can read. The names' own rows (detail rows, photos, employer rows) count, but a detail row or a
        // photo not where a report closed to the user told of it (3.3 D18), and an organization contact row only where the user
        // may see its contact and its organization (roadmap 1.13, D14).
        var view = await NameMergeLinkView.LoadAsync(_db, merge.Entries.Select(e => (e.Kind, e.ItemId, e.Detail)), cancellationToken);

        void Count(bool moved, bool seen = true)
        {
            if (!seen) return;
            if (moved) movedBack++;
            else kept++;
        }

        var arrestIds = Ids(merge, NameMergeEntryKinds.Arrest);
        foreach (var arrest in await _db.Arrests
                     .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
                     .Where(a => a.JurisdictionId == jurisdictionId && arrestIds.Contains(a.Id))
                     .ToListAsync(cancellationToken))
        {
            var moved = arrest.NameId == survivorId;
            if (moved)
            {
                var timeout = await locks.TimeoutForAsync(arrest.AgencyId, cancellationToken);
                locks.Move(arrest.AgencyId, () => arrest.MoveNameLink(survivorId, retiredId, merge.Id, null, userId, timeout));
            }
            Count(moved, view.Sees(NameMergeEntryKinds.Arrest, arrest.Id, null));
        }

        var citationIds = Ids(merge, NameMergeEntryKinds.Citation);
        foreach (var citation in await _db.Citations
                     .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
                     .Where(c => c.JurisdictionId == jurisdictionId && citationIds.Contains(c.Id))
                     .ToListAsync(cancellationToken))
        {
            var moved = citation.DefendantNameId == survivorId;
            if (moved)
            {
                var timeout = await locks.TimeoutForAsync(citation.AgencyId, cancellationToken);
                locks.Move(citation.AgencyId, () => citation.MoveDefendantLink(survivorId, retiredId, merge.Id, null, userId, timeout));
            }
            Count(moved, view.Sees(NameMergeEntryKinds.Citation, citation.Id, null));
        }

        var filingIds = Ids(merge, NameMergeEntryKinds.CaseFiling);
        foreach (var filing in await _db.CaseFilings
                     .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                     .Where(f => f.JurisdictionId == jurisdictionId && filingIds.Contains(f.Id))
                     .ToListAsync(cancellationToken))
        {
            var moved = filing.DefendantNameId == survivorId;
            if (moved)
                filing.MoveDefendantLink(survivorId, retiredId, merge.Id, null, userId);
            Count(moved, view.Sees(NameMergeEntryKinds.CaseFiling, filing.Id, null));
        }

        // Protection order parties (roadmap 1.18, D28) move back unless the order has since been corrected so the
        // party is gone or the retired name is already on it. Left out of the counts the reviewer sees.
        var orderPartyIds = Ids(merge, NameMergeEntryKinds.ProtectionOrderParty);
        if (orderPartyIds.Count > 0)
        {
            foreach (var order in await _db.ProtectionOrders
                         .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                         .Where(o => o.JurisdictionId == jurisdictionId && o.Parties.Any(p => orderPartyIds.Contains(p.Id)))
                         .ToListAsync(cancellationToken))
            {
                var party = order.Parties.FirstOrDefault(p => orderPartyIds.Contains(p.Id));
                if (party is null || party.NameId != survivorId || order.Parties.Any(p => p.NameId == retiredId))
                    continue;
                var timeout = await locks.TimeoutForAsync(order.AgencyId, cancellationToken);
                locks.Move(order.AgencyId, () => order.MoveNameLink(survivorId, retiredId, merge.Id, null, userId, timeout));
                await ProtectionOrderRules.RefreshJuvenileAfterNameMoveAsync(_db, order, party.Id, cancellationToken);
            }
        }

        // Warrant subjects (roadmap 1.16, D27) move back unless the warrant has since been corrected to another person.
        // Left out of the counts the reviewer sees.
        var warrantIds = Ids(merge, NameMergeEntryKinds.WarrantSubject);
        if (warrantIds.Count > 0)
        {
            foreach (var warrant in await _db.Warrants
                         .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                         .Where(w => w.JurisdictionId == jurisdictionId && warrantIds.Contains(w.Id))
                         .ToListAsync(cancellationToken))
            {
                if (warrant.SubjectNameId != survivorId)
                    continue;
                var timeout = await locks.TimeoutForAsync(warrant.AgencyId, cancellationToken);
                locks.Move(warrant.AgencyId, () => warrant.MoveSubject(survivorId, retiredId, merge.Id, userId, timeout));
                await WarrantRules.RefreshJuvenileAsync(_db, warrant, cancellationToken);
            }
        }

        // The people on field contacts (roadmap 1.17, D23) move back unless the contact has since been corrected so the person
        // is gone or someone else, or already names the retired name. Left out of the counts the reviewer sees. (A contact
        // disposed of since names nobody, so there is nothing on it to move: PR 6.)
        var contactLineIds = Ids(merge, NameMergeEntryKinds.FieldContactPerson);
        if (contactLineIds.Count > 0)
        {
            foreach (var contact in await _db.FieldContacts
                         .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
                         .Where(c => c.JurisdictionId == jurisdictionId && c.Persons.Any(p => contactLineIds.Contains(p.Id)))
                         .ToListAsync(cancellationToken))
            {
                if (!contact.Persons.Any(p => contactLineIds.Contains(p.Id) && p.NameId == survivorId) || contact.Names(retiredId))
                    continue;
                var timeout = await locks.TimeoutForAsync(contact.AgencyId, cancellationToken);
                locks.Move(contact.AgencyId, () => contact.MovePerson(survivorId, retiredId, merge.Id, null, userId, timeout));
            }
        }

        // Whom evidence goes back to (roadmap 1.11, D17) moves back unless the request has been changed since to someone else, or to the
        // survivor. Left out of the counts the reviewer sees.
        var dispositionIds = Ids(merge, NameMergeEntryKinds.EvidenceRecipient);
        if (dispositionIds.Count > 0)
        {
            var mergedIntoRetired = await EvidenceRecipients.MergedIntoAsync(_db, jurisdictionId, retiredId, cancellationToken);
            foreach (var disposition in await _db.EvidenceDispositionRequests.Include(r => r.TermsVersions)
                         .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                         .Where(r => r.JurisdictionId == jurisdictionId && dispositionIds.Contains(r.Id))
                         .ToListAsync(cancellationToken))
                disposition.MoveRecipientBack(survivorId, retiredId, mergedIntoRetired);
        }

        // An involvement unlinked since the merge stays as history with the survivor.
        var involvementIds = Ids(merge, NameMergeEntryKinds.Involvement);
        var involvements = await _db.NameInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(i => i.JurisdictionId == jurisdictionId && involvementIds.Contains(i.Id))
            .ToListAsync(cancellationToken);
        foreach (var involvement in involvements)
        {
            var moved = !involvement.IsDeleted && involvement.NameId == survivorId;
            if (moved)
                involvement.MoveToName(survivorId, retiredId, merge.Id, null, userId);
            Count(moved, view.Sees(NameMergeEntryKinds.Involvement, involvement.Id, null));
        }
        // An involvement no longer there at all is counted as kept, for a user who could have seen it.
        kept += involvementIds.Except(involvements.Select(i => i.Id))
            .Count(id => view.Sees(NameMergeEntryKinds.Involvement, id, null));

        // An owner unlinked since the merge, or relinked to someone else, stays as it is.
        var propertyOwnerIds = Ids(merge, NameMergeEntryKinds.PropertyOwner);
        var owned = await _db.PropertyInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(i => i.JurisdictionId == jurisdictionId && propertyOwnerIds.Contains(i.Id))
            .ToListAsync(cancellationToken);
        foreach (var involvement in owned)
        {
            var moved = !involvement.IsDeleted && involvement.OwnerNameId == survivorId;
            if (moved)
                involvement.MoveOwnerLink(survivorId, retiredId, merge.Id, null, userId);
            // Counted only when the reviewer can see it (D35), as for the people on reports above.
            Count(moved, view.Sees(NameMergeEntryKinds.PropertyOwner, involvement.Id, null));
        }
        kept += propertyOwnerIds.Except(owned.Select(i => i.Id))
            .Count(id => view.Sees(NameMergeEntryKinds.PropertyOwner, id, null));

        // The driver and owner on vehicle involvements (roadmap 1.9), as the property owners: one unlinked since the merge,
        // or relinked to someone else, stays as it is.
        var driverIds = Ids(merge, NameMergeEntryKinds.VehicleDriver);
        var vehicleOwnerIds = Ids(merge, NameMergeEntryKinds.VehicleOwner);
        var reportVehicleIds = driverIds.Concat(vehicleOwnerIds).Distinct().ToList();
        var vehicleLinked = await _db.VehicleInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(i => i.JurisdictionId == jurisdictionId && reportVehicleIds.Contains(i.Id))
            .ToListAsync(cancellationToken);
        foreach (var involvement in vehicleLinked)
        {
            if (driverIds.Contains(involvement.Id))
            {
                var moved = !involvement.IsDeleted && involvement.DriverNameId == survivorId;
                if (moved)
                    involvement.MoveDriverLink(survivorId, retiredId, merge.Id, null, userId);
                Count(moved, view.Sees(NameMergeEntryKinds.VehicleDriver, involvement.Id, null));
            }
            if (vehicleOwnerIds.Contains(involvement.Id))
            {
                var moved = !involvement.IsDeleted && involvement.OwnerNameId == survivorId;
                if (moved)
                    involvement.MoveOwnerLink(survivorId, retiredId, merge.Id, null, userId);
                Count(moved, view.Sees(NameMergeEntryKinds.VehicleOwner, involvement.Id, null));
            }
        }
        kept += driverIds.Except(vehicleLinked.Select(i => i.Id))
            .Count(id => view.Sees(NameMergeEntryKinds.VehicleDriver, id, null));
        kept += vehicleOwnerIds.Except(vehicleLinked.Select(i => i.Id))
            .Count(id => view.Sees(NameMergeEntryKinds.VehicleOwner, id, null));

        // A segment removed since the merge, relinked to someone else, or whose incident now lists
        // the retired name in the same segment, stays as it is.
        var victimIds = Ids(merge, NameMergeEntryKinds.IncidentVictim);
        var offenderIds = Ids(merge, NameMergeEntryKinds.IncidentOffender);
        var segmentIds = victimIds.Concat(offenderIds).ToHashSet();
        var nibrsIncidentIds = merge.EntriesOf(NameMergeEntryKinds.IncidentVictim)
            .Concat(merge.EntriesOf(NameMergeEntryKinds.IncidentOffender))
            .Select(e => Guid.TryParse(e.Detail, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var nibrsMovedBack = 0;
        foreach (var incident in await _db.Incidents
                     .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
                     .Where(i => i.JurisdictionId == jurisdictionId && nibrsIncidentIds.Contains(i.Id))
                     .ToListAsync(cancellationToken))
        {
            var timeout = await locks.TimeoutForAsync(incident.AgencyId, cancellationToken);
            IncidentNibrsNameLinkMove? back = null;
            locks.Move(incident.AgencyId,
                () => back = incident.MoveNibrsNameLinks(survivorId, retiredId, merge.Id, userId, timeout, segmentIds));
            if (view.Sees(NameMergeEntryKinds.IncidentVictim, null, incident.Id.ToString("D")))
                nibrsMovedBack += (back!.VictimId is null ? 0 : 1) + (back.OffenderId is null ? 0 : 1);
        }
        movedBack += nibrsMovedBack;
        var seenSegments = merge.EntriesOf(NameMergeEntryKinds.IncidentVictim)
            .Concat(merge.EntriesOf(NameMergeEntryKinds.IncidentOffender))
            .Count(view.Sees);
        kept += seenSegments - nibrsMovedBack;

        // Vehicle person links (roadmap 1.9, D5) move back unless removed since, moved to someone else, or the retired name
        // now holds that role on the vehicle again. Left out of the counts the reviewer sees, as the merge left them out.
        var vehicleLinkIds = Ids(merge, NameMergeEntryKinds.VehiclePerson);
        if (vehicleLinkIds.Count > 0)
        {
            var vehicleIds = merge.EntriesOf(NameMergeEntryKinds.VehiclePerson)
                .Select(e => Guid.TryParse(e.Detail, out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToList();
            foreach (var vehicle in await _db.Vehicles
                         .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                         .Include(v => v.PersonLinks)
                         .Where(v => v.JurisdictionId == jurisdictionId && vehicleIds.Contains(v.Id))
                         .ToListAsync(cancellationToken))
            {
                foreach (var link in vehicle.PersonLinks.Where(l => vehicleLinkIds.Contains(l.Id)).ToList())
                {
                    if (link.IsRemoved || link.NameId != survivorId
                        || (link.IsCurrent && vehicle.HasCurrentPersonLink(retiredId, link.Role, link.Id)))
                        continue;
                    vehicle.MovePersonLink(link.Id, survivorId, retiredId, merge.Id, userId);
                }
            }
        }

        var photoEntries = merge.EntriesOf(NameMergeEntryKinds.Mugshot).ToDictionary(e => e.ItemId!.Value);
        var photoIds = photoEntries.Keys.ToList();
        var photos = await _db.MugshotLinks
            .Where(l => l.JurisdictionId == jurisdictionId && photoIds.Contains(l.Id))
            .ToListAsync(cancellationToken);
        var hiddenPhotographs = await SealedMugshots.HiddenAsync(_db, photos.Select(l => l.MugshotId).ToList(), cancellationToken);
        foreach (var link in photos)
        {
            var moved = link.OwnerType == MugshotOwnerTypes.Name && link.OwnerId == survivorId;
            if (moved)
            {
                var (wasPrimary, order) = PhotoPlacement(photoEntries[link.Id].Detail);
                link.MoveToOwner(retiredId, wasPrimary, order, userId);
            }
            Count(moved, !hiddenPhotographs.Contains(link.MugshotId));
        }
        kept += photoIds.Count - photos.Count;

        // The files the merge moved go back under the references they had (roadmap 1.8, D35), every agency's, and are counted
        // nowhere, as the merge did not count them: a count could tell of another agency's files (D11), of a protected victim's
        // name's files the user may not see (D12 b) or of removed ones. One moved on since (a later merge of the survivor) stays.
        var fileEntries = merge.EntriesOf(NameMergeEntryKinds.Attachment).Where(e => e.ItemId is not null).ToList();
        if (fileEntries.Count > 0)
        {
            var fileIds = fileEntries.Select(e => e.ItemId!.Value).ToList();
            var files = await _db.Attachments
                .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                .Where(a => a.JurisdictionId == jurisdictionId && fileIds.Contains(a.Id))
                .ToListAsync(cancellationToken);
            foreach (var entry in fileEntries)
            {
                var file = files.FirstOrDefault(a => a.Id == entry.ItemId);
                var sequence = NameAttachmentSequences.OldSequence(entry.Detail);
                var moved = file is { OwnerType: AttachmentOwnerTypes.Name } && file.OwnerId == survivorId && sequence > 0;
                if (moved)
                    file!.MoveToName(retiredId, sequence, merge.Id, userId);
            }
        }

        var employerEntries = merge.EntriesOf(NameMergeEntryKinds.EmployerReference).ToList();
        var ownerIds = employerEntries
            .Select(e => Guid.TryParse(e.Detail, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        // The names the merge moved, those hidden from the reviewer included (roadmap 1.3, D15): undoing it must put every
        // row back. Nothing of those names is shown.
        var owners = await _db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility])
            .Where(n => n.JurisdictionId == jurisdictionId && ownerIds.Contains(n.Id))
            .Include(n => n.Employers)
            .ToListAsync(cancellationToken);
        foreach (var entry in employerEntries)
        {
            var owner = owners.FirstOrDefault(o => o.Employers.Any(e => e.Id == entry.ItemId));
            var row = owner?.Employers.First(e => e.Id == entry.ItemId);
            var moved = owner is { IsRetired: false } && row?.EmployerNameId == survivorId;
            if (moved)
                owner!.MoveEmployerLink(row!.Id, survivorId, retiredId, merge.Id, userId);
            Count(moved);
        }

        // Contact rows of other organizations the merge pointed at the survivor (roadmap 1.13, D14) point back at the restored
        // name, hidden organizations included as above, unless the row was changed to name someone else since, or the
        // organization now lists the restored name in that role.
        var contactEntries = merge.EntriesOf(NameMergeEntryKinds.OrganizationContactReference).ToList();
        var contactOwnerIds = contactEntries
            .Select(e => Guid.TryParse(e.Detail, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var contactOwners = contactOwnerIds.Count == 0
            ? []
            : await _db.Names
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility])
                .Where(n => n.JurisdictionId == jurisdictionId && contactOwnerIds.Contains(n.Id))
                .Include(n => n.OrganizationContacts)
                .ToListAsync(cancellationToken);
        // Counted only for organizations the reviewer may see (D19), as the merge counted the rows it left.
        var seenOwners = await NameMergeLinkView.VisibleNamesAsync(_db, contactOwnerIds, cancellationToken);
        foreach (var entry in contactEntries)
        {
            var owner = contactOwners.FirstOrDefault(o => o.OrganizationContacts.Any(c => c.Id == entry.ItemId));
            var row = owner?.OrganizationContacts.First(c => c.Id == entry.ItemId);
            var moved = owner is { IsRetired: false } && row?.ContactNameId == survivorId && owner.Id != retiredId
                        && (row.IsRemoved || !owner.HoldsContact(retiredId, row.RoleCode, row.Id));
            if (moved)
                owner!.MoveOrganizationContactLink(row!.Id, survivorId, retiredId, merge.Id, userId);
            Count(moved, Guid.TryParse(entry.Detail, out var ownerId) && seenOwners.Contains(ownerId));
        }

        // The detail rows the merge moved count only where the reviewer may see them (3.3 D18; a contact row: D14, D19), as the
        // merge's result counted them: those given back, and those that stay.
        var movedRowIds = Ids(merge, NameMergeEntryKinds.ProfileItem);
        var givenBack = NameProfileItemKinds.All.SelectMany(retired.ProfileItems).Where(i => movedRowIds.Contains(i.Id)).ToList();
        var stayed = NameProfileItemKinds.All.SelectMany(survivor.ProfileItems).Where(i => movedRowIds.Contains(i.Id)).ToList();
        var hiddenGivenBack = givenBack.Count - await NameMergeLinkView.VisibleDetailRowsAsync(_db, givenBack, cancellationToken);
        var hiddenStayed = stayed.Count - await NameMergeLinkView.VisibleDetailRowsAsync(_db, stayed, cancellationToken);

        var nowUtc = DateTime.UtcNow;
        var pairs = await _db.NameDuplicateCandidates
            .Where(c => c.JurisdictionId == jurisdictionId
                        && (c.Id == merge.DuplicateCandidateId
                            || (c.FirstNameId == survivorId && c.SecondNameId == retiredId)
                            || (c.FirstNameId == retiredId && c.SecondNameId == survivorId)))
            .ToListAsync(cancellationToken);
        foreach (var pair in pairs)
            pair.ReturnAfterUnmerge(userId, nowUtc);

        try
        {
            // A merge moves report links to the surviving record; allowed while a report waits for review (1.1).
            _db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.NameMerge);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DomainException("name.merge.concurrent",
                "One of the records changed while the merge was being undone. Reload and try again.", ex);
        }

        return new UnmergeNameResult(
            survivor.RecordNumber,
            retired.RecordNumber,
            result.FieldsRestored,
            result.FieldsKept,
            movedBack + merge.EntriesOf(NameMergeEntryKinds.ProfileItem).Count() - result.RowsKept - hiddenGivenBack,
            kept + result.RowsKept - hiddenStayed);
    }

    private static List<Guid> Ids(NameMerge merge, string kind) =>
        merge.EntriesOf(kind).Where(e => e.ItemId.HasValue).Select(e => e.ItemId!.Value).ToList();

    /// <summary>"1,3": was primary, display order 3.</summary>
    private static (bool WasPrimary, int Order) PhotoPlacement(string? detail)
    {
        var parts = (detail ?? string.Empty).Split(',');
        var wasPrimary = parts.Length > 0 && parts[0] == "1";
        var order = parts.Length > 1 && int.TryParse(parts[1], out var o) ? o : 0;
        return (wasPrimary, order);
    }
}
