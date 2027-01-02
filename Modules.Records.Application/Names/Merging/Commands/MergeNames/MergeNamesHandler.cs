using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.Names.Merging.Commands.MergeNames;

public sealed class MergeNamesHandler : IRequestHandler<MergeNamesCommand, MergeNamesResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyWallClock _agencyClock;

    public MergeNamesHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, ICurrentUserContext currentUser,
        IAgencyWallClock agencyClock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
        _agencyClock = agencyClock;
    }

    public async Task<MergeNamesResult> Handle(MergeNamesCommand request, CancellationToken cancellationToken)
    {
        await NameMergePseudonyms.EnsureNobodyIsHiddenAsync(_db, _currentUser, cancellationToken);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _modificationContext.UserId;
        var survivorId = request.SurvivorNameId;
        var retiredId = request.RetiredNameId;

        var (candidate, evidenceCodes) = await EvidenceAsync(request, jurisdictionId, cancellationToken);

        var survivor = await NameMergeLoading.LoadAsync(_db, _tenantProvider, survivorId, cancellationToken);
        var retired = await NameMergeLoading.LoadAsync(_db, _tenantProvider, retiredId, cancellationToken);
        await _db.CopyOldDescriptionsAsync(jurisdictionId, [survivorId, retiredId], cancellationToken); // 1.29: a value keeps the report it had on the retired name

        var reviewerAgencyId = _tenantProvider.GetAgencyId();
        var locks = new MergeLocks(_db, reviewerAgencyId);
        var nameLockTimeout = await locks.TimeoutForAsync(reviewerAgencyId, cancellationToken);

        var merge = survivor.Merge(retired, request.FieldsFromRetired, request.Reason, evidenceCodes, candidate?.Id,
            _agencyClock.Calendar,
            _modificationContext, nameLockTimeout);

        // Reports in every agency move: the name index is shared by the jurisdiction, and a link
        // left on the retired name would split the person's history. Deleted reports move too, so
        // a restored one points at the survivor. Each agency's links are counted for its own audit row (D35).
        var linksByAgency = new Dictionary<Guid, int>();
        void CountLink(Guid agencyId) => linksByAgency[agencyId] = linksByAgency.GetValueOrDefault(agencyId) + 1;
        // What was left on the retired name because the report already lists the survivor, for the result's count.
        var left = new List<(string Kind, Guid? ItemId, string? Detail)>();

        var arrests = await _db.Arrests
            .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
            .Where(a => a.JurisdictionId == jurisdictionId && a.NameId == retiredId)
            .ToListAsync(cancellationToken);
        foreach (var arrest in arrests)
        {
            var timeout = await locks.TimeoutForAsync(arrest.AgencyId, cancellationToken);
            locks.Move(arrest.AgencyId, () => arrest.MoveNameLink(retiredId, survivorId, merge.Id, null, userId, timeout));
            merge.Record(NameMergeEntryKinds.Arrest, arrest.Id);
            CountLink(arrest.AgencyId);
        }

        var citations = await _db.Citations
            .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
            .Where(c => c.JurisdictionId == jurisdictionId && c.DefendantNameId == retiredId)
            .ToListAsync(cancellationToken);
        foreach (var citation in citations)
        {
            var timeout = await locks.TimeoutForAsync(citation.AgencyId, cancellationToken);
            locks.Move(citation.AgencyId, () => citation.MoveDefendantLink(retiredId, survivorId, merge.Id, null, userId, timeout));
            merge.Record(NameMergeEntryKinds.Citation, citation.Id);
            CountLink(citation.AgencyId);
        }

        var filings = await _db.CaseFilings
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(f => f.JurisdictionId == jurisdictionId && f.DefendantNameId == retiredId)
            .ToListAsync(cancellationToken);
        foreach (var filing in filings)
        {
            filing.MoveDefendantLink(retiredId, survivorId, merge.Id, null, userId);
            merge.Record(NameMergeEntryKinds.CaseFiling, filing.Id);
            CountLink(filing.AgencyId);
        }

        // Protection order parties in every agency (roadmap 1.18, D28), deleted orders too, so an order never stays on a
        // merged-away name and drops off the survivor's record. Not counted in what the reviewer is told: the order may
        // be another agency's. An order that already names the survivor is left as it is and never refuses the merge,
        // because a refusal only orders could cause would tell the reviewer that the two people share one: the order
        // still shows on the survivor's record (the name section follows merges), and its own agency is advised to
        // check it ("parties-are-one-person").
        var orders = await _db.ProtectionOrders
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(o => o.JurisdictionId == jurisdictionId && o.Parties.Any(p => p.NameId == retiredId))
            .ToListAsync(cancellationToken);
        foreach (var order in orders)
        {
            var timeout = await locks.TimeoutForAsync(order.AgencyId, cancellationToken);
            if (order.Names(survivorId))
            {
                // Left alone, but an order open for editing stops the merge as a moved one would, so the outcome is the
                // same whether or not the order also names the survivor.
                locks.Move(order.AgencyId, () => order.EnsureFreeForNameMove(userId, timeout));
                continue;
            }
            var partyId = Guid.Empty;
            locks.Move(order.AgencyId, () => partyId = order.MoveNameLink(retiredId, survivorId, merge.Id, null, userId, timeout));
            merge.Record(NameMergeEntryKinds.ProtectionOrderParty, partyId, order.Id.ToString("D"));
        }

        // D24: every order now restraining the survivor (moved here, or already on it) is worked out again from the
        // survivor's date of birth as merged, which is not saved yet.
        var restrainingSurvivor = orders.Where(o => o.GetRestrainedParty().NameId == survivorId)
            .Concat(await _db.ProtectionOrders
                .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                .Where(o => o.JurisdictionId == jurisdictionId
                            && o.Parties.Any(p => p.NameId == survivorId && p.Role == ProtectionOrderPartyRole.Restrained))
                .ToListAsync(cancellationToken))
            .DistinctBy(o => o.Id)
            .ToList();
        foreach (var order in restrainingSurvivor)
            await ProtectionOrderRules.RefreshJuvenileAsync(_db, order, survivor.DateOfBirth, cancellationToken);

        // Warrant subjects in every agency (roadmap 1.16, D27), deleted and sealed warrants too, so a warrant never stays on
        // a merged-away name and drops off the survivor's record. Not counted in what the reviewer is told: the warrant
        // may be another agency's, or sealed. A warrant open for editing by another user stops the merge, unnamed.
        var warrants = await _db.Warrants
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(w => w.JurisdictionId == jurisdictionId && w.SubjectNameId == retiredId)
            .ToListAsync(cancellationToken);
        foreach (var warrant in warrants)
        {
            var timeout = await locks.TimeoutForAsync(warrant.AgencyId, cancellationToken);
            locks.Move(warrant.AgencyId, () => warrant.MoveSubject(retiredId, survivorId, merge.Id, userId, timeout));
            merge.Record(NameMergeEntryKinds.WarrantSubject, warrant.Id);
        }
        // D20: every warrant now on the survivor (moved here, or already on it) is worked out again from the survivor's
        // date of birth as merged, which is not saved yet.
        foreach (var warrant in warrants.Concat(await _db.Warrants
                     .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                     .Where(w => w.JurisdictionId == jurisdictionId && w.SubjectNameId == survivorId)
                     .ToListAsync(cancellationToken)).DistinctBy(w => w.Id))
            await WarrantRules.RefreshJuvenileForAgencyAsync(_db, warrant, survivor.DateOfBirth, cancellationToken);

        // The people on field contacts in every agency (roadmap 1.17, D23), deleted and restricted contacts too, as warrant
        // subjects above and as little counted: the contact may be another agency's, or hidden from the reviewer. One that
        // already names the survivor is left as it is, but one open for editing by another user stops the merge, unnamed,
        // whether it names them or not. Whether a moved person makes the contact Juvenile (D15) is worked out again with the save.
        var contacts = await _db.FieldContacts
            .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
            .Where(c => c.JurisdictionId == jurisdictionId && c.Persons.Any(p => p.NameId == retiredId))
            .ToListAsync(cancellationToken);
        foreach (var contact in contacts)
        {
            var timeout = await locks.TimeoutForAsync(contact.AgencyId, cancellationToken);
            Guid? line = null;
            locks.Move(contact.AgencyId, () => line = contact.MovePerson(retiredId, survivorId, merge.Id, null, userId, timeout));
            if (line is { } movedLine)
                merge.Record(NameMergeEntryKinds.FieldContactPerson, movedLine, contact.Id.ToString("D"));
        }

        // Whom evidence goes back to (roadmap 1.11, D17), on every agency's requests, open or closed, and as little counted: the request
        // may be another agency's. It is the same person or organization, so nothing signed off or approved is set aside, and a request
        // has no edit lock to wait for.
        foreach (var disposition in await _db.EvidenceDispositionRequests
                     .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                     .Where(r => r.JurisdictionId == jurisdictionId && r.RecipientNameId == retiredId)
                     .ToListAsync(cancellationToken))
        {
            if (disposition.MoveRecipient(retiredId, survivorId))
                merge.Record(NameMergeEntryKinds.EvidenceRecipient, disposition.Id);
        }

        // Current involvements only: unlinked ones are history of what the report once said.
        var involvements = await _db.NameInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(i => i.JurisdictionId == jurisdictionId && i.NameId == retiredId)
            .ToListAsync(cancellationToken);
        var survivorRoles = (await _db.NameInvolvements
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AsNoTracking()
                .Where(i => i.JurisdictionId == jurisdictionId && i.NameId == survivorId)
                .Select(i => new { i.OwnerType, i.OwnerId, i.RoleId })
                .ToListAsync(cancellationToken))
            .Select(i => (i.OwnerType, i.OwnerId, i.RoleId))
            .ToHashSet();
        foreach (var involvement in involvements)
        {
            // The report already lists the survivor in this role: moving would list them twice.
            if (survivorRoles.Contains((involvement.OwnerType, involvement.OwnerId, involvement.RoleId)))
            {
                left.Add((NameMergeEntryKinds.Involvement, involvement.Id, null));
                continue;
            }

            involvement.MoveToName(retiredId, survivorId, merge.Id, null, userId);
            merge.Record(NameMergeEntryKinds.Involvement, involvement.Id);
            CountLink(involvement.AgencyId);
        }

        // Owners recorded on property involvements (D11), current ones only, in every agency, as
        // for the person involvements above. An owner is not a role, so nothing can be listed twice.
        // Counted like the other links on agency records (D35): each agency's in its own audit row,
        // and in the result only those the reviewer can see (NameMergeLinkView: their agency, the
        // property read permission and a report they can see).
        var owned = await _db.PropertyInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(i => i.JurisdictionId == jurisdictionId && i.OwnerNameId == retiredId)
            .ToListAsync(cancellationToken);
        foreach (var involvement in owned)
        {
            involvement.MoveOwnerLink(retiredId, survivorId, merge.Id, null, userId);
            merge.Record(NameMergeEntryKinds.PropertyOwner, involvement.Id);
            CountLink(involvement.AgencyId);
        }

        // The driver and owner recorded on vehicle involvements (roadmap 1.9, D12), current ones only, in every agency,
        // as for the property owners above. Neither is a role, so nothing can be listed twice; each moved link counts.
        var vehicleLinked = await _db.VehicleInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(i => i.JurisdictionId == jurisdictionId && (i.DriverNameId == retiredId || i.OwnerNameId == retiredId))
            .ToListAsync(cancellationToken);
        foreach (var involvement in vehicleLinked)
        {
            if (involvement.DriverNameId == retiredId)
            {
                involvement.MoveDriverLink(retiredId, survivorId, merge.Id, null, userId);
                merge.Record(NameMergeEntryKinds.VehicleDriver, involvement.Id);
                CountLink(involvement.AgencyId);
            }
            if (involvement.OwnerNameId == retiredId)
            {
                involvement.MoveOwnerLink(retiredId, survivorId, merge.Id, null, userId);
                merge.Record(NameMergeEntryKinds.VehicleOwner, involvement.Id);
                CountLink(involvement.AgencyId);
            }
        }

        // NIBRS victims and offenders. A segment stays when the incident already lists the survivor
        // as a victim, or as an offender, since NIBRS reports a person once in each.
        var incidents = await _db.Incidents
            .IgnoreQueryFilters(NameMergeLinkView.EveryRecord)
            .Where(i => i.JurisdictionId == jurisdictionId
                        && (i.Victims.Any(v => v.NameId == retiredId) || i.Offenders.Any(o => o.NameId == retiredId)))
            .ToListAsync(cancellationToken);
        foreach (var incident in incidents)
        {
            var timeout = await locks.TimeoutForAsync(incident.AgencyId, cancellationToken);
            IncidentNibrsNameLinkMove? moved = null;
            locks.Move(incident.AgencyId, () => moved = incident.MoveNibrsNameLinks(retiredId, survivorId, merge.Id, userId, timeout));
            var incidentId = incident.Id.ToString("D");
            if (moved!.VictimId is { } victimId)
            {
                merge.Record(NameMergeEntryKinds.IncidentVictim, victimId, incidentId);
                CountLink(incident.AgencyId);
            }
            if (moved.OffenderId is { } offenderId)
            {
                merge.Record(NameMergeEntryKinds.IncidentOffender, offenderId, incidentId);
                CountLink(incident.AgencyId);
            }
            for (var i = 0; i < moved.Left; i++)
                left.Add((NameMergeEntryKinds.IncidentVictim, null, incidentId));
        }

        await MoveVehiclePersonLinksAsync(jurisdictionId, survivorId, retiredId, merge, userId, cancellationToken);
        var photosMoved = await MovePhotosAsync(jurisdictionId, survivorId, retiredId, merge, userId, cancellationToken);
        await MoveAttachmentsAsync(jurisdictionId, survivorId, retiredId, merge, userId, cancellationToken);
        await MoveEmployerReferencesAsync(jurisdictionId, survivorId, retiredId, merge, userId, cancellationToken);
        var contactsLeft = await MoveOrganizationContactReferencesAsync(
            jurisdictionId, survivor, retiredId, merge, userId, cancellationToken);
        await ResolveDuplicatePairsAsync(jurisdictionId, survivorId, retiredId, userId, cancellationToken);

        // The result counts only the links the reviewer can see (their agency, a record they can read; D35), as the
        // merge preview does; each agency's audit row gets its own agency's count.
        var view = await NameMergeLinkView.LoadAsync(_db,
            merge.Entries.Select(e => (e.Kind, e.ItemId, e.Detail)).Concat(left), cancellationToken);
        var reportLinks = merge.Entries.Count(e => NameMergeEntryKinds.IsReportLink(e.Kind) && view.Sees(e));
        var involvementsLeft = left.Count(l => view.Sees(l.Kind, l.ItemId, l.Detail));
        // Detail rows moved, those the reviewer may see (3.3 D18; a contact row: D14, D19), as the preview counts them.
        var movedRowIds = merge.EntriesOf(NameMergeEntryKinds.ProfileItem).Select(e => e.ItemId).ToHashSet();
        var detailRowsMoved = await NameMergeLinkView.VisibleDetailRowsAsync(
            _db, NameProfileItemKinds.All.SelectMany(survivor.ProfileItems).Where(i => movedRowIds.Contains(i.Id)).ToList(), cancellationToken);

        merge.Complete(reviewerAgencyId, linksByAgency);
        _db.NameMerges.Add(merge);

        try
        {
            // A merge moves report links to the surviving record; allowed while a report waits for review (1.1).
            _db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.NameMerge);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DomainException("name.merge.concurrent",
                "One of the records changed while the merge was being made. Reload and try again.", ex);
        }

        return new MergeNamesResult(
            merge.Id,
            survivor.RecordNumber,
            retired.RecordNumber,
            merge.EntriesOf(NameMergeEntryKinds.Field).Count(),
            detailRowsMoved,
            reportLinks,
            photosMoved,
            involvementsLeft,
            contactsLeft);
    }

    /// <summary>
    /// The evidence recorded with the merge: the queue pair's when the merge came from it, else the
    /// two names scored the way the duplicate scan scores them, as catalogue codes.
    /// </summary>
    private async Task<(NameDuplicateCandidate? Candidate, string? Codes)> EvidenceAsync(
        MergeNamesCommand request, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        if (request.DuplicateCandidateId is { } candidateId)
        {
            var candidate = await _db.NameDuplicateCandidates
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == candidateId && c.JurisdictionId == jurisdictionId, cancellationToken)
                ?? throw new DomainException("duplicate.not-found", "That possible duplicate was not found.");
            if (!candidate.Involves(request.SurvivorNameId) || !candidate.Involves(request.RetiredNameId))
                throw new DomainException("name.merge.candidate", "That possible duplicate is not between these two names.");
            return (candidate, candidate.EvidenceCodes);
        }

        var score = await new NameMatchFinder(_db).ScorePairAsync(jurisdictionId, request.SurvivorNameId, request.RetiredNameId, cancellationToken);
        return (null, score is null ? null : NameMergeLoading.Codes(score));
    }

    /// <summary>
    /// Vehicle owners, lienholders, lessees and known users (roadmap 1.9, D5) move to the survivor on every vehicle of the
    /// jurisdiction, another agency's unidentified ones and deleted ones included, so the survivor's vehicles are whole.
    /// A link removed as entered in error stays; so does a current one when the survivor already holds that role on that
    /// vehicle now, which would list them twice. Needs no vehicle lock or vehicle permission: a details save never
    /// writes the links. Counted nowhere a user sees (another agency's unidentified vehicle is not the user's to know of).
    /// </summary>
    private async Task MoveVehiclePersonLinksAsync(
        Guid jurisdictionId, Guid survivorId, Guid retiredId, NameMerge merge, Guid userId, CancellationToken cancellationToken)
    {
        var vehicles = await _db.Vehicles
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Include(v => v.PersonLinks)
            .Where(v => v.JurisdictionId == jurisdictionId && v.PersonLinks.Any(l => l.NameId == retiredId))
            .ToListAsync(cancellationToken);

        foreach (var vehicle in vehicles)
        {
            foreach (var link in vehicle.PersonLinks.Where(l => l.NameId == retiredId && !l.IsRemoved).ToList())
            {
                if (link.IsCurrent && vehicle.HasCurrentPersonLink(survivorId, link.Role, link.Id))
                    continue;
                vehicle.MovePersonLink(link.Id, retiredId, survivorId, merge.Id, userId);
                merge.Record(NameMergeEntryKinds.VehiclePerson, link.Id, vehicle.Id.ToString("D"));
            }
        }
    }

    /// <returns>How many photographs moved that the reviewer may see (3.3 D18).</returns>
    private async Task<int> MovePhotosAsync(
        Guid jurisdictionId, Guid survivorId, Guid retiredId, NameMerge merge, Guid userId, CancellationToken cancellationToken)
    {
        var links = await _db.MugshotLinks
            .Where(l => l.JurisdictionId == jurisdictionId && l.OwnerType == MugshotOwnerTypes.Name
                        && (l.OwnerId == retiredId || l.OwnerId == survivorId))
            .ToListAsync(cancellationToken);

        var survivorLinks = links.Where(l => l.OwnerId == survivorId).ToList();
        var survivorHasPrimary = survivorLinks.Any(l => l.IsPrimary);
        var nextOrder = survivorLinks.Count == 0 ? 0 : survivorLinks.Max(l => l.DisplayOrder) + 1;

        var moved = new List<Guid>();
        foreach (var link in links.Where(l => l.OwnerId == retiredId).OrderBy(l => l.DisplayOrder).ThenBy(l => l.LinkedAtUtc))
        {
            // The same photo is already on the survivor: leave this copy on the retired record.
            if (survivorLinks.Any(l => l.MugshotId == link.MugshotId))
                continue;

            var detail = $"{(link.IsPrimary ? 1 : 0)},{link.DisplayOrder}";
            var isPrimary = link.IsPrimary && !survivorHasPrimary;
            survivorHasPrimary |= isPrimary;
            link.MoveToOwner(survivorId, isPrimary, nextOrder++, userId);
            merge.Record(NameMergeEntryKinds.Mugshot, link.Id, detail);
            moved.Add(link.MugshotId);
        }

        return moved.Count - (await SealedMugshots.HiddenAsync(_db, moved, cancellationToken)).Count;
    }

    /// <summary>
    /// The retired name's files move to the survivor (roadmap 1.8, D35), every agency's and removed ones too, as its photos do:
    /// each takes the next sequence of its own agency's files on the survivor (D11: one agency's numbers never tell of
    /// another's), keeps the reference it had in <see cref="Attachment.PreviousReference"/>, and is recorded as a merge entry
    /// holding its old sequence, so the unmerge puts it back under the same reference. Left out of every count a user sees.
    /// </summary>
    private async Task MoveAttachmentsAsync(
        Guid jurisdictionId, Guid survivorId, Guid retiredId, NameMerge merge, Guid userId, CancellationToken cancellationToken)
    {
        var files = await _db.Attachments
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(a => a.JurisdictionId == jurisdictionId && a.OwnerType == AttachmentOwnerTypes.Name
                        && (a.OwnerId == retiredId || a.OwnerId == survivorId))
            .ToListAsync(cancellationToken);
        if (files.All(a => a.OwnerId != retiredId))
            return;

        // Each agency's next number on the survivor: past its files there and past those an earlier merge moved there and an
        // unmerge took back, so no reference is reused (D4).
        var nextOf = (await NameAttachmentSequences.SpentOnSurvivorAsync(_db, survivorId, everyAgency: true, cancellationToken))
            .ToDictionary(s => s.Key, s => s.Value + 1);
        foreach (var onSurvivor in files.Where(a => a.OwnerId == survivorId).GroupBy(a => a.AgencyId))
            nextOf[onSurvivor.Key] = Math.Max(nextOf.GetValueOrDefault(onSurvivor.Key, 1), onSurvivor.Max(a => a.Sequence) + 1);
        foreach (var file in files.Where(a => a.OwnerId == retiredId).OrderBy(a => a.AgencyId).ThenBy(a => a.Sequence))
        {
            var sequence = nextOf.GetValueOrDefault(file.AgencyId, 1);
            nextOf[file.AgencyId] = sequence + 1;
            var detail = NameAttachmentSequences.Detail(file.Sequence, sequence);
            file.MoveToName(survivorId, sequence, merge.Id, userId);
            merge.Record(NameMergeEntryKinds.Attachment, file.Id, detail);
        }
    }

    /// <summary>
    /// A merged business: other names' employer rows naming it now name the survivor. Deleted names
    /// too, so a restored person's employer is the surviving business.
    /// </summary>
    private async Task MoveEmployerReferencesAsync(
        Guid jurisdictionId, Guid survivorId, Guid retiredId, NameMerge merge, Guid userId, CancellationToken cancellationToken)
    {
        // Every name's, those hidden from the reviewer included (roadmap 1.3, D15, as D44 for records): a row left naming the
        // retired business would split its history. Nothing of those names is shown.
        var owners = await _db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility])
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null
                        && n.Id != survivorId && n.Id != retiredId
                        && n.Employers.Any(e => e.EmployerNameId == retiredId))
            .Include(n => n.Employers)
            .ToListAsync(cancellationToken);

        foreach (var owner in owners)
        {
            foreach (var row in owner.Employers.Where(e => e.EmployerNameId == retiredId).ToList())
            {
                owner.MoveEmployerLink(row.Id, retiredId, survivorId, merge.Id, userId);
                merge.Record(NameMergeEntryKinds.EmployerReference, row.Id, owner.Id.ToString("D"));
            }
        }
    }

    /// <summary>
    /// A merged name that is an organization's contact (roadmap 1.13, D14): other organizations' contact rows naming it now
    /// name the survivor, removed rows too, so the organization's history points at the surviving record. A move that would
    /// make the survivor its own contact, or give an organization the survivor twice in one role, leaves the row naming the
    /// retired name (which shows as the survivor) and counts it, as the NIBRS link move does. Returns how many were left of
    /// those the reviewer may see.
    /// </summary>
    private async Task<int> MoveOrganizationContactReferencesAsync(
        Guid jurisdictionId, Name survivor, Guid retiredId, NameMerge merge, Guid userId, CancellationToken cancellationToken)
    {
        var survivorId = survivor.Id;
        // Every organization's, those hidden from the reviewer included (as the employer rows above): a row left naming the
        // retired name would split its history. Nothing of those organizations is shown or counted beyond the rows left.
        var owners = await _db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility])
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null
                        && n.Id != survivorId && n.Id != retiredId
                        && n.OrganizationContacts.Any(c => c.ContactNameId == retiredId))
            .Include(n => n.OrganizationContacts)
            .ToListAsync(cancellationToken);

        var leftByOwner = new Dictionary<Guid, int>();
        foreach (var owner in owners)
        {
            foreach (var row in owner.OrganizationContacts.Where(c => c.ContactNameId == retiredId).ToList())
            {
                if (!row.IsRemoved && owner.HoldsContact(survivorId, row.RoleCode, row.Id))
                {
                    leftByOwner[owner.Id] = leftByOwner.GetValueOrDefault(owner.Id) + 1;
                    continue;
                }

                owner.MoveOrganizationContactLink(row.Id, retiredId, survivorId, merge.Id, userId);
                merge.Record(NameMergeEntryKinds.OrganizationContactReference, row.Id, owner.Id.ToString("D"));
            }
        }

        // Only the rows of organizations the reviewer may see are counted (D19): a hidden or deleted one's row is left all the
        // same, but saying so would say that it exists.
        var visibleOwners = await NameMergeLinkView.VisibleNamesAsync(_db, leftByOwner.Keys, cancellationToken);
        var left = leftByOwner.Where(o => visibleOwners.Contains(o.Key)).Sum(o => o.Value);

        // The survivor's own rows naming the retired name would make it its own contact: left where they are.
        left += survivor.OrganizationContacts.Count(c => !c.IsRemoved && c.ContactNameId == retiredId);
        return left;
    }

    /// <summary>The merged pair is resolved; other open pairs of the retired name close.</summary>
    private async Task ResolveDuplicatePairsAsync(
        Guid jurisdictionId, Guid survivorId, Guid retiredId, Guid userId, CancellationToken cancellationToken)
    {
        var pairs = await _db.NameDuplicateCandidates
            .Where(c => c.JurisdictionId == jurisdictionId && (c.FirstNameId == retiredId || c.SecondNameId == retiredId))
            .ToListAsync(cancellationToken);

        var nowUtc = DateTime.UtcNow;
        foreach (var pair in pairs)
        {
            if (pair.Involves(survivorId))
                pair.MarkMerged(userId, nowUtc);
            else
                pair.Close(NameDuplicateClosedReasons.NameMerged);
        }
    }
}
