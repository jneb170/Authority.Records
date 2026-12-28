using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Involvements;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;

public sealed class RelinkNameRecordHandler : IRequestHandler<RelinkNameRecordCommand, RelinkNameRecordResult>
{
    /// <summary>The code of <see cref="HeldMessage"/>.</summary>
    public const string HeldCode = "name.link.pseudonym";

    /// <summary>
    /// Why nothing on an incident that hides a victim from the user is moved by them (roadmap 1.27), whichever names are sent. "No longer points at
    /// that name" and "already lists that name" would each tell a right guess at the victim's name record from a wrong one, and so would the
    /// incident's screens after the move, which show whoever is the victim by the pseudonym.
    /// </summary>
    public const string HeldMessage =
        "A victim on this incident has a pseudonym. Only a user who may see the victim's name can move a record on it to another name.";

    /// <summary>The code of <see cref="WithheldMessage"/>.</summary>
    public const string WithheldCode = "name.link.withheld";

    /// <summary>
    /// The same for an arrest or a citation whose incident the user cannot open, and for a party of a protection order or a warrant's subject, which may not say
    /// which incident it came from. That the incident has a victim to protect is not theirs to learn, so it speaks of neither.
    /// </summary>
    public const string WithheldMessage =
        "Something recorded with this is kept from you. Only a user who may see it can move this to another name.";

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;
    private readonly IUserLookupService _userNames;
    private readonly IAgencyTimeZoneProvider _timeZones;

    public RelinkNameRecordHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, ICurrentUserContext currentUser,
        IUserLookupService userNames, IAgencyTimeZoneProvider timeZones)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
        _userNames = userNames;
        _timeZones = timeZones;
    }

    public async Task<RelinkNameRecordResult> Handle(RelinkNameRecordCommand request, CancellationToken cancellationToken)
    {
        // The names the move is between are the reviewer's to read (1.25 PR 12c review): the page offers a move only on
        // the name's own page, which needs name.read. Asked first, so the refusal is the same for any record.
        if (!_db.Access.CanReadNames)
            throw new UnauthorizedAccessException($"You need {Permissions.NameRead} to move a record to another name.");

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _tenantProvider.GetUserId();
        var reason = request.Reason.Trim();
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken);

        // A retired target resolves to the record it was merged into.
        var target = await ActiveNames.FindAsync(_db, request.ToNameId, jurisdictionId, cancellationToken)
            ?? throw new DomainException("name.link.target", "The name to move the record to was not found.");
        if (target.Id == request.FromNameId)
            throw new DomainException("name.link.same", "That record already points at that name.");
        // A retired name is read only: the page offers no moves from it, and what a merge left on it stays (1.25 PR 12c).
        if (await _db.Names.AnyAsync(n => n.Id == request.FromNameId && n.MergedIntoNameId != null, cancellationToken))
            throw new DomainException("name.merged",
                "That name was merged into another record. Move records from the record it was merged into.");

        // The agency filter stays on: a reviewer moves their own agency's records only, and only records of a type
        // they can read (roadmap 1.3): a switched-off module's records are not moved through the name index.
        var access = _db.Access;
        var readable = request.RecordType switch
        {
            NameLinkRecordTypes.Arrest => access.CanReadArrests,
            NameLinkRecordTypes.Citation => access.CanReadCitations,
            NameLinkRecordTypes.CaseFiling => access.CanReadCases,
            NameLinkRecordTypes.IncidentVictim or NameLinkRecordTypes.IncidentOffender => access.CanReadIncidents,
            NameLinkRecordTypes.ProtectionOrderParty => access.CanReadProtectionOrders,
            NameLinkRecordTypes.WarrantSubject => access.CanReadWarrants,
            NameLinkRecordTypes.FieldContactPerson => access.CanReadFieldContacts,
            NameLinkRecordTypes.EvidenceRecipient => _currentUser.HasPermission(Permissions.EvidenceRead),
            _ => true, // involvements check their report below
        };
        if (!readable)
            throw NotFound();

        switch (request.RecordType)
        {
            case NameLinkRecordTypes.Arrest:
                var arrest = await _db.Arrests.FirstOrDefaultAsync(a => a.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                await EnsureNobodyIsHiddenAsync(InvolvementOwnerTypes.Arrest, arrest.Id, cancellationToken);
                arrest.MoveNameLink(request.FromNameId, target.Id, null, reason, userId, lockTimeout);
                // As a merge's move of the same link, and a person's on the arrest: allowed on an arrest waiting for
                // review, and not a change to what it says (1.1 PR 7).
                _db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.NameMerge);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.Citation:
                var citation = await _db.Citations.FirstOrDefaultAsync(c => c.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                await EnsureNobodyIsHiddenAsync(InvolvementOwnerTypes.Citation, citation.Id, cancellationToken);
                citation.MoveDefendantLink(request.FromNameId, target.Id, null, reason, userId, lockTimeout);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.CaseFiling:
                // A filing goes with its case, which goes with its incident: one the reader may not see (restricted, deleted
                // for them, or outside their read scope, roadmap 1.3) is not found, as on the name's links.
                var filing = await NameMergeLinkView.FilingsOnVisibleCases(_db, access).AsTracking()
                    .FirstOrDefaultAsync(f => f.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                // A defendant the filing shows this user by a pseudonym (1.27) is not theirs to move, and a right guess at
                // their name record is answered as a wrong one.
                var pseudonyms = await CaseFilingPseudonyms.LoadAsync(_db, _currentUser, filing.IncidentId, cancellationToken);
                if (await pseudonyms.HidesAsync(_db, filing.DefendantNameId, cancellationToken))
                    throw NotFound();
                EnsureNobodyIsHidden(pseudonyms.Screen);
                filing.MoveDefendantLink(request.FromNameId, target.Id, null, reason, userId);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.Involvement:
                var involvement = await _db.NameInvolvements.FirstOrDefaultAsync(i => i.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                // Refuses a voided incident, as any change to its involvements is refused.
                await EnsureOwnerWritableAsync(involvement.OwnerType, involvement.OwnerId, cancellationToken);
                await EnsureNobodyIsHiddenAsync(involvement.OwnerType, involvement.OwnerId, cancellationToken);
                if (await InvolvementRules.ExistsAsync(_db, MasterIndexTypes.Name, involvement.OwnerType, involvement.OwnerId,
                        target.Id, involvement.RoleId, cancellationToken))
                    throw new DomainException("name.link.duplicate", "The report already lists that name in this role.");
                involvement.MoveToName(request.FromNameId, target.Id, null, reason, userId);
                // Moving the link to another name is allowed on a report waiting for review; a move that changes
                // the report's descriptors is refused by the incident itself (1.1).
                _db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.NameMerge);
                await InvolvementRules.SaveAsync(_db, cancellationToken);
                break;

            case NameLinkRecordTypes.PropertyOwner:
                // Property on a report is the property index's too: no property read, no owner to move.
                if (!_currentUser.HasPermission(Permissions.PropertyRead))
                    throw NotFound();
                var property = await _db.PropertyInvolvements.FirstOrDefaultAsync(i => i.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                // A relink corrects which name record the owner is, as for a person on the report, so
                // it follows the person relink: refused on a voided incident, allowed on an archived
                // one (a merge moves the owner there too).
                await EnsureOwnerWritableAsync(property.OwnerType, property.OwnerId, cancellationToken);
                await EnsureNobodyIsHiddenAsync(property.OwnerType, property.OwnerId, cancellationToken);
                property.MoveOwnerLink(request.FromNameId, target.Id, null, reason, userId);
                await InvolvementRules.SaveAsync(_db, cancellationToken);
                break;

            case NameLinkRecordTypes.VehicleDriver or NameLinkRecordTypes.VehicleOwner:
                // A vehicle on a report is the vehicle index's too: no vehicle read, no driver or owner to move.
                if (!_currentUser.HasPermission(Permissions.VehicleRead))
                    throw NotFound();
                var vehicleInvolvement = await _db.VehicleInvolvements.FirstOrDefaultAsync(i => i.Id == request.RecordId, cancellationToken)
                    ?? throw NotFound();
                // A relink corrects which name record the driver or owner is, as for a person on the report: refused on a
                // voided incident, allowed on an archived one (a merge moves them there too).
                await EnsureOwnerWritableAsync(vehicleInvolvement.OwnerType, vehicleInvolvement.OwnerId, cancellationToken);
                await EnsureNobodyIsHiddenAsync(vehicleInvolvement.OwnerType, vehicleInvolvement.OwnerId, cancellationToken);
                if (request.RecordType == NameLinkRecordTypes.VehicleDriver)
                    vehicleInvolvement.MoveDriverLink(request.FromNameId, target.Id, null, reason, userId);
                else
                    vehicleInvolvement.MoveOwnerLink(request.FromNameId, target.Id, null, reason, userId);
                await InvolvementRules.SaveAsync(_db, cancellationToken);
                break;

            case NameLinkRecordTypes.IncidentVictim:
                var victimIncident = await _db.Incidents
                    .FirstOrDefaultAsync(i => i.Victims.Any(v => v.Id == request.RecordId), cancellationToken)
                    ?? throw NotFound();
                await EnsureNobodyIsHiddenAsync(InvolvementOwnerTypes.Incident, victimIncident.Id, cancellationToken);
                // An organization victim (DE 25 B, F, G, R, O) moves to another organization, and nothing is read from either
                // (roadmap 1.13, D17); a person victim to another person, whose age, sex, race and ethnicity it takes.
                var organizationVictim = NibrsCodes.OrganizationVictimTypes.Contains(
                    victimIncident.Victims.Single(v => v.Id == request.RecordId).VictimType);
                var (victimFrom, victimTo) = organizationVictim
                    ? ((NibrsNameDescriptors?)null, OrganizationTarget(target))
                    : await NibrsDescriptorsAsync(victimIncident, request.FromNameId, target, allowInfantCodes: true, cancellationToken);
                await EnsureNoOtherSegmentIsAsync(target.Id, jurisdictionId,
                    victimIncident.Victims.Where(v => v.Id != request.RecordId).Select(v => v.NameId),
                    organizationVictim ? "That organization is already a victim on this incident." : "That person is already a victim on this incident.",
                    cancellationToken);
                victimIncident.MoveVictimNameLink(request.RecordId, request.FromNameId, target.Id, victimFrom, victimTo, reason, _modificationContext, lockTimeout);
                ExemptUnlessReportChanged(victimIncident);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.IncidentOffender:
                var offenderIncident = await _db.Incidents
                    .FirstOrDefaultAsync(i => i.Offenders.Any(o => o.Id == request.RecordId), cancellationToken)
                    ?? throw NotFound();
                await EnsureNobodyIsHiddenAsync(InvolvementOwnerTypes.Incident, offenderIncident.Id, cancellationToken);
                var (offenderFrom, offenderTo) = await NibrsDescriptorsAsync(offenderIncident, request.FromNameId, target, allowInfantCodes: false, cancellationToken);
                await EnsureNoOtherSegmentIsAsync(target.Id, jurisdictionId,
                    offenderIncident.Offenders.Where(o => o.Id != request.RecordId).Select(o => o.NameId),
                    "That person is already an offender on this incident.", cancellationToken);
                offenderIncident.MoveOffenderNameLink(request.RecordId, request.FromNameId, target.Id, offenderFrom, offenderTo, reason, _modificationContext, lockTimeout);
                ExemptUnlessReportChanged(offenderIncident);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.ProtectionOrderParty:
                // Relinking changes who an order restrains or protects (roadmap 1.18, D28), so it also needs the
                // order's write permission, and refuses while another user has the order open.
                if (!_currentUser.HasPermission(Permissions.ProtectionOrderWrite))
                    throw new UnauthorizedAccessException("You don't have permission to do this.");
                var order = await _db.ProtectionOrders
                    .WhereVisibleTo(access)
                    .FirstOrDefaultAsync(o => o.Parties.Any(p => p.Id == request.RecordId && p.NameId == request.FromNameId), cancellationToken)
                    ?? throw NotFound();
                // The order names its people whoever reads it, and would stop saying where it came from for the right name (roadmap 1.27).
                if ((await ProtectionOrderPseudonyms.LoadAsync(_db, _currentUser, [order], cancellationToken)).HidesAnyone(order))
                    throw new DomainException(WithheldCode, WithheldMessage);
                var movedPartyId = order.MoveNameLink(request.FromNameId, target.Id, null, reason, userId, lockTimeout);
                await ProtectionOrderRules.RefreshJuvenileAfterNameMoveAsync(_db, order, movedPartyId, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.WarrantSubject:
                // Relinking changes who a warrant commands the arrest of (roadmap 1.16, D27), so it also needs the
                // warrant's write permission, and refuses while another user has the warrant open.
                if (!_currentUser.HasPermission(Permissions.WarrantWrite))
                    throw new UnauthorizedAccessException("You don't have permission to do this.");
                var warrant = await _db.Warrants
                    .WhereVisibleTo(access)
                    .FirstOrDefaultAsync(w => w.Id == request.RecordId && w.SubjectNameId == request.FromNameId, cancellationToken)
                    ?? throw NotFound();
                // As an order's people.
                if ((await WarrantPseudonyms.LoadAsync(_db, _currentUser, [warrant], cancellationToken)).HidesAnyone(warrant))
                    throw new DomainException(WithheldCode, WithheldMessage);
                if (target.NameType == NameTypes.Business)
                    throw new DomainException("name.link.target", "A warrant's subject must be a person, not a business.");
                warrant.MoveSubject(request.FromNameId, target.Id, null, userId, lockTimeout, reason);
                await WarrantRules.RefreshJuvenileAsync(_db, warrant, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.FieldContactPerson:
                // Relinking changes who a contact says was stopped or spoken to (roadmap 1.17, D23), so it also needs the
                // contact's write permission, at a scope that covers it, and refuses while another user has the contact open.
                if (!_currentUser.HasPermission(Permissions.FieldContactWrite))
                    throw new UnauthorizedAccessException("You don't have permission to do this.");
                var contact = await _db.FieldContacts
                    .WhereVisibleTo(access)
                    .FirstOrDefaultAsync(c => c.Persons.Any(p => p.Id == request.RecordId && p.NameId == request.FromNameId), cancellationToken)
                    ?? throw NotFound();
                // A victim the contact shows this user by a pseudonym (1.27) is not theirs to move, and a right guess at their
                // name record is answered as a wrong one.
                if (!await FieldContactPseudonyms.MayMoveAsync(_db, _currentUser, contact, request.RecordId, cancellationToken))
                    throw NotFound();
                await RecordScopeCheck.EnsureCoversAsync(
                    _db, Permissions.FieldContactWrite, [RecordTarget.FieldContact(contact.Id)], cancellationToken);
                if (target.NameType == NameTypes.Business)
                    throw new DomainException("name.link.target", "A person on a field contact must be a person, not a business.");
                const string alreadyThere = "That person is already on this field contact.";
                await EnsureNoOtherSegmentIsAsync(target.Id, jurisdictionId,
                    contact.Persons.Where(p => p.Id != request.RecordId).Select(p => p.NameId), alreadyThere, cancellationToken);
                if (contact.MovePerson(request.FromNameId, target.Id, null, reason, userId, lockTimeout) is null)
                    throw new DomainException("name.link.duplicate", alreadyThere);
                await _db.SaveChangesAsync(cancellationToken);
                break;

            case NameLinkRecordTypes.EvidenceRecipient:
                // Relinking changes who a disposition request gives evidence back to (roadmap 1.11, D17), so it needs what changing the request
                // does: evidence custody, and sight of all of it. The sign-offs and the approval are asked again.
                if (!_currentUser.HasPermission(Permissions.EvidenceCustody))
                    throw new UnauthorizedAccessException("You don't have permission to do this.");
                var evidenceAgencyId = EvidenceItemRules.RequireAgency(_tenantProvider);
                var disposition = await EvidenceDispositionAccess.FindOrDefaultAsync(
                    _db, _currentUser, evidenceAgencyId, userId, request.RecordId, cancellationToken);
                // A recipient the caller may not see is answered as a wrong guess at them is; one before whom they may not see, as any part of the
                // request out of their sight. Of a request with an item from a report sealed to them no guess is told right (1.20).
                if (disposition is null || disposition.Sealed.Count > 0 || disposition.Request.RecipientNameId != request.FromNameId
                    || await EvidenceRecipients.IsUnseenAsync(_db, _currentUser, jurisdictionId, request.FromNameId, cancellationToken))
                    throw NotFound();
                disposition.RequireSeesAll();
                var recipient = await EvidenceRecipients.FindForAsync(_db, _currentUser, jurisdictionId, target.Id, disposition.Seen.Values, cancellationToken)
                    ?? throw new DomainException("name.link.target", "The name to move the record to was not found.");
                var now = DateTime.UtcNow;
                disposition.Request.RelinkRecipient(request.FromNameId, recipient.NameId, recipient.Name, reason,
                    await EvidenceItemRules.ActorAsync(_tenantProvider, _userNames, cancellationToken), now,
                    EvidenceItemRules.AgencyDate(_timeZones, evidenceAgencyId, now));
                await _db.SaveChangesAsync(cancellationToken);
                break;

            default:
                throw new DomainException("name.link.type", "That kind of record cannot be moved to another name.");
        }

        return new RelinkNameRecordResult(target.RecordNumber);
    }

    /// <summary>
    /// Moving a victim or offender link to another name is allowed on a report waiting for review (1.1). A move
    /// that also changes the report's age, sex, race or ethnicity is refused by the incident itself while it waits,
    /// and otherwise is a change to what the report says, so it is not exempt: the user becomes one of its authors.
    /// </summary>
    private void ExemptUnlessReportChanged(Incident incident)
    {
        if (!incident.DomainEvents.Any(e => e is Domain.DomainEvents.IncidentNibrsSegmentChangedDomainEvent))
            _db.ExemptNextSaveFromReviewFreeze(ReviewFreezeExemptions.NameMerge);
    }

    /// <summary>
    /// Refuses the move when another segment of the same kind is the target person under a retired
    /// number: a merge leaves a segment on the retired name when the incident already lists the
    /// survivor there, so that segment and the target are one person. The domain checks the exact
    /// id; this follows the merge chain.
    /// </summary>
    private async Task EnsureNoOtherSegmentIsAsync(
        Guid targetId, Guid jurisdictionId, IEnumerable<Guid?> otherNameIds, string message, CancellationToken cancellationToken)
    {
        var others = otherNameIds.OfType<Guid>().Where(id => id != targetId).Distinct().ToList();
        if (others.Count == 0)
            return;

        var retired = await _db.Names
            .AsNoTracking()
            .Where(n => others.Contains(n.Id) && n.MergedIntoNameId != null)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);
        foreach (var id in retired)
        {
            if ((await ActiveNames.FindAsync(_db, id, jurisdictionId, cancellationToken))?.Id == targetId)
                throw new DomainException("name.link.duplicate", message);
        }
    }

    /// <summary>
    /// Nothing to copy for an organization victim's new name, which must be an organization (roadmap 1.13, D17): the move
    /// leaves the segment's reported values as they are, so it is index upkeep, as a merge's move is.
    /// </summary>
    private static NibrsNameDescriptors OrganizationTarget(Name target) =>
        target.NameType == NameTypes.Business
            ? new NibrsNameDescriptors(null, null, null, null)
            : throw new DomainException("name.link.organization",
                "Only an organization can be linked as a business, financial institution, government, religious organization or other NIBRS victim.");

    /// <summary>
    /// The previous and the new person's descriptors on the incident date, so the move can replace
    /// what was prefilled from the wrong person. Only a person can be linked as an individual or officer victim or an
    /// offender. The previous person's values come from their record as it is now (see
    /// <see cref="Incident.MoveVictimNameLink"/>).
    /// </summary>
    private async Task<(NibrsNameDescriptors? From, NibrsNameDescriptors To)> NibrsDescriptorsAsync(
        Incident incident, Guid fromNameId, Name target, bool allowInfantCodes, CancellationToken cancellationToken)
    {
        if (target.NameType != NameTypes.Person)
            throw new DomainException("name.link.person",
                "Only a person can be linked as an individual or law enforcement officer NIBRS victim or as an offender.");

        var incidentDate = await IncidentNibrsSupport.IncidentLocalDateAsync(_db, incident, cancellationToken);
        var to = await IncidentNibrsSupport.ReadNameAsync(_db, target.Id, incidentDate, allowInfantCodes, cancellationToken);
        NibrsNameDescriptors? from;
        try
        {
            from = await IncidentNibrsSupport.ReadNameAsync(_db, fromNameId, incidentDate, allowInfantCodes, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // The previous name is gone from the index: only blank descriptors are filled.
            from = null;
        }

        return (from, to);
    }

    /// <summary>
    /// The report an involvement is on, writable: a report the reviewer cannot read, or one deleted, is the record not
    /// being found, as for an arrest or citation, not the report's own not-found (which the API would answer as a 404 for
    /// a record its route does not name).
    /// </summary>
    private async Task EnsureOwnerWritableAsync(string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        try
        {
            await InvolvementRules.ResolveWritableOwnerAgencyAsync(_db, ownerType, ownerId, cancellationToken);
        }
        catch (InvalidOperationException ex) when (ex.Message.EndsWith(" not found.", StringComparison.Ordinal))
        {
            throw NotFound();
        }
    }

    /// <summary>
    /// Refuses the move of anything on an incident with a victim whose name is hidden from the user, an arrest's or a citation's incidents
    /// included, before the names sent are compared with what is recorded: every guess gets the one answer (<see cref="HeldMessage"/>, <see cref="WithheldMessage"/>).
    /// </summary>
    private async Task EnsureNobodyIsHiddenAsync(string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var incidents = (await PrintPseudonyms.IncidentsOfLinksAsync(_db, [(ownerType, ownerId)], cancellationToken))(ownerType, ownerId)
            .Select(id => (Guid?)id).ToList();
        EnsureNobodyIsHidden((await ScreenPseudonyms.LoadAsync(_db, _currentUser, incidents, cancellationToken)).For(incidents));
    }

    private static void EnsureNobodyIsHidden(ScreenSubstitution screen)
    {
        if (screen.IsNothing || screen.SeesTrueName)
            return;
        throw screen.ShowsPseudonym ? new DomainException(HeldCode, HeldMessage) : new DomainException(WithheldCode, WithheldMessage);
    }

    private static DomainException NotFound() =>
        new("name.link.not-found", "That record was not found in your agency.");
}
